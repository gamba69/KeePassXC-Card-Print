using System.Security.Cryptography;

namespace KeePassXCCardPrint.Services;

internal sealed partial class KpcOutputTracking
{
    private bool ManagementBinding(KpcFreshMetadata fresh)
    {
        // Do not infer identity from a root UUID alone. An established database
        // may have changed in KeePassXC; an uninitialized database must match
        // the last authenticated encrypted snapshot exactly.
        return _confirmed is { } state ? fresh.State?.DatabaseId == state.DatabaseId :
            fresh.State is null && CryptographicOperations.FixedTimeEquals(fresh.FileHash, _hash);
    }
    internal KpcCommitResult ImportLegacy(PrintTrackingData? data, bool ownershipConfirmed)
    {
        lock (_gate)
        {
            if (_closed || _active is not null || _binding.Metadata.Unavailable) return Fail("management.busy-or-unavailable");
            try
            {
                if (!ownershipConfirmed || _store.LegacyBlocked(_binding.Root)) return Fail("legacy.blocked", KpcCommitStatus.Conflict);
                if (data is null) return Fail("legacy.absent");
                if (Pending() is not null) return Fail("management.resolve-pending-first");
                if (File.Exists(_backup + ".inflight")) return Fail("management.inflight", KpcCommitStatus.Uncertain);
                var fresh = KpcMetadataCommit.ReadFresh(_binding.Source, _key, _binding.Root);
                if (!ManagementBinding(fresh)) return Fail("management.source-identity", KpcCommitStatus.Conflict);
                if (fresh.State?.Migrated == true) return Fail("legacy.already-imported", KpcCommitStatus.Conflict);
                var next = KpcLegacyImport.Import(fresh.State ?? KpcMetadataState.Create(_binding.Root), data, fresh.EntryIds, true);
                _store.Save(KpcPendingChanges.Create(_binding.Source, fresh.State, next, fresh.FileHash, KpcPendingPhase.Ready));
                _confirmed = fresh.State; _hash = fresh.FileHash; Effective = next; HasPending = true;
                return RetryCore();
            }
            catch (Exception ex) when (Expected(ex)) { return Fail("legacy.import/" + ex.GetType().Name); }
        }
    }

    // The decision applies only to the exact slot observed by this session. A
    // failed replacement may have changed the real source: keep all evidence
    // and require recovery of the encrypted backup before discarding anything.
    internal KpcCommitResult ResolvePending(bool acceptObserved)
    {
        lock (_gate)
        {
            if (_closed || _active is not null || _binding.Metadata.Unavailable) return Fail("management.busy-or-unavailable");
            try
            {
                var pending = Pending();
                if (pending is null) return Fail("pending.absent");
                if (File.Exists(_backup + ".inflight")) return Fail("management.inflight", KpcCommitStatus.Uncertain);
                var fresh = KpcMetadataCommit.ReadFresh(_binding.Source, _key, _binding.Root);
                bool bound = fresh.State is { } persisted ? persisted.DatabaseId == pending.Database :
                    pending.BaseCommit is null && pending.InitialFileHash == Convert.ToHexString(fresh.FileHash);
                bool sessionBound = ManagementBinding(fresh) || (_confirmed is null && _binding.MatchesInitial(pending) &&
                    fresh.State?.LastCommit == pending.Commit);
                if (pending.Root != _binding.Root || !bound || !sessionBound) return Fail("management.source-identity", KpcCommitStatus.Conflict);
                // A matching durable commit is replay verification, not a new
                // user decision. Never delete an already-applied but unverified slot.
                if (fresh.State?.LastCommit == pending.Commit) return RetryCore();
                KpcPendingDelta? keep = pending.Phase == KpcPendingPhase.Reserved ? pending.ReservedPrior : null;
                if (acceptObserved)
                {
                    if (pending.Phase != KpcPendingPhase.Reserved || !pending.ObservedOutput)
                        return Fail("pending.no-checkpoint", KpcCommitStatus.Uncertain);
                    keep = pending with { Phase = KpcPendingPhase.Ready, ReservedPrior = null, ObservedOutput = false };
                }
                KpcMetadataState? target = fresh.State;
                if (keep is not null)
                {
                    target = KpcPendingChanges.Reconcile(keep, _binding.Source, _binding.Root, fresh.State, fresh.FileHash, out bool replay);
                    KpcMetadataCodec.Require(!replay);
                    _store.ReplaceOutput(pending, keep);
                }
                else _store.DiscardExact(pending);
                _confirmed = fresh.State; _hash = fresh.FileHash; Effective = target;
                SavedEncodedBytes = fresh.Encoded?.Length ?? 0;
                HasPending = keep is not null; CanAcceptCheckpoint = false;
                _pendingConflict = false;
                return keep is null ? Status = new(KpcCommitStatus.Verified, _confirmed) : RetryCore();
            }
            catch (Exception ex) when (Expected(ex)) { return Fail("pending.resolve/" + ex.GetType().Name, KpcCommitStatus.Conflict); }
        }
    }

    internal KpcCommitResult ClearPrintData()
    {
        lock (_gate)
        {
            if (_closed || _active is not null || _binding.Metadata.Unavailable) return Fail("management.busy-or-unavailable");
            try
            {
                if (Pending() is not null) return Fail("management.resolve-pending-first");
                if (File.Exists(_backup + ".inflight")) return Fail("management.inflight", KpcCommitStatus.Uncertain);
                var fresh = KpcMetadataCommit.ReadFresh(_binding.Source, _key, _binding.Root);
                if (!ManagementBinding(fresh) || (_confirmed is not null && (fresh.State is null ||
                    !KpcMetadataCodec.EncodeRaw(_confirmed).AsSpan().SequenceEqual(KpcMetadataCodec.EncodeRaw(fresh.State)))))
                    return Fail("clear.source-state-changed", KpcCommitStatus.Conflict);
                // Fail closed before changing KDBX if the legacy veto cannot be
                // written. A failed clear may leave this veto, but never lose data.
                _store.BlockLegacy(_binding.Root); LegacyImportBlocked = true;
                if (fresh.State is not null)
                {
                    var result = KpcMetadataCommit.Clear(_binding.Source, _backup, _key, fresh.State);
                    if (result.Status != KpcCommitStatus.Verified) return Status = result;
                }
                var cleared = KpcMetadataCommit.ReadFresh(_binding.Source, _key, _binding.Root);
                if (cleared.State is not null || File.Exists(_backup + ".inflight"))
                    return Fail("clear.source-changed-after", KpcCommitStatus.Uncertain);
                _confirmed = Effective = null; _hash = cleared.FileHash; SavedEncodedBytes = 0;
                HasPending = false; CanAcceptCheckpoint = false; _pendingConflict = false; Freshness.ResetArchiveIdentity();
                return Status = new(KpcCommitStatus.Verified, EncodedBytes: 0);
            }
            catch (Exception ex) when (Expected(ex)) { return Fail("clear.verify/" + ex.GetType().Name, KpcCommitStatus.Uncertain); }
        }
    }
}
