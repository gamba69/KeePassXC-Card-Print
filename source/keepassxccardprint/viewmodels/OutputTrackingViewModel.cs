using KeePassXCCardPrint.Archive;
using KeePassXCCardPrint.Models;
using KeePassXCCardPrint.Rendering;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.ViewModels;

public sealed partial class ShellViewModel
{
    private bool _outputSaving;
    private int _outputGeneration;
    public bool OutputTrackingVisible => !_isDemoMode && _snapshot is not null;
    private KpcCommitResult? OutputResult => OperatingSystem.IsWindows() ? _snapshot?.OutputTracking?.Status : null;
    private bool OutputPending => OperatingSystem.IsWindows() && _snapshot?.OutputTracking?.HasPending == true;
    public FluentIcons.Common.Icon OutputTrackingIcon => _outputSaving ? FluentIcons.Common.Icon.ArrowSync :
        OutputPending || OutputResult?.Status != KpcCommitStatus.Verified ? FluentIcons.Common.Icon.History : FluentIcons.Common.Icon.CheckmarkCircle;
    public string OutputTrackingText => _outputSaving
        ? LArchive("Сохранение учёта…", "Збереження обліку…", "Saving tracking…")
        : OutputResult?.Status switch
        {
            KpcCommitStatus.Conflict => LArchive("Конфликт учёта", "Конфлікт обліку", "Tracking conflict"),
            KpcCommitStatus.Uncertain => LArchive("Проверьте учёт", "Перевірте облік", "Check tracking"),
            KpcCommitStatus.Deferred => LArchive("Учёт отложен", "Облік відкладено", "Tracking deferred"),
            KpcCommitStatus.Verified when !OutputPending => LArchive("Учёт сохранён", "Облік збережено", "Tracking saved"),
            _ => LArchive("Учёт недоступен", "Облік недоступний", "Tracking unavailable")
        };
    public string OutputTrackingDetail => OutputTrackingText +
        (OutputResult?.Diagnostic is { } code ? " · " + code : "") + " · " +
        LArchive("Нажмите для повторной попытки. Учёт изменяет метаданные KDBX.", "Натисніть для повторної спроби. Облік змінює метадані KDBX.", "Click to retry. Tracking updates KDBX metadata.");
    private void NotifyOutputTracking()
    {
        Changed(nameof(OutputTrackingVisible)); Changed(nameof(OutputTrackingIcon));
        Changed(nameof(OutputTrackingText)); Changed(nameof(OutputTrackingDetail));
        NotifyPrintManagement();
    }
    private void RefreshOutputProjection()
    {
        if (OperatingSystem.IsWindows() && _snapshot?.OutputTracking?.Effective is { } state)
        {
            // Keep provisional IDs for other selected entries. Persisted IDs take precedence.
            bool changed = _archiveDatabaseId != Guid.Empty && _archiveDatabaseId != state.DatabaseId;
            var ids = changed ? new Dictionary<Guid, Guid>() : _archiveRecordIds.ToDictionary(p => p.Key, p => p.Value);
            foreach (var record in state.Records.Where(r => r.RecordId.HasValue))
            {
                if (ids.TryGetValue(record.EntryUuid, out var previous) && previous != record.RecordId!.Value) changed = true;
                ids[record.EntryUuid] = record.RecordId!.Value;
            }
            _archiveDatabaseId = state.DatabaseId; _archiveRecordIds = ids;
            if (changed) { InvalidateArchiveJob(); _archiveRevisions.Dispose(); _archiveRevisions = new(); }
        }
        RefreshPrintStatuses(); NotifyOutputTracking();
    }
    internal async Task RetryOutputTrackingAsync()
    {
        if (!OperatingSystem.IsWindows() || _snapshot?.OutputTracking is not { } tracking || _outputSaving) return;
        var snapshot = _snapshot;
        int generation = ++_outputGeneration;
        _outputSaving = true; NotifyOutputTracking();
        try
        {
            // Platform flow facts do not cross deferred delegate boundaries.
            await Task.Run(() => { if (OperatingSystem.IsWindows()) tracking.Retry(); });
        }
        finally
        {
            if (generation == _outputGeneration)
            {
                _outputSaving = false;
                if (ReferenceEquals(snapshot, _snapshot)) RefreshOutputProjection();
                else NotifyOutputTracking();
            }
        }
    }
    internal sealed class OutputAdmission(VaultSnapshot snapshot, KpcOutputTracking? tracking, KpcOutputTracking.Reservation? reservation)
    {
        internal VaultSnapshot Snapshot { get; } = snapshot;
        internal KpcOutputTracking? Tracking { get; } = tracking;
        internal KpcOutputTracking.Reservation? Reservation { get; } = reservation;
        internal async Task RecordAsync(IReadOnlyList<CardPrintSheet> sheets, KpcPrintEvidence evidence, IReadOnlySet<int>? failed = null)
        {
            if (!OperatingSystem.IsWindows() || Tracking is not { } tracking || Reservation is not { } reservation) return;
            reservation.Outcome.Record(sheets, evidence, failed);
            if (!await Task.Run(() => OperatingSystem.IsWindows() && tracking.Checkpoint(reservation)))
                throw new InvalidOperationException("Print tracking checkpoint failed.");
        }
    }
    internal async Task<OutputAdmission?> BeginOutputTrackingAsync(IReadOnlyList<CardPrintSheet> sheets)
    {
        if (_printManaging) return null;
        var snapshot = _snapshot;
        if (snapshot is null) return null;
        if (_isDemoMode) return new(snapshot, null, null);
        if (!OperatingSystem.IsWindows() || snapshot.OutputTracking is not { } tracking) return null;
        var plan = sheets.Any(p => p.Slots.Any(s => s.Card.IsArchive)) ? _preparedArchive?.Plan : null;
        if (sheets.Any(p => p.Slots.Any(s => s.Card.IsArchive)) && plan is null) return null;
        var reserved = await Task.Run(() => OperatingSystem.IsWindows() ? tracking.Begin(sheets, plan) : null);
        NotifyOutputTracking();
        if (reserved is null)
        {
            SetPreviewNotice(OutputTrackingDetail);
            if (ReferenceEquals(snapshot, _snapshot)) RefreshOutputProjection();
            return null;
        }
        if (!ReferenceEquals(snapshot, _snapshot))
        {
            await Task.Run(() => OperatingSystem.IsWindows() && tracking.Complete(reserved)); return null;
        }
        return new(snapshot, tracking, reserved);
    }
    internal async Task CompleteOutputTrackingAsync(OutputAdmission admission)
    {
        if (!OperatingSystem.IsWindows() || admission.Tracking is not { } tracking || admission.Reservation is not { } reservation) return;
        bool saved = await Task.Run(() => OperatingSystem.IsWindows() && tracking.Complete(reservation));
        if (!ReferenceEquals(admission.Snapshot, _snapshot)) return;
        if (!saved) SetPreviewNotice(OutputTrackingDetail);
        // A fresh archive plan after a completed output must not reassign the
        // same revision's fragments to new physical card IDs via the QR cache.
        if (reservation.Plan is not null && reservation.Outcome.HasOutput)
        {
            InvalidateArchiveJob(); _archiveRevisions.Dispose(); _archiveRevisions = new();
        }
        RefreshOutputProjection();
        _ = RetryOutputTrackingAsync();
    }
}
