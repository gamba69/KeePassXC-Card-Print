using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using FluentIcons.Common;

namespace KeePassXCCardPrint;

// Compact numeric field matching the template and mapping editors: 68 + 2 + 16 DIP.
// Keep uncommitted invalid text visible and reject it on Save rather than silently clamping it.
internal sealed class CompactIntegerField : Grid
{
    private readonly TextBox _box;
    private readonly RepeatButton _up,_down;
    private readonly int _minimum,_maximum;
    private int _lastValid;

    internal CompactIntegerField(string label,int minimum,int maximum,int value,string increase,string decrease)
    {
        if(minimum>maximum||value<minimum||value>maximum)throw new ArgumentOutOfRangeException(nameof(value));
        _minimum=minimum;_maximum=maximum;_lastValid=value;
        ColumnDefinitions=new ColumnDefinitions("68,16");ColumnSpacing=2;
        Width=86;Height=26;HorizontalAlignment=HorizontalAlignment.Left;VerticalAlignment=VerticalAlignment.Center;
        _box=new TextBox{Width=68,Height=26,MinHeight=0,VerticalContentAlignment=VerticalAlignment.Center,Text=value.ToString()};
        Avalonia.Automation.AutomationProperties.SetName(_box,label);
        ToolTip.SetTip(_box,$"{minimum} – {maximum}");Children.Add(_box);
        var arrows=new Grid{RowDefinitions=new RowDefinitions("13,13"),Width=16,Height=26};
        SetColumn(arrows,1);Children.Add(arrows);
        RepeatButton Arrow(Icon icon,string name,int direction)
        {
            var b=new RepeatButton{Width=16,Height=13,MinWidth=0,MinHeight=0,Padding=new Thickness(0),
                HorizontalContentAlignment=HorizontalAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center,
                CornerRadius=new CornerRadius(1),ClickMode=ClickMode.Press,Focusable=false,Delay=520,Interval=300,
                Content=ActionIconVectors.Create(icon,11)};
            b.Classes.Add("spinner-arrow");
            ToolTip.SetTip(b,name);Avalonia.Automation.AutomationProperties.SetName(b,label+": "+name);
            b.Click+=(_,_)=>Step(direction);return b;
        }
        _up=Arrow(Icon.ChevronUp,increase,1);_down=Arrow(Icon.ChevronDown,decrease,-1);
        arrows.Children.Add(_up);SetRow(_down,1);arrows.Children.Add(_down);
        _box.TextChanged+=(_,_)=>Refresh();
        _box.KeyDown+=(_,e)=>
        {
            if(e.Key is Key.Up or Key.Down){Step(e.Key==Key.Up?1:-1);e.Handled=true;}
        };
        Refresh();
    }
    internal int? Value
    {
        get=>int.TryParse(_box.Text,out int v)&&v>=_minimum&&v<=_maximum?v:null;
        set{_box.Text=value?.ToString()??"";Refresh();}
    }
    internal void FocusEditor()=>_box.Focus();
    private void Step(int direction)
    {
        // Invalid text can be recovered with a step from the last valid value.
        long next=(long)(Value??_lastValid)+direction;
        Value=(int)Math.Clamp(next,(long)_minimum,(long)_maximum);
    }
    private void Refresh()
    {
        if(Value is int value)
        {
            _lastValid=value;_box.Classes.Remove("invalid");
            _up.IsEnabled=value<_maximum;_down.IsEnabled=value>_minimum;
        }
        else
        {
            if(!_box.Classes.Contains("invalid"))_box.Classes.Add("invalid");
            _up.IsEnabled=_down.IsEnabled=true;
        }
    }
}
