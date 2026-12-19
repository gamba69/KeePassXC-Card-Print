using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FluentIcons.Common;
using KeePassXCCardPrint.Archive;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint;

internal sealed class ScannerArchiveWorkspace : Grid
{
    private KpcRecoverySession _session=new();
    private readonly TextBlock _heading=new(){FontWeight=FontWeight.SemiBold};
    private readonly TextBlock _counts=new(){TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock _status=new(){TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock _detail=new(){TextWrapping=TextWrapping.Wrap};
    private readonly Button[] _sections=[new(),new(),new()];
    private readonly Button _clear=new(),_recover=new(),_edit=new(),_export=new(),_cancel=new(),_selectAll=new();
    private readonly TextBox _search=new();
    private readonly ListBox _rows=new(){SelectionMode=SelectionMode.Multiple,MinHeight=0};
    private int _section;
    private bool _busy,_refreshing,_clearPending;
    private CancellationTokenSource? _work;
    private readonly HashSet<Guid> _selected=[];
    internal Action<bool>? ActionStateChanged {get;set;}
    private static string T(string ru,string uk,string en)=>ScannerResultDialog.T(ru,uk,en);
    private Window? Owner=>TopLevel.GetTopLevel(this) as Window;
    internal ScannerArchiveWorkspace()
    {
        RowDefinitions=new RowDefinitions("Auto,Auto,Auto,*,Auto,Auto");RowSpacing=5;MinHeight=0;
        var head=new StackPanel{Spacing=5};var top=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto")};
        top.Children.Add(_heading);_clear.Classes.Add("preview-tool");_clear.Content=ActionIconVectors.Create(Icon.DocumentOnePage,16);
        Grid.SetColumn(_clear,1);top.Children.Add(_clear);head.Children.Add(top);head.Children.Add(_counts);head.Children.Add(_status);
        var card=new Border{Child=head};card.Classes.Add("settings-card");Children.Add(card);
        var switches=new StackPanel{Orientation=Orientation.Horizontal,Spacing=3};
        for(int i=0;i<3;i++){int index=i;var b=_sections[i];b.Classes.Add("workspace-switch");b.Click+=(_,_)=>{_section=index;Refresh();};switches.Children.Add(b);}
        Grid.SetRow(switches,1);Children.Add(switches);Grid.SetRow(_search,2);Children.Add(_search);
        _rows.Classes.Add("mapping-list");Grid.SetRow(_rows,3);Children.Add(_rows);
        Grid.SetRow(_detail,4);Children.Add(_detail);
        var actions=new WrapPanel{Orientation=Orientation.Horizontal};
        foreach(var b in new[]{_recover,_edit,_export,_selectAll,_cancel}){b.Margin=new Thickness(0,0,5,3);actions.Children.Add(b);}
        Grid.SetRow(actions,5);Children.Add(actions);
        _rows.SelectionChanged+=(_,_)=>{if(_refreshing||_busy)return;if(_section==0){_selected.Clear();foreach(var r in Selected())_selected.Add(r.Header.RevisionId);}UpdateActions();};
        _search.TextChanged+=(_,_)=>Refresh();
        _clear.Click+=async (_,_)=>await ConfirmClear();_recover.Click+=async (_,_)=>await RecoverAsync();
        _edit.Click+=async (_,_)=>await EditAsync();_export.Click+=async (_,_)=>await ExportAsync();_cancel.Click+=(_,_)=>_work?.Cancel();
        _selectAll.Click+=(_,_)=>{if(_section==0)foreach(var item in _rows.Items.OfType<ListBoxItem>())if(item.Tag is KpcRecoverySession.Revision r&&r.Document is not null)_rows.SelectedItems?.Add(item);};
        Localize();
    }
    internal bool Accept(ScannerPayload payload)
    {
        if(_busy)return false;
        long beforeConflict=_session.ConflictGeneration;
        var result=payload.Kind switch
        {
            ScannerKind.Archive=>_session.Add(payload.Bytes),
            ScannerKind.ArchiveUnsupported=>RecoveryAdmission.Unsupported,
            _=>RecoveryAdmission.Invalid
        };
        if(result==RecoveryAdmission.Duplicate)return false;
        if(result==RecoveryAdmission.Added)
        {
            _status.Text=T("Фрагмент принят","Фрагмент прийнято","Fragment accepted");Refresh();return true;
        }
        string message=result switch
        {
            RecoveryAdmission.Conflict=>T("Конфликт фрагментов — редакция заблокирована","Конфлікт фрагментів — редакцію заблоковано","Fragment conflict — revision blocked"),
            RecoveryAdmission.Unsupported=>T("Этот тип или версия KPC пока не поддерживается","Цей тип або версія KPC поки не підтримується","Unsupported KPC type or version"),
            RecoveryAdmission.Limit=>T("Достигнут предел сеанса","Досягнуто межі сеансу","Session limit reached"),
            _=>T("Повреждённый архивный QR","Пошкоджений архівний QR","Invalid archive QR")
        };
        if(beforeConflict!=_session.ConflictGeneration||_status.Text!=message){_status.Text=message;Refresh();}
        return false;
    }
    internal void Clear()
    {
        if(_busy){_clearPending=true;_work?.Cancel();return;}
        _session.Dispose();_session=new();_selected.Clear();_rows.Items.Clear();_detail.Text="";_status.Text="";Refresh();
    }
    private KpcRecoverySession.Revision[] Selected()=>_rows.SelectedItems?.OfType<ListBoxItem>().Select(i=>i.Tag).OfType<KpcRecoverySession.Revision>().ToArray()??[];
    private static string Short(Guid id)=>KpcPrintedSide.ShortId(id);
    private static string TitleOf(KpcRecoverySession.Revision r)=>r.Document is not null && r.WorkingFields.FirstOrDefault(f=>f.Name=="Title"&&!f.IsProtected)?.Value is { Length:>0 } name?KpcPrintPlan.CleanLabel(name):Short(r.Header.RecordId);
    private string State(KpcRecoverySession.Revision r)=>r.Conflict?T("Конфликт","Конфлікт","Conflict"):
        r.Document is not null?(r.EditedFields is not null?T("Изменена","Змінено","Edited"):T("Восстановлена","Відновлено","Recovered")):
        r.Complete?T("Все фрагменты получены","Усі фрагменти отримано","All fragments received"):
        T("Неполная","Неповна","Incomplete");
    internal void Localize()
    {
        _heading.Text=T("Архивный сеанс","Архівний сеанс","Archive session");
        _sections[0].Content=T("Записи","Записи","Records");_sections[1].Content=T("Карточки","Картки","Cards");_sections[2].Content=T("Группы","Групи","Groups");
        _search.PlaceholderText=T("Поиск…","Пошук…","Search…");
        ToolTip.SetTip(_clear,T("Новый сеанс","Новий сеанс","New session"));
        _recover.Content=T("Восстановить","Відновити","Recover");_edit.Content=T("Запись…","Запис…","Entry…");_export.Content=T("Создать KDBX","Створити KDBX","Create KDBX");
        _selectAll.Content=T("Выбрать готовые","Вибрати готові","Select recovered");_cancel.Content=T("Отмена","Скасувати","Cancel");
        Refresh();
    }
    private void Refresh()
    {
        if(_busy||_refreshing)return;
        _refreshing=true;
        try
        {
            var revisions=_session.Revisions.ToArray();
            var groups=revisions.Where(r=>r.Document is not null).SelectMany(r=>r.Document!.Groups.Select(g=>(Database:r.Document!.DatabaseId,Group:g))).GroupBy(g=>(g.Database,g.Group.Uuid)).Select(g=>g.First()).ToArray();
            _counts.Text=$"{T("Редакции","Редакції","Revisions")}: {revisions.Length} · {T("Карточки","Картки","Cards")}: {_session.CardCount} · {T("Группы","Групи","Groups")}: {groups.Length} · {T("Восстановлено","Відновлено","Recovered")}: {revisions.Count(r=>r.Document is not null)}";
            for(int i=0;i<3;i++){var c=_sections[i].Classes;if(i==_section){if(!c.Contains("representation-selected"))c.Add("representation-selected");}else c.Remove("representation-selected");}
            _rows.Items.Clear();string query=_search.Text??"";
            void Add(string text,object? tag=null)
            {
                if(!text.Contains(query,StringComparison.OrdinalIgnoreCase))return;
                var item=new ListBoxItem{Content=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap},Tag=tag};
                _rows.Items.Add(item);
                if(tag is KpcRecoverySession.Revision r&&_selected.Contains(r.Header.RevisionId))_rows.SelectedItems?.Add(item);
            }
            if(_section==0)foreach(var r in revisions)
                Add($"{TitleOf(r)} · {Short(r.Header.RecordId)} / {Short(r.Header.RevisionId)}\n{r.Fragments.Count}/{r.Header.Count} · {State(r)}"+(r.Document is { } d?$" · DB {Short(d.DatabaseId)}": ""),r);
            else if(_section==1)foreach(var card in _session.Cards)
                Add($"{Short(card.Key.Item1)} {card.Key.Item2} · {Short(card.Value.RecordId)} / {Short(card.Value.RevisionId)} · {card.Value.Index+1}/{card.Value.Count}");
            else foreach(var g in groups)Add($"{KpcPrintPlan.CleanLabel(g.Group.Name)} · DB {Short(g.Database)} · {Short(g.Group.Uuid)}");
        }
        finally{_refreshing=false;UpdateActions();}
    }
    private void UpdateActions()
    {
        var selected=Selected();
        _clear.IsEnabled=!_busy;_rows.IsEnabled=!_busy;_search.IsEnabled=!_busy;foreach(var b in _sections)b.IsEnabled=!_busy;
        _recover.IsEnabled=!_busy&&_section==0&&selected.Length>0&&selected.All(r=>r.Complete)&&selected.Any(r=>r.Document is null);
        _edit.IsEnabled=!_busy&&_section==0&&selected.Length==1&&selected[0].Document is not null&&!selected[0].Conflict;
        _export.IsEnabled=!_busy&&_section==0&&selected.Length>0&&selected.All(r=>r.Document is not null&&!r.Conflict);
        _selectAll.IsEnabled=!_busy&&_section==0;_cancel.IsVisible=_busy;
        if(_section==0&&selected.Length==1)
        {
            var r=selected[0];string missing=string.Join(", ",Enumerable.Range(0,r.Header.Count).Where(i=>!r.Fragments.ContainsKey(i)).Take(24).Select(i=>i+1));
            _detail.Text=State(r)+$" · {r.Header.TotalLength} B"+(missing.Length==0?"":"\n"+T("Не хватает: ","Бракує: ","Missing: ")+missing+(r.Header.Count-r.Fragments.Count>24?" …":""));
            if(r.Document is { } d)_detail.Text+=$"\n{T("Поля","Поля","Fields")}: {r.WorkingFields.Count} · {T("Вложения","Вкладення","Attachments")}: {d.Entry.Attachments.Count} · {T("История","Історія","History")}: {d.Entry.History.Count}";
        }
        else _detail.Text=_section==0?T("Выберите редакции для новой базы. Один источник, одна редакция каждой записи.","Виберіть редакції для нової бази. Одне джерело, одна редакція кожного запису.","Select revisions for a new database. One source, one revision per entry."):"";
    }
    private async Task ConfirmClear()
    {
        if(_busy||Owner is not { } owner)return;
        await RunAsync(async token=>{if(await Ask(owner,T("Новый сеанс","Новий сеанс","New session"),T("Удалить все считанные фрагменты и восстановленные записи?","Видалити всі зчитані фрагменти та відновлені записи?","Discard all scanned fragments and recovered entries?"),false,false) is not null)_clearPending=true;});
    }
    private async Task RecoverAsync()
    {
        if(_busy||Owner is not { } owner)return;
        var selected=Selected();if(selected.Length==0||selected.Any(r=>!r.Complete))return;
        await RunAsync(async token=>
        {
            var pw=await Ask(owner,T("Восстановление записи","Відновлення запису","Recover entry"),T("Введите пароль архива, если он зашифрован. Иначе оставьте пустым.","Введіть пароль архіву, якщо він зашифрований. Інакше залиште порожнім.","Enter the archive password if encrypted. Otherwise leave empty."),true,false);
            if(pw is null)return;
            await Task.Run(()=>{foreach(var revision in selected){token.ThrowIfCancellationRequested();_session.Recover(revision,pw,token);}},token);
            _status.Text=T("Выбранные записи восстановлены","Вибрані записи відновлено","Selected entries recovered");
        });
    }
    private async Task EditAsync()
    {
        if(_busy||Owner is not { } owner)return;
        var selected=Selected();if(selected.Length!=1||selected[0].Document is null||selected[0].Conflict)return;
        var revision=selected[0];
        await RunAsync(async token=>
        {
            var result=await RecoveryEditDialog.Show(owner,revision,token);
            token.ThrowIfCancellationRequested();
            if(result is null)return;
            _session.Edit(revision,result);
            _status.Text=revision.EditedFields is null?T("Исходные поля восстановлены","Початкові поля відновлено","Original fields restored"):
                T("Рабочая копия изменена; исходный архив сохранён","Робочу копію змінено; початковий архів збережено","Working copy edited; original archive retained");
        });
    }
    private async Task ExportAsync()
    {
        if(_busy||Owner is not { } owner)return;
        var chosen=Selected();if(chosen.Length==0||chosen.Any(r=>r.Document is null||r.Conflict))return;
        if(chosen.Select(r=>r.Document!.DatabaseId).Distinct().Count()!=1||chosen.Select(r=>r.Document!.RecordId).Distinct().Count()!=chosen.Length||chosen.Select(r=>r.Document!.Entry.Uuid).Distinct().Count()!=chosen.Length)
        {_status.Text=T("Выберите одну редакцию каждой записи из одного источника.","Виберіть одну редакцію кожного запису з одного джерела.","Select one revision per entry from one source.");return;}
        await RunAsync(async token=>
        {
            var conflicts=await Task.Run(()=>_session.Conflicts(chosen,token),token);
            var choices=await RecoveryEditDialog.ChooseConflicts(owner,conflicts,token);
            token.ThrowIfCancellationRequested();if(choices is null)return;
            var file=await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions{Title=T("Новая KDBX","Нова KDBX","New KDBX"),SuggestedFileName="Recovered.kdbx",DefaultExtension="kdbx",FileTypeChoices=[new FilePickerFileType("KeePass KDBX"){Patterns=["*.kdbx"]}]});
            token.ThrowIfCancellationRequested();if(file is null)return;
            var path=file.TryGetLocalPath();if(path is null||File.Exists(path)||Directory.Exists(path))throw new KdbxArchiveWriteException("DestinationExists");
            var pw=await Ask(owner,T("Новый пароль KDBX","Новий пароль KDBX","New KDBX password"),T($"Будут сохранены только выбранные записи: {chosen.Length}. Исходная база не изменяется.",$"Буде збережено лише вибрані записи: {chosen.Length}. Початкова база не змінюється.",$"Only selected entries will be saved: {chosen.Length}. The original database is not modified."),true,true);
            if(pw is null)return;
            await Task.Run(()=>_session.Write(chosen,path,pw,token,choices),token);
            _status.Text=T("Новая KDBX создана и проверена","Нову KDBX створено й перевірено","New KDBX created and verified");
        });
    }
    private async Task RunAsync(Func<CancellationToken,Task> action)
    {
        if(_busy)return;
        _busy=true;using var source=new CancellationTokenSource();_work=source;UpdateActions();ActionStateChanged?.Invoke(true);
        try{await action(source.Token);}
        catch(OperationCanceledException){_status.Text=T("Отменено","Скасовано","Cancelled");}
        catch(KpcException e){_status.Text=T("Восстановление отклонено: ","Відновлення відхилено: ","Recovery refused: ")+e.Code;}
        catch(KdbxArchiveWriteException e){_status.Text=T("Запись KDBX отклонена: ","Запис KDBX відхилено: ","KDBX write refused: ")+e.Code;}
        catch(Exception e) when(e is not OutOfMemoryException){_status.Text=T("Операция не завершена","Операцію не завершено","Operation failed");}
        finally{_work=null;_busy=false;if(_clearPending){_clearPending=false;Clear();}else Refresh();ActionStateChanged?.Invoke(false);}
    }
    private static async Task<string?> Ask(Window owner,string title,string hint,bool password,bool confirm)
    {
        var window=new Window{Title=title,Width=440,SizeToContent=SizeToContent.Height,CanResize=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        PrintWindowIcons.Attach(window);AdaptiveViewport.LimitDialog(window);
        var body=new StackPanel{Margin=new Thickness(12),Spacing=8};window.Content=body;body.Children.Add(new TextBlock{Text=hint,TextWrapping=TextWrapping.Wrap});
        var pw=new TextBox{PasswordChar='●',IsVisible=password};var again=new TextBox{PasswordChar='●',IsVisible=confirm};body.Children.Add(pw);body.Children.Add(again);
        var warning=new TextBlock{TextWrapping=TextWrapping.Wrap};body.Children.Add(warning);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,Spacing=5,HorizontalAlignment=HorizontalAlignment.Right};
        var yes=PrintDialogButtons.Create(T("Продолжить","Продовжити","Continue"),"check");var no=PrintDialogButtons.Create(T("Отмена","Скасувати","Cancel"),"cancel");buttons.Children.Add(yes);buttons.Children.Add(no);body.Children.Add(buttons);
        yes.Click+=(_,_)=>{if(confirm&&(string.IsNullOrEmpty(pw.Text)||pw.Text!=again.Text)){warning.Text=T("Пароли должны совпадать и быть непустыми","Паролі мають збігатися й бути непорожніми","Passwords must match and be nonempty");return;}window.Close(pw.Text??"");};
        no.Click+=(_,_)=>window.Close(null);window.Closed+=(_,_)=>{pw.Text=again.Text="";};
        return await window.ShowDialog<string?>(owner);
    }
}
