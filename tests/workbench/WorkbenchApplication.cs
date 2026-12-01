using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Themes.Fluent;

namespace KeePassXCCardPrint.Testing;

// A different application root: no normal vault, settings, sync or updater is started.
internal sealed class WorkbenchApplication : Application
{
    public WorkbenchApplication() { }
    public override void Initialize() => Styles.Add(new FluentTheme());
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new WorkbenchWindow();
        base.OnFrameworkInitializationCompleted();
    }
    internal static void Start() => AppBuilder.Configure<WorkbenchApplication>().UseWin32().UseSkia().UseHarfBuzz().StartWithClassicDesktopLifetime([]);
}

internal sealed class WorkbenchWindow : Window
{
    private readonly string _folder = Path.Combine(AppContext.BaseDirectory, "results", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly TextBlock[] _status = new TextBlock[TechnologyTests.Names.Length];
    private readonly List<Button> _actions = [];
    private readonly TextBox _report = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MinHeight = 220 };
    private readonly Button _stop = new() { Content = "Остановить после текущей операции", IsEnabled = false };
    private readonly string[] _results = new string[TechnologyTests.Names.Length];
    private readonly List<string> _manual = [];
    private CancellationTokenSource? _running;
    private bool _busy;

    internal WorkbenchWindow()
    {
        Title = "KeePassXC Card Print " + AppBuildInfo.Version + " — Workbench";
        Width = 960; Height = 820; MinWidth = 650; MinHeight = 480;
        Directory.CreateDirectory(_folder);
        var root = new StackPanel { Spacing = 10, Margin = new Thickness(18) };
        root.Children.Add(new TextBlock { Text = "Технологические испытания — этап 0", FontSize = 23 });
        root.Children.Add(new TextBlock { Text = $"{RuntimeInformation.OSDescription} | {RuntimeInformation.ProcessArchitecture} | CPU: {Environment.ProcessorCount} | Dynamic code: {RuntimeFeature.IsDynamicCodeSupported}", TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        root.Children.Add(new TextBlock { Text = "Только синтетические данные. Не открывайте рабочие KDBX. Результаты сохраняются отдельно от обычного приложения.", TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal };
        toolbar.Children.Add(Action("Все тесты", () => RunTests(Enumerable.Range(0, _status.Length))));
        _stop.Click += (_, _) => _running?.Cancel(); toolbar.Children.Add(_stop);
        toolbar.Children.Add(Action("Сохранить отчёт", () => { Save(); return Task.CompletedTask; }));
        toolbar.Children.Add(Action("Папка результатов", () => { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + _folder + "\"") { UseShellExecute = true }); return Task.CompletedTask; }));
        root.Children.Add(toolbar);
        for (int i = 0; i < _status.Length; i++)
        {
            int index = i;
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,190,Auto"), Margin = new Thickness(0, 2) };
            line.Children.Add(new TextBlock { Text = TechnologyTests.Names[i], VerticalAlignment = VerticalAlignment.Center });
            _status[i] = new TextBlock { Text = "Не проверено", VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(_status[i], 1); line.Children.Add(_status[i]);
            var b = Action("Запустить", () => RunTests([index])); Grid.SetColumn(b, 2); line.Children.Add(b);
            root.Children.Add(line); _results[i] = "NOT RUN";
        }
        root.Children.Add(new TextBlock { Text = "Физические и ручные испытания", FontSize = 17 });
        var manual = new WrapPanel { Orientation = Orientation.Horizontal };
        manual.Children.Add(Action("Создать PDF карточек", async () =>
        {
            await ManualWork(async () => "PDF: " + Path.GetFileName(await Task.Run(() => TechnologyTests.Cards(_folder))));
        }));
        manual.Children.Add(Action("Проверить фото карточки", async () =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Фото тестовой карточки", AllowMultiple = false });
            if (files.Count == 0) return;
            string? path = files[0].TryGetLocalPath();
            if (path is null) { _manual.Add("Photo: no local file"); Refresh(); return; }
            await ManualWork(() => Task.Run(() => TechnologyTests.Image(path)));
        }));
        manual.Children.Add(Action("Испытания камеры", async () =>
        {
            Busy(true);
            try { await new CameraTrials(line => { _manual.Add(line); Refresh(); Save(); }).ShowDialog(this); }
            finally { Busy(false); }
        }));
        root.Children.Add(manual);
        root.Children.Add(new TextBlock { Text = "PDF: печатать в масштабе 100%, без подгонки. Сфотографировать тестовые карточки и проверить фото. KDBX: пароль «" + TechnologyTests.FixturePassword + "». Открыть созданные source/restored в KeePassXC. Камера: экран или бумага, отдельные попытки. Реальная авторизация Passkey проверяется отдельно.", TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        var notes = new TextBox { PlaceholderText = "Результат ручной проверки KeePassXC, камеры, принтера (без секретов)" };
        root.Children.Add(notes);
        root.Children.Add(Action("Добавить примечание", () => { if (!string.IsNullOrWhiteSpace(notes.Text)) { _manual.Add("Manual note: " + notes.Text); notes.Text = ""; Refresh(); Save(); } return Task.CompletedTask; }));
        root.Children.Add(new TextBlock { Text = "Протокол", FontSize = 17 }); root.Children.Add(_report);
        Content = new ScrollViewer { Content = root };
        Closing += (_, e) => { if (_busy) { e.Cancel = true; _running?.Cancel(); } };
        Refresh();
    }
    private Button Action(string caption, Func<Task> action)
    {
        var button = new Button { Content = caption, Margin = new Thickness(0, 0, 6, 3) };
        button.Click += async (_, _) =>
        {
            if (_busy) return;
            try { await action(); }
            catch (Exception ex) { _manual.Add("Operation failed: " + ex.GetType().Name); Refresh(); Save(); }
        };
        _actions.Add(button); return button;
    }
    private void Busy(bool value)
    {
        _busy = value; foreach (var b in _actions) b.IsEnabled = !value;
        _stop.IsEnabled = value && _running is not null;
    }
    private async Task RunTests(IEnumerable<int> indices)
    {
        using var cancellation = new CancellationTokenSource(); _running = cancellation; Busy(true);
        try
        {
            foreach (int i in indices)
            {
                if (cancellation.IsCancellationRequested) break;
                _status[i].Text = "Выполняется"; _results[i] = "RUNNING"; Refresh();
                var watch = Stopwatch.StartNew();
                using var process = Process.GetCurrentProcess(); process.Refresh(); long before = process.WorkingSet64;
                try
                {
                    var details = await Task.Run(() => TechnologyTests.Run(i, _folder, cancellation.Token));
                    _status[i].Text = "PASS"; _results[i] = "PASS — " + details;
                }
                catch (OperationCanceledException) { _status[i].Text = "Отменено"; _results[i] = "CANCELLED"; }
                catch (Exception ex) { _status[i].Text = "FAIL"; _results[i] = "FAIL — " + ex.GetType().Name + ": " + ex.Message; }
                watch.Stop(); process.Refresh();
                _results[i] += $"\nElapsed: {watch.ElapsedMilliseconds} ms; process working set before/after: {before / 1048576}/{process.WorkingSet64 / 1048576} MiB; lifetime peak: {process.PeakWorkingSet64 / 1048576} MiB.";
                Refresh(); Save();
            }
        }
        finally { _running = null; Busy(false); Refresh(); }
    }
    private async Task ManualWork(Func<Task<string>> action)
    {
        Busy(true);
        try { _manual.Add(await action()); Refresh(); Save(); }
        finally { Busy(false); }
    }
    private void Refresh()
    {
        var b = new StringBuilder();
        b.AppendLine("# KPC Workbench Report — " + AppBuildInfo.Version);
        b.AppendLine($"UTC: {DateTime.UtcNow:O}; OS: {RuntimeInformation.OSDescription}; architecture: {RuntimeInformation.ProcessArchitecture}; CPU threads: {Environment.ProcessorCount}; dynamic code supported: {RuntimeFeature.IsDynamicCodeSupported}; GC memory budget: {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1048576} MiB");
        for (int i = 0; i < _results.Length; i++) { b.AppendLine(); b.AppendLine("## " + TechnologyTests.Names[i]); b.AppendLine(_results[i]); }
        b.AppendLine("\n## Manual checks (not automatically certified)");
        foreach (var line in _manual) b.AppendLine(line);
        b.AppendLine("\nStage 0 is not complete until independent KDBX compatibility, physical QR and production RS library are validated.");
        _report.Text = b.ToString();
    }
    private void Save()
    {
        File.WriteAllText(Path.Combine(_folder, "TechnologyTests-Report.md"), _report.Text ?? "", new UTF8Encoding(false));
        using var stream = File.Create(Path.Combine(_folder, "TechnologyTests-Report.json"));
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        writer.WriteStartObject();
        writer.WriteString("version", AppBuildInfo.Version);
        writer.WriteString("utc", DateTime.UtcNow);
        writer.WriteString("os", RuntimeInformation.OSDescription);
        writer.WriteString("architecture", RuntimeInformation.ProcessArchitecture.ToString());
        writer.WriteNumber("cpuThreads", Environment.ProcessorCount);
        writer.WriteBoolean("dynamicCodeSupported", RuntimeFeature.IsDynamicCodeSupported);
        writer.WriteStartArray("tests");
        for (int i = 0; i < _results.Length; i++)
        {
            writer.WriteStartObject(); writer.WriteString("name", TechnologyTests.Names[i]);
            writer.WriteString("status", _results[i] == "NOT RUN" ? "NOT RUN" : _results[i].Split(' ')[0]); writer.WriteString("details", _results[i]); writer.WriteEndObject();
        }
        writer.WriteEndArray(); writer.WriteStartArray("manual");
        foreach (var line in _manual) writer.WriteStringValue(line);
        writer.WriteEndArray(); writer.WriteEndObject(); writer.Flush();
    }
}
