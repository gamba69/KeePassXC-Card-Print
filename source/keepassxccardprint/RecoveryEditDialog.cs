using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using KeePassXCCardPrint.Archive;
using KeePassXCCardPrint.Models;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint;

internal static class RecoveryEditDialog
{
    private static string T(string ru,string uk,string en)=>ScannerResultDialog.T(ru,uk,en);
    private static Window Dialog(string title,double height=510)
    {
        var window=new Window{Title=title,Width=600,Height=height,MinWidth=350,MinHeight=260,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        PrintWindowIcons.Attach(window);AdaptiveViewport.LimitDialog(window);return window;
    }
    private static TextBlock Text(string value)=>new(){Text=value,TextWrapping=TextWrapping.Wrap};
    internal static async Task<ArchiveField[]?> Show(Window owner,KpcRecoverySession.Revision revision,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();var original=revision.Document!.Entry.Fields;
        var protectedNames=original.Where(f=>f.IsProtected).Select(f=>f.Name).ToHashSet(StringComparer.Ordinal);
        var draft=revision.WorkingFields.ToList();
        var window=Dialog(T("Восстановленная запись","Відновлений запис","Recovered entry"));
        var root=new DockPanel{Margin=new Thickness(12)};window.Content=root;
        var buttons=new WrapPanel{Orientation=Orientation.Horizontal};
        var apply=PrintDialogButtons.Create(T("Применить","Застосувати","Apply"),"check");
        var reset=PrintDialogButtons.Create(T("Исходные поля","Початкові поля","Original fields"),"cancel");
        var cancel=PrintDialogButtons.Create(T("Отмена","Скасувати","Cancel"),"cancel");
        foreach(var b in new[]{apply,reset,cancel}){b.Margin=new Thickness(0,5,5,0);buttons.Children.Add(b);}
        DockPanel.SetDock(buttons,Dock.Bottom);root.Children.Add(buttons);
        var body=new StackPanel{Spacing=7};root.Children.Add(new ScrollViewer{Content=body});
        body.Children.Add(Text(T("Рабочая копия. Исходные QR, UUID, история, вложения и прочие свойства не меняются.","Робоча копія. Початкові QR, UUID, історія, вкладення та інші властивості не змінюються.","Working copy. Original QR data, UUID, history, attachments and other properties remain unchanged.")));
        var fields=new ComboBox{HorizontalAlignment=HorizontalAlignment.Stretch};body.Children.Add(fields);
        var reveal=new CheckBox{Content=T("Показать и редактировать значение","Показати й редагувати значення","Reveal and edit value"),IsChecked=false};body.Children.Add(reveal);
        var value=new TextBox{AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=110,MaxHeight=180,IsVisible=false};body.Children.Add(value);
        var protection=new CheckBox{Content=T("Защищённое поле","Захищене поле","Protected field")};body.Children.Add(protection);
        var addName=new TextBox{PlaceholderText=T("Имя нового поля","Назва нового поля","New field name"),MaxLength=1024};
        var add=PrintDialogButtons.Create(T("Добавить поле","Додати поле","Add field"),"check");
        body.Children.Add(addName);body.Children.Add(add);
        var notice=Text("");notice.Classes.Add("hint");body.Children.Add(notice);
        bool updating=false;int active=-1;
        void Load(int index)
        {
            updating=true;
            try
            {
                active=index;reveal.IsChecked=false;value.Text="";value.IsVisible=false;
                bool has=index>=0&&index<draft.Count;reveal.IsEnabled=has;
                protection.IsEnabled=has&&!protectedNames.Contains(draft[index].Name);
                protection.IsChecked=has&&draft[index].IsProtected;
            }
            finally{updating=false;}
        }
        void SetFields(int index)
        {
            updating=true;fields.ItemsSource=draft.Select(f=>f.Name).ToArray();fields.SelectedIndex=index;updating=false;Load(index);
        }
        fields.SelectionChanged+=(_,_)=>{if(!updating)Load(fields.SelectedIndex);};
        reveal.IsCheckedChanged+=(_,_)=>
        {
            if(updating||active<0||active>=draft.Count)return;
            updating=true;
            try{value.Text=reveal.IsChecked==true?draft[active].Value:"";value.IsVisible=reveal.IsChecked==true;}
            finally{updating=false;}
        };
        void SaveField()
        {
            if(updating||active<0||active>=draft.Count)return;
            var previous=draft[active];draft[active]=new ArchiveField{Name=previous.Name,
                Value=reveal.IsChecked==true?value.Text??"":previous.Value,
                IsProtected=protection.IsChecked==true||protectedNames.Contains(previous.Name)};
        }
        value.TextChanged+=(_,_)=>{if(reveal.IsChecked==true)SaveField();};
        protection.IsCheckedChanged+=(_,_)=>SaveField();
        add.Click+=(_,_)=>
        {
            string name=addName.Text??"";
            if(string.IsNullOrWhiteSpace(name)||draft.Any(f=>f.Name==name)||draft.Count>=KpcLimits.MaxCollection)
            {notice.Text=T("Имя должно быть непустым и уникальным","Назва має бути непорожньою й унікальною","Field name must be nonempty and unique");return;}
            draft.Add(new ArchiveField{Name=name,Value="",IsProtected=true});addName.Text="";notice.Text="";SetFields(draft.Count-1);
        };
        apply.Click+=(_,_)=>
        {
            SaveField();
            try{if(!KpcRecoveryEdits.Same(original,draft))_=KpcRecoveryEdits.Size(draft);window.Close(draft.ToArray());}
            catch(KpcException){notice.Text=T("Некорректные поля или превышен лимит рабочей копии","Некоректні поля або перевищено ліміт робочої копії","Invalid fields or working-copy limit exceeded");}
        };
        reset.Click+=(_,_)=>{draft=original.ToList();SetFields(draft.Count>0?0:-1);notice.Text=T("Нажмите «Применить», чтобы вернуть исходные поля","Натисніть «Застосувати», щоб повернути початкові поля","Apply to restore the original fields");};
        cancel.Click+=(_,_)=>window.Close(null);
        window.Closed+=(_,_)=>{updating=true;value.Text="";addName.Text="";fields.ItemsSource=null;draft.Clear();};
        SetFields(draft.Count>0?0:-1);
        var result=await window.ShowDialog<ArchiveField[]?>(owner);token.ThrowIfCancellationRequested();return result;
    }
    internal static async Task<IReadOnlyDictionary<(bool Icon,Guid Id),Guid>?> ChooseConflicts(Window owner,IReadOnlyList<KpcRecoveryConflict> conflicts,CancellationToken token)
    {
        var choices=new Dictionary<(bool Icon,Guid Id),Guid>();
        for(int i=0;i<conflicts.Count;i++)
        {
            token.ThrowIfCancellationRequested();var conflict=conflicts[i];
            var window=Dialog(T("Разрешение конфликта","Розв'язання конфлікту","Resolve conflict")+$" {i+1}/{conflicts.Count}",420);
            var root=new DockPanel{Margin=new Thickness(12)};window.Content=root;
            var buttons=new StackPanel{Orientation=Orientation.Horizontal,Spacing=5,HorizontalAlignment=HorizontalAlignment.Right};
            var yes=PrintDialogButtons.Create(T("Выбрать","Вибрати","Choose"),"check");yes.IsEnabled=false;
            var no=PrintDialogButtons.Create(T("Отмена","Скасувати","Cancel"),"cancel");buttons.Children.Add(yes);buttons.Children.Add(no);
            DockPanel.SetDock(buttons,Dock.Bottom);root.Children.Add(buttons);
            var body=new StackPanel{Spacing=7};root.Children.Add(new ScrollViewer{Content=body});
            body.Children.Add(Text((conflict.Icon?T("Иконка","Іконка","Icon"):T("Группа","Група","Group"))+" · "+conflict.Id.ToString("N")));
            body.Children.Add(Text(T("Выберите, из какой записи взять свойства целиком. Для группы также выбирается её родитель. Исходные редакции не изменяются.","Виберіть, з якого запису взяти властивості цілком. Для групи також вибирається її батьківська група. Початкові редакції не змінюються.","Choose which entry supplies the complete properties. For a group this includes its parent. Original revisions are not modified.")));
            var list=new ListBox{SelectionMode=SelectionMode.Single,MinHeight=100,MaxHeight=230};list.Classes.Add("mapping-list");
            foreach(var candidate in conflict.Candidates)list.Items.Add(new ListBoxItem{Content=Text(candidate.Caption),Tag=candidate.RecordId});
            body.Children.Add(list);list.SelectionChanged+=(_,_)=>yes.IsEnabled=list.SelectedItem is ListBoxItem;
            yes.Click+=(_,_)=>{if(list.SelectedItem is ListBoxItem{Tag:Guid id})window.Close(id);};no.Click+=(_,_)=>window.Close(null);
            var chosen=await window.ShowDialog<Guid?>(owner);token.ThrowIfCancellationRequested();if(chosen is null)return null;
            choices.Add((conflict.Icon,conflict.Id),chosen.Value);
        }
        return choices;
    }
}
