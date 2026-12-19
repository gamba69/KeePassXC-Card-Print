using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FlashCap;
using FlashCap.Devices;
using FluentIcons.Common;
using KeePassXCCardPrint.Services;
using SkiaSharp;

namespace KeePassXCCardPrint;

public sealed partial class ScannerView : UserControl
{
    private readonly Canvas _surface = new() { Background = Brushes.Transparent, ClipToBounds = true };
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock _placeholder = new() { TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center, Margin = new Thickness(20) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _diagnosticsText = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11 };
    private readonly TextBlock _settingsTitle = new() { FontSize = 14, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _sourceLabel = new(), _resolutionLabel = new(), _sensitivityLabel = new(), _timeoutLabel = new();
    private readonly RadioButton _cameraSource = new(){GroupName="ScannerInput"}, _fileSource = new(){GroupName="ScannerInput"}, _clipboardSource = new(){GroupName="ScannerInput"};
    private readonly Grid _cameraActions = new(){ColumnDefinitions=new ColumnDefinitions("*,Auto"),ColumnSpacing=6,HorizontalAlignment=HorizontalAlignment.Stretch};
    private readonly WrapPanel _fileActions = new(), _clipboardActions = new();
    private ScannerInputKind _inputKind=ScannerInputKind.Camera;
    private readonly Button _clearRegion = new(), _network = new();
    private readonly TextBlock _networkStatus=new(){TextWrapping=TextWrapping.Wrap};
    private readonly ContentControl _networkProtection=new(){IsVisible=false,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,1,5,0)};
    private readonly StackPanel _sourceOverview=new(){Spacing=3};
    private readonly StackPanel _sourceLayout=new(){Spacing=8};
    private readonly TextBlock _transportText=new(){TextWrapping=TextWrapping.Wrap,FontSize=11,VerticalAlignment=VerticalAlignment.Center};
    private readonly Grid _transportStatus=new(){ColumnDefinitions=new ColumnDefinitions("Auto,*"),ColumnSpacing=4,MaxWidth=210,IsVisible=false};
    private readonly StackPanel _sourceOptions=new(){Spacing=5};
    private string? _streamCodec;
    private string? _codecProfileKey;
    private readonly TextBlock _sourceTitle=new(){FontWeight=FontWeight.SemiBold,TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock _sourceInfo=new(){TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock _networkTechnical=new(){TextWrapping=TextWrapping.Wrap,FontSize=11};
    private readonly Button _decoderDiagnostics=new();
    private readonly ContentControl _optimizationStatus=new(){IsVisible=false,VerticalAlignment=VerticalAlignment.Center};
    private volatile bool _calibrationDialogOpen;
    private int _optimizationVisual=-1;
    private readonly ProgressBar _sourceProgress=new(){IsIndeterminate=true,Height=3,IsVisible=false};
    private readonly ContentControl _sourceIcon=new(){VerticalAlignment=VerticalAlignment.Top};
    private sealed record CameraChoice(string Key,string Name,string Protocol,int LocalIndex,NetworkCameraProfile? Profile)
    { public override string ToString()=>Name+" · "+Protocol; }
    private List<NetworkCameraProfile> _profiles=[];
    private CameraChoice? SelectedCamera=>_devices.SelectedItem as CameraChoice;
    private NetworkCameraProfile? SelectedProfile=>SelectedCamera?.Profile;
    private int LocalIndex=>SelectedCamera?.LocalIndex??-1;
    private bool _networkEnded,_profileStoreOk=true;
    private string _staticSource="",_sourceError="";
    private double? _networkDecodeMs;
    private int _networkWidth,_networkHeight;
    private NetworkCameraSample? _decoderStreamSample;
    private (Icon Icon,string Color)? _sourceIconState;
    private volatile bool _keepPreview;
    private ScannerWorkspaceState Workspace=>ScannerWorkspace.Resolve(_cameraLive,NetworkLive,_networkEnded,_networkState,_frozen,_pdf is not null,_bitmap is not null,_textSource);
    private bool StaticSource=>Workspace is ScannerWorkspaceState.Image or ScannerWorkspaceState.Pdf or ScannerWorkspaceState.Text;
    private bool NetworkFailed=>Workspace==ScannerWorkspaceState.NetworkFailed;
    private CancellationTokenSource? _networkCancel;
    private Task? _networkTask;
    private readonly CameraShutdown _cameraShutdown=new();
    private LiveVideoSetup.Session? _liveSetup;
    private string _networkDetail="";
    private NetworkCameraState _networkState=NetworkCameraState.Stopped;
    private string _networkProtocol="",_networkEngine="",_networkFormat="";
    private int _networkRetries,_networkTelemetryPending;
    private long _networkLastTelemetry;
    private bool _networkTls;
    private bool NetworkLive=>_networkCancel is not null;
    private readonly ScannerDashboard _dashboard;
    private readonly Border _diagnosticCard;
    private volatile ScannerSearchRegion? _searchRegion;
    private ScannerSearchRegion? _dragRegion;
    private Point? _regionStart;
    private bool _selectingRegion, _shownAnalyzed;
    private readonly ComboBox _sensitivity = new() { MinWidth = 160 };
    private readonly Button _rescan = new(), _freeze = new(), _probeControls = new();
    private readonly TextBlock _controlStatus = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11 };
    private readonly StackPanel _hardware = new() { Spacing = 3 };
    private readonly WrapPanel _hardwareRows = new();
    private readonly object _sampleGate = new();
    private ScannerPixels? _bestPixels, _latestPixels, _displayPixels;
    private byte[] _thumbnail = [];
    private ScannerImageQuality? _quality, _bestQuality, _latestQuality, _analyzedQuality;
    private int _sampleCount, _freezeEpoch, _selectedBurstCount;
    private long _burstStarted, _latestSampleAt;
    private string? _cameraIdentity;
    private ScannerCameraProperty? _focusControl, _exposureControl;
    private bool _hardwareProbed, _hardwareError;
    private volatile bool _frozen;
    private ScanDiagnostics? _diagnostics;
    private volatile ScannerSensitivity _scanSensitivity = ScannerSensitivity.Adaptive;
    private readonly object _recognitionModeGate=new();
    private int _scanSequence;
    private long _lastPreview, _bestSampleAt;
    private long _lastRecognitionCompletedAt;
    private readonly object _previewGate=new();
    private readonly VideoStreamJournal _videoJournal=new();
    private readonly Button _videoDiagnostics=new();
    private VideoStreamJournal.Session? _videoSession;
    private readonly DispatcherTimer _videoRatesTimer=new(){Interval=TimeSpan.FromSeconds(1)};
    private string VideoRatesText()
    {
        var rates=_videoJournal.Rates;
        return $"{rates.Receive:F1} / {rates.Recognition:F1} FPS";
    }
    private VideoStreamDiagnosticsDialog? _videoDiagnosticsWindow;
    private bool _previewPending;
    private PendingPreview? _waitingPreview;
    private bool _displayPending;
    private PendingDisplay? _waitingDisplay;
    private sealed record PendingDisplay(ScannerPixels Pixels,int Generation,int Epoch,long ReceivedAt,long ReceivedTimestamp,VideoFrameTiming? Timing=null):IDisposable
    {
        internal SKBitmap? ScaledPreview;
        public void Dispose()
        {
            try{if(ScaledPreview is { } preview){ScaledPreview=null;ScannerPixels.ClearAndDispose(preview);}}
            finally{Pixels.Dispose();}
        }
    }
    private sealed record QualityReport(ScannerImageQuality Quality,int Generation,int Epoch,long At);
    private sealed record RecognitionMiss(ScanDiagnostics Diagnostics,ScannerImageQuality Quality,int Burst,int Generation,int Epoch,int Sequence);
    private bool _qualityPending,_missPending;
    private PendingDisplay? _waitingQuality;
    private QualityReport? _qualityReport,_shownQualityReport;
    private RecognitionMiss? _waitingMiss;
    private int _appliedRecognitionSequence=-1;
    private int _appliedRecognitionGeneration=-1,_appliedRecognitionEpoch=-1;
    private sealed record PendingPreview(ScannerPixels? Pixels,byte[]? Bytes,int Generation,int Epoch,long ReceivedAt,long ReceivedTimestamp):IDisposable
    {
        public void Dispose(){Pixels?.Dispose();if(Bytes is not null)CryptographicOperations.ZeroMemory(Bytes);}
    }
    private readonly TextBlock _pageText = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox _devices = new() { MinWidth = 90, MaxWidth = 360 };
    private readonly ComboBox _modes = new() { MinWidth = 130, MaxWidth = 300 };
    private readonly CheckBox _all = new(), _sound = new(), _hide = new();
    private readonly ComboBox _timeout = new();
    private readonly StackPanel _cameraSettings;
    private readonly WrapPanel _pdfOptions = new();
    private readonly Button _camera = new(), _file = new(), _paste = new(), _clear = new(), _prev = new(), _next = new(), _rotate = new(), _zoomIn = new(), _zoomOut = new(), _fit = new();
    private bool? _scannerFitPresetShown;
    private bool _scannerActualPreset;
    private bool ScannerFitPresetActive => !_scannerActualPreset && Math.Abs(_zoom-1)<1e-6;
    private readonly Button _previewHelp = new();
    private readonly TextBlock _zoomCaption = new(){Text="—",FontSize=11,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center,TextAlignment=TextAlignment.Center,MinWidth=44};
    private readonly StackPanel _zoomTools = new(){Orientation=Orientation.Horizontal,Spacing=2,Margin=new Thickness(0,0,5,3),IsVisible=false};
    private readonly StackPanel _zoomPresets = new(){Orientation=Orientation.Horizontal,Spacing=2,Margin=new Thickness(0,0,5,3),IsVisible=false};
    private readonly StackPanel _viewTransformGroup = new(){IsVisible=false};
    private readonly StackPanel _viewZoomGroup = new(){IsVisible=false};
    private readonly StackPanel _viewRecognitionGroup = new(){IsVisible=false};
    private UiSettings _settings = new();
    private Action? _preferencesChanged;
    private CaptureDeviceDescriptor[] _descriptors = [];
    private CaptureDevice? _capture;
    private ScannerPdf? _pdf;
    private Bitmap? _bitmap;
    private List<ScannerHit> _hits = [];
    private readonly List<(Rect Rect, ScannerHit Hit)> _regions = [];
    private readonly ScannerRecognitionPresence _presence = new();
    private readonly ScannerResultsWorkspace _results = new();
    private readonly Button[] _workspaceButtons = [new(),new(),new()];
    private readonly Grid _workspaceBody = new(){MinHeight=0};
    private readonly TextBlock _workspaceTransport = new(){FontSize=11,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Right,TextTrimming=TextTrimming.CharacterEllipsis,IsVisible=false};
    private Control? _cameraWorkspace;
    private ScannerArchiveWorkspace? _archiveWorkspace;
    private int _workspaceIndex;
    private Window? _workspaceOwner;
    private int _generation, _pending, _page, _rotation;
    private double _zoom = 1;
    private NetworkCameraProfile? _cameraPreviewProfile;
    private bool _cameraPreviewDirty;
    private readonly DispatcherTimer _cameraPreviewSave=new(){Interval=TimeSpan.FromMilliseconds(350)};
    private readonly VideoPreviewTarget _videoPreviewTarget=new();
    private PendingDisplay? _waitingPresentation;
    private readonly VideoPresentationClock _presentationClock=new();
    private readonly ScannerLiveSearch _liveSearch=new();
    private bool _presentationPending;
    private volatile bool _active, _modal, _cameraLive;
    private volatile bool _busy;
    private bool _configuring, _textSource;
    private Window? Owner => TopLevel.GetTopLevel(this) as Window;
    private static string T(string ru, string uk, string en) => ScannerResultDialog.T(ru, uk, en);

    internal Control PreviewContent { get; }
    private bool _cameraOpening;
    private IPointer? _regionPointer;
    private Point _regionViewStart;
    private int _regionGeneration;
    private bool _regionMoved;
    private readonly Cursor _regionCursor=new(StandardCursorType.Cross);
    private IPointer? _previewPanPointer;
    private Point _previewPanStart;
    private Vector _previewPanOffset;
    private bool _previewPanMoved;
    private int _previewPanGeneration;
    private (Point ImageFraction, Point ViewPoint, int Generation)? _previewZoomAnchor;

    private void UpdateRegionCursor(KeyModifiers modifiers)
    {
        _surface.Cursor=_active&&(_selectingRegion||(_surface.IsPointerOver&&_bitmap is not null&&
            (modifiers&KeyModifiers.Control)!=0))?_regionCursor:null;
    }

    private void CancelRegionGesture()
    {
        var pointer=_regionPointer;_regionPointer=null;_regionStart=null;_dragRegion=null;_selectingRegion=false;_regionMoved=false;
        if(pointer is not null)pointer.Capture(null);
        _surface.Cursor=null;
    }

    private void ZoomPreviewAt(Point viewPoint, double factor)
        => SetPreviewZoomAt(viewPoint,Math.Clamp(_zoom * factor,.25,Math.Max(8,_zoom)));

    private void SetPreviewZoomAt(Point viewPoint,double next,bool actualPreset=false)
    {
        if (_bitmap is null || !double.IsFinite(next) || next<=0 || _surface.Bounds.Width <= 0 || _surface.Bounds.Height <= 0 ||
            _surface.TranslatePoint(default, _scroll) is not { } origin) return;
        _scannerActualPreset=actualPreset;
        if (Math.Abs(next - _zoom) < 1e-6) { RefreshScannerZoomPreset(); return; }
        var fraction = new Point(Math.Clamp((viewPoint.X-origin.X)/_surface.Bounds.Width,0,1),
                                 Math.Clamp((viewPoint.Y-origin.Y)/_surface.Bounds.Height,0,1));
        _previewZoomAnchor = (fraction, viewPoint, _generation);
        _zoom = next;
        RememberCameraPreview();
        RenderSurface();
    }

    private void ZoomActualSize()
    {
        if(_bitmap is null||_scroll.Bounds.Width<=4||_scroll.Bounds.Height<=4)return;
        var original=_displayPixels?.AnalysisBitmap;
        double w=original?.Width??_bitmap.PixelSize.Width,h=original?.Height??_bitmap.PixelSize.Height;
        double rw=_rotation%2==0?w:h,rh=_rotation%2==0?h:w;
        double fit=Math.Min(Math.Max(1,_scroll.Bounds.Width-4)/rw,Math.Max(1,_scroll.Bounds.Height-4)/rh);
        // A source pixel maps to one physical display pixel, including HiDPI.
        double dpi=TopLevel.GetTopLevel(_scroll)?.RenderScaling??1;
        SetPreviewZoomAt(new Point(_scroll.Bounds.Width/2,_scroll.Bounds.Height/2),1/(fit*dpi),actualPreset:true);
    }

    // Bind writes to the running capture, not to a selection which may already
    // have changed. Coalesce mouse-wheel events; flush before stopping capture.
    private void RememberCameraPreview()
    {
        if(!_cameraLive||_inputKind!=ScannerInputKind.Camera||_cameraPreviewProfile is not { } active||!_profileStoreOk)return;
        var profile=_profiles.FirstOrDefault(p=>p.Id==active.Id);
        if(profile is null)return;
        if(profile.PreviewRotation==_rotation&&profile.PreviewZoom==_zoom)return;
        profile.PreviewRotation=_rotation;profile.PreviewZoom=_zoom;
        _cameraPreviewDirty=true;_cameraPreviewSave.Stop();_cameraPreviewSave.Start();
    }
    private void FlushCameraPreview()
    {
        _cameraPreviewSave.Stop();
        if(!_cameraPreviewDirty)return;
        _cameraPreviewDirty=false;
        try{if(_profileStoreOk)NetworkCameraProfiles.Save(_profiles);}
        catch{ReportPreviewError(T("Не удалось сохранить настройки предпросмотра","Не вдалося зберегти налаштування передперегляду","Could not save preview settings"));}
    }

    private void ApplyPreviewZoomAnchor()
    {
        if (_previewZoomAnchor is not { } anchor) return;
        _previewZoomAnchor = null;
        if (_bitmap is null || anchor.Generation != _generation) return;
        var local = new Point(anchor.ImageFraction.X*_surface.Bounds.Width,anchor.ImageFraction.Y*_surface.Bounds.Height);
        if (_surface.TranslatePoint(local,_scroll) is { } actual)
            _scroll.Offset += actual-anchor.ViewPoint;
    }

    public ScannerView()
    {
        Focusable = true;
        var preview = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 6, MinWidth=0, MinHeight=0, ClipToBounds=true };
        PreviewContent=preview;
        var toolbar = new StackPanel{Spacing=5};
        var sources=new WrapPanel();
        _sourceLabel.VerticalAlignment=VerticalAlignment.Center;_sourceLabel.Margin=new Thickness(0,0,12,0);sources.Children.Add(_sourceLabel);
        foreach(var option in new[]{_cameraSource,_fileSource,_clipboardSource}){option.Margin=new Thickness(0,0,12,0);sources.Children.Add(option);}
        _cameraSource.IsChecked=true;toolbar.Children.Add(sources);
        _devices.MaxWidth=double.PositiveInfinity;_devices.HorizontalAlignment=HorizontalAlignment.Stretch;
        _devices.ItemTemplate=new Avalonia.Controls.Templates.FuncDataTemplate<CameraChoice>((choice,_)=>
        {
            if(choice is null)return new TextBlock();
            var row=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto"),ColumnSpacing=10,HorizontalAlignment=HorizontalAlignment.Stretch};
            var name=new TextBlock{Text=choice.Name,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
            var protocol=new TextBlock{Text=choice.Protocol,FontSize=11,Opacity=.72,VerticalAlignment=VerticalAlignment.Center};
            ToolTip.SetTip(name,choice.Name);row.Children.Add(name);Grid.SetColumn(protocol,1);row.Children.Add(protocol);return row;
        });
        // A single horizontal group collapses hidden tools without leaving grid gaps.
        _cameraActions.ColumnDefinitions=new ColumnDefinitions("*,Auto");
        _devices.VerticalAlignment=VerticalAlignment.Center;
        _cameraActions.Children.Add(_devices);
        var cameraTools=new StackPanel{Orientation=Orientation.Horizontal,Spacing=6,VerticalAlignment=VerticalAlignment.Center};
        foreach(var button in new[]{_network,_decoderDiagnostics,_videoDiagnostics})
        {
            button.Classes.Add("preview-tool");button.VerticalAlignment=VerticalAlignment.Center;
            button.Margin=new Thickness(0);
            cameraTools.Children.Add(button);
        }
        Grid.SetColumn(cameraTools,1);_cameraActions.Children.Add(cameraTools);
        toolbar.Children.Add(_cameraActions);
        _file.Margin=new Thickness(0,0,8,2);_fileActions.Children.Add(_file);
        _fileActions.Children.Add(_pdfOptions);
        _clipboardActions.Children.Add(_paste);
        var host = new Grid(); _scroll.Content = _surface; host.Children.Add(_scroll); host.Children.Add(_placeholder);
        var border = new Border { BorderThickness = new Thickness(1), BorderBrush = Brushes.Gray, CornerRadius = new CornerRadius(4), ClipToBounds = true, Child = host };
        Grid.SetRow(border, 1); preview.Children.Add(border);
        var viewTools = new WrapPanel { Orientation = Orientation.Horizontal };
        _camera.Classes.Add("preview-tool");_camera.Margin=new Thickness(0,0,3.5,3);viewTools.Children.Add(_camera);
        viewTools.Children.Add(_fileActions);viewTools.Children.Add(_clipboardActions);
        foreach(var c in new[]{_freeze,_rotate,_zoomOut,_zoomIn,_fit,_clearRegion,_rescan,_clear,_previewHelp})
            c.Classes.Add("preview-tool");
        _zoomTools.Children.Add(_zoomOut);_zoomTools.Children.Add(_zoomCaption);_zoomTools.Children.Add(_zoomIn);
        _zoomPresets.Children.Add(_fit);
        // Wrap whole logical groups, never a free-standing separator. The rule
        // is visual only and is suppressed at the beginning of a wrapped row.
        void AddViewGroup(StackPanel group,params Control[] controls)
        {
            group.Orientation=Orientation.Horizontal;group.Spacing=3.5;
            group.Margin=new Thickness(0,0,3.5,3);
            var divider=new Border{Opacity=0};divider.Classes.Add("toolbar-divider");
            group.Children.Add(divider);
            foreach(var control in controls)
            {
                control.Margin=new Thickness(0);control.VerticalAlignment=VerticalAlignment.Center;
                group.Children.Add(control);
            }
            viewTools.Children.Add(group);
            group.LayoutUpdated+=(_,_)=>divider.Opacity=group.IsVisible&&group.Bounds.X>.5?1:0;
        }
        AddViewGroup(_viewTransformGroup,_freeze,_rotate);
        AddViewGroup(_viewZoomGroup,_zoomTools,_zoomPresets);
        AddViewGroup(_viewRecognitionGroup,_clearRegion,_rescan,_clear);
        AddViewGroup(new StackPanel(),_previewHelp);
        _previewHelp.Click+=async (_,_)=>{if(Owner is { } owner)await PreviewHelpDialog.ShowAsync(owner,true);};
        preview.Children.Add(viewTools);
        _status.FontSize=12;
        var previewStatusRow=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto"),ColumnSpacing=8};
        previewStatusRow.Children.Add(_status);Grid.SetColumn(_previewMetrics,1);previewStatusRow.Children.Add(_previewMetrics);
        Grid.SetRow(previewStatusRow,2);preview.Children.Add(previewStatusRow);
        var right=new StackPanel { Spacing=8,Margin=new Thickness(8) };
        var settings = new StackPanel { Spacing = 5 };
        var source=new StackPanel{Spacing=8};source.Children.Add(toolbar);source.Children.Add(_sourceLayout);_sourceOverview.Children.Add(_sourceTitle);
        var statusRow=new Grid{ColumnDefinitions=new ColumnDefinitions("Auto,*,Auto"),ColumnSpacing=6};
        statusRow.Children.Add(_sourceIcon);Grid.SetColumn(_sourceInfo,1);statusRow.Children.Add(_sourceInfo);
        _transportStatus.Children.Add(_networkProtection);Grid.SetColumn(_transportText,1);_transportStatus.Children.Add(_transportText);
        _transportStatus.ColumnDefinitions=new ColumnDefinitions("Auto,Auto,Auto");_transportStatus.MaxWidth=double.PositiveInfinity;
        _transportStatus.HorizontalAlignment=HorizontalAlignment.Right;_transportStatus.VerticalAlignment=VerticalAlignment.Center;
        _networkProtection.VerticalAlignment=VerticalAlignment.Center;
        _transportText.TextWrapping=TextWrapping.NoWrap;_transportText.TextTrimming=TextTrimming.CharacterEllipsis;
        Grid.SetColumn(_optimizationStatus,2);_transportStatus.Children.Add(_optimizationStatus);
        Grid.SetColumn(_transportStatus,2);statusRow.Children.Add(_transportStatus);
        _sourceOverview.Children.Add(statusRow);_sourceOverview.Children.Add(_sourceProgress);
        _modes.MaxWidth=double.PositiveInfinity; _modes.HorizontalAlignment=HorizontalAlignment.Stretch;
        var cameraSettings=new StackPanel{Spacing=4};cameraSettings.Children.Add(Labeled(_resolutionLabel,_modes));
        _sourceOptions.Children.Add(cameraSettings);_cameraSettings=cameraSettings;
        var streamDetails=new WrapPanel{Orientation=Orientation.Horizontal};
        foreach(var field in new[]{_networkStatus,_networkTechnical})
        {
            field.VerticalAlignment=VerticalAlignment.Center;field.Margin=new Thickness(0,0,16,0);
            streamDetails.Children.Add(field);
        }
        _networkTechnical.IsVisible=false;
        _sourceOverview.Children.Add(streamDetails);
        _probeControls.Classes.Add("preview-tool");
        _hardware.Children.Add(_hardwareRows);_hardware.Children.Add(_controlStatus);_sourceOptions.Children.Add(_hardware);
        _sourceLayout.Children.Add(_sourceOverview);_sourceLayout.Children.Add(_sourceOptions);
        foreach (var c in new Control[] { _prev, _pageText, _next }) { c.Margin = new Thickness(0,0,5,3); _pdfOptions.Children.Add(c); }
        var sourceCard=new Border{Padding=new Thickness(9),Child=source};sourceCard.Classes.Add("settings-card");right.Children.Add(sourceCard);
        settings.Children.Add(_settingsTitle);
        var recognition=new WrapPanel();
        // Keep each label and its input together, but let independent settings wrap.
        _sensitivity.MinWidth=0;_sensitivity.Width=142;_timeout.Width=76;
        var sensitivityRow=CompactPair(_sensitivityLabel,_sensitivity);
        var timeoutRow=CompactPair(_timeoutLabel,_timeout);
        foreach(var c in new Control[]{sensitivityRow,_all,_sound,_hide,timeoutRow})
        {c.Margin=new Thickness(0,0,8,3);c.VerticalAlignment=VerticalAlignment.Center;recognition.Children.Add(c);}
        settings.Children.Add(recognition);
        var settingsCard=new Border{Padding=new Thickness(9),Child=settings};settingsCard.Classes.Add("settings-card");right.Children.Add(settingsCard);
        _dashboard=new ScannerDashboard(_diagnosticsText);_diagnosticCard=new Border{Padding=new Thickness(9),Child=_dashboard};_diagnosticCard.Classes.Add("settings-card");right.Children.Add(_diagnosticCard);
        _cameraWorkspace=new ScrollViewer{Content=right,HorizontalContentAlignment=HorizontalAlignment.Stretch,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        _archiveWorkspace=new ScannerArchiveWorkspace();
        _archiveWorkspace.ActionStateChanged=busy=>{_modal=busy;UpdateControls();if(!busy&&_active)SelectWorkspace(_workspaceIndex);};
        var sidebar=new Grid{RowDefinitions=new RowDefinitions("Auto,*,Auto,Auto"),RowSpacing=5,MinHeight=0,Margin=new Thickness(6)};
        var switches=new StackPanel{Orientation=Orientation.Horizontal,Spacing=3,HorizontalAlignment=HorizontalAlignment.Left};
        for(int i=0;i<_workspaceButtons.Length;i++)
        {
            int index=i;var button=_workspaceButtons[i];button.Classes.Add("workspace-switch");button.MinWidth=84;
            button.Click+=(_,_)=>SelectWorkspace(index);switches.Children.Add(button);
        }
        var header=new Grid{ColumnDefinitions=new ColumnDefinitions("Auto,*"),ColumnSpacing=6};
        header.Children.Add(switches);Grid.SetColumn(_workspaceTransport,1);header.Children.Add(_workspaceTransport);
        sidebar.Children.Add(header);Grid.SetRow(_workspaceBody,1);sidebar.Children.Add(_workspaceBody);
        _workspaceBody.Children.Add(_cameraWorkspace);_workspaceBody.Children.Add(_results);_workspaceBody.Children.Add(_archiveWorkspace);
        _protocol.Attach(sidebar,()=>_preferencesChanged?.Invoke());
        _dashboard.AllMetricsChanged=all=>{if(_configuring||_settings.ScannerAllMetrics==all)return;_settings.ScannerAllMetrics=all;_preferencesChanged?.Invoke();};
        _results.UserEvent=(removed,count)=>LogQrListAction(removed,count);
        _results.ActionStateChanged=busy=>{_modal=busy;UpdateControls();if(!busy&&_active)SelectWorkspace(_workspaceIndex);};
        DataContextChanged+=(_,_)=>
        {
            if(DataContext is KeePassXCCardPrint.ViewModels.ShellViewModel vm&&!ReferenceEquals(vm.Settings,_settings))
            { _archiveWorkspace?.Clear();_results.Clear();_protocol.ClearAll();ResetProtocolSource();_workspaceIndex=0; }
        };
        Content=sidebar;SelectWorkspace(0);
        _scroll.SizeChanged += (_, _) => RenderSurface();
        _scroll.LayoutUpdated += (_, _) => ApplyPreviewZoomAnchor();
        _cameraPreviewSave.Tick+=(_,_)=>FlushCameraPreview();
        // The preview is hosted outside the scanner's left panel. Observe modifiers at
        // its actual top level, and remove handlers when the preview is detached.
        TopLevel? modifierRoot=null;
        EventHandler<KeyEventArgs> modifiersChanged=(_,e)=>UpdateRegionCursor(e.KeyModifiers);
        preview.AttachedToVisualTree+=(_,_)=>
        {
            modifierRoot=TopLevel.GetTopLevel(preview);
            modifierRoot?.AddHandler(InputElement.KeyDownEvent,modifiersChanged,Avalonia.Interactivity.RoutingStrategies.Tunnel,handledEventsToo:true);
            modifierRoot?.AddHandler(InputElement.KeyUpEvent,modifiersChanged,Avalonia.Interactivity.RoutingStrategies.Tunnel,handledEventsToo:true);
        };
        preview.DetachedFromVisualTree+=(_,_)=>
        {
            modifierRoot?.RemoveHandler(InputElement.KeyDownEvent,modifiersChanged);
            modifierRoot?.RemoveHandler(InputElement.KeyUpEvent,modifiersChanged);
            modifierRoot=null;CancelRegionGesture();
        };
        _surface.PointerEntered+=(_,e)=>UpdateRegionCursor(e.KeyModifiers);
        _surface.PointerExited+=(_,e)=>UpdateRegionCursor(e.KeyModifiers);
        _scroll.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (!_active || _modal || _busy || _bitmap is null || _regionStart is not null || _previewPanPointer is not null || e.Delta.Y == 0) return;
            ZoomPreviewAt(e.GetPosition(_scroll), Math.Pow(1.25, e.Delta.Y));
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _surface.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(_surface).Properties.IsLeftButtonPressed || _modal || _busy || !_active ||
                _regionPointer is not null || _previewPanPointer is not null) return;
            var pt = e.GetPosition(_surface);
            if((e.KeyModifiers&KeyModifiers.Control)!=0)
            {
                if(_bitmap is null)return;
                _previewZoomAnchor=null;_selectingRegion=true;_regionPointer=e.Pointer;
                _regionStart=ClampPoint(pt);_regionViewStart=e.GetPosition(_scroll);_regionGeneration=_generation;_regionMoved=false;
                _dragRegion=null;UpdateRegionCursor(e.KeyModifiers);e.Pointer.Capture(_surface);e.Handled=true;return;
            }
            if (_bitmap is null && !_textSource) return;
            _previewZoomAnchor = null;
            _previewPanPointer=e.Pointer; _previewPanStart=e.GetPosition(_scroll);
            _previewPanOffset=_scroll.Offset; _previewPanMoved=false; _previewPanGeneration=_generation;
            e.Pointer.Capture(_surface);e.Handled=true;
        };
        _surface.PointerMoved += (_, e) =>
        {
            UpdateRegionCursor(e.KeyModifiers);
            if (_previewPanPointer == e.Pointer)
            {
                var delta=e.GetPosition(_scroll)-_previewPanStart;
                if(Math.Abs(delta.X)>4 || Math.Abs(delta.Y)>4) _previewPanMoved=true;
                if(_previewPanMoved && _previewPanGeneration==_generation && _bitmap is not null)
                    _scroll.Offset=_previewPanOffset-delta;
                e.Handled=true;return;
            }
            if(_regionPointer!=e.Pointer||_regionStart is not { } start||_regionGeneration!=_generation||_bitmap is null)return;
            var regionDelta=e.GetPosition(_scroll)-_regionViewStart;
            if(Math.Abs(regionDelta.X)>4||Math.Abs(regionDelta.Y)>4)_regionMoved=true;
            _dragRegion=_regionMoved?RegionFromDisplay(start,ClampPoint(e.GetPosition(_surface))):null;
            RenderSurface();e.Handled=true;
        };
        _surface.PointerReleased += async (_, e) =>
        {
            if(_previewPanPointer == e.Pointer)
            {
                var delta=e.GetPosition(_scroll)-_previewPanStart;
                bool click=!_previewPanMoved && Math.Abs(delta.X)<=4 && Math.Abs(delta.Y)<=4 && _previewPanGeneration==_generation;
                _previewPanPointer=null;e.Pointer.Capture(null);e.Handled=true;
                if(click && !_busy && !_modal)
                {
                    var pt=e.GetPosition(_surface);
                    var hit=_regions.Where(r=>r.Rect.Contains(pt)&&r.Hit.Payload.Allowed(_all.IsChecked==true)).OrderBy(r=>r.Rect.Width*r.Rect.Height).FirstOrDefault();
                    if(hit.Hit is not null)await Present(hit.Hit,false);
                }
                return;
            }
            if(_regionPointer!=e.Pointer||_regionStart is not { } start)return;
            var deltaRegion=e.GetPosition(_scroll)-_regionViewStart;
            bool clickRegion=!_regionMoved&&Math.Abs(deltaRegion.X)<=4&&Math.Abs(deltaRegion.Y)<=4;
            bool validRegion=_regionGeneration==_generation&&_bitmap is not null;
            var end=ClampPoint(e.GetPosition(_surface));var region=RegionFromDisplay(start,end);
            bool largeEnough=Math.Abs(end.X-start.X)*_surface.Width>=12&&Math.Abs(end.Y-start.Y)*_surface.Height>=12;
            CancelRegionGesture();e.Handled=true;
            if(validRegion&&clickRegion)await ChangeRegion(null);
            else if(validRegion&&largeEnough)await ChangeRegion(region);
            else RenderSurface();
            UpdateRegionCursor(e.KeyModifiers);
        };
        _surface.PointerCaptureLost += (_,_)=>
        {
            _previewPanPointer=null;
            if(_regionPointer is not null){_regionPointer=null;_regionStart=null;_dragRegion=null;_selectingRegion=false;_regionMoved=false;_surface.Cursor=null;RenderSurface();}
        };
        _clearRegion.Click+=async (_,_)=>await ChangeRegion(null);
        DragDrop.SetAllowDrop(border, true);
        border.AddHandler(DragDrop.DragOverEvent, (_, e) => { e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; });
        border.AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            var f = e.DataTransfer.TryGetFiles()?.OfType<IStorageFile>().FirstOrDefault();
            if (f is not null) { e.Handled = true; await Run(() => LoadFile(f),true); }
        });
        _cameraSource.Click += async (_,_)=>await SelectInput(ScannerInputKind.Camera);
        _fileSource.Click += async (_,_)=>await SelectInput(ScannerInputKind.File);
        _clipboardSource.Click += async (_,_)=>await SelectInput(ScannerInputKind.Clipboard);
        _camera.Click += async (_, _) => await Run(async()=>
        {
            _cameraOpening=ScannerWorkspace.CameraCommand(Workspace) is ScannerCameraCommand.Start or ScannerCameraCommand.Retry;
            UpdateSourceSummary();
            try{await ToggleSelectedCamera();}
            finally{_cameraOpening=false;UpdateSourceSummary();}
        });
        _network.Click += async (_, _) => await Run(ManageCameras,true);
        _decoderDiagnostics.Click+=async (_,_)=>await OpenLiveSetup();
        _videoRatesTimer.Tick+=(_,_)=>
        {
            if(_active&&_cameraLive&&!_frozen){UpdateLiveQuality();UpdateSourceSummary();var rates=_videoJournal.TrendRates;_dashboard.AddVideoRates(rates.Receive,rates.Recognition,rates.Preview);ObserveProtocolHealth(rates.Receive);}
        };
        _videoDiagnostics.Click+=(_,_)=>
        {
            if(_videoDiagnosticsWindow is { } existing){existing.Activate();return;}
            if(Owner is not { } owner)return;
            var dialog=new VideoStreamDiagnosticsDialog(owner,_videoJournal);_videoDiagnosticsWindow=dialog;
            dialog.Closed+=(_,_)=>_videoDiagnosticsWindow=null;dialog.Show(owner);
        };
        _file.Click += async (_, _) => await Run(PickFile,true);
        _paste.Click += async (_, _) => await PasteAsync();
        _clear.Click += async (_, _) => await Run(ClearSource);
        _rescan.Click += async (_, _) => await Run(Rescan);
        _freeze.Click += async (_, _) => await Run(ToggleFreeze);
        _probeControls.Click += async (_, _) => await Run(ProbeHardware);
        _sensitivity.SelectionChanged += (_, _) =>
        {
            if(_configuring||_sensitivity.SelectedIndex<0)return;
            var mode=(ScannerSensitivity)_sensitivity.SelectedIndex;
            if(mode==_scanSensitivity)return;
            lock(_recognitionModeGate)
            {
                _scanSensitivity=mode;_settings.ScannerSensitivity=(int)mode;
                if(_cameraLive&&!_frozen)Interlocked.Increment(ref _freezeEpoch);
                _videoJournal.ResetRecognitionRates();
            }
            if(_cameraLive&&!_frozen)
            {
                ResetSamples();DropHits();_diagnostics=null;_shownAnalyzed=false;
                _analyzedQuality=null;_selectedBurstCount=0;
                _dashboard.ResetRecognitionHistory();RenderSurface();UpdateStatus();
            }
            else _dashboard.ResetHistory();
            _protocol.Add(1,ProtocolLevel.Info,"Изменён режим поиска: "+mode,"Змінено режим пошуку: "+mode,"Search mode changed: "+mode);
            _preferencesChanged?.Invoke();
        };
        _prev.Click += async (_, _) => await Run(() => LoadPage(_page - 1));
        _next.Click += async (_, _) => await Run(() => LoadPage(_page + 1));
        _rotate.Click += (_, _) => { _rotation = (_rotation + 1) % 4; RememberCameraPreview(); RenderSurface(); };
        _zoomIn.Click += (_, _) => ZoomPreviewAt(new Point(_scroll.Bounds.Width/2,_scroll.Bounds.Height/2),1.25);
        _zoomOut.Click += (_, _) => ZoomPreviewAt(new Point(_scroll.Bounds.Width/2,_scroll.Bounds.Height/2),.8);
        _fit.Click += (_, _) =>
        {
            if(ScannerFitPresetActive)ZoomActualSize();
            else { _previewZoomAnchor=null; _scannerActualPreset=false; _zoom=1; RememberCameraPreview(); RenderSurface(); _scroll.Offset=default; }
        };
        _devices.SelectionChanged += async (_, _) =>
        {
            if(_configuring||!_active||_busy||_modal)return;
            await Run(async()=>{if(_cameraLive)await ClearSource();RememberCamera();PopulateModes();UpdateStatus();});
        };
        _modes.SelectionChanged += (_, _) => { if (!_configuring && _modes.SelectedIndex >= 0) { _settings.ScannerResolution = _modes.SelectedIndex == 0 ? "" : _modes.SelectedItem?.ToString() ?? ""; _preferencesChanged?.Invoke(); } };
        _all.IsCheckedChanged += (_, _) => { if (!_configuring) { _settings.ScannerAllCodes = _all.IsChecked == true; _preferencesChanged?.Invoke(); _presence.Clear(); RenderSurface(); UpdateStatus();
            if(_active)LogQrFilter(); } };
        _sound.IsCheckedChanged += (_, _) => { if (!_configuring) { _settings.ScannerSound = _sound.IsChecked == true; _preferencesChanged?.Invoke(); } };
        _hide.IsCheckedChanged += (_, _) => { if (!_configuring) { _settings.ScannerHideSecrets = _hide.IsChecked == true; _preferencesChanged?.Invoke(); } };
        _timeout.SelectionChanged += (_, _) => { if (!_configuring && _timeout.SelectedItem is string s && int.TryParse(s.Split(' ')[0], out int seconds)) { _settings.ScannerClipboardSeconds = seconds; _preferencesChanged?.Invoke(); } };
        AddHandler(KeyDownEvent, async (_, e) => { if (e.Key == Key.V && e.KeyModifiers == KeyModifiers.Control) { e.Handled = true; await PasteAsync(); } });
        DetachedFromVisualTree += async (_, _) => await DeactivateAsync();
        Localize(); UpdateControls();
    }

    // Use the application's ordinary themed button/card surfaces, not the
    // platform Expander template (which has unrelated dark/light backgrounds).
    internal sealed class ScannerSection : StackPanel
    {
        private readonly Button _toggle=new(){HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(7,4)};
        private readonly TextBlock _label=new(){VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap};
        private readonly ContentControl _arrow=new(){VerticalAlignment=VerticalAlignment.Center};
        private readonly ContentControl _body=new(){HorizontalContentAlignment=HorizontalAlignment.Stretch,IsVisible=false};
        internal ScannerSection()
        {
            Spacing=4;
            var header=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto"),ColumnSpacing=6};
            header.Children.Add(_label);Grid.SetColumn(_arrow,1);header.Children.Add(_arrow);_toggle.Content=header;
            Children.Add(_toggle);Children.Add(_body);_toggle.Click+=(_,_)=>IsExpanded=!IsExpanded;IsExpanded=false;
        }
        internal string Header
        {
            set{_label.Text=value;Avalonia.Automation.AutomationProperties.SetName(_toggle,value);}
        }
        internal Control? Content {set=>_body.Content=value;}
        internal bool IsExpanded
        {
            get=>_body.IsVisible;
            set{_body.IsVisible=value;_arrow.Content=ActionIconVectors.Create(value?Icon.ChevronUp:Icon.ChevronDown);}
        }
    }

    private static StackPanel CompactPair(TextBlock label,Control control)
    {
        label.VerticalAlignment=VerticalAlignment.Center;control.VerticalAlignment=VerticalAlignment.Center;
        var pair=new StackPanel{Orientation=Orientation.Horizontal,Spacing=5,VerticalAlignment=VerticalAlignment.Center};
        pair.Children.Add(label);pair.Children.Add(control);return pair;
    }

    private static Grid Labeled(TextBlock label,Control control)
    {
        var grid=new Grid{ColumnDefinitions=new ColumnDefinitions("105,*"),ColumnSpacing=6};label.VerticalAlignment=VerticalAlignment.Center;label.TextWrapping=TextWrapping.Wrap;
        control.HorizontalAlignment=HorizontalAlignment.Stretch;grid.Children.Add(label);Grid.SetColumn(control,1);grid.Children.Add(control);return grid;
    }
    private Point ClampPoint(Point p)=>new(Math.Clamp(p.X/Math.Max(1,_surface.Width),0,1),Math.Clamp(p.Y/Math.Max(1,_surface.Height),0,1));
    private Point Unrotate(Point p)=>_rotation switch {1=>new(p.Y,1-p.X),2=>new(1-p.X,1-p.Y),3=>new(1-p.Y,p.X),_=>p};
    private ScannerSearchRegion RegionFromDisplay(Point a,Point b)
    {
        a=Unrotate(a);b=Unrotate(b);return new((float)Math.Min(a.X,b.X),(float)Math.Min(a.Y,b.Y),(float)Math.Abs(a.X-b.X),(float)Math.Abs(a.Y-b.Y));
    }
    private async Task ChangeRegion(ScannerSearchRegion? region)
    {
        if(_busy||_modal||!_active||(region is not null&&_bitmap is null))return;
        CancelRegionGesture();
        Interlocked.Increment(ref _freezeEpoch);_searchRegion=region;ResetSamples();DropHits();_diagnostics=null;_shownAnalyzed=false;
        _quality=_analyzedQuality=null;_selectedBurstCount=0;_dashboard.Clear();_presence.Clear();Localize();RenderSurface();UpdateControls();
        if(_bitmap is not null&&(!_cameraLive||_frozen))await Run(Rescan);
    }
    private static void Caption(Button b, Icon icon, string text)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(ActionIconVectors.Create(icon)); row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        b.Content = row; ToolTip.SetTip(b, text);
    }
    private static void ToolIcon(Button button,Icon icon,string title,string? hint=null)
    {
        button.Content=ActionIconVectors.Create(icon,16);
        ToolTip.SetTip(button,hint??title);
        Avalonia.Automation.AutomationProperties.SetName(button,title);
    }
    private void SelectWorkspace(int index)
    {
        if(index<0||index>=_workspaceButtons.Length||_modal)return;
        _workspaceIndex=index;
        _protocol.Select(index);
        for(int i=0;i<_workspaceButtons.Length;i++)
        {
            var classes=_workspaceButtons[i].Classes;
            if(i==index){if(!classes.Contains("representation-selected"))classes.Add("representation-selected");}
            else classes.Remove("representation-selected");
        }
        _workspaceTransport.IsVisible=index!=0&&_transportStatus.IsVisible;
        if(_cameraWorkspace is not null)_cameraWorkspace.IsVisible=index==0;
        _results.IsVisible=index==1;
        if(_archiveWorkspace is not null)_archiveWorkspace.IsVisible=index==2;
        _results.SetDetailsVisible(_active&&index==1);
    }
    internal void Localize()
    {
        _workspaceButtons[0].Content=T("Камера","Камера","Camera");
        _workspaceButtons[1].Content=T("QR-коды","QR-коди","QR codes");
        _workspaceButtons[2].Content=T("Архив","Архів","Archive");
        _results.Localize();
        _protocol.Localize();
        if(_archiveWorkspace is ScannerArchiveWorkspace archive)archive.Localize();
        ToolIcon(_videoDiagnostics,Icon.DocumentOnePage,T("Журнал видеопотока…","Журнал відеопотоку…","Video stream log…"));
        _settingsTitle.Text=T("Распознавание","Розпізнавання","Recognition");
        ToolIcon(_decoderDiagnostics,Icon.Pulse,T("Оптимизация декодирования…","Оптимізація декодування…","Decoder optimization…"));
        _optimizationVisual=-1;
        _sourceLabel.Text=T("Источник","Джерело","Source");
        _cameraSource.Content=T("Камера","Камера","Camera");_fileSource.Content=T("Файл","Файл","File");_clipboardSource.Content=T("Буфер обмена","Буфер обміну","Clipboard");
        _resolutionLabel.Text=T("Разрешение","Роздільність","Resolution");_sensitivityLabel.Text=T("Режим поиска","Режим пошуку","Search mode");_timeoutLabel.Text=T("Очистка буфера","Очищення буфера","Clipboard clear");
        ToolIcon(_clearRegion,Icon.DismissCircle,T("Снять ограничение области распознавания","Зняти обмеження ділянки розпізнавання","Clear recognition region"),T("Снять выделение и распознавать весь кадр. Ctrl + перетаскивание — задать область; Ctrl + щелчок — сбросить.","Зняти виділення та розпізнавати весь кадр. Ctrl + перетягування — задати ділянку; Ctrl + клацання — скинути.","Clear the selection and recognize the full frame. Ctrl + drag to select a region; Ctrl + click to clear it."));
        ToolTip.SetShowOnDisabled(_clearRegion,true);
        _dashboard.Localize();
        ToolIcon(_network,Icon.CameraEdit,T("Управление камерами…","Керування камерами…","Manage cameras…"));
        ShowNetworkState();
        Caption(_file, Icon.FolderOpen, T("Открыть файл…", "Відкрити файл…", "Open file…"));
        Caption(_paste, Icon.ClipboardPaste, T("Вставить", "Вставити", "Paste"));
        ToolIcon(_clear, Icon.Delete, T("Очистить изображение", "Очистити зображення", "Clear image"));
        _prev.Content=ActionIconVectors.Create(Icon.ChevronLeft);_next.Content=ActionIconVectors.Create(Icon.ChevronRight);
        string previousPage=T("Предыдущая страница","Попередня сторінка","Previous page"),nextPage=T("Следующая страница","Наступна сторінка","Next page");
        ToolTip.SetTip(_prev,previousPage);ToolTip.SetTip(_next,nextPage);
        Avalonia.Automation.AutomationProperties.SetName(_prev,previousPage);Avalonia.Automation.AutomationProperties.SetName(_next,nextPage);
        ToolIcon(_rotate, Icon.ArrowRotateClockwise, T("Повернуть", "Повернути", "Rotate"));
        ToolIcon(_zoomIn, Icon.ZoomIn, T("Увеличить масштаб", "Збільшити масштаб", "Zoom in"));
        ToolIcon(_zoomOut, Icon.ZoomOut, T("Уменьшить масштаб", "Зменшити масштаб", "Zoom out"));
        RefreshScannerZoomPreset(force:true);
        ToolTip.SetTip(_zoomCaption,T("Текущий масштаб относительно исходных пикселей кадра","Поточний масштаб відносно вихідних пікселів кадру","Current scale relative to source pixels"));
        ToolIcon(_previewHelp,Icon.QuestionCircle,T("Справка по предпросмотру","Довідка з попереднього перегляду","Preview help"));
        _previewHelp.Content=ActionIconVectors.Create(Icon.QuestionCircle,20);
        ToolIcon(_rescan, Icon.ArrowSync, T("Распознать снова", "Розпізнати знову", "Scan again"));
        string freezeTitle=_frozen?T("Продолжить камеру","Продовжити камеру","Resume camera"):T("Стоп-кадр","Стоп-кадр","Freeze");
        ToolIcon(_freeze,_frozen?Icon.Play:Icon.Camera,freezeTitle,_frozen?freezeTitle:freezeTitle+" — "+T("зафиксировать свежий кадр и выполнить глубокое распознавание","зафіксувати свіжий кадр і виконати глибоке розпізнавання","freeze a recent frame and run deep recognition"));
        ToolIcon(_probeControls,Icon.ArrowSync,T("Проверить фокус и экспозицию","Перевірити фокус та експозицію","Check focus and exposure"));
        RenderHardware();
        bool wasConfiguring = _configuring; _configuring = true;
        _sensitivity.ItemsSource = new[] { T("Быстрый", "Швидкий", "Fast"), T("Адаптивный", "Адаптивний", "Adaptive"), T("Максимальный", "Максимальний", "Maximum") };
        _sensitivity.SelectedIndex = (int)_scanSensitivity; _configuring = wasConfiguring;
        ToolTip.SetTip(_sensitivity, T("Быстрый — один лёгкий проход; адаптивный — тщательный поиск при неудаче; максимальный — расширенный поиск с преобразованиями.", "Швидкий — один легкий прохід; адаптивний — ретельний пошук при невдачі; максимальний — розширений пошук із перетвореннями.", "Fast — one lightweight pass; adaptive — thorough fallback on failure; maximum — extended search with transforms."));
        _all.Content = T("Все QR-коды", "Усі QR-коди", "All QR codes");
        _sound.Content = T("Звук", "Звук", "Sound");
        _hide.Content = T("Скрывать секреты", "Приховувати секрети", "Hide secrets");
        ToolTip.SetTip(_devices, T("Камера", "Камера", "Camera"));
        ToolTip.SetTip(_modes, T("Разрешение", "Роздільна здатність", "Resolution"));
        ToolTip.SetTip(_timeout, T("Очистка буфера обмена после копирования", "Очищення буфера обміну після копіювання", "Clipboard clearing after copying"));
        UpdateInputPresentation();
        UpdateStatus();
    }
    internal async Task ActivateAsync(UiSettings settings, Action? preferencesChanged = null)
    {
        if(!ReferenceEquals(_settings,settings)) { _archiveWorkspace?.Clear();_results.Clear();_protocol.ClearAll();ResetProtocolSource();_workspaceIndex=0; }
        _settings = settings; _preferencesChanged = preferencesChanged;
        if(Owner is { } owner && !ReferenceEquals(owner,_workspaceOwner))
        {
            if(_workspaceOwner is not null)_workspaceOwner.Closed-=OnWorkspaceOwnerClosed;
            _workspaceOwner=owner;owner.Closed+=OnWorkspaceOwnerClosed;
        }
        _results.Configure(Owner,settings);
        bool alreadyActive = _active;
        _active = true; _configuring = true;
        _protocol.Configure(settings);
        _dashboard.ConfigureAllMetrics(settings.ScannerAllMetrics);
        _protocolReady=true;
        SelectWorkspace(_workspaceIndex);
        _scanSensitivity = (ScannerSensitivity)Math.Clamp(settings.ScannerSensitivity,0,2);
        _all.IsChecked = settings.ScannerAllCodes; _sound.IsChecked = settings.ScannerSound; _hide.IsChecked = settings.ScannerHideSecrets;
        var times = new[] { 5, 10, 15, 30, 60, 120, 300, Math.Clamp(settings.ScannerClipboardSeconds, 5, 300) }.Distinct().Order().Select(s => s + " s").ToArray();
        _timeout.ItemsSource = times; _timeout.SelectedItem = Math.Clamp(settings.ScannerClipboardSeconds, 5, 300) + " s";
        _configuring = false; Localize();
        if (!alreadyActive) await Run(RefreshDevices);
    }
    private void OnWorkspaceOwnerClosed(object? sender,EventArgs e)
    {
        _archiveWorkspace?.Clear();_results.Clear();_protocol.ClearAll();ResetProtocolSource();
        if(_workspaceOwner is not null)_workspaceOwner.Closed-=OnWorkspaceOwnerClosed;
        _workspaceOwner=null;
    }
    internal async Task DeactivateAsync()
    {
        _results.SetDetailsVisible(false);
        if (!_active && !_cameraLive && _capture is null && _bitmap is null && _hits.Count == 0) return;
        _active = false;
        await ClearSource();
    }
    private async Task Run(Func<Task> action,bool keepPreview=false)
    {
        if (!_active || _busy || _modal) return;
        _keepPreview=keepPreview;_busy = true; _sourceError="";UpdateControls();
        try { await action(); }
        catch { if (_active) _sourceError = T("Не удалось прочитать источник. Проверьте формат, устройство и разрешения.", "Не вдалося прочитати джерело. Перевірте формат, пристрій і дозволи.", "Could not read source. Check format, device and permissions."); }
        finally { _keepPreview=false;_busy = false; UpdateControls(); }
    }
    internal Task PasteAsync() => Run(Paste,true);
    private async Task SelectInput(ScannerInputKind requested)
    {
        // A radio button can change its checked state before Click. Always restore
        // the committed source if the request is rejected or is a no-op.
        if(!_active||_busy||_modal||requested==_inputKind){UpdateInputPresentation();return;}
        await Run(async()=>
        {
            await ClearSource();
            if(!_active)return;
            _inputKind=requested;UpdateStatus();
        });
    }
    private void UpdateInputPresentation()
    {
        var actions=ScannerWorkspace.InputActions(_inputKind);
        _cameraSource.IsChecked=actions.Camera;_fileSource.IsChecked=actions.File;_clipboardSource.IsChecked=actions.Clipboard;
        _cameraActions.IsVisible=_camera.IsVisible=actions.Camera;_fileActions.IsVisible=actions.File;_clipboardActions.IsVisible=actions.Clipboard;
        _placeholder.Text=_inputKind switch
        {
            ScannerInputKind.File=>T("Откройте изображение или PDF либо перетащите файл сюда.","Відкрийте зображення або PDF чи перетягніть файл сюди.","Open an image or PDF, or drop a file here."),
            ScannerInputKind.Clipboard=>T("Нажмите «Вставить» или Ctrl+V для чтения изображения или текста.","Натисніть «Вставити» або Ctrl+V, щоб прочитати зображення чи текст.","Press Paste or Ctrl+V to read an image or text."),
            _=>SelectedCamera is null?T("Добавьте сетевую камеру через управление камерами или подключите локальную.","Додайте мережеву камеру через керування камерами або підключіть локальну.","Use Manage cameras to add a network camera or connect a local camera."):
                _cameraLive?T("Ожидание изображения…","Очікування зображення…","Waiting for image…"):T("Выберите камеру и нажмите «Запустить».","Оберіть камеру й натисніть «Запустити».","Choose a camera and press Start.")
        };
    }
    private async Task<string[]> DiscoverDevices()
    {
        var devices=await Task.Run(()=>OperatingSystem.IsWindowsVersionAtLeast(6,1)
            ? new MediaFoundationDevices().GetDescriptors().Where(d=>d.Characteristics.Length>0).ToArray()
            : Array.Empty<CaptureDeviceDescriptor>());
        if(_active)_descriptors=devices;
        return devices.Select(d=>d.Name).ToArray();
    }
    private async Task RefreshDevices()
    {
        try{await DiscoverDevices();}catch{_sourceError=T("Не удалось обновить локальные камеры.","Не вдалося оновити локальні камери.","Could not refresh local cameras.");}
        if(!_active)return;ReloadProfiles();PopulateCameras(PreferredCameraKey());
    }
    private void ReloadProfiles()
    {
        try{_profiles=NetworkCameraProfiles.Load();_profileStoreOk=true;}
        catch{if(!NetworkLive)_profiles=[];_profileStoreOk=false;}
    }
    private void PopulateCameras(string? key)
    {
        bool was=_configuring;_configuring=true;
        var choices=_descriptors.Select((d,i)=>new CameraChoice(d.Name,d.Name,T("локальная","локальна","local"),i,null))
            .Concat(_profiles.Select(p=>new CameraChoice("network:"+p.Id,p.DisplayName(_profiles),p.ProtocolLabel,-1,p))).ToList();
        _devices.ItemsSource=choices;int index=choices.FindIndex(c=>c.Key==key);_devices.SelectedIndex=index>=0?index:choices.Count>0?0:-1;
        _configuring=was;PopulateModes();UpdateControls();
    }
    private string PreferredCameraKey()
    {
        string? id=null;try{id=NetworkCameraProfiles.LoadSelectedId();}catch{}
        return id is not null?"network:"+id:_settings.ScannerCameraName;
    }
    private void RememberCamera()
    {
        if(SelectedCamera is not { } choice)return;
        try{NetworkCameraProfiles.SaveSelectedId(choice.Profile?.Id);}catch{_sourceError=T("Не удалось запомнить выбранную камеру.","Не вдалося запам’ятати обрану камеру.","Could not remember selected camera.");}
        if(choice.Profile is null&&_settings.ScannerCameraName!=choice.Key){_settings.ScannerCameraName=choice.Key;_preferencesChanged?.Invoke();}
    }
    private VideoCharacteristics[] Characteristics()=>LocalIndex>=0&&LocalIndex<_descriptors.Length?_descriptors[LocalIndex].Characteristics:[];
    private static string CodecKey(NetworkCameraProfile p)=>p.Id+"\n"+p.Address+"\n"+p.Engine;
    private string? CurrentStreamCodec=>SelectedProfile is { } p&&_codecProfileKey==CodecKey(p)?_streamCodec:null;
    private async Task StopCameraIfLive(){if(_cameraLive||NetworkLive)await ClearSource();}
    private async Task ManageCameras()
    {
        if(Owner is not { } owner)return;
        var before=SelectedCamera?.Key;
        var result=await CameraManagerDialog.Show(owner,_descriptors.Select(d=>d.Name).ToArray(),before,_cameraLive?null:DiscoverDevices);
        if(!_active)return;
        if(result.ChangedIds.Contains(SelectedProfile?.Id??"")||result.SelectedKey is { } key&&key!=before)await StopCameraIfLive();
        ReloadProfiles();PopulateCameras(result.SelectedKey??before);RememberCamera();
    }
    private void PopulateModes()
    {
        bool was=_configuring;_configuring = true;
        var choices = new[] { T("Авто", "Авто", "Auto") }.Concat(Characteristics().Select(c => c.ToString())).ToArray();
        _modes.ItemsSource = choices;
        int index = Array.IndexOf(choices, _settings.ScannerResolution); _modes.SelectedIndex = Math.Max(0,index);
        _configuring = was;
    }
    private void UpdateControls()
    {
        bool ready = _active && !_busy && !_modal;
        var workspace=Workspace;var command=ScannerWorkspace.CameraCommand(workspace);
        bool hasCamera=SelectedCamera is not null,hasImage=_bitmap is not null;
        var actions=ScannerWorkspace.InputActions(_inputKind);
        UpdateInputPresentation();
        _cameraSource.IsEnabled=_fileSource.IsEnabled=_clipboardSource.IsEnabled=ready;
        _camera.IsEnabled=ready&&actions.Camera&&(hasCamera||_cameraLive);
        string action=command switch
        {
            ScannerCameraCommand.Retry=>T("Повторить подключение","Повторити підключення","Retry connection"),
            ScannerCameraCommand.Cancel=>T("Прервать подключение","Перервати підключення","Abort connection"),
            ScannerCameraCommand.Stop=>T("Остановить камеру","Зупинити камеру","Stop camera"),
            _=>T("Запустить камеру","Запустити камеру","Start camera")
        };
        var cameraGlyph=command switch
        {
            ScannerCameraCommand.Retry=>Icon.ArrowSync,
            ScannerCameraCommand.Cancel=>Icon.Dismiss,
            ScannerCameraCommand.Stop=>Icon.Stop,
            _=>Icon.Play
        };
        _camera.Content=ActionIconVectors.Create(cameraGlyph,20);
        ToolTip.SetTip(_camera,action);
        Avalonia.Automation.AutomationProperties.SetName(_camera,action);
        _network.IsEnabled=ready&&actions.Camera;_file.IsEnabled=ready&&actions.File;_paste.IsEnabled=ready&&actions.Clipboard;
        // A running camera has Stop/Cancel; Clear removes static content or dismisses a failed source.
        _clear.IsVisible=StaticSource||NetworkFailed||!_cameraLive&&_sourceError.Length>0;_clear.IsEnabled=ready&&_clear.IsVisible;
        _devices.IsEnabled=ready&&actions.Camera&&hasCamera;
        _cameraSettings.IsVisible=actions.Camera&&LocalIndex>=0&&!NetworkLive;
        _modes.IsEnabled=ready&&actions.Camera&&!_cameraLive;
        _videoDiagnostics.IsVisible=actions.Camera&&hasCamera;
        _videoDiagnostics.IsEnabled=_active;
        _decoderDiagnostics.IsVisible=actions.Camera&&SelectedProfile is not null;
        _decoderDiagnostics.IsEnabled=ready&&!_calibrationDialogOpen&&_profileStoreOk;
        _networkTechnical.IsVisible=actions.Camera&&NetworkLive&&_networkTechnical.Text?.Length>0;
        _clearRegion.IsEnabled=ready&&_searchRegion is not null;
        _freeze.IsVisible=_cameraLive&&!NetworkFailed;_freeze.IsEnabled=ready&&_cameraLive&&(_frozen||_quality is not null);
        _hardware.IsVisible=actions.Camera&&_cameraLive&&!NetworkLive;_hardware.IsEnabled=ready&&!_frozen;
        _rotate.IsVisible=hasImage;_rotate.IsEnabled=ready;
        _zoomTools.IsVisible=_zoomPresets.IsVisible=hasImage;
        foreach(var c in new[]{_zoomOut,_fit,_zoomIn})c.IsEnabled=ready&&hasImage;
        _rescan.IsVisible=hasImage&&(!_cameraLive||_frozen);_rescan.IsEnabled=ready&&hasImage&&(!_cameraLive||_frozen);
        _clearRegion.IsVisible=hasImage||_searchRegion is not null;
        _viewTransformGroup.IsVisible=_freeze.IsVisible||_rotate.IsVisible;
        _viewZoomGroup.IsVisible=hasImage;
        _viewRecognitionGroup.IsVisible=_clearRegion.IsVisible||_rescan.IsVisible||_clear.IsVisible;
        _pdfOptions.IsVisible=actions.File&&_pdf is not null;
        _prev.IsEnabled=ready&&_page>0;_next.IsEnabled=ready&&_pdf is not null&&_page+1<_pdf.Count;
        _pageText.Text=_pdf is null?"":$"{_page+1} / {_pdf.Count}";
        _all.IsEnabled=_sound.IsEnabled=_hide.IsEnabled=_timeout.IsEnabled=_sensitivity.IsEnabled=ready;
        _dashboard.SourceMode(actions.Camera,SelectedProfile is not null);
        _diagnosticCard.IsVisible=actions.Camera||hasImage;
        UpdateSourceSummary();
    }
    private void UpdateSourceSummary()
    {
        UpdatePreviewStatus();
        _sourceTitle.IsVisible=_inputKind!=ScannerInputKind.Camera;
        _sourceTitle.Text=_inputKind switch
        {
            ScannerInputKind.File=>_pdf is not null?T("PDF-документ","PDF-документ","PDF document"):T("Файл","Файл","File"),
            ScannerInputKind.Clipboard=>T("Буфер обмена","Буфер обміну","Clipboard"),
            _=>""
        };
        UpdateTransportSummary();
        bool warning=_sourceError.Length>0||NetworkFailed;
        var iconState=(warning?Icon.Warning:_cameraLive?Icon.Camera:_inputKind==ScannerInputKind.Clipboard?Icon.ClipboardPaste:_inputKind==ScannerInputKind.File?Icon.DocumentOnePage:Icon.Camera,warning?"#C58A24":"");
        if(_sourceIconState is not { } previousIcon||previousIcon!=iconState){var glyph=ActionIconVectors.Create(iconState.Item1);if(iconState.Item2.Length>0)glyph.Foreground=new SolidColorBrush(Color.Parse(iconState.Item2));_sourceIcon.Content=glyph;_sourceIconState=iconState;}
        _sourceProgress.IsVisible=_active&&_inputKind==ScannerInputKind.Camera&&_sourceError.Length==0&&
            ((_cameraOpening&&!NetworkLive&&(!_cameraLive||_bitmap is null))||
             (NetworkLive&&!_networkEnded&&(_networkState is NetworkCameraState.Connecting or NetworkCameraState.Retrying)));
        _sourceInfo.Text=_sourceError.Length>0?_sourceError:_busy&&!_keepPreview?T("Выполняется операция…","Виконується операція…","Working…"):StaticSource?(_staticSource+(_bitmap is null?"":$" · {_bitmap.PixelSize.Width} × {_bitmap.PixelSize.Height}")):
            NetworkLive?(_frozen?T("Стоп-кадр","Стоп-кадр","Frozen"):NetworkCameraDialog.StateText(_networkState))+(_networkWidth>0?$" · {_networkWidth}×{_networkHeight}":""):_cameraLive?(_frozen?T("Стоп-кадр","Стоп-кадр","Frozen"):_bitmap is null?T("Ожидание кадра…","Очікування кадру…","Waiting for frame…"):T("Камера работает","Камера працює","Camera running")+$" · {_bitmap.PixelSize.Width} × {_bitmap.PixelSize.Height}"):
            _inputKind==ScannerInputKind.File?T("Файл не открыт","Файл не відкрито","No file open"):
            _inputKind==ScannerInputKind.Clipboard?T("Нет загруженных данных","Немає завантажених даних","No imported data"):
            !_profileStoreOk?T("Хранилище сетевых камер недоступно. Локальные камеры доступны.","Сховище мережевих камер недоступне. Локальні камери доступні.","Network camera storage unavailable. Local cameras remain available."):
            SelectedCamera is null?T("Камера не выбрана","Камеру не обрано","No camera selected"):
            T("Камера остановлена","Камеру зупинено","Camera stopped");
        if(_cameraLive&&!_frozen&&_sourceError.Length==0&&!NetworkFailed)
            _sourceInfo.Text+=" · "+VideoRatesText();
        ToolTip.SetTip(_sourceInfo,_cameraLive?T("Приём / распознавание, среднее за 5 с","Приймання / розпізнавання, середнє за 5 с","Receive / recognition, 5 s average"):null);
        ObserveProtocolSource();
    }
    private static string PassName(ScanPass pass) => pass switch
    {
        ScanPass.Original => T("Исходный кадр", "Вихідний кадр", "Original"),
        ScanPass.Global => T("Глобальный порог", "Глобальний поріг", "Global threshold"),
        ScanPass.Contrast => T("Контраст", "Контраст", "Contrast"),
        ScanPass.Sharp => T("Резкость", "Різкість", "Sharpen"),
        ScanPass.Local => T("Локальный порог", "Локальний поріг", "Local threshold"),
        ScanPass.Inverted => T("Инверсия", "Інверсія", "Inversion"),
        ScanPass.Region => T("Область кадра", "Ділянка кадру", "Region"),
        ScanPass.Enlarged => T("Увеличение", "Збільшення", "Upscale"),
        _ => T("Уменьшение", "Зменшення", "Downscale")
    };
    // The preview footer is a user-facing state, not a trace of recognition passes.
    private const long PreviewStatusHoldMs=3000;
    private readonly TextBlock _previewMetrics=new(){FontSize=11,VerticalAlignment=VerticalAlignment.Center,Opacity=0.75,IsVisible=false};
    private int _previewStatusGeneration=-1,_previewStatusEpoch=-1,_previewResultCount;
    private long _previewResultUntil,_previewLocatedUntil,_previewErrorUntil;
    private string _previewError="";
    private bool _previewScanInProgress;

    private void ResetPreviewStatusScope()
    {
        if(_previewStatusGeneration==_generation&&_previewStatusEpoch==_freezeEpoch)return;
        _previewStatusGeneration=_generation;_previewStatusEpoch=_freezeEpoch;
        _previewResultCount=0;_previewResultUntil=_previewLocatedUntil=_previewErrorUntil=0;_previewError="";_previewScanInProgress=false;
    }
    private void SetPreviewStatus(string text)
    {
        if(_status.Text!=text)_status.Text=text;
    }
    private void ReportPreviewError(string text,bool protocolError=true)
    {
        ResetPreviewStatusScope();
        if(protocolError&&_active&&Environment.TickCount64>=_previewErrorUntil)
            _protocol.Add(1,ProtocolLevel.Error,"Ошибка обработки или распознавания","Помилка обробки або розпізнавання","Processing or recognition error");
        _previewError=text;_previewErrorUntil=Environment.TickCount64+PreviewStatusHoldMs;
        _previewScanInProgress=false;UpdatePreviewStatus();
    }
    private void UpdatePreviewStatus()
    {
        ResetPreviewStatusScope();
        long now=Environment.TickCount64;
        if(!_busy)_previewScanInProgress=false;
        string search=_searchRegion is not null?T("Поиск в выделенной области…","Пошук у виділеній ділянці…","Searching selected region…"):
            T("Поиск QR-кодов…","Пошук QR-кодів…","Searching for QR codes…");
        string text;
        if(_sourceError.Length>0)text=_sourceError;
        else if(NetworkFailed)text=NetworkCameraDialog.StateText(_networkState);
        else if(NetworkLive&&_networkState==NetworkCameraState.Retrying)text=NetworkCameraDialog.StateText(_networkState);
        else if(NetworkLive&&_networkState==NetworkCameraState.Connecting||_cameraOpening&&!_cameraLive)
            text=T("Подключение к камере…","Підключення до камери…","Connecting to camera…");
        else if(now<_previewErrorUntil)text=_previewError;
        else if(_cameraLive&&!_frozen)
        {
            if(_hits.Count>0&&now>=_previewResultUntil)
            {
                _previewResultCount=_hits.Count;_previewResultUntil=now+PreviewStatusHoldMs;
            }
            if(_bitmap is null)text=T("Ожидание первого кадра…","Очікування першого кадру…","Waiting for first frame…");
            else if(_previewResultCount>0&&now<_previewResultUntil)
                text=T("Распознано QR-кодов","Розпізнано QR-кодів","QR codes recognized")+$": {_previewResultCount}";
            else if(now<_previewLocatedUntil)
                text=T("QR-код обнаружен, данные не прочитаны","QR-код виявлено, дані не прочитано","QR code detected; not decoded");
            else text=search;
        }
        else if(_previewScanInProgress)
            text=_frozen?T("Стоп-кадр · Распознавание…","Стоп-кадр · Розпізнавання…","Frozen frame · Recognizing…"):search;
        else if(_hits.Count>0)
        {
            int valid=_hits.Count(h=>h.Payload.Allowed(_all.IsChecked==true));
            int invalid=_hits.Count(h=>h.Payload.Kind==ScannerKind.Invalid);
            text=T("Распознано QR-кодов","Розпізнано QR-кодів","QR codes recognized")+$": {_hits.Count} · "+T("Подходящих","Відповідних","Eligible")+$": {valid} · "+T("Некорректных","Некоректних","Invalid")+$": {invalid}"+(valid>0?" · "+T("Нажмите на QR-код","Натисніть на QR-код","Select a QR code"):"");
        }
        else if(_bitmap is not null)
            text=_diagnostics is {Located:true}?T("QR обнаружен, данные не прочитаны","QR виявлено, дані не прочитано","QR detected; decoding failed"):
                _diagnostics is null?search:T("QR-коды не найдены","QR-коди не знайдено","No QR codes found");
        else text=_inputKind==ScannerInputKind.Camera?T("Камера остановлена","Камеру зупинено","Camera stopped"):
            T("Ожидание данных","Очікування даних","Waiting for input");
        if(_frozen&&!_previewScanInProgress&&_sourceError.Length==0&&!NetworkFailed&&now>=_previewErrorUntil)
            text=T("Стоп-кадр","Стоп-кадр","Frozen frame")+" · "+text;
        SetPreviewStatus(text);
        var sourcePixels=_displayPixels?.AnalysisBitmap;
        string metrics=_bitmap is { } bitmap?$"{sourcePixels?.Width??bitmap.PixelSize.Width} × {sourcePixels?.Height??bitmap.PixelSize.Height}":"";
        if(_cameraLive&&!_frozen)metrics+=(metrics.Length>0?" · ":"")+VideoRatesText();
        ToolTip.SetTip(_previewMetrics,_cameraLive?T("Приём / распознавание, среднее за 5 с","Приймання / розпізнавання, середнє за 5 с","Receive / recognition, 5 s average"):null);
        if(_previewMetrics.Text!=metrics)_previewMetrics.Text=metrics;
        _previewMetrics.IsVisible=metrics.Length>0;
    }
    private void UpdateStatus()
    {
        ResetPreviewStatusScope();_previewScanInProgress=false;
        long now=Environment.TickCount64;
        if(_cameraLive&&!_frozen&&_hits.Count==0&&_diagnostics is {Located:true})
            _previewLocatedUntil=now+PreviewStatusHoldMs;
        if(_cameraLive&&!_frozen&&_hits.Count>0)
        {
            _previewLocatedUntil=0;
            // Retain the last displayed count across short misses and unstable counts.
            // A different count can replace it after the minimum display interval.
            if(_hits.Count==_previewResultCount||now>=_previewResultUntil)
            {
                _previewResultCount=_hits.Count;_previewResultUntil=now+PreviewStatusHoldMs;
            }
        }
        ShowDiagnostics(_diagnostics); _dashboard.Mode(_cameraLive,_frozen);UpdateSourceSummary();
        _dashboard.FilterChanged(_hits.Count(h=>h.Payload.Allowed(_all.IsChecked==true)),_hits.Count(h=>h.Payload.Kind==ScannerKind.Invalid));
    }
    private void ShowDiagnostics(ScanDiagnostics? value)
    {
        _diagnosticsText.IsVisible = true;
        if (value is not { } d) { _diagnosticsText.Text = "—"; return; }
        string detail=T("Метод","Метод","Method")+": "+PassName(d.Pass)+" · "+T("Попыток","Спроб","Attempts")+$": {d.Attempts} · {d.Milliseconds} ms"+(d.SuccessfulPass is { } success?" · "+T("Успех","Успіх","Success")+": "+PassName(success):"");
        if(_diagnosticsText.Text!=detail)_diagnosticsText.Text=detail;
    }
    private Action<ScanDiagnostics> Progress(int generation, bool live, int epoch = -1)
    {
        // Live scans publish only completed diagnostics via InstallFrame/UpdateStatus.
        // No per-pass dispatcher traffic competes with camera preview and connection animation.
        if(live)return _=>{};
        int scope=Volatile.Read(ref _freezeEpoch);
        long last=0;
        return d=>{
            long now=Environment.TickCount64;
            if(last!=0&&now-last<250)return;last=now;
            Dispatcher.UIThread.Post(()=>{
                if(!_active||generation!=_generation||scope!=_freezeEpoch||_modal||!_busy)return;
                if(!d.Complete){ResetPreviewStatusScope();_previewScanInProgress=true;UpdatePreviewStatus();}
                ShowDiagnostics(d);
            });
        };
    }
    private void DropHits()
    {
        foreach (var h in _hits) h.Dispose();
        _hits.Clear(); _regions.Clear();
    }
    private void DropImage()
    {
        _surface.Children.Clear(); _bitmap?.Dispose(); _bitmap = null; _displayPixels?.Dispose(); _displayPixels=null; DropHits(); _textSource = false; _diagnostics = null;_shownAnalyzed=false;
    }
    private async Task ClearSource()
    {
        int stoppingGeneration=Interlocked.Increment(ref _generation)-1; _cameraLive = false; _frozen = false; Interlocked.Increment(ref _freezeEpoch);
        var cancel=_networkCancel;var networkTask=_networkTask;_networkCancel=null;_networkTask=null;
        var capture=_capture;_capture=null;
        var setup=Interlocked.Exchange(ref _liveSetup,null);
        // CancelAsync marks the token canceled before returning; don't wait for
        // a pool worker before interrupting the native input. Calibration
        // cleanup must not contend with a still-running decoder.
        var cancellation=cancel?.CancelAsync()??Task.CompletedTask;
        void StopStage(string stage)=>CameraLifecycleLog.Mark("camera "+stoppingGeneration+" / "+stage);
        // CameraShutdown runs this on a dedicated teardown owner. Do not wait
        // for an async continuation on the UI or on a saturated ThreadPool.
        _cameraShutdown.Begin(()=>
        {
            try
            {
                try{StopStage("cancel callbacks wait");cancellation.GetAwaiter().GetResult();}
                finally
                {
                    try{if(networkTask is not null){StopStage("network owner wait");networkTask.GetAwaiter().GetResult();}}
                    finally{if(setup is not null){StopStage("calibration cancel");setup.Cancel();}}
                }
            }
            finally
            {
                cancel?.Dispose();
                if(capture is not null)
                {
                    try{StopStage("USB capture stop");capture.StopAsync().GetAwaiter().GetResult();}
                    finally{StopStage("USB capture dispose");capture.Dispose();}
                }
                StopStage("teardown owner complete");
            }
            return Task.CompletedTask;
        },cancel is not null||networkTask is not null||capture is not null||setup is not null);
        FlushCameraPreview();_cameraPreviewProfile=null;
        _videoRatesTimer.Stop();Interlocked.Exchange(ref _videoSession,null)?.End();
        CancelRegionGesture();
        _previewZoomAnchor=null;
        var panPointer=_previewPanPointer;_previewPanPointer=null;
        if(panPointer is not null)panPointer.Capture(null);
        _scroll.Offset=default;
        ResetSamples(); _quality = _analyzedQuality = null; _selectedBurstCount = 0;
        _searchRegion=null;_dashboard.Clear();
        _cameraIdentity = null; _focusControl = _exposureControl = null; _hardwareProbed = _hardwareError = false;
        _networkState=NetworkCameraState.Stopped;_networkProtocol=_networkEngine=_networkFormat="";_networkTls=false;_networkRetries=0;
        DropImage(); _pdf?.Dispose(); _pdf = null; _page = _rotation = 0; _zoom = 1; _scannerActualPreset=false;
        _networkEnded=false;_networkDecodeMs=null;_networkWidth=_networkHeight=0;_decoderStreamSample=null;_staticSource=_sourceError=_networkDetail="";
        _presence.Clear(); RenderSurface(); Localize(); UpdateControls();
        if(!await _cameraShutdown.WaitAsync())
        {
            _sourceError=T("Остановка камеры не завершилась. Если ошибка сохраняется, перезапустите приложение. Журнал: camera-lifecycle.log.","Зупинка камери не завершилася. Якщо помилка зберігається, перезапустіть застосунок. Журнал: camera-lifecycle.log.","Camera shutdown did not complete. If the error persists, restart the application. Log: camera-lifecycle.log.");
            UpdateStatus();UpdateControls();
        }
        else if(_networkCancel is null)Volatile.Write(ref _liveSetup,null);
    }
    private async Task ToggleSelectedCamera()
    {
        if(_inputKind!=ScannerInputKind.Camera)return;
        if(ScannerWorkspace.CameraCommand(Workspace) is ScannerCameraCommand.Stop or ScannerCameraCommand.Cancel){await ClearSource();return;}
        if(SelectedProfile is { } p){await StartNetwork(p);return;}
        await StartLocal();
    }
    private async Task StartLocal()
    {
        int selected = LocalIndex;
        if (selected < 0 || selected >= _descriptors.Length) return;
        var descriptor = _descriptors[selected]; var modes = descriptor.Characteristics;
        int mode = _modes.SelectedIndex;
        var characteristic = mode > 0 && mode <= modes.Length ? modes[mode - 1] : modes.OrderBy(c => Math.Abs((long)c.Width*c.Height - 1920L*1080)).First();
        int expected=_generation+1;await ClearSource();if(!_active||_generation!=expected||_cameraShutdown.Pending)return;
        int generation = _generation; _cameraLive = true; _lastPreview = 0; _scanSequence = 0;
        var session=_videoJournal.Begin("USB / Media Foundation",generation);_videoSession=session;_videoRatesTimer.Start();
        try
        {
            var capture = await descriptor.OpenAsync(characteristic, scope => OnCameraFrame(scope, generation));
            if (!_active || generation != _generation) { capture.Dispose(); return; }
            _capture = capture; await capture.StartAsync();
            if (!_active || generation != _generation) return;
            _cameraIdentity=descriptor.Identity as string;RememberCamera();Localize();UpdateControls();
            await ProbeHardware();
        }
        catch(Exception ex) { session.Failure(NetworkCameraState.Error,NetworkCameraSource.SafeFailure(ex));if(generation==_generation)await ClearSource();throw; }
    }
    private async Task StartNetwork(NetworkCameraProfile profile,Window? dialogOwner=null)
    {
        if(!_active||!_profileStoreOk||!profile.Validate(out var uri)){_sourceError=T("Проверьте профиль через шестерёнку рядом со списком камер.","Перевірте профіль через шестерню біля списку камер.","Check the profile using the settings button next to the camera list.");return;}
        if(profile.UsesNativeVideoDecoder&&!NetworkFfmpegManager.IsReady)
        {
            if((dialogOwner??Owner) is not { } owner)return;
            await FfmpegComponentDialog.Show(owner);if(!NetworkFfmpegManager.IsReady||!_active)return;
        }
        int expected=_generation+1;await ClearSource();if(!_active||_generation!=expected||_cameraShutdown.Pending)return;
        int generation=_generation;_cameraLive=true;_lastPreview=0;_scanSequence=0;RememberCamera();
        _cameraPreviewProfile=profile;
        _rotation=Math.Clamp(profile.PreviewRotation,0,3);
        _zoom=double.IsFinite(profile.PreviewZoom)?Math.Clamp(profile.PreviewZoom,.25,8):1; _scannerActualPreset=false;
        RenderSurface();
        _networkDetail="";_networkProtocol=uri.Scheme.ToUpperInvariant();_networkEngine="libavformat";_networkState=NetworkCameraState.Connecting;_networkTls=false;_networkRetries=0;_networkLastTelemetry=0;
        var session=_videoJournal.Begin(_networkProtocol+" / "+_networkEngine,generation);_videoSession=session;_videoRatesTimer.Start();
        session.Configuration(profile.Fps,profile.TimeoutSeconds,profile.Srt?profile.SrtLatencyMs:null,profile.PacketTimeoutMs,profile.PictureTimeoutMs);
        var cancel=new CancellationTokenSource();_networkCancel=cancel;
        Localize();UpdateControls();
        void StartStage(string stage)=>CameraLifecycleLog.Mark("camera "+generation+" / "+stage);
        StartStage("start queued");
        _networkTask=CameraNativeActivity.Start(()=>
        {
            try
            {
                StartStage("network owner entered");
                cancel.Token.ThrowIfCancellationRequested();
                if(generation!=Volatile.Read(ref _generation))return;
                VideoPreviewTarget.Current.Value=_videoPreviewTarget;
                var setup=profile.UsesNativeVideoDecoder||uri.Scheme is "http" or "https"?new LiveVideoSetup.Session(CodecKey(profile),profile.Fps,_videoPreviewTarget,cancel.Token,StartStage):null;
                LiveVideoSetup.Current.Value=setup;
                if(cancel.IsCancellationRequested||generation!=Volatile.Read(ref _generation))return;
                Volatile.Write(ref _liveSetup,setup);
                if(cancel.IsCancellationRequested||generation!=Volatile.Read(ref _generation))
                {Interlocked.CompareExchange(ref _liveSetup,null,setup);return;}
                StartStage("network run enter");
                NetworkCameraSource.Run(profile,(bytes,sample)=>OnNetworkFrame(bytes,sample,generation),
                    (state,retries)=>Dispatcher.UIThread.Post(()=>NetworkStateChanged(generation,state,retries)),cancel.Token,diagnostic:detail=>Dispatcher.UIThread.Post(()=>{if(generation==_generation&&NetworkLive){_networkDetail=detail;ShowNetworkState();}}),
                    streamCodec:codec=>Dispatcher.UIThread.Post(()=>{if(generation==_generation&&NetworkLive&&(_streamCodec!=codec||_codecProfileKey!=CodecKey(profile))){_streamCodec=codec;_codecProfileKey=CodecKey(profile);UpdateControls();}}),journal:session).GetAwaiter().GetResult();
                StartStage("network run returned");
            }
            catch(OperationCanceledException) when(cancel.IsCancellationRequested){StartStage("startup or network canceled");}
            catch(Exception ex){StartStage("network owner failed");session.Failure(NetworkCameraState.Error,NetworkCameraSource.SafeFailure(ex));Dispatcher.UIThread.Post(()=>NetworkStateChanged(generation,NetworkCameraState.Error,_networkRetries));}
            finally
            {
                StartStage("network owner exit");
                Dispatcher.UIThread.Post(()=>
                {
                    if(generation!=_generation||!NetworkLive||_networkEnded)return;
                    NetworkStateChanged(generation,NetworkCameraState.Error,_networkRetries);
                });
            }
        });
    }
    private void NetworkStateChanged(int generation,NetworkCameraState state,int retries)
    {
        if(!_active||generation!=_generation||!NetworkLive||_networkEnded)return;
        var previous=_networkState;
        bool wasWaiting=previous is NetworkCameraState.Connecting or NetworkCameraState.Retrying;
        bool waiting=state is NetworkCameraState.Connecting or NetworkCameraState.Retrying;
        _networkState=state;_networkRetries=retries;
        _networkEnded=!waiting&&state!=NetworkCameraState.Receiving;
        // Invalidate outstanding frames and clear diagnostics only on actual stream loss.
        if(previous==NetworkCameraState.Receiving&&state!=NetworkCameraState.Receiving)
        {
            _networkTls=false;_networkDecodeMs=null;_networkWidth=_networkHeight=0;_decoderStreamSample=null;_networkFormat="";
            if(!_frozen)
            {
                Interlocked.Increment(ref _freezeEpoch);ResetSamples();DropImage();_quality=_analyzedQuality=null;_selectedBurstCount=0;
                _dashboard.Clear();_presence.Clear();RenderSurface();UpdateStatus();
            }
        }
        ShowNetworkState();
        // A retry-counter change does not change the workspace or its camera command.
        if(previous!=state&&!(wasWaiting&&waiting))UpdateControls();
    }
    private async Task OpenLiveSetup()
    {
        if(_calibrationDialogOpen||_busy||_modal||Owner is not { } owner||SelectedProfile is not { } profile)return;
        string key=CodecKey(profile);
        bool Attached()=>_active&&_inputKind==ScannerInputKind.Camera&&SelectedProfile is { } current&&CodecKey(current)==key&&current.Fps==profile.Fps;
        LiveVideoSetupDialog.CaptureState State()=>!Attached()?LiveVideoSetupDialog.CaptureState.Unavailable:
            !NetworkLive?LiveVideoSetupDialog.CaptureState.Stopped:_networkEnded?LiveVideoSetupDialog.CaptureState.Failed:
            _networkState==NetworkCameraState.Receiving?(_frozen?LiveVideoSetupDialog.CaptureState.Frozen:LiveVideoSetupDialog.CaptureState.Receiving):
            _networkState==NetworkCameraState.Retrying?LiveVideoSetupDialog.CaptureState.Retrying:LiveVideoSetupDialog.CaptureState.Connecting;
        LiveVideoSetup.Session? CurrentSetup()=>Attached()&&NetworkLive?Volatile.Read(ref _liveSetup):null;
        async Task Start(Window parent)
        {
            if(!Attached()||!_profileStoreOk)return;
            // Same scanner capture and cancellation source; no second camera connection.
            await StartNetwork(profile,parent);
        }
        async Task Stop(){if(Attached()&&NetworkLive)await ClearSource();}
        _calibrationDialogOpen=true;UpdateControls();
        try
        {
            await LiveVideoSetupDialog.Show(owner,key,profile.Fps,CurrentSetup,State,Start,Stop,profile.ProtocolLabel,profile.UsesNativeVideoDecoder||profile.ProtocolLabel is "HTTP" or "HTTPS",()=>Attached()&&NetworkLive&&!_networkEnded?_decoderStreamSample:null);
        }
        catch{ToolTip.SetTip(_decoderDiagnostics,T("Не удалось открыть настройки декодирования","Не вдалося відкрити налаштування декодування","Could not open decoder setup"));}
        finally{_calibrationDialogOpen=false;UpdateControls();}
    }
    private void UpdateCalibrationStatus()
    {
        var setup=NetworkLive&&!_networkEnded?Volatile.Read(ref _liveSetup):null;var s=setup?.ReadState();
        bool jpeg=NetworkLive&&!_networkEnded&&_decoderStreamSample is { } sample&&sample.Format.Contains("JPEG",StringComparison.OrdinalIgnoreCase);
        // Show the actual decoder category in a compact, right-aligned indicator.
        int state=s?.Active is { } current?(current.Cpu is null?1:2):jpeg?2:0;
        _optimizationStatus.IsVisible=_transportStatus.IsVisible;
        if(_optimizationVisual!=state)
        {
            _optimizationVisual=state;
            string label=state switch{1=>"GPU",2=>"CPU",_=>"—"};
            var row=new StackPanel{Orientation=Orientation.Horizontal,Spacing=3,Margin=new Thickness(6,0,0,0)};
            row.Children.Add(ActionIconVectors.Create(Icon.Pulse,14));row.Children.Add(new TextBlock{Text=label,FontSize=11,VerticalAlignment=VerticalAlignment.Center});_optimizationStatus.Content=row;
        }
        string? detail=s?.Active is { } c?setup!.Label(c):jpeg?"SkiaSharp · JPEG / MJPEG":null;
        if(detail is not null&&s?.Running==true)detail+=" · "+T("Тестирование","Тестування","Testing");
        else if(detail is not null&&s?.OnReserve==true)detail+=" · "+T("Автоматическое переключение на CPU","Автоматичне перемикання на CPU","Automatic CPU fallback");
        else if(detail is not null&&s is {Primary:null,Active:not null})detail+=" · "+T("Начальная конфигурация","Початкова конфігурація","Initial configuration");
        ToolTip.SetTip(_optimizationStatus,detail??T("Декодер не определён","Декодер не визначено","Decoder not established"));
    }
    private void UpdateTransportSummary()
    {
        var profile=SelectedProfile;
        _transportStatus.IsVisible=_inputKind==ScannerInputKind.Camera&&profile is not null;
        UpdateCalibrationStatus();
        if(!_transportStatus.IsVisible||profile is null){_networkProtection.IsVisible=false;_workspaceTransport.IsVisible=false;return;}
        string protocol=profile.ProtocolLabel;
        if(protocol=="?"){_transportStatus.IsVisible=false;_networkProtection.IsVisible=false;_workspaceTransport.IsVisible=false;return;}
        bool plain=(protocol is "HTTP" or "RTSP")||protocol=="SRT"&&!profile.SrtEncrypted;
        bool srtProtected=protocol=="SRT"&&profile.SrtEncrypted&&NetworkCameraProfile.ValidSrtPassphrase(profile.SrtPassphrase);
        bool tlsVerified=(protocol is "HTTPS" or "RTSPS")&&profile.Engine!="ffmpeg"&&NetworkLive&&!_networkEnded&&_networkState==NetworkCameraState.Receiving&&_networkTls;
        // SRT status is the configured security class, not a readout of its receive key state.
        bool secure=srtProtected||tlsVerified;
        ObserveProtocolTransport(protocol,plain,secure);
        string message=plain?T("Небезопасно","Небезпечно","Unsafe"):
            secure?T("Безопасно","Безпечно","Secure"):T("Не проверено","Не перевірено","Unverified");
        string detail=plain?T("Без шифрования. Только демонстрационные карточки.","Без шифрування. Лише демонстраційні картки.","Unencrypted. Demo cards only."):
            srtProtected?T("SRT/AES: пароль задан, шифрование обязательно. Состояние ключей отдельно не проверяется.","SRT/AES: пароль задано, шифрування обов’язкове. Стан ключів окремо не перевіряється.","SRT/AES: passphrase configured, encryption required. Key state is not independently verified."):
            tlsVerified?T("TLS проверен","TLS перевірено","TLS verified"):T("Защита не проверена","Захист не перевірено","Protection unverified");
        if(_transportText.Text!=message||_networkProtection.Content is null)
        {
            _transportText.Text=message;
            var brush=new SolidColorBrush(Color.Parse(secure?"#35A66F":plain?"#D65050":"#C58A24"));
            _transportText.Foreground=brush;
            var glyph=ActionIconVectors.Create(secure?Icon.Shield:Icon.Warning,14);glyph.Foreground=brush;
            _networkProtection.Content=glyph;
        }
        _networkProtection.IsVisible=true;
        ToolTip.SetTip(_networkProtection,detail);ToolTip.SetTip(_transportText,detail);
        Avalonia.Automation.AutomationProperties.SetName(_transportStatus,detail);
        // The source card is hidden outside Camera; its security class remains visible.
        _workspaceTransport.Text=protocol+" · "+message;
        _workspaceTransport.Foreground=_transportText.Foreground;
        _workspaceTransport.IsVisible=_workspaceIndex!=0;
        ToolTip.SetTip(_workspaceTransport,detail);
        Avalonia.Automation.AutomationProperties.SetName(_workspaceTransport,detail);
    }
    private void ShowNetworkState()
    {
        _networkStatus.IsVisible=_inputKind==ScannerInputKind.Camera&&NetworkLive&&_networkFormat.Length>0;
        if(!NetworkLive){_networkStatus.Text=_networkTechnical.Text="";_networkTechnical.IsVisible=false;ToolTip.SetTip(_networkStatus,null);UpdateTransportSummary();return;}
        bool plain=(_networkProtocol is "HTTP" or "RTSP")||_networkProtocol=="SRT"&&SelectedProfile?.SrtEncrypted!=true;bool unverified=_networkProtocol=="RTSPS"&&_networkEngine=="FFmpeg";
        string protection=unverified?T("Защита потока не подтверждена.","Захист потоку не підтверджено.","Transport protection is not verified."):
            plain?T("Без шифрования. Кадры и учётные данные могут быть перехвачены.","Без шифрування. Кадри й облікові дані можуть бути перехоплені.","Unencrypted. Frames and credentials may be intercepted."):
            _networkProtocol=="SRT"?T("SRT/AES: шифрование обязательно по настройкам","SRT/AES: шифрування обов’язкове за налаштуваннями","SRT/AES: encryption required by configuration"):_networkTls?T("TLS проверен","TLS перевірено","TLS verified"):T("TLS ещё не подтверждён","TLS ще не підтверджено","TLS not yet verified");
        // The protocol is already visible in the selector. Only display observed format.
        string format=_networkFormat;
        foreach(string prefix in new[]{_networkProtocol,_networkEngine})
        {
            if(prefix.Length>0&&format.StartsWith(prefix+" / ",StringComparison.OrdinalIgnoreCase))
                format=format[(prefix.Length+3)..];
        }
        var setup=Volatile.Read(ref _liveSetup);var actual=setup?.ReadState();
        string codec=(actual?.Source?.Codec??CurrentStreamCodec) switch{"H264"=>"H.264","H265"=>"HEVC Main","Main10"=>"HEVC Main10","JPEG"=>"JPEG","MJPEG"=>"MJPEG",_=>""};
        if(actual?.Active is { } active&&setup is not null)
        {
            string decoder=active.Cpu is not null?"FFmpeg / CPU":setup.Label(active);
            string config=active.Cpu is { } plan
                ?$"{plan.Workers} {T("пот. декод.","пот. декод.","decode threads")} / {plan.ColorWorkers} {T("пот. цвет","пот. колір","color threads")}"
                :LiveVideoSetupDialog.ReadbackLabel(active.Readback);
            format=string.Join(" · ",new[]{codec,decoder,config}.Where(s=>s.Length>0));
        }
        _networkStatus.Text=T("Декодер","Декодер","Decoder")+": "+format;
        bool retrying=_networkState is NetworkCameraState.Connecting or NetworkCameraState.Retrying;
        ToolTip.SetTip(_networkStatus,protection+"\n"+_networkFormat+(_networkDecodeMs is { } ms?"\n"+T("Декодирование и подготовка кадра","Декодування та підготовка кадру","Decode and frame preparation")+$": {ms:F1} ms":"")+
            (retrying&&_networkDetail.Length>0?"\n"+_networkDetail:""));
        // Reserve the counter row from the start. Retry details must not resize the panel.
        _networkTechnical.Text=T("Переподключений","Перепідключень","Reconnects")+$": {_networkRetries}";
        _networkTechnical.IsVisible=_networkTechnical.Text.Length>0;
        UpdateSourceSummary();
    }
    private void OnNetworkFrame(SKBitmap bitmap,NetworkCameraSample sample,int generation)
    {
        // Ownership is transferred at callback entry, including failure paths.
        // The ready network image does not need the USB compressed-image mailbox.
        long receivedTimestamp=System.Diagnostics.Stopwatch.GetTimestamp();
        ScannerPixels owner;
        try{owner=new ScannerPixels(bitmap,releaseOnDispatcher:true);}
        catch{ScannerPixels.ClearAndDispose(bitmap);throw;}
        using var owned=owner;
        long now=Environment.TickCount64;
        if(_active&&generation==Volatile.Read(ref _generation)&&!_frozen&&now-Interlocked.Read(ref _networkLastTelemetry)>=1000&&Interlocked.CompareExchange(ref _networkTelemetryPending,1,0)==0)
        {
            Interlocked.Exchange(ref _networkLastTelemetry,now);
            Dispatcher.UIThread.Post(()=>
            {
                try{if(_active&&generation==_generation&&NetworkLive&&!_frozen&&_networkState==NetworkCameraState.Receiving){_decoderStreamSample=sample;_networkTls=sample.Tls;_networkFormat=sample.Format;_networkDecodeMs=sample.DecodeMs;_networkWidth=sample.Width;_networkHeight=sample.Height;_dashboard.AddNetwork(sample);ShowNetworkState();}}
                finally{Interlocked.Exchange(ref _networkTelemetryPending,0);}
            });
        }
        int epoch=Volatile.Read(ref _freezeEpoch);
        // The network decoder already applies the explicit FPS policy. A 33 ms
        // wall-clock admission gate rejects valid 30 fps pictures under jitter.
        // The bounded latest-frame mailboxes handle UI/recognition overload.
        if(!Current(generation,epoch)||_modal||(_busy&&!_keepPreview))return;
        QueueQuality(new PendingDisplay(owned.Share(),generation,epoch,now,receivedTimestamp));
        QueuePresentation(new PendingDisplay(owned.Share(),generation,epoch,now,receivedTimestamp,sample.Timing));
    }
    private bool ReservePreview(int generation,int epoch,long now)
    {
        if(!Current(generation,epoch)||_modal||(_busy&&!_keepPreview))return false;
        long last=Interlocked.Read(ref _lastPreview);
        return now-last>=LiveVideoTiming.PreviewIntervalMs&&Interlocked.CompareExchange(ref _lastPreview,now,last)==last;
    }
    private void QueuePreview(PendingPreview input)
    {
        PendingPreview? obsolete;bool start=false;
        lock(_previewGate)
        {
            if(!Current(input.Generation,input.Epoch)||_waitingPreview is { } waiting&&waiting.ReceivedAt>input.ReceivedAt){obsolete=input;}
            else
            {
                obsolete=_waitingPreview;_waitingPreview=input;
                if(!_previewPending){_previewPending=true;start=true;}
            }
        }
        obsolete?.Dispose();
        if(start)_=Task.Run(DrainPreview);
    }
    private void DrainPreview()
    {
        PendingPreview? input;
        lock(_previewGate){input=_waitingPreview;_waitingPreview=null;}
        if(input is null){FinishPreview();return;}
        ScannerPixels? pixels=null;
        try
        {
            if(Current(input.Generation,input.Epoch)&&LiveVideoTiming.PreviewFresh(input.ReceivedAt,Environment.TickCount64))
                pixels=input.Pixels?.Share()??new ScannerPixels(OpenBitmap(input.Bytes!));
        }
        catch{}
        finally{input.Dispose();}
        if(pixels is null){FinishPreview();return;}
        try
        {
            if(!Current(input.Generation,input.Epoch))return;
            // Recognition can start from original Y before any color work.
            QueueQuality(new PendingDisplay(pixels.Share(),input.Generation,input.Epoch,input.ReceivedAt,input.ReceivedTimestamp));
            QueuePresentation(new PendingDisplay(pixels.Share(),input.Generation,input.Epoch,input.ReceivedAt,input.ReceivedTimestamp));
        }
        finally{pixels.Dispose();FinishPreview();}
    }
    // Independent latest-frame mailbox: never perform YUV scaling on the UI
    // dispatcher or make QR wait for the preview conversion.
    private void QueuePresentation(PendingDisplay input)
    {
        PendingDisplay? obsolete;bool start=false,direct=false;
        var original=input.Pixels.AnalysisBitmap;
        var prepared=input.Pixels.PreparedPresentationBitmap;
        // Detached snapshots are converted by the presentation worker.
        bool needsScale=NetworkLive&&!input.Pixels.HasDeferred&&_videoPreviewTarget.Choose(original.Width,original.Height)!=(original.Width,original.Height);
        lock(_previewGate)
        {
            if(!Current(input.Generation,input.Epoch)||_waitingPresentation is { } waiting&&waiting.ReceivedAt>input.ReceivedAt)obsolete=input;
            else if(!_presentationPending&&!needsScale&&prepared is not null&&VideoPresentationClock.Read(original) is null){obsolete=null;direct=true;}
            else
            {
                obsolete=_waitingPresentation;_waitingPresentation=input;
                if(!_presentationPending){_presentationPending=true;start=true;}
            }
        }
        if(direct){QueueDisplay(input);return;}
        obsolete?.Dispose();if(start)_=Task.Run(DrainPresentation);
    }
    private async Task DrainPresentation()
    {
        while(true)
        {
            PendingDisplay? input;
            lock(_previewGate)
            {
                input=_waitingPresentation;_waitingPresentation=null;
                if(input is null){_presentationPending=false;return;}
            }
            try
            {
                if(!Current(input.Generation,input.Epoch)||!LiveVideoTiming.PreviewFresh(input.ReceivedAt,Environment.TickCount64))continue;
                var source=input.Pixels.PresentationBitmap; // materialize on this worker
                if(NetworkLive&&!input.Pixels.HasDeferred)
                {
                    var size=_videoPreviewTarget.Choose(source.Width,source.Height);
                    if(size!=(source.Width,source.Height))
                    {
                        SKBitmap? preview=VideoBitmapBuffer.Create(size.Width,size.Height);
                        try
                        {
                            if(source.ScalePixels(preview,new SKSamplingOptions(SKFilterMode.Linear)))
                            {input.ScaledPreview=preview;preview=null;}
                        }
                        finally{if(preview is not null)ScannerPixels.ClearAndDispose(preview);}
                    }
                }
                if(!Current(input.Generation,input.Epoch)||!LiveVideoTiming.PreviewFresh(input.ReceivedAt,Environment.TickCount64))continue;
                bool pressure;
                lock(_previewGate)pressure=_waitingPresentation is not null||_waitingDisplay is not null;
                int hold=_presentationClock.Delay(VideoPresentationClock.Read(input.Pixels.AnalysisBitmap),input.Generation,input.Epoch,
                    System.Diagnostics.Stopwatch.GetTimestamp()*1000d/System.Diagnostics.Stopwatch.Frequency,
                    pressure||Environment.TickCount64-input.ReceivedAt>50);
                if(hold>0)
                {
                    _videoPreviewTarget.MarkPaced(hold);
                    await Task.Delay(hold).ConfigureAwait(false);
                }
                if(!Current(input.Generation,input.Epoch)||!LiveVideoTiming.PreviewFresh(input.ReceivedAt,Environment.TickCount64))continue;
                QueueDisplay(input);input=null; // ownership transferred
            }
            catch{}
            finally{input?.Dispose();}
        }
    }
    private void FinishPreview()
    {
        bool start;
        lock(_previewGate){start=_waitingPreview is not null;if(!start)_previewPending=false;}
        if(start)_=Task.Run(DrainPreview);
    }
    // Preview and quality are independent consumers. Neither owns the other's queue.
    private void QueueQuality(PendingDisplay input)
    {
        PendingDisplay? obsolete;bool start=false;
        lock(_previewGate)
        {
            if(!Current(input.Generation,input.Epoch)||_waitingQuality is { } waiting&&waiting.ReceivedAt>input.ReceivedAt)obsolete=input;
            else
            {
                obsolete=_waitingQuality;_waitingQuality=input;
                if(!_qualityPending){_qualityPending=true;start=true;}
            }
        }
        obsolete?.Dispose();
        if(start)_=Task.Run(DrainQuality);
    }
    private void DrainQuality()
    {
        while(true)
        {
            PendingDisplay? input;
            lock(_previewGate)
            {
                input=_waitingQuality;_waitingQuality=null;
                if(input is null){_qualityPending=false;return;}
            }
            using(input)
            {
                if(Current(input.Generation,input.Epoch)&&LiveVideoTiming.PreviewFresh(input.ReceivedAt,Environment.TickCount64))
                    SampleCamera(input.Pixels.Share(),input.Generation,input.Epoch,input.ReceivedAt);
            }
        }
    }
    private void UpdateLiveQuality()
    {
        var report=Volatile.Read(ref _qualityReport);
        if(report is null||ReferenceEquals(report,_shownQualityReport)||!Current(report.Generation,report.Epoch))return;
        _shownQualityReport=report;_quality=report.Quality;_dashboard.AddFrame(report.Quality,true,false);
    }
    private void QueueDisplay(PendingDisplay input)
    {
        PendingDisplay? obsolete;bool post=false;
        lock(_previewGate)
        {
            if(!Current(input.Generation,input.Epoch)||_waitingDisplay is { } waiting&&waiting.ReceivedAt>input.ReceivedAt){obsolete=input;}
            else
            {
                obsolete=_waitingDisplay;_waitingDisplay=input;
                if(!_displayPending){_displayPending=true;post=true;}
            }
        }
        obsolete?.Dispose();
        if(post)PostDisplay();
    }
    private void PostDisplay()
    {
        try{Dispatcher.UIThread.Post(DrainDisplay);}
        catch
        {
            PendingDisplay? obsolete;
            lock(_previewGate){obsolete=_waitingDisplay;_waitingDisplay=null;_displayPending=false;}
            obsolete?.Dispose();
        }
    }
    private void DrainDisplay()
    {
        PendingDisplay? input;
        lock(_previewGate){input=_waitingDisplay;_waitingDisplay=null;}
        try
        {
            if(input is null||!Current(input.Generation,input.Epoch)||_modal||(_busy&&!_keepPreview)||
                !LiveVideoTiming.PreviewFresh(input.ReceivedAt,Environment.TickCount64))return;
            bool first=_bitmap is null;
            if(_hits.Count>0)return;
            UpdateVideoPreviewTarget();
            var bitmap=input.ScaledPreview??input.Pixels.PreparedPresentationBitmap;
            if(bitmap is null)return; // stale or not yet materialized; never wait on native rendering here
            bool reuse=false;
            if(_bitmap is WriteableBitmap existing&&existing.PixelSize.Width==bitmap.Width&&existing.PixelSize.Height==bitmap.Height)
            {CopyPreview(bitmap,existing);reuse=true;}
            else
            {
                var next=CreatePreview(bitmap);_surface.Children.Clear();_bitmap?.Dispose();_bitmap=next;
            }
            var original=input.Pixels.AnalysisBitmap;
            var previous=_displayPixels?.AnalysisBitmap;
            bool rebuild=!reuse||_shownAnalyzed||_surface.Children.Count==0||_surface.Children[0] is not Image||previous is null||previous.Width!=original.Width||previous.Height!=original.Height;
            _displayPixels?.Dispose();_displayPixels=input.Pixels.Share();_shownAnalyzed=false;
            if(rebuild)RenderSurface();else _surface.Children[0].InvalidateVisual();
            long presentedTimestamp=System.Diagnostics.Stopwatch.GetTimestamp();
            double delay=ScannerPreviewTiming.Milliseconds(input.ReceivedTimestamp,presentedTimestamp);
            _dashboard.AddPreviewDelay(delay,input.Timing,presentedTimestamp,NetworkLive,input.Generation,input.Epoch);
            if(NetworkLive){_videoPreviewTarget.MarkDisplayed();Volatile.Read(ref _liveSetup)?.Previewed(input.Pixels.AnalysisBitmap);}
            var session=Volatile.Read(ref _videoSession);if(session?.Generation==input.Generation)session.Preview(delay);
            if(first)UpdateControls(); // the existing rate timer refreshes the source summary
        }
        catch{}
        finally
        {
            input?.Dispose();bool again;
            lock(_previewGate){again=_waitingDisplay is not null;if(!again)_displayPending=false;}
            if(again)PostDisplay();
        }
    }
    private void ResetSamples()
    {
        PendingPreview? obsolete;PendingDisplay? oldDisplay,oldQuality,oldPresentation;
        lock(_previewGate)
        {
            obsolete=_waitingPreview;_waitingPreview=null;oldDisplay=_waitingDisplay;_waitingDisplay=null;
            oldQuality=_waitingQuality;_waitingQuality=null;_waitingMiss=null;
            oldPresentation=_waitingPresentation;_waitingPresentation=null;
        }
        obsolete?.Dispose();oldDisplay?.Dispose();oldQuality?.Dispose();oldPresentation?.Dispose();
        Volatile.Write(ref _qualityReport,null);_shownQualityReport=null;
        ScannerPixels? best,latest;
        lock (_sampleGate)
        {
            best=_bestPixels;latest=_latestPixels;
            CryptographicOperations.ZeroMemory(_thumbnail);
            _bestPixels = _latestPixels = null; _bestQuality = _latestQuality = null;
            _thumbnail = []; _sampleCount = 0; _burstStarted = _latestSampleAt = _bestSampleAt = 0;
            Interlocked.Exchange(ref _lastRecognitionCompletedAt,0);
        }
        best?.Dispose();latest?.Dispose();
    }
    private bool Current(int generation,int epoch) => _active && _cameraLive && !_frozen && generation == Volatile.Read(ref _generation) && epoch == Volatile.Read(ref _freezeEpoch);
    private void OnCameraFrame(PixelBufferScope scope, int generation)
    {
        long receivedTimestamp=System.Diagnostics.Stopwatch.GetTimestamp();
        int epoch=Volatile.Read(ref _freezeEpoch);long now=Environment.TickCount64;
        var session=Volatile.Read(ref _videoSession);if(session?.Generation==generation)session.LocalFrame();
        if(!ReservePreview(generation,epoch,now))return;
        try{QueuePreview(new PendingPreview(null,scope.Buffer.CopyImage(),generation,epoch,now,receivedTimestamp));}catch{}
    }
    private void SampleCamera(ScannerPixels pixels,int generation,int epoch,long receivedAt)
    {
        ScannerPixels? retiredLatest=null,retiredBest=null,retiredBurst=null;
        ScannerPixels? selected=null;ScannerImageQuality? selectedQuality=null;int burst=0;
        try
        {
            var bitmap=pixels.AnalysisBitmap;
            byte[] previous;
            lock(_sampleGate)
            {
                if(!Current(generation,epoch)||!LiveVideoTiming.PreviewFresh(receivedAt,Environment.TickCount64))return;
                previous=(byte[])_thumbnail.Clone();
            }
            var thumb=new byte[ScannerQualityMeter.SampleWidth*ScannerQualityMeter.SampleHeight];
            ScannerImageQuality q;
            var qualityTimer=System.Diagnostics.Stopwatch.StartNew();
            try{q=ScannerQualityMeter.Measure(bitmap,thumb,previous);}
            catch{CryptographicOperations.ZeroMemory(thumb);throw;}
            finally{CryptographicOperations.ZeroMemory(previous);}
            var session=Volatile.Read(ref _videoSession);if(session?.Generation==generation)session.Quality(bitmap.Width,bitmap.Height,qualityTimer.Elapsed.TotalMilliseconds);
            lock(_sampleGate)
            {
                if(!Current(generation,epoch)||!LiveVideoTiming.PreviewFresh(receivedAt,Environment.TickCount64))
                {CryptographicOperations.ZeroMemory(thumb);return;}
                CryptographicOperations.ZeroMemory(_thumbnail); _thumbnail=thumb;
                Volatile.Write(ref _qualityReport,new QualityReport(q,generation,epoch,receivedAt));
                retiredLatest=_latestPixels;_latestPixels=pixels.Share();_latestQuality=q;
                long now=Environment.TickCount64;
                bool sparse=_latestSampleAt!=0&&receivedAt-_latestSampleAt>=LiveVideoTiming.ScanIntervalMs;
                _latestSampleAt=receivedAt;
                // Retain only the best frame of a short, current burst, including while QR is busy.
                if(_sampleCount>0&&(!LiveVideoTiming.ScanFresh(_burstStarted,now)||!LiveVideoTiming.ScanFresh(_bestSampleAt,now)))
                {retiredBurst=_bestPixels;_bestPixels=null;_bestQuality=null;_sampleCount=0;_bestSampleAt=0;}
                if(LiveVideoTiming.ScanFresh(receivedAt,now))
                {
                    if(_sampleCount==0)_burstStarted=receivedAt;
                    // Prefer the newer frame when scores tie.
                    if(_bestQuality is null||q.Score>=_bestQuality.Score)
                    {
                        retiredBest=_bestPixels;_bestPixels=pixels.Share();_bestQuality=q;_bestSampleAt=receivedAt;
                    }
                    _sampleCount++;
                    if((LiveVideoTiming.ScanReady(_sampleCount,_burstStarted,now,sparse)||Interlocked.Read(ref _lastRecognitionCompletedAt)>=_burstStarted)&&!_busy&&
                        Interlocked.CompareExchange(ref _pending,1,0)==0)
                    {
                        selected=_bestPixels;selectedQuality=_bestQuality;burst=_sampleCount;
                        Interlocked.Exchange(ref _lastRecognitionCompletedAt,0);
                        _bestPixels=null;_bestQuality=null;_sampleCount=0;_bestSampleAt=0;
                    }
                }
            }
            if(selected is not null&&selectedQuality is not null)
            {
                var input=selected;var quality=selectedQuality;
                var benchmark=Volatile.Read(ref _liveSetup);var trial=benchmark?.RecognitionTrial(input.AnalysisBitmap)??(false,(long?)null);
                var mode=trial.Item1?ScannerSensitivity.Fast:_scanSensitivity;int seq=Interlocked.Increment(ref _scanSequence);
                _=Task.Run(()=>AnalyzeCamera(input,generation,epoch,mode,seq,quality,burst,benchmark,trial.Item2));selected=null;
            }
        }
        catch{if(selected is not null){selected.Dispose();Interlocked.Exchange(ref _pending,0);}}
        finally{retiredLatest?.Dispose();retiredBest?.Dispose();retiredBurst?.Dispose();pixels.Dispose();}
    }
    private void AnalyzeCamera(ScannerPixels pixels,int generation,int epoch,ScannerSensitivity mode,int sequence,ScannerImageQuality quality,int burst,LiveVideoSetup.Session? benchmark,long? trialRevision)
    {
        Frame? frame=null;
        try
        {
            if(!Current(generation,epoch)){Interlocked.Exchange(ref _pending,0);return;}
            var progress=Progress(generation,true,epoch);
            var selection=_searchRegion;
            var hint=_liveSearch.Begin(generation,epoch,sequence,mode,quality,selection);
            frame=DecodeBitmap(pixels.AnalysisBitmap,mode,true,sequence,d=>{if(Current(generation,epoch))progress(d);},selection,pixels,hint);
            if(!Current(generation,epoch)){frame.Dispose();frame=null;ReleaseRecognition(generation,epoch);return;}
            if(hint is not null&&Current(generation,epoch))_liveSearch.Observe(generation,epoch,sequence,frame.Diagnostics);
            if(Current(generation,epoch)&&NetworkLive)
            {
                _videoPreviewTarget.MarkScanned();
                if(mode==ScannerSensitivity.Fast&&ReferenceEquals(benchmark,Volatile.Read(ref _liveSetup)))benchmark?.CompleteRecognition(trialRevision);
            }
            var result=frame;
            var session=Volatile.Read(ref _videoSession);
            lock(_recognitionModeGate)
            if(Current(generation,epoch))
            {
                Interlocked.Exchange(ref _lastRecognitionCompletedAt,Environment.TickCount64);
                if(session?.Generation==generation)session.Recognition(result.Diagnostics.Milliseconds,burst);
            }
            if(result.Hits.Count==0)
            {
                // No payload or pixels are needed for an unsuccessful result. Keep only
                // the latest diagnostic result, and release the recognition worker now.
                QueueRecognitionMiss(new RecognitionMiss(result.Diagnostics,quality,burst,generation,epoch,sequence));
                result.Dispose();frame=null;ReleaseRecognition(generation,epoch);return;
            }
            // Only a successful scan needs a full-color annotated image. Do
            // its one-time materialization on the recognition worker.
            if(Current(generation,epoch))_=result.Pixels.Bitmap;
            Dispatcher.UIThread.Post(async ()=>
            {
                try
                {
                    if(!Current(generation,epoch)||_modal||_busy||_calibrationDialogOpen||!AcceptRecognitionResult(generation,epoch,sequence))return;
                    _analyzedQuality=quality; _selectedBurstCount=burst;
                    // Successful results retain their exact full-resolution pixels until UI consumption.
                    InstallFrame(result);
                    await AutoPresent(true);
                }
                catch { if(Current(generation,epoch))ReportPreviewError(T("Ошибка распознавания","Помилка розпізнавання","Recognition failed")); }
                finally { result.Dispose(); ReleaseRecognition(generation,epoch); }
            });
            frame=null;
        }
        catch { frame?.Dispose(); Interlocked.Exchange(ref _pending,0); Dispatcher.UIThread.Post(()=>{if(Current(generation,epoch))ReportPreviewError(T("Ошибка обработки кадра","Помилка обробки кадру","Frame processing failed"));}); }
        finally { pixels.Dispose(); }
    }
    private bool AcceptRecognitionResult(int generation,int epoch,int sequence)
    {
        // UI thread only. An older miss may never clear a newer successful hit.
        if(_appliedRecognitionGeneration!=generation||_appliedRecognitionEpoch!=epoch)
        {_appliedRecognitionGeneration=generation;_appliedRecognitionEpoch=epoch;_appliedRecognitionSequence=-1;}
        if(sequence<=_appliedRecognitionSequence)return false;
        _appliedRecognitionSequence=sequence;return true;
    }
    private void QueueRecognitionMiss(RecognitionMiss miss)
    {
        bool post=false;
        lock(_previewGate)
        {
            if(!Current(miss.Generation,miss.Epoch))return;
            _waitingMiss=miss;
            if(!_missPending){_missPending=true;post=true;}
        }
        if(post)
        {
            try{Dispatcher.UIThread.Post(DrainRecognitionMiss);}
            catch{lock(_previewGate){_waitingMiss=null;_missPending=false;}}
        }
    }
    private void DrainRecognitionMiss()
    {
        RecognitionMiss? miss;
        lock(_previewGate){miss=_waitingMiss;_waitingMiss=null;_missPending=false;}
        if(miss is null||!Current(miss.Generation,miss.Epoch)||_modal||_busy||!AcceptRecognitionResult(miss.Generation,miss.Epoch,miss.Sequence))return;
        _analyzedQuality=miss.Quality;_selectedBurstCount=miss.Burst;
        foreach(var hit in _hits)hit.Dispose();_hits=[];
        _diagnostics=miss.Diagnostics;_shownAnalyzed=false;
        // Only a confirmed absence counts; an undecodable candidate may be the same QR.
        _presence.Observe([],!miss.Diagnostics.Located&&miss.Diagnostics.FinderPoints==0);
        ObserveProtocolInvalid(true,false,!miss.Diagnostics.Located&&miss.Diagnostics.FinderPoints==0);
        _dashboard.AddScan(miss.Diagnostics,0,0,miss.Burst,miss.Quality);
        RenderSurface();UpdateStatus();UpdateControls();
    }
    private void ReleaseRecognition(int generation,int epoch)
    {
        Interlocked.Exchange(ref _pending,0);
        ScannerPixels? selected=null;ScannerImageQuality? quality=null;int burst=0;
        lock(_sampleGate)
        {
            if(!Current(generation,epoch)||_busy||_modal||_bestPixels is null||_bestQuality is null||
                !LiveVideoTiming.ScanFresh(_bestSampleAt,Environment.TickCount64)||Interlocked.CompareExchange(ref _pending,1,0)!=0)return;
            selected=_bestPixels;quality=_bestQuality;burst=_sampleCount;
            _bestPixels=null;_bestQuality=null;_sampleCount=0;_bestSampleAt=0;
            Interlocked.Exchange(ref _lastRecognitionCompletedAt,0);
        }
        var benchmark=Volatile.Read(ref _liveSetup);var trial=benchmark?.RecognitionTrial(selected!.AnalysisBitmap)??(false,(long?)null);
        var mode=trial.Item1?ScannerSensitivity.Fast:_scanSensitivity;int sequence=Interlocked.Increment(ref _scanSequence);
        _=Task.Run(()=>AnalyzeCamera(selected!,generation,epoch,mode,sequence,quality!,burst,benchmark,trial.Item2));
    }
    private async Task ToggleFreeze()
    {
        if(!_cameraLive)return;
        if(_frozen)
        {
            Interlocked.Increment(ref _freezeEpoch); _frozen=false; ResetSamples(); DropImage();
            _quality=_analyzedQuality=null; _selectedBurstCount=0;_dashboard.Clear();
            RenderSurface(); Localize(); UpdateControls(); return;
        }
        ScannerPixels? pixels; ScannerImageQuality? quality;
        lock(_sampleGate)
        {
            // Prefer a recent best candidate, but never use a stale previous burst.
            long now=Environment.TickCount64;
            if(now-_latestSampleAt>2000) { ReportPreviewError(T("Нет свежего кадра камеры","Немає свіжого кадру камери","No recent camera frame")); return; }
            bool useBest=_bestPixels is not null && LiveVideoTiming.ScanFresh(_bestSampleAt,now);
            pixels=(useBest?_bestPixels:_latestPixels)?.Share(); quality=useBest?_bestQuality:_latestQuality;
        }
        if(pixels is null)return;
        _frozen=true; Interlocked.Increment(ref _freezeEpoch); ResetSamples(); Localize(); UpdateControls();
        int gen=_generation; _quality=_analyzedQuality=quality; _selectedBurstCount=0;
        try
        {
            // Materialize full color off the dispatcher, including any FFmpeg lock.
            if(!_active||gen!=_generation||!_frozen)return;
            var prepared=await Task.Run(()=>pixels.Bitmap);
            if(!_active||gen!=_generation||!_frozen)return;
            var preview=CreatePreview(prepared);
            DropImage();_bitmap=preview;_displayPixels=pixels.Share();RenderSurface();
            ResetPreviewStatusScope();_previewScanInProgress=true;UpdatePreviewStatus();
            using var result=await Task.Run(()=>DecodeBitmap(pixels.Bitmap,ScannerSensitivity.Maximum,false,0,Progress(gen,false),_searchRegion,pixels));
            if(!_active||gen!=_generation||!_frozen)return;
            InstallFrame(result);await AutoPresent(false);
        }
        finally{pixels.Dispose();}
    }
    private async Task ProbeHardware()
    {
        if(!_cameraLive||NetworkLive)return;
        if(_cameraIdentity is not { } path){_hardwareProbed=true;RenderHardware();return;}
        int gen=_generation;
        (ScannerCameraProperty?,ScannerCameraProperty?) result;
        try { result=await Task.Run(()=>(ScannerCameraControls.Read(path,ScannerCameraControls.Focus),ScannerCameraControls.Read(path,ScannerCameraControls.Exposure))); }
        catch { result=(null,null); }
        if(gen!=_generation||!_cameraLive)return;
        (_focusControl,_exposureControl)=result; _hardwareProbed=true; RenderHardware();
    }
    private void RenderHardware()
    {
        _hardwareRows.Children.Clear();
        string status=_hardwareError?T("Драйвер отклонил изменение. Проверьте параметры.","Драйвер відхилив зміну. Перевірте параметри.","Driver rejected the change. Check settings."):
            !_hardwareProbed?T("Возможности ещё не проверены","Можливості ще не перевірено","Capabilities not checked"):
            _focusControl is null&&_exposureControl is null?T("Управление недоступно через драйвер KS. Это не доказывает фиксированный фокус.","Керування недоступне через драйвер KS. Це не доводить фіксований фокус.","Controls unavailable via KS driver. This does not prove fixed focus."):
            T("Параметры драйвера; единицы и диапазоны зависят от камеры.","Параметри драйвера; одиниці й діапазони залежать від камери.","Driver values; units and ranges depend on the camera.");
        _controlStatus.Text=status;_controlStatus.IsVisible=_hardwareError;
        AddHardwareRow(T("Фокус","Фокус","Focus"),_focusControl,status);
        AddHardwareRow(T("Экспозиция","Експозиція","Exposure"),_exposureControl,status);
        _probeControls.VerticalAlignment=VerticalAlignment.Center;_probeControls.Margin=new Thickness(0,0,0,3);
        _hardwareRows.Children.Add(_probeControls);
    }
    private void AddHardwareRow(string title,ScannerCameraProperty? p,string hint)
    {
        var row=new StackPanel{Orientation=Orientation.Horizontal,Spacing=4,Margin=new Thickness(0,0,8,3),VerticalAlignment=VerticalAlignment.Center};
        row.Children.Add(new TextBlock{Text=title+":",VerticalAlignment=VerticalAlignment.Center});
        ToolTip.SetTip(row,hint);
        if(p is null){row.Children.Add(new TextBlock{Text=_hardwareProbed?T("Недоступно","Недоступно","Unavailable"):T("Не проверено","Не перевірено","Not checked"),VerticalAlignment=VerticalAlignment.Center});_hardwareRows.Children.Add(row);return;}
        var auto=new CheckBox{Content=T("Авто","Авто","Auto"),IsChecked=p.Auto,IsEnabled=(p.CanAuto&&p.CanManual)||(p.Auto&&p.CanManual)};
        if(p.CanAuto&&!p.CanManual&&!p.Auto)auto.IsEnabled=true;
        var number=new NumericUpDown{Minimum=p.HasRange?p.Min:p.Value,Maximum=p.HasRange?p.Max:p.Value,Increment=p.HasRange?p.Step:1,Value=p.Value,Width=86,IsEnabled=p.CanManual&&!p.Auto,FormatString="0"};
        var apply=new Button{IsEnabled=p.Auto?p.CanAuto:p.CanManual,VerticalAlignment=VerticalAlignment.Center};apply.Classes.Add("preview-tool");ToolIcon(apply,Icon.Checkmark,T("Применить","Застосувати","Apply")+": "+title);
        auto.VerticalAlignment=number.VerticalAlignment=VerticalAlignment.Center;
        auto.IsCheckedChanged+=(_,_)=>{number.IsEnabled=p.CanManual&&auto.IsChecked!=true; apply.IsEnabled=auto.IsChecked==true?p.CanAuto:p.CanManual;};
        apply.Click+=async (_,_)=>await Run(async ()=>
        {
            if(_cameraIdentity is not { } path)return; int gen=_generation;
            bool automatic=auto.IsChecked==true; int value=(int)(number.Value??p.Value);
            Interlocked.Increment(ref _freezeEpoch);
            bool ok; try { ok=await Task.Run(()=>ScannerCameraControls.Apply(path,p,automatic,value)); } catch { ok=false; }
            if(gen!=_generation)return; _hardwareError=!ok; ResetSamples(); DropImage();
            _quality=_analyzedQuality=null; _selectedBurstCount=0; _dashboard.Clear(); RenderSurface(); UpdateStatus(); await ProbeHardware();
        });
        row.Children.Add(auto);row.Children.Add(number);row.Children.Add(apply);_hardwareRows.Children.Add(row);
    }
    private async Task PickFile()
    {
        if (Owner is not { } owner) return;
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = T("Открыть изображение или PDF", "Відкрити зображення або PDF", "Open image or PDF"), AllowMultiple = false, FileTypeFilter = [new FilePickerFileType("Images / PDF") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.webp", "*.gif", "*.pdf"] }, FilePickerFileTypes.All] });
        if (files.Count > 0 && _active) await LoadFile(files[0]);
    }
    private static async Task<byte[]> ReadBounded(Stream stream)
    {
        const int max = 100 * 1024 * 1024;
        if (stream.CanSeek && stream.Length > max) throw new FormatException();
        using var ms = new MemoryStream(); var block = new byte[65536];
        try
        {
            int n; while ((n = await stream.ReadAsync(block)) > 0) { if (ms.Length+n > max) throw new FormatException(); ms.Write(block,0,n); }
            return ms.ToArray();
        }
        finally { CryptographicOperations.ZeroMemory(block); CryptographicOperations.ZeroMemory(ms.GetBuffer()); }
    }
    private async Task LoadFile(IStorageFile file)
    {
        int gen=_generation;
        await using var stream=await file.OpenReadAsync();byte[] bytes=await ReadBounded(stream);
        ScannerPdf? pdf=null;
        try
        {
            if(gen!=_generation||!_active)return;
            bool isPdf=file.Name.EndsWith(".pdf",StringComparison.OrdinalIgnoreCase)||bytes.AsSpan().StartsWith("%PDF-"u8);
            if(isPdf){pdf=await Task.Run(()=>new ScannerPdf(bytes));bytes=[];}
            using var frame=pdf is { } document?await Task.Run(()=>{using var image=document.Render(0,_scanSensitivity==ScannerSensitivity.Maximum);return DecodeBitmap(image,_scanSensitivity,false,0,Progress(gen,false));}):
                await Task.Run(()=>DecodeImage(bytes,_scanSensitivity,false,0,Progress(gen,false)));
            if(gen!=_generation||!_active)return;
            await ClearSource();if(!_active||_generation!=gen+1)return;
            _inputKind=ScannerInputKind.File;_staticSource=file.Name;_pdf=pdf;pdf=null;_page=0;InstallFrame(frame);await AutoPresent(false);
        }
        finally{pdf?.Dispose();CryptographicOperations.ZeroMemory(bytes);}
    }
    private async Task LoadPage(int index, bool preserveView = false)
    {
        if (_pdf is not { } pdf || index < 0 || index >= pdf.Count) return;
        int gen=_generation;var region=preserveView?_searchRegion:null;
        using var frame=await Task.Run(()=>{using var image=pdf.Render(index,_scanSensitivity==ScannerSensitivity.Maximum);return DecodeBitmap(image,_scanSensitivity,false,0,Progress(gen,false),region);});
        if(gen!=_generation||!_active)return;
        if(!preserveView){_rotation=0;_zoom=1;_scannerActualPreset=false;_searchRegion=_dragRegion=null;_regionStart=null;_selectingRegion=false;_dashboard.Clear();}
        _page = index; InstallFrame(frame); await AutoPresent(false);
    }
    private async Task Paste()
    {
        if(Owner?.Clipboard is not { } clipboard)return;
        int gen=_generation;using var image=await clipboard.TryGetBitmapAsync();
        if(gen!=_generation||!_active)return;
        if(image is not null)
        {
            using var ms=new MemoryStream();image.Save(ms,PngBitmapEncoderOptions.Default);byte[] bytes=ms.ToArray();
            try
            {
                using var frame=await Task.Run(()=>DecodeImage(bytes,_scanSensitivity,false,0,Progress(gen,false)));
                if(gen!=_generation||!_active)return;await ClearSource();if(!_active||_generation!=gen+1)return;
                _inputKind=ScannerInputKind.Clipboard;_staticSource=T("Из буфера обмена","З буфера обміну","From clipboard");InstallFrame(frame);await AutoPresent(false);
            }
            finally{CryptographicOperations.ZeroMemory(bytes);CryptographicOperations.ZeroMemory(ms.GetBuffer());}
            return;
        }
        string? text=await clipboard.TryGetTextAsync();
        if(gen!=_generation||!_active)return;
        if(string.IsNullOrEmpty(text)){_sourceError=T("В буфере нет изображения или текста.","У буфері немає зображення чи тексту.","Clipboard contains no image or text.");return;}
        if(text.Length>65536)throw new FormatException();
        ScannerPayload? payload=ScannerPayload.Parse(text);
        try
        {
            await ClearSource();if(!_active||_generation!=gen+1)return;
            _inputKind=ScannerInputKind.Clipboard;_staticSource=T("Из буфера обмена","З буфера обміну","From clipboard");_textSource=true;_hits=[new(payload,.1f,.35f,.8f,.3f)];payload=null;
            RenderSurface();UpdateStatus();UpdateControls();await AutoPresent(false);
        }
        finally{payload?.Dispose();}
    }
    private async Task Rescan()
    {
        if (_bitmap is null || (_cameraLive && !_frozen)) return;
        if (_pdf is not null) { await LoadPage(_page,true); return; }
        int gen = _generation;
        using var pixels=_displayPixels?.Share();if(pixels is null)return;
        using var frame=await Task.Run(()=>DecodeBitmap(pixels.Bitmap,_frozen?ScannerSensitivity.Maximum:_scanSensitivity,false,0,Progress(gen,false),_searchRegion,pixels));
        if(gen==_generation&&_active){InstallFrame(frame);await AutoPresent(false);}
    }
    private sealed class Frame(ScannerPixels pixels,List<ScannerHit> hits,ScanDiagnostics diagnostics,ScannerImageQuality? quality) : IDisposable
    {
        internal ScannerPixels Pixels=pixels;
        internal List<ScannerHit> Hits=hits;
        internal ScanDiagnostics Diagnostics=diagnostics;
        internal ScannerImageQuality? Quality=quality;
        public void Dispose(){Pixels.Dispose();foreach(var h in Hits)h.Dispose();Hits.Clear();}
    }
    private static SKBitmap OpenBitmap(byte[] bytes)
    {
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data) ?? throw new FormatException();
        if (codec.Info.Width < 1 || codec.Info.Height < 1 || (long)codec.Info.Width*codec.Info.Height > 32_000_000) throw new FormatException();
        return SKBitmap.Decode(codec) ?? throw new FormatException();
    }
    private static Frame DecodeImage(byte[] bytes,ScannerSensitivity mode,bool live,int sequence,Action<ScanDiagnostics> progress,ScannerSearchRegion? selection=null)
    {
        using var bitmap = OpenBitmap(bytes);
        return DecodeBitmap(bitmap,mode,live,sequence,progress,selection);
    }
    private static WriteableBitmap CreatePreview(SKBitmap source)
    {
        var preview=new WriteableBitmap(new PixelSize(source.Width,source.Height),new Vector(96,96),Avalonia.Platform.PixelFormat.Bgra8888,Avalonia.Platform.AlphaFormat.Premul);
        try{CopyPreview(source,preview);return preview;}
        catch{preview.Dispose();throw;}
    }
    private static unsafe void CopyPreview(SKBitmap source,WriteableBitmap target)
    {
        using var fb=target.Lock();
        if(source.ColorType==SKColorType.Bgra8888&&source.AlphaType==SKAlphaType.Opaque&&source.GetPixels()!=IntPtr.Zero)
        {
            int stride=checked(source.Width*4),rowBytes=source.RowBytes,height=source.Height;
            if(fb.RowBytes<stride||rowBytes<stride)throw new InvalidOperationException("Invalid framebuffer stride");
            byte* src=(byte*)source.GetPixels();byte* dst=(byte*)fb.Address;
            for(int y=0;y<height;y++)new ReadOnlySpan<byte>(src+y*rowBytes,stride).CopyTo(new Span<byte>(dst+y*fb.RowBytes,stride));
            GC.KeepAlive(source);return;
        }
        var info=new SKImageInfo(source.Width,source.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
        using var pixmap=source.PeekPixels();
        if(pixmap is null||!pixmap.ReadPixels(info,fb.Address,fb.RowBytes,0,0))throw new InvalidOperationException("Cannot copy scanner pixels");
    }
    private static Frame DecodeBitmap(SKBitmap bitmap,ScannerSensitivity mode,bool live,int sequence,Action<ScanDiagnostics> progress,ScannerSearchRegion? selection=null,ScannerPixels? owner=null,ScannerLiveSearch.Hint? hint=null)
    {
        bitmap=owner?.AnalysisBitmap??bitmap;
        var hits = ScannerDecoder.Decode(bitmap,mode,live,sequence,out var diagnostics,progress,selection,hint);
        try
        {
            ScannerImageQuality? quality=null;
            if(!live){var thumb=new byte[ScannerQualityMeter.SampleWidth*ScannerQualityMeter.SampleHeight];try{quality=ScannerQualityMeter.Measure(bitmap,thumb,[]);}finally{CryptographicOperations.ZeroMemory(thumb);}}
            return new Frame(owner?.Share()??new ScannerPixels(bitmap.Copy()??throw new InvalidOperationException("Cannot retain scanner pixels")),hits,diagnostics,quality);
        }
        catch { foreach (var h in hits) h.Dispose(); throw; }
    }
    private void InstallFrame(Frame frame)
    {
        var bitmap=CreatePreview(frame.Pixels.Bitmap);
        DropImage(); _bitmap=bitmap;_displayPixels=frame.Pixels.Share(); _diagnostics = frame.Diagnostics; _hits = frame.Hits; frame.Hits = []; _shownAnalyzed=true;
        if(frame.Quality is { } q && (!_cameraLive||_frozen))_dashboard.AddFrame(_frozen&&_analyzedQuality is { } frozenQuality?frozenQuality:q,_cameraLive,_frozen);
        _dashboard.AddScan(frame.Diagnostics,_hits.Count(h=>h.Payload.Allowed(_all.IsChecked==true)),_hits.Count(h=>h.Payload.Kind==ScannerKind.Invalid),_selectedBurstCount,_analyzedQuality);
        frame.Dispose(); RenderSurface(); UpdateStatus(); UpdateControls();
    }
    private Task AutoPresent(bool live)
    {
        // Archive fragments are independent of the single-result application QR UI.
        // Accept all visible archive codes, even on a sheet containing multiple QRs.
        if(!_modal&&_active&&!_selectingRegion&&_previewPanPointer is null)
            foreach(var hit in _hits.Where(h=>h.Payload.IsArchive))
                AcceptArchiveHit(hit,automatic:true);
        if(_hits.Any(h=>h.Payload.IsArchive))return Task.CompletedTask;
        var valid = _hits.Where(h => !h.Payload.IsArchive && h.Payload.Allowed(_all.IsChecked == true)).ToList();
        ObserveProtocolInvalid(live,_hits.Any(h=>h.Payload.Kind==ScannerKind.Invalid),_hits.Count>0||_diagnostics is {Located:false,FinderPoints:0});
        if(live)
        {
            var visible=valid.Select(h=>h.Payload.Fingerprint).ToArray();
            _presence.Observe(visible,_hits.Count>0||_diagnostics is { Located:false, FinderPoints:0 });
            if(valid.Count>1){foreach(var id in visible)_presence.Suppress(id);return Task.CompletedTask;}
            if(valid.Count==1&&_presence.IsSuppressed(visible[0]))return Task.CompletedTask;
        }
        return valid.Count==1&&!_selectingRegion&&_previewPanPointer is null
            ? Present(valid[0],true,forceSelection:!live) : Task.CompletedTask;
    }
    private Task Present(ScannerHit hit,bool automatic,bool forceSelection=false)
    {
        if(_modal||!_active||Owner is null||!hit.Payload.Allowed(_all.IsChecked==true))return Task.CompletedTask;
        if(hit.Payload.IsArchive){AcceptArchiveHit(hit,automatic);return Task.CompletedTask;}
        if(_cameraLive)_presence.Suppress(hit.Payload.Fingerprint);
        try
        {
            // Do not interrupt a result already being used just because another QR enters the frame.
            bool select=!automatic||forceSelection||_workspaceIndex!=1;
            bool known=_results.Contains(hit.Payload);
            if(_results.Remember(hit.Payload,hit.Quality,hit.Quality is null?null:_diagnostics?.Milliseconds,select))
            {
                LogQrRecognized(hit.Payload.Kind,known);
                SelectWorkspace(1);
                if(automatic&&_sound.IsChecked==true)ScannerNative.Beep();
            }
            else
            {
                _protocol.Add(1,ProtocolLevel.Warn,"Список QR заполнен","Список QR заповнено","QR result list is full");
                ReportPreviewError(T("Список QR заполнен. Удалите ненужные результаты.","Список QR заповнено. Видаліть непотрібні результати.","QR list is full. Remove unneeded results."),protocolError:false);
            }
        }
        catch { if(_active)ReportPreviewError(T("Не удалось открыть результат","Не вдалося відкрити результат","Could not open result")); }
        return Task.CompletedTask;
    }
    private void AcceptArchiveHit(ScannerHit hit,bool automatic)
    {
        if(_archiveWorkspace is null||_modal||!_active)return;
        if(_archiveWorkspace.Accept(hit.Payload))
        {
            SelectWorkspace(2);
            if(automatic&&_sound.IsChecked==true)ScannerNative.Beep();
        }
        else if(!automatic||hit.Payload.Kind!=ScannerKind.Archive)SelectWorkspace(2);
    }
    private Rect Rotate(ScannerHit h) => Rotate(new ScannerSearchRegion(h.X,h.Y,h.Width,h.Height));
    private Rect Rotate(ScannerSearchRegion h) => _rotation switch
    {
        1 => new Rect(1-h.Y-h.Height,h.X,h.Height,h.Width),
        2 => new Rect(1-h.X-h.Width,1-h.Y-h.Height,h.Width,h.Height),
        3 => new Rect(h.Y,1-h.X-h.Width,h.Height,h.Width),
        _ => new Rect(h.X,h.Y,h.Width,h.Height)
    };
    private void Outline(ScannerSearchRegion region,Color color,double width,double height)
    {
        var r=Rotate(region);var mark=new Border{Width=r.Width*width,Height=r.Height*height,BorderBrush=new SolidColorBrush(color),BorderThickness=new Thickness(2),IsHitTestVisible=false};
        Canvas.SetLeft(mark,r.X*width);Canvas.SetTop(mark,r.Y*height);_surface.Children.Add(mark);
    }
    private void UpdateVideoPreviewTarget()
    {
        _videoPreviewTarget.Update(Math.Max(1,_scroll.Bounds.Width-4),Math.Max(1,_scroll.Bounds.Height-4),_zoom,TopLevel.GetTopLevel(_scroll)?.RenderScaling??1,_rotation%2!=0);
    }
    private void RefreshScannerZoomPreset(bool force=false)
    {
        bool fit=ScannerFitPresetActive;
        if(!force && _scannerFitPresetShown==fit)return;
        _scannerFitPresetShown=fit;
        string title=fit
            ? T("Масштаб 1:1 — один пиксель кадра на один пиксель экрана","Масштаб 1:1 — один піксель кадру на один піксель екрана","1:1 — one source pixel per screen pixel")
            : T("Вписать изображение в окно","Вмістити зображення у вікно","Fit image to viewport");
        _fit.Content=fit ? new TextBlock{Text="1:1",FontSize=10,FontWeight=FontWeight.SemiBold,VerticalAlignment=VerticalAlignment.Center}
            : ActionIconVectors.Create(Icon.FullScreenMaximize,20);
        ToolTip.SetTip(_fit,title);
        Avalonia.Automation.AutomationProperties.SetName(_fit,title);
    }

    private void RenderSurface()
    {
        RefreshScannerZoomPreset();
        UpdateVideoPreviewTarget();
        _surface.Children.Clear(); _regions.Clear();
        _placeholder.IsVisible = _bitmap is null && !_textSource;
        double vw = Math.Max(1,_scroll.Bounds.Width-4), vh = Math.Max(1,_scroll.Bounds.Height-4);
        if (_bitmap is null&&_zoomCaption.Text!="—")_zoomCaption.Text="—";
        if (_bitmap is null && !_textSource) { _surface.Width = vw; _surface.Height = vh; return; }
        double width = vw, height = vh;
        if (_bitmap is not null)
        {
            var original=_displayPixels?.AnalysisBitmap;
            double w = original?.Width??_bitmap.PixelSize.Width, h = original?.Height??_bitmap.PixelSize.Height;
            double rw = _rotation % 2 == 0 ? w : h, rh = _rotation % 2 == 0 ? h : w;
            double scale = Math.Min(vw/rw,vh/rh)*_zoom;
            string caption=$"{scale*(TopLevel.GetTopLevel(_scroll)?.RenderScaling??1)*100:0.#}%";
            if(_zoomCaption.Text!=caption)_zoomCaption.Text=caption;
            width = rw*scale; height = rh*scale;
            var image = new Image { Source = _bitmap, Width = w*scale, Height = h*scale, Stretch = Stretch.Fill, IsHitTestVisible = false, RenderTransform = new RotateTransform(_rotation * 90), RenderTransformOrigin = RelativePoint.Center };
            Canvas.SetLeft(image, (width-w*scale)/2); Canvas.SetTop(image,(height-h*scale)/2); _surface.Children.Add(image);
        }
        _surface.Width = width; _surface.Height = height;
        if(_bitmap is not null)
        {
            if(_shownAnalyzed && _hits.Count==0 && _diagnostics?.Qr is { } candidate)Outline(candidate.Region,Color.Parse("#C58A24"),width,height);
            if((_dragRegion??_searchRegion) is { } search)Outline(search,Color.Parse("#528ACB"),width,height);
        }
        foreach (var hit in _hits)
        {
            Rect r = Rotate(hit); var rect = new Rect(r.X*width,r.Y*height,r.Width*width,r.Height*height); _regions.Add((rect,hit));
            var color = hit.Payload.Kind == ScannerKind.Invalid ? Color.Parse("#D49B48") : hit.Payload.Allowed(_all.IsChecked == true) ? Color.Parse("#369E69") : Color.Parse("#89929A");
            var brush = new SolidColorBrush(color);
            var frame = new Border { Width = rect.Width, Height = rect.Height, BorderThickness = new Thickness(2), BorderBrush = brush, CornerRadius = new CornerRadius(3), IsHitTestVisible = false };
            Canvas.SetLeft(frame,rect.X); Canvas.SetTop(frame,rect.Y); _surface.Children.Add(frame);
            var label = new Border { Background = brush, Padding = new Thickness(5,2), IsHitTestVisible = false, Child = new TextBlock { Text = hit.Payload.Label, Foreground = Brushes.White, FontSize = 12 } };
            Canvas.SetLeft(label,rect.X); Canvas.SetTop(label,Math.Max(0,rect.Y-20)); _surface.Children.Add(label);
        }
    }
}
