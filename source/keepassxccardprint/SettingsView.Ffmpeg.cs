using Avalonia.Interactivity;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint;

public partial class SettingsView
{
    private void RefreshFfmpegSettings()
    {
        FfmpegCaption.Text=L("Сетевые камеры","Мережеві камери","Network cameras");
        FfmpegState.Text="FFmpeg · "+FfmpegComponentDialog.Status()+" · "+L("Рекомендуемая: ","Рекомендована: ","Recommended: ")+NetworkFfmpegManager.Version+
            (NetworkFfmpegManager.UpdateAvailable?" · "+L("Доступно обновление","Доступне оновлення","Update available"):"");
        FfmpegManageLabel.Text=L("Управление…","Керування…","Manage…");
        VideoCriteriaLabel.Text=L("Критерии стабильности…","Критерії стабільності…","Stability criteria…");
    }
    private async void OnVideoCriteria(object? sender,RoutedEventArgs e)
    {
        if(Owner is { } owner)await LiveVideoSetupDialog.EditPolicy(owner);
    }
    private async void OnManageFfmpeg(object? sender,RoutedEventArgs e)
    {
        if(Owner is not { } owner)return;
        await FfmpegComponentDialog.Show(owner);
        RefreshFfmpegSettings();
    }
}
