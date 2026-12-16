using KeePassXCCardPrint.Models;
using KeePassXCCardPrint.Rendering;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.ViewModels;

public sealed partial class ShellViewModel
{
    private PrintTrackingLedger? _printLedger;
    public PrintTrackingLedger? CurrentPrintLedger => _printLedger;
    private void LoadPrintLedger()
    {
        _printLedger=null;
        if(_snapshot is null)return;
        _printLedger=new PrintTrackingLedger(_snapshot.RootUuid, inMemory: true, readOnly: !_isDemoMode);
        RefreshPrintStatuses();
    }
    public void RefreshPrintStatuses()
    {
        _freshnessRows.Clear();
        KpcMetadataState? state = null;
        var index = KpcFreshnessIndex.Empty;
        if (OperatingSystem.IsWindows() && _snapshot?.OutputTracking is { } tracking)
        {
            state = tracking.Effective; index = tracking.Freshness;
            _printLedger?.Project(state);
        }
        var ordinary = state?.Records.ToDictionary(r => r.EntryUuid) ?? new Dictionary<Guid, KpcStateRecord>();
        var revisions = (state?.Revisions ?? []).ToLookup(r => r.EntryUuid);
        foreach (var record in VaultRecords)
        {
            string oldStatus = _printLedger?.Status(record.Uuid) ?? "—";
            string status = UiText.Tr(oldStatus, _settings.Language);
            if (!_isDemoMode)
            {
                var states = new HashSet<KpcFreshness>();
                var previous = ordinary.GetValueOrDefault(record.Uuid)?.Ordinary;
                bool hasResult = previous is { Tracked: true } &&
                    (previous.LastUtcSeconds.HasValue || previous.PrintedParts.Length != 0 || previous.Evidence != KpcPrintEvidence.Unknown);
                if (hasResult || (previous is null && oldStatus != "—" && oldStatus != "Не напечатана"))
                {
                    var fresh = index.Ordinary(record.Uuid, previous);
                    states.Add(fresh);
                    status = previous?.Evidence switch
                    {
                        KpcPrintEvidence.Pdf => LArchive("Экспортировано", "Експортовано", "Exported"),
                        KpcPrintEvidence.Submitted => LArchive("Отправлено", "Надіслано", "Submitted"),
                        KpcPrintEvidence.Rejected => LArchive("Брак", "Брак", "Rejected"),
                        _ => status
                    };
                    status = FreshnessText(fresh) + " · " + status;
                }
                if (state is not null)
                {
                    var archive = revisions[record.Uuid].Select(r => index.Archive(state.DatabaseId, r)).ToArray();
                    foreach (var fresh in archive) states.Add(fresh);
                    if (archive.Length != 0)
                    {
                        var summary = string.Join(", ", archive.GroupBy(v => v).OrderBy(g => g.Key)
                            .Select(g => FreshnessText(g.Key) + ": " + g.Count()));
                        status = (oldStatus == "—" ? "" : status + " · ") + LArchive("Архив", "Архів", "Archive") + ": " + summary;
                    }
                }
                if (states.Count != 0) _freshnessRows[record.Uuid] = states;
            }
            record.PrintStatus = status;
        }
        ApplyRecordFilters();
        RefreshHistoryWorkspace();
        NotifyPrintManagement();
    }
    public async void MarkPrintStatus(VaultRecord record,string action)
    {
        if (_printManaging) return;
        int? partCount=action=="printed"
            ? _cardParts.Where(card=>card.Front.Record.Uuid==record.Uuid)
                .Select(card=>(int?)card.Front.Total).FirstOrDefault()
            : null;
        if (!_isDemoMode)
        {
            if (OperatingSystem.IsWindows() && _snapshot?.OutputTracking is { } tracking)
            {
                var snapshot = _snapshot;
                bool marked = await Task.Run(() => OperatingSystem.IsWindows() && tracking.Mark(record.Uuid, action, partCount));
                if (!ReferenceEquals(snapshot, _snapshot)) return;
                if (marked)
                { RefreshPrintStatuses(); _ = RetryOutputTrackingAsync(); }
                else SetPreviewNotice(OutputTrackingText);
                NotifyOutputTracking();
            }
            return;
        }
        _printLedger?.Mark(record.Uuid,action,partCount);
        record.PrintStatus=UiText.Tr(_printLedger?.Status(record.Uuid)??"—",_settings.Language);
        ApplyRecordFilters();
    }
    public void ConfirmPrint(IReadOnlyList<CardPrintSheet> sheets,IReadOnlySet<int>? failed=null)
    {
        if (!_isDemoMode) return;
        _printLedger?.Confirm(sheets,failed);
        RefreshPrintStatuses();
    }
    public void AddPrintHistory(string printer,string mode,string result,IReadOnlyList<CardPrintSheet> sheets)
    {
        _printLedger?.AppendHistory(printer,mode,result,sheets);
        RefreshHistoryWorkspace();
    }
}
