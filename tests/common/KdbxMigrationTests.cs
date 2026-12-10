using System.Security.Cryptography;
using KeePassXC.Kdbx;
using KeePassXCCardPrint.Platforms;
using KeePassXCCardPrint.Platforms.Windows.Security;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.Testing;

// End-to-end tests of the Card Print adapter. All keys and records are synthetic.
internal static class KdbxMigrationTests
{
    private const string Password = "synthetic-migration-test";
    private const string Serial = "123456";
    private static readonly byte[] MockKey = Enumerable.Range(1, 20).Select(i => (byte)i).ToArray();

    internal static string Run(string folder, CancellationToken token)
    {
        var work = Path.Combine(folder, "kdbx-migration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        var report = new List<string>();
        try
        {
            var fake = new MockDevice();
            var reader = new KdbxVaultReader(fake);
            var passwordOnly = CreateAndCheck("password-4.1", new KdbxVersion(4, 1), Password, null, false);
            foreach (var format in new[] { KeyFileFormat.Xml, KeyFileFormat.XmlV2, KeyFileFormat.Raw, KeyFileFormat.Hex })
            {
                token.ThrowIfCancellationRequested();
                var file = Path.Combine(work, format + ".key");
                KeyFile.Generate(file, format);
                CreateAndCheck("key-" + format, new KdbxVersion(4, 1), "", file, false);
            }
            var xmlV2 = Path.Combine(work, "XmlV2.key");
            var combined = CreateAndCheck("combined-4.1", new KdbxVersion(4, 1), Password, xmlV2, true);
            CreateAndCheck("password-4.0", new KdbxVersion(4, 0), Password, null, false);
            CreateAndCheck("challenge-3.1", new KdbxVersion(3, 1), "", null, true);
            CreateAndCheck("challenge-4.1", new KdbxVersion(4, 1), "", null, true);
            ExpectError(reader, new(passwordOnly, "wrong synthetic password", null, false, 2, false, null), "INVALID_CREDENTIALS");
            var badFile = Path.Combine(work, "bad.key");
            File.WriteAllText(badFile, "<KeyFile><Meta><Version>2.0</Version></Meta><Key><Data Hash=\"00000000\">" + new string('0', 64) + "</Data></Key></KeyFile>");
            ExpectError(reader, new(passwordOnly, Password, badFile, false, 2, false, null), "KEY_XML");
            fake.Fail = true;
            ExpectError(reader, new(combined, Password, xmlV2, true, 2, false, Serial), "YUBI_DEVICE");
            fake.Fail = false;
            var truncated = Path.Combine(work, "truncated.kdbx");
            File.WriteAllBytes(truncated, [1, 2, 3]);
            ExpectError(reader, new(truncated, Password, null, false, 2, false, null), "KDBX_FORMAT");
            var seed = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
            var padded = WindowsSecurityKeyService.BuildChallengePayload(seed, false);
            TechnologyTests.Require(padded.AsSpan(0, 32).SequenceEqual(seed) && padded.AsSpan(32).ToArray().All(b => b == 32), "KeePassXC USB framing");
            TechnologyTests.Require(WindowsSecurityKeyService.BuildChallengePayload(seed, true).SequenceEqual(seed), "explicit LT64 framing");
            TechnologyTests.Require(fake.Calls >= 3, "hardware adapter exercised");
            report.Add("[PASS] wrong password, bad XML v2, device failure, truncated input and challenge framing");
            return string.Join("\n", report);

            string CreateAndCheck(string name, KdbxVersion version, string password, string? file, bool useDevice)
            {
                token.ThrowIfCancellationRequested();
                var path = Path.Combine(work, name + ".kdbx");
                using var key = new CompositeKey();
                if (password.Length != 0) key.AddPassword(password);
                if (file is not null) key.AddKeyFile(file);
                if (useDevice) key.AddChallengeResponse(new ReferenceProvider());
                var settings = new KdbxSettings
                {
                    Format = version.Major == 3 ? KdbxFormat.Kdbx3 : KdbxFormat.Kdbx4,
                    SaveVersionMode = KdbxSaveVersionMode.Explicit,
                    TargetVersion = version,
                    Cipher = CipherAlgorithm.Aes256Cbc,
                    InnerStreamAlgorithm = version.Major == 3 ? ProtectedStreamAlgorithm.Salsa20 : ProtectedStreamAlgorithm.ChaCha20,
                    Kdf = new AesKdf(RandomNumberGenerator.GetBytes(32), 1000)
                };
                Guid rootId, entryId = Guid.NewGuid();
                using (var db = KdbxDatabase.CreateWithKey(key, settings))
                {
                    db.Metadata.Name = "Synthetic migration";
                    rootId = db.RootGroup.Uuid;
                    var group = new Group { Name = "Nested" };
                    db.RootGroup.AddGroup(group);
                    var entry = new Entry { Uuid = entryId, Title = "Fixture", UserName = "fixture-user", Password = "SYNTHETIC_fixture-only", Url = "https://example.invalid", Notes = "fixture note" };
                    entry.Strings["Extra"] = new EntryString { Value = "fixture extra", Protected = true };
                    entry.Strings["otp"] = new EntryString { Value = "otpauth://totp/Fixture?secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ&digits=8", Protected = true };
                    entry.Strings["KPEX_PASSKEY_CREDENTIAL_ID"] = new EntryString { Value = "AQIDBA", Protected = true };
                    entry.Strings["KP2A_URL"] = new EntryString { Value = "https://extra.example.invalid" };
                    entry.Binaries.Add(new EntryBinary { Name = "fixture.bin", Data = [0, 1, 255] });
                    group.AddEntry(entry);
                    db.SaveAs(path, token);
                }
                var original = SHA256.HashData(File.ReadAllBytes(path));
                var snapshot = reader.ReadAsync(new(path, password, file, useDevice, 2, false, useDevice ? Serial : null)).GetAwaiter().GetResult();
                try
                {
                    TechnologyTests.Require(snapshot.RootUuid == rootId && snapshot.DisplayName == "Synthetic migration" && snapshot.GroupCount == 1 && snapshot.Records.Count == 1, "vault projection: " + name);
                    TechnologyTests.Require(snapshot.FormatVersion == version.ToString() && snapshot.CipherName == "AES-256" && snapshot.KdfName == "AES-KDF", "security metadata: " + name);
                    var item = snapshot.Records.Single();
                    TechnologyTests.Require(item.Uuid == entryId && item.Group == "Nested" && item.Title == "Fixture" && item.UserName == "fixture-user" && item.Password == "SYNTHETIC_fixture-only" && item.Notes == "fixture note" && item.Url == "https://example.invalid" && item.HasAttachments, "record projection: " + name);
                    TechnologyTests.Require(item.AdditionalFields.TryGetValue("Extra", out var extra) && extra == "fixture extra" && item.AdditionalUrls.Contains("https://extra.example.invalid"), "custom fields and URL projection: " + name);
                    TechnologyTests.Require(item.AdditionalFields.TryGetValue("TOTP Secret", out var otp) && otp == "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ" && item.AdditionalFields.TryGetValue("KPEX_PASSKEY_CREDENTIAL_ID", out var passkey) && passkey == "AQIDBA", "TOTP and passkey carrier projection: " + name);
                }
                finally
                {
                    snapshot.ReleaseArchive();
                    foreach (var item in snapshot.Records)
                    {
                        if (item.IconImageOwned) item.IconImage?.Dispose();
                        if (item.GroupIconImageOwned) item.GroupIconImage?.Dispose();
                    }
                }
                TechnologyTests.Require(original.AsSpan().SequenceEqual(SHA256.HashData(File.ReadAllBytes(path))), "source unchanged: " + name);
                report.Add("[PASS] " + name + " (read-only Card Print projection)");
                return path;
            }
        }
        finally { Directory.Delete(work, recursive: true); }
    }

    private static void ExpectError(KdbxVaultReader reader, VaultCredentials credentials, string code)
    {
        var before = SHA256.HashData(File.ReadAllBytes(credentials.Path));
        try
        {
            var unexpected = reader.ReadAsync(credentials).GetAwaiter().GetResult();
            unexpected.ReleaseArchive();
            foreach (var item in unexpected.Records)
            {
                if (item.IconImageOwned) item.IconImage?.Dispose();
                if (item.GroupIconImageOwned) item.GroupIconImage?.Dispose();
            }
            throw new InvalidDataException("Expected failure: " + code);
        }
        catch (VaultOpenException ex) { TechnologyTests.Require(ex.Code == code, "expected " + code + ", got " + ex.Code); }
        TechnologyTests.Require(before.AsSpan().SequenceEqual(SHA256.HashData(File.ReadAllBytes(credentials.Path))), "failed unlock is read-only");
    }

    // Independent reference for fixture creation, not the adapter under test.
    private sealed class ReferenceProvider : IKdbxChallengeResponseProvider
    {
        public bool TryRespond(ReadOnlySpan<byte> challenge, Span<byte> response, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var payload = new byte[64];
            for (int i = 0; i < payload.Length; i++) payload[i] = i < challenge.Length ? challenge[i] : (byte)(64 - challenge.Length);
            var mac = HMACSHA1.HashData(MockKey, payload);
            try { mac.AsSpan().CopyTo(response); return true; }
            finally { CryptographicOperations.ZeroMemory(mac); CryptographicOperations.ZeroMemory(payload); }
        }
    }

    private sealed class MockDevice : ISecurityKeyService
    {
        internal bool Fail { get; set; }
        internal int Calls { get; private set; }
        public IReadOnlyList<string> AvailableSerials() => [Serial];
        public byte[] ComputeChallengeResponse(byte[] challenge, int slot, bool shortChallenge, string? serial)
        {
            if (Fail || slot != 2 || shortChallenge || serial != Serial) throw new InvalidOperationException("synthetic device failure");
            Calls++;
            var payload = WindowsSecurityKeyService.BuildChallengePayload(challenge, shortChallenge);
            try { return HMACSHA1.HashData(MockKey, payload); }
            finally { CryptographicOperations.ZeroMemory(payload); }
        }
    }
}
