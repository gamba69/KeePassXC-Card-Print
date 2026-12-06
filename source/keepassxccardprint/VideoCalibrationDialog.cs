using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FluentIcons.Common;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint;

internal static class VideoCalibrationDialog
{
    private static string T(string ru,string uk,string en)=>ScannerResultDialog.T(ru,uk,en);
    private static Button Action(Icon icon,string text)
    {
        var row=new StackPanel{Orientation=Orientation.Horizontal,Spacing=5};
        row.Children.Add(ActionIconVectors.Create(icon));row.Children.Add(new TextBlock{Text=text,VerticalAlignment=VerticalAlignment.Center});
        return new Button{Content=row};
    }
    private static TextBlock Text(string text="")=>new(){Text=text,TextWrapping=TextWrapping.Wrap};
    private static string Geometry(AvCodecThreadTuning.Status s)=>s.Source is { } x?$"libavcodec · {s.Codec} · {x.Width} × {x.Height} · {x.MediaFps:F1} FPS":"libavcodec";
    internal static string StatusDetail(AvCodecThreadTuning.Status s)
    {
        string reason=s.Reason switch
        {
            "overload"=>T("Устойчивая перегрузка декодера","Стійке перевантаження декодера","Sustained decoder overload"),
            "decoder failure"=>T("Ошибка декодера","Помилка декодера","Decoder failure"),
            "return"=>T("Контрольный возврат к оптимуму","Контрольне повернення до оптимуму","Controlled return to saved plan"),
            "reopen"=>T("Повторное открытие декодера","Повторне відкриття декодера","Decoder reopened"),
            "interrupted"=>T("Испытания прерваны восстановлением потока","Випробування перервано відновленням потоку","Calibration interrupted by stream recovery"),
            "source"=>T("Параметры потока изменились","Параметри потоку змінилися","Stream parameters changed"),
            _=>""
        };
        var text=s.Active.ToString();
        if(s.Manual)text+=" · "+T("Выбрано вручную (не подтверждено анализом)","Вибрано вручну (не підтверджено аналізом)","Manually selected (not validated)");
        if(s.Pending)text+=" · "+T("Ожидание ключевого кадра","Очікування ключового кадру","Waiting for random-access picture");
        if(s.Reserve&&s.Saved is { } saved)text+="\n"+T("Сохранённый оптимум: ","Збережений оптимум: ","Saved optimum: ")+saved;
        if(reason.Length>0)text+="\n"+reason;
        return text;
    }
    private static Window WindowFor(string title,Control content,double width)=>new(){Title=title,Content=content,Width=width,SizeToContent=SizeToContent.Height,CanResize=false,WindowStartupLocation=WindowStartupLocation.CenterOwner};
    internal static async Task<int> Offer(Window owner,AvCodecThreadTuning.Session session)
    {
        var body=new StackPanel{Spacing=12,Margin=new Thickness(16)};
        body.Children.Add(Text(T("Для этого видеопотока нет оптимальной конфигурации декодера. Подобрать параметры автоматически?","Для цього відеопотоку немає оптимальної конфігурації декодера. Підібрати параметри автоматично?","No optimized decoder configuration exists for this stream. Calibrate now?")));
        body.Children.Add(Text(Geometry(session.Snapshot())));
        var actions=new WrapPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};body.Children.Add(actions);
        var start=Action(Icon.Settings,T("Оптимизировать","Оптимізувати","Optimize"));var later=Action(Icon.Dismiss,T("Не сейчас","Не зараз","Not now"));var never=Action(Icon.DismissCircle,T("Больше не спрашивать","Більше не запитувати","Don't ask again"));
        foreach(var b in new[]{start,later,never}){b.Margin=new Thickness(3);actions.Children.Add(b);}
        var dialog=WindowFor(T("Оптимизация декодера","Оптимізація декодера","Decoder optimization"),body,570);
        start.Click+=(_,_)=>dialog.Close(1);later.Click+=(_,_)=>dialog.Close(0);never.Click+=(_,_)=>dialog.Close(2);
        return await dialog.ShowDialog<int>(owner);
    }
    private static string Failure(string? reason)=>reason switch
    {
        "cadence"=>T("Нестабильный входной FPS","Нестабільний вхідний FPS","Unstable input FPS"),
        "pressure"=>T("Перегрузка очереди","Перевантаження черги","Queue pressure"),
        "decode"=>T("Низкий FPS декодера","Низький FPS декодера","Decoder FPS too low"),
        "matched"=>T("Недостаточно совпадений PTS","Недостатньо збігів PTS","Insufficient PTS matches"),
        "delivered"=>T("Низкий FPS выдачи","Низький FPS видачі","Delivery FPS too low"),
        "preview"=>T("Низкий FPS предпросмотра","Низький FPS попереднього перегляду","Preview FPS too low"),
        "qr"=>T("Замедление QR","Уповільнення QR","QR throughput decreased"),
        "key"=>T("Нет ключевого кадра","Немає ключового кадру","No keyframe"),
        "timeout"=>T("Нет измерения вовремя","Немає вимірювання вчасно","Measurement timeout"),
        "interrupted"=>T("Повторное восстановление потока","Повторне відновлення потоку","Repeated stream recovery"),
        "decoder failure"=>T("Ошибка декодера","Помилка декодера","Decoder failure"),
        _=>T("Критерии не выполнены","Критерії не виконано","Criteria not met")
    };
    internal static async Task Show(Window owner,AvCodecThreadTuning.Session session,Func<bool> attached,Func<bool> live,bool startImmediately,bool offline=false)
    {
        var body=new StackPanel{Spacing=8,Margin=new Thickness(12)};
        var panel=new StackPanel{Spacing=7};
        var card=new Border{Padding=new Thickness(11),Child=panel};card.Classes.Add("settings-card");body.Children.Add(card);
        var titleRow=new StackPanel{Orientation=Orientation.Horizontal,Spacing=6};
        titleRow.Children.Add(ActionIconVectors.Create(Icon.Settings,16));
        var title=Text(T("Конфигурации декодера","Конфігурації декодера","Decoder configurations"));title.Classes.Add("section-heading");titleRow.Children.Add(title);panel.Children.Add(titleRow);
        var heading=Text();panel.Children.Add(heading);
        var status=Text();panel.Children.Add(status);
        var table=new StackPanel{Spacing=0};panel.Children.Add(table);
        var error=Text();error.Foreground=new SolidColorBrush(Color.Parse("#C58A24"));panel.Children.Add(error);
        var warning=Text();warning.Foreground=error.Foreground;panel.Children.Add(warning);
        var actionError=Text();actionError.Foreground=error.Foreground;panel.Children.Add(actionError);
        var storageError=Text();storageError.Foreground=error.Foreground;panel.Children.Add(storageError);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};panel.Children.Add(actions);
        var begin=Action(Icon.Settings,T("Анализ всех","Аналіз усіх","Analyze all"));
        var stop=Action(Icon.DismissCircle,T("Прервать анализ","Перервати аналіз","Stop analysis"));
        var save=Action(Icon.Save,T("Применить","Застосувати","Apply"));
        var reset=Action(Icon.ArrowSync,T("Сбросить","Скинути","Reset"));var close=Action(Icon.Dismiss,T("Закрыть","Закрити","Close"));
        foreach(var b in new[]{begin,stop,save,reset,close}){b.Margin=new Thickness(3,0,0,0);actions.Children.Add(b);}
        var dialog=WindowFor(T("Калибровка декодера","Калібрування декодера","Decoder calibration"),body,1120);
        var initial=session.Snapshot();var selected=initial.Saved??initial.Active;
        var source=initial.Source;string codec=initial.Codec;
        bool committed=false,building=false;string lastRows="";
        TextBlock? percentText=null;ProgressBar? percentBar=null;
        IBrush? Brush(string key)=>owner.TryFindResource(key,out var value)?value as IBrush:null;
        const string columns="28,2.2*,68,76,64,65,155,2.8*,30";
        Grid Cells()=>new(){ColumnDefinitions=new ColumnDefinitions(columns),ColumnSpacing=5};
        static void Cell(Grid row,Control c,int col){Grid.SetColumn(c,col);row.Children.Add(c);}
        TextBlock Label(string value,bool bold=false)
        {
            var text=new TextBlock{Text=value,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
            if(bold)text.FontWeight=FontWeight.SemiBold;return text;
        }
        void Select(AvCodecThreadTuning.Plan plan)
        {
            if(building||session.Snapshot().Running)return;
            selected=plan;Refresh();
        }
        void Build(AvCodecThreadTuning.Status s,bool receiving)
        {
            building=true;
            try
            {
                table.Children.Clear();percentText=null;percentBar=null;
                var header=Cells();string[] names=["",T("Режим / потоки","Режим / потоки","Mode / threads"),"FPS","P95 (ms)","CPU %","QR/s",T("Оценка","Оцінка","Rating"),T("Причина","Причина","Reason"),""];
                for(int i=0;i<names.Length;i++)Cell(header,Label(names[i],true),i);
                var head=new Border{Child=header,Height=27,Padding=new Thickness(5,0),Background=Brush("KpHeaderBrush")};head.Classes.Add("table-header");table.Children.Add(head);
                int rowIndex=0;
                foreach(var plan in s.Plans??[])
                {
                    var trial=s.Trials.FirstOrDefault(t=>t.Plan==plan);
                    var sample=trial?.Sample;bool testing=s.Testing==plan&&s.Running;
                    bool measured=trial?.HasAssessment==true;
                    bool recommended=s.Recommended==plan&&measured&&trial?.Passed==true&&!testing;
                    var row=Cells();
                    var radio=new RadioButton{GroupName="CalibrationPlan",IsChecked=plan==selected,IsEnabled=!s.Running,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center,Padding=new Thickness(0),MinWidth=0,MinHeight=0};
                    Avalonia.Automation.AutomationProperties.SetName(radio,plan.ToString());
                    radio.IsCheckedChanged+=(_,_)=>{if(radio.IsChecked==true)Select(plan);};Cell(row,radio,0);
                    string detail=plan.ToString();
                    if(trial is not null)detail+="\n"+(measured&&trial.Passed?T("Критерии выполнены","Критерії виконано","Criteria met"):Failure(trial.Reason))+(trial.Date is { } date?"\n"+date.ToLocalTime().ToString("g"):"");
                    if(trial is not null&&!measured&&sample.HasValue)detail+="\n"+T("Показаны предыдущие измерения; контрольное испытание не завершено.","Показано попередні вимірювання; контрольне випробування не завершено.","Previous measurements shown; confirmation did not complete.");
                    if(sample is { } m)detail+=$"\nInput: {m.InputFps:F1} FPS · Decode: {m.DecodedFps:F1} FPS · Delivery: {m.DeliveredFps:F1} FPS\nPTS: {m.MatchRatio:P1} · Pressure: {m.Pressure}";
                    if(plan==s.Saved)detail+="\n"+T("Сохранённая рабочая конфигурация","Збережена робоча конфігурація","Saved working configuration");
                    if(recommended)detail+="\n"+T("Рекомендуется","Рекомендовано","Recommended");
                    bool isDefault=plan==AvCodecThreadTuning.Baseline(Environment.ProcessorCount);
                    if(isDefault)detail+="\n"+T("Конфигурация по умолчанию","Типова конфігурація","Default configuration");
                    string[] values=[(isDefault?T("По умолч.","Типово","Default")+" · ":"")+plan.ToString(),sample is { } a?$"{a.PreviewFps:F1}":"—",sample is {MatchRatio:>0} b?$"{b.P95:F1}":"—",sample is {Cpu:>=0} c?$"{c.Cpu:F0}":"—",sample is { } q?$"{q.QrFps:F1}":"—"];
                    for(int col=0;col<values.Length;col++)
                    {
                        var label=Label(values[col],recommended&&col==0);ToolTip.SetTip(label,detail);
                        label.PointerPressed+=(_,e)=>{if(e.GetCurrentPoint(label).Properties.IsLeftButtonPressed){e.Handled=true;Select(plan);}};Cell(row,label,col+1);
                    }
                    if(testing)
                    {
                        var progressRow=new Grid{ColumnDefinitions=new ColumnDefinitions("*,46"),ColumnSpacing=9,ClipToBounds=true};
                        percentBar=new ProgressBar{Minimum=0,Maximum=100,Height=4,MinHeight=0,MinWidth=0,Margin=new Thickness(0),Padding=new Thickness(0),HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Center,ClipToBounds=true};
                        // The theme's progress template may have its own minimum width.
                        // Clip it within the bar cell; the percentage owns a separate cell.
                        var barCell=new Border{Child=percentBar,ClipToBounds=true,MinWidth=0,VerticalAlignment=VerticalAlignment.Center};
                        percentText=Label("");percentText.HorizontalAlignment=HorizontalAlignment.Right;
                        Cell(progressRow,barCell,0);Cell(progressRow,percentText,1);Cell(row,progressRow,6);
                    }
                    else
                    {
                        string rating=!measured?"—":recommended?T("Лучшая","Найкраща","Best"):trial!.Passed?T("Допустимая","Допустима","Acceptable"):T("Не рекомендуется","Не рекомендовано","Not recommended");
                        var label=Label(rating,recommended);if(measured)label.Foreground=new SolidColorBrush(Color.Parse(trial!.Passed?"#35A66F":"#C58A24"));
                        ToolTip.SetTip(label,detail);label.PointerPressed+=(_,e)=>{if(e.GetCurrentPoint(label).Properties.IsLeftButtonPressed){e.Handled=true;Select(plan);}};Cell(row,label,6);
                    }
                    string reason=testing||trial is null||measured&&trial.Passed?"—":Failure(trial.Reason);
                    if(!testing&&trial is not null&&!measured&&sample.HasValue)
                        reason+=" · "+T("пред. замер","попер. замір","previous sample");
                    var reasonLabel=Label(reason);if(reason!="—")reasonLabel.Foreground=new SolidColorBrush(Color.Parse("#C58A24"));
                    ToolTip.SetTip(reasonLabel,detail);reasonLabel.PointerPressed+=(_,e)=>{if(e.GetCurrentPoint(reasonLabel).Properties.IsLeftButtonPressed){e.Handled=true;Select(plan);}};Cell(row,reasonLabel,7);
                    var retry=new Button{Content=ActionIconVectors.Create(Icon.ArrowSync,14),Padding=new Thickness(2),Width=24,Height=23,MinWidth=0,MinHeight=0,VerticalAlignment=VerticalAlignment.Center,IsEnabled=receiving&&!s.Running};
                    var tip=T("Повторить анализ","Повторити аналіз","Analyze this configuration");ToolTip.SetTip(retry,tip);Avalonia.Automation.AutomationProperties.SetName(retry,tip+" · "+plan);
                    retry.Click+=(_,_)=>Begin(plan);Cell(row,retry,8);
                    var border=new Border{Child=row,Padding=new Thickness(5,0),Height=27,Background=Brushes.Transparent};border.Classes.Add("hyphenation-row");
                    if(rowIndex++%2==1){border.Classes.Add("stripe");border.Background=Brush("KpZebraBrush");}
                    if(plan==selected)border.Background=Brush("KpRowMarkedBrush");
                    border.PointerPressed+=(_,e)=>{if((ReferenceEquals(e.Source,border)||ReferenceEquals(e.Source,row))&&e.GetCurrentPoint(border).Properties.IsLeftButtonPressed){e.Handled=true;Select(plan);}};
                    table.Children.Add(border);
                }
            }
            finally{building=false;}
        }
        void Refresh()
        {
            if(!attached()){session.Cancel();dialog.Close();return;}
            session.Tick();
            try{session.FlushReports();storageError.Text="";}catch{storageError.Text=T("Не удалось сохранить результаты. Повторная попытка при следующем обновлении.","Не вдалося зберегти результати. Повторна спроба при наступному оновленні.","Could not save results. Retrying on the next refresh.");}
            var s=session.Snapshot();bool receiving=live();
            if(codec!=s.Codec||source.HasValue!=s.Source.HasValue||source is { } old&&s.Source is { } current&&!old.SameSource(current))
            {codec=s.Codec;source=s.Source;selected=s.Saved??s.Active;lastRows="";}
            if(s.Plans is {Length:>0} plans&&!plans.Contains(selected))selected=plans[0];
            heading.Text=Geometry(s);
            status.Text=s.Running?(s.Confirming?T("Контрольное испытание","Контрольне випробування","Confirming best result"):T("Анализ","Аналіз","Analysis")+$" {Math.Min(s.Tested+1,s.Total)}/{s.Total}")+" · "+s.Testing:
                T("Рабочая конфигурация","Робоча конфігурація","Working configuration")+" · "+(s.Saved??(offline?AvCodecThreadTuning.Baseline(Environment.ProcessorCount):s.Active));
            if(offline)status.Text+=" · "+T("Камера остановлена; анализ недоступен","Камеру зупинено; аналіз недоступний","Camera stopped; analysis unavailable");
            else if(!receiving)status.Text+=" · "+T("Ожидание потока","Очікування потоку","Waiting for stream");
            if(!s.Running&&s.Reserve)status.Text+=" · "+T("Резерв","Резерв","Reserve");
            if(!s.Running&&s.Pending)status.Text+=" · "+T("Ожидание ключевого кадра","Очікування ключового кадру","Waiting for keyframe");
            string rows=string.Join("|",(s.Plans??[]).Select(p=>p.ToString()))+"/"+string.Join("|",s.Trials.Select(t=>t.ToString()))+"/"+s.Running+"/"+s.Testing+"/"+s.Recommended+"/"+s.Saved+"/"+selected+"/"+receiving;
            if(rows!=lastRows){lastRows=rows;Build(s,receiving);}
            if(percentText is not null)percentText.Text=$"{s.Percent}%";
            if(percentBar is not null)percentBar.Value=s.Percent;
            begin.IsEnabled=receiving&&!s.Running;stop.IsVisible=s.Running;stop.IsEnabled=s.Running;
            save.IsEnabled=(receiving||offline)&&!s.Running&&s.Source.HasValue&&(s.Plans?.Contains(selected)==true);
            reset.IsEnabled=(receiving||offline)&&!s.Running&&(s.Saved is not null||s.Suppressed||s.Trials.Length>0);
            error.Text=s.Error switch
            {
                "key"=>T("Не получен ключевой кадр.","Не отримано ключовий кадр.","No keyframe received."),
                "baseline" or "no-pass"=>T("Ни одна конфигурация не прошла критерии. Рабочая конфигурация не изменена.","Жодна конфігурація не пройшла критерії. Робочу конфігурацію не змінено.","No configuration met the criteria. Working configuration unchanged."),
                "source"=>T("Параметры потока изменились. Показаны данные нового потока.","Параметри потоку змінилися. Показано дані нового потоку.","Stream parameters changed. Showing data for the new stream."),
                "interrupted"=>T("Анализ прерван восстановлением потока.","Аналіз перервано відновленням потоку.","Analysis interrupted by stream recovery."),
                "recovery"=>T("Восстановлен базовый режим.","Відновлено базовий режим.","Baseline restored."),
                "cancel"=>T("Анализ прерван. Полученные результаты сохранены.","Аналіз перервано. Отримані результати збережено.","Analysis stopped. Completed results retained."),_=>""
            };
            warning.Text=!s.Running&&s.Trials.FirstOrDefault(t=>t.Plan==selected)?.Passed!=true?
                T("Выбранная конфигурация не подтверждена анализом. Можно применить вручную; защита от перегрузки сохраняется.","Вибрану конфігурацію не підтверджено аналізом. Можна застосувати вручну; захист від перевантаження зберігається.","Selected configuration is not validated. Manual application is allowed; overload protection remains active."):"";
            foreach(var msg in new[]{error,warning,actionError,storageError})msg.IsVisible=!string.IsNullOrEmpty(msg.Text);
        }
        void Begin(AvCodecThreadTuning.Plan? only=null)
        {
            actionError.Text="";
            if(!live()||!session.Begin(only,codec,source))actionError.Text=T("Не удалось начать анализ. Проверьте поток.","Не вдалося почати аналіз. Перевірте потік.","Could not start analysis. Check the stream.");
            Refresh();
        }
        begin.Click+=(_,_)=>Begin();stop.Click+=(_,_)=>{session.Cancel();Refresh();};
        reset.Click+=(_,_)=>{try{session.Reset();selected=offline?AvCodecThreadTuning.Baseline(Environment.ProcessorCount):session.Snapshot().Active;actionError.Text="";}catch{actionError.Text=T("Не удалось сохранить настройки.","Не вдалося зберегти налаштування.","Could not save settings.");}Refresh();};
        save.Click+=(_,_)=>
        {
            try
            {
                if((live()||offline)&&session.Save(selected,codec,source)){committed=true;dialog.Close();return;}
                actionError.Text=T("Конфигурация неприменима к текущему потоку.","Конфігурація непридатна для поточного потоку.","Configuration is not applicable to the current stream.");
            }
            catch{actionError.Text=T("Не удалось сохранить настройки.","Не вдалося зберегти налаштування.","Could not save settings.");}
            Refresh();
        };
        close.Click+=(_,_)=>dialog.Close();var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(250)};timer.Tick+=(_,_)=>Refresh();
        try{if(startImmediately)Begin();else Refresh();timer.Start();await dialog.ShowDialog(owner);}
        finally{timer.Stop();if(!committed)session.Cancel();session.FlushReports();}
    }
}
