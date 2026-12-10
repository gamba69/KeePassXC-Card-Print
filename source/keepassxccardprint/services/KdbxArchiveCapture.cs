using System.Security.Cryptography;
using KeePassXC.Kdbx;
using KeePassXCCardPrint.Models;

namespace KeePassXCCardPrint.Services;

// Capture all publicly represented stored properties before the library releases
// its unlocked model. The normal print projection remains independent and unchanged.
internal static class KdbxArchiveCapture
{
    internal static ArchiveDatabase Capture(KdbxDatabase database)
    {
        var capture = new CaptureContext(database.ResourceLimits);
        try
        {
            var root = capture.CopyGroup(database.RootGroup, null, 1);
            var metadata = capture.CopyMetadata(database.Metadata);
            var deleted = Freeze(database.DeletedObjects.Select(d => new ArchiveDeletedObject
            {
                Uuid = d.Uuid,
                DeletionTime = d.DeletionTime
            }));
            var settings = database.Settings;
            var security = KdbxHeaderInfo.FromSettings(settings);
            // Settings getters already return defensive copies; take ownership of them.
            var publicData = capture.OwnOptional(settings.PublicCustomData);
            var legacy = capture.OwnOptional(settings.LegacyHeaderComment);
            return new ArchiveDatabase(root, metadata, deleted, capture.Buffers,
                database.Version.ToString(), security.Cipher, security.Kdf, settings.IsCompressed,
                settings.InnerStreamAlgorithm.ToString(), publicData, legacy,
                database.HasUnsupportedContent, database.HasPreservedContent,
                Freeze(database.GetReferenceIssues()));
        }
        catch
        {
            foreach (var buffer in capture.Buffers) CryptographicOperations.ZeroMemory(buffer);
            capture.Buffers.Clear();
            throw;
        }
    }

    private static IReadOnlyList<T> Freeze<T>(IEnumerable<T> values) => Array.AsReadOnly(values.ToArray());

    private sealed class CaptureContext(KdbxResourceLimits limits)
    {
        internal List<byte[]> Buffers { get; } = [];
        private readonly HashSet<object> _seen = new(ReferenceEqualityComparer.Instance);
        private long _binaryBytes;

        private void Visit(object node, int depth)
        {
            if (depth > Math.Min(limits.MaxXmlDepth, 256) || _seen.Count >= limits.MaxXmlNodes || !_seen.Add(node))
                throw new InvalidDataException("Archive source graph exceeds its limits or contains a repeated node.");
        }

        private void ChargeBinary(int size)
        {
            if (Buffers.Count >= limits.MaxBinaries || size > limits.MaxBinaryBytes - _binaryBytes)
                throw new InvalidDataException("Archive source binary budget exceeded.");
            _binaryBytes += size;
        }

        private ReadOnlyMemory<byte> CopyBytes(byte[] source)
        {
            ChargeBinary(source.Length);
            var copy = (byte[])source.Clone();
            Buffers.Add(copy);
            return copy;
        }

        internal ReadOnlyMemory<byte>? OwnOptional(byte[]? source)
        {
            if (source is null) return null;
            // Header data is already bounded by the library and is public (not a key).
            Buffers.Add(source);
            return new ReadOnlyMemory<byte>(source);
        }

        internal ArchiveGroup CopyGroup(Group source, Guid? parent, int depth)
        {
            Visit(source, depth);
            return new ArchiveGroup
            {
                Uuid = source.Uuid,
                IconId = source.IconId,
                CustomIconUuid = source.CustomIconUuid,
                Name = source.Name,
                Notes = source.Notes,
                IsExpanded = source.IsExpanded,
                EnableAutoType = source.EnableAutoType,
                EnableSearching = source.EnableSearching,
                DefaultAutoTypeSequence = source.DefaultAutoTypeSequence,
                LastTopVisibleEntry = source.LastTopVisibleEntry,
                PreviousParentGroup = source.PreviousParentGroup,
                Tags = source.Tags,
                ParentGroupUuid = parent,
                Times = CopyTimes(source.Times),
                CustomData = CopyCustomData(source.CustomData),
                Children = Freeze(source.Children.Select(child => child switch
                {
                    Group group => (ArchiveNode)CopyGroup(group, source.Uuid, depth + 1),
                    Entry entry => CopyRecord(entry, source.Uuid, depth + 1),
                    _ => throw new InvalidDataException("Unsupported archive source node.")
                }))
            };
        }

