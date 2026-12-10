using System.Security.Cryptography;
using KeePassXC.Kdbx;
using KeePassXCCardPrint.Models;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.Testing;

// No personal files, hardware, network, GUI lifetime or secrets are required.
internal static class ArchiveSourceTests
{
    internal const string FixturePassword = "SYNTHETIC_archive_source";
    private static readonly DateTime Stamp = new(2024, 2, 3, 4, 5, 6, DateTimeKind.Utc);

    internal static string Run(string folder, CancellationToken token)
    {
        var report = new List<string>();
        void Case(string name, Action test)
        {
            token.ThrowIfCancellationRequested();
            try { test(); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { throw new InvalidDataException("archive/" + name + ": " + ex.GetType().Name + ": " + ex.Message, ex); }
            report.Add("[PASS] archive/" + name);
        }
        Case("typed graph and metadata", TypedGraph);
        Case("detached ownership and cleanup", Ownership);
        Case("reference diagnostics and opaque-content policy", Diagnostics);
        Case("invalid graph and resource limits", Limits);
        var work = Path.Combine(folder, "archive-source-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            foreach (var version in new[] { new KdbxVersion(3, 1), new KdbxVersion(4, 0), new KdbxVersion(4, 1) })
                Case("read-only wire " + version, () => Wire(work, version, token));
            Case("failed projection leaves source unchanged", () => FailedProjection(work));
        }
        finally { Directory.Delete(work, recursive: true); }
        return string.Join("\n", report);
    }

    private static void Check(bool ok, string name) => TechnologyTests.Require(ok, "Archive source: " + name);
    private static Times FullTimes() => new()
    {
        CreationTime = Stamp.AddTicks(1234), LastModificationTime = Stamp.AddDays(1),
        LastAccessTime = Stamp.AddDays(2), ExpiryTime = Stamp.AddYears(1),
        LocationChanged = Stamp.AddDays(3), Expires = true, UsageCount64 = (ulong)int.MaxValue + 42
    };
    private static CustomDataItem Item(string key, string value) => new()
    { Key = key, Value = value, LastModificationTime = Stamp };

    private static void TypedGraph()
    {
        using var db = KdbxDatabase.Create(FixturePassword);
        var root = db.RootGroup;
        root.Name = "Root / exact";
        var first = new Group { Name = "A/B" };
        var rootEntry = new Entry { Title = "Root entry" };
        var second = new Group { Name = "A/B" };
        root.AddGroup(first); root.AddEntry(rootEntry); root.AddGroup(second);
        var entry = new Entry { Title = "Entry", UserName = "fixture-user", Password = FixturePassword };
        first.AddEntry(entry);
        var nested = new Group { Name = "Child" }; first.AddGroup(nested);
        var recycle = new Group { Name = "Recycle" }; root.AddGroup(recycle);
        recycle.AddEntry(new Entry { Title = "Deleted but still present" });
        var icon = new CustomIcon { Uuid = Guid.NewGuid(), Name = "Raw icon", Data = [1, 2, 3], LastModificationTime = Stamp };
        db.Metadata.CustomIcons.Add(icon);
        first.IconId = 4; first.CustomIconUuid = icon.Uuid;
        first.Notes = "group\r\nnotes"; first.IsExpanded = false; first.EnableAutoType = null;
        first.EnableSearching = false; first.DefaultAutoTypeSequence = ""; first.LastTopVisibleEntry = entry.Uuid;
        first.PreviousParentGroup = root.Uuid; first.Tags = "one;two"; first.Times = FullTimes();
        first.CustomData.Add(Item("group-key", "group-value"));
        entry.IconId = 7; entry.CustomIconUuid = icon.Uuid; entry.ForegroundColor = "#123456";
        entry.BackgroundColor = "#654321"; entry.OverrideUrl = "cmd://synthetic";
        entry.Tags = "one;two"; entry.QualityCheck = false; entry.PreviousParentGroup = second.Uuid;
        entry.Times = FullTimes(); entry.CustomData.Add(Item("entry-key", "entry-value"));
        entry.Strings["Extra"] = new EntryString { Value = "e\u0301\r\n\u4e2d", Protected = true };
        entry.Strings["extra"] = new EntryString { Value = "", Protected = false };
        entry.Strings["otp"] = new EntryString { Value = "otpauth://totp/Synthetic?secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", Protected = true };
        entry.Strings["KPEX_PASSKEY_CREDENTIAL_ID"] = new EntryString { Value = "AQID", Protected = true };
        entry.Strings["KP2A_URL"] = new EntryString { Value = "https://*.example.invalid/*" };
        entry.Strings.Remove("Notes");
        entry.Binaries.Add(new EntryBinary { Name = "data.bin", Data = [0, 255, 17], IsProtected = true });
        entry.Binaries.Add(new EntryBinary { Name = "empty.bin", Data = [], IsProtected = false });
        entry.AutoType = new AutoType { Enabled = false, DefaultSequence = "{USERNAME}{TAB}{PASSWORD}", DataTransferObfuscation = 1,
            Associations = [new AutoTypeAssociation { Window = "First", Sequence = "{USERNAME}" }, new AutoTypeAssociation { Window = "Second", Sequence = "{PASSWORD}" }] };
        var history = new Entry { Uuid = entry.Uuid, Title = "Old", Times = FullTimes(), CustomIconUuid = icon.Uuid };
        history.Binaries.Add(new EntryBinary { Name = "history.bin", Data = [9, 8], IsProtected = true });
        history.CustomData.Add(Item("history-key", "history-value"));
        entry.History.Add(history);
        var m = db.Metadata;
        m.Name = "  database  "; m.Description = "description"; m.DefaultUserName = "default-user";
        m.Generator = "synthetic generator"; m.SettingsChanged = Stamp; m.NameChanged = Stamp.AddDays(1);
        m.DescriptionChanged = Stamp.AddDays(2); m.DefaultUserNameChanged = Stamp.AddDays(3);
        m.MaintenanceHistoryDays32 = uint.MaxValue; m.Color = "#112233";
        m.MasterKeyChanged = Stamp.AddDays(4); m.MasterKeyChangeRec = 17; m.MasterKeyChangeForce = 21;
        m.MasterKeyChangeForceOnce = false; m.RecycleBinEnabled = true; m.RecycleBinUuid = recycle.Uuid;
        m.RecycleBinChanged = Stamp.AddDays(5); m.EntryTemplatesGroup = second.Uuid;
        m.EntryTemplatesGroupChanged = Stamp.AddDays(6); m.LastSelectedGroup = first.Uuid;
        m.LastTopVisibleGroup = root.Uuid; m.ProtectTitle = true; m.ProtectUserName = false;
        m.ProtectUrl = null; m.ProtectNotes = false; m.ProtectPassword = true;
        m.HistoryMaxItems = 12; m.HistoryMaxSize = 123456; m.CustomData.Add(Item("meta-key", "meta-value"));
        db.DeletedObjects.Add(new DeletedObject { Uuid = Guid.NewGuid(), DeletionTime = Stamp });
        db.Settings.PublicCustomData = [0, 1, 0]; // valid empty Variant Dictionary, not a key
        using var archive = KdbxArchiveCapture.Capture(db);
        CompareDatabase(db, archive);
        Check(archive.Root.Children.Select(c => c.Uuid).SequenceEqual(new[] { first.Uuid, rootEntry.Uuid, second.Uuid, recycle.Uuid }), "mixed child order");
        var a = (ArchiveGroup)archive.Root.Children[0]; var b = (ArchiveGroup)archive.Root.Children[2];
        Check(a.Name == b.Name && a.Uuid != b.Uuid && a.ParentGroupUuid == root.Uuid && b.ParentGroupUuid == root.Uuid, "duplicate names distinguished by UUID");
        var record = a.Children.OfType<ArchiveRecord>().Single();
        Check(record.Fields.Single(f => f.Name == "Extra").Value == "e\u0301\r\n\u4e2d" && record.Fields.Single(f => f.Name == "extra").Value == "", "case, Unicode and empty field fidelity");
        Check(!record.Fields.Any(f => f.Name == "Notes" || f.Name == "TOTP Secret") && record.Fields.Any(f => f.Name == "otp"), "absent and derived fields not invented");
        Check(record.Times.UsageCount64 > int.MaxValue && record.Times.CreationTime.Ticks == FullTimes().CreationTime.Ticks, "unsigned count and timestamp precision");
        Check(record.History.Single().ParentGroupUuid == a.Uuid, "history has owning group context");
    }

    private static void Ownership()
    {
        using var db = KdbxDatabase.Create(FixturePassword);
        var entry = new Entry { Title = "Before" };
        var bytes = new byte[] { 7, 9, 11 };
        var iconBytes = new byte[] { 13, 15 };
        entry.Binaries.Add(new EntryBinary { Name = "x", Data = bytes });
        db.RootGroup.AddEntry(entry);
        db.Metadata.CustomIcons.Add(new CustomIcon { Data = iconBytes });
        db.Settings.PublicCustomData = [0, 1, 0];
        var archive = KdbxArchiveCapture.Capture(db);
        using (archive)
        {
            var copy = (ArchiveRecord)archive.Root.Children.Single();
            var attachment = copy.Attachments.Single().Data;
            var icon = archive.Metadata.CustomIcons.Single().Data;
            var header = archive.PublicCustomData ?? throw new InvalidDataException("Missing archive header fixture.");
            entry.Title = "After"; bytes[0] = 99; iconBytes[0] = 98;
            db.Dispose();
            Check(copy.Fields.Single(f => f.Name == "Title").Value == "Before" && attachment.Span.SequenceEqual(new byte[] { 7, 9, 11 }) && icon.Span.SequenceEqual(new byte[] { 13, 15 }), "snapshot independent of source mutation/disposal");
            var owner = new VaultSnapshot { Archive = archive };
            owner.ReleaseArchive(); owner.ReleaseArchive();
            Check(owner.Archive is null && archive.IsDisposed, "snapshot owner releases archive idempotently");
            Check(attachment.Span.SequenceEqual(new byte[3]) && icon.Span.SequenceEqual(new byte[2]) && header.Span.SequenceEqual(new byte[3]), "owned buffers zeroized even with borrowed memory views");
            Check(bytes[0] == 99 && iconBytes[0] == 98, "source-owned arrays are not cleared by archive");
            try { _ = archive.Root; throw new InvalidDataException("Disposed root was accessible."); }
            catch (ObjectDisposedException) { }
            try { _ = archive.Metadata; throw new InvalidDataException("Disposed metadata was accessible."); }
            catch (ObjectDisposedException) { }
            try { _ = archive.PublicCustomData; throw new InvalidDataException("Disposed header was accessible."); }
            catch (ObjectDisposedException) { }
            Check(new VaultSnapshot().Archive is null, "demo/empty snapshot has no source graph");
        }
    }

    private static void Diagnostics()
    {
        using var db = KdbxDatabase.Create(FixturePassword);
        db.Metadata.LastSelectedGroup = Guid.NewGuid();
        using var source = KdbxArchiveCapture.Capture(db);
        Check(source.ReferenceIssues.Contains("Reference.LastSelectedGroupMissing"), "stale reference reported without mutation");
        Check(source.Metadata.LastSelectedGroup == db.Metadata.LastSelectedGroup, "stale reference not silently repaired");
        Check(source.HasUnsupportedContent == db.HasUnsupportedContent && source.HasPreservedContent == db.HasPreservedContent, "source compatibility flags forwarded");
        foreach (bool unsupported in new[] { false, true })
        foreach (bool preserved in new[] { false, true })
        {
            // Policy test: opaque bytes are not available through the typed API.
            // A real opaque input fixture is a separate external compatibility test.
            using var flags = new ArchiveDatabase(source.Root, source.Metadata, source.DeletedObjects, [],
                source.SourceVersion, source.CipherName, source.KdfName, source.IsCompressed, source.InnerStreamName,
                null, null, unsupported, preserved, source.ReferenceIssues);
            Check(flags.HasKnownUnrepresentedContent == (unsupported || preserved), "opaque content cannot be certified as complete");
        }
    }

    private static void Limits()
    {
        using var db = KdbxDatabase.Create(FixturePassword);
        var entry = new Entry { Title = "Invalid graph fixture" }; db.RootGroup.AddEntry(entry);
        entry.History.Add(entry);
        ExpectInvalidCapture(db, "cycle"); entry.History.Clear();
        entry.Binaries.Add(new EntryBinary { Name = "bounded", Data = [1, 2, 3, 4] });
        db.ResourceLimits.MaxBinaryBytes = 5;
        entry.Binaries.Add(new EntryBinary { Name = "second", Data = [5, 6, 7, 8] });
        ExpectInvalidCapture(db, "binary budget");
        Check(entry.Binaries[0].Data.AsSpan().SequenceEqual(new byte[] { 1, 2, 3, 4 }) && entry.Binaries[1].Data.AsSpan().SequenceEqual(new byte[] { 5, 6, 7, 8 }), "failure does not alter library-owned bytes");
        db.ResourceLimits.MaxBinaryBytes = 1024;
        using var valid = KdbxArchiveCapture.Capture(db);
        Check(valid.Root.Children.Count == 1, "valid capture after failure");
    }

    private static void ExpectInvalidCapture(KdbxDatabase db, string reason)
    {
        try { using var ignored = KdbxArchiveCapture.Capture(db); throw new InvalidOperationException("Expected rejection: " + reason); }
        catch (InvalidDataException) { }
    }

    internal static string WriteFixture(string work, KdbxVersion version, CancellationToken token)
    {
        var path = Path.Combine(work, "source-" + version + ".kdbx");
        var settings = new KdbxSettings
        {
            Format = version.Major == 3 ? KdbxFormat.Kdbx3 : KdbxFormat.Kdbx4,
            SaveVersionMode = KdbxSaveVersionMode.Explicit, TargetVersion = version,
            Cipher = CipherAlgorithm.Aes256Cbc,
            InnerStreamAlgorithm = version.Major == 3 ? ProtectedStreamAlgorithm.Salsa20 : ProtectedStreamAlgorithm.ChaCha20,
            Kdf = new AesKdf(RandomNumberGenerator.GetBytes(32), 1000)
        };
        using var db = KdbxDatabase.Create(FixturePassword, settings);
        db.Metadata.Name = "Synthetic archive wire";
        var group = new Group { Name = "Nested" }; db.RootGroup.AddGroup(group);
        var entry = new Entry { Title = "Fixture", UserName = "fixture-user", Password = FixturePassword, Url = "https://example.invalid" };
        group.AddEntry(entry);
        entry.Strings["Extra"] = new EntryString { Value = "e\u0301\u4e2d", Protected = true };
        entry.Strings["extra"] = new EntryString { Value = "", Protected = false };
        entry.Strings["otp"] = new EntryString { Value = "otpauth://totp/Synthetic?secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", Protected = true };
        entry.Strings["KP2A_URL"] = new EntryString { Value = "https://extra.example.invalid" };
        entry.Strings.Remove("Notes");
        entry.Binaries.Add(new EntryBinary { Name = "fixture.bin", Data = [0, 1, 255] });
        var history = new Entry { Uuid = entry.Uuid, Title = "Old", Password = FixturePassword };
        history.Binaries.Add(new EntryBinary { Name = "old.bin", Data = [3, 4] });
        entry.History.Add(history);
        var recycle = new Group { Name = "Recycle" }; db.RootGroup.AddGroup(recycle);
        recycle.AddEntry(new Entry { Title = "Trash fixture" });
        db.Metadata.RecycleBinEnabled = true; db.Metadata.RecycleBinUuid = recycle.Uuid;
        db.SaveAs(path, token);
        return path;
    }

    private static void Wire(string work, KdbxVersion version, CancellationToken token)
    {
        var path = WriteFixture(work, version, token);
        var before = SHA256.HashData(File.ReadAllBytes(path));
        using var source = KdbxDatabase.OpenWithPassword(path, FixturePassword, ct: token);
        var snapshot = new KdbxVaultReader().ReadAsync(new(path, FixturePassword, null, false, 2, false, null)).GetAwaiter().GetResult();
        try
        {
            var archive = snapshot.Archive ?? throw new InvalidDataException("Real vault has no archive source.");
            CompareDatabase(source, archive);
            Check(archive.SourceVersion == version.ToString() && archive.RootUuid == snapshot.RootUuid, "wire version and root identity");
            var record = ((ArchiveGroup)archive.Root.Children.First(c => c.Uuid != source.Metadata.RecycleBinUuid)).Children.OfType<ArchiveRecord>().Single();
            Check(record.Fields.Any(f => f.Name == "Extra" && f.IsProtected) && record.Fields.Any(f => f.Name == "extra" && f.Value == ""), "exact raw fields through reader");
            Check(record.History.Count == 1 && record.Attachments.Single().Data.Span.SequenceEqual(new byte[] { 0, 1, 255 }), "history and attachment through reader");
            Check(archive.Root.Children.OfType<ArchiveGroup>().Any(g => g.Uuid == source.Metadata.RecycleBinUuid && g.Children.OfType<ArchiveRecord>().Count() == 1), "recycle retained in source model");
            var printed = snapshot.Records.Single();
            Check(snapshot.GroupCount == 1 && printed.Uuid == record.Uuid && printed.Group == "Nested" && printed.Title == "Fixture" && printed.HasAttachments, "existing print membership and fields unchanged");
            Check(printed.AdditionalUrls.SequenceEqual(new[] { "https://extra.example.invalid" }) && printed.AdditionalFields.ContainsKey("TOTP Secret") && !record.Fields.Any(f => f.Name == "TOTP Secret"), "print-only normalization isolated");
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
        Check(before.AsSpan().SequenceEqual(SHA256.HashData(File.ReadAllBytes(path))), "successful import does not change source bytes");
    }

    private static void FailedProjection(string work)
    {
        var path = Path.Combine(work, "source-4.1.kdbx");
        var before = SHA256.HashData(File.ReadAllBytes(path));
        try
        {
            var snapshot = new KdbxVaultReader().ReadAsync(new(path, FixturePassword, null, false, 2, false, null), status =>
            {
                if (status.StartsWith("Прочитано записей:", StringComparison.Ordinal)) throw new OperationCanceledException();
            }).GetAwaiter().GetResult();
            snapshot.ReleaseArchive();
            throw new InvalidDataException("Expected projection cancellation.");
        }
        catch (OperationCanceledException) { }
        Check(before.AsSpan().SequenceEqual(SHA256.HashData(File.ReadAllBytes(path))), "failed import does not change source bytes");
    }

    private static void CompareDatabase(KdbxDatabase source, ArchiveDatabase actual)
    {
        Check(actual.RootUuid == source.RootGroup.Uuid && actual.SourceVersion == source.Version.ToString(), "source identity");
        Check(actual.IsCompressed == source.Settings.IsCompressed && actual.InnerStreamName == source.Settings.InnerStreamAlgorithm.ToString(), "source security settings");
        Check(actual.CipherName == (source.Settings.Cipher == CipherAlgorithm.Aes256Cbc ? "AES-256" : "ChaCha20"), "source cipher name");
        Check(actual.KdfName == (source.Settings.Kdf is AesKdf ? "AES-KDF" : "Argon2id"), "source KDF name");
        Check(actual.HasUnsupportedContent == source.HasUnsupportedContent && actual.HasPreservedContent == source.HasPreservedContent, "source flags");
        Check(actual.ReferenceIssues.SequenceEqual(source.GetReferenceIssues()), "reference diagnostics");
        CompareOptionalBytes(source.Settings.PublicCustomData, actual.PublicCustomData);
        CompareOptionalBytes(source.Settings.LegacyHeaderComment, actual.LegacyHeaderComment);
        CompareMetadata(source.Metadata, actual.Metadata);
        CompareGroup(source.RootGroup, actual.Root, null);
        Check(source.DeletedObjects.Count == actual.DeletedObjects.Count, "deleted object count");
        for (int i = 0; i < source.DeletedObjects.Count; i++)
            Check(source.DeletedObjects[i].Uuid == actual.DeletedObjects[i].Uuid && source.DeletedObjects[i].DeletionTime == actual.DeletedObjects[i].DeletionTime, "deleted object identity/time");
    }

    private static void CompareOptionalBytes(byte[]? source, ReadOnlyMemory<byte>? actual)
    {
        Check((source is null) == (actual is null), "optional header presence");
        if (source is not null && actual is { } value) Check(source.AsSpan().SequenceEqual(value.Span), "optional header bytes");
    }

    private static void CompareMetadata(Metadata source, ArchiveMetadata actual)
    {
        Check(source.Generator == actual.Generator, "metadata.Generator");
        Check(source.SettingsChanged == actual.SettingsChanged, "metadata.SettingsChanged");
        Check(source.NameChanged == actual.NameChanged, "metadata.NameChanged");
        Check(source.DescriptionChanged == actual.DescriptionChanged, "metadata.DescriptionChanged");
        Check(source.DefaultUserNameChanged == actual.DefaultUserNameChanged, "metadata.DefaultUserNameChanged");
        Check(source.MaintenanceHistoryDays32 == actual.MaintenanceHistoryDays32, "metadata.MaintenanceHistoryDays32");
        Check(source.Color == actual.Color, "metadata.Color");
        Check(source.MasterKeyChanged == actual.MasterKeyChanged, "metadata.MasterKeyChanged");
        Check(source.MasterKeyChangeRec == actual.MasterKeyChangeRec, "metadata.MasterKeyChangeRec");
        Check(source.MasterKeyChangeForce == actual.MasterKeyChangeForce, "metadata.MasterKeyChangeForce");
        Check(source.MasterKeyChangeForceOnce == actual.MasterKeyChangeForceOnce, "metadata.MasterKeyChangeForceOnce");
        Check(source.RecycleBinChanged == actual.RecycleBinChanged, "metadata.RecycleBinChanged");
        Check(source.EntryTemplatesGroup == actual.EntryTemplatesGroup, "metadata.EntryTemplatesGroup");
        Check(source.EntryTemplatesGroupChanged == actual.EntryTemplatesGroupChanged, "metadata.EntryTemplatesGroupChanged");
        Check(source.LastSelectedGroup == actual.LastSelectedGroup, "metadata.LastSelectedGroup");
        Check(source.LastTopVisibleGroup == actual.LastTopVisibleGroup, "metadata.LastTopVisibleGroup");
        Check(source.ProtectTitle == actual.ProtectTitle, "metadata.ProtectTitle");
        Check(source.ProtectUserName == actual.ProtectUserName, "metadata.ProtectUserName");
        Check(source.ProtectUrl == actual.ProtectUrl, "metadata.ProtectUrl");
        Check(source.ProtectNotes == actual.ProtectNotes, "metadata.ProtectNotes");
        Check(source.Name == actual.Name, "metadata.Name");
        Check(source.Description == actual.Description, "metadata.Description");
        Check(source.DefaultUserName == actual.DefaultUserName, "metadata.DefaultUserName");
        Check(source.RecycleBinEnabled == actual.RecycleBinEnabled, "metadata.RecycleBinEnabled");
        Check(source.RecycleBinUuid == actual.RecycleBinUuid, "metadata.RecycleBinUuid");
        Check(source.HistoryMaxItems == actual.HistoryMaxItems, "metadata.HistoryMaxItems");
        Check(source.HistoryMaxSize == actual.HistoryMaxSize, "metadata.HistoryMaxSize");
        Check(source.ProtectPassword == actual.ProtectPassword, "metadata.ProtectPassword");
        CompareCustomData(source.CustomData, actual.CustomData);
        Check(source.CustomIcons.Count == actual.CustomIcons.Count, "custom icon count");
        for (int i = 0; i < source.CustomIcons.Count; i++)
        {
            var icon = source.CustomIcons[i]; var copy = actual.CustomIcons[i];
            Check(icon.Uuid == copy.Uuid, "icon.Uuid");
            Check(icon.Name == copy.Name, "icon.Name");
            Check(icon.LastModificationTime == copy.LastModificationTime, "icon.LastModificationTime");
            Check(icon.Data.AsSpan().SequenceEqual(copy.Data.Span), "custom icon bytes");
        }
    }

    private static void CompareGroup(Group source, ArchiveGroup actual, Guid? parent)
    {
        Check(source.Uuid == actual.Uuid, "group.Uuid");
        Check(source.IconId == actual.IconId, "group.IconId");
        Check(source.CustomIconUuid == actual.CustomIconUuid, "group.CustomIconUuid");
        Check(source.Name == actual.Name, "group.Name");
        Check(source.Notes == actual.Notes, "group.Notes");
        Check(source.IsExpanded == actual.IsExpanded, "group.IsExpanded");
        Check(source.EnableAutoType == actual.EnableAutoType, "group.EnableAutoType");
        Check(source.EnableSearching == actual.EnableSearching, "group.EnableSearching");
        Check(source.DefaultAutoTypeSequence == actual.DefaultAutoTypeSequence, "group.DefaultAutoTypeSequence");
        Check(source.LastTopVisibleEntry == actual.LastTopVisibleEntry, "group.LastTopVisibleEntry");
        Check(source.PreviousParentGroup == actual.PreviousParentGroup, "group.PreviousParentGroup");
        Check(source.Tags == actual.Tags, "group.Tags");
        Check(actual.ParentGroupUuid == parent, "group parent");
        CompareTimes(source.Times, actual.Times);
        CompareCustomData(source.CustomData, actual.CustomData);
        Check(source.Children.Count == actual.Children.Count, "group child count");
        for (int i = 0; i < source.Children.Count; i++)
        {
            if (source.Children[i] is Group group && actual.Children[i] is ArchiveGroup copyGroup)
                CompareGroup(group, copyGroup, source.Uuid);
            else if (source.Children[i] is Entry entry && actual.Children[i] is ArchiveRecord copyEntry)
                CompareRecord(entry, copyEntry, source.Uuid);
            else throw new InvalidDataException("Archive source child order/type mismatch.");
        }
    }

    private static void CompareRecord(Entry source, ArchiveRecord actual, Guid parent)
    {
        Check(source.Uuid == actual.Uuid, "record.Uuid");
        Check(source.IconId == actual.IconId, "record.IconId");
        Check(source.CustomIconUuid == actual.CustomIconUuid, "record.CustomIconUuid");
        Check(source.ForegroundColor == actual.ForegroundColor, "record.ForegroundColor");
        Check(source.BackgroundColor == actual.BackgroundColor, "record.BackgroundColor");
        Check(source.OverrideUrl == actual.OverrideUrl, "record.OverrideUrl");
        Check(source.Tags == actual.Tags, "record.Tags");
        Check(source.QualityCheck == actual.QualityCheck, "record.QualityCheck");
        Check(source.PreviousParentGroup == actual.PreviousParentGroup, "record.PreviousParentGroup");
        Check(actual.ParentGroupUuid == parent, "entry parent");
        CompareTimes(source.Times, actual.Times);
        CompareCustomData(source.CustomData, actual.CustomData);
        Check(source.Strings.Count == actual.Fields.Count, "exact field count");
        foreach (var pair in source.Strings)
        {
            var field = actual.Fields.Single(f => string.Equals(f.Name, pair.Key, StringComparison.Ordinal));
            Check(field.Value == pair.Value.Value && field.IsProtected == pair.Value.Protected && field.SourceType == ArchiveFieldType.String, "exact field value/type/protection");
        }
        Check(source.Binaries.Count == actual.Attachments.Count, "attachment count");
        for (int i = 0; i < source.Binaries.Count; i++)
        {
            var binary = source.Binaries[i]; var copy = actual.Attachments[i];
            Check(binary.Name == copy.Name && binary.IsProtected == copy.IsProtected && binary.Data.AsSpan().SequenceEqual(copy.Data.Span), "attachment bytes/name/protection");
        }
        var auto = source.AutoType; var copyAuto = actual.AutoType;
        Check(auto.Enabled == copyAuto.Enabled, "auto-type.Enabled");
        Check(auto.DataTransferObfuscation == copyAuto.DataTransferObfuscation, "auto-type.DataTransferObfuscation");
        Check(auto.DefaultSequence == copyAuto.DefaultSequence, "auto-type.DefaultSequence");
        Check(auto.Associations.Count == copyAuto.Associations.Count, "auto-type association count");
        for (int i = 0; i < auto.Associations.Count; i++)
            Check(auto.Associations[i].Window == copyAuto.Associations[i].Window && auto.Associations[i].Sequence == copyAuto.Associations[i].Sequence, "auto-type association/order");
        Check(source.History.Count == actual.History.Count, "history count");
        for (int i = 0; i < source.History.Count; i++) CompareRecord(source.History[i], actual.History[i], parent);
    }

    private static void CompareTimes(Times source, ArchiveTimes actual)
    {
        Check(source.CreationTime.ToBinary() == actual.CreationTime.ToBinary(), "times.CreationTime");
        Check(source.LastModificationTime.ToBinary() == actual.LastModificationTime.ToBinary(), "times.LastModificationTime");
        Check(source.LastAccessTime.ToBinary() == actual.LastAccessTime.ToBinary(), "times.LastAccessTime");
        Check(source.ExpiryTime.ToBinary() == actual.ExpiryTime.ToBinary(), "times.ExpiryTime");
        Check(source.LocationChanged.ToBinary() == actual.LocationChanged.ToBinary(), "times.LocationChanged");
        Check(source.Expires == actual.Expires, "times.Expires");
        Check(source.UsageCount64 == actual.UsageCount64, "times.UsageCount64");
    }

    private static void CompareCustomData(IReadOnlyList<CustomDataItem> source, IReadOnlyList<ArchiveCustomData> actual)
    {
        Check(source.Count == actual.Count, "custom data count");
        for (int i = 0; i < source.Count; i++)
            Check(source[i].Key == actual[i].Key && source[i].Value == actual[i].Value && source[i].LastModificationTime == actual[i].LastModificationTime, "custom data key/value/time/order");
    }
}
