using System.Runtime.Versioning;
using KeePassXC.Kdbx;
using KeePassXCCardPrint.Archive;
using KeePassXCCardPrint.Rendering;

namespace KeePassXCCardPrint.Services;

// One session per authenticated open. Owns the disposable composite key, not a
// password string. UI calls run on a worker. The gate serializes slot operations
// and key disposal, including a close while a retry is in progress.
[SupportedOSPlatform("windows")]
internal sealed partial class KpcOutputTracking : IDisposable
{
    private readonly object _gate = new();
    private readonly KpcMetadataBinding _binding;
    private readonly CompositeKey _key;
    private readonly KpcPendingStore _store;
    private readonly string _backup;
    private KpcMetadataState? _confirmed;
    private byte[] _hash;
    private bool _closed;
    // A transient failure on a later retry must not downgrade a previously
    // detected incompatible delta into an appendable offline queue.
    private bool _pendingConflict;
    private Reservation? _active;
    internal KpcMetadataState? Effective { get; private set; }
    internal KpcCommitResult Status { get; private set; } = new(KpcCommitStatus.Verified);
    internal bool HasPending { get; private set; }
    internal int SavedEncodedBytes { get; private set; }
    internal bool CanAcceptCheckpoint { get; private set; }
    internal bool LegacyImportBlocked { get; private set; }
    internal KpcFreshnessIndex Freshness { get; }
    internal sealed record Reservation(KpcPendingDelta? Prior, KpcPendingDelta Slot, KpcMetadataState Before,
        Guid Commit, KpcPrintPlan? Plan, KpcPrintOutcome Outcome, long Utc)
    {
        internal KpcPendingDelta CurrentSlot { get; set; } = Slot;
    }

