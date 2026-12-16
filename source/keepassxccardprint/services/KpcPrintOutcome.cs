using KeePassXCCardPrint.Archive;
using KeePassXCCardPrint.Rendering;

namespace KeePassXCCardPrint.Services;

// Only immutable layout identities and result codes are projected into metadata.
// No card text, QR matrix, password, printer name or export path enters pending.
internal sealed class KpcPrintOutcome
{
    private sealed record Page(CardPrintSheet Sheet, KpcPrintEvidence Evidence, IReadOnlySet<int>? Failed);
    private readonly Dictionary<(int, bool), Page> _pages = new();
    internal bool HasOutput => _pages.Count != 0;
    internal void Record(IReadOnlyList<CardPrintSheet> sheets, KpcPrintEvidence evidence, IReadOnlySet<int>? failed = null)
    {
        foreach (var sheet in sheets)
            if (sheet.Slots.Any(s => s.Card.IsArchive
                ? (sheet.Reverse ? s.Card.ArchiveBack : s.Card.ArchiveFront) is { Calibration: null }
                : (sheet.Reverse ? s.Card.Continuation : s.Card.Front) is not null))
                _pages[(sheet.SheetNumber, sheet.Reverse)] = new(sheet, evidence, failed?.ToHashSet());
    }

    internal KpcMetadataState Apply(KpcMetadataState state, Guid commit, KpcPrintPlan? plan, long utc, KpcFreshnessIndex? freshness = null)
    {
        var ordinary = new Dictionary<Guid, (int Total, Dictionary<int, KpcPrintEvidence> Parts)>();
        var faces = new Dictionary<(Guid, KpcSide), KpcPrintEvidence>();
        foreach (var page in _pages.Values)
        foreach (var slot in page.Sheet.Slots)
        {
            var card = slot.Card;
            var evidence = page.Failed?.Contains(slot.CardIndex) == true ? KpcPrintEvidence.Rejected : page.Evidence;
            if (card.IsArchive)
            {
                var face = page.Sheet.Reverse ? card.ArchiveBack : card.ArchiveFront;
                if (face is not null && face.Calibration is null) faces[(face.CardId, face.Side)] = evidence;
                continue;
            }
            var part = page.Sheet.Reverse ? card.Continuation : card.Front;
            if (part is null) continue;
            if (!ordinary.TryGetValue(part.Record.Uuid, out var entry))
                ordinary.Add(part.Record.Uuid, entry = (part.Total, new()));
            KpcMetadataCodec.Require(entry.Total == part.Total);
            entry.Parts[part.Number] = evidence;
        }
        // Both mutations use the same final commit, but the second must not see
        // the first's idempotency marker. Do not increment per page or side.
        var next = state;
        if (ordinary.Count != 0)
        {
            var old = state.Records.ToDictionary(r => r.EntryUuid);
            var changes = ordinary.Select(pair =>
            {
                var (total, parts) = pair.Value;
                var previous = old.GetValueOrDefault(pair.Key)?.Ordinary;
                int[] confirmed = parts.Where(p => p.Value == KpcPrintEvidence.Confirmed).Select(p => p.Key).Order().ToArray();
                // Do not union parts across jobs: equal source data does not prove equal layout.
                // A PDF/spool result is not proof of physical printing.
                var values = parts.Values.Distinct().ToArray();
                var evidence = values.Length == 1 ? values[0] : KpcPrintEvidence.Partial;
                if (evidence == KpcPrintEvidence.Confirmed && confirmed.Length != total) evidence = KpcPrintEvidence.Partial;
                return new KpcMetadataMutations.OrdinaryChange(pair.Key, previous?.Tracked ?? true, total,
                    confirmed, utc, confirmed.Length != 0, freshness?.OrdinaryTag(pair.Key), evidence);
            }).ToArray();
            next = KpcMetadataMutations.Ordinary(next, commit, changes);
        }
        if (faces.Count != 0)
        {
            KpcMetadataCodec.Require(plan is not null);
            next = KpcMetadataMutations.Archive(next with { LastCommit = state.LastCommit }, commit, plan!, utc, faces);
        }
        return next;
    }
}
