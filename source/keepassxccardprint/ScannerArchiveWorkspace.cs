using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FluentIcons.Common;

namespace KeePassXCCardPrint;

internal sealed class ScannerArchiveWorkspace : Grid
{
    private readonly TextBlock _heading=new(){FontWeight=FontWeight.SemiBold,VerticalAlignment=VerticalAlignment.Center};
    private readonly Button[] _actions=[new(),new(),new()];
    private readonly Button[] _sections=[new(),new(),new()];
    private readonly TextBox _search=new(){IsEnabled=false};
    private readonly Button[] _operations=[new(),new(),new(),new()];
    private readonly TextBlock[] _counts=[new(),new(),new(),new()];
    private readonly TextBlock[] _columns=[new(),new(),new()];
    private readonly TextBlock _empty=new(){TextWrapping=TextWrapping.Wrap,TextAlignment=TextAlignment.Center,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
    private int _section;
    private static string T(string ru,string uk,string en)=>ScannerResultDialog.T(ru,uk,en);
    internal ScannerArchiveWorkspace()
    {
        RowDefinitions=new RowDefinitions("Auto,Auto,Auto,*,Auto");RowSpacing=5;MinHeight=0;
        var session=new StackPanel{Spacing=5};var title=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto")};title.Children.Add(_heading);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,Spacing=3};
        Icon[] glyphs=[Icon.FolderOpen,Icon.Save,Icon.DocumentOnePage];
        for(int i=0;i<_actions.Length;i++){var b=_actions[i];b.Classes.Add("preview-tool");b.Content=ActionIconVectors.Create(glyphs[i],16);b.IsEnabled=false;actions.Children.Add(b);}
        Grid.SetColumn(actions,1);title.Children.Add(actions);session.Children.Add(title);
        var counts=new Grid{ColumnDefinitions=new ColumnDefinitions("*,*,*,*"),ColumnSpacing=4};
        for(int i=0;i<_counts.Length;i++){_counts[i].TextWrapping=TextWrapping.Wrap;Grid.SetColumn(_counts[i],i);counts.Children.Add(_counts[i]);}
        session.Children.Add(counts);var card=new Border{Child=session};card.Classes.Add("settings-card");Children.Add(card);
        var sections=new StackPanel{Orientation=Orientation.Horizontal,Spacing=3};
        for(int i=0;i<_sections.Length;i++){int index=i;var b=_sections[i];b.Classes.Add("workspace-switch");b.MinWidth=84;b.Click+=(_,_)=>Select(index);sections.Children.Add(b);}
        Grid.SetRow(sections,1);Children.Add(sections);
        Grid.SetRow(_search,2);Children.Add(_search);
        var table=new Grid{RowDefinitions=new RowDefinitions("Auto,*"),MinHeight=0};
        var header=new Grid{ColumnDefinitions=new ColumnDefinitions("*,*,*"),ColumnSpacing=5};
        for(int i=0;i<_columns.Length;i++){Grid.SetColumn(_columns[i],i);header.Children.Add(_columns[i]);}
        var bar=new Border{Child=header,Padding=new Thickness(6,4)};bar.Classes.Add("table-header");table.Children.Add(bar);
        Grid.SetRow(_empty,1);table.Children.Add(_empty);Grid.SetRow(table,3);Children.Add(table);
        var operations=new StackPanel{Orientation=Orientation.Horizontal,Spacing=3};
        Icon[] operationIcons=[Icon.Database,Icon.Checkmark,Icon.Shield,Icon.Print];
        for(int i=0;i<_operations.Length;i++){var b=_operations[i];b.Classes.Add("preview-tool");b.Content=ActionIconVectors.Create(operationIcons[i],16);b.IsEnabled=false;operations.Children.Add(b);}
        Grid.SetRow(operations,4);Children.Add(operations);
        Localize();
    }
    private void Select(int index){_section=index;Localize();}
    internal void Localize()
    {
        _heading.Text=T("Архивный сеанс","Архівний сеанс","Archive session");
        string[] names=[T("Записи","Записи","Records"),T("Карточки","Картки","Cards"),T("Группы","Групи","Groups")];
        for(int i=0;i<3;i++)
        {
            _sections[i].Content=names[i];var classes=_sections[i].Classes;
            if(i==_section){if(!classes.Contains("representation-selected"))classes.Add("representation-selected");}
            else classes.Remove("representation-selected");
            _counts[i].Text=names[i]+": —";
        }
        _counts[3].Text=T("Восстановлено","Відновлено","Recovered")+": —";
        ToolTip.SetTip(_actions[0],T("Открыть сеанс","Відкрити сеанс","Open session"));
        ToolTip.SetTip(_actions[1],T("Сохранить сеанс","Зберегти сеанс","Save session"));
        ToolTip.SetTip(_actions[2],T("Новый сеанс","Новий сеанс","New session"));
        _search.PlaceholderText=T("Поиск…","Пошук…","Search…");
        string[] operationLabels=[T("Создать KDBX","Створити KDBX","Create KDBX"),T("Проверить комплектность","Перевірити комплектність","Check completeness"),T("Резервирование","Резервування","Redundancy"),T("Допечатать","Додрукувати","Reprint")];
        for(int i=0;i<_operations.Length;i++)ToolTip.SetTip(_operations[i],operationLabels[i]);
        _columns[0].Text=_section==0?T("Запись","Запис","Record"):_section==1?"ID":T("Название","Назва","Name");
        _columns[1].Text=_section==0?T("Фрагменты","Фрагменти","Fragments"):_section==1?T("Стороны","Сторони","Sides"):T("Защита","Захист","Protection");
        _columns[2].Text=T("Статус","Статус","Status");
        _empty.Text=T("Функционал в разработке","Функціонал у розробці","Feature in development");
    }
}
