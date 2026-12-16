using System.Collections.ObjectModel;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.ViewModels;

public sealed record HistoryArchiveCardRow(string Id, string Sides, string Status);

public sealed partial class ShellViewModel
{
    public ObservableCollection<HistoryArchiveCardRow> HistoryArchiveCards { get; } = new();
    public bool HistoryHasNoArchiveCards => HistoryArchiveCards.Count == 0;
    public string HistoryNoArchiveCards => LArchive("Нет учтённых архивных карточек.", "Немає облікованих архівних карток.", "No tracked archive cards.");
    private string HistoryEvidence(KpcPrintEvidence evidence) => evidence switch
    {
        KpcPrintEvidence.Pdf => LArchive("Экспортировано", "Експортовано", "Exported"),
        KpcPrintEvidence.Submitted => LArchive("Отправлено", "Надіслано", "Submitted"),
        KpcPrintEvidence.Confirmed => LArchive("Подтверждено", "Підтверджено", "Confirmed"),
        KpcPrintEvidence.Rejected => LArchive("Брак", "Брак", "Rejected"),
        KpcPrintEvidence.Partial => LArchive("Частично", "Частково", "Partial"),
        _ => LArchive("Не подтверждено", "Не підтверджено", "Unconfirmed")
    };
    private void BuildCurrentTrackingHistory()
    {
        if (!OperatingSystem.IsWindows() || _snapshot?.OutputTracking is not { } tracking || tracking.Effective is not { } state) return;
        string Date(long? seconds) => seconds.HasValue ? DateTimeOffset.FromUnixTimeSeconds(seconds.Value).ToLocalTime().ToString("dd.MM.yyyy HH:mm") : "—";
        string standard = LArchive("Обычная", "Звичайна", "Ordinary"), archive = LArchive("Архивная", "Архівна", "Archive");
        var rows = new List<(long? Date, HistoryJobRow Row)>();
        var titles = VaultRecords.ToDictionary(r => r.Uuid, r => r.Title);
        foreach (var record in state.Records)
        {
            if (record.Ordinary is not { Tracked: true } ordinary) continue;
            string freshness = FreshnessText(titles.ContainsKey(record.EntryUuid) ? tracking.Freshness.Ordinary(record.EntryUuid, ordinary) : KpcFreshness.Deleted);
            string title = titles.GetValueOrDefault(record.EntryUuid) ?? "UUID " + record.EntryUuid.ToString("N")[..8];
            string summary = title + " · " + $"{ordinary.PrintedParts.Length}/{ordinary.TotalParts} · " +
                LArchive("Печатей", "Друків", "Prints") + ": " + (ordinary.Count?.ToString() ?? "—");
            var job = new PrintJobHistory { Mode = standard, Printer = standard, Result = HistoryEvidence(ordinary.Evidence), EntryIds = [record.EntryUuid] };
            rows.Add((ordinary.LastUtcSeconds, new(job, Date(ordinary.LastUtcSeconds), standard, freshness + " · " + job.Result, summary)));
        }
        var revisionMap = state.Revisions.ToDictionary(r => r.Id);
        var faces = state.Cards.SelectMany(c => new[] { c.A, c.B }).OfType<KpcStateFace>().ToLookup(f => f.RevisionId);
        foreach (var revision in state.Revisions)
        {
            string freshness = FreshnessText(tracking.Freshness.Archive(state.DatabaseId, revision));
            var issued = faces[revision.Id].ToArray();
            int confirmed = issued.Count(f => f.Evidence == KpcPrintEvidence.Confirmed);
            string result = confirmed == issued.Length && issued.Length != 0 ? HistoryEvidence(KpcPrintEvidence.Confirmed) :
                confirmed != 0 ? HistoryEvidence(KpcPrintEvidence.Partial) : HistoryEvidence(KpcPrintEvidence.Unknown);
            string id = revision.Id.ToString("N")[..8];
            string title = revision.Anonymized ? id : titles.GetValueOrDefault(revision.EntryUuid) ?? id;
            var job = new PrintJobHistory { Mode = archive, Printer = archive, Result = result, EntryIds = revision.Anonymized ? [] : [revision.EntryUuid] };
            rows.Add((revision.UtcSeconds, new(job, Date(revision.UtcSeconds), archive, freshness + " · " + result, title + " · " + confirmed + "/" + issued.Length)));
        }
        foreach (var row in rows.OrderByDescending(r => r.Date)) HistoryJobs.Add(row.Row);
        foreach (var card in state.Cards)
        {
            string Side(KpcStateFace? face, string name)
            {
                if (face is null) return "";
                var rev = revisionMap[face.RevisionId];
                return $"{name}: {rev.Id.ToString("N")[..8]} #{face.Index + 1} · {HistoryEvidence(face.Evidence)} · {FreshnessText(tracking.Freshness.Archive(state.DatabaseId, rev))}";
            }
            string a = Side(card.A, "A"), b = Side(card.B, "B");
            HistoryArchiveCards.Add(new(card.Id.ToString("D"), string.Join(" · ", new[] { a, b }.Where(s => s.Length != 0)),
                (card.A is null ? "" : "A") + (card.B is null ? "" : "B")));
        }
    }
}
