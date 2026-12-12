using System.Security.Cryptography;
using KeePassXCCardPrint.Models;

namespace KeePassXCCardPrint.Archive;

internal enum KpcSelectionMode { Full, PrintedFields, SelectedFields }
[Flags]
internal enum KpcSelectionFlags { None = 0, Attachments = 1, History = 2, CustomIcons = 4 }
internal sealed record KpcSelection(KpcSelectionMode Mode = KpcSelectionMode.Full,
    KpcSelectionFlags Flags = KpcSelectionFlags.None, IReadOnlyCollection<string>? FieldNames = null);
internal enum KpcError { Invalid, Unsupported, Limit, Integrity, Authentication, Identity, Selection }
internal sealed class KpcException(KpcError code) : Exception("KPC archive: " + code)
{
    internal KpcError Code { get; } = code;
}

internal static class KpcLimits
{
    internal const int MaxRaw = 64 * 1024 * 1024;
    // Maximum representable container using the higher-density proposed DATA profile.
    internal const int MaxEnvelope = 65535 * 596;
    internal const int MaxPacket = 2953;
    internal const int MaxCollection = 100_000;
    internal const int MaxItems = 1_000_000;
    internal const int MaxGroups = 256;
    internal const int MaxPasswordBytes = 4096;
    internal static void Require(bool value, KpcError code = KpcError.Invalid)
    { if (!value) throw new KpcException(code); }
    internal static void Id(Guid id) => Require(id != Guid.Empty, KpcError.Identity);
}

// The caller explicitly binds an identity to this specific source snapshot. No root
// UUID, path, field hash or secret is used to infer that a newly opened vault is the
// same database. History/persistence will supply the confirmed mapping later.
internal sealed class KpcSourceIdentity : IDisposable
{
    private ArchiveDatabase? _source;
    private readonly Dictionary<Guid, Guid> _records;
    private readonly HashSet<Guid> _recordIds = [];
    private Dictionary<Guid, ArchiveGroup>? _groups;
    private Dictionary<Guid, ArchiveRecord>? _entries;
    internal Guid DatabaseId { get; }
    internal Guid RootUuid { get; }
    private KpcSourceIdentity(ArchiveDatabase source, Guid databaseId, IReadOnlyDictionary<Guid, Guid>? confirmed)
    {
        ObjectDisposedException.ThrowIf(source.IsDisposed, source);
        KpcLimits.Id(source.RootUuid); KpcLimits.Id(databaseId);
        _source = source; RootUuid = source.RootUuid; DatabaseId = databaseId;
        KpcLimits.Require(confirmed is null || confirmed.Count <= KpcLimits.MaxCollection, KpcError.Limit);
        _records = confirmed is null ? [] : new Dictionary<Guid, Guid>(confirmed);
        foreach (var pair in _records)
        { KpcLimits.Id(pair.Key); KpcLimits.Id(pair.Value); KpcLimits.Require(_recordIds.Add(pair.Value), KpcError.Identity); }
    }
    internal static KpcSourceIdentity New(ArchiveDatabase source) => new(source, Guid.NewGuid(), null);
    internal static KpcSourceIdentity BindConfirmed(ArchiveDatabase source, Guid databaseId, Guid confirmedRoot,
        IReadOnlyDictionary<Guid, Guid> records)
    {
        KpcLimits.Require(source.RootUuid == confirmedRoot, KpcError.Identity);
        return new(source, databaseId, records);
    }
    internal Guid RecordId(ArchiveDatabase source, Guid entry)
    {
        KpcLimits.Require(ReferenceEquals(source, _source) && !source.IsDisposed, KpcError.Identity);
        KpcLimits.Id(entry);
        if (_records.TryGetValue(entry, out var id)) return id;
        KpcLimits.Require(_records.Count < KpcLimits.MaxCollection, KpcError.Limit);
        do { id = Guid.NewGuid(); } while (!_recordIds.Add(id));
        _records.Add(entry, id); return id;
    }
    internal (ArchiveRecord Entry, ArchiveGroup[] Path) Find(ArchiveDatabase source, Guid entry, CancellationToken token)
    {
        KpcLimits.Require(ReferenceEquals(source, _source) && !source.IsDisposed, KpcError.Identity);
        token.ThrowIfCancellationRequested();
        if (_groups is null || _entries is null)
        {
            var groups = new Dictionary<Guid, ArchiveGroup>(); var entries = new Dictionary<Guid, ArchiveRecord>();
            void Visit(ArchiveGroup g, Guid? parent, int depth)
            {
                token.ThrowIfCancellationRequested();
                KpcLimits.Require(depth <= KpcLimits.MaxGroups && groups.Count + entries.Count < KpcLimits.MaxCollection, KpcError.Limit);
                KpcLimits.Require(g.Uuid != Guid.Empty && g.ParentGroupUuid == parent && !entries.ContainsKey(g.Uuid) && groups.TryAdd(g.Uuid, g), KpcError.Identity);
                foreach (var node in g.Children)
                {
                    token.ThrowIfCancellationRequested();
                    if (node is ArchiveGroup child) Visit(child, g.Uuid, depth + 1);
                    else if (node is ArchiveRecord record)
                    {
                        KpcLimits.Require(groups.Count + entries.Count < KpcLimits.MaxCollection, KpcError.Limit);
                        KpcLimits.Require(record.Uuid != Guid.Empty && record.ParentGroupUuid == g.Uuid &&
                            !groups.ContainsKey(record.Uuid) && entries.TryAdd(record.Uuid, record), KpcError.Identity);
                    }
                    else throw new KpcException(KpcError.Invalid);
                }
            }
            Visit(source.Root, null, 1);
            _groups = groups; _entries = entries;
        }
        if (!_entries.TryGetValue(entry, out var found)) throw new KpcException(KpcError.Selection);
        var path = new List<ArchiveGroup>(); Guid? id = found.ParentGroupUuid;
        while (id is { } g) { var group = _groups[g]; path.Add(group); id = group.ParentGroupUuid; }
        path.Reverse(); return (found, path.ToArray());
    }
    internal IReadOnlyDictionary<Guid, Guid> ExportConfirmedMapping()
    { ObjectDisposedException.ThrowIf(_source is null, this); return new Dictionary<Guid, Guid>(_records); }
    public void Dispose() { _groups = null; _entries = null; _source = null; _records.Clear(); _recordIds.Clear(); }
}

