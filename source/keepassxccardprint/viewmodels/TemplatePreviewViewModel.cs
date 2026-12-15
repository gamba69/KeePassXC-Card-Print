using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Threading;
using KeePassXCCardPrint.Archive;
using KeePassXCCardPrint.Models;
using KeePassXCCardPrint.Rendering;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.ViewModels;

public sealed partial class ShellViewModel
{
    public ObservableCollection<TemplateEditorSection> TemplatePreviewModes { get; } = new();
    private TemplateEditorSection? _templatePreviewMode;
    private bool _rebuildingTemplatePreviewModes,_autoTemplateSample;
    private SkiaPreviewScene? _templatePreviewScene;
    // Synthetic frames never share the actual print job's scene or fade clock.
    private readonly ArchiveTemplatePreviewFrames _archiveSampleFrames = new();
    private readonly Stopwatch _archiveSampleFadeClock = new();
    private DispatcherTimer? _archiveSampleFadeTimer, _archiveSampleStaleTimer;
    private int _archiveSampleFadeDurationMs;
    private SkiaPreviewScene? TemplateDisplayScene => ArchiveTemplateSampleActive ? _archiveSampleFrames.Current : _templatePreviewScene;
    private CancellationTokenSource? _templatePreviewCancellation;
    private bool _templatePreviewBusy, _templatePreviewDemo;
    private string _templatePreviewError = "";
    private string _templateHighlightGroup = "";
    private PreviewHitRegion? _templateHoverRegion, _templateSelectedRegion;
    public bool TemplatePreviewOptionsVisible => TemplateEditorActive;
    // The same selector distinguishes actual output from editor-only examples.
    public bool ArchiveTemplateSampleActive => TemplateEditorActive && TemplateArchiveMode && _templatePreviewMode?.Id!="actual";
    public bool ShowPrintJobControls => !TemplatePreviewForced;
    public bool PreviewStandardRepresentationSelected => TemplatePreviewForced ? TemplateStandardMode : IsOrdinaryPrintMode;
    public bool PreviewArchiveRepresentationSelected => TemplatePreviewForced ? TemplateArchiveMode : IsArchivePrintMode;
    public bool PreviewAllRepresentationSelected => !TemplatePreviewForced && IsAllPrintMode;
    public bool ShowArchivePrintControls => ShowArchivePrintSettings;
    public bool TemplatePreviewForced => ArchiveTemplateSampleActive ||
        (_templatePreviewMode is { Id: not "actual" } && TemplateEditorActive && TemplateStandardMode);
    public TemplateEditorSection? TemplatePreviewMode
    {
        get => _templatePreviewMode;
        set
        {
            if (_rebuildingTemplatePreviewModes || value is null || !TemplatePreviewModes.Contains(value) || ReferenceEquals(value, _templatePreviewMode)) return;
            _autoTemplateSample=false;
            bool changedMode = value.Id != _templatePreviewMode?.Id;
            _templatePreviewMode = value;
            Changed();
            if (changedMode)
            {
                ClearTemplatePreviewSelection();
                if(value.Id=="actual" && TemplateArchiveMode && !ShowArchivePrintSettings)
                    SetPrintRepresentationMode(PrintRepresentation.Archive);
                else if(value.Id=="actual" && TemplateStandardMode && IsArchivePrintMode)
                    SetTemplateRepresentationModeCore("archive",true);
                else ScheduleTemplatePreview();
            }
            else NotifyTemplatePreview();
        }
    }
    public string TemplateHighlightSection => TemplateEditorActive && _templateHighlightGroup.Length>0 ? _selectedTemplateEditorSection?.Id ?? "" : "";
    public string TemplateHighlightGroup => TemplateEditorActive ? _templateHighlightGroup : "";
    public PreviewHitRegion? TemplateHoverRegion => _templateHoverRegion;
    public PreviewHitRegion? TemplateSelectedRegion => TemplateEditorActive ? _templateSelectedRegion : null;
    public string TemplateHighlightCaption
    {
        get
        {
            var scene=PreviewScene;
            if(PreviewUpdating || scene is null || (PreviewPreviousScene is not null && PreviewOldOpacity>.1))return "";
            var hover=TemplateHoverRegion;
            var group=hover is not null && scene.HitRegions.Contains(hover) ? hover.Group : TemplateHighlightGroup;
            return scene.HitRegions.Any(h=>h.Group==group) ? TemplateEditorLayout.GroupCaption(group,_settings.Language) : "";
        }
    }
    public bool TemplateHighlightCaptionVisible => TemplateHighlightCaption.Length>0;
    private void NotifyTemplateHighlight()
    {
        Changed(nameof(TemplateHighlightSection)); Changed(nameof(TemplateHighlightGroup));
        Changed(nameof(TemplateHoverRegion)); Changed(nameof(TemplateSelectedRegion));
        Changed(nameof(TemplateHighlightCaption)); Changed(nameof(TemplateHighlightCaptionVisible));
    }
    public void SetTemplatePreviewHover(PreviewHitRegion? hit)
    {
        if(Equals(_templateHoverRegion,hit))return;
        _templateHoverRegion=hit;
        NotifyTemplateHighlight();
    }
    // Clear only the preview overlay, not the selected section or template data.
    public void ClearTemplatePreviewSelection()
    {
        if(_templateSelectedRegion is null && _templateHighlightGroup.Length==0)return;
        _templateSelectedRegion=null;
        _templateHighlightGroup="";
        NotifyTemplateHighlight();
    }
    public void FixTemplatePreviewRegion(PreviewHitRegion hit)
    {
        _templateSelectedRegion=hit;
        _templateHighlightGroup=hit.Group;
        NotifyTemplateHighlight();
    }
    public void HighlightTemplateGroup(string group)
    {
        _templateHighlightGroup=group;
        _templateSelectedRegion=null;
        NotifyTemplateHighlight();
    }
    private void RelocalizeTemplatePreview(string? preferred=null)
    {
        string fallback=DefaultTemplatePreviewMode();
        if(_templatePreviewMode is null && preferred is null && fallback!="actual")_autoTemplateSample=true;
        string id=preferred??_templatePreviewMode?.Id??fallback;
        // ComboBox can publish a transient selection while the items collection
        // is rebuilt. It must not switch the actual print mode or discard a job.
        _rebuildingTemplatePreviewModes=true;
        try
        {
            TemplatePreviewModes.Clear();
            void Add(string key,string ru,string uk,string en) => TemplatePreviewModes.Add(new(key,TemplateEditorLayout.L(_settings.Language,ru,uk,en)));
            Add("actual","По данным","За даними","Actual");
            if(TemplateArchiveMode) Add("archive-sample","Образец","Зразок","Sample");
            else
            {
                Add("front","Лицо","Лице","Front");
                Add("back","Оборот с данными","Зворот з даними","Data back");
                Add("empty","Оборот без данных","Зворот без даних","Empty back");
            }
            SelectTemplatePreviewMode(TemplatePreviewModes.Any(m=>m.Id==id)?id:fallback);
        }
        finally { _rebuildingTemplatePreviewModes=false; }
    }
    private void SelectTemplatePreviewMode(string id)
    {
        if(TemplatePreviewModes.FirstOrDefault(m=>m.Id==id) is not { } mode || ReferenceEquals(mode,_templatePreviewMode))return;
        _templatePreviewMode=mode;
        Changed(nameof(TemplatePreviewMode));
    }
    private bool HasTemplateActualData => _snapshot is not null && _selectedCount>0 &&
        (TemplateArchiveMode ? ShowArchivePrintSettings : !IsArchivePrintMode);
    private string DefaultTemplatePreviewMode()=>HasTemplateActualData?"actual":TemplateArchiveMode?"archive-sample":"front";
    private void EnsureTemplatePreviewSelection()
    {
        if(!TemplateEditorActive)return;
        if(!HasTemplateActualData && _templatePreviewMode?.Id=="actual")
        { _autoTemplateSample=true;SelectTemplatePreviewMode(DefaultTemplatePreviewMode()); }
        else if(HasTemplateActualData && _autoTemplateSample)
        { _autoTemplateSample=false;SelectTemplatePreviewMode("actual"); }
    }
    private void ShowLiveArchiveTemplate()
    {
        if(TemplateEditorActive && TemplateArchiveMode && !HasTemplateActualData)
        { _autoTemplateSample=true;SelectTemplatePreviewMode("archive-sample"); }
    }
    private string ForcedPreviewCaption => ArchiveTemplateSampleActive
        ? TemplateEditorLayout.L(_settings.Language,"Образец архива","Зразок архіву","Archive sample")+" · "+
            UiText.Tr(_archiveSamplePosition.Sheet
                ? (_archiveSamplePosition.Back?"Лист · оборот":"Лист · лицо")
                : (_archiveSamplePosition.Back?"Оборотная сторона":"Лицевая сторона"),_settings.Language)
        : _templatePreviewDemo ? TemplateEditorLayout.L(_settings.Language,"Демо","Демо","Demo") : "";
    private void NotifyTemplatePreview()
    {
        _templateHoverRegion=null;
        NotifyTemplateHighlight();
        NotifyPreviewPrerequisites();
        foreach(var property in new[]{nameof(TemplatePreviewOptionsVisible),nameof(ArchiveTemplateSampleActive),nameof(ShowPrintJobControls),nameof(ShowArchivePrintControls),nameof(PreviewStandardRepresentationSelected),nameof(PreviewArchiveRepresentationSelected),nameof(PreviewAllRepresentationSelected),nameof(PreviewSheetToggleEnabled),nameof(PreviewShowSheet),nameof(ShowOrdinaryPrintPreview),nameof(PreviewHasCard),nameof(PreviewCanGoBack),nameof(PreviewCanGoNext),nameof(PreviewDuplexAvailable),nameof(PreviewDuplexControlsVisible),nameof(PreviewIsFront),nameof(PreviewIsBack),nameof(TemplatePreviewForced),nameof(PreviewScene),nameof(PreviewPreviousScene),nameof(PreviewOldOpacity),
            nameof(PreviewDisplayWidth),nameof(PreviewDisplayHeight),nameof(PreviewUpdating),nameof(PreviewEmpty),
            nameof(PreviewError),nameof(PreviewFaceLabel),nameof(PreviewCardCount),nameof(TemplateHighlightSection),nameof(TemplateHighlightGroup),nameof(CanPrepareArchive),nameof(PrintReady)})
            Changed(property);
    }
    private void ResetTemplatePreview()
    {
        _autoTemplateSample=false;SelectTemplatePreviewMode("actual");
        CancelTemplatePreview();
        NotifyTemplatePreview();
    }
    private void CancelTemplatePreview(bool keepArchiveScene=false)
    {
        _templatePreviewCancellation?.Cancel();
        _templatePreviewCancellation = null;
        _archiveSampleStaleTimer?.Stop();
        var old = _templatePreviewScene;
        _templatePreviewScene = null;
        if(!keepArchiveScene)
        {
            _archiveSampleFadeTimer?.Stop();
            _archiveSampleFadeClock.Stop();
            _archiveSampleFrames.Clear();
            _archiveSampleSession?.Dispose();
            _archiveSampleSession=null;
            _archiveSamplePosition=default;
            _templatePreviewBusy = false;
            _templatePreviewDemo = false;
        }
        _templatePreviewError = "";
        old?.Dispose();
    }
    private void ScheduleTemplatePreview()
    {
        EnsureTemplatePreviewSelection();
        // Only synthetic archive samples may survive a rebuild. Ordinary forced
        // previews may contain real secrets and retain their existing lifecycle.
        bool keepArchiveScene = ArchiveTemplateSampleActive && _archiveSampleFrames.Current is not null;
        CancelTemplatePreview(keepArchiveScene);
        if (!TemplatePreviewForced) { NotifyTemplatePreview(); return; }
        if(!keepArchiveScene) _templatePreviewBusy = true;
        var cancellation = new CancellationTokenSource();
        _templatePreviewCancellation = cancellation;
        if(keepArchiveScene && !_templatePreviewBusy) StartArchiveSampleStaleNotice();
        NotifyTemplatePreview();
        var mode = _templatePreviewMode?.Id ?? "actual";
        var appearance = SnapshotAppearance(_appearance);
        // Branch before copying any real record or inspecting the prepared archive.
        if(ArchiveTemplateSampleActive)
        {
            var mappingSnapshot=CloneMap(_map);
            var paper=PaperGeometry.Resolve(_settings.PaperFormat,_settings.PrintLandscape);
            bool shortEdge=_settings.PrintShortEdgeFlip;
            int slot=_settings.PrintStartSlot-1,density=_settings.ArchiveQrDensity;
            var position=_archiveSampleSession is null?new CardPreviewPosition(0,false,_previewShowSheet):_archiveSamplePosition;
            _ = RenderArchiveSampleAsync(cancellation,position,PreviewTransitionReason.Rebuild,
                token=>ArchiveTemplateSampleSession.Build(appearance,density,mappingSnapshot,paper,shortEdge,slot,token));
            return;
        }
        var mapping = CloneMap(_map);
        var anchor = _cardParts.Count > _cardIndex ? _cardParts[_cardIndex].Front : null;
        var chosen = VaultRecords.FirstOrDefault(r=>r.Selected && r.Uuid == anchor?.Record.Uuid)
            ?? VaultRecords.FirstOrDefault(r=>r.Selected);
        var record = chosen is null ? null : SnapshotRecord(chosen);
        var partnerId = _cardParts.Count > _cardIndex && anchor?.Record.Uuid == chosen?.Uuid
            ? _cardParts[_cardIndex].Continuation?.Record.Uuid : null;
        var partner = partnerId is Guid id && id != chosen?.Uuid
            ? VaultRecords.FirstOrDefault(r=>r.Selected && r.Uuid==id) : null;
        _ = BuildTemplatePreviewAsync(cancellation, mode, appearance, mapping, record,
            partner is null ? null : SnapshotRecord(partner), anchor?.Number ?? 1);
    }
    private async Task BuildTemplatePreviewAsync(CancellationTokenSource cancellation,string mode,CardAppearance appearance,
        Dictionary<string,FieldRule> mapping,VaultRecord? record,VaultRecord? partner,int partNumber)
    {
        var token = cancellation.Token;
        try
        {
            // Debounce rapidly edited values and share the existing worker limit.
            await Task.Delay(85,token);
            var result = await Task.Run(async () =>
            {
                await _previewRenderGate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    token.ThrowIfCancellationRequested();
                    PhysicalCard? card = null;
                    if(record is not null)
                    {
                        var parts=CardLayoutEngine.Build(partner is null ? [record] : [record,partner],appearance,mapping,cancellationToken:token);
                        var current=parts.FirstOrDefault(c=>c.Front.Record.Uuid==record.Uuid && c.Front.Number==partNumber)
                            ?? parts.FirstOrDefault(c=>c.Front.Record.Uuid==record.Uuid);
                        if(current is not null && (mode=="front" || (mode=="back" && current.Continuation is not null) ||
                            (mode=="empty" && current.Continuation is null))) card=current;
                    }
                    bool demo=card is null;
                    if(card is null)
                    {
                        var example=new VaultRecord
                        {
                            Uuid=Guid.Parse("00000000-0000-0000-0000-000000000001"),Title="Demo account",Group="DEMO",
                            UserName="demo@example.invalid",Password="TEST-0000-DEMO",Url="https://example.invalid",
                            Notes="Synthetic preview only",IconId=10
                        };
                        var parts=CardLayoutEngine.Build([example],appearance,mapping,cancellationToken:token);
                        var front=parts.FirstOrDefault()?.Front ?? new CardPart(example,[],1,1);
                        card=new PhysicalCard(front,mode=="back"?parts.FirstOrDefault()?.Continuation ?? front:null);
                    }
                    var scene=CardSkiaRenderer.Record(card,appearance,mode!="front");
                    return (Scene:scene,Demo:demo);
                }
                finally { _previewRenderGate.Release(); }
            },token);
            if(token.IsCancellationRequested || !ReferenceEquals(_templatePreviewCancellation,cancellation))
            { result.Scene.Dispose(); return; }
            _templatePreviewScene=result.Scene;
            _templatePreviewDemo=result.Demo;
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) { }
        catch(Exception)
        {
            if(ReferenceEquals(_templatePreviewCancellation,cancellation))
                _templatePreviewError=TemplateEditorLayout.L(_settings.Language,"Не удалось построить образец.","Не вдалося побудувати зразок.","Unable to render the sample.");
        }
        finally
        {
            if(ReferenceEquals(_templatePreviewCancellation,cancellation))
            {
                _templatePreviewCancellation=null;
                _archiveSampleStaleTimer?.Stop();
                _templatePreviewBusy=false;
                NotifyTemplatePreview();
            }
            cancellation.Dispose();
        }
    }

    private void StartArchiveSampleStaleNotice()
    {
        if(_archiveSampleStaleTimer is null)
        {
            var timer = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(150) };
            timer.Tick+=(_,_)=>
            {
                timer.Stop();
                if(!ArchiveTemplateSampleActive || _templatePreviewCancellation is null)return;
                _templatePreviewBusy=true;
                Changed(nameof(PreviewUpdating));
                NotifyTemplateHighlight();
            };
            _archiveSampleStaleTimer=timer;
        }
        _archiveSampleStaleTimer.Start();
    }

    private void PresentArchiveSample(SkiaPreviewScene next,PreviewTransitionReason reason)
    {
        bool animate=PreviewTransitionPolicy.ShouldAnimate(_settings,reason,_templatePreviewBusy);
        _archiveSampleFadeTimer?.Stop();
        _archiveSampleFadeClock.Stop();
        if(!_archiveSampleFrames.Present(next,animate))return;
        if(_archiveSampleFadeTimer is null)
        {
            var timer = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(16) };
            timer.Tick+=(_,_)=>
            {
                _archiveSampleFrames.Advance(_archiveSampleFadeClock.Elapsed.TotalMilliseconds/Math.Max(1,_archiveSampleFadeDurationMs));
                if(_archiveSampleFrames.Previous is null) StopArchiveSampleFade();
                else NotifyArchiveSampleFade();
            };
            _archiveSampleFadeTimer=timer;
        }
        _archiveSampleFadeDurationMs=Math.Clamp(_settings.PreviewAnimationDurationMs,50,500);
        _archiveSampleFadeClock.Restart();
        _archiveSampleFadeTimer.Start();
    }

    private void NotifyArchiveSampleFade()
    {
        Changed(nameof(PreviewPreviousScene));
        Changed(nameof(PreviewOldOpacity));
        NotifyTemplateHighlight();
    }

    private void StopArchiveSampleFade()
    {
        _archiveSampleFadeTimer?.Stop();
        _archiveSampleFadeClock.Stop();
        _archiveSampleFrames.StopFade();
        NotifyArchiveSampleFade();
    }
}
