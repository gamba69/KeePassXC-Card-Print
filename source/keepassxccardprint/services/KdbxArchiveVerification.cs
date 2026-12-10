using KeePassXC.Kdbx;
using KeePassXCCardPrint.Models;
using static KeePassXCCardPrint.Services.KdbxArchiveWriter;

namespace KeePassXCCardPrint.Services;

// Compare the reopened encrypted result directly to the detached source, not
// to the intermediate writer model. Only stable structural labels can escape.
internal sealed class KdbxArchiveVerification(DateTime changed, CancellationToken token)
{
    internal static void Verify(ArchiveDatabase expected, KdbxDatabase reopened, DateTime changed, CancellationToken token)
        => new KdbxArchiveVerification(changed, token).Compare(expected, reopened);

    private void Check(bool equal, string label)
    {
        token.ThrowIfCancellationRequested();
        if (!equal) throw new KdbxArchiveWriteException("SemanticMismatch", [label]);
    }

    private void Compare(ArchiveDatabase expected, KdbxDatabase source)
    {
        Check(source.Version.Major == 4 && source.Version.Minor == 1, "output version");
        Check(source.Settings.Cipher == CipherAlgorithm.Aes256Cbc && source.Settings.IsCompressed &&
            source.Settings.InnerStreamAlgorithm == ProtectedStreamAlgorithm.ChaCha20, "output cipher and compression");
        Check(source.Settings.Kdf is Argon2Kdf kdf && kdf.Type == Argon2Type.Id && kdf.Version == 0x13 &&
            kdf.MemoryKib == MemoryKib && kdf.Iterations == Iterations && kdf.Parallelism == Parallelism, "output KDF");
        Check(!source.HasUnsupportedContent && !source.HasPreservedContent, "unrepresented output content");
        Check(source.RootGroup.Uuid == expected.RootUuid, "root identity");
        Check(source.GetReferenceIssues().SequenceEqual(expected.ReferenceIssues), "reference diagnostics");
        CompareOptionalBytes(source.Settings.PublicCustomData, expected.PublicCustomData);
        CompareOptionalBytes(source.Settings.LegacyHeaderComment, expected.LegacyHeaderComment);
        CompareMetadata(source.Metadata, expected.Metadata);
        CompareGroup(source.RootGroup, expected.Root, null);
        Check(source.DeletedObjects.Count == expected.DeletedObjects.Count, "deleted object count");
        for (int i = 0; i < source.DeletedObjects.Count; i++)
            Check(source.DeletedObjects[i].Uuid == expected.DeletedObjects[i].Uuid &&
                source.DeletedObjects[i].DeletionTime == NormalizeDate(expected.DeletedObjects[i].DeletionTime), "deleted object identity/time");
    }

    private void CompareOptionalBytes(byte[]? source, ReadOnlyMemory<byte>? actual)
    {
        Check((source is null) == (actual is null), "optional header presence");
        if (source is not null && actual is { } value) Check(source.AsSpan().SequenceEqual(value.Span), "optional header bytes");
    }

    private void CompareMetadata(Metadata source, ArchiveMetadata actual)
    {
        Check(source.Generator == actual.Generator, "metadata.Generator");
        Check(source.SettingsChanged == NormalizeDate(actual.SettingsChanged), "metadata.SettingsChanged");
        Check(source.NameChanged == NormalizeDate(actual.NameChanged), "metadata.NameChanged");
        Check(source.DescriptionChanged == NormalizeDate(actual.DescriptionChanged), "metadata.DescriptionChanged");
        Check(source.DefaultUserNameChanged == NormalizeDate(actual.DefaultUserNameChanged), "metadata.DefaultUserNameChanged");
        Check(source.MaintenanceHistoryDays32 == actual.MaintenanceHistoryDays32, "metadata.MaintenanceHistoryDays32");
        Check(source.Color == actual.Color, "metadata.Color");
        Check(source.MasterKeyChanged == changed, "metadata.MasterKeyChanged");
        Check(source.MasterKeyChangeRec == actual.MasterKeyChangeRec, "metadata.MasterKeyChangeRec");
        Check(source.MasterKeyChangeForce == actual.MasterKeyChangeForce, "metadata.MasterKeyChangeForce");
        Check(source.MasterKeyChangeForceOnce == actual.MasterKeyChangeForceOnce, "metadata.MasterKeyChangeForceOnce");
        Check(source.RecycleBinChanged == NormalizeDate(actual.RecycleBinChanged), "metadata.RecycleBinChanged");
        Check(source.EntryTemplatesGroup == actual.EntryTemplatesGroup, "metadata.EntryTemplatesGroup");
        Check(source.EntryTemplatesGroupChanged == NormalizeDate(actual.EntryTemplatesGroupChanged), "metadata.EntryTemplatesGroupChanged");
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
            Check(icon.LastModificationTime == NormalizeDate(copy.LastModificationTime), "icon.LastModificationTime");
            Check(icon.Data.AsSpan().SequenceEqual(copy.Data.Span), "custom icon bytes");
        }
    }

    private void CompareGroup(Group source, ArchiveGroup actual, Guid? parent)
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
            else throw new KdbxArchiveWriteException("SemanticMismatch", ["group child order/type"]);
        }
    }

    private void CompareRecord(Entry source, ArchiveRecord actual, Guid parent)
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
        var fields = actual.Fields.ToDictionary(f => f.Name, StringComparer.Ordinal);
        foreach (var pair in source.Strings)
        {
            fields.TryGetValue(pair.Key, out var field);
            Check(field is not null && field.Value == pair.Value.Value && field.IsProtected == pair.Value.Protected && field.SourceType == ArchiveFieldType.String, "exact field value/type/protection");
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

    private void CompareTimes(Times source, ArchiveTimes actual)
    {
        Check(source.CreationTime == NormalizeDate(actual.CreationTime), "times.CreationTime");
        Check(source.LastModificationTime == NormalizeDate(actual.LastModificationTime), "times.LastModificationTime");
        Check(source.LastAccessTime == NormalizeDate(actual.LastAccessTime), "times.LastAccessTime");
        Check(source.ExpiryTime == NormalizeDate(actual.ExpiryTime), "times.ExpiryTime");
        Check(source.LocationChanged == NormalizeDate(actual.LocationChanged), "times.LocationChanged");
        Check(source.Expires == actual.Expires, "times.Expires");
        Check(source.UsageCount64 == actual.UsageCount64, "times.UsageCount64");
    }

    private void CompareCustomData(IReadOnlyList<CustomDataItem> source, IReadOnlyList<ArchiveCustomData> actual)
    {
        Check(source.Count == actual.Count, "custom data count");
        for (int i = 0; i < source.Count; i++)
            Check(source[i].Key == actual[i].Key && source[i].Value == actual[i].Value && source[i].LastModificationTime == NormalizeDate(actual[i].LastModificationTime), "custom data key/value/time/order");
    }
}
