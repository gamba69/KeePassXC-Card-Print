using System.Buffers.Binary;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using KeePassXCCardPrint.Models;

namespace KeePassXCCardPrint.Services;

internal enum KpcFreshness { Unknown, Current, Stale, Deleted }

// A random local key, independent of KDBX credentials and archive encryption.
// The existing 32-byte field holds an 8-byte key identifier and a 24-byte
// HMAC-SHA256 tag. The identifier is derived from random key material only.
// No unkeyed digest of any record or envelope is persisted.
internal sealed class KpcVerificationKey : IDisposable
{
    internal const int KeyIdBytes = 8;
    private static readonly byte[] Entropy = "KeePassXCCardPrint/verification/v1"u8.ToArray();
    private static readonly object Gate = new();
    private byte[]? _key;
    private readonly byte[] _id;
    internal KpcVerificationKey(ReadOnlySpan<byte> key)
    {
        if (key.Length != 32) throw new CryptographicException("Invalid verification key.");
        _key = key.ToArray();
        byte[] digest = SHA256.HashData(key);
        try { _id = digest[..KeyIdBytes]; }
        finally { CryptographicOperations.ZeroMemory(digest); }
    }
    internal byte[] KeyId => _id.ToArray();
    internal static bool SameKey(byte[]? tag, byte[]? id) => tag is { Length: 32 } && id is { Length: KeyIdBytes } &&
        CryptographicOperations.FixedTimeEquals(tag.AsSpan(0, KeyIdBytes), id);
    internal static KpcFreshness Compare(byte[]? saved, byte[]? current)
    {
        if (saved is not { Length: 32 } || current is not { Length: 32 } ||
            !CryptographicOperations.FixedTimeEquals(saved.AsSpan(0, KeyIdBytes), current.AsSpan(0, KeyIdBytes)))
            return KpcFreshness.Unknown;
        return CryptographicOperations.FixedTimeEquals(saved, current) ? KpcFreshness.Current : KpcFreshness.Stale;
    }
    private IncrementalHash Start(string domain, Guid root, Guid entry, Guid? revision = null)
    {
        var key = _key ?? throw new ObjectDisposedException(nameof(KpcVerificationKey));
        var h = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key);
        AddString(h, domain); Add(h, root.ToByteArray(bigEndian: true)); Add(h, entry.ToByteArray(bigEndian: true));
        if (revision is Guid id) Add(h, id.ToByteArray(bigEndian: true));
        return h;
    }
    private static void Add(IncrementalHash h, ReadOnlySpan<byte> data)
    {
        Span<byte> length = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        h.AppendData(length); h.AppendData(data);
    }
    private static void AddInt(IncrementalHash h, int value)
    {
        Span<byte> bytes = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(bytes, value); Add(h, bytes);
    }
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static void AddString(IncrementalHash h, string value)
    {
        byte[] bytes = Utf8.GetBytes(value);
        try { Add(h, bytes); } finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    private byte[] Finish(IncrementalHash h)
    {
        byte[] mac = h.GetHashAndReset();
        try
        {
            byte[] result = new byte[32]; _id.CopyTo(result, 0);
            mac.AsSpan(0, 32 - KeyIdBytes).CopyTo(result.AsSpan(KeyIdBytes)); return result;
        }
        finally { CryptographicOperations.ZeroMemory(mac); }
    }
    // Ordinary verification covers the immutable printable source projection,
    // not UI selection, volatile timestamps, printer settings or layout. Hidden
    // field changes may conservatively invalidate a card; no cross-job union.
    internal byte[] Ordinary(Guid root, VaultRecord record)
    {
        using var h = Start("KPC/ordinary-source/v1", root, record.Uuid);
        foreach (string s in new[] { record.Group, record.Title, record.UserName, record.Password, record.Url, record.Notes }) AddString(h, s);
        AddInt(h, record.AdditionalUrls.Length);
        foreach (string s in record.AdditionalUrls) AddString(h, s);
        AddInt(h, record.AdditionalUrlCandidateCount);
        AddInt(h, record.AdditionalFields.Count);
        foreach (var pair in record.AdditionalFields.OrderBy(x => x.Key, StringComparer.Ordinal))
        { AddString(h, pair.Key); AddString(h, pair.Value); }
        AddInt(h, record.IconId); Add(h, record.CustomIconUuid.ToByteArray(bigEndian: true));
        AddInt(h, record.CustomIconPng is null ? 0 : 1);
        if (record.CustomIconPng is { } icon) Add(h, icon);
        AddInt(h, record.GroupIconId); Add(h, record.GroupCustomIconUuid.ToByteArray(bigEndian: true));
        AddInt(h, record.HasAttachments ? 1 : 0);
        return Finish(h);
    }
    // Domain and identity are bound to the exact CBOR before compression and
    // sealing. This is NOT an authorization to reuse a nonce or reproduce bytes.
    internal byte[] Archive(Guid database, Guid entry, Guid revision, ReadOnlySpan<byte> raw)
    {
        using var h = Start("KPC/archive-cbor/v1", database, entry, revision);
        Add(h, raw); return Finish(h);
    }
    internal static KpcVerificationKey? TryLocal(bool create)
    {
        if (!OperatingSystem.IsWindows()) return null;
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(local) || !Path.IsPathFullyQualified(local)) return null;
        return TryOpen(Path.Combine(local, "KeePassXCCardPrint-Verification-v1"), create);
    }
    [SupportedOSPlatform("windows")]
    internal static KpcVerificationKey? TryOpen(string directory, bool create)
    {
        try
        {
            lock (Gate)
            {
                directory = Path.GetFullPath(directory);
                var info = new DirectoryInfo(directory);
                for (DirectoryInfo? p = info; p is not null; p = p.Parent)
                    if (p.Exists && (p.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0) return null;
                if (!info.Exists && !create) return null;
                using var identity = WindowsIdentity.GetCurrent();
                var user = identity.User ?? throw new UnauthorizedAccessException("Verification owner unavailable.");
                var acl = new DirectorySecurity();
                acl.SetOwner(user); acl.SetAccessRuleProtection(true, false);
                acl.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                if (!info.Exists) info.Create(acl); else info.SetAccessControl(acl);
                if ((File.GetAttributes(directory) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0) return null;
                string path = Path.Combine(directory, "verification.key.bin");
                if (!File.Exists(path))
                {
                    if (!create) return null;
                    byte[] secret = RandomNumberGenerator.GetBytes(32);
                    string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        byte[] protectedBytes = ProtectedData.Protect(secret, Entropy, DataProtectionScope.CurrentUser);
                        using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        { stream.Write(protectedBytes); stream.Flush(flushToDisk: true); }
                        // Another process may have created the key. Never overwrite it.
                        try { File.Move(temp, path); }
                        catch (IOException) when (File.Exists(path)) { }
                    }
                    finally { CryptographicOperations.ZeroMemory(secret); File.Delete(temp); }
                }
                if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Directory)) != 0) return null;
                byte[] encrypted = ConfigurationFile.ReadAllBytes(path, 65536);
                byte[] raw = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
                try { return raw.Length == 32 ? new KpcVerificationKey(raw) : null; }
                finally { CryptographicOperations.ZeroMemory(raw); }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException or InvalidOperationException or System.Security.SecurityException)
        { return null; } // unavailable/corrupt key: unknown; never replace a corrupt key
    }
    public void Dispose()
    {
        var key = Interlocked.Exchange(ref _key, null);
        if (key is not null) CryptographicOperations.ZeroMemory(key);
    }
}
