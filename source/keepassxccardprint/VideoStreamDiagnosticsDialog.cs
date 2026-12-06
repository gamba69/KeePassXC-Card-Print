using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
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
    private readonly TextBlock _status=new(){MinHeight=20,TextWrapping=Avalonia.Media.TextWrapping.NoWrap,TextTrimming=Avalonia.Media.TextTrimming.CharacterEllipsis};
    private readonly CheckBox _pause=new();
    private long _version=-1;
    private Vector? _reportOffset;
    private static string T(string ru,string uk,string en)=>ScannerResultDialog.T(ru,uk,en);
    internal VideoStreamDiagnosticsDialog(Window owner,VideoStreamJournal journal)
    {
        _journal=journal;Title=T("Диагностика видеопотока","Діагностика відеопотоку","Video stream diagnostics");
        Width=920;Height=680;MinWidth=480;MinHeight=360;RequestedThemeVariant=owner.ActualThemeVariant;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;ShowInTaskbar=false;PrintWindowIcons.Attach(this);
        var panel=new Grid{Margin=new Thickness(12),RowDefinitions=new RowDefinitions("Auto,Auto,*,Auto"),RowSpacing=8};
        var explanation=new TextBlock{TextWrapping=Avalonia.Media.TextWrapping.Wrap,Text=T("Сбор выключен. Включите его для записи журнала. Остановка или закрытие окна прекращает сбор; последний отчёт можно скопировать или сохранить.","Збір вимкнено. Увімкніть його для запису журналу. Зупинка або закриття вікна припиняє збір; останній звіт можна скопіювати або зберегти.","Capture is off. Enable it to record the report. Stopping or closing the window stops collection; the last report can be copied or saved.")};
        panel.Children.Add(explanation);
        var actions=new WrapPanel{Orientation=Orientation.Horizontal};Grid.SetRow(actions,1);panel.Children.Add(actions);
        _pause.Content=T("Собирать диагностику","Збирати діагностику","Collect diagnostics");_pause.IsChecked=false;_pause.Margin=new Thickness(0,0,10,4);actions.Children.Add(_pause);
        Button Make(FluentIcon icon,string label)
        {
            var button=new Button{Margin=new Thickness(0,0,6,4)};var row=new StackPanel{Orientation=Orientation.Horizontal,Spacing=5};
            row.Children.Add(ActionIconVectors.Create(icon,16));row.Children.Add(new TextBlock{Text=label});button.Content=row;actions.Children.Add(button);return button;
        }
        var copy=Make(FluentIcon.Copy,T("Копировать отчёт","Копіювати звіт","Copy report"));
        var export=Make(FluentIcon.FolderOpen,T("Сохранить TXT…","Зберегти TXT…","Save TXT…"));
        var clear=Make(FluentIcon.Dismiss,T("Очистить журнал","Очистити журнал","Clear history"));
        Grid.SetRow(_report,2);ScrollViewer.SetHorizontalScrollBarVisibility(_report,ScrollBarVisibility.Visible);ScrollViewer.SetVerticalScrollBarVisibility(_report,ScrollBarVisibility.Visible);panel.Children.Add(_report);
        _report.LayoutUpdated+=(_,_)=>RestoreReportScroll();
        Grid.SetRow(_status,3);panel.Children.Add(_status);Content=panel;
        _pause.IsCheckedChanged+=(_,_)=>{_journal.SetCollecting(_pause.IsChecked==true);_version=-1;Refresh();};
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
        clear.Click+=(_,_)=>{_journal.Clear();_version=-1;Refresh();_status.Text=T("Журнал очищен","Журнал очищено","History cleared");};
        _timer.Tick+=(_,_)=>Refresh();Closed+=(_,_)=>{_timer.Stop();_journal.SetCollecting(false);};_timer.Start();Refresh();
    }
    private void Refresh()
    {
        if(_journal.Version==_version)return;
        // Do not destroy the user's selection while they are copying a live report.
        // Collection continues independently of this visual refresh.
        if(_report.IsFocused&&_report.SelectionStart!=_report.SelectionEnd)return;
        var snapshot=_journal.Snapshot();_version=snapshot.Version;
        if(_report.Text==snapshot.Report)return;
        var offset=ReportScroll()?.Offset;
        _report.Text=snapshot.Report;
        _reportOffset=offset;
        if(offset.HasValue)Dispatcher.UIThread.Post(RestoreReportScroll,DispatcherPriority.Background);
    }
    private ScrollViewer? ReportScroll()=>_report.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
    private void RestoreReportScroll()
    {
        if(_reportOffset is not { } offset||ReportScroll() is not { } scroll)return;
        _reportOffset=null;
        scroll.Offset=new Vector(Math.Clamp(offset.X,0,Math.Max(0,scroll.Extent.Width-scroll.Viewport.Width)),
            Math.Clamp(offset.Y,0,Math.Max(0,scroll.Extent.Height-scroll.Viewport.Height)));
    }
}
