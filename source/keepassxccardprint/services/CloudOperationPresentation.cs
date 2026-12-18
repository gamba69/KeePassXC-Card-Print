using KeePassXC.CloudTransport;

namespace KeePassXCCardPrint.Services;

internal static class CloudOperationPresentation
{
    private static string L(string language, string ru, string uk, string en) => language switch
    { "uk" => uk, "en" => en, _ => ru };

    internal static string Stage(CloudOperationStage stage, string language) => stage switch
    {
        CloudOperationStage.ConnectionQueue => L(language, "Очередь соединения", "Черга з’єднання", "Connection queue"),
        CloudOperationStage.ProtonSession => L(language, "Ожидание общей сессии Proton", "Очікування спільної сесії Proton", "Waiting for shared Proton session"),
        CloudOperationStage.Configuration => L(language, "Конфигурация", "Конфігурація", "Configuration"),
        CloudOperationStage.ProviderWork => L(language, "Операция провайдера", "Операція провайдера", "Provider operation"),
        CloudOperationStage.ConnectionProbe => L(language, "Проверка доступа", "Перевірка доступу", "Checking access"),
        CloudOperationStage.Authentication => L(language, "Авторизация", "Авторизація", "Authentication"),
        CloudOperationStage.RemoteRoot => L(language, "Проверка облачной папки", "Перевірка хмарної теки", "Checking remote folder"),
        CloudOperationStage.HttpExchange => L(language, "HTTP-обмен", "HTTP-обмін", "HTTP exchange"),
        CloudOperationStage.CliInvocation => L(language, "Вызов CLI", "Виклик CLI", "CLI invocation"),
        CloudOperationStage.Transfer => L(language, "Передача данных", "Передавання даних", "Data transfer"),
        CloudOperationStage.RetryDelay => L(language, "Ожидание повторной попытки", "Очікування повторної спроби", "Retry delay"),
        _ => L(language, "Транспорт", "Транспорт", "Transport")
    };

    internal static string Phase(CloudOperationPhase phase, string language) => phase switch
    {
        CloudOperationPhase.Queued => L(language, "В очереди", "У черзі", "Queued"),
        CloudOperationPhase.Running => L(language, "Выполняется", "Виконується", "Running"),
        CloudOperationPhase.Retrying => L(language, "Повтор", "Повтор", "Retrying"),
        CloudOperationPhase.Completed => L(language, "Завершено", "Завершено", "Completed"),
        CloudOperationPhase.Failed => L(language, "Ошибка", "Помилка", "Failed"),
        CloudOperationPhase.Cancelled => L(language, "Отменено", "Скасовано", "Cancelled"),
        _ => "—"
    };

    internal static string Describe(CloudOperationUpdate update, string language) =>
        L(language, "Транспорт", "Транспорт", "Transport") + ": " +
        Stage(update.Stage, language) + " · " + (update.ActivityEnded && update.Phase == CloudOperationPhase.Running
            ? L(language, "Последнее действие завершено", "Останню дію завершено", "Last activity ended")
            : Phase(update.Phase, language)) +
        (update.RetryDelay is { } delay ? $" ({delay.TotalSeconds:0.0} s)" : "") +
        (update.Issue is { } issue ? " · " + Issue(issue.Code, language) : "");

    internal static string Issue(string code, string language) => code switch
    {
        "RESOURCE_WAIT_TIMEOUT" => L(language, "Истекло ожидание ресурса", "Вичерпано час очікування ресурсу", "Resource wait timed out") + " (" + code + ")",
        "OPERATION_TIMEOUT" => L(language, "Истекло время операции", "Вичерпано час операції", "Operation timed out") + " (" + code + ")",
        "REMOTE_ROOT_MISSING" => L(language, "Облачная папка не найдена", "Хмарну теку не знайдено", "Remote folder not found") + " (" + code + ")",
        "AUTH_REQUIRED" => L(language, "Требуется авторизация", "Потрібна авторизація", "Authentication required") + " (" + code + ")",
        "ACCESS_DENIED" => L(language, "Доступ запрещён", "Доступ заборонено", "Access denied") + " (" + code + ")",
        _ => code
    };

    internal static string Step(CloudDiagnosticStep step, string language)
    {
        var name = step.Code switch
        {
            "CONFIGURATION" => L(language, "Конфигурация", "Конфігурація", "Configuration"),
            "CONNECTION_AND_AUTHENTICATION" => L(language, "Подключение и авторизация", "Підключення та авторизація", "Connection and authentication"),
            "REMOTE_ROOT_LIST" => L(language, "Чтение списка в облачной папке", "Читання списку у хмарній теці", "Remote folder listing"),
            _ => step.Code
        };
        var state = step.State switch
        {
            CloudDiagnosticState.Passed => L(language, "Пройдено", "Пройдено", "Passed"),
            CloudDiagnosticState.Failed => L(language, "Ошибка", "Помилка", "Failed"),
            CloudDiagnosticState.Running => L(language, "Выполняется", "Виконується", "Running"),
            CloudDiagnosticState.Cancelled => L(language, "Отменено", "Скасовано", "Cancelled"),
            _ => L(language, "Не выполнялось", "Не виконувалося", "Not run")
        };
        return name + ": " + state + (step.Issue is { } issue ? " · " + Issue(issue.Code, language) : "");
    }

