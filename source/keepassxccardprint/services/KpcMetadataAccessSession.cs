using System.Runtime.Versioning;
using System.Security.Cryptography;
using KeePassXC.Kdbx;

namespace KeePassXCCardPrint.Services;

// Immutable authenticated-open binding. It contains no password, composite key,
// token response, or unencrypted entry content. It is never serialized.
internal sealed class KpcMetadataBinding
{
    internal string Source { get; }
    internal Guid Root { get; }
    internal KpcMetadataRead Metadata { get; }
    private readonly byte[] _fileHash;
    internal KpcMetadataBinding(string source, Guid root, KpcMetadataRead metadata, byte[] fileHash)
    {
        KpcMetadataCodec.Require(root != Guid.Empty && fileHash.Length == 32 &&
            (metadata.State is null || metadata.State.RootUuid == root));
        Source = Path.GetFullPath(source); Root = root; Metadata = metadata; _fileHash = fileHash.ToArray();
    }
    internal byte[] FileHash() => _fileHash.ToArray();
    internal bool MatchesFile(byte[] hash) => CryptographicOperations.FixedTimeEquals(_fileHash, hash);
    internal bool MatchesInitial(KpcPendingDelta delta) =>
        delta.BaseCommit is null && delta.InitialFileHash == Convert.ToHexString(_fileHash);

    // Use an encrypted-file fingerprint only, never a hash of decrypted secrets.
    // Caller owns a read handle denying writes/deletion throughout the open.
    internal static byte[] HashOpenFile(FileStream guard, CancellationToken ct = default)
    {
        KpcMetadataCodec.Require(guard.Length <= new KdbxResourceLimits().MaxFileBytes);
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[65536];
        int n; while ((n = guard.Read(buffer)) != 0) { ct.ThrowIfCancellationRequested(); h.AppendData(buffer, 0, n); }
        return h.GetHashAndReset();
    }
}

// The session coordinates only identity provisioning and its retry. Output
// reservation and outcome integration remain a separate step. The default is
// the accepted optimistic local-write policy; explicit null is read/stage only.
[SupportedOSPlatform("windows")]
internal sealed class KpcMetadataAccessSession
{
    private static readonly object Gate = new();
    private readonly KpcMetadataBinding _binding;
    private readonly KpcPendingStore _store;
    private readonly IKpcQualifiedOfflineAccess? _access;
    private KpcMetadataState? _confirmed;
    private readonly string _backup;

    internal KpcMetadataAccessSession(KpcMetadataBinding binding, KpcPendingStore store, string backup)
        : this(binding, store, backup, KpcMetadataCommit.LocalAccess) { }

    internal KpcMetadataAccessSession(KpcMetadataBinding binding, KpcPendingStore store,
        string backup, IKpcQualifiedOfflineAccess? access)
    {
        _binding = binding; _store = store; _access = access;
        _backup = Path.GetFullPath(backup); _confirmed = binding.Metadata.State;
    }

    private bool Matches(KpcFreshMetadata fresh, KpcPendingDelta? pending = null)
    {
        if (_binding.Metadata.Unavailable) return false;
        if (_confirmed is null)
        {
            if (fresh.State is null) return _binding.MatchesFile(fresh.FileHash);
            // Recover only our exact initial operation, not another copy with
            // the same root UUID. CommitStored additionally verifies the backup.
            return pending is not null && _binding.MatchesInitial(pending) &&
                fresh.State.DatabaseId == pending.Database && fresh.State.LastCommit == pending.Commit;
        }
        if (fresh.State is not { } current || current.DatabaseId != _confirmed.DatabaseId || current.RootUuid != _binding.Root)
            return false;
        var known = current.Records.Where(r => r.RecordId.HasValue).ToDictionary(r => r.EntryUuid, r => r.RecordId);
        return _confirmed.Records.Where(r => r.RecordId.HasValue).All(r => known.GetValueOrDefault(r.EntryUuid) == r.RecordId);
    }

    // No credential is retained between calls. A fresh provider (including
    // key-file and challenge-response factors) is acquired only when requested.
    internal KpcCommitResult EnsureIdentity(VaultCredentials credentials, IReadOnlyCollection<Guid> entries,
        KdbxVaultReader reader, CancellationToken ct = default) => WithKey(credentials, reader,
            key => EnsureIdentity(key, entries, ct), ct);
    internal KpcCommitResult RetryIdentity(VaultCredentials credentials, KdbxVaultReader reader,
        CancellationToken ct = default) => WithKey(credentials, reader, key => RetryIdentity(key, ct), ct);

