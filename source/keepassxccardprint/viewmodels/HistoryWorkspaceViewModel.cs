using System.Collections.ObjectModel;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.ViewModels;

// A transient projection of the current database ledger, not a new archive store.
public sealed record HistoryJobRow(PrintJobHistory Job, string Date, string Printer, string Result, string Summary);

public sealed partial class ShellViewModel
{
    public ObservableCollection<HistoryJobRow> HistoryJobs { get; } = new();
    private HistoryJobRow? _historySelectedJob;
    private bool _rebuildingHistory;
    public int HistorySectionIndex
    {
        get => _settings.HistorySectionIndex;
        set
        {
            if (value is < 0 or > 2 || value == _settings.HistorySectionIndex) return;
            _settings.HistorySectionIndex = value;
            Changed();
            Changed(nameof(HistoryJobsActive));
            Changed(nameof(HistoryCardsActive));
            Changed(nameof(HistoryGroupsActive));
            NotifyHistoryDetails();
            PreferencesChanged?.Invoke(this, EventArgs.Empty);
        }
    }
    public bool HistoryJobsActive => HistorySectionIndex == 0;
    public bool HistoryCardsActive => HistorySectionIndex == 1;
    public bool HistoryGroupsActive => HistorySectionIndex == 2;
    public HistoryJobRow? HistorySelectedJob
    {
        get => _historySelectedJob;
        set
        {
            if (_rebuildingHistory || ReferenceEquals(_historySelectedJob, value)) return;
            if (value is not null && !HistoryJobs.Contains(value)) return;
            _historySelectedJob = value;
            Changed(); NotifyHistoryDetails();
        }
    }
    public bool HistoryHasJob => HistorySectionIndex == 0 && _historySelectedJob is not null;
    public bool HistoryShowEmptyDetails => !HistoryHasJob;
    public bool HistoryHasNoJobs => HistoryJobs.Count == 0;
    private string HistoryText(string key) => Localizer.Text(_settings.Language,key);
    public string HistoryJobsLabel => _isDemoMode ? HistoryText("HistoryJobs") : LArchive("Результаты", "Результати", "Results");
    public string HistoryCardsLabel => HistoryText("HistoryCards");
    public string HistoryGroupsLabel => HistoryText("HistoryGroups");
    public string HistoryDetailLabel => HistoryText("HistoryDetails");
    public string HistoryEmptyDetails => HistorySectionIndex == 0 ? HistoryText("HistorySelectJob") : ArchivePrintUnavailableLabel;
    public string HistoryUnavailableDetails => HistoryText("HistoryNoPreview");
    public string HistoryDateLabel => HistoryText("HistoryDate");
    public string HistoryPrinterLabel => _isDemoMode ? HistoryText("HistoryPrinter") : LArchive("Тип", "Тип", "Type");
    public string HistoryResultLabel => HistoryText("HistoryResult");
    public string HistoryModeLabel => HistoryText("HistoryMode");
    public string HistoryRecordsLabel => HistoryText("HistoryRecords");
    public string HistoryIdLabel => HistoryText("HistoryId");
    public string HistoryNameLabel => HistoryText("HistoryName");
    public string HistoryStatusLabel => HistoryText("HistoryStatus");
    public string HistoryEmptyJobs => UiText.Tr(_printLedger is null ?
        "Откройте KDBX, чтобы увидеть историю печати." : "Подтверждённых или отправленных заданий пока нет.", _settings.Language);
    public string HistoryJobDate => _historySelectedJob?.Date ?? "";
    public string HistoryJobPrinter => _historySelectedJob?.Printer ?? "";
    public string HistoryJobResult => _historySelectedJob?.Result ?? "";
    public string HistoryJobSummary => _historySelectedJob?.Summary ?? "";
    public string HistoryJobMode => _historySelectedJob is { } row ? UiText.Tr(row.Job.Mode,_settings.Language) : "";
    public string HistoryJobRecords
    {
        get
        {
            if (_historySelectedJob is not { } row) return "";
            var titles = VaultRecords.GroupBy(r => r.Uuid).ToDictionary(g => g.Key, g => g.First().Title);
            return string.Join(Environment.NewLine, row.Job.EntryIds.Select(id =>
                titles.TryGetValue(id, out var title) ? title : "UUID " + id.ToString("N")[..8]));
        }
    }
    private void NotifyHistoryDetails()
    {
        foreach (var name in new[]{nameof(HistoryHasJob),nameof(HistoryShowEmptyDetails),nameof(HistoryEmptyDetails),
            nameof(HistoryJobDate),nameof(HistoryJobPrinter),nameof(HistoryJobResult),nameof(HistoryJobSummary),
            nameof(HistoryJobMode),nameof(HistoryJobRecords)}) Changed(name);
    }
    private void ClearHistoryWorkspace()
    {
        _rebuildingHistory = true;
        try { _historySelectedJob = null; HistoryJobs.Clear(); HistoryArchiveCards.Clear(); }
        finally { _rebuildingHistory = false; }
        Changed(nameof(HistorySelectedJob)); Changed(nameof(HistoryHasNoJobs)); Changed(nameof(HistoryEmptyJobs));
        Changed(nameof(HistoryHasNoArchiveCards));
        NotifyHistoryDetails();
    }
    private void RefreshHistoryWorkspace()
    {
        if (!HistoryPreviewActive) return;
        var selected = _historySelectedJob?.Job;
        _rebuildingHistory = true;
        try
        {
            HistoryJobs.Clear();
            HistoryArchiveCards.Clear();
            if (!_isDemoMode) BuildCurrentTrackingHistory();
            else if (_printLedger is not null)
                foreach (var job in _printLedger.History)
                    HistoryJobs.Add(new(job, job.Utc.ToLocalTime().ToString("dd.MM.yyyy HH:mm"), job.Printer,
                        UiText.Tr(job.Result,_settings.Language),
                        $"{HistoryCardsLabel}: {job.CardCount} · {HistoryText("PrintCountSheets")}: {job.Sheets}"));
            _historySelectedJob = HistoryJobs.FirstOrDefault(r => ReferenceEquals(r.Job,selected)) ?? HistoryJobs.FirstOrDefault();
        }
        finally { _rebuildingHistory = false; }
        Changed(nameof(HistorySelectedJob)); Changed(nameof(HistoryHasNoJobs)); Changed(nameof(HistoryEmptyJobs));
        Changed(nameof(HistoryHasNoArchiveCards)); Changed(nameof(HistoryJobsLabel)); Changed(nameof(HistoryPrinterLabel));
        NotifyHistoryDetails();
    }
}
