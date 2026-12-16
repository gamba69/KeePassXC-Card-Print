using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace KeePassXCCardPrint.Services;

// Dedicated local-only directory, outside the configurable/synchronized storage.
// DPAPI CurrentUser plus restrictive ACL; no plaintext temp files. One slot per
// path and at most one temporary slot. A reserved/uncertain output is NOT replayed.
[SupportedOSPlatform("windows")]
internal sealed class KpcPendingStore
{
    internal const int MaxPlainBytes = 4 * 1024 * 1024;
    internal const int MaxProtectedBytes = MaxPlainBytes + 65536;
    private static readonly object Gate = new();
    private static readonly byte[] Entropy = "KeePassXCCardPrint/pending/v1"u8.ToArray();
    private readonly string _directory;
    internal static KpcPendingStore Local() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KeePassXCCardPrint-Pending-v1"));
    // The supplied directory is dedicated to this store, not a shared directory.
    internal KpcPendingStore(string directory) => _directory = Path.GetFullPath(directory);
    private string Slot(string source) => Path.Combine(_directory,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(KpcPendingChanges.PathKey(source).ToUpperInvariant()))) + ".pending");
    private void EnsureDirectory()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new UnauthorizedAccessException("Pending owner unavailable.");
        var info = new DirectoryInfo(_directory);
        for (DirectoryInfo? parent = info; parent is not null; parent = parent.Parent)
            if (parent.Exists && (parent.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Pending path contains a reparse point.");
        var acl = new DirectorySecurity();
        acl.SetOwner(user); acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        if (!info.Exists) info.Create(acl); else info.SetAccessControl(acl);
        // Exists caches the missing-directory result. The ACL creation extension
        // does not invalidate that DirectoryInfo cache; Attributes can still be -1
        // (all flags, including ReparsePoint). Query the actual directory afresh.
        var attributes = File.GetAttributes(_directory);
        if ((attributes & FileAttributes.Directory) == 0) throw new IOException("Pending path is not a directory.");
        if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Pending directory is a reparse point.");
    }
    private static void CheckFile(string path)
    {
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Pending file is a reparse point.");
    }
    private KpcPendingDelta? ReadCore(string source)
    {
        string path = Slot(source); CheckFile(path);
        byte[] protectedBytes;
        try { protectedBytes = ConfigurationFile.ReadAllBytes(path, MaxProtectedBytes); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        byte[] raw = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
        try
        {
            KpcMetadataCodec.Require(raw.Length is > 0 and <= MaxPlainBytes);
            var value = JsonSerializer.Deserialize(raw, KpcPendingJson.Default.KpcPendingDelta) ?? throw new InvalidDataException("Pending state missing.");
            KpcPendingChanges.Validate(value);
            KpcMetadataCodec.Require(KpcPendingChanges.SamePath(value.Source, source));
            return value;
        }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }
    internal KpcPendingDelta? Read(string source)
    {
        lock (Gate) { EnsureDirectory(); return ReadCore(source); }
    }
    // The expected phase and commit are checked under the process-local gate.
    // A second output must not overwrite an unresolved reservation.
    internal void Save(KpcPendingDelta value, KpcPendingPhase? expectedPhase = null, KpcPendingDelta? expectedOutput = null,
        bool changePin = false)
    {
        KpcPendingChanges.Validate(value);
        lock (Gate)
        {
            EnsureDirectory(); var prior = ReadCore(value.Source);
            if (changePin)
                KpcMetadataCodec.Require(expectedOutput is { Phase: KpcPendingPhase.Ready } &&
                    SameSlot(prior, expectedOutput) && SameSlot(value, expectedOutput with { PreparedFileHash = value.PreparedFileHash }));
            else if (expectedOutput is not null)
                KpcMetadataCodec.Require(SameSlot(prior, expectedOutput) && expectedOutput.PreparedFileHash is null &&
                    expectedOutput.Phase is KpcPendingPhase.Ready or KpcPendingPhase.Reserved);
            else KpcMetadataCodec.Require(expectedPhase is null ? prior is null : prior is not null &&
                prior.Commit == value.Commit && prior.Database == value.Database && prior.Root == value.Root &&
                prior.BaseCommit == value.BaseCommit && prior.InitialFileHash == value.InitialFileHash && prior.Phase == expectedPhase &&
                ((prior.Phase is KpcPendingPhase.Reserved or KpcPendingPhase.Uncertain) && value.Phase != KpcPendingPhase.Reserved ||
                 prior.Phase == KpcPendingPhase.Ready && value.Phase == KpcPendingPhase.Ready && value.PreparedFileHash is not null &&
                 // Ready-to-Ready may change only the fingerprint of the
                 // source prepared for this exact already durable operation.
                 JsonSerializer.SerializeToUtf8Bytes(prior with { PreparedFileHash = value.PreparedFileHash }, KpcPendingJson.Default.KpcPendingDelta)
                     .AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(value, KpcPendingJson.Default.KpcPendingDelta))));
            byte[] raw = JsonSerializer.SerializeToUtf8Bytes(value, KpcPendingJson.Default.KpcPendingDelta);
            try
            {
                KpcMetadataCodec.Require(raw.Length <= MaxPlainBytes);
                byte[] bytes = ProtectedData.Protect(raw, Entropy, DataProtectionScope.CurrentUser);
                KpcMetadataCodec.Require(bytes.Length <= MaxProtectedBytes);
                string path = Slot(value.Source), temp = path + ".tmp"; CheckFile(path); CheckFile(temp);
                // A leftover encrypted temp cannot authorize output. The old slot
                // still contains the reservation or the previous complete value.
                File.Delete(temp);
                try
                {
                    using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    { stream.Write(bytes); stream.Flush(flushToDisk: true); }
                    File.Move(temp, path, overwrite: prior is not null);
                }
                finally { File.Delete(temp); }
            }
            finally { CryptographicOperations.ZeroMemory(raw); }
        }
    }
    private static bool SameSlot(KpcPendingDelta? a, KpcPendingDelta? b) => a is null || b is null
        ? a is null && b is null
        : JsonSerializer.SerializeToUtf8Bytes(a, KpcPendingJson.Default.KpcPendingDelta).AsSpan().SequenceEqual(
            JsonSerializer.SerializeToUtf8Bytes(b, KpcPendingJson.Default.KpcPendingDelta));

    // Pin only the exact Ready payload that the writer reconciled. Checking
    // the commit and phase alone would permit an outdated payload to overwrite
    // a changed slot. The caller holds the writer gate; no payload may change.
    internal void PinForCommit(KpcPendingDelta expected, KpcPendingDelta pinned)
    {
        KpcMetadataCodec.Require(pinned.PreparedFileHash is not null);
        Save(pinned, expectedOutput: expected, changePin: true);
    }

    // Called only by the writer while it still holds its gate and has proved
    // that this invocation did not replace the source.
    internal void ReleaseUnattemptedPin(KpcPendingDelta expected)
    {
        KpcMetadataCodec.Require(expected.PreparedFileHash is not null);
        Save(expected with { PreparedFileHash = null }, expectedOutput: expected, changePin: true);
    }

    // Serialized output admission/outcome CAS. Only unpinned Ready and the
    // caller's exact Reserved slot may be changed; never erase an uncertain write.
    internal void ReplaceOutput(KpcPendingDelta? expected, KpcPendingDelta? replacement)
    {
        if (expected is null && replacement is null) return;
        string source = expected?.Source ?? replacement!.Source;
        lock (Gate)
        {
            EnsureDirectory();
            KpcMetadataCodec.Require(SameSlot(ReadCore(source), expected) &&
                (expected is null || expected.PreparedFileHash is null && expected.Phase is KpcPendingPhase.Ready or KpcPendingPhase.Reserved));
            if (replacement is null)
            {
                KpcMetadataCodec.Require(expected?.Phase == KpcPendingPhase.Reserved);
                File.Delete(Slot(source));
            }
            else
            {
                KpcMetadataCodec.Require(KpcPendingChanges.SamePath(replacement.Source, source) && replacement.PreparedFileHash is null &&
                    (expected is null || expected.Database == replacement.Database && expected.Root == replacement.Root &&
                     expected.BaseCommit == replacement.BaseCommit && expected.InitialFileHash == replacement.InitialFileHash));
                Save(replacement, expectedOutput: expected);
            }
        }
    }
    // An explicit clear must not resurrect old root-keyed JSON data. This is
    // a non-secret, local veto, never a second print register. The old root
    // cannot distinguish clones, so the veto conservatively covers all copies.
    private string LegacyVeto(Guid root) => Path.Combine(_directory, root.ToString("N") + ".no-legacy");
    internal bool LegacyBlocked(Guid root)
    {
        lock (Gate) { EnsureDirectory(); var path = LegacyVeto(root); CheckFile(path); return File.Exists(path); }
    }
    internal void BlockLegacy(Guid root)
    {
        lock (Gate)
        {
            EnsureDirectory(); var path = LegacyVeto(root); CheckFile(path);
            if (File.Exists(path)) return;
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.WriteByte(1); stream.Flush(flushToDisk: true);
        }
    }
    // Only the user-confirmed, authenticated session calls this after checking
    // source identity and absence of an inflight replacement. Exact slot CAS.
    internal void DiscardExact(KpcPendingDelta expected)
    {
        lock (Gate)
        {
            EnsureDirectory(); KpcMetadataCodec.Require(SameSlot(ReadCore(expected.Source), expected));
            File.Delete(Slot(expected.Source));
        }
    }
    // Only call after the writer has reopened and verified the actual committed
    // database and its backup. Never delete on an uncertain or deferred result.
    internal void RemoveVerified(KpcPendingDelta value, KpcMetadataState verified)
    {
        lock (Gate)
        {
            EnsureDirectory(); var prior = ReadCore(value.Source);
            KpcMetadataCodec.Require(prior is not null && prior.Commit == value.Commit && prior.Phase == KpcPendingPhase.Ready &&
                JsonSerializer.SerializeToUtf8Bytes(prior, KpcPendingJson.Default.KpcPendingDelta).AsSpan().SequenceEqual(
                    JsonSerializer.SerializeToUtf8Bytes(value, KpcPendingJson.Default.KpcPendingDelta)));
            _ = KpcPendingChanges.Reconcile(prior!, value.Source, verified.RootUuid, verified, new byte[32], out bool replay);
            KpcMetadataCodec.Require(replay);
            File.Delete(Slot(value.Source));
        }
    }
}
