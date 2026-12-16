using KeePassXCCardPrint.Archive;

namespace KeePassXCCardPrint.Services;

// Pure snapshot transformations; a caller must preserve the commit ID and exact
// expected snapshot across retries. A fresh operation is not a retry.
internal static class KpcMetadataMutations
{
    internal static KpcMetadataState EnsureRecords(KpcMetadataState state, IEnumerable<Guid> entries, Guid commit)
    {
        if (state.LastCommit == commit) return state;
        var records = state.Records.ToDictionary(r => r.EntryUuid);
        foreach (Guid entry in entries)
        {
            KpcMetadataCodec.Require(entry != Guid.Empty);
            if (!records.TryGetValue(entry, out var existing)) records.Add(entry, new(entry, Guid.NewGuid(), null));
            else if (existing.RecordId is null) records[entry] = existing with { RecordId = Guid.NewGuid() };
            KpcMetadataCodec.Require(records.Count <= KpcMetadataCodec.MaxRecords);
        }
        return Checked(state with { LastCommit = commit, Records = records.Values.ToArray() });
    }

    // Each change is a complete latest status for an entry, not a historical job.
    // Increment is per completed logical job/entry, never per physical side.
    internal sealed record OrdinaryChange(Guid EntryUuid, bool Tracked, int TotalParts, int[] Parts,
        long? UtcSeconds, bool Increment, byte[]? Verification, KpcPrintEvidence Evidence);
    internal static KpcMetadataState Ordinary(KpcMetadataState state, Guid commit, IReadOnlyList<OrdinaryChange> changes)
    {
        if (state.LastCommit == commit) return state;
        var records = state.Records.ToDictionary(r => r.EntryUuid);
        var seen = new HashSet<Guid>();
        foreach (var change in changes)
        {
            KpcMetadataCodec.Require(change.EntryUuid != Guid.Empty && seen.Add(change.EntryUuid));
            if (!records.TryGetValue(change.EntryUuid, out var record)) record = new(change.EntryUuid, null, null);
            var old = record.Ordinary;
            // Null migrated count means the historical total is unknown. Do not
            // manufacture a total from the legacy capped history.
            ulong? count = old is null ? 0UL : old.Count;
            if (change.Increment && count.HasValue) count = checked(count.Value + 1);
            records[change.EntryUuid] = record with
            {
                Ordinary = new(change.Tracked, change.TotalParts, change.Parts.ToArray(), change.UtcSeconds,
                    count, change.Verification?.ToArray(), change.Evidence)
            };
        }
        return Checked(state with { LastCommit = commit, Records = records.Values.ToArray() });
    }

