using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Media;
using Avalonia.Threading;
using FluentIcons.Common;
using KeePassXCCardPrint.Services;
using Setup=KeePassXCCardPrint.Services.LiveVideoSetup;

namespace KeePassXCCardPrint;

internal static class LiveVideoSetupDialog
{
    private static string T(string ru,string uk,string en)=>ScannerResultDialog.T(ru,uk,en);
    private static TextBlock Text(string value="")=>new(){Text=value,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
    private static string Source(Setup.Source? s)=>s is {Valid:true}?$"{s.Codec switch{"H264"=>"H.264","H265"=>"HEVC Main","MJPEG"=>"MJPEG",_=>"HEVC Main10"}} · {s.Width} × {s.Height} · {s.Bits} bit · {s.Fps:F1} FPS"+(s.Cap>0?$" → {s.Cap} FPS":" · "+T("авто FPS","авто FPS","auto FPS")):
        T("Параметры потока ещё не определены","Параметри потоку ще не визначено","Stream parameters not known yet");
    private static string Reason(string reason)=>reason switch
    {
        ""=>T("Стабильно","Стабільно","Stable"),
        "slow"=>T("Медленно","Повільно","Slow"),
        "queue"=>T("Перегрузка очереди","Перевантаження черги","Queue overload"),
        "gap"=>T("Неритмично","Нерівномірно","Uneven"),
        "qr"=>T("Недостаточно QR/с","Недостатньо QR/с","Insufficient QR/s"),
        "cpu"=>T("Превышен лимит CPU","Перевищено ліміт CPU","CPU limit exceeded"),
        "cadence"=>T("Нестабильный источник","Нестабільне джерело","Unstable source"),
        "readback"=>T("Другой тракт вывода","Інший тракт виводу","Different readback path"),
        "recovery"=>T("Работает с восстановлением","Працює з відновленням","Works with recovery"),
        "interrupted"=>T("Прервано восстановлением (старый замер)","Перервано відновленням (старий замір)","Interrupted by recovery (old result)"),
        "partial"=>T("Неполный замер","Неповний замір","Partial measurement"),
        "no-output"=>T("Нет кадров / остановка выдачи","Немає кадрів / зупинка видачі","No pictures / output stalled"),
        "no-key"=>T("Не получен ключевой кадр","Не отримано ключовий кадр","No random-access picture"),
        _ when reason.StartsWith("previous-",StringComparison.Ordinal)=>T("Предыдущий замер: ","Попередній замір: ","Previous measurement: ")+Reason(reason[9..]),
        _=>TechnicalReason(reason)
    };
    private static string TechnicalReason(string reason)
    {
        const string incompatibleMarker="CUDA driver incompatible / ";
        int incompatible=reason.IndexOf(incompatibleMarker,StringComparison.Ordinal);
        if(incompatible>=0)
            return T("Несовместимый драйвер CUDA","Несумісний драйвер CUDA","Incompatible CUDA driver")+": "+reason[(incompatible+incompatibleMarker.Length)..];
        int missingSymbol=reason.IndexOf("Cannot load ",StringComparison.Ordinal);
        if(missingSymbol>=0&&reason.Contains("Could not dynamically load CUDA",StringComparison.Ordinal))
        {
            // Show the actual loader failure rather than the generic AVERROR(-1).
            string detail=reason[missingSymbol..];int end=detail.IndexOf('[');
            if(end>0)detail=detail[..end].TrimEnd();
            return T("Ошибка загрузки CUDA","Помилка завантаження CUDA","CUDA loader failure")+": "+(detail.Length>150?detail[..150]+"…":detail);
        }
        string category=reason.Contains("readback",StringComparison.OrdinalIgnoreCase)||reason.Contains("transfer",StringComparison.OrdinalIgnoreCase)?T("Выгрузка кадра","Вивантаження кадру","Readback"):
            reason.Contains("codec unavailable",StringComparison.OrdinalIgnoreCase)||reason.Contains("configuration",StringComparison.OrdinalIgnoreCase)?T("Кодек / формат","Кодек / формат","Codec / format"):
            reason.Contains("device",StringComparison.OrdinalIgnoreCase)||reason.Contains("derivation",StringComparison.OrdinalIgnoreCase)||reason.Contains("adapter",StringComparison.OrdinalIgnoreCase)||reason.Contains(" / open /",StringComparison.OrdinalIgnoreCase)?T("Инициализация","Ініціалізація","Initialization"):
            T("Декодирование","Декодування","Decode");
        int trace=reason.IndexOf(" / FFmpeg: ",StringComparison.Ordinal);
        string brief=trace>=0?reason[..trace]:reason;
        return category+": "+(brief.Length>150?brief[..150]+"…":brief);
    }
    private static string Label(VideoDecoderCandidate[] inventory,Setup.Configuration? c)
    {
        if(c is null)return T("Не назначен","Не призначено","Not assigned");
        var name=inventory.FirstOrDefault(x=>x.Id==c.Id)?.Label??c.Id;
        if(c.Cpu is { } p)return name+" · "+(p.Mode==1?T("кадры","кадри","frame"):p.Mode==2?T("срезы","зрізи","slice"):T("кадры + срезы","кадри + зрізи","frame + slice"))+" · "+T("декод.","декод.","decode")+" "+p.Workers+" · "+T("цвет","колір","color")+" "+p.ColorWorkers;
        return name+" · "+ReadbackLabel(c.Readback);
    }
    internal static string ReadbackLabel(string mode)=>mode switch
    {
        "staging"=>T("Буфер GPU","Буфер GPU","GPU staging"),
        "pooled"=>T("Пул CPU-буферов","Пул CPU-буферів","CPU buffer pool"),
        _=>T("Передача FFmpeg","Передача FFmpeg","FFmpeg transfer")
    };
    private static bool Measured(Setup.Result? r)=>r is not null&&(r.Seconds>0||r.Input>0);
    private static string Number(Setup.Result? r,double n,string format="F1")=>Measured(r)?n.ToString(format):"—";
    private static string Verdict(Setup.Configuration c,Setup.Result? r,Setup.Configuration? testing=null)
        =>testing==c?T("Проверяется…","Перевіряється…","Testing…"):r is not null?Reason(r.Reason):!Setup.CanTest(c)?T("Отключено параметром среды","Вимкнено параметром середовища","Disabled by environment override"):T("Не проверялось","Не перевірялося","Not tested");
    private static Border Card(Control child,Thickness? padding=null)
    {var b=new Border{Child=child,Padding=padding??new Thickness(8)};b.Classes.Add("settings-card");return b;}
    private static ScrollViewer Scroll(Control content,bool horizontal=false)=>new(){Content=content,MinHeight=0,HorizontalScrollBarVisibility=horizontal?ScrollBarVisibility.Auto:ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalContentAlignment=HorizontalAlignment.Stretch};
    private static Window CreateWindow(Window owner,string title,double width,double height,double minWidth=580,double minHeight=380)
    {
        var win=new Window{Title=title,Width=width,Height=height,MinWidth=minWidth,MinHeight=minHeight,CanResize=true,WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false,RequestedThemeVariant=owner.ActualThemeVariant};
        DialogScreenPolicy.AllowMaximize(win);PrintWindowIcons.Attach(win);
        var screen=owner.Screens.ScreenFromWindow(owner)??owner.Screens.Primary;
        if(screen is not null)
        {
            var limit=DialogScreenPolicy.ClientLimit(screen.WorkingArea,screen.Scaling,new Size(24,64));
            win.MinWidth=Math.Min(win.MinWidth,limit.Width);win.MinHeight=Math.Min(win.MinHeight,limit.Height);win.Width=Math.Min(win.Width,limit.Width);win.Height=Math.Min(win.Height,limit.Height);
        }
        return win;
    }
    private static Grid Cells(string columns,string[] values,bool heading=false,int firstNumeric=1,int lastNumeric=int.MaxValue)
    {
        var grid=new Grid{ColumnDefinitions=new ColumnDefinitions(columns),ColumnSpacing=6};
        for(int i=0;i<values.Length;i++)
        {
            var t=Text(values[i]);if(heading)t.FontWeight=FontWeight.SemiBold;
            if(i>=firstNumeric&&i<=lastNumeric)
            {
                t.HorizontalAlignment=HorizontalAlignment.Stretch;
                t.TextAlignment=TextAlignment.Right;
                if(!heading)t.TextWrapping=TextWrapping.NoWrap;
            }
            Grid.SetColumn(t,i);grid.Children.Add(t);
        }
        return grid;
    }
    private static Border Row(Window owner,Control child,int index,bool marked=false)
    {
        var border=new Border{Padding=new Thickness(7,4),Child=child};border.Classes.Add("hyphenation-row");if(index>=0&&index%2==1)border.Classes.Add("stripe");
        if(marked){border.Background=VideoDiagnosticsUi.Brush(owner,"KpRowMarkedBrush");border.BorderBrush=VideoDiagnosticsUi.Brush(owner,"KpAccentBrush");border.BorderThickness=new Thickness(2,0,0,0);border.Padding=new Thickness(5,4,7,4);}
        return border;
    }
    private static Setup.Configuration[] AllConfigurations(VideoDecoderCandidate[] inventory,Setup.Result[] rows,Setup.Configuration? active=null,Setup.Configuration? testing=null,Setup.Source? source=null)
        =>Setup.Configurations(inventory,source).Concat(rows.Select(r=>r.Config)).Concat(new[]{active,testing}.OfType<Setup.Configuration>()).Distinct().OrderBy(c=>Array.FindIndex(inventory,x=>x.Id==c.Id)).ToArray();
    private static bool Assignable(Setup.Configuration c,Setup.Result[] rows,VideoDecoderCandidate[] inventory)
        =>inventory.Any(x=>x.Id==c.Id)&&Setup.CanTest(c)&&rows.Any(r=>r.Config==c&&r.Working);
    private static string ShortResult(Setup.Result? r)=>r is null?T("Не проверен","Не перевірено","Not tested"):
        Measured(r)&&r.MeasurementRevision!=Setup.CurrentMeasurementRevision?T("Прежний замер","Попередній замір","Prior measurement")+$" ({r.MeasurementRevision})":
        r.Passed?(r.Seconds is >0 and <9.5?T("Предварит.","Попередньо","Preliminary"):T("Стабильно","Стабільно","Stable")):r.Working?T("Ограниченно","Обмежено","Degraded"):
        Setup.NeedsMeasurement(r)?T("Не завершён","Не завершено","Incomplete"):T("Недоступен","Недоступний","Unavailable");
    private static string MetricValue(double? value)=>value?.ToString("F1")??"—";
    private static string TrialMetricsText(Setup.Result r)
    {
        var m=r.Metrics;
        return $"{T("Вход / декод. / выдача / превью","Вхід / декод. / видача / прев’ю","Input / decode / delivery / preview")}: {r.Input:F1} / {r.Decode:F1} / {r.Delivery:F1} / {r.Preview:F1} FPS\n"+
            $"P95 {T("отставание","відставання","relative lag")} {MetricValue(m?.QueueP95)} · {T("интервал","інтервал","gap")} {MetricValue(m?.GapP95)} · {T("декод.","декод.","decode")} {MetricValue(m?.DecodeP95)} · readback {MetricValue(m?.ReadbackP95)} ms\n"+
            $"{T("Макс. отставание / пауза","Макс. відставання / пауза","Peak relative lag / gap")}: {(m?.QueueCount>0?r.QueuePeak.ToString():"—")} / {r.Gap:F0} ms · RAM {MetricValue(m?.PeakWorkingSetMiB)} MiB\n"+
            $"{T("Пропуски / восстановления","Пропуски / відновлення","Drops / recoveries")}: {r.Skipped} / {r.Recoveries} · {T("Замер","Замір","Trial")}: {r.Seconds:F1} s · {Reason(r.Reason)}";
    }
    private const string ResultColumns="*,62,62,78,86,86,108";
    private static string[] ResultHeaders()=>[T("Конфигурация","Конфігурація","Configuration"),"FPS","CPU %","QR/s Fast",T("P95 оч. мс","P95 чер. мс","P95 Q ms"),T("P95 пауза","P95 пауза","P95 gap"),T("Состояние","Стан","Status")];
    private static string[] ResultCells(Setup.Result? r,string title="")=>[title,Measured(r)?r!.Preview.ToString("F1"):"—",Measured(r)?r!.Cpu.ToString("F1"):"—",r is {FastQr:true}?r.Qr.ToString("F1"):"—",MetricValue(r?.Metrics?.QueueP95),MetricValue(r?.Metrics?.GapP95),ShortResult(r)];
    private static IComparable? SortValue(VideoDecoderCandidate[] inventory,Setup.Configuration c,Setup.Result? r,int column)=>column switch
    {
        0=>Label(inventory,c),1=>Measured(r)?(IComparable)r!.Preview:null,2=>Measured(r)?(IComparable)r!.Cpu:null,
        3=>r is {FastQr:true}?(IComparable)r.Qr:null,4=>r?.Metrics?.QueueP95,5=>r?.Metrics?.GapP95,6=>ShortResult(r),_=>null
    };
    // Reorder existing rows rather than rebuilding the selection controls.
    private static void EnableSorting(Window owner,StackPanel table,VideoDecoderCandidate[] inventory,Func<Setup.Configuration,Setup.Result?> result,List<(Setup.Configuration Config,Border Border)> items)
    {
        var titles=ResultHeaders();var grid=new Grid{ColumnDefinitions=new ColumnDefinitions(ResultColumns),ColumnSpacing=6};
        var buttons=new SortableTableHeader[titles.Length];int column=-1;bool descending=false;
        var header=new Border{Child=grid,Padding=new Thickness(7,0)};header.Classes.Add("table-header");table.Children.Insert(0,header);
        void Sort(int index)
        {
            descending=column==index?!descending:index is 1 or 3;column=index;
            IComparable? Key((Setup.Configuration Config,Border Border) item)=>SortValue(inventory,item.Config,result(item.Config),index);
            var ordered=items.OrderBy(item=>Key(item) is null);
            var sorted=(descending?ordered.ThenByDescending(Key):ordered.ThenBy(Key)).ThenBy(item=>Label(inventory,item.Config),StringComparer.CurrentCultureIgnoreCase).ToArray();
            foreach(var item in items)table.Children.Remove(item.Border);
            for(int i=0;i<sorted.Length;i++)
            {var border=sorted[i].Border;border.Classes.Remove("stripe");if(i%2==1)border.Classes.Add("stripe");table.Children.Add(border);}
            for(int i=0;i<buttons.Length;i++)buttons[i].SetSort(i==column,descending);
        }
        for(int i=0;i<titles.Length;i++)
        {
            int index=i;
            var headerCell=new SortableTableHeader(titles[i],i is >=1 and <=5);
            var b=headerCell.Button;b.Click+=(_,_)=>Sort(index);buttons[i]=headerCell;Grid.SetColumn(b,i);grid.Children.Add(b);
        }
    }
    private static async Task<(bool Accepted,Setup.Configuration? Config,bool Retry)> Choose(Window owner,VideoDecoderCandidate[] inventory,Setup.Result[] rows,Setup.Configuration? selected,bool hardware,bool canTest)
    {
        var choices=rows.Where(r=>Assignable(r.Config,rows,inventory)&&(r.Config.Cpu is null)==hardware).OrderByDescending(r=>r.Passed).ThenBy(r=>r.Cpu).ToArray();
        var recommended=Setup.Best(choices,hardware);
        var win=CreateWindow(owner,hardware?T("Аппаратный декодер","Апаратний декодер","Hardware decoder"):T("Программный декодер","Програмний декодер","Software decoder"),1040,Math.Clamp(230+choices.Length*34,420,620));
        var root=new DockPanel{Margin=new Thickness(12),LastChildFill=true};win.Content=root;
        var footer=new StackPanel{Spacing=6,Margin=new Thickness(0,8,0,0)};DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        var summary=Text();footer.Children.Add(summary);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};footer.Children.Add(actions);
        var accept=PrintDialogButtons.Create(T("Выбрать","Обрати","Select"),ActionIconVectors.Create(Icon.Checkmark));
        var cancel=PrintDialogButtons.Create(T("Отмена","Скасувати","Cancel"),ActionIconVectors.Create(Icon.Dismiss));
        var retry=PrintDialogButtons.Create(T("Проверить","Перевірити","Test"),ActionIconVectors.Create(Icon.ArrowSync));
        foreach(var b in new[]{retry,accept,cancel}){b.Margin=new Thickness(4,3,0,0);actions.Children.Add(b);}
        var table=new StackPanel{Spacing=0};root.Children.Add(Scroll(Card(table,new Thickness(0))));
        const string columns=ResultColumns;
        Setup.Configuration? choice=choices.Any(r=>r.Config==selected)?selected:recommended??choices.FirstOrDefault()?.Config;
        var controls=new List<(Setup.Configuration Config,RadioButton Radio,Border Border)>();
        void RefreshChoice()
        {
            var r=choices.FirstOrDefault(x=>x.Config==choice);accept.IsEnabled=r is not null;retry.IsEnabled=canTest&&r is not null;
            summary.Text=r is null?T("Нет проверенных конфигураций","Немає перевірених конфігурацій","No verified configurations"):
                $"{Label(inventory,r.Config)} · {r.Preview:F1} FPS · CPU {r.Cpu:F1}% · QR/s Fast {(r.FastQr?r.Qr.ToString("F1"):"—")} · {ShortResult(r)}"+"\n"+TrialMetricsText(r)+
                (!r.Passed?"\n"+T("Возможны пропуски кадров и задержки.","Можливі пропуски кадрів і затримки.","Frame drops and delays are possible."):"");
            foreach(var item in controls)
            {
                bool mark=item.Config==choice;
                if(mark){item.Border.Background=VideoDiagnosticsUi.Brush(owner,"KpRowMarkedBrush");item.Border.BorderBrush=VideoDiagnosticsUi.Brush(owner,"KpAccentBrush");}
                else{item.Border.ClearValue(Border.BackgroundProperty);item.Border.ClearValue(Border.BorderBrushProperty);}
                item.Border.BorderThickness=new Thickness(mark?2:0,0,0,0);item.Border.Padding=new Thickness(mark?5:7,4,7,4);
            }
        }
        int line=0;
        foreach(var r in choices)
        {
            string label=Label(inventory,r.Config)+(r.Config==recommended?" · "+T("Рекомендуемый","Рекомендований","Recommended"):"");
            var cells=Cells(columns,ResultCells(r),false,1,5);
            cells.Children.RemoveAt(0);
            var title=Text(label);title.TextWrapping=TextWrapping.NoWrap;title.TextTrimming=TextTrimming.CharacterEllipsis;
            var radio=new RadioButton{GroupName="DecoderChoice",Content=title,IsChecked=r.Config==choice,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch};
            cells.Children.Add(radio);
            var row=Row(owner,cells,line++);table.Children.Add(row);controls.Add((r.Config,radio,row));
            radio.IsCheckedChanged+=(_,_)=>{if(radio.IsChecked==true){choice=r.Config;RefreshChoice();}};
            row.PointerPressed+=(_,e)=>{if(e.GetCurrentPoint(row).Properties.IsLeftButtonPressed)radio.IsChecked=true;};
            ToolTip.SetTip(row,label+"\n"+Reason(r.Reason)+$" · {r.Seconds:F1} s · {T("Пропуски","Пропуски","Drops")}: {r.Skipped} · {T("Сбросы","Скидання","Resets")}: {r.Recoveries}\n"+TrialMetricsText(r));
        }
        EnableSorting(owner,table,inventory,c=>choices.FirstOrDefault(r=>r.Config==c),controls.Select(x=>(x.Config,x.Border)).ToList());
        RefreshChoice();bool accepted=false,retest=false;
        accept.Click+=(_,_)=>{if(accept.IsEnabled&&choice is not null){accepted=true;win.Close();}};
        retry.Click+=(_,_)=>{if(retry.IsEnabled&&choice is not null){retest=true;win.Close();}};
        cancel.Click+=(_,_)=>win.Close();await win.ShowDialog(owner);return (accepted,choice,retest);
    }
    private static async Task<Setup.Configuration?> Diagnose(Window owner,VideoDecoderCandidate[] inventory,Setup.Configuration[] configs,Setup.Result[] rows,bool canTest,bool all=false)
    {
        var win=CreateWindow(owner,all?T("Сохранённые измерения","Збережені вимірювання","Saved measurements"):T("Диагностика декодеров","Діагностика декодерів","Decoder diagnostics"),1040,620);
        var root=new DockPanel{Margin=new Thickness(12),LastChildFill=true};win.Content=root;
        var footer=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        var retry=PrintDialogButtons.Create(T("Проверить выбранный","Перевірити обраний","Test selected"),ActionIconVectors.Create(Icon.ArrowSync));
        var copy=PrintDialogButtons.Create(T("Копировать","Копіювати","Copy"),ActionIconVectors.Create(Icon.Copy));
        var export=PrintDialogButtons.Create(T("Сохранить TXT…","Зберегти TXT…","Save TXT…"),ActionIconVectors.Create(Icon.FolderOpen));
        var close=PrintDialogButtons.Create(T("Закрыть","Закрити","Close"),ActionIconVectors.Create(Icon.Dismiss));
        foreach(var b in new[]{retry,copy,export,close}){b.Margin=new Thickness(4,4,0,0);footer.Children.Add(b);}
        retry.IsVisible=!all;
        var items=all?rows.Select(r=>r.Config).Distinct().ToArray():configs.Where(c=>!Assignable(c,rows,inventory)).ToArray();
        var split=new Grid{RowDefinitions=new RowDefinitions("2*,Auto,3*"),RowSpacing=6};root.Children.Add(split);
        var table=new StackPanel{Spacing=0};split.Children.Add(Scroll(Card(table,new Thickness(0))));
        var divider=new GridSplitter{Height=5,HorizontalAlignment=HorizontalAlignment.Stretch,ResizeDirection=GridResizeDirection.Rows};Grid.SetRow(divider,1);split.Children.Add(divider);
        var report=new TextBox{IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,FontFamily=new FontFamily("Consolas, monospace"),FontSize=12};
        ScrollViewer.SetVerticalScrollBarVisibility(report,ScrollBarVisibility.Visible);ScrollViewer.SetHorizontalScrollBarVisibility(report,ScrollBarVisibility.Disabled);Grid.SetRow(report,2);split.Children.Add(report);
        string Detail(Setup.Configuration c)
        {
            var r=rows.FirstOrDefault(x=>x.Config==c);
            if(r is not null&&VideoCompatibilityCache.IsPreflight(r.Reason))
            {
                string stage=r.Reason.StartsWith("compat-cache / ",StringComparison.Ordinal)?T("Исключено по кэшу совместимости","Виключено за кешем сумісності","Excluded by compatibility cache"):
                    T("Не прошёл предварительную проверку","Не пройшов попередню перевірку","Failed compatibility check");
                return Label(inventory,c)+"\n"+stage+"\n"+r.Reason+"\n"+T("Производительность не измерялась. «Проверить выбранный» повторяет предварительную проверку без кэша.","Продуктивність не вимірювалася. «Перевірити обраний» повторює попередню перевірку без кешу.","Performance was not measured. Test selected repeats the preflight without the cache.");
            }
            return Label(inventory,c)+"\n"+ShortResult(r)+"\n"+(r is null?T("Запустите поток и проверку этой конфигурации.","Запустіть потік і перевірку цієї конфігурації.","Start the stream and test this configuration."):
                Reason(r.Reason)+"\n"+r.Reason+"\n"+(r.Seconds>0?$"Input {r.Input:F1} · Decode {r.Decode:F1} · Delivery {r.Delivery:F1} · Preview {r.Preview:F1} FPS\nCPU {r.Cpu:F1}% · QR/s Fast {(r.FastQr?r.Qr.ToString("F1"):"—")} · {r.Seconds:F1} s\n"+TrialMetricsText(r):T("Замер не выполнен","Замір не виконано","No measurement")));
        }
        Setup.Configuration? selected=null,choice=items.FirstOrDefault();
        var controls=new List<(Setup.Configuration Config,Border Border)>();
        void Refresh(){var c=choice;report.Text=c is null?T("Нет недоступных или непроверенных конфигураций.","Немає недоступних або неперевірених конфігурацій.","No unavailable or untested configurations."):Detail(c);retry.IsEnabled=canTest&&c is not null&&Setup.CanTest(c)&&inventory.Any(x=>x.Id==c.Id);}
        foreach(var c in items)
        {
            var r=rows.FirstOrDefault(x=>x.Config==c);var cells=Cells(ResultColumns,ResultCells(r),false,1,5);cells.Children.RemoveAt(0);
            var title=Text(Label(inventory,c));title.TextWrapping=TextWrapping.NoWrap;title.TextTrimming=TextTrimming.CharacterEllipsis;
            var radio=new RadioButton{GroupName="DecoderDiagnostic",Content=title,IsChecked=c==choice,HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch};cells.Children.Add(radio);
            var row=Row(owner,cells,controls.Count);controls.Add((c,row));table.Children.Add(row);
            radio.IsCheckedChanged+=(_,_)=>{if(radio.IsChecked==true){choice=c;Refresh();}};
            row.PointerPressed+=(_,e)=>{if(e.GetCurrentPoint(row).Properties.IsLeftButtonPressed)radio.IsChecked=true;};
            ToolTip.SetTip(row,Label(inventory,c));
        }
        EnableSorting(owner,table,inventory,c=>rows.FirstOrDefault(r=>r.Config==c),controls);Refresh();
        retry.Click+=(_,_)=>{if(retry.IsEnabled&&choice is not null){selected=choice;win.Close();}};
        string FullReport()=>string.Join("\n\n",items.Select(Detail));
        copy.Click+=async (_,_)=>{try{if(win.Clipboard is { } clipboard)await clipboard.SetTextAsync(FullReport());}catch{}};
        export.Click+=async (_,_)=>{try{var file=await win.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions{Title=T("Экспорт диагностики","Експорт діагностики","Export diagnostics"),SuggestedFileName="KPC-decoder-diagnostics.txt",DefaultExtension="txt",FileTypeChoices=[new FilePickerFileType("Text (*.txt)"){Patterns=["*.txt"]}]});if(file is null)return;await using var stream=await file.OpenWriteAsync();if(stream.CanSeek)stream.SetLength(0);byte[] bytes=System.Text.Encoding.UTF8.GetBytes(FullReport());await stream.WriteAsync(bytes);await stream.FlushAsync();}catch{}};
        close.Click+=(_,_)=>win.Close();await win.ShowDialog(owner);return selected;
    }
    internal static async Task<bool> EditPolicy(Window owner)
    {
        var policy=Setup.CurrentPolicy;
        var win=CreateWindow(owner,T("Критерии стабильности","Критерії стабільності","Stability criteria"),590,510,440,350);
        var screen=owner.Screens.ScreenFromWindow(owner)??owner.Screens.Primary;
        win.MaxHeight=screen is null?win.Height:Math.Max(win.MinHeight,DialogScreenPolicy.ClientLimit(screen.WorkingArea,screen.Scaling,new Size(24,64)).Height);
        win.Height=double.NaN;win.SizeToContent=SizeToContent.Height;
        var root=new DockPanel{Margin=new Thickness(12),LastChildFill=true};win.Content=root;
        var footer=new WrapPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,ItemSpacing=6,LineSpacing=6,Margin=new Thickness(0,8,0,0)};DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        var reset=PrintDialogButtons.Create(T("По умолчанию","За замовчуванням","Defaults"),ActionIconVectors.Create(Icon.ArrowSync));
        var save=PrintDialogButtons.Create(T("Сохранить","Зберегти","Save"),ActionIconVectors.Create(Icon.Checkmark));
        var cancel=PrintDialogButtons.Create(T("Отмена","Скасувати","Cancel"),ActionIconVectors.Create(Icon.Dismiss));
        foreach(var b in new[]{reset,save,cancel})footer.Children.Add(b);
        var body=new StackPanel{Spacing=6};root.Children.Add(Scroll(body));
        body.Children.Add(Text(T("Локальные критерии для всех камер. Ошибки декодирования и неверный тракт не считаются стабильными при любых порогах.","Локальні критерії для всіх камер. Помилки декодування та хибний тракт не вважаються стабільними за будь-яких порогів.","Local criteria for all cameras. Decode errors and wrong readback cannot be classified as stable.")));
        CompactIntegerField Field(string label,int min,int max,int value)
        {
            var g=new Grid{ColumnDefinitions=new ColumnDefinitions("*,86"),ColumnSpacing=8};g.Children.Add(Text(label));
            var n=new CompactIntegerField(label,min,max,value,T("Увеличить","Збільшити","Increase"),T("Уменьшить","Зменшити","Decrease"));
            Grid.SetColumn(n,1);g.Children.Add(n);body.Children.Add(g);return n;
        }
        var fps=Field(T("Минимальная доля целевого FPS, %","Мінімальна частка цільового FPS, %","Minimum target FPS, %"),50,100,policy.FpsPercent);
        var cadence=Field(T("Допуск частоты источника, % (мин. 0,6 FPS)","Допуск частоти джерела, % (мін. 0,6 FPS)","Source cadence tolerance, % (min. 0.6 FPS)"),1,25,policy.CadencePercent);
        var lag=Field(T("Макс. отставание, мс","Макс. відставання, мс","Max relative lag, ms"),50,2000,policy.MaxLagMs);
        var gap=Field(T("Макс. пауза, мс","Макс. пауза, мс","Max gap, ms"),50,2000,policy.MaxGapMs);
        var gapFrames=Field(T("Пауза: минимум интервалов кадров","Пауза: мінімум інтервалів кадрів","Gap: minimum frame intervals"),1,12,policy.GapFrames);
        var lost=Field(T("Допустимые пропуски пакетов за тест","Допустимі пропуски пакетів за тест","Allowed packet drops per test"),0,100,policy.MaxLost);
        var recoveries=Field(T("Допустимые восстановления за тест","Допустимі відновлення за тест","Allowed recoveries per test"),0,10,policy.MaxRecoveries);
        var qr=Field(T("Мин. поисков QR/с (0 — не учитывать)","Мін. пошуків QR/с (0 — не враховувати)","Min QR searches/s (0 = ignore)"),0,120,policy.MinQr);
        var cpu=Field(T("Макс. CPU, %","Макс. CPU, %","Max CPU, %"),1,100,policy.MaxCpu);
        var quick=new CheckBox{Content=T("Ускоренный первичный замер; полный тест финалистов","Прискорений первинний замір; повний тест фіналістів","Short screening; full finalist verification"),IsChecked=policy.Quick};body.Children.Add(quick);
        var feedback=Text();feedback.IsVisible=false;body.Children.Add(feedback);bool changed=false;
        reset.Click+=(_,_)=>{var p=new Setup.Policy();fps.Value=p.FpsPercent;cadence.Value=p.CadencePercent;lag.Value=p.MaxLagMs;gap.Value=p.MaxGapMs;gapFrames.Value=p.GapFrames;lost.Value=p.MaxLost;recoveries.Value=p.MaxRecoveries;qr.Value=p.MinQr;cpu.Value=p.MaxCpu;quick.IsChecked=p.Quick;feedback.IsVisible=false;};
        save.Click+=(_,_)=>
        {
            if(new[]{fps,cadence,lag,gap,gapFrames,lost,recoveries,qr,cpu}.FirstOrDefault(n=>n.Value is null) is { } invalid)
            {
                feedback.Text=T("Введите целые числа в допустимых пределах.","Введіть цілі числа в допустимих межах.","Enter integers within the allowed ranges.");feedback.IsVisible=true;invalid.FocusEditor();return;
            }
            var p=new Setup.Policy(fps.Value!.Value,cadence.Value!.Value,lag.Value!.Value,gap.Value!.Value,lost.Value!.Value,recoveries.Value!.Value,qr.Value!.Value,cpu.Value!.Value,quick.IsChecked==true,gapFrames.Value!.Value);
            try{Setup.SavePolicy(p);changed=true;win.Close();}catch{feedback.Text=T("Не удалось сохранить критерии","Не вдалося зберегти критерії","Could not save criteria");feedback.IsVisible=true;}
        };
        cancel.Click+=(_,_)=>win.Close();await win.ShowDialog(owner);return changed;
    }
    internal enum CaptureState { Unavailable,Stopped,Connecting,Receiving,Frozen,Retrying,Failed }
    internal static async Task Show(Window owner,string profile,int cap,Func<Setup.Session?> currentSession,Func<CaptureState> captureState,Func<Window,Task> startCapture,Func<Task> stopCapture,string protocol,bool nativeVideo,Func<NetworkCameraSample?> sample)
    {
        var live=currentSession();
        var inventory=await Task.Run(()=>{Setup.RemoveRetiredArtifacts();return Setup.Inventory();});
        string key=live?.StoreKey??await Task.Run(()=>Setup.Key(profile,cap));
        var saved=Setup.Saved(key);Setup.Report? offline=saved.FirstOrDefault();
        var archiveState=Setup.Archive();Setup.Report[] archiveReports=[];
        Setup.Report? historical=null;
        var win=CreateWindow(owner,T("Настройка декодирования","Налаштування декодування","Decoder setup"),860,590,580,240);
        // Fit the actual content instead of reserving the old results-table space.
        // Bound the auto-sized viewport so the body remains scrollable on small screens.
        var setupScreen=owner.Screens.ScreenFromWindow(owner)??owner.Screens.Primary;
        if(setupScreen is not null)
            win.MaxHeight=Math.Max(win.MinHeight,DialogScreenPolicy.ClientLimit(setupScreen.WorkingArea,setupScreen.Scaling,new Size(24,64)).Height);
        else win.MaxHeight=win.Height;
        win.Height=double.NaN;
        win.SizeToContent=SizeToContent.Height;
        var root=new DockPanel{Margin=new Thickness(12),LastChildFill=true};win.Content=root;
        var footer=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        Button Action(string label,Icon icon){var b=PrintDialogButtons.Create(label,ActionIconVectors.Create(icon));b.Margin=new Thickness(3,3,0,0);footer.Children.Add(b);return b;}
        var reset=Action(T("Сбросить","Скинути","Reset"),Icon.ArrowSync);var optimize=Action(T("Оптимизировать","Оптимізувати","Optimize"),Icon.Wrench);
        var remaining=Action(T("Проверить оставшиеся","Перевірити решту","Test remaining"),Icon.Search);
        var cancel=Action(T("Отменить тест","Скасувати тест","Cancel test"),Icon.DismissCircle);var apply=Action(T("Применить","Застосувати","Apply"),Icon.Checkmark);var close=Action(T("Закрыть","Закрити","Close"),Icon.Dismiss);
        var progress=new StackPanel{Spacing=3,Margin=new Thickness(0,3,0,3)};DockPanel.SetDock(progress,Dock.Bottom);root.Children.Add(progress);
        var status=Text();status.IsVisible=false;progress.Children.Add(status);
        var bars=new StackPanel{Spacing=3,IsVisible=false};progress.Children.Add(bars);
        progress.IsVisible=false;
        void UpdateProgressVisibility()
        {
            status.IsVisible=!string.IsNullOrWhiteSpace(status.Text);
            progress.IsVisible=status.IsVisible||bars.IsVisible;
        }
        status.PropertyChanged+=(_,e)=>{if(e.Property==TextBlock.TextProperty)UpdateProgressVisibility();};
        bars.PropertyChanged+=(_,e)=>{if(e.Property==Visual.IsVisibleProperty)UpdateProgressVisibility();};
        (ProgressBar,TextBlock) Bar(string label)
        {
            var g=new Grid{ColumnDefinitions=new ColumnDefinitions("110,*,132"),ColumnSpacing=7,Height=20};g.Children.Add(Text(label));
            var b=new ProgressBar{Minimum=0,Maximum=100,Height=8,MinHeight=0,VerticalAlignment=VerticalAlignment.Center};
            if(VideoDiagnosticsUi.Brush(owner,"KpAccentBrush") is { } brush)b.Foreground=brush;
            Grid.SetColumn(b,1);g.Children.Add(b);var percent=Text("0%");percent.HorizontalAlignment=HorizontalAlignment.Right;Grid.SetColumn(percent,2);g.Children.Add(percent);bars.Children.Add(g);return (b,percent);
        }
        var current=Bar(T("Текущий тест","Поточний тест","Current test"));var overall=Bar(T("Все тесты","Усі тести","All tests"));
        static void SetBar((ProgressBar Bar,TextBlock Text) line,double p,double? seconds)
        {
            p=Math.Clamp(p,0,1);line.Bar.Value=p*100;
            var time=seconds is double s&&double.IsFinite(s)?TimeSpan.FromSeconds(Math.Clamp(Math.Ceiling(s),0,86400)):TimeSpan.Zero;
            line.Text.Text=$"{p:P0} · "+(seconds.HasValue?$"≈{(int)time.TotalMinutes:00}:{time.Seconds:00}":"—");
        }
        // Capture controls and the footer remain visible if the content reaches
        // the screen-height limit and the settings body needs scrolling.
        var source=Text();source.FontWeight=FontWeight.SemiBold;var active=Text();var captureStatus=Text();
        var captureError=Text();captureError.IsVisible=false;
        var header=new StackPanel{Spacing=3};var headerRow=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto"),ColumnSpacing=8};
        var info=new StackPanel{Spacing=3};info.Children.Add(source);info.Children.Add(captureStatus);headerRow.Children.Add(info);
        var captureActions=new StackPanel{Orientation=Orientation.Horizontal,Spacing=5,VerticalAlignment=VerticalAlignment.Center};
        var capture=PrintDialogButtons.Create(T("Запустить","Запустити","Start"),ActionIconVectors.Create(Icon.Camera));
        var restart=PrintDialogButtons.Create(T("Перезапустить","Перезапустити","Restart"),ActionIconVectors.Create(Icon.ArrowRotateClockwise));
        captureActions.Children.Add(capture);captureActions.Children.Add(restart);Grid.SetColumn(captureActions,1);headerRow.Children.Add(captureActions);
        header.Children.Add(headerRow);header.Children.Add(active);header.Children.Add(captureError);
        var headerCard=Card(header);headerCard.Margin=new Thickness(0,0,0,7);DockPanel.SetDock(headerCard,Dock.Top);root.Children.Add(headerCard);
        var body=new StackPanel{Spacing=7,Margin=new Thickness(0,0,0,7)};root.Children.Add(Scroll(body));
        var streamPicker=new ComboBox{HorizontalAlignment=HorizontalAlignment.Stretch};VideoDiagnosticsUi.Combo(owner,streamPicker);body.Children.Add(streamPicker);
        var historyWarning=Text();historyWarning.Foreground=new SolidColorBrush(Color.Parse("#C58A24"));body.Children.Add(historyWarning);
        var confirmRestore=new CheckBox{Content=T("Подтверждаю, что отчёт относится к этой камере и оборудованию","Підтверджую, що звіт належить цій камері й обладнанню","I confirm this report belongs to this camera and hardware"),IsVisible=false};body.Children.Add(confirmRestore);
        var restore=PrintDialogButtons.Create(T("Привязать отчёт к камере","Прив’язати звіт до камери","Link report to camera"),ActionIconVectors.Create(Icon.Checkmark));restore.IsVisible=false;body.Children.Add(restore);
        var selection=new StackPanel{Spacing=6};
        var primary=new Button{HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch};var reserve=new Button{HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch};
        void Field(string label,Control c){selection.Children.Add(Text(label));selection.Children.Add(c);}
        Field(T("Аппаратный декодер","Апаратний декодер","Hardware decoder"),primary);
        Field(T("Программный декодер","Програмний декодер","Software decoder"),reserve);
        var prefer=new CheckBox{Content=T("Предпочитать аппаратное декодирование","Надавати перевагу апаратному декодуванню","Prefer hardware decoding"),IsChecked=true};selection.Children.Add(prefer);
        var recommend=PrintDialogButtons.Create(T("Выбрать рекомендуемые","Обрати рекомендовані","Use recommended"),ActionIconVectors.Create(Icon.Star));selection.Children.Add(recommend);
        var impact=Text();impact.FontSize=12;selection.Children.Add(impact);body.Children.Add(Card(selection));
        var technical=PrintDialogButtons.Create(T("Диагностика недоступных и непроверенных","Діагностика недоступних і неперевірених","Unavailable and untested diagnostics"),ActionIconVectors.Create(Icon.Pulse));
        var measurements=PrintDialogButtons.Create(T("Все измерения","Усі вимірювання","All measurements"),ActionIconVectors.Create(Icon.Pulse));
        var criteria=PrintDialogButtons.Create(T("Критерии стабильности…","Критерії стабільності…","Stability criteria…"),ActionIconVectors.Create(Icon.Settings));
        var tools=new WrapPanel{Orientation=Orientation.Horizontal};technical.Margin=new Thickness(0,0,6,4);measurements.Margin=new Thickness(0,0,6,4);criteria.Margin=new Thickness(0,0,0,4);tools.Children.Add(technical);tools.Children.Add(measurements);tools.Children.Add(criteria);body.Children.Add(tools);
        Setup.Result[] rows=[];Setup.Source? selectedSource=null;Setup.Configuration? chosenPrimary=null,chosenReserve=null;Setup.Snapshot? snapshot=null;
        // UI slots are always GPU and CPU, independently of the runtime priority.
        Setup.Configuration[] configs=[];bool rebuilding=false,choosing=false,changingCapture=false,jpegMode=!nativeVideo;string last="",lastProposal="";
        bool manualGpu=false,manualCpu=false,manualPrefer=false,settingPrefer=false;
        Setup.Source? selectionSource=null;string selectionKey="";
        prefer.IsCheckedChanged+=(_,_)=>{if(!settingPrefer)manualPrefer=true;};
        Setup.Snapshot? retained=Setup.LatestDraft(key,inventory),actual=null;
        CaptureState? previousCaptureState=null;bool? previousChanging=null;
        bool IsCapturing(CaptureState state)=>state is CaptureState.Connecting or CaptureState.Receiving or CaptureState.Frozen or CaptureState.Retrying;
        bool Ready()=>captureState()==CaptureState.Receiving;
        // Archived reports are read-only until explicitly linked. Never apply a
        // report from an unmatched source or use it as current test evidence.
        bool CanEdit()=>archiveState.Error.Length==0&&historical is null&&!changingCapture&&!choosing&&captureState()!=CaptureState.Unavailable&&
            selectedSource is {Valid:true};
        bool CanRestore()=>historical is { } report&&!changingCapture&&!choosing&&actual?.Running!=true&&archiveState.Error.Length==0&&
            (live is null&&captureState()==CaptureState.Stopped||actual?.Source is {Valid:true})&&
            !saved.Any(r=>r.Source.Matches(report.Source))&&Setup.CanRestore(report,key,cap,inventory,actual?.Source);
        void RefreshCapture()
        {
            var state=captureState();bool capturing=IsCapturing(state);
            if(previousCaptureState!=state||previousChanging!=changingCapture)
            {
                previousCaptureState=state;previousChanging=changingCapture;
                string label=capturing?T("Остановить","Зупинити","Stop"):T("Запустить","Запустити","Start");
                var content=new StackPanel{Orientation=Orientation.Horizontal,Spacing=5};content.Children.Add(ActionIconVectors.Create(capturing?Icon.Stop:Icon.Camera));content.Children.Add(Text(label));capture.Content=content;
                Avalonia.Automation.AutomationProperties.SetName(capture,label);
            }
            capture.IsEnabled=!changingCapture&&!choosing&&state!=CaptureState.Unavailable;
            restart.IsEnabled=!changingCapture&&!choosing&&(capturing||state==CaptureState.Failed);
            captureStatus.Text=changingCapture?T("Запуск / остановка потока…","Запуск / зупинка потоку…","Starting / stopping stream…"):state switch
            {
                CaptureState.Receiving=>T("Поток активен","Потік активний","Stream active"),
                CaptureState.Connecting=>T("Подключение…","Підключення…","Connecting…"),
                CaptureState.Retrying=>T("Переподключение…","Перепідключення…","Reconnecting…"),
                CaptureState.Frozen=>T("Предпросмотр заморожен","Попередній перегляд заморожено","Preview frozen"),
                CaptureState.Failed=>T("Поток завершился с ошибкой","Потік завершився з помилкою","Stream ended with an error"),
                CaptureState.Unavailable=>T("Камера недоступна","Камера недоступна","Camera unavailable"),
                _=>T("Камера остановлена","Камеру зупинено","Camera stopped")
            };
        }
        string LabelOf(Setup.Configuration? c)=>Label(inventory,c);
        Setup.Result? ResultFor(Setup.Configuration c)=>rows.FirstOrDefault(r=>r.Config==c);
        bool CanRunTest()=>historical is null&&!jpegMode&&!changingCapture&&!choosing&&Ready()&&live is not null&&ReferenceEquals(live,currentSession())&&actual is {Running:false,Source:{Valid:true},Active:not null};
        void BeginTests(Setup.Configuration? only=null,bool rest=false)
        {
            if(!CanRunTest())return;
            if(live!.Begin(only,rest)){last="";Refresh();}
            else status.Text=T("Дождитесь стабильного потока","Дочекайтеся стабільного потоку","Wait for a stable stream");
        }
        bool CanAssign(Setup.Configuration? c)=>c is not null&&Assignable(c,rows,inventory);
        void UpdateApply()
        {
            bool completed=CanEdit()&&!jpegMode;
            var working=rows.Where(r=>CanAssign(r.Config)).ToArray();
            int gpuCount=working.Count(r=>r.Config.Cpu is null),cpuCount=working.Length-gpuCount;
            primary.IsEnabled=completed&&gpuCount>0;reserve.IsEnabled=completed&&cpuCount>0;
            prefer.IsEnabled=completed&&chosenPrimary is not null&&chosenReserve is not null;
            recommend.IsEnabled=completed&&working.Length>0;
            technical.IsEnabled=!jpegMode&&!choosing;technical.IsVisible=!jpegMode;
            criteria.IsEnabled=!choosing&&!changingCapture&&actual?.Running!=true;criteria.IsVisible=!jpegMode;
            apply.IsEnabled=completed&&selectedSource is {Valid:true}&&(chosenPrimary is not null||chosenReserve is not null)&&
                (chosenPrimary is null||CanAssign(chosenPrimary)&&chosenPrimary.Cpu is null)&&(chosenReserve is null||CanAssign(chosenReserve)&&chosenReserve.Cpu is not null);
            void Caption(Button b,Setup.Configuration? c,bool hardware)
            {
                var r=rows.FirstOrDefault(x=>x.Config==c);var g=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto"),ColumnSpacing=6};
                string label=jpegMode?(hardware?T("Нет альтернатив","Немає альтернатив","No alternatives"):"SkiaSharp · JPEG / MJPEG"):
                    LabelOf(c)+(r is null?"":$" · {r.Preview:F1} FPS · CPU {r.Cpu:F0}% · {ShortResult(r)}")+(c is not null&&snapshot?.Active==c?" · "+T("Активен","Активний","Active"):"");
                g.Children.Add(Text(label));var glyph=ActionIconVectors.Create(Icon.ChevronRight,14);Grid.SetColumn(glyph,1);g.Children.Add(glyph);b.Content=g;ToolTip.SetTip(b,label);
            }
            Caption(primary,chosenPrimary,true);Caption(reserve,chosenReserve,false);
            impact.Text=jpegMode?T("Одиночные JPEG-снимки: SkiaSharp, видеобенчмарк не требуется.","Окремі JPEG-знімки: SkiaSharp, відеобенчмарк не потрібен.","Individual JPEG snapshots: SkiaSharp; no video benchmark needed."):
                T("Рабочих конфигураций: GPU ","Робочих конфігурацій: GPU ","Working configurations: GPU ")+gpuCount+" · CPU "+cpuCount+
                (working.Any(r=>!r.Passed&&(r.Config==chosenPrimary||r.Config==chosenReserve))?"\n"+T("Выбрана ограниченно работоспособная конфигурация.","Обрано обмежено працездатну конфігурацію.","A degraded configuration is selected."):"");
        }
        void Refresh()
        {
            var currentSessionValue=currentSession();
            if(!ReferenceEquals(live,currentSessionValue))
            {
                // Capture shutdown cancels the trial before detaching its session.
                // Keep the resulting completed/partial measurements visible until
                // the new stream identifies itself and restores its own draft.
                if(live?.ReadState() is {Source:{Valid:true}} previous)retained=previous with {Active=null,Running=false,Testing=null};
                live=currentSessionValue;last="";
                if(live is not null&&live.StoreKey!=key){key=live.StoreKey;retained=Setup.LatestDraft(key,inventory);RefillSaved();}
            }
            live?.Tick();actual=live?.ReadState();
            bool online=live is not null&&Ready();bool running=actual?.Running==true;
            bool currentKnown=actual?.Source is {Valid:true};
            snapshot=currentKnown||running?actual:retained;
            var frame=sample();
            jpegMode=!nativeVideo||!currentKnown&&frame is not null&&frame.Format=="JPEG";
            selectedSource=jpegMode?null:snapshot?.Source??offline?.Source??actual?.Source;
            rows=jpegMode?[]:snapshot is not null?snapshot.Results:offline?.Results??[];
            var previousHistory=historical;
            historical=null;
            if(!jpegMode&&!running)
            {
                int index=streamPicker.SelectedIndex-2;
                if(index>=0&&index<archiveReports.Length)
                {
                    var picked=archiveReports[index];
                    if(live is null&&captureState()==CaptureState.Stopped&&picked.Key==key&&saved.FirstOrDefault(r=>r.Date==picked.Date&&r.Source==picked.Source) is { } applicable)
                    {offline=applicable;snapshot=null;selectedSource=applicable.Source;rows=applicable.Results;}
                    else historical=picked;
                }
                else if(streamPicker.SelectedIndex==0&&rows.Length==0)
                    historical=archiveReports.FirstOrDefault(r=>actual?.Source is {Valid:true} s&&r.Source.Matches(s))??archiveReports.FirstOrDefault();
            }
            if(historical is { } report)
            {
                selectedSource=report.Source;rows=Setup.ReadableRows(report);
            }
            else if(!running&&selectedSource is {Valid:true} gradedSource)rows=Setup.Regrade(rows,gradedSource,Setup.CurrentPolicy);
            if(!ReferenceEquals(previousHistory,historical)){confirmRestore.IsChecked=false;last=lastProposal="";}
            if(selectionKey!=key||selectionSource is null||selectedSource is null||!selectionSource.Matches(selectedSource))
            {selectionKey=key;selectionSource=selectedSource;manualGpu=manualCpu=manualPrefer=false;lastProposal="";}
            var proposedPrimary=historical is not null?historical.Primary:jpegMode?null:snapshot is not null?snapshot.Primary:offline?.Primary;var proposedReserve=historical is not null?historical.Reserve:jpegMode?null:snapshot is not null?snapshot.Reserve:offline?.Reserve;
            var revisions=rows.Where(Measured).Select(r=>r.MeasurementRevision).Where(r=>r!=Setup.CurrentMeasurementRevision).Distinct().Order().ToArray();
            var warnings=new List<string>();
            if(archiveState.Error.Length>0)warnings.Add(T("Не удалось прочитать файл оптимизации. Запись заблокирована.","Не вдалося прочитати файл оптимізації. Запис заблоковано.","Could not read optimization store. Writes are blocked.")+" ("+archiveState.Error+")");
            if(historical is not null)warnings.Add(T("Сохранённый отчёт · только просмотр. Не используется для текущего потока.","Збережений звіт · лише перегляд. Не використовується для поточного потоку.","Saved report · read only. Not used for the current stream."));
            if(historical is not null&&!historical.Valid)warnings.Add(T("В отчёте есть несовместимые конфигурации; назначение заблокировано.","У звіті є несумісні конфігурації; призначення заблоковано.","Report contains incompatible configurations; assignment is blocked."));
            if(revisions.Length>0)warnings.Add(T("Прежние измерения: ревизия ","Попередні вимірювання: ревізія ","Prior measurements: revision ")+string.Join(", ",revisions)+" → "+Setup.CurrentMeasurementRevision+". "+T("Рекомендуется повторная проверка. Значения сохранены.","Рекомендовано повторну перевірку. Значення збережено.","Retesting recommended. Values retained."));
            historyWarning.Text=string.Join("\n",warnings);historyWarning.IsVisible=warnings.Count>0;
            confirmRestore.IsVisible=restore.IsVisible=CanRestore();restore.IsEnabled=CanRestore()&&confirmRestore.IsChecked==true;
            measurements.IsEnabled=rows.Length>0&&!choosing;measurements.IsVisible=!jpegMode;
            RefreshCapture();
            source.Text=protocol+" · "+(jpegMode?(frame is null?"JPEG / MJPEG":$"{frame.Format} · {frame.Width} × {frame.Height}"+(frame.Fps is double fps?$" · {fps:F1} FPS":"")+(cap>0?$" · cap {cap} FPS":"")):
                Source(selectedSource)+(!currentKnown&&selectedSource is {Valid:true}?" · "+T("предыдущий формат","попередній формат","previous format"):""));
            active.Text=jpegMode&&frame is not null?T("Сейчас используется: ","Зараз використовується: ","Currently active: ")+"SkiaSharp":
                online&&actual?.Active is { } activeConfig?T("Сейчас используется: ","Зараз використовується: ","Currently active: ")+LabelOf(activeConfig)+(actual?.OnReserve==true?" · "+T("Резерв","Резерв","Reserve"):""):
                IsCapturing(captureState())?T("Ожидание видеопотока…","Очікування відеопотоку…","Waiting for stream…"):T("Для нового анализа запустите поток.","Для нового аналізу запустіть потік.","Start the stream to optimize.");
            streamPicker.IsVisible=!jpegMode&&archiveReports.Length>0&&!changingCapture&&!running;
            optimize.IsEnabled=CanRunTest();optimize.IsVisible=!jpegMode;
            bool unfinished=!jpegMode&&selectedSource is {Valid:true}&&Setup.Configurations(inventory,selectedSource).Any(c=>Setup.CanTest(c)&&Setup.NeedsMeasurement(ResultFor(c)));
            remaining.IsVisible=unfinished;remaining.IsEnabled=unfinished&&CanRunTest();
            cancel.IsVisible=running;cancel.IsEnabled=running&&!changingCapture;reset.IsEnabled=!running&&CanEdit()&&(proposedPrimary is not null||rows.Length>0);close.IsEnabled=!changingCapture;
            bars.IsVisible=running;SetBar(current,snapshot?.Progress??0,snapshot?.CurrentRemainingSeconds);SetBar(overall,snapshot is {Total:>0} s?(s.Completed+s.Progress)/s.Total:0,snapshot?.TotalRemainingSeconds);
            string stage=snapshot?.Stage switch{"key"=>T("Ожидание ключевого кадра","Очікування ключового кадру","Waiting for keyframe"),"probe"=>T("Проверка совместимости","Перевірка сумісності","Compatibility check"),"warmup"=>T("Прогрев","Прогрів","Warm-up"),"measure"=>T("Измерение","Вимірювання","Measuring"),"confirm"=>T("Контрольная проверка","Контрольна перевірка","Confirming"),"recovery"=>T("Восстановление очереди, измерение продолжается","Відновлення черги, вимірювання триває","Queue recovery, measurement continues"),"reconnect"=>T("Переподключение, повтор текущего теста","Перепідключення, повтор поточного тесту","Reconnecting, retrying current test"),_=>""};
            status.Text=running?$"{Math.Min(snapshot!.Completed+1,snapshot.Total)}/{snapshot.Total} · {LabelOf(snapshot.Testing)} · {stage}"+(snapshot.AssignmentPending?" · "+T("Назначение отложено","Призначення відкладено","Assignment queued"):""):snapshot?.Error switch
            {
                "selection-invalid"=>T("Выбранный декодер не прошёл повторный тест. Назначения не изменены.","Обраний декодер не пройшов повторний тест. Призначення не змінено.","Selected decoder failed its retest. Assignments unchanged."),
                "selection-save"=>T("Не удалось сохранить назначения","Не вдалося зберегти призначення","Could not save assignments"),
                "no-pass"=>T("Нет стабильных конфигураций. Рабочие с ограничениями можно назначить вручную.","Немає стабільних конфігурацій. Робочі з обмеженнями можна призначити вручну.","No stable configurations. Degraded working paths can be selected manually."),
                "canceled"=>T("Проверка остановлена. Рекомендации по завершённым тестам доступны для применения.","Перевірку зупинено. Рекомендації за завершеними тестами доступні для застосування.","Test stopped. Recommendations based on completed tests can be applied."),
                "reserve"=>T("Активирован резерв","Активовано резерв","Reserve activated"),
                "no-stream" or "interrupted"=>T("Поток прерван. Рекомендации рассчитаны по завершённым тестам; можно применить их или продолжить проверку после восстановления.","Потік перервано. Рекомендації розраховано за завершеними тестами; їх можна застосувати або продовжити перевірку після відновлення.","Stream interrupted. Recommendations use completed tests; apply them or continue testing after recovery."),
                "source-changed"=>T("Изменился формат потока. Нужна новая проверка.","Змінився формат потоку. Потрібна нова перевірка.","Stream format changed. Run a new test."),
                _=>unfinished&&proposedPrimary is not null?T("Рекомендации по завершённым испытаниям. Можно применить пару или проверить оставшиеся конфигурации.","Рекомендації за завершеними випробуваннями. Можна застосувати пару або перевірити решту конфігурацій.","Recommendations from completed trials. Apply the pair or test remaining configurations."):
                    snapshot?.Stage=="done"?T("Проверка завершена. Проверьте предложенную пару и примените.","Перевірку завершено. Перевірте запропоновану пару та застосуйте.","Test complete. Review the proposed pair and apply."):""
            };
            string proposal=string.Join("|",rows.Select(r=>r.ToString()))+"/"+proposedPrimary+"/"+proposedReserve+"/"+selectedSource+"/"+running+"/"+jpegMode;
            if(proposal!=lastProposal)
            {
                lastProposal=proposal;
                var pair=new[]{proposedPrimary,proposedReserve};var available=rows.Where(r=>CanAssign(r.Config)).ToArray();
                Setup.Configuration? Pick(bool hardware)=>pair.FirstOrDefault(c=>c is not null&&(c.Cpu is null)==hardware&&CanAssign(c))??Setup.BestWorking(available,hardware);
                if(!manualGpu||!CanAssign(chosenPrimary)){chosenPrimary=Pick(true);manualGpu=false;}
                if(!manualCpu||!CanAssign(chosenReserve)){chosenReserve=Pick(false);manualCpu=false;}
                if(!manualPrefer&&proposedPrimary is not null){settingPrefer=true;prefer.IsChecked=proposedPrimary.Cpu is null;settingPrefer=false;}
            }
            string stamp=proposal+"/"+snapshot?.Active+"/"+snapshot?.Testing+"/"+snapshot?.Stage+"/"+CanRunTest()+"/"+CanEdit();
            if(stamp!=last)
            {
                last=stamp;configs=jpegMode?[]:AllConfigurations(inventory,rows,snapshot?.Active,snapshot?.Testing,selectedSource);UpdateApply();
            }
            else if(choosing)apply.IsEnabled=false;
        }
        async Task ChooseRole(bool hardware)
        {
            if(!CanEdit()||jpegMode)return;bool canTest=CanRunTest();choosing=true;UpdateApply();RefreshCapture();Setup.Configuration? retry=null;
            try
            {
                var pickedSource=selectedSource;string pickedKey=key;
                var picked=await Choose(win,inventory,rows,hardware?chosenPrimary:chosenReserve,hardware,canTest);
                if(picked.Retry)retry=picked.Config;
                if(picked.Accepted&&pickedKey==key&&pickedSource is not null&&selectedSource is not null&&pickedSource.Matches(selectedSource)&&CanAssign(picked.Config))
                {if(hardware){chosenPrimary=picked.Config;manualGpu=true;}else{chosenReserve=picked.Config;manualCpu=true;}}
            }
            finally{choosing=false;last="";Refresh();}
            if(retry is not null)BeginTests(retry);
        }
        void RefillSaved()
        {
            saved=Setup.Saved(key);offline=saved.FirstOrDefault();archiveState=Setup.Archive();
            archiveReports=archiveState.Reports.Where(Setup.ReadableReport).OrderByDescending(r=>r.Key==key).ThenByDescending(r=>r.Date).ToArray();
            rebuilding=true;
            streamPicker.ItemsSource=new[]{T("Автоматически","Автоматично","Automatic"),T("Текущий поток / новые измерения","Поточний потік / нові вимірювання","Current stream / new measurements")}
                .Concat(archiveReports.Select(r=>Source(r.Source)+" · "+r.Date.ToLocalTime().ToString("g")+" · "+(r.Key==key?T("текущий профиль","поточний профіль","current profile"):T("другой ключ","інший ключ","different key"))+" · "+r.Key[..12])).ToArray();
            streamPicker.SelectedIndex=0;rebuilding=false;historical=null;confirmRestore.IsChecked=false;last=lastProposal="";
        }
        streamPicker.SelectionChanged+=(_,_)=>{if(rebuilding)return;offline=saved.FirstOrDefault();confirmRestore.IsChecked=false;last=lastProposal="";Refresh();};
        confirmRestore.IsCheckedChanged+=(_,_)=>restore.IsEnabled=CanRestore()&&confirmRestore.IsChecked==true;
        restore.Click+=(_,_)=>
        {
            if(!CanRestore()||confirmRestore.IsChecked!=true||historical is not { } report)return;
            try
            {
                if(!Setup.RestoreReport(report,key,cap,inventory,actual?.Source))throw new InvalidOperationException();
                live?.ReloadSavedSelection();retained=null;RefillSaved();Refresh();
            }
            catch{status.Text=T("Не удалось привязать отчёт. Исходные измерения не изменены.","Не вдалося прив’язати звіт. Початкові вимірювання не змінено.","Could not link report. Original measurements unchanged.");}
        };
        measurements.Click+=async (_,_)=>
        {
            if(choosing||rows.Length==0)return;choosing=true;UpdateApply();RefreshCapture();
            try{await Diagnose(win,inventory,configs,rows,false,true);}
            finally{choosing=false;last="";Refresh();}
        };
        async Task ChangeCapture(bool again)
        {
            var state=captureState();if(changingCapture||choosing||state==CaptureState.Unavailable)return;
            if(again&&!IsCapturing(state)&&state!=CaptureState.Failed)return;
            changingCapture=true;captureError.IsVisible=false;Refresh();
            try
            {
                // Stop before restarting (and wait for the old transport worker).
                // Cancellation preserves the completed measurements in the draft cache.
                if(IsCapturing(state)||state==CaptureState.Failed)
                {
                    currentSession()?.Cancel();Refresh();
                    await stopCapture();Refresh();
                }
                if(again||!IsCapturing(state))
                {
                    if(captureState()==CaptureState.Stopped)await startCapture(win);
                    if(captureState() is CaptureState.Stopped or CaptureState.Failed)
                    {captureError.Text=T("Не удалось запустить поток. Проверьте настройки камеры.","Не вдалося запустити потік. Перевірте налаштування камери.","Could not start stream. Check camera settings.");captureError.IsVisible=true;}
                }
            }
            catch(Exception){captureError.Text=T("Не удалось изменить состояние камеры.","Не вдалося змінити стан камери.","Could not change camera state.");captureError.IsVisible=true;}
            finally{changingCapture=false;last="";Refresh();}
        }
        capture.Click+=async (_,_)=>await ChangeCapture(false);restart.Click+=async (_,_)=>await ChangeCapture(true);
        win.Closing+=(_,e)=>{if(changingCapture)e.Cancel=true;};
        primary.Click+=async (_,_)=>await ChooseRole(true);reserve.Click+=async (_,_)=>await ChooseRole(false);
        recommend.Click+=(_,_)=>{var available=rows.Where(r=>CanAssign(r.Config)).ToArray();chosenPrimary=Setup.BestWorking(available,true);chosenReserve=Setup.BestWorking(available,false);manualGpu=manualCpu=false;UpdateApply();};
        criteria.Click+=async (_,_)=>
        {
            if(actual?.Running==true||choosing||changingCapture)return;
            choosing=true;UpdateApply();RefreshCapture();
            try{if(await EditPolicy(win)){last=lastProposal="";}}
            finally{choosing=false;last="";Refresh();}
        };
        technical.Click+=async (_,_)=>
        {
            if(choosing||jpegMode)return;bool canTest=CanRunTest();choosing=true;UpdateApply();RefreshCapture();Setup.Configuration? retry=null;
            try{retry=await Diagnose(win,inventory,configs,rows,canTest);}
            finally{choosing=false;UpdateApply();RefreshCapture();}
            if(retry is not null)BeginTests(retry);
        };
        optimize.Click+=(_,_)=>BeginTests();remaining.Click+=(_,_)=>BeginTests(rest:true);
        cancel.Click+=(_,_)=>{live?.Cancel();last="";Refresh();};
        reset.Click+=(_,_)=>{if(!CanEdit()||actual?.Running==true||!ReferenceEquals(live,currentSession()))return;try{if(live is not null&&actual?.Source is {Valid:true})live.ResetSelection();else if(selectedSource is {Valid:true} sourceToReset)Setup.Reset(key,sourceToReset);retained=null;manualGpu=manualCpu=manualPrefer=false;RefillSaved();Refresh();}catch{status.Text=T("Не удалось сбросить настройки","Не вдалося скинути налаштування","Could not reset settings");}};
        apply.Click+=(_,_)=>
        {
            var pair=Setup.Order(chosenPrimary,chosenReserve,prefer.IsChecked==true);
            if(jpegMode||!CanEdit()||!ReferenceEquals(live,currentSession())||pair.Primary is not { } main||selectedSource is not {Valid:true} chosen)return;
            try
            {
                if(live is not null&&actual?.Source is {Valid:true})
                {
                    if(!live.Apply(main,pair.Reserve)){status.Text=T("Результаты изменились. Проверьте выбранную пару.","Результати змінилися. Перевірте обрану пару.","Results changed. Check the selected pair.");return;}
                }
                else
                {
                    Setup.Save(key,chosen,rows,main,pair.Reserve);
                    live?.ReloadSavedSelection();
                }
                // During a benchmark queue the assignment; commit it when the test ends.
                if(actual?.Running==true){manualGpu=manualCpu=manualPrefer=true;last="";Refresh();}
                else win.Close();
            }
            catch{status.Text=T("Не удалось сохранить настройки","Не вдалося зберегти налаштування","Could not save settings");}
        };
        close.Click+=(_,_)=>win.Close();var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(250)};timer.Tick+=(_,_)=>Refresh();
        RefillSaved();Refresh();timer.Start();try{await win.ShowDialog(owner);}finally{timer.Stop();currentSession()?.Cancel();}
    }
}
