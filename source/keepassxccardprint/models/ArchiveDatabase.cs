using System.Security.Cryptography;

namespace KeePassXCCardPrint.Models;

// A detached, in-memory typed source snapshot, not a wire format or an archive revision.
// No database handle, key, path, UI objects or serialization contract is retained.
// Consumers borrow the graph only while its owner is alive. Do not cache child objects.
internal sealed class ArchiveDatabase : IDisposable
{
    private ArchiveGroup? _root;
    private ArchiveMetadata? _metadata;
    private IReadOnlyList<ArchiveDeletedObject>? _deletedObjects;
    private ReadOnlyMemory<byte>? _publicCustomData;
    private ReadOnlyMemory<byte>? _legacyHeaderComment;
    private readonly List<byte[]> _ownedBuffers;

    internal ArchiveDatabase(ArchiveGroup root, ArchiveMetadata metadata,
        IReadOnlyList<ArchiveDeletedObject> deletedObjects, List<byte[]> ownedBuffers,
        string version, string cipher, string kdf, bool isCompressed, string innerStream,
        ReadOnlyMemory<byte>? publicCustomData, ReadOnlyMemory<byte>? legacyHeaderComment,
        bool hasUnsupportedContent, bool hasPreservedContent, IReadOnlyList<string> referenceIssues)
    {
        _root = root;
        _metadata = metadata;
        _deletedObjects = deletedObjects;
        _ownedBuffers = ownedBuffers;
        RootUuid = root.Uuid;
        SourceVersion = version;
        CipherName = cipher;
        KdfName = kdf;
        IsCompressed = isCompressed;
        InnerStreamName = innerStream;
        _publicCustomData = publicCustomData;
        _legacyHeaderComment = legacyHeaderComment;
        HasUnsupportedContent = hasUnsupportedContent;
        HasPreservedContent = hasPreservedContent;
        ReferenceIssues = referenceIssues;
    }

    // Stable Database ID / clone resolution is deliberately not inferred from the root UUID.
    internal Guid RootUuid { get; }
    internal string SourceVersion { get; }
    internal string CipherName { get; }
    internal string KdfName { get; }
    internal bool IsCompressed { get; }
    internal string InnerStreamName { get; }
    internal bool HasUnsupportedContent { get; }
    internal bool HasPreservedContent { get; }
    // Even preserved opaque content is not exposed by the library's typed API.
    internal bool HasKnownUnrepresentedContent => HasUnsupportedContent || HasPreservedContent;
    internal IReadOnlyList<string> ReferenceIssues { get; }
    internal bool IsDisposed => _root is null;
    internal ArchiveGroup Root => _root ?? throw new ObjectDisposedException(nameof(ArchiveDatabase));
    internal ArchiveMetadata Metadata => _metadata ?? throw new ObjectDisposedException(nameof(ArchiveDatabase));
    internal IReadOnlyList<ArchiveDeletedObject> DeletedObjects => _deletedObjects ?? throw new ObjectDisposedException(nameof(ArchiveDatabase));
    internal ReadOnlyMemory<byte>? PublicCustomData { get { EnsureAlive(); return _publicCustomData; } }
    internal ReadOnlyMemory<byte>? LegacyHeaderComment { get { EnsureAlive(); return _legacyHeaderComment; } }

    private void EnsureAlive() => ObjectDisposedException.ThrowIf(IsDisposed, this);

    public void Dispose()
    {
        if (IsDisposed) return;
        foreach (var buffer in _ownedBuffers) CryptographicOperations.ZeroMemory(buffer);
        _ownedBuffers.Clear();
        _root = null;
        _metadata = null;
        _deletedObjects = null;
        _publicCustomData = null;
        _legacyHeaderComment = null;
        // Managed strings cannot be reliably zeroized. Dropping the graph releases
        // this owner's references; callers must release borrowed references as well.
    }
}

