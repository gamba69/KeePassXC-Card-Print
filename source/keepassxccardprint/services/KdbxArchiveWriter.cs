using System.Security.Cryptography;
using KeePassXC.Kdbx;
using KeePassXCCardPrint.Models;

namespace KeePassXCCardPrint.Services;

internal enum KdbxArchiveWriteStage { Preparing, Writing, Verifying }

// Only structural codes are exposed; never include field names, values, paths or raw XML.
internal sealed class KdbxArchiveWriteException(string code, string[]? issues = null)
    : Exception("KDBX archive write refused: " + code)
{
    internal string Code { get; } = code;
    internal IReadOnlyList<string> Issues { get; } = Array.AsReadOnly(issues ?? []);
}

// Explicit new-file operation; not an edit of the original KDBX. The caller owns
// the source snapshot, must keep it alive throughout, and supplies the new password.
internal static class KdbxArchiveWriter
{
    internal const int MemoryKib = 64 * 1024;
    internal const int Iterations = 3;
    internal const int Parallelism = 2;
    internal static void Write(ArchiveDatabase source, string destination, string newPassword,
        CancellationToken token = default, Action<KdbxArchiveWriteStage>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        token.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(source.IsDisposed, source);
        if (string.IsNullOrEmpty(newPassword)) throw new KdbxArchiveWriteException("PasswordRequired");
        if (source.HasKnownUnrepresentedContent) throw new KdbxArchiveWriteException("UnrepresentedContent");
        var sourceConflicts = source.ReferenceIssues.Where(IsIdentityConflict).ToArray();
        if (sourceConflicts.Length != 0) throw new KdbxArchiveWriteException("IdentityConflict", sourceConflicts);
        if (source.LegacyHeaderComment is not null)
            throw new KdbxArchiveWriteException("IncompatibleFormat", ["Header.CommentRequiresV3"]);
        var target = Path.GetFullPath(destination);
        if (!string.Equals(Path.GetExtension(target), ".kdbx", StringComparison.OrdinalIgnoreCase))
            throw new KdbxArchiveWriteException("DestinationExtension");
        var directory = Path.GetDirectoryName(target)!;
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("Recovery destination directory does not exist.");
        RequireNewDestination(target);
        progress?.Invoke(KdbxArchiveWriteStage.Preparing);
        token.ThrowIfCancellationRequested();
        var settings = new KdbxSettings
        {
            Format = KdbxFormat.Kdbx4,
            SaveVersionMode = KdbxSaveVersionMode.Explicit,
            TargetVersion = new KdbxVersion(4, 1),
            Cipher = CipherAlgorithm.Aes256Cbc,
            InnerStreamAlgorithm = ProtectedStreamAlgorithm.ChaCha20,
            IsCompressed = true,
            Kdf = new Argon2Kdf(RandomNumberGenerator.GetBytes(32), Parallelism, MemoryKib, Iterations, Argon2Type.Id),
            PublicCustomData = source.PublicCustomData?.ToArray()
        };
        var now = DateTime.UtcNow;
        var changed = new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
        // A fresh key is being set, not the original key. Preserve all other typed metadata.
        using var output = KdbxDatabase.Create(newPassword, settings);
        var builder = new Builder(output.ResourceLimits, token);
        // Same-directory staging gives the final rename the same filesystem. The
        // library also stages its own encrypted output and refuses existing paths.
        var temporary = Path.Combine(directory, ".kpc-recovery-" + Guid.NewGuid().ToString("N") + ".kdbx");
        bool ownsTemporary = false;
        try
        {
            builder.Fill(output, source, changed);
            var issues = output.GetSaveCompatibilityIssues();
            if (issues.Length != 0) throw new KdbxArchiveWriteException("IncompatibleFormat", issues);
            var references = output.GetReferenceIssues();
            // Stale UI/reference targets may legitimately exist in a source database;
            // preserve those unchanged. Ambiguous identities are not recoverable here.
            var invalid = references.Where(IsIdentityConflict).ToArray();
            if (invalid.Length != 0) throw new KdbxArchiveWriteException("IdentityConflict", invalid);
            if (!references.SequenceEqual(source.ReferenceIssues))
                throw new KdbxArchiveWriteException("ReferenceMismatch");
            progress?.Invoke(KdbxArchiveWriteStage.Writing);
            token.ThrowIfCancellationRequested();
            output.SaveAs(temporary, token);
            ownsTemporary = true;
            // The reconstructed model is no longer needed. Clear its binary copies
            // before reopening to reduce the lifetime of duplicate plaintext arrays.
            builder.Dispose();
            output.Dispose();
            progress?.Invoke(KdbxArchiveWriteStage.Verifying);
            token.ThrowIfCancellationRequested();
            using (var reopened = KdbxDatabase.OpenWithPassword(temporary, newPassword, ct: token))
            {
                try { KdbxArchiveVerification.Verify(source, reopened, changed, token); }
                finally { ClearReadbackBuffers(reopened); }
            }
            // No callbacks after verification. A concurrent destination creator wins;
            // File.Move(overwrite:false) is the actual no-overwrite commit boundary.
            token.ThrowIfCancellationRequested();
            RequireNewDestination(target);
            File.Move(temporary, target, overwrite: false);
            ownsTemporary = false;
        }
        finally
        {
            builder.Dispose();
            if (ownsTemporary)
            {
                try { File.Delete(temporary); }
                catch (IOException) { /* Best effort; any orphan is encrypted. */ }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    // For a newly assembled archive graph (not an opened source vault), derive the
    // expected diagnostics independently from the library before the existing
    // strict writer compares them during staging and readback. No file is written.
    internal static IReadOnlyList<string> InspectProjectedReferences(ArchiveDatabase source, string newPassword, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var database = KdbxDatabase.Create(newPassword);
        using var builder = new Builder(database.ResourceLimits, token);
        var now = DateTime.UtcNow;
        builder.Fill(database, source, new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc));
        return Array.AsReadOnly(database.GetReferenceIssues().ToArray());
    }

    private static bool IsIdentityConflict(string code) => code is
        "Reference.InvalidLiveUuid" or "Reference.InvalidIconUuid" or "Reference.IconUuidCollision"
        or "Reference.InvalidDeletedUuid" or "Reference.LiveTombstone" or "Reference.HistoryUuidMismatch";

    private static void RequireNewDestination(string path)
    {
        if (File.Exists(path) || Directory.Exists(path)) throw new KdbxArchiveWriteException("DestinationExists");
    }

    // Missing/default timestamps are represented as MinValue by the public API.
    // Treat unspecified values as UTC; never apply the local timezone implicitly.
    internal static DateTime NormalizeDate(DateTime value) => value.Kind == DateTimeKind.Local
        ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);
    internal static DateTime? NormalizeDate(DateTime? value) => value is { } date ? NormalizeDate(date) : null;

    private static void ClearReadbackBuffers(KdbxDatabase database)
    {
        foreach (var icon in database.Metadata.CustomIcons) CryptographicOperations.ZeroMemory(icon.Data);
        var pending = new Stack<object>();
        pending.Push(database.RootGroup);
        while (pending.TryPop(out var node))
        {
            if (node is Group group)
                foreach (var child in group.Children) pending.Push(child);
            else if (node is Entry entry)
            {
                foreach (var binary in entry.Binaries) CryptographicOperations.ZeroMemory(binary.Data);
                foreach (var history in entry.History) pending.Push(history);
            }
        }
    }

    private sealed class Builder(KdbxResourceLimits limits, CancellationToken token) : IDisposable
    {
        private readonly List<byte[]> _buffers = [];
        private readonly HashSet<ArchiveNode> _seen = new(ReferenceEqualityComparer.Instance);
        private long _binaryBytes;
        internal void Fill(KdbxDatabase db, ArchiveDatabase source, DateTime changed)
        {
            if (source.RootUuid != source.Root.Uuid) throw new KdbxArchiveWriteException("InvalidGraph");
            CopyMetadata(source.Metadata, db.Metadata, changed);
            CopyGroup(source.Root, db.RootGroup, null, 2);
            foreach (var item in source.DeletedObjects)
            {
                token.ThrowIfCancellationRequested();
                db.DeletedObjects.Add(new DeletedObject { Uuid = item.Uuid, DeletionTime = NormalizeDate(item.DeletionTime) });
            }
        }
        private void Visit(ArchiveNode node, Guid? parent, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (node.ParentGroupUuid != parent || depth > limits.MaxXmlDepth || _seen.Count >= limits.MaxXmlNodes || !_seen.Add(node))
                throw new KdbxArchiveWriteException("InvalidGraph");
        }
        private byte[] CopyBytes(ReadOnlyMemory<byte> source)
        {
            token.ThrowIfCancellationRequested();
            if (_buffers.Count >= limits.MaxBinaries || source.Length > limits.MaxBinaryBytes - _binaryBytes)
                throw new KdbxArchiveWriteException("ResourceLimit");
            var bytes = source.ToArray();
            _buffers.Add(bytes); _binaryBytes += bytes.Length;
            return bytes;
        }
        public void Dispose()
        {
            foreach (var bytes in _buffers) CryptographicOperations.ZeroMemory(bytes);
            _buffers.Clear();
        }

        private void CopyMetadata(ArchiveMetadata source, Metadata target, DateTime changed)
        {
            target.Generator = source.Generator;
            target.SettingsChanged = NormalizeDate(source.SettingsChanged);
            target.NameChanged = NormalizeDate(source.NameChanged);
            target.DescriptionChanged = NormalizeDate(source.DescriptionChanged);
            target.DefaultUserNameChanged = NormalizeDate(source.DefaultUserNameChanged);
            target.MaintenanceHistoryDays32 = source.MaintenanceHistoryDays32;
            target.Color = source.Color;
            target.MasterKeyChanged = changed;
            target.MasterKeyChangeRec = source.MasterKeyChangeRec;
            target.MasterKeyChangeForce = source.MasterKeyChangeForce;
            target.MasterKeyChangeForceOnce = source.MasterKeyChangeForceOnce;
            target.RecycleBinChanged = NormalizeDate(source.RecycleBinChanged);
            target.EntryTemplatesGroup = source.EntryTemplatesGroup;
            target.EntryTemplatesGroupChanged = NormalizeDate(source.EntryTemplatesGroupChanged);
            target.LastSelectedGroup = source.LastSelectedGroup;
            target.LastTopVisibleGroup = source.LastTopVisibleGroup;
            target.ProtectTitle = source.ProtectTitle;
            target.ProtectUserName = source.ProtectUserName;
            target.ProtectUrl = source.ProtectUrl;
            target.ProtectNotes = source.ProtectNotes;
            target.Name = source.Name;
            target.Description = source.Description;
            target.DefaultUserName = source.DefaultUserName;
            target.RecycleBinEnabled = source.RecycleBinEnabled;
            target.RecycleBinUuid = source.RecycleBinUuid;
            target.HistoryMaxItems = source.HistoryMaxItems;
            target.HistoryMaxSize = source.HistoryMaxSize;
            target.ProtectPassword = source.ProtectPassword;
            target.CustomData = CopyCustomData(source.CustomData);
            foreach (var icon in source.CustomIcons)
                target.CustomIcons.Add(new CustomIcon { Uuid = icon.Uuid, Name = icon.Name,
                    LastModificationTime = NormalizeDate(icon.LastModificationTime), Data = CopyBytes(icon.Data) });
        }

        private void CopyGroup(ArchiveGroup source, Group target, Guid? parent, int depth)
        {
            Visit(source, parent, depth);
            target.Uuid = source.Uuid;
            target.IconId = source.IconId;
            target.CustomIconUuid = source.CustomIconUuid;
            target.Times = CopyTimes(source.Times);
            target.CustomData = CopyCustomData(source.CustomData);
            target.Name = source.Name;
            target.Notes = source.Notes;
            target.IsExpanded = source.IsExpanded;
            target.EnableAutoType = source.EnableAutoType;
            target.EnableSearching = source.EnableSearching;
            target.DefaultAutoTypeSequence = source.DefaultAutoTypeSequence;
            target.LastTopVisibleEntry = source.LastTopVisibleEntry;
            target.PreviousParentGroup = source.PreviousParentGroup;
            target.Tags = source.Tags;
            foreach (var child in source.Children)
            {
                token.ThrowIfCancellationRequested();
                if (child is ArchiveGroup group)
                {
                    var targetGroup = new Group();
                    CopyGroup(group, targetGroup, source.Uuid, depth + 1);
                    target.AddGroup(targetGroup);
                }
                else if (child is ArchiveRecord record)
                    target.AddEntry(CopyRecord(record, source.Uuid, depth + 1));
                else throw new KdbxArchiveWriteException("InvalidGraph");
            }
        }

        private Entry CopyRecord(ArchiveRecord source, Guid parent, int depth)
        {
            Visit(source, parent, depth);
            var target = new Entry
            {
                Uuid = source.Uuid, IconId = source.IconId, CustomIconUuid = source.CustomIconUuid,
                Times = CopyTimes(source.Times), CustomData = CopyCustomData(source.CustomData),
                ForegroundColor = source.ForegroundColor,
                BackgroundColor = source.BackgroundColor,
                OverrideUrl = source.OverrideUrl,
                Tags = source.Tags,
                QualityCheck = source.QualityCheck,
                PreviousParentGroup = source.PreviousParentGroup,
                Strings = new Dictionary<string, EntryString>(StringComparer.Ordinal),
                AutoType = new AutoType { Enabled = source.AutoType.Enabled,
                    DataTransferObfuscation = source.AutoType.DataTransferObfuscation,
                    DefaultSequence = source.AutoType.DefaultSequence,
                    Associations = source.AutoType.Associations.Select(a => new AutoTypeAssociation
                    { Window = a.Window, Sequence = a.Sequence }).ToList() }
            };
            foreach (var field in source.Fields)
            {
                token.ThrowIfCancellationRequested();
                if (field.SourceType != ArchiveFieldType.String || !target.Strings.TryAdd(field.Name,
                    new EntryString { Value = field.Value, Protected = field.IsProtected }))
                    throw new KdbxArchiveWriteException("InvalidField");
            }
            foreach (var attachment in source.Attachments)
                target.Binaries.Add(new EntryBinary { Name = attachment.Name, IsProtected = attachment.IsProtected,
                    Data = CopyBytes(attachment.Data) });
            foreach (var history in source.History)
            {
                if (history.Uuid != source.Uuid || history.History.Count != 0)
                    throw new KdbxArchiveWriteException("InvalidHistory");
                target.History.Add(CopyRecord(history, parent, depth + 2));
            }
            return target;
        }

        private static Times CopyTimes(ArchiveTimes source) => new()
        {
            CreationTime = NormalizeDate(source.CreationTime),
            LastModificationTime = NormalizeDate(source.LastModificationTime),
            LastAccessTime = NormalizeDate(source.LastAccessTime),
            ExpiryTime = NormalizeDate(source.ExpiryTime),
            LocationChanged = NormalizeDate(source.LocationChanged),
            Expires = source.Expires,
            UsageCount64 = source.UsageCount64,
        };

        private static List<CustomDataItem> CopyCustomData(IReadOnlyList<ArchiveCustomData> source) =>
            source.Select(item => new CustomDataItem { Key = item.Key, Value = item.Value,
                LastModificationTime = NormalizeDate(item.LastModificationTime) }).ToList();
    }
}
