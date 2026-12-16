using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.ViewModels;

public sealed partial class ShellViewModel
{
    private bool _printManaging;
    public string PrintManagementTitle => LArchive("Учёт печати", "Облік друку", "Print tracking");
    public string PrintManagementImport => LArchive("Импорт старого учёта", "Імпорт старого обліку", "Import legacy tracking");
    public string PrintManagementRetry => LArchive("Повторить сохранение", "Повторити збереження", "Retry save");
    public string PrintManagementDiscard => LArchive("Отменить отложенную операцию", "Скасувати відкладену операцію", "Discard pending operation");
    public string PrintManagementAccept => LArchive("Принять зафиксированный результат", "Прийняти зафіксований результат", "Accept recorded outcome");
    public string PrintManagementClear => LArchive("Очистить данные печати", "Очистити дані друку", "Clear print data");
    public bool PrintManagementEnabled => OperatingSystem.IsWindows() && !_isDemoMode && !Busy && !_previewExporting &&
        !_outputSaving && !_printManaging && _snapshot?.OutputTracking is not null && !_snapshot.PrintMetadata.Unavailable;
    public bool PrintManagementHasPending => OutputPending;
    public bool PrintManagementCanDiscard => PrintManagementEnabled && OutputPending;
    public bool PrintManagementCanAccept => PrintManagementCanDiscard && OperatingSystem.IsWindows() && _snapshot?.OutputTracking?.CanAcceptCheckpoint == true;
    public bool PrintManagementCanClear => PrintManagementEnabled && !OutputPending;
    public bool PrintManagementCanImport => PrintManagementCanClear && OperatingSystem.IsWindows() && _snapshot?.OutputTracking is { } tracking &&
        !tracking.LegacyImportBlocked && tracking.Effective?.Migrated != true && _snapshot is { } snapshot && File.Exists(KpcLegacyImport.PathFor(snapshot.RootUuid));
    public string PrintManagementSummary
    {
        get
        {
            if (!OperatingSystem.IsWindows() || _isDemoMode || _snapshot?.OutputTracking is not { } tracking)
                return LArchive("Откройте реальную базу KDBX.", "Відкрийте реальну базу KDBX.", "Open a real KDBX database.");
            var state = tracking.Effective;
            int records = state?.Records.Count(r => r.Ordinary is { Tracked: true }) ?? 0;
            int revisions = state?.Revisions.Length ?? 0, cards = state?.Cards.Length ?? 0;
            return LArchive("Размер в KDBX", "Розмір у KDBX", "Size in KDBX") + $": {tracking.SavedEncodedBytes:N0} B · " +
                LArchive("Записей", "Записів", "Entries") + $": {records:N0} · " +
                LArchive("Редакций", "Редакцій", "Revisions") + $": {revisions:N0} · " +
                LArchive("Архивных карточек", "Архівних карток", "Archive cards") + $": {cards:N0}";
        }
    }
    public string PrintManagementNote => LArchive(
        "Учёт хранится в открытой KDBX. Старый журнал не является источником статусов; импорт возможен только после подтверждения принадлежности. При неопределённой замене проверьте зашифрованную резервную копию; приложение не перезапишет её автоматически.",
        "Облік зберігається у відкритій KDBX. Старий журнал не є джерелом статусів; імпорт можливий лише після підтвердження належності. За невизначеної заміни перевірте зашифровану резервну копію; застосунок не перезапише її автоматично.",
        "Tracking lives in the open KDBX. Legacy history is not a status source; import requires ownership confirmation. For an uncertain replacement inspect the encrypted backup; the app will not overwrite it automatically.");
    private void NotifyPrintManagement()
    {
        foreach (var name in new[] { nameof(PrintManagementTitle), nameof(PrintManagementImport), nameof(PrintManagementRetry), nameof(PrintManagementDiscard),
            nameof(PrintManagementAccept), nameof(PrintManagementClear), nameof(PrintManagementEnabled), nameof(PrintManagementHasPending),
            nameof(PrintManagementCanDiscard), nameof(PrintManagementCanAccept), nameof(PrintManagementCanClear), nameof(PrintManagementCanImport),
            nameof(PrintManagementSummary), nameof(PrintManagementNote) }) Changed(name);
    }
    internal async Task ManagePrintDataAsync(string action, Models.VaultSnapshot expected)
    {
        if (!PrintManagementEnabled || !ReferenceEquals(expected, _snapshot) || !OperatingSystem.IsWindows() || expected.OutputTracking is not { } tracking) return;
        _printManaging = true; _outputSaving = true; NotifyOutputTracking();
        try
        {
            var result = await Task.Run(() =>
            {
                if (!OperatingSystem.IsWindows()) return new KpcCommitResult(KpcCommitStatus.Deferred);
                return action switch
                {
                    "import" => tracking.ImportLegacy(KpcLegacyImport.Read(expected.RootUuid), true),
                    "discard" => tracking.ResolvePending(false),
                    "accept" => tracking.ResolvePending(true),
                    "clear" => tracking.ClearPrintData(),
                    _ => tracking.Retry()
                };
            });
            if (!ReferenceEquals(expected, _snapshot)) return;
            if (action == "clear" && result.Status == KpcCommitStatus.Verified)
            {
                InvalidateArchiveJob(); _archiveRevisions.Dispose(); _archiveRevisions = new();
                _archiveDatabaseId = Guid.Empty; _archiveRecordIds = new Dictionary<Guid, Guid>();
                ClearHistoryWorkspace();
            }
            RefreshOutputProjection();
            if (result.Status != KpcCommitStatus.Verified) SetPreviewNotice(OutputTrackingDetail);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        { if (ReferenceEquals(expected, _snapshot)) SetPreviewNotice(LArchive("Не удалось выполнить операцию учёта.", "Не вдалося виконати операцію обліку.", "Tracking operation failed.")); }
        finally { _printManaging = false; _outputSaving = false; NotifyOutputTracking(); }
    }
    internal Models.VaultSnapshot? PrintManagementVault => _snapshot;
}
