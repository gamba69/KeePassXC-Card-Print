using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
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
    private static string Source(Setup.Source? s)=>s is {Valid:true}?$"{s.Codec switch{"H264"=>"H.264","H265"=>"HEVC",_=>"HEVC Main10"}} · {s.Width} × {s.Height} · {s.Fps:F1} FPS"+(s.Cap>0?$" → {s.Cap} FPS":""):
        T("Параметры потока ещё не определены","Параметри потоку ще не визначено","Stream parameters not known yet");
    private static string Reason(string reason)=>reason switch
    {
        ""=>T("Стабильно","Стабільно","Stable"),
        "slow"=>T("Медленно","Повільно","Slow"),
        "queue"=>T("Перегрузка очереди","Перевантаження черги","Queue overload"),
        "gap"=>T("Неритмично","Нерівномірно","Uneven"),
        "cadence"=>T("Нестабильный источник","Нестабільне джерело","Unstable source"),
        "readback"=>T("Другой тракт вывода","Інший тракт виводу","Different readback path"),
        "recovery"=>T("Работает с восстановлением","Працює з відновленням","Works with recovery"),
        "interrupted"=>T("Прервано восстановлением (старый замер)","Перервано відновленням (старий замір)","Interrupted by recovery (old result)"),
        "partial"=>T("Неполный замер","Неповний замір","Partial measurement"),
        "no-output"=>T("Нет кадров / остановка выдачи","Немає кадрів / зупинка видачі","No pictures / output stalled"),
        "no-key"=>T("Не получен ключевой кадр","Не отримано ключовий кадр","No random-access picture"),
        _ when reason.StartsWith("previous-",StringComparison.Ordinal)=>T("Не подтверждено; предыдущий замер","Не підтверджено; попередній замір","Not confirmed; previous measurement"),
        _=>T("Ошибка декодирования","Помилка декодування","Decode error")
    };
    private static string Label(VideoDecoderCandidate[] inventory,Setup.Configuration? c)
    {
        if(c is null)return T("Не назначен","Не призначено","Not assigned");
        var name=inventory.FirstOrDefault(x=>x.Id==c.Id)?.Label??c.Id;
        if(c.Cpu is { } p)return name+" · "+p.ToString()+(p==Setup.Default.Cpu?" · "+T("по умолчанию","типово","default"):"");
        return name+" · "+(c.Readback=="staging"?T("Буфер GPU","Буфер GPU","GPU staging"):T("Передача FFmpeg","Передача FFmpeg","FFmpeg transfer"));
    }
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
    private static Setup.Configuration[] AllConfigurations(VideoDecoderCandidate[] inventory,Setup.Result[] rows,Setup.Configuration? active=null,Setup.Configuration? testing=null)
        =>Setup.Configurations(inventory).Concat(rows.Select(r=>r.Config)).Concat(new[]{active,testing}.OfType<Setup.Configuration>()).Distinct().OrderBy(c=>Array.FindIndex(inventory,x=>x.Id==c.Id)).ToArray();
    // The comparison dialog intentionally includes failed and untested rows too.
    // Only stable, available configurations can be assigned to the saved pair.
    private static async Task<(bool Accepted,Setup.Configuration? Config)> Choose(Window owner,VideoDecoderCandidate[] inventory,Setup.Result[] rows,Setup.Configuration[] configs,Setup.Configuration? selected,Setup.Configuration? excluded,bool reserve)
    {
        var win=CreateWindow(owner,reserve?T("Выбор резервной конфигурации","Вибір резервної конфігурації","Choose reserve configuration"):T("Выбор основной конфигурации","Вибір основної конфігурації","Choose primary configuration"),1000,560);
        var root=new DockPanel{Margin=new Thickness(12),LastChildFill=true};win.Content=root;
        var footer=new StackPanel{Spacing=5};DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        var explanation=Text(T("Доступны все результаты. Назначить можно только устойчивую конфигурацию, отличную от второй в паре.","Доступні всі результати. Призначити можна лише стійку конфігурацію, відмінну від другої в парі.","All results are visible. Only a stable configuration distinct from the other member of the pair can be assigned."));footer.Children.Add(explanation);
        var summary=Text();footer.Children.Add(summary);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};footer.Children.Add(actions);
        var accept=PrintDialogButtons.Create(T("Выбрать","Обрати","Select"),ActionIconVectors.Create(Icon.Checkmark));var cancel=PrintDialogButtons.Create(T("Отмена","Скасувати","Cancel"),ActionIconVectors.Create(Icon.Dismiss));
        foreach(var b in new[]{accept,cancel}){b.Margin=new Thickness(4,3,0,0);actions.Children.Add(b);}
        // Horizontal scrolling measures each row at infinite width. Fixed columns
        // prevent its individual label length from changing the numeric grid.
        var table=new StackPanel{Spacing=0,MinWidth=974,Margin=new Thickness(0,0,12,12)};root.Children.Add(Scroll(table,true));
        const string columns="330,60,60,60,60,70,70,210";
        table.Children.Add(Row(owner,Cells(columns,[T("Конфигурация","Конфігурація","Configuration"),T("Вход","Вхід","Input"),"FPS", "QR/s","CPU %",T("Пропуски","Пропуски","Drops"),T("Сбросы","Скидання","Resets"),T("Оценка","Оцінка","Result")],true,1,6),-1));
        Setup.Configuration? choice=selected;bool accepted=false;var controls=new List<(Setup.Configuration? Config,RadioButton Radio,Border Border)>();
        bool Eligible(Setup.Configuration? c)=>c is null?reserve:c!=excluded&&inventory.Any(x=>x.Id==c.Id)&&Setup.CanTest(c)&&rows.Any(r=>r.Config==c&&r.Passed);
        void RefreshChoice()
        {
            accept.IsEnabled=Eligible(choice);var r=rows.FirstOrDefault(r=>r.Config==choice);
            summary.Text=Label(inventory,choice)+(r is null?"":$" · {r.Preview:F1} FPS · CPU {r.Cpu:F1}% · QR {r.Qr:F1}/s · {Reason(r.Reason)}");
            foreach(var item in controls)
            {
                bool mark=item.Config==choice;item.Border.Background=mark?VideoDiagnosticsUi.Brush(owner,"KpRowMarkedBrush"):null;
                if(!mark)item.Border.ClearValue(Border.BackgroundProperty);
                item.Border.BorderBrush=mark?VideoDiagnosticsUi.Brush(owner,"KpAccentBrush"):null;item.Border.BorderThickness=new Thickness(mark?2:0,0,0,0);
                item.Border.Padding=new Thickness(mark?5:7,4,7,4);
            }
        }
        int line=0;
        foreach(var c in (reserve?new Setup.Configuration?[]{null}.Concat(configs):configs.Cast<Setup.Configuration?>()))
        {
            var r=rows.FirstOrDefault(x=>x.Config==c);var grid=Cells(columns,["",Number(r,r?.Input??0),Number(r,r?.Preview??0),Number(r,r?.Qr??0),Number(r,r?.Cpu??0,"F0"),Number(r,r?.Skipped??0,"F0"),Number(r,r?.Recoveries??0,"F0"),c is null?T("Без резерва","Без резерву","No reserve"):Verdict(c,r)+(c==excluded?" · "+T("Уже назначен","Вже призначено","Already assigned"):"")],false,1,6);
            var radio=new RadioButton{GroupName="DecoderChoice",Content=Text(Label(inventory,c)),IsEnabled=Eligible(c),IsChecked=c==choice,VerticalAlignment=VerticalAlignment.Center};grid.Children.Add(radio);
            var row=Row(owner,grid,line++);table.Children.Add(row);controls.Add((c,radio,row));
            radio.IsCheckedChanged+=(_,_)=>{if(radio.IsChecked==true&&Eligible(c)){choice=c;RefreshChoice();}};
            row.PointerPressed+=(_,e)=>{if(Eligible(c)&&e.GetCurrentPoint(row).Properties.IsLeftButtonPressed)radio.IsChecked=true;};
            if(r is not null)ToolTip.SetTip(row,$"{Reason(r.Reason)} · {r.Seconds:F1} s · {r.QueuePeak} ms · {r.Gap:F0} ms"+(r.Reason.Length>0?"\n"+r.Reason:""));
        }
        if(!Eligible(choice))choice=null;RefreshChoice();
        accept.Click+=(_,_)=>{if(Eligible(choice)){accepted=true;win.Close();}};cancel.Click+=(_,_)=>win.Close();
        await win.ShowDialog(owner);return (accepted,choice);
    }
    internal enum CaptureState { Unavailable,Stopped,Connecting,Receiving,Frozen,Retrying,Failed }
    internal static async Task Show(Window owner,string profile,int cap,Func<Setup.Session?> currentSession,Func<CaptureState> captureState,Func<Window,Task> startCapture,Func<Task> stopCapture)
    {
        var live=currentSession();
        var inventory=await Task.Run(()=>{Setup.RemoveRetiredArtifacts();return VideoDecoderManager.Candidates();});
        string key=live?.StoreKey??await Task.Run(()=>Setup.Key(profile,cap));
        var saved=Setup.Saved(key);Setup.Report? offline=saved.FirstOrDefault();
        var win=CreateWindow(owner,T("Настройка декодирования","Налаштування декодування","Decoder setup"),860,590);
        var root=new DockPanel{Margin=new Thickness(12),LastChildFill=true};win.Content=root;
        var footer=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        Button Action(string label,Icon icon){var b=PrintDialogButtons.Create(label,ActionIconVectors.Create(icon));b.Margin=new Thickness(3,3,0,0);footer.Children.Add(b);return b;}
        var reset=Action(T("Сбросить","Скинути","Reset"),Icon.ArrowSync);var optimize=Action(T("Оптимизировать","Оптимізувати","Optimize"),Icon.Settings);
        var remaining=Action(T("Проверить оставшиеся","Перевірити решту","Test remaining"),Icon.ArrowSync);
        var cancel=Action(T("Отменить тест","Скасувати тест","Cancel test"),Icon.DismissCircle);var apply=Action(T("Применить","Застосувати","Apply"),Icon.Checkmark);var close=Action(T("Закрыть","Закрити","Close"),Icon.Dismiss);
        var progress=new StackPanel{Spacing=3,Margin=new Thickness(0,3,0,3)};DockPanel.SetDock(progress,Dock.Bottom);root.Children.Add(progress);
        var status=Text();progress.Children.Add(status);
        var bars=new StackPanel{Spacing=3};progress.Children.Add(bars);
        (ProgressBar,TextBlock) Bar(string label)
        {
            var g=new Grid{ColumnDefinitions=new ColumnDefinitions("110,*,48"),ColumnSpacing=7,Height=20};g.Children.Add(Text(label));
            var b=new ProgressBar{Minimum=0,Maximum=100,Height=8,MinHeight=0,VerticalAlignment=VerticalAlignment.Center};
            if(VideoDiagnosticsUi.Brush(owner,"KpAccentBrush") is { } brush)b.Foreground=brush;
            Grid.SetColumn(b,1);g.Children.Add(b);var percent=Text("0%");percent.HorizontalAlignment=HorizontalAlignment.Right;Grid.SetColumn(percent,2);g.Children.Add(percent);bars.Children.Add(g);return (b,percent);
        }
        var current=Bar(T("Текущий тест","Поточний тест","Current test"));var overall=Bar(T("Все тесты","Усі тести","All tests"));
        static void SetBar((ProgressBar Bar,TextBlock Text) line,double p){p=Math.Clamp(p,0,1);line.Bar.Value=p*100;line.Text.Text=$"{p:P0}";}
        // A finite details viewport grows with the actual client area, unlike an
        // expander containing a fixed-height text box in an unbounded stack.
        // Capture controls stay visible even when the table is scrolled.
        var source=Text();source.FontWeight=FontWeight.SemiBold;var active=Text();var captureStatus=Text();
        var captureError=Text();captureError.IsVisible=false;
        var header=new StackPanel{Spacing=3};var headerRow=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto"),ColumnSpacing=8};
        var info=new StackPanel{Spacing=3};info.Children.Add(source);info.Children.Add(captureStatus);headerRow.Children.Add(info);
        var captureActions=new StackPanel{Orientation=Orientation.Horizontal,Spacing=5,VerticalAlignment=VerticalAlignment.Center};
        var capture=PrintDialogButtons.Create(T("Запустить","Запустити","Start"),ActionIconVectors.Create(Icon.Camera));
        var restart=PrintDialogButtons.Create(T("Перезапустить","Перезапустити","Restart"),ActionIconVectors.Create(Icon.ArrowSync));
        captureActions.Children.Add(capture);captureActions.Children.Add(restart);Grid.SetColumn(captureActions,1);headerRow.Children.Add(captureActions);
        header.Children.Add(headerRow);header.Children.Add(active);header.Children.Add(captureError);
        var headerCard=Card(header);headerCard.Margin=new Thickness(0,0,0,7);DockPanel.SetDock(headerCard,Dock.Top);root.Children.Add(headerCard);
        var split=new Grid{RowDefinitions=new RowDefinitions("*,Auto,Auto"),RowSpacing=5};root.Children.Add(split);
        var body=new StackPanel{Spacing=7,Margin=new Thickness(0,0,12,0)};split.Children.Add(Scroll(body));
        var streamPicker=new ComboBox{HorizontalAlignment=HorizontalAlignment.Stretch};VideoDiagnosticsUi.Combo(owner,streamPicker);body.Children.Add(streamPicker);
        var table=new StackPanel{Spacing=0};body.Children.Add(Card(table,new Thickness(0)));
        var selection=new StackPanel{Spacing=5};
        var primary=new Button{HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch};var reserve=new Button{HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch};
        void Field(string label,Control c){var g=new Grid{ColumnDefinitions=new ColumnDefinitions("105,*"),ColumnSpacing=6};g.Children.Add(Text(label));Grid.SetColumn(c,1);g.Children.Add(c);selection.Children.Add(g);}
        Field(T("Основной","Основний","Primary"),primary);Field(T("Резервный","Резервний","Reserve"),reserve);
        var impact=Text();impact.FontSize=12;selection.Children.Add(impact);body.Children.Add(Card(selection));
        var technical=new Button{HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch};Grid.SetRow(technical,1);split.Children.Add(technical);
        var details=new StackPanel{Spacing=0,MinWidth=1430,Margin=new Thickness(0,0,12,12)};
        var detailsViewport=Scroll(details,true);Grid.SetRow(detailsViewport,2);split.Children.Add(detailsViewport);detailsViewport.IsVisible=false;
        bool expanded=false;
        void DetailHeader(){var g=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto")};g.Children.Add(Text(T("Технические подробности — все конфигурации","Технічні подробиці — усі конфігурації","Technical details — all configurations")));var glyph=ActionIconVectors.Create(expanded?Icon.ChevronUp:Icon.ChevronDown);Grid.SetColumn(glyph,1);g.Children.Add(glyph);technical.Content=g;}
        DetailHeader();technical.Click+=(_,_)=>{expanded=!expanded;detailsViewport.IsVisible=expanded;split.RowDefinitions=new RowDefinitions(expanded?"2*,Auto,3*":"*,Auto,Auto");DetailHeader();};
        Setup.Result[] rows=[];Setup.Source? selectedSource=null;Setup.Configuration? chosenPrimary=null,chosenReserve=null;Setup.Snapshot? snapshot=null;
        Setup.Configuration[] configs=[];bool rebuilding=false,choosing=false,changingCapture=false;string last="",lastProposal="";var expandedDevices=new HashSet<string>();
        Setup.Snapshot? retained=null,actual=null;
        CaptureState? previousCaptureState=null;bool? previousChanging=null;
        bool IsCapturing(CaptureState state)=>state is CaptureState.Connecting or CaptureState.Receiving or CaptureState.Frozen or CaptureState.Retrying;
        bool Ready()=>captureState()==CaptureState.Receiving;
        bool CanEdit()=>!changingCapture&&!choosing&&captureState()!=CaptureState.Unavailable&&
            (captureState() is CaptureState.Stopped or CaptureState.Failed||(captureState() is CaptureState.Receiving or CaptureState.Frozen)&&actual?.Source is {Valid:true})&&snapshot?.Running!=true;
        void RefreshCapture()
        {
            var state=captureState();bool capturing=IsCapturing(state);
            if(previousCaptureState!=state||previousChanging!=changingCapture)
            {
                previousCaptureState=state;previousChanging=changingCapture;
                string label=capturing?T("Остановить","Зупинити","Stop"):T("Запустить","Запустити","Start");
                var content=new StackPanel{Orientation=Orientation.Horizontal,Spacing=5};content.Children.Add(ActionIconVectors.Create(capturing?Icon.Dismiss:Icon.Camera));content.Children.Add(Text(label));capture.Content=content;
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
        bool CanRunTest()=>!changingCapture&&!choosing&&Ready()&&live is not null&&ReferenceEquals(live,currentSession())&&actual is {Running:false,Source:{Valid:true},Active:not null};
        void BeginTests(Setup.Configuration? only=null,bool rest=false)
        {
            if(!CanRunTest())return;
            if(live!.Begin(only,rest)){last="";Refresh();}
            else status.Text=T("Дождитесь стабильного потока","Дочекайтеся стабільного потоку","Wait for a stable stream");
        }
        void RetryCell(Grid grid,int column,Setup.Configuration c)
        {
            var retry=new Button{Content=ActionIconVectors.Create(Icon.ArrowSync,14),Padding=new Thickness(2),Width=26,Height=24,MinWidth=0,MinHeight=0,VerticalAlignment=VerticalAlignment.Center,IsEnabled=CanRunTest()&&Setup.CanTest(c)&&inventory.Any(x=>x.Id==c.Id)};
            string tip=T("Проверить только эту конфигурацию","Перевірити лише цю конфігурацію","Test this configuration only")+" · "+LabelOf(c);
            ToolTip.SetTip(retry,tip);Avalonia.Automation.AutomationProperties.SetName(retry,tip);
            retry.Click+=(_,_)=>BeginTests(c);Grid.SetColumn(retry,column);grid.Children.Add(retry);
        }
        string Roles(Setup.Configuration c)=>(c==chosenPrimary?" · "+T("Основной","Основний","Primary"):c==chosenReserve?" · "+T("Резервный","Резервний","Reserve"):"")+(c==snapshot?.Active?" · "+T("Активен","Активний","Active"):"");
        void RebuildTables()
        {
            table.Children.Clear();details.Children.Clear();int line=0;
            const string cols="2.3*,65,65,1.6*,28";
            table.Children.Add(Row(owner,Cells(cols,[T("Устройство / конфигурация","Пристрій / конфігурація","Device / configuration"),"FPS","CPU",T("Оценка","Оцінка","Result"),""],true,1,2),-1));
            foreach(var device in inventory)
            {
                var group=configs.Where(c=>c.Id==device.Id).ToArray();if(group.Length==0)continue;
                var measured=rows.Where(r=>r.Config.Id==device.Id).ToArray();
                // Summarize the selected/recommended stable variant, not the highest
                // rounded FPS (which can have much higher CPU consumption).
                var preferred=group.Contains(chosenPrimary)?chosenPrimary:group.Contains(chosenReserve)?chosenReserve:Setup.RecommendAvailable(measured,inventory).Primary;
                var best=measured.FirstOrDefault(r=>r.Config==preferred)??measured.OrderByDescending(r=>r.Passed).ThenByDescending(r=>r.Preview).ThenBy(r=>r.Cpu).FirstOrDefault();
                string verdict=group.Contains(snapshot?.Testing)?T("Проверяется…","Перевіряється…","Testing…"):best is null?T("Не проверялось","Не перевірялося","Not tested"):Reason(best.Reason);
                var grid=Cells(cols,["",Number(best,best?.Preview??0),Measured(best)?$"{best!.Cpu:F0}%":"—",verdict+$" · {measured.Length}/{group.Length}"+(group.Contains(chosenPrimary)?" · "+T("Основной","Основний","Primary"):"")+(group.Contains(chosenReserve)?" · "+T("Резервный","Резервний","Reserve"):"")+(group.Contains(snapshot?.Active)?" · "+T("Активен","Активний","Active"):"")],false,1,2);
                var toggle=new Button{HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(1)};toggle.Classes.Add("table-sort");
                var label=new Grid{ColumnDefinitions=new ColumnDefinitions("Auto,*"),ColumnSpacing=4};
                label.Children.Add(ActionIconVectors.Create(expandedDevices.Contains(device.Id)?Icon.ChevronDown:Icon.ChevronRight,14));
                var deviceName=Text(device.Label);Grid.SetColumn(deviceName,1);label.Children.Add(deviceName);ToolTip.SetTip(toggle,device.Label);toggle.Content=label;grid.Children.Add(toggle);
                toggle.Click+=(_,_)=>{if(!expandedDevices.Add(device.Id))expandedDevices.Remove(device.Id);RebuildTables();};
                table.Children.Add(Row(owner,grid,line++,group.Contains(chosenPrimary)||group.Contains(chosenReserve)));
                if(expandedDevices.Contains(device.Id))foreach(var c in group)
                {
                    var r=ResultFor(c);var row=Cells(cols,["    "+LabelOf(c),Number(r,r?.Preview??0),Measured(r)?$"{r!.Cpu:F0}%":"—",Verdict(c,r,snapshot?.Testing)+Roles(c)],false,1,2);
                    RetryCell(row,4,c);table.Children.Add(Row(owner,row,line++,c==chosenPrimary||c==chosenReserve));
                }
            }
            const string detailCols="350,60,60,64,64,55,65,74,80,76,66,58,246,28";
            details.Children.Add(Row(owner,Cells(detailCols,[T("Конфигурация","Конфігурація","Configuration"),T("Вход","Вхід","Input"),T("Декод.","Декод.","Decode"),T("Выдача","Видача","Delivery"),T("Превью","Прев'ю","Preview"),"QR/s","CPU %",T("Пропуски","Пропуски","Drops"),T("Очередь мс","Черга мс","Queue ms"),T("Пауза мс","Пауза мс","Gap ms"),T("Сбросы","Скидання","Resets"),T("Сек.","Сек.","Sec."),T("Оценка","Оцінка","Result")],true,1,11),-1));
            line=0;foreach(var c in configs)
            {
                var r=ResultFor(c);var cells=Cells(detailCols,[LabelOf(c),Number(r,r?.Input??0),Number(r,r?.Decode??0),Number(r,r?.Delivery??0),Number(r,r?.Preview??0),Number(r,r?.Qr??0),Number(r,r?.Cpu??0),Number(r,r?.Skipped??0,"F0"),Number(r,r?.QueuePeak??0,"F0"),Number(r,r?.Gap??0,"F0"),Number(r,r?.Recoveries??0,"F0"),Number(r,r?.Seconds??0),Verdict(c,r,snapshot?.Testing)+Roles(c)],false,1,11);
                RetryCell(cells,13,c);var row=Row(owner,cells,line++,c==chosenPrimary||c==chosenReserve);
                if(r is not null)ToolTip.SetTip(row,Reason(r.Reason)+(r.Reason.Length>0?"\n"+r.Reason:""));details.Children.Add(row);
            }
        }
        bool CanAssign(Setup.Configuration? c)=>c is not null&&inventory.Any(x=>x.Id==c.Id)&&Setup.CanTest(c)&&rows.Any(r=>r.Config==c&&r.Passed);
        void UpdateApply()
        {
            bool completed=CanEdit();bool choose=completed&&rows.Any(r=>r.Passed);
            primary.IsEnabled=reserve.IsEnabled=choose;
            apply.IsEnabled=completed&&!choosing&&selectedSource is {Valid:true}&&CanAssign(chosenPrimary)&&chosenPrimary!=chosenReserve&&(chosenReserve is null||CanAssign(chosenReserve));
            void Caption(Button b,Setup.Configuration? c){var g=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto"),ColumnSpacing=6};var r=rows.FirstOrDefault(x=>x.Config==c);g.Children.Add(Text(LabelOf(c)+(r is null?"":$" · {r.Preview:F1} FPS · CPU {r.Cpu:F0}%")));var glyph=ActionIconVectors.Create(Icon.ChevronRight,14);Grid.SetColumn(glyph,1);g.Children.Add(glyph);b.Content=g;}
            Caption(primary,chosenPrimary);Caption(reserve,chosenReserve);
            var result=rows.FirstOrDefault(x=>x.Config==chosenPrimary);var before=snapshot?.Before;
            impact.Text=result is null?T("Назначить можно только устойчивые конфигурации. Все остальные замеры доступны для сравнения.","Призначити можна лише стійкі конфігурації. Усі інші заміри доступні для порівняння.","Only stable configurations can be assigned. All other measurements are available for comparison."):
                $"{result.Preview:F1} FPS · CPU {result.Cpu:F1}% · QR {result.Qr:F1}/s"+(before is {Input:>0}?$" ({T("изменение CPU","зміна CPU","CPU change")}: {result.Cpu-before.Cpu:+0.0;-0.0;0.0} "+T("п.п.","в.п.","pp")+")":"");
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
                if(live is not null&&live.StoreKey!=key){key=live.StoreKey;retained=null;RefillSaved();}
            }
            live?.Tick();actual=live?.ReadState();
            bool online=live is not null&&Ready();bool running=actual?.Running==true;
            bool currentKnown=actual?.Source is {Valid:true};
            snapshot=currentKnown||running?actual:retained;
            selectedSource=snapshot?.Source??offline?.Source??actual?.Source;rows=snapshot is not null?snapshot.Results:offline?.Results??[];
            var proposedPrimary=snapshot is not null?snapshot.Primary:offline?.Primary;var proposedReserve=snapshot is not null?snapshot.Reserve:offline?.Reserve;
            RefreshCapture();
            source.Text=Source(selectedSource)+(!currentKnown&&selectedSource is {Valid:true}?" · "+T("предыдущий формат","попередній формат","previous format"):"");
            active.Text=online&&actual?.Active is { } activeConfig?T("Сейчас используется: ","Зараз використовується: ","Currently active: ")+LabelOf(activeConfig)+(actual?.OnReserve==true?" · "+T("Резерв","Резерв","Reserve"):""):
                IsCapturing(captureState())?T("Ожидание видеопотока…","Очікування відеопотоку…","Waiting for stream…"):T("Для нового анализа запустите поток.","Для нового аналізу запустіть потік.","Start the stream to optimize.");
            streamPicker.IsVisible=live is null&&saved.Length>1&&!changingCapture;
            optimize.IsEnabled=CanRunTest();
            bool unfinished=rows.Length>0&&Setup.Configurations(inventory).Any(c=>Setup.CanTest(c)&&Setup.NeedsMeasurement(ResultFor(c)));
            remaining.IsVisible=unfinished;remaining.IsEnabled=unfinished&&CanRunTest();
            cancel.IsVisible=running;cancel.IsEnabled=running&&!changingCapture;reset.IsEnabled=CanEdit()&&(proposedPrimary is not null||rows.Length>0);close.IsEnabled=!changingCapture;
            bars.IsVisible=running;SetBar(current,snapshot?.Progress??0);SetBar(overall,snapshot is {Total:>0} s?(s.Completed+s.Progress)/s.Total:0);
            string stage=snapshot?.Stage switch{"key"=>T("Ожидание ключевого кадра","Очікування ключового кадру","Waiting for keyframe"),"warmup"=>T("Прогрев","Прогрів","Warm-up"),"measure"=>T("Измерение","Вимірювання","Measuring"),"confirm"=>T("Контрольная проверка","Контрольна перевірка","Confirming"),"recovery"=>T("Восстановление очереди, измерение продолжается","Відновлення черги, вимірювання триває","Queue recovery, measurement continues"),"reconnect"=>T("Переподключение, повтор текущего теста","Перепідключення, повтор поточного тесту","Reconnecting, retrying current test"),_=>""};
            status.Text=running?$"{Math.Min(snapshot!.Completed+1,snapshot.Total)}/{snapshot.Total} · {LabelOf(snapshot.Testing)} · {stage}":snapshot?.Error switch
            {
                "no-pass"=>T("Ни одна конфигурация не прошла проверку. Настройки не изменены.","Жодна конфігурація не пройшла перевірку. Налаштування не змінено.","No configuration passed. Settings unchanged."),
                "canceled"=>T("Проверка остановлена. Рекомендации по завершённым тестам доступны для применения.","Перевірку зупинено. Рекомендації за завершеними тестами доступні для застосування.","Test stopped. Recommendations based on completed tests can be applied."),
                "reserve"=>T("Активирован резерв","Активовано резерв","Reserve activated"),
                "no-stream" or "interrupted"=>T("Поток прерван. Рекомендации рассчитаны по завершённым тестам; можно применить их или продолжить проверку после восстановления.","Потік перервано. Рекомендації розраховано за завершеними тестами; їх можна застосувати або продовжити перевірку після відновлення.","Stream interrupted. Recommendations use completed tests; apply them or continue testing after recovery."),
                "source-changed"=>T("Изменился формат потока. Нужна новая проверка.","Змінився формат потоку. Потрібна нова перевірка.","Stream format changed. Run a new test."),
                _=>unfinished&&proposedPrimary is not null?T("Рекомендации по завершённым испытаниям. Можно применить пару или проверить оставшиеся конфигурации.","Рекомендації за завершеними випробуваннями. Можна застосувати пару або перевірити решту конфігурацій.","Recommendations from completed trials. Apply the pair or test remaining configurations."):
                    snapshot?.Stage=="done"?T("Проверка завершена. Проверьте предложенную пару и примените.","Перевірку завершено. Перевірте запропоновану пару та застосуйте.","Test complete. Review the proposed pair and apply."):""
            };
            string proposal=string.Join("|",rows.Select(r=>r.ToString()))+"/"+proposedPrimary+"/"+proposedReserve+"/"+selectedSource+"/"+running;
            if(proposal!=lastProposal){lastProposal=proposal;chosenPrimary=proposedPrimary;chosenReserve=proposedReserve;}
            string stamp=proposal+"/"+snapshot?.Active+"/"+snapshot?.Testing+"/"+snapshot?.Stage+"/"+CanRunTest()+"/"+CanEdit();
            if(stamp!=last)
            {
                last=stamp;configs=AllConfigurations(inventory,rows,snapshot?.Active,snapshot?.Testing);RebuildTables();UpdateApply();
            }
            // Avoid replacing focused buttons and rebuilding selection on timer ticks.
            else if(choosing)apply.IsEnabled=false;
        }
        async Task ChooseRole(bool backup)
        {
            if(!CanEdit())return;choosing=true;UpdateApply();RefreshCapture();
            try
            {
                var proposal=lastProposal;
                var picked=await Choose(win,inventory,rows,configs,backup?chosenReserve:chosenPrimary,backup?chosenPrimary:chosenReserve,backup);
                if(picked.Accepted&&lastProposal==proposal){if(backup)chosenReserve=picked.Config;else chosenPrimary=picked.Config;RebuildTables();}
            }
            finally{choosing=false;UpdateApply();RefreshCapture();}
        }
        void RefillSaved()
        {saved=Setup.Saved(key);offline=saved.FirstOrDefault();rebuilding=true;streamPicker.ItemsSource=saved.Select(r=>Source(r.Source)).ToArray();streamPicker.SelectedIndex=saved.Length==0?-1:0;rebuilding=false;last=lastProposal="";}
        streamPicker.SelectionChanged+=(_,_)=>{if(rebuilding)return;retained=null;offline=streamPicker.SelectedIndex>=0&&streamPicker.SelectedIndex<saved.Length?saved[streamPicker.SelectedIndex]:null;last=lastProposal="";Refresh();};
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
        primary.Click+=async (_,_)=>await ChooseRole(false);reserve.Click+=async (_,_)=>await ChooseRole(true);
        optimize.Click+=(_,_)=>BeginTests();remaining.Click+=(_,_)=>BeginTests(rest:true);
        cancel.Click+=(_,_)=>{live?.Cancel();last="";Refresh();};
        reset.Click+=(_,_)=>{if(!CanEdit()||!ReferenceEquals(live,currentSession()))return;try{if(live is not null&&actual?.Source is {Valid:true})live.ResetSelection();else if(selectedSource is {Valid:true} sourceToReset)Setup.Reset(key,sourceToReset);retained=null;RefillSaved();Refresh();}catch{status.Text=T("Не удалось сбросить настройки","Не вдалося скинути налаштування","Could not reset settings");}};
        apply.Click+=(_,_)=>
        {
            if(!CanEdit()||!ReferenceEquals(live,currentSession())||chosenPrimary is not { } main||main==chosenReserve||selectedSource is not {Valid:true} chosen)return;
            try
            {
                if(live is not null&&actual?.Source is {Valid:true})
                {
                    if(!live.Apply(main,chosenReserve)){status.Text=T("Результаты изменились. Проверьте выбранную пару.","Результати змінилися. Перевірте обрану пару.","Results changed. Check the selected pair.");return;}
                }
                else Setup.Save(key,chosen,rows,main,chosenReserve);
                win.Close();
            }
            catch{status.Text=T("Не удалось сохранить настройки","Не вдалося зберегти налаштування","Could not save settings");}
        };
        close.Click+=(_,_)=>win.Close();var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(250)};timer.Tick+=(_,_)=>Refresh();
        RefillSaved();Refresh();timer.Start();try{await win.ShowDialog(owner);}finally{timer.Stop();currentSession()?.Cancel();}
    }
}
