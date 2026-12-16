using System.Text.Json.Serialization;

namespace KeePassXCCardPrint.Services;

internal enum KpcPendingPhase { Reserved, Ready, Uncertain }
internal sealed record KpcPendingChange<T>(Guid Id, T? Before, T? After) where T : class;
// Only changed objects, not a second full state or an event journal. The path is
// local binding information and is protected with the rest of the pending data.
internal sealed record KpcPendingDelta(int Version, string Source, Guid Root, Guid Database,
    Guid? BaseCommit, Guid Commit, string? InitialFileHash, bool BeforeMigrated, bool AfterMigrated,
    KpcPendingPhase Phase, KpcPendingChange<KpcStateRecord>[] Records,
    KpcPendingChange<KpcStateRevision>[] Revisions, KpcPendingChange<KpcStateCard>[] Cards)
{
    // Optional for existing slots. Encrypted-file fingerprint, not a secret
    // fingerprint. Written only when a Ready commit is about to replace source.
    public string? PreparedFileHash { get; init; }
    public KpcPendingDelta? ReservedPrior { get; init; }
    // Only checkpointed observations may be accepted after a crash; an initial
    // reservation describes planned output, not evidence of output.
    public bool ObservedOutput { get; init; }
}

// The .NET 10 fast-path emitter writes byte[] properties via WriteBase64String
// (ReadOnlySpan<byte>), which maps a null array to an empty Base64 string.
// Pending must preserve null vs. zero-length vs. a valid 32-byte verification.
// Source-generated metadata mode remains reflection-free and Native AOT safe.
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(KpcPendingDelta))]
[JsonSerializable(typeof(KpcStateRecord))]
[JsonSerializable(typeof(KpcStateRevision))]
[JsonSerializable(typeof(KpcStateCard))]
internal partial class KpcPendingJson : JsonSerializerContext { }

