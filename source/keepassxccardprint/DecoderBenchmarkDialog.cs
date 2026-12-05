using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using FluentIcons.Common;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint;

internal static class DecoderBenchmarkDialog
{
    private static string T(string ru,string uk,string en)=>ScannerResultDialog.T(ru,uk,en);
    internal static string State(DecoderBenchmarkResult r)=>r.Status switch
    {
        "ok" when r.Sustainable=>T("Достаточно для 30 FPS","Достатньо для 30 FPS","Sustains 30 FPS"),
        "ok"=>T("Недостаточно / нестабильно","Недостатньо / нестабільно","Insufficient / unstable"),
        "decode-failed"=>T("Ошибка декодирования","Помилка декодування","Decode failed"),
        _=>T("Некорректный результат","Некоректний результат","Invalid output")
    };
    internal static string Detail(DecoderBenchmarkResult r)=>$"{r.Report} · {State(r)}";
    internal static async Task Show(Window owner,VideoDecoderCandidate[] candidates,string? selectedId,string? selectedCodec,int selectedSize)
    {
        var win=new Window{Title=T("Нагрузочная проверка декодеров","Навантажувальна перевірка декодерів","Decoder benchmark"),Width=880,MinWidth=560,Height=570,MinHeight=330,WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false};
        PrintWindowIcons.Attach(win);
        var root=new DockPanel{Margin=new Thickness(12),LastChildFill=true};win.Content=root;
        var footer=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,6,0,0)};DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        Button B(string ru,string uk,string en,Icon icon)=>PrintDialogButtons.Create(T(ru,uk,en),ActionIconVectors.Create(icon));
        var run=B("Проверить","Перевірити","Benchmark",Icon.ArrowSync);
        var stop=B("Отменить","Скасувати","Cancel",Icon.Dismiss);stop.IsEnabled=false;
        var copy=B("Копировать отчёт","Копіювати звіт","Copy report",Icon.Copy);
        var close=B("Закрыть","Закрити","Close",Icon.Dismiss);
        foreach(var b in new[]{run,stop,copy,close}){b.Margin=new Thickness(4,2,0,0);footer.Children.Add(b);}
        var body=new StackPanel{Spacing=6};root.Children.Add(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
        var setup=new StackPanel{Spacing=5};var card=new Border{Child=setup,Padding=new Thickness(8)};card.Classes.Add("settings-card");body.Children.Add(card);
        var title=new TextBlock{Text=T("Тестовые видеопотоки","Тестові відеопотоки","Test streams")};title.Classes.Add("section-heading");setup.Children.Add(title);
        var inventory=new TextBlock{TextWrapping=TextWrapping.Wrap};setup.Children.Add(inventory);
        var component=B("FFmpeg…","FFmpeg…","FFmpeg…",Icon.ArrowDownload);
        var genLabel=new TextBlock{TextWrapping=TextWrapping.Wrap,FontSize=12,VerticalAlignment=VerticalAlignment.Center};
        var genRow=new WrapPanel();genRow.Children.Add(genLabel);component.Margin=new Thickness(5,0,0,0);genRow.Children.Add(component);setup.Children.Add(genRow);
        setup.Children.Add(new TextBlock{TextWrapping=TextWrapping.Wrap,FontSize=11,Text=T("Генерация выполняется встроенными библиотеками FFmpeg GPL Shared (libx264/libx265), без внешних программ. При необходимости обновите единственный компонент FFmpeg.","Генерація виконується вбудованими бібліотеками FFmpeg GPL Shared (libx264/libx265), без зовнішніх програм. За потреби оновіть єдиний компонент FFmpeg.","Generation uses the integrated FFmpeg GPL Shared libraries (libx264/libx265), without external programs. Update the single FFmpeg component if required.")});
        var size=new ComboBox{ItemsSource=new[]{T("Все разрешения","Усі роздільності","All resolutions")}.Concat(DecoderBenchmark.Sizes.Select(s=>s.ToString())).ToArray(),SelectedIndex=Math.Clamp(selectedSize,0,3)+1,MinWidth=145};
        var codec=new ComboBox{ItemsSource=new[]{T("Все кодеки","Усі кодеки","All codecs"),"H.264","HEVC Main","HEVC Main10"},SelectedIndex=Math.Max(0,Array.IndexOf(DecoderBenchmark.Codecs,selectedCodec)+1),MinWidth=130};
        var device=new ComboBox{ItemsSource=new[]{T("Все декодеры","Усі декодери","All decoders")}.Concat(candidates.Select(c=>c.Label)).ToArray(),SelectedIndex=Math.Max(0,Array.FindIndex(candidates,c=>c.Id==selectedId)+1),MinWidth=180,MaxWidth=530};
        var selection=new WrapPanel();foreach(var c in new[]{size,codec,device}){c.Margin=new Thickness(0,0,5,3);selection.Children.Add(c);}setup.Children.Add(selection);
        var prepare=B("Сгенерировать","Згенерувати","Generate",Icon.DocumentOnePage);
        var recreate=B("Пересоздать","Пересоздати","Regenerate",Icon.ArrowSync);
        var delete=B("Удалить потоки","Видалити потоки","Delete streams",Icon.Dismiss);
        var clear=B("Удалить результаты","Видалити результати","Delete results",Icon.Dismiss);
        var actions=new WrapPanel();foreach(var b in new[]{prepare,recreate,delete,clear}){b.Margin=new Thickness(0,0,4,3);actions.Children.Add(b);}setup.Children.Add(actions);
        var status=new TextBlock{TextWrapping=TextWrapping.Wrap};body.Children.Add(status);
        var progress=new ProgressBar{IsIndeterminate=true,IsVisible=false,Height=4};body.Children.Add(progress);
        var results=new StackPanel{Spacing=4};var resultsCard=new Border{Child=results,Padding=new Thickness(7)};resultsCard.Classes.Add("settings-card");body.Children.Add(resultsCard);
        var note=new TextBlock{TextWrapping=TextWrapping.Wrap,FontSize=11,Text=T("10 секунд при подаче 30 FPS. Измеряется штатный конвейер до готового предпросмотра. Для GPU автоматически сравниваются два рабочих readback. Сеть и QR исключены.","10 секунд із подаванням 30 FPS. Вимірюється штатний конвеєр до готового перегляду. Для GPU автоматично порівнюються два робочі readback. Мережа та QR виключені.","10 seconds of 30 FPS input. Measures the live pipeline through preview preparation. Both supported GPU readbacks are compared internally. Network and QR are excluded.")};body.Children.Add(note);
        CancellationTokenSource? cancel=null;string report="";
        BenchmarkSize[] SelectedSizes()=>size.SelectedIndex<=0?DecoderBenchmark.Sizes:[DecoderBenchmark.Sizes[size.SelectedIndex-1]];
        string[] SelectedCodecs()=>codec.SelectedIndex<=0?DecoderBenchmark.Codecs:[DecoderBenchmark.Codecs[codec.SelectedIndex-1]];
        VideoDecoderCandidate[] SelectedDevices()=>device.SelectedIndex<=0?candidates:[candidates[device.SelectedIndex-1]];
        void Refresh()
        {
            var files=DecoderBenchmark.Inventory();inventory.Text=$"{files.Count}/12 · {files.Bytes/1048576d:F1} MiB";
            genLabel.Text=NetworkFfmpegManager.IsReady?T("Библиотеки готовы: ","Бібліотеки готові: ","Libraries ready: ")+NetworkFfmpegManager.Version:T("Требуется обновление FFmpeg до GPL Shared.","Потрібне оновлення FFmpeg до GPL Shared.","FFmpeg GPL Shared update required.");
            results.Children.Clear();var lines=new List<string>();
            foreach(var c in SelectedDevices())foreach(var co in SelectedCodecs())
            {
                var measured=DecoderBenchmark.Results(c.Id,co).Where(r=>SelectedSizes().Any(s=>s.Width==r.Width&&s.Height==r.Height)).OrderBy(r=>r.Width).ThenBy(r=>r.Mode).ToArray();
                if(measured.Length==0)continue;
                string heading=$"{c.Label} / {co}";lines.Add(heading);results.Children.Add(new TextBlock{Text=heading,FontWeight=FontWeight.SemiBold,TextWrapping=TextWrapping.Wrap});
                foreach(var group in measured.GroupBy(r=>(r.Width,r.Height)))
                {
                    var best=DecoderBenchmark.DisplayResult(c.Id,co,group.Key.Width,group.Key.Height);
                    if(best is not null)results.Children.Add(new TextBlock{Text=Detail(best),FontSize=12,TextWrapping=TextWrapping.Wrap});
                    foreach(var r in group)lines.Add(Detail(r)); // detailed report retains both strategies and errors
                }
            }
            report=string.Join("\n",lines);copy.IsEnabled=report.Length>0;
            if(lines.Count==0)results.Children.Add(new TextBlock{Text=T("Результаты ещё не измерены.","Результати ще не виміряні.","No benchmark measurements yet."),TextWrapping=TextWrapping.Wrap});
        }
        void Busy(bool busy)
        {
            foreach(var b in new[]{run,prepare,recreate,delete,clear,component,close})b.IsEnabled=!busy;
            size.IsEnabled=codec.IsEnabled=device.IsEnabled=!busy;stop.IsEnabled=busy;progress.IsVisible=busy;
        }
        async Task Work(bool measure,bool regenerate=false)
        {
            if(cancel is not null)return;
            if(!NetworkFfmpegManager.IsReady)
            {
                await FfmpegComponentDialog.Show(win);Refresh();
                if(!NetworkFfmpegManager.IsReady){status.Text=T("Для тестов обновите компонент FFmpeg.","Для тестів оновіть компонент FFmpeg.","Update the FFmpeg component to run tests.");return;}
            }
            cancel=new();var ct=cancel.Token;Busy(true);
            var ss=SelectedSizes();var cs=SelectedCodecs();var ds=SelectedDevices();
            try
            {
                var updates=new Progress<string>(text=>{if(cancel is not null)status.Text=text;});
                await Task.Run(()=>measure?DecoderBenchmark.Run(ds,ss,cs,updates,ct):DecoderBenchmark.Prepare(ss,cs,regenerate,updates,ct),ct);
                status.Text=T("Готово","Готово","Completed");
            }
            catch(OperationCanceledException){status.Text=T("Отменено","Скасовано","Canceled");}
            catch(InvalidDataException ex){status.Text=T("Ошибка генерации или проверки: ","Помилка генерації або перевірки: ","Generation or validation error: ")+ex.Message;}
            catch(IOException ex){status.Text=T("Ошибка доступа к компоненту или диску: ","Помилка доступу до компонента або диска: ","Component or disk access error: ")+ex.Message;}
            catch(InvalidOperationException ex){status.Text=T("Не удалось завершить: ","Не вдалося завершити: ","Could not complete: ")+ex.Message;}
            catch(Exception ex){status.Text=T("Не удалось завершить: ","Не вдалося завершити: ","Could not complete: ")+ex.GetType().Name;}
            finally{cancel?.Dispose();cancel=null;Busy(false);Refresh();}
        }
        component.Click+=async (_,_)=>{if(cancel is not null)return;await FfmpegComponentDialog.Show(win);Refresh();};
        size.SelectionChanged+=(_,_)=>Refresh();codec.SelectionChanged+=(_,_)=>Refresh();device.SelectionChanged+=(_,_)=>Refresh();
        prepare.Click+=async (_,_)=>await Work(false);recreate.Click+=async (_,_)=>await Work(false,true);run.Click+=async (_,_)=>await Work(true);
        void Remove(bool data){try{DecoderBenchmark.Delete(data);status.Text=T("Удалено","Видалено","Deleted");Refresh();}catch(Exception ex){status.Text=ex.GetType().Name;}}
        delete.Click+=(_,_)=>Remove(false);clear.Click+=(_,_)=>Remove(true);
        copy.Click+=async (_,_)=>{try{if(win.Clipboard is not null)await win.Clipboard.SetTextAsync(report);}catch(Exception){}};
        stop.Click+=(_,_)=>{stop.IsEnabled=false;cancel?.Cancel();};close.Click+=(_,_)=>win.Close();win.Closing+=(_,e)=>{if(cancel is not null){e.Cancel=true;cancel.Cancel();}};
        Refresh();await win.ShowDialog(owner);
    }
}
