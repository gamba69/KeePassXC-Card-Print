using KeePassXC.Kdbx;
using KeePassXCCardPrint.Models;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.Archive;

// Independent single-record recovery path for the core and its regression gate.
// Database-wide settings, unrelated entries and tombstones are not part of a
// record archive. A new database receives fresh defaults. Multi-record merge and
// revision choice belong to the recovery workspace, not to the codec.
internal static class KpcRecoveryProjection
{
    internal static void WriteSingle(KpcRecordDocument doc, string destination, string newPassword,
        CancellationToken token = default)
    {
        KpcRecordCodec.Validate(doc); token.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(newPassword)) throw new KdbxArchiveWriteException("PasswordRequired");
        ArchiveNode child = doc.Entry;
        for (int i = doc.Groups.Count - 1; i >= 0; i--)
        {
            var g = doc.Groups[i];
            child = new ArchiveGroup
            {
                Uuid = g.Uuid, ParentGroupUuid = g.ParentGroupUuid, IconId = g.IconId, CustomIconUuid = g.CustomIconUuid,
                Times = g.Times, CustomData = g.CustomData, Name = g.Name, Notes = g.Notes, IsExpanded = g.IsExpanded,
                EnableAutoType = g.EnableAutoType, EnableSearching = g.EnableSearching, DefaultAutoTypeSequence = g.DefaultAutoTypeSequence,
                LastTopVisibleEntry = g.LastTopVisibleEntry, PreviousParentGroup = g.PreviousParentGroup, Tags = g.Tags, Children = [child]
            };
        }
        var root = (ArchiveGroup)child;
        using var fresh = KdbxDatabase.Create(newPassword);
        fresh.RootGroup.Uuid = root.Uuid;
        using var defaults = KdbxArchiveCapture.Capture(fresh);
        var d = defaults.Metadata;
        var metadata = new ArchiveMetadata
        {
            Generator = d.Generator, SettingsChanged = d.SettingsChanged, NameChanged = d.NameChanged,
            DescriptionChanged = d.DescriptionChanged, DefaultUserNameChanged = d.DefaultUserNameChanged,
            MaintenanceHistoryDays32 = d.MaintenanceHistoryDays32, Color = d.Color, MasterKeyChanged = d.MasterKeyChanged,
            MasterKeyChangeRec = d.MasterKeyChangeRec, MasterKeyChangeForce = d.MasterKeyChangeForce,
            MasterKeyChangeForceOnce = d.MasterKeyChangeForceOnce, RecycleBinChanged = d.RecycleBinChanged,
            EntryTemplatesGroup = null, EntryTemplatesGroupChanged = d.EntryTemplatesGroupChanged,
            LastSelectedGroup = root.Uuid, LastTopVisibleGroup = root.Uuid, ProtectTitle = d.ProtectTitle,
            ProtectUserName = d.ProtectUserName, ProtectUrl = d.ProtectUrl, ProtectNotes = d.ProtectNotes,
            Name = d.Name, Description = d.Description, DefaultUserName = d.DefaultUserName,
            RecycleBinEnabled = false, RecycleBinUuid = Guid.Empty, HistoryMaxItems = d.HistoryMaxItems,
            HistoryMaxSize = d.HistoryMaxSize, ProtectPassword = d.ProtectPassword, CustomData = d.CustomData, CustomIcons = doc.Icons
        };
        // The document owns all binary data. These temporary snapshots borrow it
        // synchronously; their empty owned-buffer lists prevent double clearing.
        ArchiveDatabase Graph(IReadOnlyList<string> issues) => new(root, metadata, [], [],
            "4.1", "AES", "Argon2id", true, "ChaCha20", null, null, false, false, issues);
        using var initial = Graph([]);
        var diagnostics = KdbxArchiveWriter.InspectProjectedReferences(initial, newPassword, token);
        using var projected = Graph(diagnostics);
        KdbxArchiveWriter.Write(projected, destination, newPassword, token);
    }
}
