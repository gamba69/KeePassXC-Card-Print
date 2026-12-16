using System.Runtime.Versioning;
using System.Security.Cryptography;
using KeePassXCCardPrint.Models;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.Testing;

[SupportedOSPlatform("windows")]
internal static class KpcFreshnessTests
{
    private static void Check(bool ok, string label) => TechnologyTests.Require(ok, "KPC verification: " + label);
    internal static void Run(string folder, Guid root, VaultRecord record, KpcVerificationKey verification)
    {
        using var vector = new KpcVerificationKey(Enumerable.Range(0, 32).Select(i => (byte)i).ToArray());
        Check(Convert.ToHexString(vector.Archive(Guid.Parse("00112233-4455-6677-8899-aabbccddeeff"),
            Guid.Parse("10213243-5465-7687-98a9-bacbdcedfe0f"), Guid.Parse("ffeeddcc-bbaa-9988-7766-554433221100"), [1, 2, 3]))
            == "630DCD2966C433665DE0E83F5254366691B5F8131ABC6EE20D2C13F20822C143", "independent HMAC framing vector");
        byte[] tag = verification.Ordinary(root, record);
        Check(tag.Length == 32 && KpcVerificationKey.Compare(tag, verification.Ordinary(root, record)) == KpcFreshness.Current, "stable tag");
        Check(KpcVerificationKey.Compare(tag, verification.Ordinary(Guid.NewGuid(), record)) == KpcFreshness.Stale, "root separation");
        Check(KpcVerificationKey.Compare(tag, verification.Ordinary(root, new VaultRecord { Uuid = record.Uuid, Title = "changed" })) == KpcFreshness.Stale, "changed content");
        using var other = new KpcVerificationKey(RandomNumberGenerator.GetBytes(32));
        Check(KpcVerificationKey.Compare(tag, other.Ordinary(root, record)) == KpcFreshness.Unknown, "foreign key unknown");
        Check(KpcVerificationKey.Compare(tag, null) == KpcFreshness.Unknown, "missing key unknown");
        Check(KpcVerificationKey.Compare(tag, verification.Archive(root, record.Uuid, Guid.NewGuid(), [1, 2])) == KpcFreshness.Stale, "domain separation");
        var revision = Guid.NewGuid();
        byte[] archive = verification.Archive(root, record.Uuid, revision, [1, 2, 3]);
        Check(KpcVerificationKey.Compare(archive, verification.Archive(root, record.Uuid, revision, [1, 2, 4])) == KpcFreshness.Stale, "CBOR content change");
        var a = new VaultRecord { Uuid = record.Uuid, AdditionalFields = new() { ["A"] = "first", ["B"] = "second" } };
        var b = new VaultRecord { Uuid = record.Uuid, AdditionalFields = new() { ["B"] = "second", ["A"] = "first" } };
        Check(KpcVerificationKey.Compare(verification.Ordinary(root, a), verification.Ordinary(root, b)) == KpcFreshness.Current, "canonical field order");
        a = new VaultRecord { Uuid = record.Uuid, Title = "ab", UserName = "c" };
        b = new VaultRecord { Uuid = record.Uuid, Title = "a", UserName = "bc" };
        Check(KpcVerificationKey.Compare(verification.Ordinary(root, a), verification.Ordinary(root, b)) == KpcFreshness.Stale, "unambiguous length framing");
        using var reopened = KpcVerificationKey.TryOpen(Path.Combine(folder, "verification"), create: false);
        Check(reopened is not null && KpcVerificationKey.Compare(tag, reopened.Ordinary(root, record)) == KpcFreshness.Current, "DPAPI key re-open");
        var missing = Path.Combine(folder, "missing-verification");
        Check(KpcVerificationKey.TryOpen(missing, create: false) is null && !Directory.Exists(missing), "read does not create missing key");
        var corrupt = Path.Combine(folder, "corrupt-verification");
        Directory.CreateDirectory(corrupt);
        var path = Path.Combine(corrupt, "verification.key.bin"); File.WriteAllBytes(path, [1, 2, 3]);
        Check(KpcVerificationKey.TryOpen(corrupt, create: true) is null && File.ReadAllBytes(path).SequenceEqual(new byte[] { 1, 2, 3 }), "corrupt key never overwritten");
    }
}
