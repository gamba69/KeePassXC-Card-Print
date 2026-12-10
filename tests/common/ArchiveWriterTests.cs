using System.Security.Cryptography;
using KeePassXC.Kdbx;
using KeePassXCCardPrint.Models;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.Testing;

internal static class ArchiveWriterTests
{
    private const string NewPassword = "SYNTHETIC_recovery_new";
    private static readonly DateTime Stamp = new(2024, 3, 5, 7, 9, 11, DateTimeKind.Utc);

    internal static string Run(string folder, CancellationToken token)
    {
        var report = new List<string>();
        var work = Path.Combine(folder, "archive-writer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        void Case(string name, Action action)
        {
            token.ThrowIfCancellationRequested();
            try { action(); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { throw new InvalidDataException("archive-writer/" + name + ": " + ex.GetType().Name + ": " + ex.Message, ex); }
            Check(!Directory.EnumerateFiles(work, ".kpc-recovery-*").Any() && !Directory.EnumerateFiles(work, ".kdbx-*.tmp").Any(), "encrypted staging cleanup");
            report.Add("[PASS] archive-writer/" + name);
        }
        try
        {
            foreach (var version in new[] { new KdbxVersion(3, 1), new KdbxVersion(4, 0), new KdbxVersion(4, 1) })
                Case("source " + version + " to KDBX 4.1", () => Wire(work, version, token));
            Case("rich typed round-trip and authentication", () => Rich(work, token));
            Case("empty database and independent randomization", () => Empty(work, token));
            Case("opaque or unsupported input", () => Opaque(work, token));
            Case("incompatible timestamp and legacy header", () => Incompatible(work, token));
            Case("ambiguous identifiers and nested history", () => InvalidGraph(work, token));
            Case("destination and source overwrite refusal", () => Existing(work, token));
            Case("pre-cancellation and cancellation after encrypted write", () => Cancel(work, token));
            Case("destination appears during verification", () => Race(work, token));
            Case("observer failure after encrypted write", () => ObserverFailure(work, token));
            Case("corrupted encrypted staging rejected", () => Tamper(work, token));
            Case("valid encrypted but semantically different staging rejected", () => ChangedPayload(work, token));
            Case("disposed source, missing password and invalid extension", () => BadArguments(work, token));
        }
        finally { Directory.Delete(work, recursive: true); }
        return string.Join("\n", report);
    }

    private static void Check(bool ok, string name) => TechnologyTests.Require(ok, "Archive writer: " + name);
    private static string PathFor(string work, string name) => Path.Combine(work, name + ".kdbx");
    private static string StageFile(string work) => Directory.EnumerateFiles(work, ".kpc-recovery-*.kdbx").Single();
    private static byte[] Hash(string path) { using var stream = File.OpenRead(path); return SHA256.HashData(stream); }
    private static ArchiveDatabase CaptureFixture() {
        using var db = KdbxDatabase.Create(ArchiveSourceTests.FixturePassword);
        db.RootGroup.AddEntry(new Entry { Title = "Fixture", Password = ArchiveSourceTests.FixturePassword });
        return KdbxArchiveCapture.Capture(db);
    }
    private static KdbxArchiveWriteException Refuse(string code, Action action)
    {
        try { action(); }
        catch (KdbxArchiveWriteException ex)
        { Check(ex.Code == code, "expected refusal code " + code); return ex; }
        throw new InvalidDataException("Expected refusal: " + code);
    }
    private static void RejectCredential(string path, string supplied, CancellationToken token)
    {
        try { using var db = KdbxDatabase.OpenWithPassword(path, supplied, ct: token); }
        catch (KdbxException ex) when (ex.Code == KdbxErrorCode.Authentication) { return; }
        throw new InvalidDataException("An incorrect database credential was accepted.");
    }
    private static void Wire(string work, KdbxVersion version, CancellationToken token)
    {
        string original = ArchiveSourceTests.WriteFixture(work, version, token);
        var before = Hash(original);
        ArchiveDatabase source;
        using (var db = KdbxDatabase.OpenWithPassword(original, ArchiveSourceTests.FixturePassword, ct: token))
            source = KdbxArchiveCapture.Capture(db);
        using (source)
        {
            var target = PathFor(work, "recovered-" + version);
            KdbxArchiveWriter.Write(source, target, NewPassword, token);
            using var result = KdbxDatabase.OpenWithPassword(target, NewPassword, ct: token);
            Check(result.Version.ToString() == "4.1" && result.RootGroup.Uuid == source.RootUuid, "target version and root");
            var entry = result.FindEntry("Fixture") ?? throw new InvalidDataException("Fixture not recovered.");
            Check(entry.Strings["Extra"].Value == "e\u0301\u4e2d" && entry.Strings["Extra"].Protected && entry.Strings["extra"].Value == "", "raw case-sensitive fields");
            Check(!entry.Strings.ContainsKey("Notes") && !entry.Strings.ContainsKey("TOTP Secret"), "absent and derived fields not invented");
            Check(entry.Binaries.Single().Data.AsSpan().SequenceEqual(new byte[] { 0, 1, 255 }) && entry.History.Single().Binaries.Single().Data.AsSpan().SequenceEqual(new byte[] { 3, 4 }), "attachment and history content");
            Check(result.GetRecycleBin()?.Entries.Single().Title == "Trash fixture", "recycle subtree preserved");
            Check(before.AsSpan().SequenceEqual(Hash(original)), "source file unchanged");
            RejectCredential(target, ArchiveSourceTests.FixturePassword, token);
        }
    }

    private static void Rich(string work, CancellationToken token)
    {
        var original = PathFor(work, "rich-original"); var target = PathFor(work, "rich-restored");
        using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Guid entryId, groupId, iconId;
        var iconBytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAFElEQVR4nGNUjOj/z8DAwMDEAAUAHjoCCzKSaeEAAAAASUVORK5CYII=");
        using (var db = KdbxDatabase.Create(ArchiveSourceTests.FixturePassword, new KdbxSettings
        { SaveVersionMode = KdbxSaveVersionMode.Explicit, TargetVersion = new KdbxVersion(4, 1) }))
        {
            var first = new Group { Name = "A/B", Notes = "Group note", EnableAutoType = false, EnableSearching = true, Tags = "one;two" };
            var rootEntry = new Entry { Title = "Root entry" };
            var second = new Group { Name = "A/B" };
            db.RootGroup.AddGroup(first); db.RootGroup.AddEntry(rootEntry); db.RootGroup.AddGroup(second);
            var icon = new CustomIcon { Name = "Icon fixture", Data = iconBytes, LastModificationTime = Stamp };
            db.Metadata.CustomIcons.Add(icon); iconId = icon.Uuid;
            first.IconId = 4; first.IsExpanded = false; first.CustomIconUuid = iconId; first.PreviousParentGroup = db.RootGroup.Uuid; first.DefaultAutoTypeSequence = "{USERNAME}";
            first.CustomData.Add(new CustomDataItem { Key = "group-key", Value = "group-value" });
            var entry = new Entry { Title = "Rich fixture", UserName = "fixture-user", Password = ArchiveSourceTests.FixturePassword,
                Notes = "", Url = "https://example.invalid", Tags = "tag1;tag2", ForegroundColor = "#112233", BackgroundColor = "#332211",
                OverrideUrl = "cmd://synthetic", QualityCheck = false, PreviousParentGroup = second.Uuid, CustomIconUuid = iconId };
            entry.IconId = 7; first.AddEntry(entry); entryId = entry.Uuid; groupId = first.Uuid; first.LastTopVisibleEntry = entryId;
            entry.Times = new Times { CreationTime = Stamp, LastModificationTime = Stamp.AddDays(1), LastAccessTime = Stamp.AddDays(2),
                ExpiryTime = Stamp.AddYears(1), LocationChanged = Stamp.AddDays(3), Expires = true, UsageCount64 = (ulong)int.MaxValue + 123 };
            entry.Strings["Extra"] = new EntryString { Value = "e\u0301\u4e2d\nsecond", Protected = true };
            entry.Strings["extra"] = new EntryString { Value = "", Protected = false };
            entry.Strings["otp"] = new EntryString { Value = "otpauth://totp/Synthetic?secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ&digits=8", Protected = true };
            entry.Strings["KPEX_PASSKEY_CREDENTIAL_ID"] = new EntryString { Value = "AQIDBA", Protected = true };
            entry.Strings["KPEX_PASSKEY_USER_HANDLE"] = new EntryString { Value = "BQYHCA", Protected = true };
            entry.Strings["KPEX_PASSKEY_RELYING_PARTY"] = new EntryString { Value = "example.invalid" };
            entry.Strings["KPEX_PASSKEY_USERNAME"] = new EntryString { Value = "synthetic" };
            entry.Strings["KPEX_PASSKEY_PRIVATE_KEY_PEM"] = new EntryString { Value = signingKey.ExportPkcs8PrivateKeyPem(), Protected = true };
            entry.CustomData.Add(new CustomDataItem { Key = "entry-key", Value = "entry-value" });
            entry.Binaries.Add(new EntryBinary { Name = "protected.bin", Data = [1, 2, 3], IsProtected = true });
            entry.Binaries.Add(new EntryBinary { Name = "plain.bin", Data = [1, 2, 3] });
            entry.Binaries.Add(new EntryBinary { Name = "empty.bin", Data = [] });
            entry.AutoType = new AutoType { Enabled = false, DefaultSequence = "{USERNAME}{TAB}{PASSWORD}", DataTransferObfuscation = 1,
                Associations = [new AutoTypeAssociation { Window = "First", Sequence = "{USERNAME}" }, new AutoTypeAssociation { Window = "Second", Sequence = "{PASSWORD}" }] };
            var previous = new Entry { Uuid = entryId, Title = "Previous", CustomIconUuid = iconId };
            previous.Binaries.Add(new EntryBinary { Name = "history.bin", Data = [9, 8], IsProtected = true });
            previous.CustomData.Add(new CustomDataItem { Key = "history-key", Value = "history-value" });
            entry.History.Add(previous);
            db.Metadata.Name = "Rich database"; db.Metadata.Description = "description"; db.Metadata.DefaultUserName = "default-user";
            db.Metadata.Generator = "Synthetic generator"; db.Metadata.NameChanged = Stamp; db.Metadata.MasterKeyChanged = Stamp;
            db.Metadata.SettingsChanged = Stamp.AddDays(1); db.Metadata.DescriptionChanged = Stamp.AddDays(2);
            db.Metadata.DefaultUserNameChanged = Stamp.AddDays(3); db.Metadata.RecycleBinChanged = Stamp.AddDays(4);
            db.Metadata.EntryTemplatesGroupChanged = Stamp.AddDays(5); db.Metadata.Color = "#123456";
            db.Metadata.MasterKeyChangeRec = 17; db.Metadata.MasterKeyChangeForce = 21; db.Metadata.MasterKeyChangeForceOnce = false;
            db.Metadata.HistoryMaxItems = 18; db.Metadata.HistoryMaxSize = 1234567;
            db.Metadata.MaintenanceHistoryDays32 = uint.MaxValue; db.Metadata.ProtectTitle = true; db.Metadata.ProtectNotes = false;
            db.Metadata.ProtectUserName = false; db.Metadata.ProtectUrl = true; db.Metadata.ProtectPassword = false;
            db.Metadata.EntryTemplatesGroup = second.Uuid; db.Metadata.LastSelectedGroup = first.Uuid;
            db.Metadata.LastTopVisibleGroup = Guid.NewGuid(); // deliberately stale, must not be repaired
            db.Metadata.CustomData.Add(new CustomDataItem { Key = "meta-key", Value = "meta-value", LastModificationTime = Stamp });
            db.Metadata.CustomData.Add(new CustomDataItem { Key = "Meta-key", Value = "" });
            db.DeletedObjects.Add(new DeletedObject { Uuid = Guid.NewGuid(), DeletionTime = Stamp });
            db.Settings.PublicCustomData = [0, 1, 0];
            db.SaveAs(original, token);
        }
        var hash = Hash(original);
        ArchiveDatabase archive;
        using (var db = KdbxDatabase.OpenWithPassword(original, ArchiveSourceTests.FixturePassword, ct: token))
            archive = KdbxArchiveCapture.Capture(db);
        using (archive)
        {
            var data = ((ArchiveGroup)archive.Root.Children[0]).Children.OfType<ArchiveRecord>().Single().Attachments[0].Data;
            KdbxArchiveWriter.Write(archive, target, NewPassword, token);
            Check(data.Span.SequenceEqual(new byte[] { 1, 2, 3 }), "writer does not clear source-owned buffers");
            using var restored = KdbxDatabase.OpenWithPassword(target, NewPassword, ct: token);
            Check(restored.Settings.Cipher == CipherAlgorithm.Aes256Cbc && restored.Settings.Kdf is Argon2Kdf kdf && kdf.Type == Argon2Type.Id && kdf.MemoryKib == 65536 && kdf.Iterations == 3, "target encryption profile");
            Check(restored.RootGroup.Children[0] is Group && restored.RootGroup.Children[1] is Entry && restored.RootGroup.Children[2] is Group, "mixed child order");
            var entry = restored.FindEntry("Rich fixture") ?? throw new InvalidDataException("Missing rich record.");
            Check(entry.Uuid == entryId && entry.ParentGroup?.Uuid == groupId && entry.CustomIconUuid == iconId, "entry and group UUIDs");
            Check(entry.Times.UsageCount64 == (ulong)int.MaxValue + 123 && entry.Times.CreationTime == Stamp && entry.QualityCheck == false, "dates, unsigned counts and quality flags");
            Check(entry.Binaries[0].IsProtected && !entry.Binaries[1].IsProtected && entry.Binaries[2].Data.Length == 0 && entry.History.Single().Binaries.Single().IsProtected, "binary protection and zero-length attachment");
            Check(restored.Metadata.CustomIcons.Single().Data.AsSpan().SequenceEqual(iconBytes) && restored.Metadata.CustomData.Single(x => x.Key == "meta-key").LastModificationTime == Stamp && restored.DeletedObjects.Count == 1, "metadata, custom icons and tombstones");
            Check(restored.Metadata.MasterKeyChanged > Stamp && restored.GetReferenceIssues().Contains("Reference.LastTopVisibleGroupMissing"), "new master key timestamp and unchanged stale reference");
            Check(restored.Settings.PublicCustomData is { } publicData && publicData.AsSpan().SequenceEqual(new byte[] { 0, 1, 0 }), "public header data");
            using var otp = ScannerPayload.Parse(entry.Strings["otp"].Value);
            Check(otp.Code(59) == "94287082", "recovered TOTP RFC vector");
            using var imported = ECDsa.Create(); imported.ImportFromPem(entry.Strings["KPEX_PASSKEY_PRIVATE_KEY_PEM"].Value);
            var challenge = "KPC synthetic recovery challenge"u8.ToArray();
            Check(signingKey.VerifyData(challenge, imported.SignData(challenge, HashAlgorithmName.SHA256), HashAlgorithmName.SHA256), "recovered passkey signature");
            Check(hash.AsSpan().SequenceEqual(Hash(original)), "rich source unchanged");
        }
    }

    private static void Empty(string work, CancellationToken token)
    {
        using var db = KdbxDatabase.Create(ArchiveSourceTests.FixturePassword);
        using var source = KdbxArchiveCapture.Capture(db);
        var first = PathFor(work, "empty-a"); var second = PathFor(work, "empty-b");
        KdbxArchiveWriter.Write(source, first, NewPassword, token); KdbxArchiveWriter.Write(source, second, NewPassword, token);
        using var a = KdbxDatabase.OpenWithPassword(first, NewPassword, ct: token);
        using var b = KdbxDatabase.OpenWithPassword(second, NewPassword, ct: token);
        Check(a.RootGroup.Children.Count == 0 && b.RootGroup.Children.Count == 0, "empty database");
        Check(a.Settings.Kdf is Argon2Kdf ka && b.Settings.Kdf is Argon2Kdf kb && !ka.Salt.AsSpan().SequenceEqual(kb.Salt), "fresh KDF salts");
        Check(!Hash(first).AsSpan().SequenceEqual(Hash(second)), "distinct ciphertexts");
    }
    private static void Opaque(string work, CancellationToken token)
    {
        using var source = CaptureFixture(); var target = PathFor(work, "opaque");
        foreach (var flags in new[] { (true, false), (false, true), (true, true) })
        {
            using var opaque = new ArchiveDatabase(source.Root, source.Metadata, source.DeletedObjects, [], source.SourceVersion,
                source.CipherName, source.KdfName, source.IsCompressed, source.InnerStreamName, null, null, flags.Item1, flags.Item2, source.ReferenceIssues);
            Refuse("UnrepresentedContent", () => KdbxArchiveWriter.Write(opaque, target, NewPassword, token));
            Check(!File.Exists(target), "opaque source not written");
        }
    }
    private static void Incompatible(string work, CancellationToken token)
    {
        using var db = KdbxDatabase.Create(ArchiveSourceTests.FixturePassword);
        db.RootGroup.Times.CreationTime = Stamp.AddTicks(1);
        var target = PathFor(work, "incompatible");
        using (var source = KdbxArchiveCapture.Capture(db))
            Check(Refuse("IncompatibleFormat", () => KdbxArchiveWriter.Write(source, target, NewPassword, token)).Issues.Contains("Time.PrecisionRequiresV3"), "no fractional timestamp rounding");
        db.RootGroup.Times.CreationTime = Stamp; db.Settings.LegacyHeaderComment = [1, 2, 3];
        using (var source = KdbxArchiveCapture.Capture(db))
            Check(Refuse("IncompatibleFormat", () => KdbxArchiveWriter.Write(source, target, NewPassword, token)).Issues.Contains("Header.CommentRequiresV3"), "no legacy header loss");
        db.Settings.LegacyHeaderComment = null;
        db.RootGroup.CustomData.Add(new CustomDataItem { Key = "unsupported-time", Value = "fixture", LastModificationTime = Stamp });
        using (var source = KdbxArchiveCapture.Capture(db))
            Check(Refuse("IncompatibleFormat", () => KdbxArchiveWriter.Write(source, target, NewPassword, token)).Issues.Contains("Xml.CustomDataTimeUnsupported"), "no custom data timestamp loss");
        Check(!File.Exists(target), "no incompatible output");
    }
    private static void InvalidGraph(string work, CancellationToken token)
    {
        using var db = KdbxDatabase.Create(ArchiveSourceTests.FixturePassword);
        var entry = new Entry { Uuid = db.RootGroup.Uuid }; db.RootGroup.AddEntry(entry);
        var target = PathFor(work, "invalid-graph");
        using (var source = KdbxArchiveCapture.Capture(db))
            Refuse("IdentityConflict", () => KdbxArchiveWriter.Write(source, target, NewPassword, token));
        db.RootGroup.RemoveEntry(entry);
        entry.Uuid = Guid.NewGuid(); db.RootGroup.AddEntry(entry);
        var history = new Entry { Uuid = entry.Uuid }; history.History.Add(new Entry { Uuid = entry.Uuid }); entry.History.Add(history);
        using (var source = KdbxArchiveCapture.Capture(db))
            Refuse("InvalidHistory", () => KdbxArchiveWriter.Write(source, target, NewPassword, token));
        Check(!File.Exists(target), "no ambiguous output");
    }
    private static void Existing(string work, CancellationToken token)
    {
        var path = PathFor(work, "existing");
        using var db = KdbxDatabase.Create(ArchiveSourceTests.FixturePassword); db.SaveAs(path, token);
        using var source = KdbxArchiveCapture.Capture(db); var before = Hash(path);
        Refuse("DestinationExists", () => KdbxArchiveWriter.Write(source, path, NewPassword, token));
        Check(before.AsSpan().SequenceEqual(Hash(path)), "source is not replaced");
        var directory = PathFor(work, "existing-directory"); Directory.CreateDirectory(directory);
        Refuse("DestinationExists", () => KdbxArchiveWriter.Write(source, directory, NewPassword, token));
    }
    private static void Cancel(string work, CancellationToken token)
    {
        using var source = CaptureFixture(); var path = PathFor(work, "cancelled");
        foreach (bool pre in new[] { true, false })
        {
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
            if (pre) cancel.Cancel();
            try
            {
                KdbxArchiveWriter.Write(source, path, NewPassword, cancel.Token, stage =>
                { if (stage == KdbxArchiveWriteStage.Verifying) cancel.Cancel(); });
                throw new InvalidDataException("Expected write cancellation.");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            Check(!File.Exists(path) && !Directory.EnumerateFiles(work, ".kpc-recovery-*").Any(), "cancel leaves no output or staging file");
        }
    }
    private static void Race(string work, CancellationToken token)
    {
        using var source = CaptureFixture(); var path = PathFor(work, "race");
        var sentinel = new byte[] { 2, 4, 6, 8 };
        Refuse("DestinationExists", () => KdbxArchiveWriter.Write(source, path, NewPassword, token, stage =>
        { if (stage == KdbxArchiveWriteStage.Verifying) File.WriteAllBytes(path, sentinel); }));
        Check(File.ReadAllBytes(path).AsSpan().SequenceEqual(sentinel), "concurrent destination untouched");
    }
    private static void ObserverFailure(string work, CancellationToken token)
    {
        using var source = CaptureFixture(); var path = PathFor(work, "observer-failure");
        var failure = new InvalidOperationException("Synthetic observer failure.");
        bool rejected = false;
        try
        {
            KdbxArchiveWriter.Write(source, path, NewPassword, token, stage =>
            { if (stage == KdbxArchiveWriteStage.Verifying) throw failure; });
        }
        catch (InvalidOperationException ex) when (ReferenceEquals(ex, failure)) { rejected = true; }
        Check(rejected && !File.Exists(path), "observer failure prevents commit");
    }
    private static void Tamper(string work, CancellationToken token)
    {
        using var source = CaptureFixture(); var path = PathFor(work, "tampered");
        bool rejected = false;
        try
        {
            KdbxArchiveWriter.Write(source, path, NewPassword, token, stage =>
            {
                if (stage != KdbxArchiveWriteStage.Verifying) return;
                using var stream = new FileStream(StageFile(work), FileMode.Open, FileAccess.Write, FileShare.None);
                stream.SetLength(12); // truncated authenticated header
            });
        }
        catch (KdbxException ex) when (ex.Code is KdbxErrorCode.Format or KdbxErrorCode.Integrity or KdbxErrorCode.Authentication) { rejected = true; }
        Check(rejected && !File.Exists(path), "truncated ciphertext cannot be committed");
    }
    private static void ChangedPayload(string work, CancellationToken token)
    {
        using var source = CaptureFixture(); var path = PathFor(work, "changed-payload");
        var failure = Refuse("SemanticMismatch", () => KdbxArchiveWriter.Write(source, path, NewPassword, token, stage =>
        {
            if (stage != KdbxArchiveWriteStage.Verifying) return;
            using var altered = KdbxDatabase.OpenWithPassword(StageFile(work), NewPassword, ct: token);
            altered.RootGroup.Entries.Single().Strings["Password"].Protected = false;
            altered.Save(token); // correctly encrypted, but data/protection changed
        }));
        Check(failure.Issues.Contains("exact field value/type/protection") && !File.Exists(path), "verified semantic mismatch rejected without secret diagnostics");
    }
    private static void BadArguments(string work, CancellationToken token)
    {
        using var source = CaptureFixture(); var path = PathFor(work, "bad-arguments");
        Refuse("PasswordRequired", () => KdbxArchiveWriter.Write(source, path, "", token));
        Refuse("DestinationExtension", () => KdbxArchiveWriter.Write(source, Path.Combine(work, "invalid.txt"), NewPassword, token));
        source.Dispose();
        bool rejected = false;
        try { KdbxArchiveWriter.Write(source, path, NewPassword, token); }
        catch (ObjectDisposedException) { rejected = true; }
        Check(rejected && !File.Exists(path), "disposed source rejected");
    }
}