    internal static string Statistics(CloudOperationStatistics stats, string language)
    {
        var m = stats.TransportMetrics;
        return L(language, "Время", "Час", "Elapsed") + $": {stats.Elapsed.TotalSeconds:0.0} s · " +
            L(language, "очередь", "черга", "queue") + $" {stats.QueueTime.TotalSeconds:0.0} s · Proton {stats.ProtonSessionWait.TotalSeconds:0.0} s · " +
            L(language, "выполнение", "виконання", "execution") + $" {stats.ExecutionTime.TotalSeconds:0.0} s\n" +
            $"HTTP: {m.HttpRequests} ({m.HttpElapsed.TotalSeconds:0.0} s) · CLI: {m.CliInvocations} ({m.CliElapsed.TotalSeconds:0.0} s) · " + L(language, "кэш", "кеш", "cache") + $": {m.CacheHits}/{m.CacheMisses} · " +
            L(language, "попытки / повторы", "спроби / повтори", "attempts / retries") + $": {stats.Attempts}/{stats.Retries}\n" +
            L(language, "Принято / отправлено, байт", "Прийнято / надіслано, байтів", "Downloaded / uploaded, bytes") +
            $": {m.DownloadedPayloadBytes:N0} / {m.UploadedPayloadBytes:N0}";
    }
}

// Single diagnostic operation, bounded state. Callbacks may arrive on a worker;
// the UI polls immutable snapshots. A terminal report remains authoritative.
internal sealed class CloudDiagnosticProgress
{
    private readonly object _gate = new();
    private readonly CloudDiagnosticStep[] _steps = [
        new("CONFIGURATION", CloudDiagnosticState.NotRun),
        new("CONNECTION_AND_AUTHENTICATION", CloudDiagnosticState.NotRun),
        new("REMOTE_ROOT_LIST", CloudDiagnosticState.NotRun)];
    private CloudOperationUpdate? _latest;

    internal void Observe(CloudOperationUpdate update)
    {
        if (update.Operation != CloudOperation.Check) return;
        lock (_gate)
        {
            if (_latest is { } previous && (previous.ConnectionId != update.ConnectionId ||
                previous.OperationId != update.OperationId || previous.Sequence >= update.Sequence)) return;
            _latest = update;
            if (update.DiagnosticStep is { } step)
            {
                var index = Array.FindIndex(_steps, candidate => candidate.Code == step.Code);
                if (index >= 0) _steps[index] = step;
            }
        }
    }

    internal (CloudOperationUpdate? Latest, CloudDiagnosticStep[] Steps) Snapshot()
    {
        lock (_gate) return (_latest, _steps.ToArray());
    }

    internal static void SelfTest(Action<bool, string> check)
    {
        var collector = new CloudDiagnosticProgress();
        var stats = new CloudOperationStatistics(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2), 1, 0,
            new(1, 3, 2, 4, 1, 0, 0, TimeSpan.Zero, TimeSpan.Zero));
        var initial = new CloudOperationUpdate(Guid.NewGuid(), Guid.NewGuid(), CloudProvider.WebDav,
            CloudOperation.Check, CloudOperationPhase.Running, CloudOperationStage.Configuration, 1, stats,
            DiagnosticStep: new("CONFIGURATION", CloudDiagnosticState.Passed));
        collector.Observe(initial);
        collector.Observe(initial with { Sequence = 2, Stage = CloudOperationStage.ConnectionProbe,
            DiagnosticStep = new("CONNECTION_AND_AUTHENTICATION", CloudDiagnosticState.Cancelled) });
        collector.Observe(initial); // stale update
        collector.Observe(initial with { OperationId = Guid.NewGuid(), Sequence = 3,
            DiagnosticStep = new("REMOTE_ROOT_LIST", CloudDiagnosticState.Passed) });
        var (latest, steps) = collector.Snapshot();
        check(latest?.Sequence == 2 && steps[0].State == CloudDiagnosticState.Passed &&
            steps[1].State == CloudDiagnosticState.Cancelled && steps[2].State == CloudDiagnosticState.NotRun,
            "diagnostic snapshots retain completed and cancelled steps and reject unrelated or stale updates");
        foreach (var language in new[] { "ru", "uk", "en" })
        {
            var text = CloudOperationPresentation.Statistics(stats, language);
            check(text.Contains("HTTP: 3", StringComparison.Ordinal) && text.Contains("CLI: 2", StringComparison.Ordinal) &&
                !text.Contains('%'), "operation-level metrics have real request counts, not fabricated progress");
        }
    }
}