// A record document is independent of other entries. Groups are the root-to-parent
// path, without unrelated children. Decoding owns binary arrays and clears them.
// A selection constructed for immediate encoding borrows the source's binary arrays.
internal sealed class KpcRecordDocument : IDisposable
{
    private readonly List<byte[]> _owned;
    internal KpcRecordDocument(List<byte[]>? owned = null) => _owned = owned ?? [];
    internal required Guid DatabaseId { get; init; }
    internal required Guid RecordId { get; init; }
    private IReadOnlyList<ArchiveGroup>? _groups;
    private ArchiveRecord? _entry;
    private IReadOnlyList<ArchiveIcon>? _icons;
    internal required IReadOnlyList<ArchiveGroup> Groups { get => _groups ?? throw new ObjectDisposedException(nameof(KpcRecordDocument)); init => _groups = value; }
    internal required ArchiveRecord Entry { get => _entry ?? throw new ObjectDisposedException(nameof(KpcRecordDocument)); init => _entry = value; }
    internal required IReadOnlyList<ArchiveIcon> Icons { get => _icons ?? throw new ObjectDisposedException(nameof(KpcRecordDocument)); init => _icons = value; }
    internal required KpcSelectionMode Mode { get; init; }
    internal required KpcSelectionFlags Flags { get; init; }
    internal bool IsDisposed { get; private set; }
    public void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        foreach (var bytes in _owned) CryptographicOperations.ZeroMemory(bytes);
        _owned.Clear(); _groups = null; _entry = null; _icons = null;
    }
}

