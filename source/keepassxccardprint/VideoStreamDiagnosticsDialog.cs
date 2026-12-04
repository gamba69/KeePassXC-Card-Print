using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using FluentIcon = FluentIcons.Common.Icon;
using KeePassXCCardPrint.Services;
using System.Text;

namespace KeePassXCCardPrint;

// Modeless: opening, pausing or closing the window never stops the camera.
internal sealed class VideoStreamDiagnosticsDialog:Window
{
    private readonly VideoStreamJournal _journal;
    private readonly DispatcherTimer _timer=new(){Interval=TimeSpan.FromMilliseconds(500)};
    private readonly TextBox _report=new(){IsReadOnly=true,AcceptsReturn=true,TextWrapping=Avalonia.Media.TextWrapping.NoWrap,FontFamily=new Avalonia.Media.FontFamily("Consolas, monospace"),FontSize=12};
    private readonly TextBlock _status=new(){TextWrapping=Avalonia.Media.TextWrapping.Wrap};
    private readonly CheckBox _pause=new();
    private long _version=-1;
    private static string T(string ru,string uk,string en)=>ScannerResultDialog.T(ru,uk,en);
    internal VideoStreamDiagnosticsDialog(Window owner,VideoStreamJournal journal)
    {
        _journal=journal;Title=T("Диагностика видеопотока","Діагностика відеопотоку","Video stream diagnostics");
        Width=920;Height=680;MinWidth=480;MinHeight=360;RequestedThemeVariant=owner.ActualThemeVariant;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;ShowInTaskbar=false;PrintWindowIcons.Attach(this);
        var panel=new Grid{Margin=new Thickness(12),RowDefinitions=new RowDefinitions("Auto,Auto,*,Auto"),RowSpacing=8};
        var explanation=new TextBlock{TextWrapping=Avalonia.Media.TextWrapping.Wrap,Text=T("Журнал сохраняется при переподключении и остановке камеры. Пауза останавливает только отображение; копирование и экспорт берут актуальные данные. Отчёт не содержит адресов, ключей, кадров и QR-данных.","Журнал зберігається під час перепідключення та зупинки камери. Пауза зупиняє лише відображення; копіювання й експорт беруть актуальні дані. Звіт не містить адрес, ключів, кадрів і QR-даних.","History survives reconnects and stopping the camera. Pause freezes the display only; copy/export use current data. No endpoints, keys, frames or QR data are included.")};
        panel.Children.Add(explanation);
        var actions=new WrapPanel{Orientation=Orientation.Horizontal};Grid.SetRow(actions,1);panel.Children.Add(actions);
        _pause.Content=T("Пауза отображения","Пауза відображення","Pause display");_pause.Margin=new Thickness(0,0,10,4);actions.Children.Add(_pause);
        Button Make(FluentIcon icon,string label)
        {
            var button=new Button{Margin=new Thickness(0,0,6,4)};var row=new StackPanel{Orientation=Orientation.Horizontal,Spacing=5};
            row.Children.Add(ActionIconVectors.Create(icon,16));row.Children.Add(new TextBlock{Text=label});button.Content=row;actions.Children.Add(button);return button;
        }
        var copy=Make(FluentIcon.Copy,T("Копировать отчёт","Копіювати звіт","Copy report"));
        var export=Make(FluentIcon.FolderOpen,T("Сохранить TXT…","Зберегти TXT…","Save TXT…"));
        var clear=Make(FluentIcon.Dismiss,T("Очистить журнал","Очистити журнал","Clear history"));
        Grid.SetRow(_report,2);ScrollViewer.SetHorizontalScrollBarVisibility(_report,ScrollBarVisibility.Auto);ScrollViewer.SetVerticalScrollBarVisibility(_report,ScrollBarVisibility.Auto);panel.Children.Add(_report);
        Grid.SetRow(_status,3);panel.Children.Add(_status);Content=panel;
        _pause.IsCheckedChanged+=(_,_)=>{if(_pause.IsChecked!=true)Refresh();};
        copy.Click+=async (_,_)=>
        {
            try{if(Clipboard is null)throw new InvalidOperationException();await Clipboard.SetTextAsync(_journal.Snapshot().Report);_status.Text=T("Отчёт скопирован","Звіт скопійовано","Report copied");}
            catch{_status.Text=T("Не удалось скопировать отчёт","Не вдалося скопіювати звіт","Could not copy report");}
        };
        export.Click+=async (_,_)=>
        {
            try
            {
                var file=await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions{Title=T("Экспорт диагностики","Експорт діагностики","Export diagnostics"),SuggestedFileName="KPC-video-diagnostics-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+".txt",DefaultExtension="txt",FileTypeChoices=[new FilePickerFileType("Text (*.txt)"){Patterns=["*.txt"]}]});
                if(file is null)return;string report=_journal.Snapshot().Report;
                await using var output=await file.OpenWriteAsync();if(output.CanSeek)output.SetLength(0);
                byte[] bytes=Encoding.UTF8.GetBytes(report);await output.WriteAsync(bytes);await output.FlushAsync();
                _status.Text=T("Отчёт сохранён","Звіт збережено","Report saved");
            }
            catch{_status.Text=T("Не удалось сохранить отчёт","Не вдалося зберегти звіт","Could not save report");}
        };
        clear.Click+=(_,_)=>{_journal.Clear();_version=-1;if(_pause.IsChecked!=true)Refresh();_status.Text=T("Журнал очищен","Журнал очищено","History cleared");};
        _timer.Tick+=(_,_)=>Refresh();Closed+=(_,_)=>_timer.Stop();_timer.Start();Refresh();
    }
    private void Refresh()
    {
        if(_pause.IsChecked==true)return;
        if(_journal.Version==_version)return;var snapshot=_journal.Snapshot();
        _version=snapshot.Version;_report.Text=snapshot.Report;
        // Summary and last failure remain at the top; pause to select older events.
    }
}
