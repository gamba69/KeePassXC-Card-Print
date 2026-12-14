using Avalonia.Controls;
using Avalonia.Threading;
using FluentIcons.Avalonia;
using KeePassXCCardPrint.Services;
using KeePassXCCardPrint.ViewModels;

namespace KeePassXCCardPrint;

public partial class MainWindow
{
    private bool _cloudExitPreparing, _cloudExitPrepared, _cloudWasStarted;
    private readonly DispatcherTimer _cloudFooterTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private string _cloudFooterKey = "";

    private string CloudL(string ru, string uk, string en) => Localizer.ResolveLanguage(_settings.Language) switch
    { "uk" => uk, "en" => en, _ => ru };

    private void InitializeCloudFooter()
    {
        void Notify() => Dispatcher.UIThread.Post(RefreshCloudFooter);
        _cloudSync.Changed += Notify;
        _cloudFooterTimer.Tick += (_, _) => RefreshCloudFooter();
        _cloudFooterTimer.Start();
        Closed += (_, _) => { _cloudFooterTimer.Stop(); _cloudSync.Changed -= Notify; };
    }

    private void RefreshCloudFooter()
    {
        var panel = this.FindControl<StackPanel>("CloudFooter");
        var text = this.FindControl<TextBlock>("CloudFooterText");
        var icon = this.FindControl<ContentControl>("CloudFooterIcon");
        if (panel is null || text is null || icon is null) return;
        var activity = _cloudSync.Activity;
        var stage = activity.Stage;
        if (SettingsLocation.Mode != ConfigurationStorage.Cloud || stage == "Idle" ||
            stage == "Success" && DateTime.UtcNow - activity.ChangedUtc > TimeSpan.FromSeconds(4))
        {
            panel.IsVisible = false;
            _cloudFooterKey = "";
            return;
        }
        var label = CloudExitText.Activity(stage, _settings.Language);
        var progress = _cloudSync.LastTransferProgress;
        if (stage == "Uploading" && progress is not null &&
            CloudTransferPresentation.Matches(progress, "sync.upload", "Uploading", true) &&
            CloudTransferPresentation.Percent(progress) is double percent)
            label += $" {percent:0}%";
        var key = stage + "|" + label + "|" + activity.Detail + "|" + Localizer.ResolveLanguage(_settings.Language);
        // Match the footer label, not the default foreground of a generic icon.
        // Refresh even when the activity key is unchanged (e.g. a theme switch).
        if (icon.Content is FluentIcon currentGlyph && currentGlyph.Foreground != text.Foreground)
            currentGlyph.Foreground = text.Foreground;
        if (_cloudFooterKey == key) return;
        _cloudFooterKey = key;
        var glyph = CloudActionIcons.ForStage(stage);
        glyph.Foreground = text.Foreground;
        icon.Content = glyph;
        text.Text = label;
        ToolTip.SetTip(panel, stage is "Error" or "Conflict"
            ? CloudExitText.Reason(activity.Detail, _settings.Language) : label);
        panel.IsVisible = true;
    }

    // Save the actual local state first. Cloud validation/transport failures are
    // a separate decision and must never be reported as failed local writes.
    private async Task<bool> PrepareCloudExitAsync()
    {
        if (SettingsLocation.Mode != ConfigurationStorage.Cloud) return true;
        if (_cloudExitPrepared) return true;
        if (_cloudExitPreparing) return false;
        _cloudExitPreparing = true;
        _cloudWasStarted = _cloudSync.IsStarted;
        try
        {
            _cloudSync.Stop();
            _preferencesSaveTimer.Stop();
            while (true)
            {
                string stage = "vault-state.json";
                try
                {
                    // No awaits under the snapshot lock. In-flight transfers may
                    // finish, but cannot observe our intermediate local state.
                    lock (ConfigurationFile.SyncRoot)
                    {
                        _vm.SaveVaultPreferences(throwOnFailure: true);
                        stage = "appearance.json / appearance-template-source.json";
                        _vm.SaveCardAppearance(throwOnFailure: true);
                        stage = "ui-shell.json";
                        CaptureLayout();
                        _store.Save(_settings);
                    }
                    break;
                }
                catch (Exception ex)
                {
                    CloudSyncDiagnostics.Record("exit-local-save", ex);
                    // Show only fixed file names and safe exception metadata.
                    string reason = ex is UnauthorizedAccessException
                        ? CloudL("Windows отказала в доступе при сохранении. Возможна блокировка файла другой операцией.",
                            "Windows відмовила в доступі під час збереження. Можливе блокування файла іншою операцією.",
                            "Windows denied access while saving. Another operation may be holding the file.")
                        : CloudL("Не удалось завершить запись настроек.", "Не вдалося завершити запис налаштувань.",
                            "Could not complete writing settings.");
                    bool retry = await AppConfirmations.AskAsync(this,
                        CloudL("Не удалось сохранить настройки", "Не вдалося зберегти налаштування", "Settings save failed"),
                        stage + " · " + $"0x{ex.HResult:X8}\n" + reason + "\n" +
                        CloudL("Повторите сохранение или отмените выход. Прежние файлы не удаляются.",
                            "Повторіть збереження або скасуйте вихід. Попередні файли не видаляються.",
                            "Retry saving or cancel exit. Existing files are not deleted."),
                        CloudL("Повторить", "Повторити", "Retry"), actionIcon: "reset",
                        cancelText: CloudL("Отменить выход", "Скасувати вихід", "Cancel exit"));
                    if (!retry) return false;
                }
            }
            bool needsSync;
            try
            {
                needsSync = _cloudSync.HasUnconfirmedChanges() ||
                    _cloudSync.Activity.Stage is "Uploading" or "Downloading" or "Verifying";
            }
            catch (Exception ex)
            {
                // A snapshot/validation failure is retried by the cloud dialog,
                // which permits a conscious exit with the saved local copy.
                CloudSyncDiagnostics.Record("exit-cloud-check", ex);
                needsSync = true;
            }
            if (needsSync)
            {
                var result = await new CloudExitDialog(_cloudSync, _settings.Language).RunAsync(this);
                if (result == CloudExitChoice.Cancel) return false;
            }
            _cloudExitPrepared = true;
            return true;
        }
        catch (Exception ex)
        {
            CloudSyncDiagnostics.Record("exit-cloud-prepare", ex);
            await AppConfirmations.AskAsync(this,
                CloudL("Не удалось завершить выход", "Не вдалося завершити вихід", "Exit preparation failed"),
                CloudL("Выход отменён. Подробности в cloud-sync-errors.log.",
                    "Вихід скасовано. Подробиці у cloud-sync-errors.log.",
                    "Exit cancelled. See cloud-sync-errors.log for details."),
                CloudL("Понятно", "Зрозуміло", "OK"), cancelText: CloudL("Отмена", "Скасувати", "Cancel"));
            return false;
        }
        finally
        {
            _cloudExitPreparing = false;
            if (!_cloudExitPrepared) ResumeCloudAfterCancelledExit();
        }
    }

    private void ResumeCloudAfterCancelledExit()
    {
        _cloudExitPrepared = false;
        if (_cloudWasStarted && SettingsLocation.Mode == ConfigurationStorage.Cloud) _cloudSync.Start();
        _cloudWasStarted = false;
    }
}