internal static class KpcRecordSelection
{
    internal static KpcRecordDocument Select(ArchiveDatabase source, KpcSourceIdentity identity, Guid entryId,
        KpcSelection selection, CancellationToken token = default)
    {
        ObjectDisposedException.ThrowIf(source.IsDisposed, source);
        // Do not claim that an opaque extension was preserved in the paper archive.
        KpcLimits.Require(!source.HasKnownUnrepresentedContent, KpcError.Selection);
        KpcLimits.Require((selection.Mode is KpcSelectionMode.Full or KpcSelectionMode.PrintedFields or KpcSelectionMode.SelectedFields) &&
            (selection.Flags & ~(KpcSelectionFlags.Attachments | KpcSelectionFlags.History | KpcSelectionFlags.CustomIcons)) == 0, KpcError.Selection);
        bool full = selection.Mode == KpcSelectionMode.Full;
        KpcLimits.Require(full ? selection.FieldNames is null : selection.FieldNames is not null, KpcError.Selection);
        KpcLimits.Require((selection.FieldNames?.Count ?? 0) <= KpcLimits.MaxCollection, KpcError.Limit);
        var names = new HashSet<string>(selection.FieldNames ?? Array.Empty<string>(), StringComparer.Ordinal);
        KpcLimits.Require(full || names.Count == selection.FieldNames!.Count, KpcError.Selection);
        var (found, foundPath) = identity.Find(source, entryId, token);
        if (!full) KpcLimits.Require(names.IsSubsetOf(found.Fields.Select(x => x.Name)), KpcError.Selection);
        bool icons = selection.Flags.HasFlag(KpcSelectionFlags.CustomIcons);
        bool attachments = selection.Flags.HasFlag(KpcSelectionFlags.Attachments);
        bool history = selection.Flags.HasFlag(KpcSelectionFlags.History);
        var selectedIcons = new HashSet<Guid>();
        Guid Icon(Guid id) { if (!icons || id == Guid.Empty) return Guid.Empty; selectedIcons.Add(id); return id; }
        ArchiveRecord Copy(ArchiveRecord r, bool historical)
        {
            token.ThrowIfCancellationRequested();
            KpcLimits.Require(r.Uuid == entryId && r.ParentGroupUuid == found.ParentGroupUuid &&
                (!historical || r.History.Count == 0), KpcError.Identity);
            KpcLimits.Require(r.Fields.Count <= KpcLimits.MaxCollection && r.History.Count <= KpcLimits.MaxCollection &&
                r.Attachments.Count <= KpcLimits.MaxCollection, KpcError.Limit);
            return new ArchiveRecord
            {
                Uuid = r.Uuid, ParentGroupUuid = r.ParentGroupUuid, IconId = r.IconId, CustomIconUuid = Icon(r.CustomIconUuid),
                Times = r.Times, CustomData = full ? r.CustomData : [], ForegroundColor = r.ForegroundColor,
                BackgroundColor = r.BackgroundColor, OverrideUrl = full ? r.OverrideUrl : "", Tags = full ? r.Tags : "",
                QualityCheck = r.QualityCheck, PreviousParentGroup = r.PreviousParentGroup,
                Fields = r.Fields.Where(f => full || names.Contains(f.Name)).ToArray(),
                Attachments = attachments ? r.Attachments : [],
                AutoType = full ? r.AutoType : new ArchiveAutoType { Enabled = false, DataTransferObfuscation = 0, DefaultSequence = "", Associations = [] },
                History = history && !historical ? r.History.Select(h => Copy(h, true)).ToArray() : []
            };
        }
        var groups = foundPath.Select(g => new ArchiveGroup
        {
            Uuid = g.Uuid, ParentGroupUuid = g.ParentGroupUuid, IconId = g.IconId, CustomIconUuid = Icon(g.CustomIconUuid),
            Times = g.Times, CustomData = full ? g.CustomData : [], Name = g.Name, Notes = full ? g.Notes : "",
            IsExpanded = g.IsExpanded, EnableAutoType = g.EnableAutoType, EnableSearching = g.EnableSearching,
            DefaultAutoTypeSequence = full ? g.DefaultAutoTypeSequence : null, LastTopVisibleEntry = g.LastTopVisibleEntry,
            PreviousParentGroup = g.PreviousParentGroup, Tags = full ? g.Tags : null, Children = []
        }).ToArray();
        var recordCopy = Copy(found, false);
        var iconList = source.Metadata.CustomIcons.Where(i => selectedIcons.Contains(i.Uuid)).ToArray();
        KpcLimits.Require(iconList.Length == selectedIcons.Count && iconList.Select(i => i.Uuid).ToHashSet().SetEquals(selectedIcons), KpcError.Selection);
        return new KpcRecordDocument { DatabaseId = identity.DatabaseId, RecordId = identity.RecordId(source, entryId),
            Groups = groups, Entry = recordCopy, Icons = iconList, Mode = selection.Mode, Flags = selection.Flags };
    }
}
