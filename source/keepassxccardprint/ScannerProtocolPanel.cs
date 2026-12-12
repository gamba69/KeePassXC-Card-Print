using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FluentIcons.Common;
using KeePassXCCardPrint.Services;
using KeePassXCCardPrint.ViewModels;

namespace KeePassXCCardPrint;

// The three views remain separate, so switching pages does not reset scroll or
// selection. The panel itself is shared and its geometry is machine-local.
internal sealed class ScannerProtocolPanel : Border
{
    private const double LineHeight=18;
    private readonly ScannerProtocolLog _log=new();
    private readonly StackPanel[] _lines=[new(),new(),new()];
    private readonly ScrollViewer[] _scroll=[new(),new(),new()];
    private readonly Vector[] _offsets=new Vector[3];
    private readonly bool[] _restorePending=new bool[3];
    private readonly Grid _body=new(){MinHeight=0,ClipToBounds=true};
    private readonly Button _toggle=new(),_clear=new(),_copy=new();
    private readonly TextBlock _title=new(){VerticalAlignment=VerticalAlignment.Center,FontWeight=FontWeight.SemiBold};
    private readonly ContentControl _arrow=new(){VerticalAlignment=VerticalAlignment.Center};
    private readonly GridSplitter _splitter=new(){Height=6,ResizeDirection=GridResizeDirection.Rows,ResizeBehavior=GridResizeBehavior.PreviousAndNext,HorizontalAlignment=HorizontalAlignment.Stretch};
    private Grid? _root;
    private UiSettings _settings=new();
    private Action? _changed;
    private int _workspace;
    private string _language="";
    private bool _expanded=true;
    private double _desired=120;
    private static string T(string ru,string uk,string en)=>ScannerResultDialog.T(ru,uk,en);
    internal ScannerProtocolPanel()
    {
        Classes.Add("scanner-protocol");_splitter.Classes.Add("scanner-protocol-splitter");ClipToBounds=true;
        var root=new Grid{RowDefinitions=new RowDefinitions("Auto,*"),MinHeight=0};
        var header=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto,Auto"),ColumnSpacing=3,Margin=new Thickness(3,2)};
        var titleRow=new StackPanel{Orientation=Orientation.Horizontal,Spacing=6};
        titleRow.Children.Add(ActionIconVectors.Create(Icon.DocumentOnePage,14));titleRow.Children.Add(_title);titleRow.Children.Add(_arrow);
        _toggle.Content=titleRow;_toggle.HorizontalAlignment=HorizontalAlignment.Stretch;_toggle.HorizontalContentAlignment=HorizontalAlignment.Left;
        _toggle.Click+=(_,_)=>SetExpanded(!_expanded,true);header.Children.Add(_toggle);
        _copy.Classes.Add("preview-tool");_copy.Content=ActionIconVectors.Create(Icon.Copy,16);Grid.SetColumn(_copy,1);header.Children.Add(_copy);
        _clear.Classes.Add("preview-tool");_clear.Content=ActionIconVectors.Create(Icon.Delete,16);Grid.SetColumn(_clear,2);header.Children.Add(_clear);
        _clear.Click+=(_,_)=>Clear(_workspace);
        _copy.Click+=async (_,_)=>
        {
            // Explicit user action only; this journal contains no scanned data.
            if(TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)return;
            try{await clipboard.SetTextAsync(string.Join(Environment.NewLine,_log.Entries(_workspace).Select(e=>e.Line(_language))));}
            catch{/* clipboard failure must not disrupt scanning */}
        };
        root.Children.Add(header);Grid.SetRow(_body,1);root.Children.Add(_body);
        for(int i=0;i<3;i++)
        {
            var viewer=_scroll[i];viewer.Content=_lines[i];viewer.HorizontalScrollBarVisibility=ScrollBarVisibility.Auto;
            viewer.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;viewer.HorizontalContentAlignment=HorizontalAlignment.Left;
            viewer.Margin=new Thickness(5,1,5,3);viewer.IsVisible=i==0;_body.Children.Add(viewer);
        }
        Child=root;Localize();UpdateButtons();
    }
    private double AvailableHeight()
    {
        double height=_root?.Bounds.Height??0;
        return height>0?Math.Clamp(height-235,34,400):400;
    }
    internal void Attach(Grid root,Action changed)
    {
        _root=root;_changed=changed;Grid.SetRow(_splitter,2);root.Children.Add(_splitter);Grid.SetRow(this,3);root.Children.Add(this);
        root.SizeChanged+=(_,_)=>ApplyGeometry();
        _splitter.DragCompleted+=(_,_)=>Dispatcher.UIThread.Post(()=>
        {
            if(!_expanded||_root is null)return;
            _desired=ScannerProtocolLayout.NormalizeHeight(_root.RowDefinitions[3].ActualHeight);_settings.ScannerProtocolHeight=_desired;
            ApplyGeometry();_changed?.Invoke();
        },DispatcherPriority.Loaded);
        ApplyGeometry();
    }
    internal void Configure(UiSettings settings)
    {
        _settings=settings;_desired=ScannerProtocolLayout.NormalizeHeight(settings.ScannerProtocolHeight);SetExpanded(settings.ScannerProtocolExpanded,false);
    }
    private void ApplyGeometry()
    {
        if(_root is null)return;
        var row=_root.RowDefinitions[3];
        row.MinHeight=_expanded?Math.Min(80,AvailableHeight()):0;
        row.MaxHeight=_expanded?AvailableHeight():double.PositiveInfinity;
        row.Height=_expanded?new GridLength(Math.Min(_desired,AvailableHeight())):GridLength.Auto;
        _splitter.IsVisible=_expanded&&AvailableHeight()>=80;
    }
    private void SetExpanded(bool expanded,bool save)
    {
        RememberOffset(_workspace);_expanded=expanded;_body.IsVisible=expanded;
        _arrow.Content=ActionIconVectors.Create(expanded?Icon.ChevronDown:Icon.ChevronRight,14);
        ApplyGeometry();if(expanded)RestoreOffset(_workspace);
        if(save){_settings.ScannerProtocolExpanded=expanded;_changed?.Invoke();}
    }
    internal void Select(int workspace)
    {
        if(workspace==_workspace)return;
        RememberOffset(_workspace);_scroll[_workspace].IsVisible=false;_workspace=workspace;_scroll[workspace].IsVisible=true;
        UpdateButtons();if(_expanded)RestoreOffset(workspace);
    }
    private void RememberOffset(int workspace)
    {
        if(_expanded&&workspace==_workspace&&!_restorePending[workspace])_offsets[workspace]=_scroll[workspace].Offset;
    }
    private void RestoreOffset(int workspace)
    {
        if(_restorePending[workspace])return;_restorePending[workspace]=true;
        Dispatcher.UIThread.Post(()=>
        {
            _restorePending[workspace]=false;
            if(_expanded&&workspace==_workspace)_scroll[workspace].Offset=_offsets[workspace];
        },DispatcherPriority.Loaded);
    }
    internal void Localize()
    {
        string language=Localizer.ResolveLanguage(UiText.Language);
        if(_language==language)return;_language=language;
        _title.Text=T("Протокол","Протокол","Log");
        ToolTip.SetTip(_toggle,T("Свернуть / раскрыть протокол","Згорнути / розгорнути протокол","Collapse / expand log"));
        ToolTip.SetTip(_clear,T("Очистить текущий протокол","Очистити поточний протокол","Clear current log"));
        ToolTip.SetTip(_copy,T("Копировать текущий протокол","Копіювати поточний протокол","Copy current log"));
        RememberOffset(_workspace);
        for(int i=0;i<3;i++){_lines[i].Children.Clear();foreach(var entry in _log.Entries(i))_lines[i].Children.Add(Row(entry));}
        if(_expanded)RestoreOffset(_workspace);
    }
    private static readonly FontFamily Mono=new("Consolas, monospace");
    private Control Row(ProtocolEntry e)
    {
        var row=new StackPanel{Orientation=Orientation.Horizontal,Spacing=6,Height=LineHeight};
        var time=new TextBlock{Text=e.Time.ToString("HH:mm:ss"),FontFamily=Mono,FontSize=11,Width=58,VerticalAlignment=VerticalAlignment.Center};time.Classes.Add("scanner-protocol-muted");row.Children.Add(time);
        var level=new TextBlock{Text=e.LevelText,FontFamily=Mono,FontSize=11,Width=36,VerticalAlignment=VerticalAlignment.Center};
        if(e.Level==ProtocolLevel.Info)level.Classes.Add("scanner-protocol-muted");else level.Foreground=new SolidColorBrush(Color.Parse(e.Level==ProtocolLevel.Warn?"#C58A24":"#D65050"));
        row.Children.Add(level);
        row.Children.Add(new SelectableTextBlock{Text=e.Text(_language)+(e.Count>1?$" ×{e.Count}":""),FontFamily=Mono,FontSize=11,TextWrapping=TextWrapping.NoWrap,VerticalAlignment=VerticalAlignment.Center});
        return row;
    }
    internal void Add(int workspace,ProtocolLevel level,string ru,string uk,string en)
    {
        RememberOffset(workspace);
        bool inserted=_log.Add(workspace,new ProtocolEntry(DateTime.Now,Environment.TickCount64,level,ru,uk,en));
        var children=_lines[workspace].Children;
        if(!inserted&&children.Count>0)children.RemoveAt(0);
        children.Insert(0,Row(_log.Entries(workspace)[0]));
        if(children.Count>ScannerProtocolLog.Capacity)children.RemoveAt(children.Count-1);
        if(inserted&&_offsets[workspace].Y>1)_offsets[workspace]=new Vector(_offsets[workspace].X,_offsets[workspace].Y+LineHeight);
        if(_expanded&&workspace==_workspace)RestoreOffset(workspace);
        if(workspace==_workspace)UpdateButtons();
    }
    private void UpdateButtons()=>_clear.IsEnabled=_copy.IsEnabled=_log.Entries(_workspace).Count>0;
    private void Clear(int workspace)
    {
        _log.Clear(workspace);_lines[workspace].Children.Clear();_offsets[workspace]=default;
        if(workspace==_workspace){UpdateButtons();if(_expanded)RestoreOffset(workspace);}
    }
    internal void ClearAll(){for(int i=0;i<3;i++)Clear(i);}
}