internal sealed class ArchiveMetadata
{
    internal required string? Generator { get; init; }
    internal required DateTime? SettingsChanged { get; init; }
    internal required DateTime? NameChanged { get; init; }
    internal required DateTime? DescriptionChanged { get; init; }
    internal required DateTime? DefaultUserNameChanged { get; init; }
    internal required uint? MaintenanceHistoryDays32 { get; init; }
    internal required string? Color { get; init; }
    internal required DateTime? MasterKeyChanged { get; init; }
    internal required long? MasterKeyChangeRec { get; init; }
    internal required long? MasterKeyChangeForce { get; init; }
    internal required bool? MasterKeyChangeForceOnce { get; init; }
    internal required DateTime? RecycleBinChanged { get; init; }
    internal required Guid? EntryTemplatesGroup { get; init; }
    internal required DateTime? EntryTemplatesGroupChanged { get; init; }
    internal required Guid? LastSelectedGroup { get; init; }
    internal required Guid? LastTopVisibleGroup { get; init; }
    internal required bool? ProtectTitle { get; init; }
    internal required bool? ProtectUserName { get; init; }
    internal required bool? ProtectUrl { get; init; }
    internal required bool? ProtectNotes { get; init; }
    internal required string Name { get; init; }
    internal required string Description { get; init; }
    internal required string DefaultUserName { get; init; }
    internal required bool RecycleBinEnabled { get; init; }
    internal required Guid RecycleBinUuid { get; init; }
    internal required int HistoryMaxItems { get; init; }
    internal required long HistoryMaxSize { get; init; }
    internal required bool ProtectPassword { get; init; }
    internal required IReadOnlyList<ArchiveCustomData> CustomData { get; init; }
    internal required IReadOnlyList<ArchiveIcon> CustomIcons { get; init; }
}

internal abstract class ArchiveNode
{
    internal required Guid Uuid { get; init; }
    internal required int IconId { get; init; }
    internal required Guid CustomIconUuid { get; init; }
    internal required Guid? ParentGroupUuid { get; init; }
    internal required ArchiveTimes Times { get; init; }
    internal required IReadOnlyList<ArchiveCustomData> CustomData { get; init; }
}

internal sealed class ArchiveGroup : ArchiveNode
{
    internal required string Name { get; init; }
    internal required string Notes { get; init; }
    internal required bool IsExpanded { get; init; }
    internal required bool? EnableAutoType { get; init; }
    internal required bool? EnableSearching { get; init; }
    internal required string? DefaultAutoTypeSequence { get; init; }
    internal required Guid? LastTopVisibleEntry { get; init; }
    internal required Guid? PreviousParentGroup { get; init; }
    internal required string? Tags { get; init; }
    internal required IReadOnlyList<ArchiveNode> Children { get; init; }
}

internal sealed class ArchiveRecord : ArchiveNode
{
    internal required string ForegroundColor { get; init; }
    internal required string BackgroundColor { get; init; }
    internal required string OverrideUrl { get; init; }
    internal required string Tags { get; init; }
    internal required bool? QualityCheck { get; init; }
    internal required Guid? PreviousParentGroup { get; init; }
    internal required IReadOnlyList<ArchiveField> Fields { get; init; }
    internal required IReadOnlyList<ArchiveAttachment> Attachments { get; init; }
    internal required ArchiveAutoType AutoType { get; init; }
    internal required IReadOnlyList<ArchiveRecord> History { get; init; }
}

internal enum ArchiveFieldType { String }

internal sealed class ArchiveField
{
    internal required string Name { get; init; }
    internal required string Value { get; init; }
    internal required bool IsProtected { get; init; }
    internal ArchiveFieldType SourceType => ArchiveFieldType.String;
}

internal sealed class ArchiveTimes
{
    internal required DateTime CreationTime { get; init; }
    internal required DateTime LastModificationTime { get; init; }
    internal required DateTime LastAccessTime { get; init; }
    internal required DateTime ExpiryTime { get; init; }
    internal required DateTime LocationChanged { get; init; }
    internal required bool Expires { get; init; }
    internal required ulong UsageCount64 { get; init; }
}

internal sealed class ArchiveCustomData
{
    internal required string Key { get; init; }
    internal required string Value { get; init; }
    internal required DateTime? LastModificationTime { get; init; }
}

internal sealed class ArchiveIcon
{
    internal required Guid Uuid { get; init; }
    internal required string Name { get; init; }
    internal required DateTime? LastModificationTime { get; init; }
    internal required ReadOnlyMemory<byte> Data { get; init; }
}

internal sealed class ArchiveAttachment
{
    internal required string Name { get; init; }
    internal required bool IsProtected { get; init; }
    internal required ReadOnlyMemory<byte> Data { get; init; }
}

internal sealed class ArchiveAutoType
{
    internal required bool Enabled { get; init; }
    internal required int DataTransferObfuscation { get; init; }
    internal required string DefaultSequence { get; init; }
    internal required IReadOnlyList<ArchiveAutoTypeAssociation> Associations { get; init; }
}

internal sealed class ArchiveAutoTypeAssociation
{
    internal required string Window { get; init; }
    internal required string Sequence { get; init; }
}

internal sealed class ArchiveDeletedObject
{
    internal required Guid Uuid { get; init; }
    internal required DateTime DeletionTime { get; init; }
}
