using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using FluentIcons.Common;
using KeePassXCCardPrint.Services;
using System.Globalization;

namespace KeePassXCCardPrint;

// One diagnostics window for implemented interfaces. No probe or benchmark runs on opening.
internal static class DecoderBenchmarkDialog
{
    private static string T(string ru,string uk,string en)=>ScannerResultDialog.T(ru,uk,en);
    internal static string State(DecoderBenchmarkResult r)=>r.Status switch
    {
        "ok" when r.Sustainable=>T("Стабильно","Стабільно","Stable"),
        "ok"=>T("Недостаточно / нестабильно","Недостатньо / нестабільно","Insufficient / unstable"),
        "decode-failed"=>T("Ошибка декодирования","Помилка декодування","Decode failed"),
        _=>T("Некорректный результат","Некоректний результат","Invalid output")
    };
    internal static string Detail(DecoderBenchmarkResult r)=>$"{r.Report} · {State(r)}";
    private static string GeometryFile=>Path.Combine(SettingsLocation.AppDataRoot,"scanner-decoder-window.txt");
    private static string ProbeState(VideoDecoderProbe? p)=>p?.Status switch
    {
        VideoProbeStatus.Working=>T("Работает","Працює","Working"),
        VideoProbeStatus.Unsupported=>T("Нет","Немає","Unsupported"),
        VideoProbeStatus.RuntimeMissing=>T("Нет FFmpeg","Немає FFmpeg","FFmpeg missing"),
        VideoProbeStatus.NotTested or null=>"—",
        _=>T("Ошибка","Помилка","Error")
    };
    internal static async Task Show(Window owner,VideoDecoderCandidate[] candidates,string? selectedId,string? selectedCodec,int selectedSize,AvCodecThreadTuning.Status? calibration=null,string? profile=null)
    {
        var win=new Window{Title=T("Видеодекодеры","Відеодекодери","Video decoders"),Width=760,MinWidth=560,Height=480,MinHeight=340,WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false,RequestedThemeVariant=owner.ActualThemeVariant};
        try{var xy=File.ReadAllText(GeometryFile).Split('|');if(xy.Length==2&&double.TryParse(xy[0],NumberStyles.Float,CultureInfo.InvariantCulture,out double w)&&double.TryParse(xy[1],NumberStyles.Float,CultureInfo.InvariantCulture,out double h)&&double.IsFinite(w)&&double.IsFinite(h)){win.Width=Math.Clamp(w,560,1200);win.Height=Math.Clamp(h,340,900);}}catch(IOException){}catch(UnauthorizedAccessException){}
        PrintWindowIcons.Attach(win);
        var root=new DockPanel{Margin=new Thickness(10),LastChildFill=true};win.Content=root;
        Button B(string ru,string uk,string en,Icon icon)=>PrintDialogButtons.Create(T(ru,uk,en),ActionIconVectors.Create(icon));
        TextBlock L(string value)=>new(){Text=value,VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap};
        var footer=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,5,0,0)};DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        var quick=B("Совместимость","Сумісність","Compatibility",Icon.Checkmark);
        var run=B("Проверить выбранное","Перевірити вибране","Test selection",Icon.ArrowSync);
        var all=B("Проверить все","Перевірити всі","Test all",Icon.ArrowSync);
        var stop=B("Отменить","Скасувати","Cancel",Icon.Dismiss);stop.IsEnabled=false;
        var close=B("Закрыть","Закрити","Close",Icon.Dismiss);
        foreach(var b in new[]{quick,run,all,stop,close}){b.Margin=new Thickness(3,2,0,0);footer.Children.Add(b);}
        var progressRow=new StackPanel{Spacing=2,Margin=new Thickness(0,3,0,3)};DockPanel.SetDock(progressRow,Dock.Bottom);root.Children.Add(progressRow);
        var status=new TextBlock{Height=20,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};progressRow.Children.Add(status);
        var phase=new TextBlock{Height=19,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};progressRow.Children.Add(phase);
        (ProgressBar Bar,TextBlock Percent) ProgressLine(string title)
        {
            var row=new Grid{ColumnDefinitions=new ColumnDefinitions("110,*,52"),ColumnSpacing=7,Height=19};
            row.Children.Add(new TextBlock{Text=title,VerticalAlignment=VerticalAlignment.Center});
            var bar=new ProgressBar{Minimum=0,Maximum=100,Height=8,MinHeight=0,MinWidth=0,VerticalAlignment=VerticalAlignment.Center};
            if(VideoDiagnosticsUi.Brush(owner,"KpAccentBrush") is { } accent)bar.Foreground=accent;
            Grid.SetColumn(bar,1);row.Children.Add(bar);
            var percent=new TextBlock{Text="—",HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center};Grid.SetColumn(percent,2);row.Children.Add(percent);
            progressRow.Children.Add(row);return (bar,percent);
        }
        var current=ProgressLine(T("Текущий тест","Поточний тест","Current test"));
        var overall=ProgressLine(T("Все тесты","Усі тести","All tests"));
        void SetProgress((ProgressBar Bar,TextBlock Percent) line,double? fraction)
        {
            line.Bar.IsIndeterminate=!fraction.HasValue;
            if(fraction is double f){line.Bar.Value=100*Math.Clamp(f,0,1);line.Percent.Text=$"{line.Bar.Value:F0}%";}
            else{line.Bar.Value=0;line.Percent.Text="—";}
        }
        void SetBars(double? one,double? total){SetProgress(current,one);SetProgress(overall,total);}
        void SetStage(string text){phase.Text=text;ToolTip.SetTip(phase,text);}
        void SetStatus(string text){status.Text=text;ToolTip.SetTip(status,text);}
        string Phase(BenchmarkProgress p)=>(p.Phase switch
        {
            "stream"=>T("Подготовка тестового потока","Підготовка тестового потоку","Preparing test stream"),
            "warmup"=>T("Прогрев декодера","Прогрів декодера","Decoder warm-up"),
            "measure"=>T("Нагрузочное измерение","Навантажувальне вимірювання","Load measurement"),
            _=>T("Измерение завершено","Вимірювання завершено","Measurement finished")
        })+(p.Mode.Length==0?"": " · "+p.Mode);
        var header=new StackPanel{Spacing=4};DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        var component=B("Управление FFmpeg","Керування FFmpeg","Manage FFmpeg",Icon.Settings);var runtime=L("");
        var componentRow=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto"),ColumnSpacing=4};componentRow.Children.Add(runtime);Grid.SetColumn(component,1);componentRow.Children.Add(component);header.Children.Add(componentRow);
        var setup=new WrapPanel();header.Children.Add(setup);
        var size=new ComboBox{ItemsSource=DecoderBenchmark.Sizes.Select(s=>s.ToString()).ToArray(),SelectedIndex=Math.Clamp(selectedSize,0,DecoderBenchmark.Sizes.Length-1),MinWidth=125};
        var fps=new TextBox{Text="30",MinWidth=85,Width=85,MaxLength=2,HorizontalContentAlignment=HorizontalAlignment.Center};
        ToolTip.SetTip(fps,T("Целая частота от 5 до 60 FPS","Ціла частота від 5 до 60 FPS","Integer frame rate from 5 to 60 FPS"));
        var filter=new ComboBox{ItemsSource=new[]{T("Доступные","Доступні","Available"),T("Рабочие","Робочі","Working"),T("Все","Усі","All")},SelectedIndex=0,MinWidth=120};
        VideoDiagnosticsUi.Combo(owner,size);VideoDiagnosticsUi.Combo(owner,filter);VideoDiagnosticsUi.Input(owner,fps);
        void Field(Panel panel,string label,Control control){var s=new StackPanel{Spacing=1,Margin=new Thickness(0,0,8,3)};s.Children.Add(new TextBlock{Text=label,FontSize=11});s.Children.Add(control);panel.Children.Add(s);}
        Field(setup,T("Разрешение","Роздільність","Resolution"),size);Field(setup,T("Целевой FPS","Цільовий FPS","Target FPS"),fps);Field(setup,T("Показать","Показати","Show"),filter);
        var baseline=DecoderBenchmark.DefaultPlan;
        var saved=profile is null?Array.Empty<AvCodecThreadTuning.Entry>():AvCodecThreadTuning.SavedFor(profile);
        var planInfo=L("");planInfo.FontSize=11;
        Field(setup,T("CPU используется","CPU використовується","CPU configuration in use"),planInfo);
        if(calibration?.Source is { } source)
        {
            int si=Array.FindIndex(DecoderBenchmark.Sizes,s=>s.Width==source.Width&&s.Height==source.Height);if(si>=0)size.SelectedIndex=si;
            if(double.IsFinite(source.MediaFps))fps.Text=((int)Math.Clamp(Math.Round(source.MediaFps),5,60)).ToString(CultureInfo.InvariantCulture);
        }
        // Fluent scrollbars may overlay the viewport. Reserve a stable gutter
        // inside the content, including when the scrollbar is temporarily hidden.
        var body=new StackPanel{Spacing=5,Margin=new Thickness(0,0,12,0)};
        root.Children.Add(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,HorizontalContentAlignment=HorizontalAlignment.Stretch});
        var table=new StackPanel{Spacing=0};var card=new Border{Child=table,Padding=new Thickness(0)};card.Classes.Add("settings-card");body.Children.Add(card);
        var brief=L(T("Выберите строку или ячейку.","Виберіть рядок або комірку.","Select a row or cell."));brief.MinHeight=24;body.Children.Add(brief);
        var detail=L("");detail.FontSize=12;
        var live=L("");live.FontSize=12;
        var tech=L("");tech.FontSize=12;
        var inventory=L("");
        var streamPanel=new StackPanel{Spacing=4};streamPanel.Children.Add(inventory);
        var prepare=B("Создать","Створити","Generate",Icon.DocumentOnePage);var recreate=B("Пересоздать","Пересоздати","Regenerate",Icon.ArrowSync);var delete=B("Удалить потоки","Видалити потоки","Delete streams",Icon.Dismiss);
        var streamActions=new WrapPanel();foreach(var b in new[]{prepare,recreate,delete}){b.Margin=new Thickness(0,0,3,2);streamActions.Children.Add(b);}streamPanel.Children.Add(streamActions);
        var advanced=new StackPanel{Spacing=3};var allSizes=new CheckBox{Content=T("Все разрешения","Усі роздільності","All resolutions")};advanced.Children.Add(allSizes);
        var rateChoices=new WrapPanel();var rateChecks=DecoderBenchmark.Rates.Select(rate=>new CheckBox{Content=rate.ToString(CultureInfo.InvariantCulture),Margin=new Thickness(0,0,5,0)}).ToArray();foreach(var check in rateChecks)rateChoices.Children.Add(check);
        advanced.Children.Add(L(T("Дополнительные FPS (к текущему)","Додаткові FPS (до поточного)","Additional target rates")));advanced.Children.Add(rateChoices);
        var extended=B("Запустить расширенную проверку","Запустити розширену перевірку","Run extended test",Icon.ArrowSync);advanced.Children.Add(extended);
        var techPanel=new StackPanel{Spacing=3};var inspect=B("Информация о библиотеках","Інформація про бібліотеки","Inspect libraries",Icon.DocumentOnePage);var copy=B("Копировать отчёт","Копіювати звіт","Copy report",Icon.Copy);var techActions=new WrapPanel();techActions.Children.Add(inspect);techActions.Children.Add(copy);techPanel.Children.Add(techActions);techPanel.Children.Add(tech);
        var clear=B("Удалить результаты","Видалити результати","Delete results",Icon.Dismiss);
        void Section(string name,Control content)
        {
            // Compact sections share the same card and button palette as Settings.
            var panel=new StackPanel{Spacing=4};var heading=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto"),ColumnSpacing=5};
            heading.Children.Add(new TextBlock{Text=name,VerticalAlignment=VerticalAlignment.Center,FontSize=12});
            var arrow=new ContentControl{Content=ActionIconVectors.Create(Icon.ChevronRight,14),VerticalAlignment=VerticalAlignment.Center};Grid.SetColumn(arrow,1);heading.Children.Add(arrow);
            var toggle=new Button{Content=heading,HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch,MinHeight=26,Padding=new Thickness(4,2)};toggle.Classes.Add("table-sort");
            content.IsVisible=false;panel.Children.Add(toggle);panel.Children.Add(content);
            toggle.Click+=(_,_)=>{content.IsVisible=!content.IsVisible;arrow.Content=ActionIconVectors.Create(content.IsVisible?Icon.ChevronDown:Icon.ChevronRight,14);};
            var section=new Border{Child=panel,Padding=new Thickness(5,2)};section.Classes.Add("settings-card");body.Children.Add(section);
        }
        Section(T("Подробности измерения","Подробиці вимірювання","Measurement details"),detail);Section(T("Реальная эксплуатация","Реальна експлуатація","Live observations"),live);Section(T("Тестовые потоки","Тестові потоки","Test streams"),streamPanel);Section(T("Расширенная проверка","Розширена перевірка","Extended test"),advanced);Section(T("Техническая информация","Технічна інформація","Technical information"),techPanel);Section(T("Управление результатами","Керування результатами","Manage results"),clear);
        var expanded=new HashSet<int>();var probes=VideoDecoderManager.CachedProbes().ToDictionary(p=>(p.Id,p.Codec));
        string? id=selectedId,codec=selectedCodec;int? adapter=null;
        string[] codes=DecoderBenchmark.Codecs,labels=["H.264","HEVC","Main10"];
        CancellationTokenSource? cancel=null;bool busy=false;string libraryReport="";
        bool IsCurrent(CancellationToken ct)=>busy&&cancel is not null&&cancel.Token==ct&&!ct.IsCancellationRequested;
        BenchmarkSize Size()=>DecoderBenchmark.Sizes[Math.Clamp(size.SelectedIndex,0,DecoderBenchmark.Sizes.Length-1)];
        int lastFps=int.TryParse(fps.Text,out int initialFps)?initialFps:30;
        bool ValidFps()=>int.TryParse(fps.Text,NumberStyles.None,CultureInfo.InvariantCulture,out int n)&&n is >=5 and <=60;
        int Fps()=>ValidFps()?int.Parse(fps.Text!,CultureInfo.InvariantCulture):lastFps;
        AvCodecThreadTuning.Plan Plan(string co,BenchmarkSize sz,int rate)
        {
            if(calibration?.Source is { } source&&AvCodecThreadTuning.MatchesBenchmark(calibration.Codec,source,co,sz.Width,sz.Height,rate))return calibration.Active;
            return saved.FirstOrDefault(e=>e.Selected.HasValue&&AvCodecThreadTuning.MatchesBenchmark(e.Codec,e.Source,co,sz.Width,sz.Height,rate))?.Selected??baseline;
        }
        string PlanLabel(AvCodecThreadTuning.Plan p)=>p.ToString()+" · "+(p==baseline?T("По умолчанию","Типово","Default"):T("Калибровка","Калібрування","Calibrated"));
        VideoDecoderProbe? Probe(VideoDecoderCandidate c,string co)=>probes.GetValueOrDefault((c.Id,co));
        DecoderBenchmarkResult? Measured(VideoDecoderCandidate c,string co)=>DecoderBenchmark.DisplayResult(c.Id,co,Size().Width,Size().Height,Fps(),Plan(co,Size(),Fps()));
        bool Working(VideoDecoderCandidate c,string co)=>Measured(c,co)?.Valid==true||Probe(c,co)?.Passed==true;
        bool Visible(VideoDecoderCandidate c)=>filter.SelectedIndex==2||codes.Any(co=>filter.SelectedIndex==1?Working(c,co):Working(c,co)||Probe(c,co) is null||Probe(c,co)?.Status==VideoProbeStatus.NotTested);
        VideoDecoderCandidate[] Selected()=>id is not null?candidates.Where(c=>c.Id==id).ToArray():adapter.HasValue?candidates.Where(c=>c.Adapter==adapter.Value).ToArray():[];
        string[] SelectedCodecs()=>codec is not null&&codes.Contains(codec)?[codec]:codes;
        string Name(VideoDecoderCandidate c)=>c.Label.Contains(" / ")?c.Label[..c.Label.LastIndexOf(" / ",StringComparison.Ordinal)]:c.Label;
        string Interface(VideoDecoderCandidate c)=>c.Label.Contains(" / ")?c.Label[(c.Label.LastIndexOf(" / ",StringComparison.Ordinal)+3)..]:c.Label;
        void RefreshDetails()
        {
            var ds=Selected();var cs=SelectedCodecs();var lines=new List<string>();var history=new List<string>();
            var configured=cs.Select(co=>(Codec:co,Plan:Plan(co,Size(),Fps()))).ToArray();
            planInfo.Text=ds.Length>0&&ds.All(c=>c.Hardware)?T("Не применяется (GPU)","Не застосовується (GPU)","Not applicable (GPU)"):configured.Select(x=>x.Plan).Distinct().Count()==1?PlanLabel(configured[0].Plan):string.Join(" · ",configured.Select(x=>x.Codec+": "+x.Plan));
            ToolTip.SetTip(planInfo,planInfo.Text);
            foreach(var c in ds)foreach(var co in cs)
            {
                var m=Measured(c,co);var p=Probe(c,co);
                lines.Add(c.Label+" / "+co+" · "+ProbeState(p));
                if(p is not null)lines.Add($"{p.Detail}; stage {p.Stage}; HRESULT {p.HResult}");
                foreach(var r in DecoderBenchmark.Results(c.Id,co).Where(r=>r.Width==Size().Width&&r.Height==Size().Height&&r.TargetFps==Fps()&&(c.Hardware||r.CpuPlan==DecoderBenchmark.PlanKey(Plan(co,Size(),Fps())))))lines.Add(Detail(r));
                foreach(var l in LiveDecoderPerformance.Samples(c.Id,co).Where(l=>l.Width==Size().Width&&l.Height==Size().Height))history.Add(c.Label+" / "+co+"\n"+l.Report);
            }
            detail.Text=lines.Count==0?"—":string.Join("\n",lines);live.Text=history.Count==0?T("Нет наблюдений для этого разрешения.","Немає спостережень для цієї роздільності.","No observations for this resolution."):string.Join("\n\n",history);
            var one=ds.Length==1&&cs.Length==1?Measured(ds[0],cs[0]):null;
            brief.Text=ds.Length==0?T("Выберите строку или ячейку.","Виберіть рядок або комірку.","Select a row or cell."):ds.Length==1&&cs.Length==1?ds[0].Label+" / "+cs[0]+" · "+(one is null?ProbeState(Probe(ds[0],cs[0])):$"{one.Fps:F1}/{one.TargetFps} FPS · CPU {one.Cpu:F0}% · {State(one)}"):T("Выбрано: ","Вибрано: ","Selected: ")+$"{ds.Length} × {cs.Length}";
            run.IsEnabled=!busy&&ValidFps()&&ds.Length>0;all.IsEnabled=extended.IsEnabled=!busy&&ValidFps();
        }
        void Refresh()
        {
            runtime.Text=NetworkFfmpegManager.IsReady?"FFmpeg · "+NetworkFfmpegManager.Version+" · "+T("Готов","Готовий","Ready"):T("FFmpeg не установлен или требует обновления","FFmpeg не встановлено або потребує оновлення","FFmpeg missing or needs update");
            var files=DecoderBenchmark.Inventory();inventory.Text=$"{files.Count}/12 · {files.Bytes/1048576d:F1} MiB";
            table.Children.Clear();int rowIndex=0;
            Grid Row(bool head=false)
            {
                var g=new Grid{ColumnDefinitions=new ColumnDefinitions("2.2*,*,*,*"),ColumnSpacing=3};var r=new Border{Child=g,Padding=new Thickness(4,1)};r.Classes.Add("hyphenation-row");if(!head&&rowIndex++%2==1)r.Classes.Add("stripe");table.Children.Add(r);return g;
            }
            void Put(Grid g,Control control,int col){Grid.SetColumn(control,col);g.Children.Add(control);}
            var heading=Row(true);Put(heading,L(T("Устройство / интерфейс","Пристрій / інтерфейс","Device / interface")),0);for(int i=0;i<3;i++)Put(heading,new TextBlock{Text=labels[i],HorizontalAlignment=HorizontalAlignment.Center,FontWeight=FontWeight.SemiBold},i+1);
            void AddRow(VideoDecoderCandidate[] group,bool parent)
            {
                var first=group[0];var row=Row();bool open=expanded.Contains(first.Adapter);bool marked=parent?id is null&&adapter==first.Adapter:id==first.Id;
                var name=new Button{HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Left,Padding=new Thickness(parent?2:20,2,2,2),MinHeight=26};name.Classes.Add("table-sort");
                var nameRow=new StackPanel{Orientation=Orientation.Horizontal,Spacing=4};if(parent)nameRow.Children.Add(ActionIconVectors.Create(open?Icon.ChevronDown:Icon.ChevronRight,14));
                nameRow.Children.Add(new TextBlock{Text=parent?Name(first):first.Hardware?Interface(first):first.Label,TextTrimming=TextTrimming.CharacterEllipsis,FontWeight=parent?FontWeight.SemiBold:FontWeight.Normal});name.Content=nameRow;
                name.Click+=(_,_)=>{if(busy)return;if(parent){adapter=first.Adapter;id=null;if(!expanded.Add(first.Adapter))expanded.Remove(first.Adapter);}else{id=first.Id;adapter=null;}codec=null;Refresh();};Put(row,name,0);
                if(marked&&codec is null)
                {
                    name.FontWeight=FontWeight.Bold;
                    if(table.Children.LastOrDefault() is Border rowBorder)rowBorder.Background=VideoDiagnosticsUi.Brush(owner,"KpRowMarkedBrush");
                }
                for(int i=0;i<codes.Length;i++)
                {
                    string co=codes[i];var best=group.Select(c=>(Candidate:c,Result:Measured(c,co))).OrderByDescending(x=>x.Result?.Sustainable==true).ThenByDescending(x=>x.Result?.Valid==true).ThenByDescending(x=>x.Result?.Fps??-1).First();
                    var result=best.Result;var p=Probe(best.Candidate,co);string label=result is not null?result.Valid?$"{result.Fps:F1}":T("Ошибка","Помилка","Error"):group.Any(c=>Working(c,co))?T("Работает","Працює","Working"):group.All(c=>Probe(c,co)?.Status==VideoProbeStatus.Unsupported)?T("Нет","Немає","No"):p is null?"—":ProbeState(p);
                    var button=new Button{HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Center,Padding=new Thickness(2),MinHeight=26};button.Classes.Add("table-sort");
                    var content=new StackPanel{Orientation=Orientation.Horizontal,Spacing=3,HorizontalAlignment=HorizontalAlignment.Center};
                    if(result is not null||group.Any(c=>Working(c,co)))content.Children.Add(ActionIconVectors.Create(result is null||result.Sustainable?Icon.Checkmark:result.Valid?Icon.Warning:Icon.DismissCircle,13));
                    content.Children.Add(new TextBlock{Text=label,FontWeight=marked&&codec==co?FontWeight.Bold:FontWeight.Normal,VerticalAlignment=VerticalAlignment.Center});button.Content=content;
                    ToolTip.SetTip(button,result is not null?State(result)+$" · {result.Fps:F1}/{Fps()} FPS":ProbeState(p));
                    button.Click+=(_,_)=>{if(busy)return;if(parent){adapter=first.Adapter;id=null;}else{id=first.Id;adapter=null;}codec=co;Refresh();};
                    var selected=marked&&codec==co;
                    var cell=new Border{Child=button,BorderThickness=new Thickness(1),BorderBrush=selected?VideoDiagnosticsUi.Brush(owner,"KpAccentBrush"):Brushes.Transparent,
                        Background=selected?VideoDiagnosticsUi.Brush(owner,"KpRowMarkedBrush"):Brushes.Transparent,CornerRadius=new CornerRadius(2)};
                    Put(row,cell,i+1);
                }
            }
            foreach(var group in candidates.Where(Visible).GroupBy(c=>c.Adapter).OrderBy(g=>g.Key))
            {
                var items=group.ToArray();if(group.Key<0){AddRow(items,false);continue;}AddRow(items,true);if(expanded.Contains(group.Key))foreach(var c in items)AddRow([c],false);
            }
            RefreshDetails();
        }
        void Busy(bool value)
        {
            busy=value;foreach(var b in new[]{quick,run,all,close,prepare,recreate,delete,clear,component,inspect,extended})b.IsEnabled=!value;
            size.IsEnabled=fps.IsEnabled=filter.IsEnabled=allSizes.IsEnabled=!value;foreach(var c in rateChecks)c.IsEnabled=!value;
            stop.IsEnabled=value;
        }
        async Task Work(Func<CancellationToken,Task> action)
        {
            if(busy)return;
            cancel=new();var token=cancel.Token;Busy(true);SetBars(null,null);SetStage("");
            try{await action(token);token.ThrowIfCancellationRequested();SetStatus(T("Готово","Готово","Completed"));SetStage("");SetBars(1,1);}
            catch(OperationCanceledException){SetStatus(T("Отменено","Скасовано","Canceled"));SetStage("");}
            catch(Exception ex){status.Text=T("Ошибка: ","Помилка: ","Error: ")+ex.Message;ToolTip.SetTip(status,ex.Message);}
            finally{if(current.Bar.IsIndeterminate){current.Bar.IsIndeterminate=false;current.Percent.Text="—";}if(overall.Bar.IsIndeterminate){overall.Bar.IsIndeterminate=false;overall.Percent.Text="—";}cancel.Dispose();cancel=null;Busy(false);Refresh();}
        }
        async Task EnsureRuntime(){if(!NetworkFfmpegManager.IsReady){await FfmpegComponentDialog.Show(win);Refresh();}}
        async Task Test(bool every,bool multi=false)
        {
            if(busy||!ValidFps())return;await EnsureRuntime();if(!NetworkFfmpegManager.IsReady)return;
            var ds=every?candidates:Selected();var cs=every?codes:SelectedCodecs();if(ds.Length==0)return;
            BenchmarkSize[] sizes=multi&&allSizes.IsChecked==true?DecoderBenchmark.Sizes:[Size()];int[] rates=multi?new[]{Fps()}.Concat(DecoderBenchmark.Rates.Where((_,i)=>rateChecks[i].IsChecked==true)).Distinct().ToArray():[Fps()];var jobs=(from rate in rates from sz in sizes from c in ds from co in cs where VideoDecoderManager.Supports(c,co) select (rate,sz,c,co,plan:Plan(co,sz,rate))).ToArray();
            if(jobs.Length==0)return;
            await Work(async ct=>{int done=0,total=jobs.Length;SetBars(0,0);
                foreach(var (rate,sz,c,co,plan) in jobs)
                {
                    ct.ThrowIfCancellationRequested();int index=done;
                    SetStatus($"{T("Тест","Тест","Test")} {index+1}/{total} · {c.Label} · {co} · {sz} · {rate} FPS"+(c.Hardware?"": " · "+plan));
                    SetStage(T("Подготовка","Підготовка","Preparing"));SetBars(0,(double)index/total);
                    var updates=new Progress<BenchmarkProgress>(p=>
                    {
                        if(!IsCurrent(ct)||done!=index)return;
                        SetStage(Phase(p)+$" · {p.Current:P0}");SetBars(p.Fraction,(index+p.Fraction)/total);
                    });
                    await Task.Run(()=>DecoderBenchmark.Run([c],[sz],[co],new Progress<string>(_=>{}),ct,rate,plan,p=>((IProgress<BenchmarkProgress>)updates).Report(p)),ct);
                    done++;SetBars(1,(double)done/total);Refresh();
                }
            });
        }
        async Task Generate(bool again)
        {
            if(busy)return;await EnsureRuntime();if(!NetworkFfmpegManager.IsReady)return;var ss=new[]{Size()};var cs=SelectedCodecs();
            await Work(async ct=>
            {
                SetStatus(T("Создание тестовых потоков","Створення тестових потоків","Generating test streams"));SetBars(0,0);
                IProgress<string> name=new Progress<string>(x=>{if(IsCurrent(ct))SetStatus(x);});
                IProgress<BenchmarkProgress> updates=new Progress<BenchmarkProgress>(p=>{if(IsCurrent(ct)){SetStage(Phase(p)+$" · {p.Current:P0}");SetBars(p.Current,p.Fraction);}});
                await Task.Run(()=>DecoderBenchmark.Prepare(ss,cs,again,name,ct,p=>updates.Report(p)),ct);
            });
        }
        component.Click+=async (_,_)=>{if(!busy){await FfmpegComponentDialog.Show(win);candidates=VideoDecoderManager.Candidates();probes=VideoDecoderManager.CachedProbes().ToDictionary(p=>(p.Id,p.Codec));Refresh();}};
        quick.Click+=async (_,_)=>{if(busy)return;await EnsureRuntime();if(!NetworkFfmpegManager.IsReady)return;await Work(async ct=>{var updates=new Progress<VideoDecoderProgress>(p=>{if(!IsCurrent(ct))return;if(p.Result is { } r){probes[(r.Id,r.Codec)]=r;Refresh();}SetStatus($"{T("Совместимость","Сумісність","Compatibility")} {p.Completed}/{p.Total} · {p.Candidate?.Label} · {p.Codec}");SetStage(T("Проверка декодера","Перевірка декодера","Checking decoder"));SetBars(p.Result is null?null:1,(double)p.Completed/Math.Max(1,p.Total));});var result=await Task.Run(()=>VideoDecoderManager.ProbeAll(true,ct,candidates,updates),ct);probes=result.ToDictionary(p=>(p.Id,p.Codec));});};
        run.Click+=async (_,_)=>await Test(false);all.Click+=async (_,_)=>await Test(true);extended.Click+=async (_,_)=>await Test(true,true);
        prepare.Click+=async (_,_)=>await Generate(false);recreate.Click+=async (_,_)=>await Generate(true);
        async Task Remove(bool results){await Work(ct=>Task.Run(()=>{DecoderBenchmark.Delete(results);if(results)VideoDecoderManager.DeleteCache();},ct));if(results){probes.Clear();Refresh();}}
        delete.Click+=async (_,_)=>await Remove(false);clear.Click+=async (_,_)=>await Remove(true);
        inspect.Click+=async (_,_)=>await Work(async ct=>{var info=await Task.Run(()=>FfmpegRuntime.InspectInstalled(ct),ct);libraryReport=info.Status+"\n"+info.Report;tech.Text=libraryReport;});
        copy.Click+=async (_,_)=>{try{var lines=candidates.SelectMany(c=>codes.SelectMany(co=>new[]{c.Label+" / "+co+" · "+ProbeState(Probe(c,co))+" · "+Probe(c,co)?.Detail}.Concat(DecoderBenchmark.Results(c.Id,co).Select(Detail)).Concat(LiveDecoderPerformance.Samples(c.Id,co).Select(l=>l.Report))));if(win.Clipboard is not null)await win.Clipboard.SetTextAsync(string.Join("\n",lines)+"\n"+libraryReport);}catch(Exception){}};
        size.SelectionChanged+=(_,_)=>Refresh();filter.SelectionChanged+=(_,_)=>Refresh();
        fps.TextChanged+=(_,_)=>{bool valid=ValidFps();fps.Classes.Set("invalid",!valid);if(valid){lastFps=Fps();Refresh();}else{run.IsEnabled=all.IsEnabled=extended.IsEnabled=false;}};
        stop.Click+=(_,_)=>{stop.IsEnabled=false;cancel?.Cancel();};close.Click+=(_,_)=>win.Close();win.Closing+=(_,e)=>{if(busy){e.Cancel=true;cancel?.Cancel();}};
        win.Closed+=(_,_)=>{try{Directory.CreateDirectory(SettingsLocation.AppDataRoot);File.WriteAllText(GeometryFile,FormattableString.Invariant($"{win.Width}|{win.Height}"));}catch(IOException){}catch(UnauthorizedAccessException){}};
        Refresh();await win.ShowDialog(owner);
    }
}
