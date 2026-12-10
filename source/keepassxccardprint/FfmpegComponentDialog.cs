using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FluentIcons.Common;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint;

internal static class FfmpegComponentDialog
{
    private static string T(string ru,string uk,string en)=>ScannerResultDialog.T(ru,uk,en);
    private static bool _shown;
    internal static string Status()=>NetworkFfmpegManager.InstalledVersion is { } version
        ? T("Установлен: ","Встановлено: ","Installed: ")+version+(NetworkFfmpegManager.IsReady?"":" · "+T("Не готов","Не готовий","Not ready"))
        : T("Не установлен","Не встановлено","Not installed");
    private static TextBlock Text(string value="")=>new(){Text=value,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
    private static TextBlock Heading(string value)=>new(){Text=value,TextWrapping=TextWrapping.Wrap,FontWeight=FontWeight.SemiBold,FontSize=14};
    private static Border Card(Control content)
    {var card=new Border{Child=content,Padding=new Thickness(10)};card.Classes.Add("settings-card");return card;}
    private static WrapPanel Actions()=>new(){HorizontalAlignment=HorizontalAlignment.Right};
    private static Button Action(Panel parent,string caption,Icon icon)
    {var b=PrintDialogButtons.Create(caption,ActionIconVectors.Create(icon));b.Margin=new Thickness(3,2,0,2);parent.Children.Add(b);return b;}
    private static DockPanel Root(Window win,Control footer)
    {
        var root=new DockPanel{LastChildFill=true};win.Content=root;
        var border=new Border{Child=footer};border.Classes.Add("app-footer");DockPanel.SetDock(border,Dock.Bottom);root.Children.Add(border);return root;
    }
    internal static async Task Startup(Window owner)
    {
        try
        {
            bool ready=await Task.Run(()=>NetworkFfmpegManager.CheckInstalledAsync(CancellationToken.None));
            if(!owner.IsVisible)return;
            if(!ready)await Show(owner,true);
            if(!NetworkFfmpegManager.IsReady||!owner.IsVisible)return;
            await NetworkFfmpegManager.RefreshCatalogAsync(CancellationToken.None);
            if(owner.IsVisible&&NetworkFfmpegManager.TakeMonthlyNotice())
            {
                var latest=NetworkFfmpegManager.AvailableMonthly!;
                string message=T("Установлено: ","Встановлено: ","Installed: ")+NetworkFfmpegManager.InstalledVersion+"\n"+
                    T("Доступно: ","Доступно: ","Available: ")+latest.Display+"\n\n"+
                    T("Обновление выполняется только по вашему запросу, после проверки совместимости.","Оновлення виконується лише за вашим запитом після перевірки сумісності.","Updates are installed only on request, after compatibility checks.");
                if(await AppConfirmations.AskAsync(owner,T("Доступно обновление FFmpeg","Доступне оновлення FFmpeg","FFmpeg update available"),message,
                    T("Управление…","Керування…","Manage…"),actionIcon:"settings",cancelText:T("Закрыть","Закрити","Close")))await Show(owner);
            }
        }
        catch(Exception){/* Offline or canceled setup must not prevent normal application use. */}
    }
    private static Task<bool> ConfirmComparison(Window owner,string report,CancellationToken ct)
    {
        var completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(async ()=>
        {
            try{completion.TrySetResult(!ct.IsCancellationRequested&&await ShowComparison(owner,report,true));}
            catch(Exception ex){completion.TrySetException(ex);}
        });
        return completion.Task.WaitAsync(ct);
    }
    internal static async Task Show(Window owner,bool initial=false)
    {
        if(_shown)return;_shown=true;
        try{await ShowCore(owner,initial);}finally{_shown=false;}
    }
    private static async Task ShowCore(Window owner,bool initial)
    {
        var win=new Window{Title=T("Управление FFmpeg","Керування FFmpeg","FFmpeg management"),Width=650,MinWidth=500,MaxHeight=720,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,WindowDecorations=WindowDecorations.Full,ShowInTaskbar=false,RequestedThemeVariant=owner.ActualThemeVariant};
        PrintWindowIcons.Attach(win);DialogScreenPolicy.AllowMaximize(win);
        var footer=Actions();var close=Action(footer,T("Закрыть","Закрити","Close"),Icon.Dismiss);
        var closeLabel=new TextBlock{VerticalAlignment=VerticalAlignment.Center};
        var closeContent=new StackPanel{Orientation=Orientation.Horizontal,Spacing=6};closeContent.Children.Add(ActionIconVectors.Create(Icon.Dismiss));closeContent.Children.Add(closeLabel);close.Content=closeContent;
        var root=Root(win,footer);
        var stack=new StackPanel{Spacing=7,Margin=new Thickness(12)};
        root.Children.Add(new ScrollViewer{Content=stack,HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,HorizontalContentAlignment=HorizontalAlignment.Stretch});
        StackPanel Group(string title,Icon icon)
        {
            var body=new StackPanel{Spacing=5};var header=new StackPanel{Orientation=Orientation.Horizontal,Spacing=7};
            header.Children.Add(ActionIconVectors.Create(icon,16));var caption=Heading(title);caption.VerticalAlignment=VerticalAlignment.Center;header.Children.Add(caption);body.Children.Add(header);stack.Children.Add(Card(body));return body;
        }
        var current=Group(T("Текущая сборка","Поточна збірка","Installed build"),Icon.DocumentOnePage);
        var installed=Text();current.Children.Add(installed);
        var currentActions=Actions();current.Children.Add(currentActions);
        var reinstall=Action(currentActions,T("Переустановить","Перевстановити","Reinstall"),Icon.ArrowSync);
        var remove=Action(currentActions,T("Удалить FFmpeg","Видалити FFmpeg","Remove FFmpeg"),Icon.Delete);
        ToolTip.SetTip(reinstall,T("Загрузить и заново проверить установленную сборку.","Завантажити й повторно перевірити встановлену збірку.","Download and verify the installed build again."));
        ToolTip.SetTip(remove,T("Удаляет текущую и резервную сборки.","Видаляє поточну й резервну збірки.","Removes the installed and previous builds."));
        var updates=Group(T("Установка и обновление","Встановлення й оновлення","Install and update"),Icon.ArrowDownload);
        var available=Text();updates.Children.Add(available);
        var recommended=Text(T("Рекомендуемая: ","Рекомендована: ","Recommended: ")+FfmpegBuild.Recommended.Display);recommended.FontSize=11;updates.Children.Add(recommended);
        var monthlyActions=Actions();updates.Children.Add(monthlyActions);
        var check=Action(monthlyActions,T("Проверить обновления","Перевірити оновлення","Check updates"),Icon.ArrowSync);
        var update=Action(monthlyActions,T("Обновить","Оновити","Update"),Icon.ArrowDownload);
        var updateLabel=new TextBlock{VerticalAlignment=VerticalAlignment.Center};var updateContent=new StackPanel{Orientation=Orientation.Horizontal,Spacing=6};updateContent.Children.Add(ActionIconVectors.Create(Icon.ArrowDownload));updateContent.Children.Add(updateLabel);update.Content=updateContent;
        var other=new StackPanel{Spacing=5,IsVisible=false};
        var picker=new ComboBox{HorizontalAlignment=HorizontalAlignment.Stretch};VideoDiagnosticsUi.Combo(win,picker);other.Children.Add(picker);
        var size=Text();size.FontSize=11;other.Children.Add(size);
        var otherActions=Actions();other.Children.Add(otherActions);
        var selectedInstall=Action(otherActions,T("Установить выбранную сборку","Встановити вибрану збірку","Install selected build"),Icon.ArrowDownload);
        // Use the standard themed action button rather than the Fluent Expander
        // template, whose independent header/content backgrounds bypass our palette.
        var disclosureIcon=ActionIconVectors.Create(Icon.ChevronRight);
        var disclosure=PrintDialogButtons.Create(T("Другие сборки (ручной выбор)","Інші збірки (ручний вибір)","Other builds (manual selection)"),disclosureIcon);
        disclosure.HorizontalAlignment=HorizontalAlignment.Stretch;
        disclosure.HorizontalContentAlignment=HorizontalAlignment.Left;
        updates.Children.Add(disclosure);updates.Children.Add(other);
        disclosure.Click+=(_,_)=>
        {
            other.IsVisible=!other.IsVisible;
            disclosureIcon.Icon=other.IsVisible?Icon.ChevronDown:Icon.ChevronRight;
        };
        var recovery=Group(T("Предыдущая сборка","Попередня збірка","Previous build"),Icon.History);
        var previous=Text();recovery.Children.Add(previous);
        var recoveryActions=Actions();recovery.Children.Add(recoveryActions);
        var rollback=Action(recoveryActions,T("Восстановить предыдущую","Відновити попередню","Restore previous"),Icon.History);
        var diagnostics=Group(T("Диагностика","Діагностика","Diagnostics"),Icon.Pulse);
        var diagnosticActions=Actions();diagnostics.Children.Add(diagnosticActions);
        var inventory=Action(diagnosticActions,T("Интерфейсы текущей сборки","Інтерфейси поточної збірки","Installed interfaces"),Icon.DocumentSettings);
        var reportButton=Action(diagnosticActions,T("Последняя проверка","Остання перевірка","Last validation"),Icon.DocumentOnePage);
        var status=Text();stack.Children.Add(status);
        var bar=new ProgressBar{Minimum=0,Maximum=100,Height=7,IsVisible=false};stack.Children.Add(bar);
        bool busy=false;CancellationTokenSource? cancel=null;FfmpegBuild[] builds=[];
        FfmpegBuild? Selected()=>picker.SelectedIndex>=0&&picker.SelectedIndex<builds.Length?builds[picker.SelectedIndex]:null;
        FfmpegBuild Monthly()=>NetworkFfmpegManager.AvailableMonthly??FfmpegBuild.Recommended;
        bool SameBuild(FfmpegBuild? b)=>b is not null&&NetworkFfmpegManager.InstalledBuild is { } active&&active.Identity==b.Identity;
        void Refill()
        {
            var chosen=Selected();
            builds=NetworkFfmpegManager.Catalog.Concat(new[]{FfmpegBuild.Recommended}).DistinctBy(b=>b.Identity).ToArray();
            picker.ItemsSource=builds.Select(b=>b.Display+" · "+(b.Monthly?T("месячная","місячна","monthly"):T("ежедневная","щоденна","daily"))).ToArray();
            var target=chosen??Monthly();picker.SelectedIndex=Math.Max(0,Array.FindIndex(builds,b=>b.Identity==target.Identity));
        }
        void Refresh()
        {
            installed.Text=Status();
            var monthly=NetworkFfmpegManager.AvailableMonthly;
            available.Text=monthly is null?T("Месячные обновления ещё не проверены.","Місячні оновлення ще не перевірено.","Monthly updates not checked yet."):
                (NetworkFfmpegManager.UpdateAvailable?T("Доступно обновление: ","Доступне оновлення: ","Update available: "):T("Последняя месячная: ","Остання місячна: ","Latest monthly: "))+monthly.Display;
            previous.Text=NetworkFfmpegManager.PreviousVersion??T("Нет сохранённой сборки.","Немає збереженої збірки.","No previous build saved.");
            var selected=Selected();size.Text=selected is null?"":$"{selected.Bytes/1048576d:0.#} MiB · SHA-256 · LGPL Shared";
            picker.IsEnabled=disclosure.IsEnabled=check.IsEnabled=!busy;
            bool ready=NetworkFfmpegManager.IsReady;
            updateLabel.Text=!ready?T("Установить","Встановити","Install"):T("Обновить","Оновити","Update");
            update.IsEnabled=!busy&&(!ready||NetworkFfmpegManager.UpdateAvailable)&&!SameBuild(Monthly());
            // A damaged current installation may be repaired with the same build.
            if(!ready)update.IsEnabled=!busy;
            ToolTip.SetTip(update,Monthly().Display);
            selectedInstall.IsEnabled=!busy&&selected is not null&&(!ready||!SameBuild(selected));
            reinstall.IsEnabled=!busy&&NetworkFfmpegManager.InstalledBuild is not null;
            rollback.IsEnabled=!busy&&NetworkFfmpegManager.PreviousVersion is not null;
            remove.IsEnabled=!busy&&NetworkFfmpegManager.InstalledVersion is not null;
            inventory.IsEnabled=!busy&&ready;reportButton.IsEnabled=!busy&&NetworkFfmpegManager.LastReport.Length>0;
            closeLabel.Text=busy?T("Отмена","Скасувати","Cancel"):T("Закрыть","Закрити","Close");
        }
        async Task Operation(string caption,Func<CancellationToken,Task> work,bool progress=false)
        {
            if(busy)return;busy=true;cancel=new CancellationTokenSource();bar.IsVisible=progress;bar.Value=0;status.Text=caption;Refresh();
            try{await work(cancel.Token);}
            catch(OperationCanceledException){status.Text=T("Операция отменена","Операцію скасовано","Canceled");}
            catch(Exception ex){status.Text=T("Операция не выполнена: ","Операцію не виконано: ","Operation failed: ")+ex.Message;}
            finally{cancel?.Dispose();cancel=null;busy=false;bar.IsVisible=false;Refresh();}
        }
        Task Install(FfmpegBuild build,bool automatic=false)=>Operation(T("Загрузка FFmpeg…","Завантаження FFmpeg…","Downloading FFmpeg…"),async ct=>
        {
            var progress=new Progress<double>(v=>
            {
                if(!busy)return;bar.Value=100*v;
                if(v>=.98)status.Text=T("Проверка завершена","Перевірку завершено","Validation complete");
                else if(v>=.94)status.Text=T("Проверка новой сборки…","Перевірка нової збірки…","Testing candidate build…");
                else if(v>=.91)status.Text=T("Проверка текущей сборки…","Перевірка поточної збірки…","Testing installed build…");
                else if(v>=.90)status.Text=T("Проверка базовых функций новой сборки…","Перевірка базових функцій нової збірки…","Testing candidate core functions…");
            });
            bool ok=await NetworkFfmpegManager.InstallAsync(build,progress,ct,automatic?null:r=>ConfirmComparison(win,r,ct));
            status.Text=ok?T("Установлено. Результаты — в последней проверке.","Встановлено. Результати — в останній перевірці.","Installed. See last validation for results."):
                T("Установка отменена. Текущая сборка не изменена.","Встановлення скасовано. Поточну збірку не змінено.","Installation canceled. Installed build unchanged.");
        },true);
        picker.SelectionChanged+=(_,_)=>Refresh();
        check.Click+=async (_,_)=>await Operation(T("Проверка обновлений…","Перевірка оновлень…","Checking updates…"),async ct=>
        {await NetworkFfmpegManager.RefreshCatalogAsync(ct);Refill();status.Text=NetworkFfmpegManager.UpdateAvailable?T("Доступна месячная сборка.","Доступна місячна збірка.","Monthly build available."):T("Новых месячных обновлений нет.","Нових місячних оновлень немає.","No new monthly update.");});
        update.Click+=async (_,_)=>await Install(Monthly());
        selectedInstall.Click+=async (_,_)=>{if(Selected() is { } b)await Install(b);};
        reinstall.Click+=async (_,_)=>{if(NetworkFfmpegManager.InstalledBuild is { } b)await Install(b);};
        rollback.Click+=async (_,_)=>
        {
            if(busy||NetworkFfmpegManager.PreviousVersion is not { } version)return;
            if(!await AppConfirmations.AskAsync(win,T("Восстановить FFmpeg?","Відновити FFmpeg?","Restore FFmpeg?"),version,T("Восстановить","Відновити","Restore"),actionIcon:"history",cancelText:T("Отмена","Скасувати","Cancel")))return;
            await Operation(T("Проверка предыдущей версии…","Перевірка попередньої версії…","Validating previous runtime…"),async ct=>
            {await NetworkFfmpegManager.RollbackAsync(ct);status.Text=T("Восстановлено","Відновлено","Restored");});
        };
        remove.Click+=async (_,_)=>
        {
            if(busy)return;
            if(!await AppConfirmations.AskAsync(win,T("Удалить FFmpeg?","Видалити FFmpeg?","Remove FFmpeg?"),T("Текущая и предыдущая версии будут удалены.","Поточна і попередня версії будуть видалені.","Both current and previous versions will be removed."),T("Удалить","Видалити","Remove"),sensitive:true,actionIcon:"warning",cancelText:T("Отмена","Скасувати","Cancel")))return;
            await Operation("",ct=>{NetworkFfmpegManager.Remove();status.Text=T("Удалено","Видалено","Removed");return Task.CompletedTask;});
        };
        inventory.Click+=async (_,_)=>await Operation(T("Проверка интерфейсов…","Перевірка інтерфейсів…","Inspecting interfaces…"),async ct=>
        {var result=await FfmpegRuntimeProbe.InspectInstalledAsync(ct);status.Text=result.Status=="ok"?"":T("Проверка интерфейсов не завершена","Перевірку інтерфейсів не завершено","Interface inspection incomplete");await ShowInventory(win,result.Report);});
        reportButton.Click+=async (_,_)=>await ShowComparison(win,NetworkFfmpegManager.LastReport,false);
        close.Click+=(_,_)=>{if(busy)cancel?.Cancel();else win.Close();};
        win.Closing+=(_,e)=>{if(busy){e.Cancel=true;cancel?.Cancel();}};
        win.KeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;if(busy)cancel?.Cancel();else win.Close();}};
        Refill();Refresh();
        if(initial)win.Opened+=async (_,_)=>
        {
            if(NetworkFfmpegManager.IsReady)return;
            await Install(NetworkFfmpegManager.InstalledBuild??FfmpegBuild.Recommended,true);
            if(NetworkFfmpegManager.IsReady&&!NetworkFfmpegManager.LastReport.Contains("WARN:",StringComparison.Ordinal))win.Close();
        };
        await win.ShowDialog(owner);
    }
    private static string State(FfmpegComparison.Check? c)=>c?.State switch
    {
        "pass"=>T("Доступен","Доступний","Available"),"fail"=>T("Не прошёл","Не пройшов","Failed"),_=>T("Не проверен","Не перевірено","Not verified")
    };
    private static string Change(FfmpegComparison.Difference r)=>r.Change switch
    {
        "gained"=>T("Появилось","З’явилося","Gained"),"lost"=>T("Потеряно","Втрачено","Lost"),"same"=>T("Без изменений","Без змін","Unchanged"),_=>T("Не определено","Не визначено","Unknown")
    };
    private static async Task<bool> ShowComparison(Window owner,string raw,bool approve)
    {
        var report=FfmpegComparison.Read(raw);
        if(report is null)
        {
            // Reports saved by earlier versions contain only one set of results.
            // Do not invent a before/after comparison from them.
            string message=raw.StartsWith("FAIL:",StringComparison.Ordinal)?T("Проверка завершилась ошибкой. Обновление не применено.","Перевірка завершилася помилкою. Оновлення не застосовано.","Validation failed. The update was not applied."):
                T("Сохранённый отчёт содержит результаты только одной сборки. Сравнение будет доступно после новой проверки обновления.","Збережений звіт містить результати лише однієї збірки. Порівняння буде доступне після нової перевірки оновлення.","The saved report contains results for one build only. A comparison will be available after the next update validation.");
            if(await AppConfirmations.AskAsync(owner,T("Результаты проверки FFmpeg","Результати перевірки FFmpeg","FFmpeg validation results"),message,T("Подробности…","Подробиці…","Details…"),actionIcon:"page",cancelText:T("Закрыть","Закрити","Close")))await ShowInventory(owner,raw);
            return false;
        }
        var rows=FfmpegComparison.Compare(report);
        var win=new Window{Title=T("Сравнение сборок FFmpeg","Порівняння збірок FFmpeg","FFmpeg build comparison"),Width=860,MinWidth=600,MaxHeight=720,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false,RequestedThemeVariant=owner.ActualThemeVariant};
        PrintWindowIcons.Attach(win);DialogScreenPolicy.AllowMaximize(win);
        var buttons=Actions();var technical=Action(buttons,T("Технические подробности…","Технічні подробиці…","Technical details…"),Icon.DocumentOnePage);
        bool accepted=false;
        if(approve){var yes=Action(buttons,T("Установить сборку","Встановити збірку","Install build"),Icon.ArrowDownload);yes.Click+=(_,_)=>{accepted=true;win.Close();};}
        var close=Action(buttons,approve?T("Отмена","Скасувати","Cancel"):T("Закрыть","Закрити","Close"),Icon.Dismiss);close.Click+=(_,_)=>win.Close();
        var root=Root(win,buttons);
        var body=new StackPanel{Spacing=7,Margin=new Thickness(12)};root.Children.Add(body);
        var summary=new StackPanel{Spacing=4};body.Children.Add(Card(summary));
        summary.Children.Add(Text(T("До проверки: ","До перевірки: ","Before validation: ")+(report.BeforeVersion.Length==0?T("не установлена","не встановлена","not installed"):report.BeforeVersion)));
        summary.Children.Add(Text(T("Проверенная сборка: ","Перевірена збірка: ","Candidate build: ")+report.AfterVersion));
        int gained=rows.Count(r=>r.Change=="gained"),lost=rows.Count(r=>r.Change=="lost"),same=rows.Count(r=>r.Change=="same"),unknown=rows.Count(r=>r.Change=="unknown");
        summary.Children.Add(Heading(T("Появилось: ","З’явилося: ","Gained: ")+gained+"  ·  "+T("Потеряно: ","Втрачено: ","Lost: ")+lost+"  ·  "+T("Без изменений: ","Без змін: ","Unchanged: ")+same+"  ·  "+T("Не определено: ","Не визначено: ","Unknown: ")+unknown));
        int samePassed=rows.Count(r=>r.Change=="same"&&r.After?.State=="pass"),sameFailed=same-samePassed;
        if(same>0)summary.Children.Add(Text(T("Без изменений: успешно ","Без змін: успішно ","Unchanged: passed ")+samePassed+" · "+T("не прошли ","не пройшли ","failed ")+sameFailed));
        summary.Children.Add(Text(T("Регистрация интерфейса и фактическое декодирование — разные проверки. Недоступные GPU не блокируют установку.","Реєстрація інтерфейсу й фактичне декодування — різні перевірки. Недоступні GPU не блокують встановлення.","Registration and actual decoding are separate checks. Unavailable GPUs do not block installation.")));
        if(FfmpegComparison.Checks(report.Before).Count==0)summary.Children.Add(Text(T("Нет результатов старой сборки. Потери и улучшения не определены.","Немає результатів старої збірки. Втрати й покращення не визначено.","No baseline results. Gains and losses cannot be established.")));
        var unchanged=new CheckBox{Content=T("Показать также неизменившиеся проверки","Показати також незмінені перевірки","Show unchanged checks too"),IsChecked=false};body.Children.Add(unchanged);
        Grid Row(string a,string b,string c,string d,bool header=false)
        {
            var grid=new Grid{ColumnDefinitions=new ColumnDefinitions("*,100,100,130"),ColumnSpacing=8};
            var values=new[]{a,b,c,d};for(int i=0;i<4;i++){var text=Text(values[i]);if(header)text.FontWeight=FontWeight.SemiBold;Grid.SetColumn(text,i);grid.Children.Add(text);}return grid;
        }
        var header=Row(T("Интерфейс / проверка","Інтерфейс / перевірка","Interface / check"),T("Было","Було","Before"),T("Стало","Стало","After"),T("Изменение","Зміна","Change"),true);
        header.Margin=new Thickness(7,0,7,0);body.Children.Add(header);
        var content=new StackPanel();var scroll=new ScrollViewer{Content=content,MaxHeight=340,HorizontalContentAlignment=HorizontalAlignment.Stretch,HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Auto};body.Children.Add(scroll);
        void Refill()
        {
            content.Children.Clear();int i=0;
            foreach(var r in rows.Where(r=>unchanged.IsChecked==true||r.Change!="same"))
            {
                string label=r.Label.StartsWith("Registration / ",StringComparison.Ordinal)?T("Регистрация / ","Реєстрація / ","Registration / ")+r.Label[15..]:r.Label;
                var row=new StackPanel{Spacing=3};row.Children.Add(Row(label,State(r.Before),State(r.After),Change(r)));
                if(r.Change!="same"&&r.Before?.Detail is {Length:>0} oldReason){var text=Text(T("Было: ","Було: ","Before: ")+oldReason);text.FontSize=11;row.Children.Add(text);}
                if(r.Change!="same"&&r.After?.Detail is {Length:>0} newReason){var text=Text(T("Стало: ","Стало: ","After: ")+newReason);text.FontSize=11;row.Children.Add(text);}
                var border=new Border{Child=row,Padding=new Thickness(7,5)};border.Classes.Add("hyphenation-row");if(i++%2==1)border.Classes.Add("stripe");
                string details=(r.Before?.Detail??"")+"\n"+(r.After?.Detail??"");if(details.Trim().Length>0)ToolTip.SetTip(border,details.Trim());content.Children.Add(border);
            }
            if(i==0)content.Children.Add(Text(T("Изменений не обнаружено.","Змін не виявлено.","No differences found.")));
        }
        unchanged.IsCheckedChanged+=(_,_)=>Refill();Refill();
        technical.Click+=async (_,_)=>await ShowInventory(win,T("Установленная сборка до проверки","Встановлена збірка до перевірки","Installed build before validation")+"\n"+report.BeforeVersion+"\n"+FfmpegComparison.Technical(report.Before)+"\n\n"+T("Проверенная сборка","Перевірена збірка","Candidate build")+"\n"+report.AfterVersion+"\n"+FfmpegComparison.Technical(report.After));
        win.KeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;win.Close();}};
        await win.ShowDialog(owner);return accepted;
    }
    private static async Task ShowInventory(Window owner,string report)
    {
        var win=new Window{Title=T("Диагностика FFmpeg","Діагностика FFmpeg","FFmpeg diagnostics"),Width=820,Height=540,MinWidth=420,MinHeight=300,WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false,RequestedThemeVariant=owner.ActualThemeVariant};
        PrintWindowIcons.Attach(win);DialogScreenPolicy.AllowMaximize(win);
        var buttons=Actions();var copy=Action(buttons,T("Копировать","Копіювати","Copy"),Icon.DocumentOnePage);var close=Action(buttons,T("Закрыть","Закрити","Close"),Icon.Dismiss);close.Click+=(_,_)=>win.Close();
        var root=Root(win,buttons);
        var text=new TextBox{Text=report,IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.NoWrap,FontFamily=new FontFamily("Consolas, monospace"),FontSize=12,Margin=new Thickness(12)};
        ScrollViewer.SetHorizontalScrollBarVisibility(text,Avalonia.Controls.Primitives.ScrollBarVisibility.Visible);ScrollViewer.SetVerticalScrollBarVisibility(text,Avalonia.Controls.Primitives.ScrollBarVisibility.Visible);root.Children.Add(text);
        copy.Click+=async (_,_)=>{try{if(win.Clipboard is { } clipboard)await clipboard.SetTextAsync(report);}catch{}};
        win.KeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;win.Close();}};
        await win.ShowDialog(owner);
    }
}