internal static class KpcPendingChanges
{
    // Compare logical values rather than JSON serializer output. Keep array order
    // and null distinct from an empty value; do not relax optimistic conflicts.
    private static bool Equal<T>(T? a, T? b, Func<T, T, bool> equal) where T : class =>
        a is null || b is null ? a is null && b is null : equal(a, b);
    private static bool BytesEqual(byte[]? a, byte[]? b) =>
        a is null || b is null ? a is null && b is null : a.AsSpan().SequenceEqual(b);
    private static bool OrdinaryEqual(KpcOrdinaryState a, KpcOrdinaryState b) =>
        a.Tracked == b.Tracked && a.TotalParts == b.TotalParts &&
        a.PrintedParts is not null && b.PrintedParts is not null &&
        a.PrintedParts.AsSpan().SequenceEqual(b.PrintedParts) &&
        a.LastUtcSeconds == b.LastUtcSeconds && a.Count == b.Count &&
        BytesEqual(a.Verification, b.Verification) && a.Evidence == b.Evidence;
    private static bool RecordEqual(KpcStateRecord a, KpcStateRecord b) =>
        a.EntryUuid == b.EntryUuid && a.RecordId == b.RecordId && Equal(a.Ordinary, b.Ordinary, OrdinaryEqual);
    private static bool RevisionEqual(KpcStateRevision a, KpcStateRevision b) =>
        a.Id == b.Id && a.EntryUuid == b.EntryUuid && a.Anonymized == b.Anonymized &&
        a.Mode == b.Mode && a.Flags == b.Flags && a.Fields is not null && b.Fields is not null &&
        a.Fields.SequenceEqual(b.Fields, StringComparer.Ordinal) &&
        a.RawLength == b.RawLength && a.CompressedLength == b.CompressedLength && a.Profile == b.Profile &&
        a.Nonce == b.Nonce && a.UtcSeconds == b.UtcSeconds && BytesEqual(a.Verification, b.Verification);
    private static bool CardEqual(KpcStateCard a, KpcStateCard b) =>
        a.Id == b.Id && a.A == b.A && a.B == b.B;
    private static void Require(bool valid, string invariant)
    {
        if (valid) return;
        var ex = new InvalidDataException("KPC pending invariant: " + invariant);
        ex.Data["KpcMetadataInvariant"] = "pending." + invariant;
        throw ex;
    }
    internal static string PathKey(string path) => Path.GetFullPath(path);
    internal static bool SamePath(string a, string b) => string.Equals(PathKey(a), PathKey(b),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    internal static KpcPendingDelta Create(string source, KpcMetadataState? before, KpcMetadataState after,
        byte[] fileHash, KpcPendingPhase phase)
    {
        _ = KpcMetadataCodec.Encode(after);
        if (before is not null) _ = KpcMetadataCodec.Encode(before);
        KpcMetadataCodec.Require(fileHash.Length == 32 && (before is null ||
            before.RootUuid == after.RootUuid && before.DatabaseId == after.DatabaseId && before.LastCommit != after.LastCommit));
        var d = new KpcPendingDelta(1, PathKey(source), after.RootUuid, after.DatabaseId, before?.LastCommit,
            after.LastCommit, before is null ? Convert.ToHexString(fileHash) : null,
            before?.Migrated ?? false, after.Migrated, phase,
            Diff(before?.Records ?? [], after.Records, r => r.EntryUuid, RecordEqual),
            Diff(before?.Revisions ?? [], after.Revisions, r => r.Id, RevisionEqual),
            Diff(before?.Cards ?? [], after.Cards, r => r.Id, CardEqual));
        Validate(d); return d;
    }
    private static KpcPendingChange<T>[] Diff<T>(T[] before, T[] after, Func<T, Guid> id, Func<T, T, bool> equal) where T : class
    {
        var a = before.ToDictionary(id); var b = after.ToDictionary(id);
        return a.Keys.Union(b.Keys).Order().Select(k => new KpcPendingChange<T>(k, a.GetValueOrDefault(k), b.GetValueOrDefault(k)))
            .Where(c => !Equal(c.Before, c.After, equal)).ToArray();
    }
    private static void ValidateChanges<T>(KpcPendingChange<T>[] changes, int max, Func<T, Guid> id, Func<T, T, bool> equal) where T : class
    {
        Require(changes is not null && changes.Length <= max, "change-list.bounds");
        var ids = new HashSet<Guid>();
        foreach (var c in changes!)
            Require(c is not null && c.Id != Guid.Empty && ids.Add(c.Id) &&
                (c.Before is null || id(c.Before) == c.Id) && (c.After is null || id(c.After) == c.Id) &&
                !Equal(c.Before, c.After, equal), "change-list.identity-or-noop");
    }
    internal static void Validate(KpcPendingDelta d)
    {
        Require(d.Version == 1 && d.Source is { Length: > 0 and <= 32767 } && Path.IsPathFullyQualified(d.Source) &&
            d.Root != Guid.Empty && d.Database != Guid.Empty && d.Commit != Guid.Empty && d.BaseCommit != Guid.Empty && d.BaseCommit != d.Commit &&
            (d.Phase is KpcPendingPhase.Reserved or KpcPendingPhase.Ready or KpcPendingPhase.Uncertain) &&
            (d.BaseCommit.HasValue ? d.InitialFileHash is null : d.InitialFileHash is { Length: 64 } && d.InitialFileHash.All(Uri.IsHexDigit)) &&
            (!d.BeforeMigrated || d.AfterMigrated), "delta.header");
        Require(d.PreparedFileHash is null || (d.Phase == KpcPendingPhase.Ready &&
            d.PreparedFileHash.Length == 64 && d.PreparedFileHash.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F')),
            "delta.prepared-fingerprint");
        Require(!d.ObservedOutput || d.Phase == KpcPendingPhase.Reserved, "delta.observed-output");
        if (d.ReservedPrior is { } prior)
        {
            Require(d.Phase == KpcPendingPhase.Reserved && prior.Phase == KpcPendingPhase.Ready &&
                prior.ReservedPrior is null && prior.PreparedFileHash is null && prior.Root == d.Root &&
                prior.Database == d.Database && prior.BaseCommit == d.BaseCommit && prior.InitialFileHash == d.InitialFileHash &&
                SamePath(prior.Source, d.Source), "delta.reservation-prior");
            Validate(prior);
        }
        ValidateChanges(d.Records, KpcMetadataCodec.MaxRecords * 2, r => r.EntryUuid, RecordEqual);
        ValidateChanges(d.Revisions, KpcMetadataCodec.MaxRevisions * 2, r => r.Id, RevisionEqual);
        ValidateChanges(d.Cards, KpcMetadataCodec.MaxCards * 2, r => r.Id, CardEqual);
        if (d.BaseCommit.HasValue)
            Require(d.BeforeMigrated != d.AfterMigrated || d.Records.Length + d.Revisions.Length + d.Cards.Length > 0, "delta.empty");
        if (!d.BaseCommit.HasValue) Require(!d.BeforeMigrated && d.Records.All(c => c.Before is null) &&
            d.Revisions.All(c => c.Before is null) && d.Cards.All(c => c.Before is null), "delta.initial-before");
    }
    private static T[] Apply<T>(T[] actual, KpcPendingChange<T>[] changes, Func<T, Guid> id, Func<T, T, bool> equal, bool replay, string kind) where T : class
    {
        var values = actual.ToDictionary(id);
        foreach (var c in changes)
        {
            // A changed value equal to After under a different commit is not proof
            // of replay. Do not increment a count or resurrect a cleared object.
            Require(Equal(values.GetValueOrDefault(c.Id), replay ? c.After : c.Before, equal),
                kind + (replay ? ".replay-after" : ".expected-before"));
            if (replay) continue;
            if (c.After is null) values.Remove(c.Id); else values[c.Id] = c.After;
        }
        return values.Values.ToArray();
    }
    internal static KpcMetadataState Reconcile(KpcPendingDelta d, string source, Guid root, KpcMetadataState? actual,
        byte[] fileHash, out bool replay)
    {
        Validate(d);
        Require(d.Phase == KpcPendingPhase.Ready && SamePath(d.Source, source) && d.Root == root && fileHash.Length == 32, "reconcile.binding");
        replay = actual?.LastCommit == d.Commit;
        if (actual is null)
        {
            Require(d.BaseCommit is null && string.Equals(d.InitialFileHash, Convert.ToHexString(fileHash), StringComparison.Ordinal), "reconcile.initial-fingerprint");
            actual = new(d.Database, root, d.Commit, false, [], [], []);
        }
        else
        {
            Require(actual.DatabaseId == d.Database && actual.RootUuid == root && (replay || d.BaseCommit.HasValue), "reconcile.identity");
        }
        // A change in migration state is conservatively a conflict; no import is
        // silently resurrected. Disjoint object changes can be merged.
        Require(actual.Migrated == (replay ? d.AfterMigrated : d.BeforeMigrated), "reconcile.migration");
        var result = actual with { LastCommit = d.Commit, Migrated = d.AfterMigrated,
            Records = Apply(actual.Records, d.Records, r => r.EntryUuid, RecordEqual, replay, "record"),
            Revisions = Apply(actual.Revisions, d.Revisions, r => r.Id, RevisionEqual, replay, "revision"),
            Cards = Apply(actual.Cards, d.Cards, r => r.Id, CardEqual, replay, "card") };
        // Revalidate cross-object dependencies, canonical order and encoded budget.
        _ = KpcMetadataCodec.Encode(result);
        return result;
    }
}
