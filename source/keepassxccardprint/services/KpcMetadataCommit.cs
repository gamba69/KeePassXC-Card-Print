using System.Runtime.Versioning;
using System.Security.Cryptography;
using KeePassXC.Kdbx;

namespace KeePassXCCardPrint.Services;

internal enum KpcCommitStatus { Verified, Deferred, Conflict, Uncertain }
internal enum KpcCommitStep { Prepared, BeforeReplace, Replacing, AfterReplace, Verified, BackupRotated }
// Fixed stage codes and exception type/HRESULT only: never exception messages,
// paths, metadata values or hashes in diagnostics.
internal sealed record KpcCommitResult(KpcCommitStatus Status, KpcMetadataState? State = null, string? Diagnostic = null, int? EncodedBytes = null);
internal sealed record KpcFreshMetadata(string? Encoded, KpcMetadataState? State, byte[] FileHash, IReadOnlySet<Guid> EntryIds);

// A caller can deny writes (e.g. a read-only mode). The default local policy
// is best-effort optimistic concurrency, not external writer exclusion.
// Hash plus File.Replace is NOT compare-and-swap.
internal interface IKpcQualifiedOfflineAccess
{
    bool Allows(string source, string backup);
}

[SupportedOSPlatform("windows")]
internal static partial class KpcMetadataCommit
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    // Keep the existing supported local-path guards. A running KeePassXC or
    // sync process is not a reason to deny a write. No process polling or TxF.
    private sealed class LocalWriteAccess : IKpcQualifiedOfflineAccess
    {
        public bool Allows(string source, string backup)
        {
            CheckPaths(source, backup);
            return true;
        }
    }
    internal static IKpcQualifiedOfflineAccess LocalAccess { get; } = new LocalWriteAccess();
    private const string SourceChanged = "source.changed-before-replace";
    private static byte[] Hash(FileStream stream, CancellationToken ct)
    {
        KpcMetadataCodec.Require(stream.Length <= new KdbxResourceLimits().MaxFileBytes);
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[65536];
        int n; while ((n = stream.Read(buffer)) != 0) { ct.ThrowIfCancellationRequested(); h.AppendData(buffer, 0, n); }
        return h.GetHashAndReset();
    }
    private static byte[] HashFile(string path, CancellationToken ct)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Hash(file, ct);
    }
    internal static KpcFreshMetadata ReadFresh(string path, CompositeKey key, Guid root, CancellationToken ct = default)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var hash = Hash(file, ct);
        using var db = KdbxDatabase.OpenWithKey(path, key, ct);
        KpcMetadataCodec.Require(db.RootGroup.Uuid == root);
        string? value = KpcMetadataStateCandidate.ReadValue(root, db.Metadata.CustomData, ct);
        var entries = new HashSet<Guid>();
        var groups = new Stack<Group>(); groups.Push(db.RootGroup);
        Guid? recycle = db.GetRecycleBin()?.Uuid;
        while (groups.TryPop(out var group))
        {
            ct.ThrowIfCancellationRequested();
            if (group.Uuid == recycle) continue;
            foreach (var entry in group.Entries) entries.Add(entry.Uuid);
            foreach (var child in group.Groups) groups.Push(child);
        }
        return new(value, value is null ? null : KpcMetadataCodec.Decode(value, root, ct), hash, entries);
    }
    private static bool SameState(KpcMetadataState a, KpcMetadataState b) =>
        KpcMetadataCodec.EncodeRaw(a).AsSpan().SequenceEqual(KpcMetadataCodec.EncodeRaw(b));
    private static void PlainPath(string path, bool mustExist)
    {
        // Reject common alias/placeholder paths. This is only an additional
        // guard, not proof against hard links or another process replacing files.
        var directory = new DirectoryInfo(Path.GetDirectoryName(path)!);
        for (DirectoryInfo? d = directory; d is not null; d = d.Parent)
            KpcMetadataCodec.Require((d.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) == 0);
        if (mustExist || File.Exists(path))
            KpcMetadataCodec.Require((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Directory)) == 0);
    }
    private static void CheckPaths(string source, string backup)
    {
        string? root = Path.GetPathRoot(source);
        KpcMetadataCodec.Require(root is not null && !root.StartsWith("\\\\", StringComparison.Ordinal) &&
            KpcPendingChanges.SamePath(Path.GetDirectoryName(source)!, Path.GetDirectoryName(backup)!) &&
            !KpcPendingChanges.SamePath(source, backup) && !KpcPendingChanges.SamePath(source, backup + ".inflight"));
        var drive = new DriveInfo(root!);
        KpcMetadataCodec.Require(drive.DriveType == DriveType.Fixed && drive.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase));
        PlainPath(source, true); PlainPath(backup, false); PlainPath(backup + ".inflight", false);
    }
    private static string Failure(string stage, Exception ex)
    {
        // Only invariant codes attached by our validators; do not expose raw
        // exception messages, paths, metadata, or source fingerprints.
        var code = ex.Data["KpcMetadataInvariant"] as string;
        var suffix = code is { Length: > 0 and <= 120 } && code.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')
            ? "/" + code : "";
        return $"{stage}/{ex.GetType().Name}/0x{unchecked((uint)ex.HResult):X8}{suffix}";
    }

    // Antivirus/indexers can briefly hold either encrypted backup file open.
    // Retry only sharing/lock violations, under the same local path policy and
    // exact byte checks. Never delete an existing backup to make a move succeed.
    private static void RotateBackup(string source, string backup, string inflight,
        byte[] sourceHash, byte[] priorHash, IKpcQualifiedOfflineAccess access, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            KpcMetadataCodec.Require(access.Allows(source, backup));
            CheckPaths(source, backup);
            KpcMetadataCodec.Require(CryptographicOperations.FixedTimeEquals(HashFile(source, ct), sourceHash) &&
                CryptographicOperations.FixedTimeEquals(HashFile(inflight, ct), priorHash));
            try { File.Move(inflight, backup, overwrite: true); return; }
            catch (IOException ex) when (attempt < 3 && ((uint)ex.HResult is 0x80070020u or 0x80070021u))
            {
                if (ct.WaitHandle.WaitOne(50 << attempt)) ct.ThrowIfCancellationRequested();
            }
        }
    }
    // Read the durable slot instead of trusting an in-memory copy. The caller
    // serializes reservation/print/outcome operations; this method does not
    // execute a print effect or turn an uncertain output into a ready result.
    internal static KpcCommitResult CommitStored(string source, string backup, CompositeKey key,
        KpcPendingStore store, IKpcQualifiedOfflineAccess? access, CancellationToken ct = default,
        Action<KpcCommitStep>? fault = null)
    {
        KpcPendingDelta? pending;
        try { pending = store.Read(source); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            CryptographicException or System.Text.Json.JsonException or ArgumentException or InvalidOperationException)
        { return new(KpcCommitStatus.Deferred, Diagnostic: Failure("pending.read", ex)); }
        if (pending is null) return new(KpcCommitStatus.Deferred, Diagnostic: "pending.absent");
        // Persist the exact prior encrypted fingerprint before crossing the
        // replace boundary. A crash or observed late race must not make an
        // unrelated prior file look like the verified backup on replay.
        KpcPendingDelta durable = pending;
        var result = Commit(source, backup, key, pending, access, ct, fault, hash =>
        {
            var pinned = durable with { PreparedFileHash = Convert.ToHexString(hash) };
            store.PinForCommit(durable, pinned);
            durable = pinned;
        }, () =>
        {
            // A pin inherited from a previous invocation might describe an
            // interrupted replacement. Only release our newly created pin.
            if (pending.PreparedFileHash is null && durable.PreparedFileHash is not null)
                store.ReleaseUnattemptedPin(durable);
        });
        if (result.Status != KpcCommitStatus.Verified || result.State is null) return result;
        try { store.RemoveVerified(durable, result.State); return result; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            CryptographicException or System.Text.Json.JsonException or ArgumentException or InvalidOperationException)
        { return new(KpcCommitStatus.Uncertain, Diagnostic: Failure("pending.remove-verified", ex)); }
    }
    // The caller owns the reserved backup name in the source directory. A
    // failed/incomplete operation retains the previous backup and inflight copy.
    // No blind rollback: a new source might have appeared after the replacement.
    internal static KpcCommitResult Commit(string source, string backup, CompositeKey key, KpcPendingDelta pending,
        IKpcQualifiedOfflineAccess? access, CancellationToken ct = default, Action<KpcCommitStep>? fault = null,
        Action<byte[]>? pinPrior = null, Action? releasePin = null)
    {
        // Only a proven pre-replacement source change gets one fresh attempt.
        // No retry loop on locks, credentials, conflicts or uncertain writes.
        try { if (!Gate.Wait(0, ct)) return new(KpcCommitStatus.Deferred, Diagnostic: "writer.busy"); }
        catch (OperationCanceledException) { return new(KpcCommitStatus.Deferred); }
        try
        {
            var result = CommitAttempt(source, backup, key, pending, access, ct, fault, pinPrior);
            if (result.Status == KpcCommitStatus.Deferred && result.Diagnostic == SourceChanged && !ct.IsCancellationRequested)
                result = CommitAttempt(source, backup, key, pending, access, ct, fault, pinPrior);
            // Deferred means no observed replacement; Uncertain must retain
            // the pinned prior fingerprint. Release under the writer gate, not
            // after another worker could start replacing the same source.
            if (result.Status == KpcCommitStatus.Deferred && releasePin is not null)
            {
                try { releasePin(); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                    CryptographicException or System.Text.Json.JsonException or ArgumentException or InvalidOperationException)
                { return new(KpcCommitStatus.Uncertain, Diagnostic: Failure("pending.release-pin", ex)); }
            }
            return result;
        }
        finally { Gate.Release(); }
    }

    private static KpcCommitResult CommitAttempt(string source, string backup, CompositeKey key, KpcPendingDelta pending,
        IKpcQualifiedOfflineAccess? access, CancellationToken ct, Action<KpcCommitStep>? fault, Action<byte[]>? pinPrior)
    {
        if (access is null || pending.Phase != KpcPendingPhase.Ready || ct.IsCancellationRequested) return new(KpcCommitStatus.Deferred);
        source = Path.GetFullPath(source); backup = Path.GetFullPath(backup);
        if (!KpcPendingChanges.SamePath(pending.Source, source)) return new(KpcCommitStatus.Conflict);
        string? candidate = null;
        bool attempted = false, candidateOwned = false;
        string stage = "access";
        KpcCommitResult Stop(KpcCommitStatus status, string reason) => new(status, Diagnostic: reason);
        try
        {
            if (!access.Allows(source, backup)) return Stop(KpcCommitStatus.Deferred, "access.denied");
            stage = "paths"; CheckPaths(source, backup);
            stage = "source.read"; var current = ReadFresh(source, key, pending.Root, ct);
            KpcMetadataState target;
            bool replay;
            // New identities must belong to entries still present in the actual source.
            // An existing archived identity may outlive its deleted entry.
            if (pending.Records.Any(c => c.Before?.RecordId is null && c.After?.RecordId is not null &&
                !current.EntryIds.Contains(c.Id))) return Stop(KpcCommitStatus.Conflict, "source.entry-missing");
            stage = "source.reconcile";
            try { target = KpcPendingChanges.Reconcile(pending, source, pending.Root, current.State, current.FileHash, out replay); }
            catch (InvalidDataException ex) { return Stop(KpcCommitStatus.Conflict, Failure(stage, ex)); }
            string inflight = backup + ".inflight";
            if (replay)
            {
                // A matching commit marker alone is not sufficient: recover the
                // interrupted backup rotation only from a verified prior state.
                attempted = true;
                // Fix the selected recovery path for the whole attempt. Do not
                // switch silently between a verified inflight and another backup.
                bool rotate = File.Exists(inflight);
                string priorPath = rotate ? inflight : backup;
                if (!File.Exists(priorPath)) return Stop(KpcCommitStatus.Uncertain, "replay.prior-missing");
                stage = "replay.prior-read";
                var prior = ReadFresh(priorPath, key, pending.Root, ct);
                if (pending.PreparedFileHash is { } pinned &&
                    !string.Equals(pinned, Convert.ToHexString(prior.FileHash), StringComparison.Ordinal))
                    return Stop(KpcCommitStatus.Uncertain, "replay.prior-fingerprint-mismatch");
                stage = "replay.prior-reconcile";
                var expected = KpcPendingChanges.Reconcile(pending, source, pending.Root, prior.State, prior.FileHash, out bool priorReplay);
                if (priorReplay) return Stop(KpcCommitStatus.Uncertain, "replay.prior-already-applied");
                stage = "replay.compare-state";
                if (!SameState(target, expected)) return Stop(KpcCommitStatus.Uncertain, "replay.state-mismatch");
                if (!access.Allows(source, backup)) return Stop(KpcCommitStatus.Uncertain, "replay.access-withdrawn");
                stage = "replay.source-check";
                if (!CryptographicOperations.FixedTimeEquals(HashFile(source, ct), current.FileHash)) return Stop(KpcCommitStatus.Uncertain, "replay.source-changed");
                if (rotate)
                {
                    stage = "replay.rotate-backup";
                    RotateBackup(source, backup, inflight, current.FileHash, prior.FileHash, access, ct);
                }
                else if (File.Exists(inflight)) return Stop(KpcCommitStatus.Uncertain, "replay.inflight-appeared");
                stage = "replay.verify-backup";
                if (!CryptographicOperations.FixedTimeEquals(HashFile(backup, ct), prior.FileHash)) return Stop(KpcCommitStatus.Uncertain, "replay.backup-changed");
                stage = "replay.verify-source";
                if (!CryptographicOperations.FixedTimeEquals(HashFile(source, ct), current.FileHash)) return Stop(KpcCommitStatus.Uncertain, "replay.source-changed-after-rotation");
                return new(KpcCommitStatus.Verified, target, EncodedBytes: current.Encoded?.Length ?? 0);
            }
            if (File.Exists(inflight)) return Stop(KpcCommitStatus.Uncertain, "unexpected-inflight");
            stage = "candidate.prepare";
            candidate = Path.Combine(Path.GetDirectoryName(source)!, ".kpc-meta-" + Guid.NewGuid().ToString("N") + ".tmp");
            byte[] preparedFrom;
            try { preparedFrom = KpcMetadataStateCandidate.Prepare(source, candidate, key, pending.Root, current.Encoded, target, ct); }
            catch (InvalidDataException) when (!CryptographicOperations.FixedTimeEquals(HashFile(source, ct), current.FileHash))
            { return Stop(KpcCommitStatus.Deferred, SourceChanged); }
            candidateOwned = true;
            if (!CryptographicOperations.FixedTimeEquals(preparedFrom, current.FileHash)) return Stop(KpcCommitStatus.Deferred, SourceChanged);
            stage = "candidate.verify";
            var prepared = ReadFresh(candidate, key, pending.Root, ct);
            KpcMetadataCodec.Require(prepared.State is not null && SameState(target, prepared.State));
            stage = "before-replace";
            fault?.Invoke(KpcCommitStep.Prepared);
            fault?.Invoke(KpcCommitStep.BeforeReplace);
            ct.ThrowIfCancellationRequested();
            if (!access.Allows(source, backup)) return new(KpcCommitStatus.Deferred);
            CheckPaths(source, backup);
            if (File.Exists(inflight)) return Stop(KpcCommitStatus.Uncertain, "unexpected-inflight");
            stage = "pending.pin-prior";
            pinPrior?.Invoke(current.FileHash);
            stage = "source.final-check";
            if (!CryptographicOperations.FixedTimeEquals(HashFile(source, ct), current.FileHash))
                return Stop(KpcCommitStatus.Deferred, SourceChanged);
            ct.ThrowIfCancellationRequested();
            // This last hash is not CAS. Preserve the actual replaced bytes in
            // inflight, and verify them against the pinned prior fingerprint.
            // Never blindly restore a backup over a possibly newer source.
            attempted = true;
            stage = "replace";
            fault?.Invoke(KpcCommitStep.Replacing);
            try { File.Replace(candidate, source, inflight, ignoreMetadataErrors: false); }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) &&
                ((uint)ex.HResult is 0x80070020u or 0x80070021u or 0x80070005u or 0x80070497u))
            {
                // Windows may partially complete some replacement failures.
                // Defer only when all three paths prove no observed change.
                if (!File.Exists(inflight) && File.Exists(candidate) &&
                    CryptographicOperations.FixedTimeEquals(HashFile(source, ct), current.FileHash) &&
                    CryptographicOperations.FixedTimeEquals(HashFile(candidate, ct), prepared.FileHash))
                    return Stop(KpcCommitStatus.Deferred, Failure("replace.blocked", ex));
                throw;
            }
            stage = "after-replace";
            fault?.Invoke(KpcCommitStep.AfterReplace);
            stage = "verify-replacement";
            var committed = ReadFresh(source, key, pending.Root, ct);
            if (!CryptographicOperations.FixedTimeEquals(HashFile(inflight, ct), current.FileHash))
                return Stop(KpcCommitStatus.Uncertain, "replace.prior-fingerprint-mismatch");
            KpcMetadataCodec.Require(CryptographicOperations.FixedTimeEquals(committed.FileHash, prepared.FileHash) &&
                committed.State is not null && SameState(target, committed.State));
            fault?.Invoke(KpcCommitStep.Verified);
            if (!access.Allows(source, backup)) return new(KpcCommitStatus.Uncertain);
            stage = "rotate-backup";
            RotateBackup(source, backup, inflight, committed.FileHash, current.FileHash, access, ct);
            stage = "backup-rotated";
            fault?.Invoke(KpcCommitStep.BackupRotated);
            KpcMetadataCodec.Require(CryptographicOperations.FixedTimeEquals(HashFile(backup, ct), current.FileHash) &&
                CryptographicOperations.FixedTimeEquals(HashFile(source, ct), committed.FileHash));
            return new(KpcCommitStatus.Verified, committed.State, EncodedBytes: committed.Encoded?.Length ?? 0);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            KdbxException or CryptographicException or OperationCanceledException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException)
        { return Stop(attempted ? KpcCommitStatus.Uncertain : KpcCommitStatus.Deferred, Failure(stage, ex)); }
        finally
        {
            // Only the unique candidate created for this attempt is disposable.
            try { if (candidateOwned && candidate is not null) File.Delete(candidate); }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