    private KpcCommitResult WithKey(VaultCredentials credentials, KdbxVaultReader reader,
        Func<CompositeKey, KpcCommitResult> action, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Deferred("session.cancelled");
        try
        {
            if (!KpcPendingChanges.SamePath(credentials.Path, _binding.Source)) return Conflict("session.path");
            using var key = reader.CreateCompositeKey(credentials, null, out _);
            return action(key);
        }
        catch (Exception ex) when (IsExpected(ex) || ex is VaultOpenException)
        { return Deferred("session.credentials"); }
    }
    private static bool IsExpected(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException or
        KdbxException or CryptographicException or OperationCanceledException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException;
    private static KpcCommitResult Deferred(string code) => new(KpcCommitStatus.Deferred, Diagnostic: code);
    private static KpcCommitResult Conflict(string code) => new(KpcCommitStatus.Conflict, Diagnostic: code);

    internal KpcCommitResult EnsureIdentity(CompositeKey key, IReadOnlyCollection<Guid> entries, CancellationToken ct = default)
    {
        lock (Gate)
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                if (_binding.Metadata.Unavailable) return Conflict("session.metadata-unavailable");
                if (entries.Count == 0 || entries.Count > KpcMetadataCodec.MaxRecords || entries.Contains(Guid.Empty)) return Conflict("session.entries");
                var requested = entries.Distinct().ToArray();
                var fresh = KpcMetadataCommit.ReadFresh(_binding.Source, key, _binding.Root, ct);
                if (!Matches(fresh)) return Conflict("session.source-identity");
                if (requested.Any(id => !fresh.EntryIds.Contains(id))) return Conflict("session.entry-missing");
                // Never overwrite or implicitly execute an unresolved operation.
                if (_store.Read(_binding.Source) is not null) return Deferred("session.pending-exists");
                var existing = fresh.State;
                var assigned = existing?.Records.Where(r => r.RecordId.HasValue).Select(r => r.EntryUuid).ToHashSet();
                if (existing is not null && assigned is not null && requested.All(assigned.Contains))
                { _confirmed = existing; return new(KpcCommitStatus.Verified, existing); }
                var next = KpcMetadataMutations.EnsureRecords(existing ?? KpcMetadataState.Create(_binding.Root), requested, Guid.NewGuid());
                var delta = KpcPendingChanges.Create(_binding.Source, existing, next, fresh.FileHash, KpcPendingPhase.Ready);
                ct.ThrowIfCancellationRequested();
                _store.Save(delta);
                return Commit(key, ct);
            }
            catch (Exception ex) when (IsExpected(ex)) { return Deferred("session.prepare/" + ex.GetType().Name); }
        }
    }
    private static bool IdentityOnly(KpcPendingDelta delta) => delta.Phase == KpcPendingPhase.Ready &&
        delta.BeforeMigrated == delta.AfterMigrated && delta.Revisions.Length == 0 && delta.Cards.Length == 0 &&
        delta.Records.Length > 0 && delta.Records.All(c => c.Before?.RecordId is null && c.After?.RecordId is not null &&
            // Identity allocation preserves the ordinary state. Compare via the
            // same validated canonical record representation, not reference equality.
            SameOrdinary(c.Before, c.After));
    private static bool SameOrdinary(KpcStateRecord? before, KpcStateRecord? after)
    {
        var a = before?.Ordinary; var b = after?.Ordinary;
        if (a is null || b is null) return a is null && b is null;
        return a.Tracked == b.Tracked && a.TotalParts == b.TotalParts && a.LastUtcSeconds == b.LastUtcSeconds &&
            a.Count == b.Count && a.Evidence == b.Evidence && a.PrintedParts.SequenceEqual(b.PrintedParts) &&
            (a.Verification is null ? b.Verification is null : b.Verification is not null && a.Verification.AsSpan().SequenceEqual(b.Verification));
    }
    internal KpcCommitResult RetryIdentity(CompositeKey key, CancellationToken ct = default)
    {
        lock (Gate)
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                var pending = _store.Read(_binding.Source);
                if (pending is null) return Deferred("session.pending-absent");
                if (!IdentityOnly(pending)) return Conflict("session.pending-not-identity");
                var fresh = KpcMetadataCommit.ReadFresh(_binding.Source, key, _binding.Root, ct);
                if (!Matches(fresh, pending) || (_confirmed is null && !_binding.MatchesInitial(pending)))
                    return Conflict("session.source-identity");
                if (pending.Records.Any(c => !fresh.EntryIds.Contains(c.Id))) return Conflict("session.entry-missing");
                return Commit(key, ct);
            }
            catch (Exception ex) when (IsExpected(ex)) { return Deferred("session.retry/" + ex.GetType().Name); }
        }
    }
    private KpcCommitResult Commit(CompositeKey key, CancellationToken ct)
    {
        if (_access is null) return Deferred("session.write-disabled");
        var result = KpcMetadataCommit.CommitStored(_binding.Source, _backup, key, _store, _access, ct);
        if (result.Status == KpcCommitStatus.Verified && result.State is { } state) _confirmed = state;
        return result;
    }
}