    internal KpcOutputTracking(KpcMetadataBinding binding, CompositeKey key, KpcPendingStore? store = null, string? backup = null, KpcFreshnessIndex? freshness = null)
    {
        _binding = binding; _key = key; _store = store ?? KpcPendingStore.Local();
        Freshness = freshness ?? KpcFreshnessIndex.Empty;
        _backup = backup ?? binding.Source + ".kpc-meta.bak";
        _confirmed = Effective = binding.Metadata.State; _hash = binding.FileHash();
        SavedEncodedBytes = binding.Metadata.Encoded?.Length ?? 0;
    }
    private static bool Expected(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException or
        System.Security.Cryptography.CryptographicException or KdbxException or ArgumentException or InvalidOperationException or
        System.Text.Json.JsonException or OverflowException;
    private KpcCommitResult Fail(string code, KpcCommitStatus status = KpcCommitStatus.Deferred) => Status = new(status, Diagnostic: code);
    private KpcPendingDelta? Pending()
    {
        var pending = _store.Read(_binding.Source);
        HasPending = pending is not null;
        CanAcceptCheckpoint = pending is { Phase: KpcPendingPhase.Reserved, ObservedOutput: true };
        return pending;
    }
    private KpcMetadataState Merge(KpcPendingDelta pending)
    {
        var result = KpcPendingChanges.Reconcile(pending, _binding.Source, _binding.Root, _confirmed, _hash, out bool replay);
        KpcMetadataCodec.Require(!replay);
        return result;
    }
    private KpcCommitResult RetryCore()
    {
        if (_binding.Metadata.Unavailable) return Fail("metadata.unavailable", KpcCommitStatus.Conflict);
        var pending = Pending();
        LegacyImportBlocked = _store.LegacyBlocked(_binding.Root);
        if (pending is null)
        {
            if (File.Exists(_backup + ".inflight")) return Fail("management.inflight", KpcCommitStatus.Uncertain);
            _pendingConflict = false;
            return Status = new(KpcCommitStatus.Verified, _confirmed);
        }
        if (pending.Phase != KpcPendingPhase.Ready) return Fail("output.unconfirmed", KpcCommitStatus.Uncertain);
        // The writer verifies root, database ID, touched objects and replay.
        var result = KpcMetadataCommit.CommitStored(_binding.Source, _backup, _key, _store, KpcMetadataCommit.LocalAccess);
        if (result.Status == KpcCommitStatus.Verified && result.State is { } state)
        {
            _confirmed = Effective = state; HasPending = false; CanAcceptCheckpoint = false;
            _pendingConflict = false;
            SavedEncodedBytes = result.EncodedBytes ?? KpcMetadataCodec.Encode(state).Length;
        }
        else
        {
            if (result.Status == KpcCommitStatus.Conflict) _pendingConflict = true;
            try { Effective = Merge(pending); } catch (InvalidDataException) { }
        }
        // Keep the conflict visible even if a subsequent retry cannot read the
        // source. The user can retry or resolve it; do not silently append.
        if (_pendingConflict && result.Status == KpcCommitStatus.Deferred)
            return Fail("pending.conflict-unresolved", KpcCommitStatus.Conflict);
        return Status = result;
    }
    internal KpcCommitResult Retry()
    {
        lock (_gate)
        {
            if (_closed || _active is not null) return Status;
            try { return RetryCore(); }
            catch (Exception ex) when (Expected(ex))
            { return Fail("pending.retry/" + ex.GetType().Name, _pendingConflict ? KpcCommitStatus.Conflict : KpcCommitStatus.Deferred); }
        }
    }

    // Archive output cannot use a provisional identity. Persist the exact IDs
    // already encoded in the immutable preview; never silently replace them.
    private bool EnsureArchive(KpcPrintPlan plan)
    {
        var recipes = plan.Recipes;
        if (recipes.Count == 0) return false;
        bool Matches(KpcMetadataState? state)
        {
            if (state is null) return false;
            var ids = state.Records.ToDictionary(r => r.EntryUuid, r => r.RecordId);
            return recipes.All(x => x.Revision.DatabaseId == state.DatabaseId &&
                ids.TryGetValue(x.Revision.EntryUuid, out var id) && id == x.Revision.RecordId);
        }
        // The open snapshot may outlive a clear or replacement by another
        // application. Cached IDs alone cannot authorize another DATA release.
        bool LiveMatches()
        {
            var actual = KpcMetadataCommit.ReadFresh(_binding.Source, _key, _binding.Root);
            return Matches(actual.State) && recipes.All(x => actual.EntryIds.Contains(x.Revision.EntryUuid));
        }
        if (Matches(_confirmed)) return LiveMatches();
        if (Pending() is not null && RetryCore().Status != KpcCommitStatus.Verified) return false;
        if (Matches(_confirmed)) return LiveMatches();
        var fresh = KpcMetadataCommit.ReadFresh(_binding.Source, _key, _binding.Root);
        if (_confirmed is null ? fresh.State is not null || !_hash.AsSpan().SequenceEqual(fresh.FileHash) :
            fresh.State is null || fresh.State.DatabaseId != _confirmed.DatabaseId) return false;
        var dbId = recipes[0].Revision.DatabaseId;
        var state = fresh.State ?? (KpcMetadataState.Create(_binding.Root) with { DatabaseId = dbId });
        var records = state.Records.ToDictionary(r => r.EntryUuid);
        foreach (var (r, _) in recipes)
        {
            if (r.DatabaseId != state.DatabaseId || !fresh.EntryIds.Contains(r.EntryUuid)) return false;
            var previous = records.GetValueOrDefault(r.EntryUuid);
            if (previous?.RecordId is Guid id && id != r.RecordId) return false;
            records[r.EntryUuid] = new(r.EntryUuid, r.RecordId, previous?.Ordinary);
        }
        var next = state with { LastCommit = Guid.NewGuid(), Records = records.Values.ToArray() };
        _store.Save(KpcPendingChanges.Create(_binding.Source, fresh.State, next, fresh.FileHash, KpcPendingPhase.Ready));
        _confirmed = fresh.State; _hash = fresh.FileHash; HasPending = true;
        return RetryCore().Status == KpcCommitStatus.Verified && Matches(_confirmed);
    }

    internal Reservation? Begin(IReadOnlyList<CardPrintSheet> sheets, KpcPrintPlan? plan)
    {
        lock (_gate)
        {
            if (_closed || _active is not null) return null;
            try
            {
                if (_binding.Metadata.Unavailable) { Fail("metadata.unavailable", KpcCommitStatus.Conflict); return null; }
                var prior = Pending();
                if (_pendingConflict && prior is not null)
                { Fail("pending.conflict-unresolved", KpcCommitStatus.Conflict); return null; }
                // An interrupted clear can leave an encrypted inflight backup
                // with no print delta to replay. Do not issue new tracked output
                // until the ambiguous replacement has been resolved.
                if (File.Exists(_backup + ".inflight") && prior is not { PreparedFileHash: not null })
                { Fail("management.inflight", KpcCommitStatus.Uncertain); return null; }
                if (plan is not null && !EnsureArchive(plan))
                {
                    if (_pendingConflict) Fail("pending.conflict-unresolved", KpcCommitStatus.Conflict);
                    else if (Status.Status != KpcCommitStatus.Uncertain) Fail("archive.identity-not-saved");
                    return null;
                }
                prior = Pending();
                // A pinned operation may have crossed File.Replace. Resolve it
                // before changing its outcome; never append to uncertain replay.
                if (prior is not null && (prior.Phase != KpcPendingPhase.Ready || prior.PreparedFileHash is not null))
                {
                    if (RetryCore().Status != KpcCommitStatus.Verified) return null;
                    prior = Pending();
                }
                if (File.Exists(_backup + ".inflight"))
                { Fail("management.inflight", KpcCommitStatus.Uncertain); return null; }
                var before = prior is null ? _confirmed ?? KpcMetadataState.Create(_binding.Root) : Merge(prior);
                var commit = Guid.NewGuid(); var utc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var reserved = new KpcPrintOutcome(); reserved.Record(sheets, KpcPrintEvidence.Unknown);
                var after = reserved.Apply(before, commit, plan, utc, Freshness);
                KpcMetadataCodec.Require(after.LastCommit == commit);
                var slot = KpcPendingChanges.Create(_binding.Source, _confirmed, after, _hash, KpcPendingPhase.Reserved) with { ReservedPrior = prior };
                _store.ReplaceOutput(prior, slot);
                HasPending = true;
                return _active = new(prior, slot, before, commit, plan, new(), utc);
            }
            catch (Exception ex) when (Expected(ex)) { Fail("output.reserve/" + ex.GetType().Name); return null; }
        }
    }
    // Persist the observations after each output/confirmation, without writing
    // the KDBX or allowing a crash to turn them into a Ready operation.
    internal bool Checkpoint(Reservation reservation)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_active, reservation)) return false;
            if (!reservation.Outcome.HasOutput) return true;
            try
            {
                var next = reservation.Outcome.Apply(reservation.Before, reservation.Commit, reservation.Plan, reservation.Utc, Freshness);
                var slot = KpcPendingChanges.Create(_binding.Source, _confirmed, next, _hash, KpcPendingPhase.Reserved) with
                { ReservedPrior = reservation.Prior, ObservedOutput = true };
                _store.ReplaceOutput(reservation.CurrentSlot, slot);
                reservation.CurrentSlot = slot;
                return true;
            }
            catch (Exception ex) when (Expected(ex)) { Fail("output.checkpoint/" + ex.GetType().Name, KpcCommitStatus.Uncertain); return false; }
        }
    }
    internal bool Complete(Reservation reservation)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_active, reservation)) return false;
            try
            {
                if (!reservation.Outcome.HasOutput)
                {
                    _store.ReplaceOutput(reservation.CurrentSlot, reservation.Prior);
                    HasPending = reservation.Prior is not null;
                    Status = HasPending ? new(KpcCommitStatus.Deferred, Diagnostic: "output.pending") : new(KpcCommitStatus.Verified, _confirmed);
                    return true;
                }
                var next = reservation.Outcome.Apply(reservation.Before, reservation.Commit, reservation.Plan, reservation.Utc, Freshness);
                var ready = KpcPendingChanges.Create(_binding.Source, _confirmed, next, _hash, KpcPendingPhase.Ready);
                _store.ReplaceOutput(reservation.CurrentSlot, ready);
                Effective = next; HasPending = true;
                if (reservation.Plan is { } plan) Freshness.Remember(plan);
                Fail("output.pending");
                return true;
            }
            catch (Exception ex) when (Expected(ex)) { Fail("output.result/" + ex.GetType().Name, KpcCommitStatus.Uncertain); return false; }
            finally { _active = null; if (_closed) _key.Dispose(); }
        }
    }
    internal bool Mark(Guid id, string action, int? total)
    {
        lock (_gate)
        {
            if (_closed || _active is not null || _binding.Metadata.Unavailable ||
                id == Guid.Empty || action is not ("printed" or "unprinted" or "exclude") ||
                total is < 1 or > 65535) return false;
            try
            {
                var prior = Pending();
                if (prior is not null && _pendingConflict)
                { Fail("pending.conflict-unresolved", KpcCommitStatus.Conflict); return false; }
                if (File.Exists(_backup + ".inflight"))
                { Fail("management.inflight", KpcCommitStatus.Uncertain); return false; }
                if (prior is not null && (prior.Phase != KpcPendingPhase.Ready || prior.PreparedFileHash is not null)) return false;
                var before = prior is null ? _confirmed ?? KpcMetadataState.Create(_binding.Root) : Merge(prior);
                var old = before.Records.SingleOrDefault(r => r.EntryUuid == id)?.Ordinary;
                // Exclusion is a tracking preference, not a new print/layout
                // observation. Keep the previous part geometry and evidence.
                bool exclude = action == "exclude";
                int count = exclude && old is not null ? old.TotalParts : total ?? old?.TotalParts ?? 1;
                int[] parts = action == "printed" ? Enumerable.Range(1, count).ToArray() : exclude ? old?.PrintedParts ?? [] : [];
                var evidence = action == "printed" ? KpcPrintEvidence.Confirmed : exclude ? old?.Evidence ?? KpcPrintEvidence.Unknown : KpcPrintEvidence.Unknown;
                byte[]? verification = exclude ? old?.Verification : null;
                // Repeating an already effective manual status is not a new
                // mutation. Do not manufacture an empty delta or a new count.
                if (old is not null && old.Tracked == (action != "exclude") && old.TotalParts == count &&
                    old.PrintedParts.SequenceEqual(parts) && old.Evidence == evidence && ReferenceEquals(old.Verification, verification))
                    return true;
                var next = KpcMetadataMutations.Ordinary(before, Guid.NewGuid(), [new(id, action != "exclude", count,
                    parts, old?.LastUtcSeconds, false, verification, evidence)]);
                var ready = KpcPendingChanges.Create(_binding.Source, _confirmed, next, _hash, KpcPendingPhase.Ready);
                _store.ReplaceOutput(prior, ready); Effective = next; HasPending = true; Fail("output.pending"); return true;
            }
            catch (Exception ex) when (Expected(ex)) { Fail("output.mark/" + ex.GetType().Name); return false; }
        }
    }
    public void Dispose()
    {
        lock (_gate) { if (_closed) return; _closed = true; if (_active is null) _key.Dispose(); }
    }
}
