using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FluentIcons.Avalonia;
using FluentIcons.Common;

namespace KeePassXCCardPrint;

// Shared presentation for sortable columns. A transparent, fixed-size glyph
// slot preserves text position when the active column or direction changes.
internal sealed class SortableTableHeader
{
    internal Button Button { get; }
    private readonly FluentIcon _arrow;

    internal SortableTableHeader(string title,bool numeric=false)
    {
        var content=new Grid
        {
            ColumnDefinitions=new ColumnDefinitions("*,12"),ColumnSpacing=2,
            HorizontalAlignment=numeric?HorizontalAlignment.Right:HorizontalAlignment.Left,
            VerticalAlignment=VerticalAlignment.Center,ClipToBounds=true
        };
        var label=new TextBlock
        {
            Text=title,FontSize=11,
            TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis,
            TextAlignment=numeric?TextAlignment.Right:TextAlignment.Left,
            VerticalAlignment=VerticalAlignment.Center
        };
        label.Classes.Add("table-sort-label");Grid.SetColumn(label,0);content.Children.Add(label);
        _arrow=ActionIconVectors.Create(Icon.ChevronUp,12);
        _arrow.Opacity=0;_arrow.IsHitTestVisible=false;
        Grid.SetColumn(_arrow,1);content.Children.Add(_arrow);
        Button=new Button
        {
            // Local transparent chrome is immune to the global Button hover/pressed styles.
            Background=Brushes.Transparent,BorderBrush=Brushes.Transparent,BorderThickness=new Avalonia.Thickness(0),
            Content=content,HorizontalAlignment=HorizontalAlignment.Stretch,
            VerticalAlignment=VerticalAlignment.Stretch,
            HorizontalContentAlignment=HorizontalAlignment.Stretch,
            VerticalContentAlignment=VerticalAlignment.Center
        };
        Button.Classes.Add("table-sort");
        Avalonia.Automation.AutomationProperties.SetName(Button,title);
        ToolTip.SetTip(Button,title);
    }

    internal void SetSort(bool active,bool descending)
    {
        _arrow.Icon=descending?Icon.ChevronDown:Icon.ChevronUp;
        _arrow.Opacity=active?1:0;
    }
}
