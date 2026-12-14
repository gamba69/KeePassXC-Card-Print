using System.Diagnostics;
using System.Formats.Cbor;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using KeePassXC.Kdbx;
using KeePassXCCardPrint.Services;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using QRCoder;
using SkiaSharp;

namespace KeePassXCCardPrint.Testing;

// Only synthetic data. This is a technology probe, not an archive implementation.
internal static class TechnologyTests
{
    // Public password for synthetic fixtures only; never use for real vaults.
    internal const string FixturePassword = "123";
    internal static readonly int[] Sizes = [292, 394, 482, 565, 624, 704, 715];
    internal static readonly string[] Names = ["KDBX round-trip", "CBOR", "Brotli", "Argon2id", "HKDF / AES-GCM / SHA-256", "Binary QR / scanner", "Reed-Solomon (reference)", "Resource checks", "Typical record compression", "Repeated Argon2id / memory", "RS candidate and physical layout", "Fragment planning / envelope tamper", "KDBX Card Print integration", "KDBX archive source model", "KDBX archive recovery writer", "KDBX independent KeePassXC CLI", "KPC-1 archive core", "KPC-1 archive printing", "KPC-META candidate preparation"];
    internal static string Run(int index, string folder, CancellationToken token) => index switch
    {
        0 => Vault(folder), 1 => Cbor(), 2 => Compress(), 3 => Argon(token), 4 => Crypto(),
        5 => Qr(token), 6 => ReferenceRs.Test(token), 7 => Limits(), 8 => ExtendedProbes.Compression(token), 9 => ExtendedProbes.KdfMemory(token), 10 => ReferenceRs.Extended(token), 11 => ExtendedProbes.Fragments(token), 12 => KdbxMigrationTests.Run(folder, token), 13 => ArchiveSourceTests.Run(folder, token), 14 => ArchiveWriterTests.Run(folder, token), 15 => KdbxCliTests.Run(folder, token),
        16 => KpcCoreTests.Run(folder, token), 17 => KpcPrintTests.Run(folder, token), 18 => VaultMetadataTests.Run(folder, token), _ => throw new ArgumentOutOfRangeException(nameof(index))
    };
    internal static void Require(bool ok, string check)
    {
        if (!ok) throw new InvalidDataException(check);
    }
    internal static byte[] Payload(int length)
    {
        var bytes = new byte[length];
        new Random(1729 + length).NextBytes(bytes);
        "KPCARCH\0"u8.CopyTo(bytes);
        return bytes;
    }
    private static string Vault(string folder)
    {
        var first = Path.Combine(folder, "source-" + Guid.NewGuid().ToString("N") + ".kdbx");
        var second = Path.Combine(folder, "restored-" + Guid.NewGuid().ToString("N") + ".kdbx");
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var attributes = new Dictionary<string, (string Value, bool Protect)>(StringComparer.Ordinal)
        {
            ["otp"] = ("otpauth:" + "//totp/Tech?secret=" + "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ&digits=8", true),
            ["KPEX_PASSKEY_CREDENTIAL_ID"] = ("AQIDBA", true),
            ["KPEX_PASSKEY_USER_HANDLE"] = ("BQYHCA", true),
            ["KPEX_PASSKEY_RELYING_PARTY"] = ("example.invalid", false),
            ["KPEX_PASSKEY_PRIVATE_KEY_PEM"] = (key.ExportPkcs8PrivateKeyPem(), true),
            ["KPEX_PASSKEY_USERNAME"] = ("synthetic", false),
            ["Extra"] = ("\u0410\u0301\u4e2d\n", true), ["extra"] = ("", false)
        };
        var id = Guid.NewGuid(); var iconId = Guid.NewGuid();
        var date = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        using var iconBitmap = new SKBitmap(16, 16); iconBitmap.Erase(SKColors.CornflowerBlue);
        using var iconImage = SKImage.FromBitmap(iconBitmap); using var iconData = iconImage.Encode(SKEncodedImageFormat.Png, 100);
        var iconBytes = iconData.ToArray();
        var groupId = Guid.NewGuid(); var parentId = Guid.NewGuid();
        using (var db = KdbxDatabase.Create(FixturePassword))
        {
            var parent = new Group { Uuid = parentId, Name = "Parent" };
            var group = new Group { Uuid = groupId, Name = "Nested/Group" };
            db.RootGroup.AddGroup(parent); parent.AddGroup(group);
            db.Metadata.CustomIcons.Add(new CustomIcon { Uuid = iconId, Data = iconBytes, Name = "Synthetic icon", LastModificationTime = date });
            group.CustomIconUuid = iconId; group.Notes = "Synthetic group notes"; group.EnableAutoType = false; group.EnableSearching = true;
            group.Times = MakeTimes();
            var e = new Entry { Uuid = id, Title = "Synthetic", UserName = "synthetic", Password = "SYNTHETIC_fixture_only", Url = "https://example.invalid", Notes = "test\nnotes", Tags = "one;two" };
            foreach (var p in attributes) e.Strings[p.Key] = new() { Value = p.Value.Value, Protected = p.Value.Protect };
            e.Binaries.Add(new EntryBinary { Name = "fixture.bin", Data = [0, 1, 255] });
            group.AddEntry(e);
            e.CustomIconUuid = iconId; e.IconId = 3;
            e.History.Add(new Entry { Uuid = id, Title = "Synthetic old", Notes = "Previous notes", Password = "SYNTHETIC_old_fixture", Times = MakeTimes(), CustomIconUuid = iconId });
            e.History[0].Binaries.Add(new EntryBinary { Name = "old.bin", Data = [7, 8, 9] });
            group.Times = MakeTimes(); e.Times = MakeTimes(); e.AutoType = MakeAutoType();
            db.SaveAs(first);
        }
        using (var input = KdbxDatabase.Open(first, FixturePassword))
        using (var output = KdbxDatabase.Create(FixturePassword))
        {
            var src = input.FindEntry("Synthetic") ?? throw new InvalidDataException("Source entry missing");
            Check(src, input);
            var sourceGroup = src.ParentGroup ?? throw new InvalidDataException("Missing group");
            var sourceParent = sourceGroup.ParentGroup ?? throw new InvalidDataException("Missing parent");
            var p = CopyGroup(sourceParent); var g = CopyGroup(sourceGroup);
            output.RootGroup.AddGroup(p); p.AddGroup(g);
            foreach (var icon in input.Metadata.CustomIcons)
                output.Metadata.CustomIcons.Add(new CustomIcon { Uuid = icon.Uuid, Data = icon.Data.ToArray(), Name = icon.Name, LastModificationTime = icon.LastModificationTime });
            var e = CopyEntry(src);
            g.AddEntry(e); g.Times = CopyTimes(sourceGroup.Times); e.Times = CopyTimes(src.Times); output.SaveAs(second);
        }
        using (var restored = KdbxDatabase.Open(second, FixturePassword))
            Check(restored.FindEntry("Synthetic") ?? throw new InvalidDataException("Restored entry missing"), restored);
        // Verify standard wire identifiers and authentication without altering either file.
        FixtureKdbxHeader.Verify(first, FixturePassword);
        FixtureKdbxHeader.Verify(second, FixturePassword);
        return "KDBX creation and independent reconstruction: UUID, nested groups, standard fields, case-sensitive custom fields, protection, TOTP/passkey attributes, tags, attachment. History (including attachment), custom icons, group properties, Times and Auto-Type checked against original fixture. Standard Argon2id UUID and end marker, header SHA-256/HMAC and all block HMACs verified; no fixture rewriting. Independent KeePassXC check pending.\nFiles: " + Path.GetFileName(first) + ", " + Path.GetFileName(second);
        Times MakeTimes() => new() { CreationTime = date, LastModificationTime = date.AddDays(1), LastAccessTime = date.AddDays(2), ExpiryTime = date.AddYears(5), LocationChanged = date.AddDays(3), Expires = true, UsageCount = 17 };
        AutoType MakeAutoType() => new() { Enabled = false, DefaultSequence = "{USERNAME}{TAB}{PASSWORD}", DataTransferObfuscation = 1,
            Associations = [new() { Window = "Synthetic window", Sequence = "{USERNAME}" }, new() { Window = "Second window", Sequence = "{PASSWORD}" }] };
        static Times CopyTimes(Times t) => new() { CreationTime = t.CreationTime, LastModificationTime = t.LastModificationTime, LastAccessTime = t.LastAccessTime, ExpiryTime = t.ExpiryTime, LocationChanged = t.LocationChanged, Expires = t.Expires, UsageCount = t.UsageCount };
        static AutoType CopyAutoType(AutoType a) => new() { Enabled = a.Enabled, DefaultSequence = a.DefaultSequence, DataTransferObfuscation = a.DataTransferObfuscation, Associations = a.Associations.Select(v => new AutoTypeAssociation { Window = v.Window, Sequence = v.Sequence }).ToList() };
        static Group CopyGroup(Group g) => new() { Uuid = g.Uuid, Name = g.Name, Notes = g.Notes, CustomIconUuid = g.CustomIconUuid, IconId = g.IconId, EnableAutoType = g.EnableAutoType, EnableSearching = g.EnableSearching, Times = CopyTimes(g.Times) };
        static Entry CopyEntry(Entry src)
        {
            var e = new Entry { Uuid = src.Uuid, Tags = src.Tags, IconId = src.IconId, CustomIconUuid = src.CustomIconUuid, Times = CopyTimes(src.Times), AutoType = CopyAutoType(src.AutoType) };
            foreach (var f in src.Strings) e.Strings[f.Key] = new() { Value = f.Value.Value, Protected = f.Value.Protected };
            foreach (var b in src.Binaries) e.Binaries.Add(new EntryBinary { Name = b.Name, Data = b.Data.ToArray() });
            foreach (var h in src.History) e.History.Add(CopyEntry(h));
            return e;
        }
        void CheckTimes(Times t, string label)
        {
            var x = MakeTimes(); Require(t.CreationTime == x.CreationTime && t.LastModificationTime == x.LastModificationTime && t.LastAccessTime == x.LastAccessTime && t.ExpiryTime == x.ExpiryTime && t.LocationChanged == x.LocationChanged && t.Expires == x.Expires && t.UsageCount == x.UsageCount, label + " timestamps");
        }
        void Check(Entry e, KdbxDatabase database)
        {
            CheckTimes(e.Times, "Entry");
            var a = e.AutoType; var expected = MakeAutoType();
            Require(a.Enabled == expected.Enabled && a.DefaultSequence == expected.DefaultSequence && a.DataTransferObfuscation == expected.DataTransferObfuscation && a.Associations.Select(v => (v.Window, v.Sequence)).SequenceEqual(expected.Associations.Select(v => (v.Window, v.Sequence))), "Auto-Type fields and associations");
            var g = e.ParentGroup ?? throw new InvalidDataException("Group missing");
            Require(g.CustomIconUuid == iconId && g.Notes == "Synthetic group notes" && g.EnableAutoType == false && g.EnableSearching == true, "Group properties"); CheckTimes(g.Times, "Group");
            var ic = database.Metadata.CustomIcons.SingleOrDefault(v => v.Uuid == iconId);
            Require(e.CustomIconUuid == iconId && e.IconId == 3 && ic is not null && ic.Name == "Synthetic icon" && ic.LastModificationTime == date && ic.Data.AsSpan().SequenceEqual(iconBytes), "Custom icon metadata and PNG");
            Require(e.History.Count == 1, "History count"); var h = e.History[0];
            Require(h.Uuid == id && h.Title == "Synthetic old" && h.Notes == "Previous notes" && h.Password == "SYNTHETIC_old_fixture" && h.Strings["Password"].Protected && h.CustomIconUuid == iconId && h.Binaries.Count == 1 && h.Binaries[0].Name == "old.bin" && h.Binaries[0].Data.AsSpan().SequenceEqual(new byte[] {7,8,9}), "History contents"); CheckTimes(h.Times, "History");
            Require(e.Uuid == id && e.ParentGroup?.Uuid == groupId && e.ParentGroup?.ParentGroup?.Uuid == parentId && e.ParentGroup?.Name == "Nested/Group", "UUID/group hierarchy");
            Require(e.Title == "Synthetic" && e.UserName == "synthetic" && e.Password == "SYNTHETIC_fixture_only" && e.Strings["Password"].Protected && e.Url == "https://example.invalid" && e.Notes == "test\nnotes" && e.Tags == "one;two", "Standard fields/tags");
            foreach (var p in attributes) Require(e.Strings.TryGetValue(p.Key, out var v) && v.Value == p.Value.Value && v.Protected == p.Value.Protect, "Custom field or protection lost: " + p.Key);
            Require(e.Binaries.Count == 1 && e.Binaries[0].Name == "fixture.bin" && e.Binaries[0].Data.AsSpan().SequenceEqual(new byte[] { 0, 1, 255 }), "Attachment");
            using var otp = ScannerPayload.Parse(e.Strings["otp"].Value);
            Require(otp.Code(59) == "94287082", "TOTP vector after read");
            using var imported = ECDsa.Create(); imported.ImportFromPem(e.Strings["KPEX_PASSKEY_PRIVATE_KEY_PEM"].Value);
            var challenge = "KPC synthetic challenge"u8.ToArray();
            Require(key.VerifyData(challenge, imported.SignData(challenge, HashAlgorithmName.SHA256), HashAlgorithmName.SHA256), "Passkey private key correspondence");
        }
    }
    private static string Cbor()
    {
        var w = new CborWriter(CborConformanceMode.Canonical);
        w.WriteStartMap(2); w.WriteInt32(0); w.WriteInt32(1); w.WriteInt32(1); w.WriteByteString([0, 255]); w.WriteEndMap();
        var b = w.Encode(); Require(Convert.ToHexString(b) == "A20001014200FF", "CBOR known vector");
        var r = new CborReader(b, CborConformanceMode.Canonical);
        Require(r.ReadStartMap() == 2 && r.ReadInt32() == 0 && r.ReadInt32() == 1 && r.ReadInt32() == 1 && r.ReadByteString().AsSpan().SequenceEqual(new byte[] { 0, 255 }), "CBOR decode");
        r.ReadEndMap(); Require(r.BytesRemaining == 0, "CBOR trailing bytes"); return "Known deterministic numeric-key CBOR vector.";
    }
    private static string Compress()
    {
        var lines = new List<string>();
        foreach (var data in new[] { Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("synthetic entry data; ", 200))), Payload(4096) })
        {
            var dst = new byte[BrotliEncoder.GetMaxCompressedLength(data.Length)];
            Require(BrotliEncoder.TryCompress(data, dst, out int n, 6, 22), "Brotli compress");
            using var dec = new BrotliDecoder(); var output = new byte[data.Length + 1];
            Require(dec.Decompress(dst.AsSpan(0, n), output, out int used, out int written) == System.Buffers.OperationStatus.Done && used == n && written == data.Length && data.AsSpan().SequenceEqual(output.AsSpan(0, written)), "Brotli decode");
            lines.Add($"{data.Length} -> {n} bytes (quality 6 / window 22)");
        }
        return string.Join("\n", lines);
    }
    internal static string Argon(CancellationToken token, bool vectorsOnly = false)
    {
        byte[] Derive(int memory)
        {
            var parameters = new Argon2Parameters.Builder(Argon2Parameters.Argon2id).WithVersion(Argon2Parameters.Version13).WithSalt("somesalt"u8.ToArray()).WithMemoryAsKB(memory).WithIterations(3).WithParallelism(4).Build();
            var gen = new Argon2BytesGenerator(); gen.Init(parameters); var output = new byte[32]; gen.GenerateBytes("password"u8.ToArray(), output); return output;
        }
        Require(Convert.ToHexString(Derive(32)).Equals("bb0cc80a3e671149526915418c6eefe761bb19d5d2d567a017703e0cea6ab05c", StringComparison.OrdinalIgnoreCase), "Argon2id independent vector");
        var result = new List<string>();
        foreach (int mib in vectorsOnly ? new[] { 64 } : new[] { 64, 128, 256, 512, 1024 })
        {
            token.ThrowIfCancellationRequested();
            if (!vectorsOnly && GC.GetGCMemoryInfo().TotalAvailableMemoryBytes < (long)mib * 1024 * 1024 * 4) { result.Add($"{mib} MiB: SKIPPED (memory budget)"); continue; }
            var watch = Stopwatch.StartNew(); var hash = Derive(mib * 1024); watch.Stop();
            if (mib == 64) Require(Convert.ToHexString(hash).Equals("661fefbd6f29bcbc8f4646abc32a9d7a4645bb5c059537f8a5587f31adbecccd", StringComparison.OrdinalIgnoreCase), "Argon2id 64 MiB vector");
            CryptographicOperations.ZeroMemory(hash); result.Add($"{mib} MiB / t=3 / p=4: {watch.ElapsedMilliseconds} ms (single sample)");
        }
        return "BouncyCastle (existing transitive dependency); independent vector passed.\n" + string.Join("\n", result);
    }
    private static string Crypto()
    {
        var ikm = Enumerable.Repeat((byte)0x0b, 22).ToArray();
        var derived = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 42, Convert.FromHexString("000102030405060708090A0B0C"), Convert.FromHexString("F0F1F2F3F4F5F6F7F8F9"));
        Require(Convert.ToHexString(derived) == "3CB25F25FAACD57A90434F64D0362F2A2D2D0A90CF1A5A4C5DB02D56ECC4C5BF34007208D5B887185865", "RFC 5869 case 1");
        Require(Convert.ToHexString(SHA256.HashData("abc"u8)) == "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD", "SHA-256 vector");
        using var aes = new AesGcm(new byte[32], 16); byte[] nonce = new byte[12], plain = new byte[16], cipher = new byte[16], tag = new byte[16], decoded = new byte[16];
        aes.Encrypt(nonce, plain, cipher, tag);
        Require(Convert.ToHexString(cipher) == "CEA7403D4D606B6E074EC5D3BAF39D18" && Convert.ToHexString(tag) == "D0D1C8A799996BF0265B98B5D48AB919", "AES-256-GCM known vector");
        aes.Decrypt(nonce, cipher, tag, decoded); Require(decoded.AsSpan().SequenceEqual(plain), "GCM round-trip");
        tag[0] ^= 1;
        try { aes.Decrypt(nonce, cipher, tag, decoded); } catch (CryptographicException) { return "RFC 5869, SHA-256 and AES-256-GCM vectors; corrupted tag rejected."; }
        throw new InvalidDataException("GCM accepted a corrupted tag");
    }
    private static string Qr(CancellationToken token)
    {
        var cases = new List<byte[]> { Enumerable.Range(0, 256).Select(i => (byte)i).ToArray(), "KPCARCH\0valid UTF-8"u8.ToArray() };
        cases.AddRange(Sizes.Select(Payload));
        using var gen = new QRCodeGenerator();
        foreach (var bytes in cases)
        {
            token.ThrowIfCancellationRequested(); using var data = gen.CreateQrCode(bytes, QRCodeGenerator.ECCLevel.Q); using var png = new PngByteQRCode(data);
            using var image = SKBitmap.Decode(png.GetGraphic(6)) ?? throw new InvalidDataException("QR bitmap");
            var hits = ScannerDecoder.Decode(image, ScannerSensitivity.Fast, false, 0, out _);
            try { Require(hits.Count == 1 && hits[0].Payload.Bytes.AsSpan().SequenceEqual(bytes), "Binary QR mismatch, length " + bytes.Length); }
            finally { foreach (var h in hits) h.Dispose(); }
        }
        foreach (var fixture in QrFixture.All)
        {
            token.ThrowIfCancellationRequested(); var bytes = fixture.Payload(); using var data = gen.CreateQrCode(bytes, fixture.Ecc); using var png = new PngByteQRCode(data);
            using var image = SKBitmap.Decode(png.GetGraphic(6)) ?? throw new InvalidDataException("QR bitmap");
            var hits = ScannerDecoder.Decode(image, ScannerSensitivity.Fast, false, 0, out _);
            try { Require(hits.Count == 1 && hits[0].Payload.Bytes.AsSpan().SequenceEqual(bytes), "Physical fixture QR mismatch: " + fixture); }
            finally { foreach (var h in hits) h.Dispose(); }
        }
        Require(ScannerSelfTests.Run() == 0, "Existing scanner regression: " + ScannerSelfTests.Report);
        return $"{cases.Count} binary QR cases and {QrFixture.All.Length} physical fixture codes (M/Q/H); existing ScannerSelfTests passed.";
    }
    private static string Limits()
    {
        var data = new byte[2 * 1024 * 1024]; var buf = new byte[BrotliEncoder.GetMaxCompressedLength(data.Length)];
        Require(BrotliEncoder.TryCompress(data, buf, out int n, 6, 22), "Compression fixture");
        using var dec = new BrotliDecoder(); var small = new byte[1024];
        Require(dec.Decompress(buf.AsSpan(0,n), small,out _,out int written) == System.Buffers.OperationStatus.DestinationTooSmall && written <= small.Length, "Bounded decompression");
        return "Bounded Brotli output checked. Protocol-level resource limits pending Stage 1.";
    }
    internal static string Cards(string folder)
    {
        string path = Path.Combine(folder, "test-cards-" + Guid.NewGuid().ToString("N") + ".pdf");
        using var doc = SKDocument.CreatePdf(path) ?? throw new InvalidOperationException("PDF creation");
        using var gen = new QRCodeGenerator(); using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = false }; using var font = new SKFont(SKTypeface.Default, 10);
        const float mm = 72f / 25.4f;
        foreach (var fixture in QrFixture.All)
        {
            using var qr = gen.CreateQrCode(fixture.Payload(), fixture.Ecc);
            var page = doc.BeginPage(54 * mm, 85.6f * mm); page.Clear(SKColors.White);
            float module = 50 * mm / qr.ModuleMatrix.Count;
            for (int y = 0; y < qr.ModuleMatrix.Count; y++) for (int x = 0; x < qr.ModuleMatrix.Count; x++)
                if (qr.ModuleMatrix[y][x]) page.DrawRect(2 * mm + x * module, 16 * mm + y * module, module, module, ink);
            page.DrawText($"KPC TEST {fixture.Bytes} B / {fixture.Ecc}", 4 * mm, 9 * mm, SKTextAlign.Left, font, ink);
            page.DrawText($"V{(qr.ModuleMatrix.Count - 25) / 4} / 50 mm", 4 * mm, 75 * mm, SKTextAlign.Left, font, ink);
            doc.EndPage();
        }
        doc.Close(); return path;
    }
    internal static string Image(string path)
    {
        using var stream = File.OpenRead(path); Require(stream.Length <= 32L * 1024 * 1024, "Image file too large");
        using var codec = SKCodec.Create(stream) ?? throw new InvalidDataException("Image format");
        Require((long)codec.Info.Width * codec.Info.Height <= 32_000_000, "Image dimensions too large");
        using var image = SKBitmap.Decode(codec) ?? throw new InvalidDataException("Image decoding");
        var hits = ScannerDecoder.Decode(image, ScannerSensitivity.Adaptive, false, 0, out var d);
        try
        {
            var match = hits.Where(h => (Sizes.Contains(h.Payload.Bytes.Length) && h.Payload.Bytes.AsSpan().SequenceEqual(Payload(h.Payload.Bytes.Length))) || QrFixture.All.Any(f => f.Bytes == h.Payload.Bytes.Length && h.Payload.Bytes.AsSpan().SequenceEqual(f.Payload()))).ToArray();
            return $"{(match.Length > 0 ? "PASS" : "FAIL")} photo: {match.Length}/{hits.Count} known test QR; {d.Width}x{d.Height}, {d.Milliseconds} ms, attempts {d.Attempts}, module px {d.Qr?.ModulePixels ?? d.ModulePixels:F2} (estimated geometry).";
        }
        finally { foreach (var h in hits) h.Dispose(); }
    }
}