        private ArchiveRecord CopyRecord(Entry source, Guid parent, int depth)
        {
            Visit(source, depth);
            return new ArchiveRecord
            {
                Uuid = source.Uuid,
                IconId = source.IconId,
                CustomIconUuid = source.CustomIconUuid,
                ForegroundColor = source.ForegroundColor,
                BackgroundColor = source.BackgroundColor,
                OverrideUrl = source.OverrideUrl,
                Tags = source.Tags,
                QualityCheck = source.QualityCheck,
                PreviousParentGroup = source.PreviousParentGroup,
                ParentGroupUuid = parent,
                Times = CopyTimes(source.Times),
                CustomData = CopyCustomData(source.CustomData),
                // Enumerate exact names. Never use the case-insensitive print dictionary,
                // convenience getters or OTP normalization for an archive field.
                Fields = Freeze(source.Strings.Select(pair => new ArchiveField
                {
                    Name = pair.Key, Value = pair.Value.Value, IsProtected = pair.Value.Protected
                })),
                Attachments = Freeze(source.Binaries.Select(binary => new ArchiveAttachment
                {
                    Name = binary.Name, IsProtected = binary.IsProtected, Data = CopyBytes(binary.Data)
                })),
                AutoType = CopyAutoType(source.AutoType),
                History = Freeze(source.History.Select(history => CopyRecord(history, parent, depth + 1)))
            };
        }

        internal ArchiveMetadata CopyMetadata(Metadata source) => new()
        {
            Generator = source.Generator,
            SettingsChanged = source.SettingsChanged,
            NameChanged = source.NameChanged,
            DescriptionChanged = source.DescriptionChanged,
            DefaultUserNameChanged = source.DefaultUserNameChanged,
            MaintenanceHistoryDays32 = source.MaintenanceHistoryDays32,
            Color = source.Color,
            MasterKeyChanged = source.MasterKeyChanged,
            MasterKeyChangeRec = source.MasterKeyChangeRec,
            MasterKeyChangeForce = source.MasterKeyChangeForce,
            MasterKeyChangeForceOnce = source.MasterKeyChangeForceOnce,
            RecycleBinChanged = source.RecycleBinChanged,
            EntryTemplatesGroup = source.EntryTemplatesGroup,
            EntryTemplatesGroupChanged = source.EntryTemplatesGroupChanged,
            LastSelectedGroup = source.LastSelectedGroup,
            LastTopVisibleGroup = source.LastTopVisibleGroup,
            ProtectTitle = source.ProtectTitle,
            ProtectUserName = source.ProtectUserName,
            ProtectUrl = source.ProtectUrl,
            ProtectNotes = source.ProtectNotes,
            Name = source.Name,
            Description = source.Description,
            DefaultUserName = source.DefaultUserName,
            RecycleBinEnabled = source.RecycleBinEnabled,
            RecycleBinUuid = source.RecycleBinUuid,
            HistoryMaxItems = source.HistoryMaxItems,
            HistoryMaxSize = source.HistoryMaxSize,
            ProtectPassword = source.ProtectPassword,
            CustomData = CopyCustomData(source.CustomData),
            CustomIcons = Freeze(source.CustomIcons.Select(icon => new ArchiveIcon
            {
                Uuid = icon.Uuid,
                Name = icon.Name,
                LastModificationTime = icon.LastModificationTime,
                Data = CopyBytes(icon.Data)
            }))
        };
    }

    private static ArchiveTimes CopyTimes(Times source) => new()
    {
        CreationTime = source.CreationTime,
        LastModificationTime = source.LastModificationTime,
        LastAccessTime = source.LastAccessTime,
        ExpiryTime = source.ExpiryTime,
        LocationChanged = source.LocationChanged,
        Expires = source.Expires,
        UsageCount64 = source.UsageCount64,
    };

    private static IReadOnlyList<ArchiveCustomData> CopyCustomData(IEnumerable<CustomDataItem> source) =>
        Freeze(source.Select(item => new ArchiveCustomData
        {
            Key = item.Key, Value = item.Value, LastModificationTime = item.LastModificationTime
        }));

    private static ArchiveAutoType CopyAutoType(AutoType source) => new()
    {
        Enabled = source.Enabled,
        DataTransferObfuscation = source.DataTransferObfuscation,
        DefaultSequence = source.DefaultSequence,
        Associations = Freeze(source.Associations.Select(item => new ArchiveAutoTypeAssociation
        {
            Window = item.Window, Sequence = item.Sequence
        }))
    };
}
