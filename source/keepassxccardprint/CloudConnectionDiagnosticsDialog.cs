using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using KeePassXC.CloudTransport;
using KeePassXCCardPrint.Services;
using KeePassXCCardPrint.ViewModels;

namespace KeePassXCCardPrint;

internal sealed class CloudConnectionDiagnosticsDialog : Window
{
    private readonly CloudConfigurationSync _sync;
    private readonly CloudConnectionProfile _profile;
    private readonly string _language;
    private readonly CloudDiagnosticProgress _updates = new();
    private readonly TextBlock _stage, _steps, _metrics, _result;
    private readonly ProgressBar _progress;
    private readonly Button _cancel, _close;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private CancellationTokenSource? _cancellation;
    private CloudDiagnosticReport? _report;
    private readonly System.Diagnostics.Stopwatch _elapsed = new();
    private bool _finished, _closed;
    private string L(string ru, string uk, string en) => _language switch
    { "uk" => uk, "en" => en, _ => ru };

    internal CloudConnectionDiagnosticsDialog(CloudConfigurationSync sync, CloudConnectionProfile profile, string language)
    {
        _sync = sync; _profile = profile; _language = Localizer.ResolveLanguage(language);
        Title = L("Диагностика подключения", "Діагностика підключення", "Connection diagnostics");
        Width = 600; Height = 410; MinWidth = 390; MinHeight = 260;
        ShowInTaskbar = false; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WindowDecorations = WindowDecorations.Full;
        PrintWindowIcons.Attach(this);
        AdaptiveViewport.LimitDialog(this);
        var heading = new TextBlock { Text = Title, FontWeight = FontWeight.SemiBold, FontSize = 14 };
        var explanation = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = L(
            "Только чтение. Диагностика не подтверждает право записи и не меняет настройки или статус проверки подключения.",
            "Лише читання. Діагностика не підтверджує право запису та не змінює налаштування чи статус перевірки підключення.",
            "Read-only. Diagnostics do not verify write access or change settings or connection verification status.") };
        _stage = new TextBlock { TextWrapping = TextWrapping.Wrap };
        _progress = new ProgressBar { IsIndeterminate = true, Height = 4 };
        _steps = new TextBlock { TextWrapping = TextWrapping.Wrap };
        _metrics = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 11 };
        _result = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
        var details = new StackPanel { Spacing = 8, Children = { heading, explanation, _stage, _progress, _steps, _metrics, _result } };
        var card = new Border { Child = details, Padding = new Thickness(12) };
        card.Classes.Add("settings-card");
        _cancel = PrintDialogButtons.Create(L("Отмена", "Скасувати", "Cancel"), "cancel");
        _close = PrintDialogButtons.Create(L("Закрыть", "Закрити", "Close"), "cancel");
        _close.IsEnabled = false;
        _cancel.Click += (_, _) => Cancel();
        _close.Click += (_, _) => Close(true);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right, Children = { _cancel, _close } };
        var footer = new Border { Child = actions }; footer.Classes.Add("app-footer");
        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        root.Children.Add(new ScrollViewer { Content = card, Margin = new Thickness(10),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        Content = root;
        _timer.Tick += (_, _) => RenderProgress();
        Closing += (_, e) => { if (!_finished) { e.Cancel = true; Cancel(); } };
        Closed += (_, _) => { _closed = true; _timer.Stop(); _cancellation?.Cancel(); };
        RenderProgress();
    }

    private void Cancel()
    {
        _cancel.IsEnabled = false;
        _result.Text = L("Отмена запрошена…", "Запитано скасування…", "Cancellation requested…");
        _cancellation?.Cancel();
    }

    private void RenderProgress()
    {
        if (_closed) return;
        var (latest, steps) = _updates.Snapshot();
        _stage.Text = latest is null ? L("Ожидание освобождения облачного соединения приложения…",
            "Очікування звільнення хмарного з’єднання програми…", "Waiting for the application's cloud operation gate…") :
            CloudOperationPresentation.Describe(latest, _language);
        _steps.Text = string.Join("\n", (_report?.Steps ?? steps).Select(step => CloudOperationPresentation.Step(step, _language)));
        var statistics = _report?.OperationStatistics ?? latest?.Statistics;
        _metrics.Text = L("Общее время диагностики", "Загальний час діагностики", "Total diagnostic time") +
            $": {_elapsed.Elapsed.TotalSeconds:0.0} s" + (statistics is null ? "" : "\n" +
            CloudOperationPresentation.Statistics(statistics, _language));
    }

    internal async Task RunAsync(Window owner, CancellationToken ct)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _cancellation = cancellation;
        _elapsed.Start();
        var shown = ShowDialog<bool>(owner);
        _timer.Start();
        try
        {
            // Show the modal before any provider or credential lookup can block.
            _report = await Task.Run(() => _sync.DiagnoseConnectionAsync(_profile, _updates.Observe, cancellation.Token));
            _result.Text = _report.WasCancelled ? L("Диагностика отменена. Завершённые шаги сохранены в отчёте.",
                "Діагностику скасовано. Завершені кроки збережено у звіті.", "Diagnostics cancelled. Completed steps are retained.") :
                _report.Steps.All(step => step.State == CloudDiagnosticState.Passed) &&
                _report.Status.Availability == CloudAvailability.Available
                    ? L("Чтение подтверждено. Право записи не проверялось.", "Читання підтверджено. Право запису не перевірялося.", "Read access verified. Write access was not tested.")
                    : L("Проверка не пройдена", "Перевірку не пройдено", "Diagnostic checks failed") +
                        (_report.Status.Issue is { } issue ? ": " + CloudOperationPresentation.Issue(issue.Code, _language) : ".");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            _result.Text = L("Диагностика отменена до начала проверки.", "Діагностику скасовано до початку перевірки.", "Diagnostics cancelled before checks started.");
        }
        catch (Exception ex)
        {
            CloudSyncDiagnostics.Record("connection-diagnostics", ex);
            _result.Text = L("Не удалось выполнить диагностику", "Не вдалося виконати діагностику", "Diagnostics could not run") + ": " +
                (ex is CloudOperationException operation ? operation.Issue.Code : ex.GetType().Name);
        }
        finally
        {
            _timer.Stop();
            _elapsed.Stop();
            _finished = true;
            _cancellation = null;
            if (!_closed)
            {
                RenderProgress();
                _progress.IsVisible = false;
                _cancel.IsEnabled = false;
                _close.IsEnabled = true;
                if (_report is null && _updates.Snapshot().Latest is null) _stage.Text = "";
            }
        }
        await shown;
    }
}
