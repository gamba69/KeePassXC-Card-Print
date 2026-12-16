using System.Security.Cryptography;
using KeePassXC.Kdbx;

namespace KeePassXCCardPrint.Services;

internal static partial class KpcMetadataCommit
{
    // Explicit destructive operation, not a print outcome. Require an exact
    // authenticated metadata state and no unfinished replacement. Reuse the
    // same writer gate, candidate, path policy, encrypted backup and verification.
    // On uncertainty preserve the actual prior bytes; never roll back blindly.
    internal static KpcCommitResult Clear(string source, string backup, CompositeKey key,
        KpcMetadataState expected, Action<KpcCommitStep>? fault = null)
    {
        if (!Gate.Wait(0)) return new(KpcCommitStatus.Deferred, Diagnostic: "writer.busy");
        string? candidate = null;
        bool attempted = false, owned = false;
        string stage = "clear.access";
        try
        {
            source = Path.GetFullPath(source); backup = Path.GetFullPath(backup);
            string inflight = backup + ".inflight";
            CheckPaths(source, backup);
            if (File.Exists(inflight)) return new(KpcCommitStatus.Uncertain, Diagnostic: "clear.inflight");
            stage = "clear.source";
            var before = ReadFresh(source, key, expected.RootUuid);
            if (before.State is null || !SameState(before.State, expected))
                return new(KpcCommitStatus.Conflict, Diagnostic: "clear.source-state-changed");
            stage = "clear.prepare";
            candidate = Path.Combine(Path.GetDirectoryName(source)!, ".kpc-meta-" + Guid.NewGuid().ToString("N") + ".tmp");
            var hash = KpcMetadataStateCandidate.Prepare(source, candidate, key, expected.RootUuid, before.Encoded, null);
            owned = true;
            if (!CryptographicOperations.FixedTimeEquals(hash, before.FileHash))
                return new(KpcCommitStatus.Conflict, Diagnostic: "clear.source-changed");
            var prepared = ReadFresh(candidate, key, expected.RootUuid);
            KpcMetadataCodec.Require(prepared.State is null && prepared.Encoded is null);
            fault?.Invoke(KpcCommitStep.Prepared); fault?.Invoke(KpcCommitStep.BeforeReplace);
            stage = "clear.final-check";
            CheckPaths(source, backup);
            if (File.Exists(inflight) || !CryptographicOperations.FixedTimeEquals(HashFile(source, default), before.FileHash))
                return new(KpcCommitStatus.Conflict, Diagnostic: "clear.source-changed");
            stage = "clear.replace"; attempted = true;
            fault?.Invoke(KpcCommitStep.Replacing);
            try { File.Replace(candidate, source, inflight, ignoreMetadataErrors: false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (!File.Exists(inflight) && File.Exists(candidate) &&
                    CryptographicOperations.FixedTimeEquals(HashFile(source, default), before.FileHash) &&
                    CryptographicOperations.FixedTimeEquals(HashFile(candidate, default), prepared.FileHash))
                    return new(KpcCommitStatus.Deferred, Diagnostic: Failure("clear.replace-blocked", ex));
                throw;
            }
            fault?.Invoke(KpcCommitStep.AfterReplace);
            stage = "clear.verify";
            var actual = ReadFresh(source, key, expected.RootUuid);
            KpcMetadataCodec.Require(actual.State is null && actual.Encoded is null &&
                CryptographicOperations.FixedTimeEquals(actual.FileHash, prepared.FileHash) &&
                CryptographicOperations.FixedTimeEquals(HashFile(inflight, default), before.FileHash));
            fault?.Invoke(KpcCommitStep.Verified);
            stage = "clear.backup";
            RotateBackup(source, backup, inflight, actual.FileHash, before.FileHash, LocalAccess, default);
            fault?.Invoke(KpcCommitStep.BackupRotated);
            KpcMetadataCodec.Require(CryptographicOperations.FixedTimeEquals(HashFile(backup, default), before.FileHash) &&
                CryptographicOperations.FixedTimeEquals(HashFile(source, default), actual.FileHash));
            return new(KpcCommitStatus.Verified, EncodedBytes: 0);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            CryptographicException or KdbxException or ArgumentException or InvalidOperationException)
        { return new(attempted ? KpcCommitStatus.Uncertain : KpcCommitStatus.Deferred, Diagnostic: Failure(stage, ex)); }
        finally
        {
            try { if (owned && candidate is not null) File.Delete(candidate); }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
            Gate.Release();
        }
    }
}
