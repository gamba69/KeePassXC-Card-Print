using System.Security.Cryptography;
using KeePassXC.Kdbx;

namespace KeePassXCCardPrint.Services;

// This service only prepares a candidate. It never claims a source-file commit
// lease, and must not replace the source database by itself.
internal static class KpcMetadataStateCandidate
{
    internal static string? ReadValue(Guid root, IEnumerable<CustomDataItem> metadata, CancellationToken ct = default)
    {
        string? value = null;
        foreach (var item in metadata)
        {
            ct.ThrowIfCancellationRequested();
            if (!item.Key.StartsWith(VaultMetadataStore.Family, StringComparison.OrdinalIgnoreCase)) continue;
            // Unknown and experimental namespaces require an explicit migration.
            KpcMetadataCodec.Require(item.Key == KpcMetadataCodec.Key && value is null && item.Value is not null);
            value = item.Value;
        }
        if (value is not null) _ = KpcMetadataCodec.Decode(value, root, ct);
        return value;
    }

    // expected is the exact persisted string, not a re-encoded or re-compressed value.
    // A null next means clear, not an empty replacement object.
    internal static byte[] Prepare(string source, string candidate, CompositeKey key, Guid root,
        string? expected, KpcMetadataState? next, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (expected is null && next is null) throw new InvalidDataException("No KPC metadata change.");
        var old = expected is null ? null : KpcMetadataCodec.Decode(expected, root, ct);
        if (next is not null)
        {
            KpcMetadataCodec.Require(next.RootUuid == root && (old is null || old.DatabaseId == next.DatabaseId));
        }
        string? value = next is null ? null : KpcMetadataCodec.Encode(next, ct);
        using var guard = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        byte[] hash = Hash(guard, ct);
        using (var fresh = KdbxDatabase.OpenWithKey(source, key, ct))
        {
            KpcMetadataCodec.Require(fresh.RootGroup.Uuid == root);
            if (!string.Equals(ReadValue(root, fresh.Metadata.CustomData, ct), expected, StringComparison.Ordinal))
                throw new InvalidDataException("KPC metadata source state conflict.");
        }
        KdbxMetadataChange change = expected is null ? KdbxMetadataChange.Add(KpcMetadataCodec.Key, value!) :
            value is null ? KdbxMetadataChange.Remove(KpcMetadataCodec.Key, expected) :
            KdbxMetadataChange.Replace(KpcMetadataCodec.Key, expected, value);
        return Publish(source, candidate, key, hash, [change], ct);
    }

    // Explicit conversion of a recognized, previously persisted experimental store.
    // The old object parser validates ownership, causal chains and archive geometry.
    // Never reinterpret an unknown namespace, and never infer physical print evidence.
    internal static KpcMetadataState ConvertExperimental(VaultMetadataStore old, CancellationToken ct = default)
    {
        var identity = old.Identity ?? throw new InvalidDataException("KPC metadata identity missing.");
        var records = old.RecordIds.Select(p =>
        {
            ct.ThrowIfCancellationRequested();
            KpcOrdinaryState? ordinary = null;
            if (old.Statuses.TryGetValue(p.Key, out var o))
                ordinary = new(o.Tracked, o.TotalParts, o.PrintedParts.ToArray(), null, null, null, KpcPrintEvidence.Unknown);
            return new KpcStateRecord(p.Key, p.Value, ordinary);
        }).ToArray();
        var revisions = old.Revisions.Values.Select(r =>
        {
            ct.ThrowIfCancellationRequested(); var p = old.Passports[r.RevisionId];
            KpcMetadataCodec.Require(p.CborSchema == 1 && p.CompressionProfile == 1 && p.BrotliQuality == 6 && p.BrotliWindow == 22);
            var profile = new KpcStateProfile(p.Density, p.Capacity, p.QrSideMm, p.MemoryKib, p.Iterations, p.Parallelism, p.Salt.ToUpperInvariant());
            return new KpcStateRevision(r.RevisionId, r.EntryUuid, r.Anonymized, p.Mode, p.Flags, p.Fields.ToArray(),
                p.RawLength, p.CompressedLength, profile, p.Nonce.ToUpperInvariant(), null, null);
        }).ToArray();
        KpcStateFace Face(VaultMetaSide side) => new(side.RevisionId, side.Index, KpcPrintEvidence.Unknown);
        var cards = old.Cards.Values.Select(c => new KpcStateCard(c.CardId, Face(c.A), c.B is null ? null : Face(c.B))).ToArray();
        var state = new KpcMetadataState(identity.DatabaseId, identity.RootUuid, Guid.NewGuid(), old.HasMigration, records, revisions, cards);
        _ = KpcMetadataCodec.EncodeRaw(state, ct);
        return state;
    }

    internal static byte[] PrepareExperimentalMigration(string source, string candidate, CompositeKey key,
        Guid root, VaultMetadataStore expected, CancellationToken ct = default)
    {
        var next = ConvertExperimental(expected, ct);
        KpcMetadataCodec.Require(next.RootUuid == root);
        string value = KpcMetadataCodec.Encode(next, ct);
        using var guard = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        byte[] hash = Hash(guard, ct);
        using (var fresh = KdbxDatabase.OpenWithKey(source, key, ct))
        {
            KpcMetadataCodec.Require(fresh.RootGroup.Uuid == root);
            var actual = VaultMetadataStore.Read(root, fresh.Metadata.CustomData);
            if (actual.Objects.Count != expected.Objects.Count || expected.Objects.Any(p => !actual.Objects.TryGetValue(p.Key, out string? v) || v != p.Value))
                throw new InvalidDataException("KPC metadata source state conflict.");
        }
        var changes = expected.Objects.OrderBy(x => x.Key, StringComparer.Ordinal)
            .Select(x => KdbxMetadataChange.Remove(x.Key, x.Value)).ToList();
        changes.Add(KdbxMetadataChange.Add(KpcMetadataCodec.Key, value));
        return Publish(source, candidate, key, hash, changes, ct);
    }

    private static byte[] Publish(string source, string candidate, CompositeKey key, byte[] hash,
        IReadOnlyList<KdbxMetadataChange> changes, CancellationToken ct)
    {
        byte[] actual = KdbxMetadataUpdate.PrepareChanges(source, candidate, key, VaultMetadataStore.Prefix, changes, ct);
        if (!CryptographicOperations.FixedTimeEquals(actual, hash))
        {
            File.Delete(candidate); // only the freshly published candidate in a trusted directory
            throw new InvalidDataException("KPC metadata source changed during preparation.");
        }
        return actual;
    }
    private static byte[] Hash(FileStream stream, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        KpcMetadataCodec.Require(stream.Length <= new KdbxResourceLimits().MaxFileBytes);
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[64 * 1024];
        int read;
        while ((read = stream.Read(buffer)) != 0)
        { ct.ThrowIfCancellationRequested(); h.AppendData(buffer, 0, read); }
        return h.GetHashAndReset();
    }
}
