using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using FluentIcons.Common;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint;

// The saved report is source-specific. Do not invent a source or run live
// calibration when no frames are being received.
internal static class SavedVideoCalibrationDialog
{
    private static string T(string ru,string uk,string en)=>ScannerResultDialog.T(ru,uk,en);
    internal static async Task Show(Window owner,string profile)
    {
        var win=new Window{Title=T("Калибровка CPU","Калібрування CPU","CPU calibration"),Width=520,SizeToContent=SizeToContent.Height,
            CanResize=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false,RequestedThemeVariant=owner.ActualThemeVariant};
        PrintWindowIcons.Attach(win);
        var body=new StackPanel{Margin=new Thickness(12),Spacing=7};win.Content=body;
        var note=new TextBlock{TextWrapping=Avalonia.Media.TextWrapping.Wrap};body.Children.Add(note);
        var choice=new ComboBox{HorizontalAlignment=HorizontalAlignment.Stretch,MinWidth=300};VideoDiagnosticsUi.Combo(owner,choice);body.Children.Add(choice);
        var row=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Spacing=6};body.Children.Add(row);
        var open=PrintDialogButtons.Create(T("Открыть","Відкрити","Open"),ActionIconVectors.Create(Icon.Settings));
        var close=PrintDialogButtons.Create(T("Закрыть","Закрити","Close"),ActionIconVectors.Create(Icon.Dismiss));row.Children.Add(open);row.Children.Add(close);
        AvCodecThreadTuning.Entry[] entries=[];
        void Refresh()
        {
            entries=AvCodecThreadTuning.SavedFor(profile);
            choice.ItemsSource=entries.Select(e=>$"{e.Codec}{(e.Source.Format==62?" Main10":"")} · {e.Source.Width} × {e.Source.Height} · {e.Source.MediaFps:F1} FPS · {e.Date.ToLocalTime():g}").ToArray();
            choice.SelectedIndex=entries.Length>0?0:-1;choice.IsVisible=entries.Length>0;open.IsEnabled=entries.Length>0;
            note.Text=entries.Length==0?T("Сохранённых калибровок этой камеры нет. Используется базовая конфигурация. Для анализа запустите поток.","Немає збережених калібрувань цієї камери. Використовується базова конфігурація. Для аналізу запустіть потік.","No saved calibration for this camera. The default configuration is used. Start the stream to analyze.")+"\n"+DecoderBenchmark.DefaultPlan:
                T("Выберите сохранённый поток. Можно изменить рабочую конфигурацию или сбросить результаты без запуска камеры.","Виберіть збережений потік. Можна змінити робочу конфігурацію або скинути результати без запуску камери.","Select a saved stream. Change the working configuration or reset results without starting the camera.");
        }
        open.Click+=async (_,_)=>
        {
            int i=choice.SelectedIndex;if(i<0||i>=entries.Length)return;
            try{var session=AvCodecThreadTuning.Session.ForSaved(profile,entries[i]);await VideoCalibrationDialog.Show(win,session,()=>true,()=>false,false,true);Refresh();}
            catch(Exception){note.Text=T("Не удалось открыть сохранённую калибровку.","Не вдалося відкрити збережене калібрування.","Could not open saved calibration.");}
        };
        close.Click+=(_,_)=>win.Close();Refresh();await win.ShowDialog(owner);
    }
}
