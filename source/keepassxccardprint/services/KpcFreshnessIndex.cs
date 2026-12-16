using System.Collections.Concurrent;
using System.Security.Cryptography;
using KeePassXCCardPrint.Archive;
using KeePassXCCardPrint.Models;

namespace KeePassXCCardPrint.Services;

// Current authenticated open snapshot only. This index holds protected tags
// and UUIDs, not a key, selected CBOR, decrypted fields or a borrowed graph.
internal sealed class KpcFreshnessIndex
{
    private readonly HashSet<Guid> _entries;
    private readonly Dictionary<Guid, byte[]> _ordinary = new();
    private readonly ConcurrentDictionary<Guid, byte[]> _archive = new();
    private readonly HashSet<Guid> _missingFields = new();
    private readonly byte[]? _keyId;
    private readonly bool _identified;
    private Guid? _database;
    private KpcFreshnessIndex(IEnumerable<Guid> entries, byte[]? keyId, Guid? database, bool identified)
    { _entries = entries.ToHashSet(); _keyId = keyId; _database = database; _identified = identified; }
    internal static KpcFreshnessIndex Empty { get; } = new([], null, null, false);
    internal static KpcFreshnessIndex Capture(ArchiveDatabase? archive, Guid root, IReadOnlyList<VaultRecord> records,
        KpcMetadataState? state, KpcVerificationKey? key, CancellationToken token = default)
    {
        var index = new KpcFreshnessIndex(records.Select(r => r.Uuid), key?.KeyId, state?.DatabaseId, true);
        if (key is null) return index;
        foreach (var r in records)
        {
            token.ThrowIfCancellationRequested();
            try { index._ordinary[r.Uuid] = key.Ordinary(root, r); }
            catch (Exception ex) when (ex is ArgumentException or CryptographicException) { } // unrepresentable source: unknown
        }
        if (archive is null || state is null || archive.HasKnownUnrepresentedContent) return index;
        using var identity = KpcSourceIdentity.BindConfirmed(archive, state.DatabaseId, root,
            state.Records.Where(r => r.RecordId.HasValue).ToDictionary(r => r.EntryUuid, r => r.RecordId!.Value));
        foreach (var revision in state.Revisions)
        {
            token.ThrowIfCancellationRequested();
            if (!KpcVerificationKey.SameKey(revision.Verification, index._keyId) || !index._entries.Contains(revision.EntryUuid)) continue;
            try
            {
                var mode = (KpcSelectionMode)revision.Mode;
                var (entry, _) = identity.Find(archive, revision.EntryUuid, token);
                if (mode != KpcSelectionMode.Full && !revision.Fields.All(name => entry.Fields.Any(f => f.Name == name)))
                { index._missingFields.Add(revision.Id); continue; }
                using var doc = KpcRecordSelection.Select(archive, identity, revision.EntryUuid,
                    new(mode, (KpcSelectionFlags)revision.Flags, mode == KpcSelectionMode.Full ? null : revision.Fields), token);
                byte[] raw = KpcRecordCodec.Encode(doc, token);
                try { index._archive[revision.Id] = key.Archive(state.DatabaseId, revision.EntryUuid, revision.Id, raw); }
                finally { CryptographicOperations.ZeroMemory(raw); }
            }
            catch (Exception ex) when (ex is KpcException or ArgumentException or InvalidOperationException or OverflowException or CryptographicException)
            { } // never infer a stale result from an unsupported codec or selection failure
        }
        return index;
    }
    internal byte[]? OrdinaryTag(Guid entry) => _ordinary.GetValueOrDefault(entry)?.ToArray();
    internal KpcFreshness Ordinary(Guid entry, KpcOrdinaryState? state) => state is null ? KpcFreshness.Unknown :
        KpcVerificationKey.Compare(state.Verification, _ordinary.GetValueOrDefault(entry));
    internal KpcFreshness Archive(Guid database, KpcStateRevision revision)
    {
        if (!_identified || (_database.HasValue && _database != database)) return KpcFreshness.Unknown;
        if (!_entries.Contains(revision.EntryUuid)) return KpcFreshness.Deleted;
        if (!KpcVerificationKey.SameKey(revision.Verification, _keyId)) return KpcFreshness.Unknown;
        if (_missingFields.Contains(revision.Id)) return KpcFreshness.Stale;
        return KpcVerificationKey.Compare(revision.Verification, _archive.GetValueOrDefault(revision.Id));
    }
    internal void ResetArchiveIdentity() { _database = null; _archive.Clear(); _missingFields.Clear(); }
    // Only a plan from this same immutable source snapshot is admitted by the
    // view model. Remember tags after a durable result, never merely previewed.
    internal void Remember(KpcPrintPlan plan)
    {
        foreach (var pair in plan.Verification)
            if (KpcVerificationKey.SameKey(pair.Value, _keyId)) _archive[pair.Key] = pair.Value.ToArray();
    }
}
