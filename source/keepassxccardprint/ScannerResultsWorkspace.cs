using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using FluentIcons.Common;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint;

internal sealed class ScannerResultsWorkspace : Grid
{
    private readonly ScannerResultStore _store=new();
    private readonly ListBox _list=new(){SelectionMode=SelectionMode.Single,MinHeight=0,BorderThickness=new Thickness(0)};
    private readonly TextBlock _heading=new(){FontWeight=FontWeight.SemiBold,VerticalAlignment=VerticalAlignment.Center};
    private readonly TextBlock _empty=new(){TextWrapping=TextWrapping.Wrap,TextAlignment=TextAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8)};
    private readonly ContentControl _detail=new(){HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch,MinHeight=0};
    private readonly Button _remove=new(),_clear=new();
    private ScannerResultDialog.ResultPanel? _panel;
    private ScannerResultEntry? _selected;
    private Window? _owner;
    private UiSettings _settings=new();
    private bool _detailsVisible,_changing,_actionBusy;
    private string _language="";
    internal Action<bool,int>? UserEvent {get;set;}
    internal bool Contains(ScannerPayload payload)=>_store.Items.Any(x=>x.Id==payload.Fingerprint);
    internal Action<bool>? ActionStateChanged {get;set;}
    private static string T(string ru,string uk,string en)=>ScannerResultDialog.T(ru,uk,en);
    internal ScannerResultsWorkspace()
    {
        RowDefinitions=new RowDefinitions("Auto,115,6,*");RowSpacing=4;MinHeight=0;
        var top=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto,Auto"),ColumnSpacing=3};
        top.Children.Add(_heading);
        foreach(var b in new[]{_remove,_clear})b.Classes.Add("preview-tool");
        _remove.Content=ActionIconVectors.Create(Icon.Delete,16);_clear.Content=ActionIconVectors.Create(Icon.Dismiss,16);
        Grid.SetColumn(_remove,1);top.Children.Add(_remove);Grid.SetColumn(_clear,2);top.Children.Add(_clear);Children.Add(top);
        _list.Classes.Add("mapping-list");_list.Classes.Add("scanner-results-list");
        RowDefinitions[1].MinHeight=65;RowDefinitions[3].MinHeight=70;
        ScrollViewer.SetHorizontalScrollBarVisibility(_list,ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(_list,ScrollBarVisibility.Auto);
        _list.ItemsSource=_store.Items;
        var listHost=new Grid();listHost.Children.Add(_list);listHost.Children.Add(_empty);Grid.SetRow(listHost,1);Children.Add(listHost);
        var splitter=new GridSplitter{ResizeDirection=GridResizeDirection.Rows,ResizeBehavior=GridResizeBehavior.PreviousAndNext,HorizontalAlignment=HorizontalAlignment.Stretch};
        splitter.Classes.Add("scanner-results-splitter");Grid.SetRow(splitter,2);Children.Add(splitter);
        Grid.SetRow(_detail,3);Children.Add(_detail);
        _list.SelectionChanged+=(_,_)=>{if(!_changing){_selected=_list.SelectedItem as ScannerResultEntry;RenderDetails();RefreshState();}};
        _remove.Click+=(_,_)=>{if(!_actionBusy&&_selected is not null){RemoveSelected();UserEvent?.Invoke(true,1);}};
        _clear.Click+=(_,_)=>{if(!_actionBusy&&_store.Items.Count>0){int count=_store.Items.Count;Clear();UserEvent?.Invoke(false,count);}};
        Localize();RefreshState();
    }
    internal void Configure(Window? owner,UiSettings settings){_owner=owner;_settings=settings;}
    internal void Localize()
    {
        string language=KeePassXCCardPrint.ViewModels.Localizer.ResolveLanguage(UiText.Language);
        if(_language==language)return;_language=language;
        _heading.Text=T("Распознанные QR-коды","Розпізнані QR-коди","Recognized QR codes");
        _empty.Text=T("Ожидание QR-кода","Очікування QR-коду","Waiting for a QR code");
        ToolTip.SetTip(_remove,T("Удалить выбранный результат","Видалити вибраний результат","Remove selected result"));
        ToolTip.SetTip(_clear,T("Очистить список результатов","Очистити список результатів","Clear results"));
        _list.ItemTemplate=new FuncDataTemplate<ScannerResultEntry>((entry,_)=>
        {
            if(entry is null)return new TextBlock();
            var row=new Grid{ColumnDefinitions=new ColumnDefinitions("Auto,Auto,*"),ColumnSpacing=8,Margin=new Thickness(5,2)};
            row.Children.Add(new TextBlock{Text=entry.Captured.ToString("HH:mm:ss"),VerticalAlignment=VerticalAlignment.Center});
            var glyph=ActionIconVectors.Create(entry.Payload.Kind switch{ScannerKind.Totp=>Icon.Clock,ScannerKind.Passkey=>Icon.Key,ScannerKind.Url=>Icon.Link,_=>Icon.DocumentOnePage},16);
            Grid.SetColumn(glyph,1);row.Children.Add(glyph);
            string label=entry.Payload.Kind switch{ScannerKind.Text=>T("Текст","Текст","Text"),ScannerKind.Binary=>T("Бинарные данные","Двійкові дані","Binary data"),_=>entry.Payload.Label};
            // Use only the same issuer/RP/domain metadata already visible in details; no payload, account or key in the list.
            string description=entry.Payload.Kind switch
            {
                ScannerKind.Totp=>entry.Payload.Issuer,
                ScannerKind.Passkey=>entry.Payload.Rp,
                ScannerKind.Url when Uri.TryCreate(entry.Payload.Text,UriKind.Absolute,out var uri)=>uri.Host,
                ScannerKind.Text or ScannerKind.Binary=>entry.Payload.Bytes.Length+" B",
                ScannerKind.Calibration=>entry.Payload.Calibration?.Caption(UiText.Language)??"",
                _=>""
            };
            var text=new TextBlock{Text=label+(description.Length>0?" · "+description:""),VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};Grid.SetColumn(text,2);row.Children.Add(text);return row;
        });
        if(!_actionBusy)RenderDetails();
    }
    internal bool Remember(ScannerPayload payload,ScannerQrQuality? quality,long? ms,bool select)
    {
        _changing=true;
        try
        {
            var entry=_store.Remember(payload,quality,ms);if(entry is null)return false;
            if(select||_selected is null)_selected=entry;
            _list.SelectedItem=_selected;
        }
        finally{_changing=false;RefreshState();}
        if(_detailsVisible&&(_panel is null||select))RenderDetails();
        return true;
    }
    internal void SetDetailsVisible(bool visible)
    {
        if(_detailsVisible==visible)return;_detailsVisible=visible;RenderDetails();
    }
    private void RefreshState()
    {
        _empty.IsVisible=_store.Items.Count==0;_remove.IsEnabled=!_actionBusy&&_selected is not null;_clear.IsEnabled=!_actionBusy&&_store.Items.Count>0;
        _list.IsEnabled=!_actionBusy;
    }
    private void DropPanel(){_detail.Content=null;_panel?.Dispose();_panel=null;}
    private void RenderDetails()
    {
        DropPanel();
        if(!_detailsVisible||_selected is not { } entry||_owner is not { } owner)return;
        var copy=entry.Payload.Copy();
        try
        {
            _panel=ScannerResultDialog.CreatePanel(owner,copy,_settings,entry.Quality,entry.Milliseconds,busy=>
            {
                _actionBusy=busy;RefreshState();ActionStateChanged?.Invoke(busy);
            });
            _detail.Content=_panel.Content;
        }
        catch{copy.Dispose();throw;}
    }
    private void RemoveSelected()
    {
        if(_actionBusy||_selected is not { } entry)return;
        DropPanel();_changing=true;
        try
        {
            int index=_store.Items.IndexOf(entry);_store.Remove(entry);
            _selected=_store.Items.Count==0?null:_store.Items[Math.Clamp(index,0,_store.Items.Count-1)];_list.SelectedItem=_selected;
        }
        finally{_changing=false;RefreshState();}
        RenderDetails();
    }
    internal void Clear()
    {
        DropPanel();_changing=true;
        try{_selected=null;_list.SelectedItem=null;_store.Clear();}
        finally{_changing=false;RefreshState();}
    }
}