    // A plan must already use persisted identity. Evidence comes from the actual
    // output collector, not from having generated a QR matrix or a preview.
    internal static KpcMetadataState Archive(KpcMetadataState state, Guid commit, KpcPrintPlan plan,
        long utcSeconds, IReadOnlyDictionary<(Guid CardId, KpcSide Side), KpcPrintEvidence> evidence)
    {
        if (state.LastCommit == commit) return state;
        using var lease = plan.Borrow();
        var records = state.Records.ToDictionary(r => r.EntryUuid);
        var revisions = state.Revisions.ToDictionary(r => r.Id);
        var cards = state.Cards.ToDictionary(c => c.Id);
        var seen = new HashSet<(Guid, KpcSide)>();
        foreach (var (r, p) in plan.Recipes)
        {
            KpcMetadataCodec.Require(r.DatabaseId == state.DatabaseId && records.ContainsKey(r.EntryUuid) && records[r.EntryUuid].RecordId == r.RecordId);
            KpcMetadataCodec.Require(p.CborSchema == 1 && p.CompressionProfile == 1 && p.BrotliQuality == 6 && p.BrotliWindow == 22);
            var profile = new KpcStateProfile(p.Density, p.Capacity, p.QrSideMm, p.MemoryKib, p.Iterations, p.Parallelism, p.Salt.ToUpperInvariant());
            var recipe = new KpcStateRevision(r.RevisionId, r.EntryUuid, r.Anonymized, p.Mode, p.Flags, p.Fields.ToArray(),
                p.RawLength, p.CompressedLength, profile, p.Nonce.ToUpperInvariant(), utcSeconds, plan.Verification.GetValueOrDefault(r.RevisionId)?.ToArray());
            if (revisions.TryGetValue(r.RevisionId, out var existing))
            {
                // Reusing an immutable plan is allowed only for its exact recipe.
                KpcMetadataCodec.Require((existing with { Fields = recipe.Fields, UtcSeconds = recipe.UtcSeconds, Verification = null }) == (recipe with { Verification = null }) &&
                    existing.Fields.SequenceEqual(recipe.Fields));
            }
            else revisions.Add(r.RevisionId, recipe);
        }
        KpcStateFace Face(KpcPrintedSide side, KpcStateFace? previous)
        {
            KpcMetadataCodec.Require(side.Calibration is null && seen.Add((side.CardId, side.Side)));
            KpcMetadataCodec.Require(previous is null || previous.RevisionId == side.Header.RevisionId && previous.Index == side.Header.Index);
            return new(side.Header.RevisionId, side.Header.Index, evidence.GetValueOrDefault((side.CardId, side.Side), previous?.Evidence ?? KpcPrintEvidence.Unknown));
        }
        foreach (var card in plan.Cards)
        {
            var a = card.ArchiveFront ?? throw new InvalidDataException("Missing DATA front.");
            var b = card.ArchiveBack;
            KpcMetadataCodec.Require(a.Side == KpcSide.A && (b is null || b.Side == KpcSide.B && b.CardId == a.CardId));
            var existing = cards.GetValueOrDefault(a.CardId);
            KpcMetadataCodec.Require(existing is null || existing.A is not null && (existing.B is null) == (b is null));
            cards[a.CardId] = new(a.CardId, Face(a, existing?.A), b is null ? null : Face(b, existing?.B));
        }
        KpcMetadataCodec.Require(evidence.Keys.All(seen.Contains));
        return Checked(state with { LastCommit = commit, Revisions = revisions.Values.ToArray(), Cards = cards.Values.ToArray() });
    }

    // Only discard the selected revision's sides. An opposite side belonging to
    // a different revision retains its original Card ID and A/B designation.
    internal static KpcMetadataState RemoveRevision(KpcMetadataState state, Guid commit, Guid revision)
    {
        if (state.LastCommit == commit) return state;
        KpcMetadataCodec.Require(state.Revisions.Any(r => r.Id == revision));
        var cards = state.Cards.Select(c => c with
        {
            A = c.A?.RevisionId == revision ? null : c.A,
            B = c.B?.RevisionId == revision ? null : c.B
        }).Where(c => c.A is not null || c.B is not null).ToArray();
        return Checked(state with { LastCommit = commit, Revisions = state.Revisions.Where(r => r.Id != revision).ToArray(), Cards = cards });
    }

    // The old root-keyed ledger is not proof of ownership. Import only explicitly
    // matched entries and known current statuses, never its historical jobs.
    internal static KpcMetadataState ImportLegacy(KpcMetadataState state, Guid commit, PrintTrackingData legacy,
        IReadOnlySet<Guid> currentEntries, bool ownershipConfirmed)
    {
        if (state.LastCommit == commit) return state;
        KpcMetadataCodec.Require(ownershipConfirmed && !state.Migrated && legacy.Version == 1 && legacy.Entries.Count <= KpcMetadataCodec.MaxRecords);
        var records = state.Records.ToDictionary(r => r.EntryUuid);
        var seen = new HashSet<Guid>();
        foreach (var old in legacy.Entries)
        {
            KpcMetadataCodec.Require(old.EntryId != Guid.Empty && seen.Add(old.EntryId));
            if (!currentEntries.Contains(old.EntryId)) continue;
            KpcMetadataCodec.Require(old.PrintedParts is not null && old.TotalParts is >= 1 and <= 65535);
            if (!records.TryGetValue(old.EntryId, out var record)) record = new(old.EntryId, null, null);
            KpcMetadataCodec.Require(record.Ordinary is null);
            records[old.EntryId] = record with { Ordinary = new(old.Tracked, old.TotalParts, old.PrintedParts!.Distinct().Order().ToArray(), null, null, null, KpcPrintEvidence.Unknown) };
        }
        return Checked(state with { LastCommit = commit, Migrated = true, Records = records.Values.ToArray() });
    }
    private static KpcMetadataState Checked(KpcMetadataState state)
    { _ = KpcMetadataCodec.EncodeRaw(state); return state; }
}
