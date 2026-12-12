using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using KeePassXCCardPrint.Rendering;
using KeePassXCCardPrint.Services;
using KeePassXCCardPrint.ViewModels;

namespace KeePassXCCardPrint;

public partial class SettingsView
{
    private async void OnQrProfiles(object? sender,RoutedEventArgs e)
    {
        if(Owner is not { } owner || DataContext is not ShellViewModel vm)return;
        await new QrProfileWindow(vm).ShowDialog(owner);
    }
}

internal sealed class QrProfileWindow : Window
{
    internal QrProfileWindow(ShellViewModel vm)
    {
        var settings=vm.Settings;
        string L(string ru,string uk,string en)=>TemplateEditorLayout.L(settings.Language,ru,uk,en);
        Title=L("QR-коды: профили и тестирование","QR-коди: профілі й тестування","QR profiles and calibration");
        Width=570;Height=540;MinWidth=400;MinHeight=300;ShowInTaskbar=false;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        PrintWindowIcons.Attach(this);AdaptiveViewport.LimitDialog(this);
        var root=new DockPanel();var body=new StackPanel{Spacing=8,Margin=new Thickness(12)};
        var footer=new StackPanel{Orientation=Orientation.Horizontal,Spacing=6,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(12)};
        var apply=PrintDialogButtons.Create(L("Применить","Застосувати","Apply"),"check");
        var close=PrintDialogButtons.Create(L("Закрыть","Закрити","Close"),"cancel");
        footer.Children.Add(apply);footer.Children.Add(close);DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        root.Children.Add(new ScrollViewer{Content=body});Content=root;
        TextBlock Text(string value)=>new(){Text=value,TextWrapping=TextWrapping.Wrap};
        string[] descriptions=Enumerable.Range(1,5).Select(i=>QrDensityProfiles.Get(i).Description(settings.Language)).ToArray();
        var application=new ComboBox{ItemsSource=new[]{L("По шаблону (прежнее поведение)","За шаблоном (попередня поведінка)","Template rules (legacy)")}.Concat(descriptions).ToArray(),SelectedIndex=QrDensityProfiles.Normalize(settings.ApplicationQrDensity,0),HorizontalAlignment=HorizontalAlignment.Stretch};
        var applicationInfo=Text("");
        var archive=new ComboBox{ItemsSource=descriptions,SelectedIndex=QrDensityProfiles.Normalize(settings.ArchiveQrDensity)-1,HorizontalAlignment=HorizontalAlignment.Stretch};
        body.Children.Add(Text(L("Прикладные QR (TOTP, Passkey, поля)","Прикладні QR (TOTP, Passkey, поля)","Application QR (TOTP, Passkey, fields)")));body.Children.Add(application);body.Children.Add(applicationInfo);
        body.Children.Add(Text(L("Профиль задаёт минимум модуля. Более строгие ограничения поля сохраняются; код не разделяется. Если не помещается — печать блокируется.","Профіль задає мінімум модуля. Суворіші обмеження поля зберігаються; код не ділиться. Якщо не вміщується — друк блокується.","Profile sets a minimum module size. Stricter field rules remain; codes are never split. Oversize codes block printing.")));
        body.Children.Add(Text(L("Архивные QR (KPC-1)","Архівні QR (KPC-1)","Archive QR (KPC-1)")));body.Children.Add(archive);
        var info=Text("");body.Children.Add(info);
        void Refresh()
        {
            var p=QrDensityProfiles.Get(archive.SelectedIndex+1);
            applicationInfo.Text=application.SelectedIndex==0?L("Используются настройки шаблона.","Використовуються налаштування шаблону.","Existing template settings apply."):QrDensityProfiles.Get(application.SelectedIndex).Guidance(settings.Language);
            info.Text=p.Guidance(settings.Language)+" "+L("Предел пакета / фрагмента: ","Межа пакета / фрагмента: ","Packet / fragment limit: ")+$"{p.PacketBytes} / {p.PacketBytes-108} B. "+L("При меньшем QR ёмкость уменьшается. Высокие профили требуют испытаний.","Для меншого QR місткість зменшується. Високі профілі потребують випробувань.","Smaller QR sizes reduce capacity. High density needs physical testing.");
        }
        archive.SelectionChanged+=(_,_)=>Refresh();application.SelectionChanged+=(_,_)=>Refresh();Refresh();
        body.Children.Add(new Separator());
        body.Children.Add(Text(L("Тестовые карточки: QR 50 × 50 мм, без данных базы", "Тестові картки: QR 50 × 50 мм, без даних бази", "Calibration cards: 50 × 50 mm QR, no vault data")));
        var set=new ComboBox{ItemsSource=new[]{L("Прикладные: 5 × Q","Прикладні: 5 × Q","Text: 5 × Q"),L("Архивные: 5 × Q","Архівні: 5 × Q","Binary: 5 × Q"),L("Расширенный: 30 (M/Q/H)","Розширений: 30 (M/Q/H)","Extended: 30 (M/Q/H)")},SelectedIndex=1,HorizontalAlignment=HorizontalAlignment.Stretch};body.Children.Add(set);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,Spacing=6};body.Children.Add(buttons);
        var print=PrintDialogButtons.Create(L("Печать…","Друк…","Print…"),"print");
        var pdf=PrintDialogButtons.Create(L("PDF…","PDF…","PDF…"),"save");buttons.Children.Add(print);buttons.Children.Add(pdf);
        var notice=Text(L("Сканер автоматически определяет тестовые QR. Параметры и измерения доступны в результатах сканирования. Не меняйте масштаб при печати.","Сканер автоматично визначає тестові QR. Параметри й вимірювання доступні в результатах сканування. Не змінюйте масштаб друку.","Scanner recognizes test QR automatically. Parameters and measurements appear in scan results. Print at actual size."));body.Children.Add(notice);
        bool running=false;
        apply.Click+=(_,_)=>{if(running)return;vm.SetQrDensityProfiles(application.SelectedIndex,archive.SelectedIndex+1);Close();};
        close.Click+=(_,_)=>{if(!running)Close();};
        Closing+=(_,e)=>{if(running)e.Cancel=true;};
        async Task Execute(bool export)
        {
            if(running)return;running=true;apply.IsEnabled=close.IsEnabled=print.IsEnabled=pdf.IsEnabled=false;
            try
            {
                int choice=set.SelectedIndex;
                var appearance=new CardAppearance{WidthMm=54,HeightMm=85.6,DuplexEnabled=false};
                using var plan=await Task.Run(()=>QrCalibrationSpec.BuildSheet(choice!=1,choice!=0,choice==2,settings.Language));
                var paper=PaperGeometry.Resolve(settings.PaperFormat,settings.PrintLandscape);
                var sheets=PrintDocumentPipeline.Plan(plan.Cards,appearance,paper);
                if(!export)await new PrintDialog(vm,settings,(appearance,sheets),()=>{}).ShowDialog(this);
                else
                {
                    var file=await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions{SuggestedFileName="KPC-QR-calibration.pdf",DefaultExtension="pdf",FileTypeChoices=[new FilePickerFileType("PDF"){Patterns=["*.pdf"]}]});
                    if(file is null)return;
                    var bytes=await Task.Run(()=>PrintDocumentPipeline.ExportVectorPdf(sheets,appearance));
                    using var stream=await file.OpenWriteAsync();await stream.WriteAsync(bytes);await stream.FlushAsync();
                    notice.Text=L("PDF сохранён.","PDF збережено.","PDF saved.");
                }
            }
            catch(Exception ex) when(ex is not OutOfMemoryException){notice.Text=L("Не удалось сформировать или напечатать тестовые карточки.","Не вдалося сформувати або надрукувати тестові картки.","Could not prepare or print calibration cards.");}
            finally{running=false;apply.IsEnabled=close.IsEnabled=print.IsEnabled=pdf.IsEnabled=true;}
        }
        print.Click+=async(_,_)=>await Execute(false);pdf.Click+=async(_,_)=>await Execute(true);
    }
}
