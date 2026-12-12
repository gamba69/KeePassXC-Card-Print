using System.Globalization;
using KeePassXCCardPrint.Archive;
using KeePassXCCardPrint.Models;
using KeePassXCCardPrint.Rendering;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.ViewModels;

public sealed partial class ShellViewModel
{
    private sealed record PreparedArchive(KpcPrintPlan Plan,PhysicalCard[] Cards,CardAppearance Appearance,Guid[] Entries,VaultSnapshot Source,string Mode);
    private PreparedArchive? _preparedArchive;
    private CancellationTokenSource? _archiveBuild;
    private ArchiveDatabase? _archiveBorrowedSource;
    private bool _releaseBorrowedArchive;
    private Guid[] _archiveBuildEntries=[];
    private Guid _archiveDatabaseId;
    private IReadOnlyDictionary<Guid,Guid> _archiveRecordIds=new Dictionary<Guid,Guid>();
    private string _archiveStatusCode="prepare";
    private string? _archiveFailure;
    private string LArchive(string ru,string uk,string en)=>TemplateEditorLayout.L(_settings.Language,ru,uk,en);
    private Guid[] SelectedArchiveEntries()=>VaultRecords.Where(r=>r.Selected).Select(r=>r.Uuid).ToArray();
    private bool HasCurrentArchiveJob => _preparedArchive is { } job && ReferenceEquals(job.Source,_snapshot) &&
        job.Mode==_settings.PrintRepresentationMode && job.Entries.SequenceEqual(SelectedArchiveEntries());
    public bool ArchivePreviewWaiting => ShowArchivePrintSettings && !HasCurrentArchiveJob;
    public bool CanPrepareArchive => ShowArchivePrintSettings && !Busy && !_previewExporting && _archiveBuild is null &&
        _snapshot?.Archive is not null && _selectedCount>0;
    public bool ArchiveBuildActive=>_archiveBuild is not null;
    public string ArchivePrepareLabel=>LArchive("Сформировать архив…","Сформувати архів…","Prepare archive…");
    public string ArchiveCancelLabel=>LArchive("Отменить формирование","Скасувати формування","Cancel preparation");
    public string ArchiveJobStatus=>_archiveStatusCode switch
    {
        "building"=>LArchive("Формирование архивных карточек…","Формування архівних карток…","Preparing archive cards…"),
        "ready" when HasCurrentArchiveJob && _preparedArchive is { } j=>
            LArchive("Архив зафиксирован: ","Архів зафіксовано: ","Archive fixed: ")+j.Plan.Cards.Count+" "+LArchive("карточек","карток","cards")+" / "+j.Plan.SideCount+" "+LArchive("сторон","сторін","faces")+" · QR Q · "+QrDensityProfiles.Get(j.Plan.Profile.Density).Label(_settings.Language)+" · "+j.Plan.Profile.SideMm.ToString("0.##",CultureInfo.InvariantCulture)+" mm. "+
            LArchive("Для изменения состава или шаблона сформируйте новый архив.","Для зміни складу або шаблону сформуйте новий архів.","Prepare a new archive to change the selection or template."),
        "failed"=>LArchive("Архив не сформирован. Проверьте состав, геометрию и ограничения. ","Архів не сформовано. Перевірте склад, геометрію та обмеження. ","Archive not prepared. Check selection, geometry and limits. ")+_archiveFailure,
        "cancelled"=>LArchive("Формирование отменено.","Формування скасовано.","Preparation cancelled."),
        _=>LArchive("Сформируйте архив выбранных записей. Состав, пароль и идентификаторы не сохраняются в настройках.","Сформуйте архів вибраних записів. Склад, пароль та ідентифікатори не зберігаються в налаштуваннях.","Prepare an archive of selected entries. Contents, credentials and identifiers are not saved in settings.")
    };
    private void NotifyArchivePrint()
    {
        foreach(var name in new[]{nameof(ArchivePreviewWaiting),nameof(CanPrepareArchive),nameof(ArchiveBuildActive),nameof(ArchiveJobStatus),
            nameof(ArchivePrepareLabel),nameof(ArchiveCancelLabel),nameof(ShowOrdinaryPrintPreview),nameof(PreviewScene),nameof(PreviewPreviousScene),nameof(PrintReady),nameof(PreviewCardCount)})Changed(name);
    }
    private CardAppearance EffectivePrintAppearance=>ShowArchivePrintSettings && HasCurrentArchiveJob?_preparedArchive!.Appearance:_appearance;
    internal IDisposable? BorrowArchivePrintJob()=>ShowArchivePrintSettings && HasCurrentArchiveJob?_preparedArchive!.Plan.Borrow():null;
    internal bool IsCurrentPrintableJob(IReadOnlyList<CardPrintSheet> sheets)=>PrintReady && ReferenceEquals(sheets,_previewSheets);
    public void CancelArchivePreparation()=>_archiveBuild?.Cancel();
    private void InvalidateArchiveJob()
    {
        _archiveBuild?.Cancel();
        var old=_preparedArchive;_preparedArchive=null;_archiveStatusCode="prepare";_archiveFailure=null;
        if(old is not null){CloseCardPreview(resetTemplatePreview:false);old.Plan.Dispose();}
        NotifyArchivePrint();
    }
    private void CheckArchiveSelection()
    {
        if(_archiveBuild is not null && !_archiveBuildEntries.SequenceEqual(SelectedArchiveEntries()))_archiveBuild.Cancel();
        if(_preparedArchive is not null&&!HasCurrentArchiveJob)InvalidateArchiveJob();
        NotifyArchivePrint();
    }
    // Called on the UI dispatcher before the ordinary source is released. The
    // sole archive worker may still read its detached graph; transfer disposal
    // ownership to the worker completion rather than zeroing buffers in flight.
    private void ReleaseArchiveForVaultClose()
    {
        InvalidateArchiveJob();
        if(_snapshot?.Archive is { } source && ReferenceEquals(source,_archiveBorrowedSource))
        {
            _snapshot.Archive=null;_releaseBorrowedArchive=true;
        }
        else _snapshot?.ReleaseArchive();
        _archiveDatabaseId=Guid.Empty;_archiveRecordIds=new Dictionary<Guid,Guid>();
    }
    internal string[] ArchiveFieldNames()
    {
        var source=_snapshot?.Archive??throw new KpcException(KpcError.Selection);
        using var identity=KpcSourceIdentity.New(source);
        return SelectedArchiveEntries().SelectMany(id=>identity.Find(source,id,CancellationToken.None).Entry.Fields.Select(f=>f.Name))
            .Distinct(StringComparer.Ordinal).OrderBy(n=>n,StringComparer.Ordinal).ToArray();
    }
    internal async Task PrepareArchiveAsync(KpcPrintOptions options,string? credential)
    {
        if(!CanPrepareArchive||_snapshot?.Archive is not { } source)return;
        var snapshot=_snapshot;string mode=_settings.PrintRepresentationMode;
        var selected=VaultRecords.Where(r=>r.Selected).Select(SnapshotRecord).ToArray();
        var entries=selected.Select(r=>r.Uuid).ToArray();
        var appearance=SnapshotAppearance(_appearance);var ordinaryAppearance=SnapshotAppearance(_appearance);
        appearance.ApplicationQrDensity=ordinaryAppearance.ApplicationQrDensity=_settings.ApplicationQrDensity;
        var mapping=CloneMap(_map);
        int density=_settings.ArchiveQrDensity;
        var knownIds=VaultRecords.Select(r=>new VaultRecord{Uuid=r.Uuid}).ToArray();
        if(mode==PrintRepresentation.Archive){appearance.WidthMm=appearance.ArchiveWidthMm;appearance.HeightMm=appearance.ArchiveHeightMm;}
        appearance.DuplexEnabled=options.Duplex;
        if(mode==PrintRepresentation.All)ordinaryAppearance=appearance;
        // New crypto context and revision IDs are created only by this explicit
        // action. Zoom, navigation, paper settings and preview do not reseal.
        InvalidateArchiveJob();CloseCardPreview(resetTemplatePreview:false);
        var cancel=new CancellationTokenSource();_archiveBuild=cancel;_archiveBuildEntries=entries;
        _archiveBorrowedSource=source;_releaseBorrowedArchive=false;_archiveStatusCode="building";
        Guid dbId=_archiveDatabaseId==Guid.Empty?Guid.NewGuid():_archiveDatabaseId;
        var recordIds=_archiveRecordIds;
        var token=cancel.Token;NotifyArchivePrint();
        KpcPrintPlan? pending=null;
        try
        {
            var built=await Task.Run(()=>
            {
                using var identity=KpcSourceIdentity.BindConfirmed(source,dbId,source.RootUuid,recordIds);
                var profile=KpcQrProfile.Resolve(appearance.WidthMm,appearance.HeightMm,options.QrSizeMm,density);
                IReadOnlyList<PhysicalCard> ordinary=mode==PrintRepresentation.All||options.Mode==KpcSelectionMode.PrintedFields
                    ?CardLayoutEngine.Build(selected,ordinaryAppearance,mapping,knownIds,token):[];
                var byEntry=ordinary.SelectMany(c=>c.Continuation is { } b?new[]{c.Front,b}:new[]{c.Front}).ToLookup(p=>p.Record.Uuid);
                var requests=new List<KpcPrintRequest>();
                foreach(var item in selected)
                {
                    token.ThrowIfCancellationRequested();
                    var original=identity.Find(source,item.Uuid,token).Entry;
                    string[]? names=options.Mode switch
                    {
                        KpcSelectionMode.Full=>null,
                        KpcSelectionMode.PrintedFields=>KpcPrintedFields.Resolve(original,item,byEntry[item.Uuid],mapping),
                        _=>original.Fields.Where(f=>options.Fields.Contains(f.Name,StringComparer.Ordinal)).Select(f=>f.Name).ToArray()
                    };
                    KpcLimits.Require(names is null||names.Length>0,KpcError.Selection);
                    requests.Add(new(item.Uuid,new KpcSelection(options.Mode,options.Flags,names)));
                }
                using var encryption=options.Encrypted?KpcEncryptionContext.New(credential??"",token):null;
                var plan=KpcPrintPlan.Build(source,identity,requests,options,profile,encryption,token);
                try
                {
                    token.ThrowIfCancellationRequested();
                    var cards=(mode==PrintRepresentation.All?ordinary.Concat(plan.Cards):plan.Cards).ToArray();
                    return (Plan:plan,Cards:cards,Ids:identity.ExportConfirmedMapping());
                }
                catch{plan.Dispose();throw;}
            },token);
            pending=built.Plan;
            token.ThrowIfCancellationRequested();
            if(!ReferenceEquals(snapshot,_snapshot)||mode!=_settings.PrintRepresentationMode||!entries.SequenceEqual(SelectedArchiveEntries()))return;
            _preparedArchive=new(built.Plan,built.Cards,appearance,entries,snapshot,mode);pending=null;
            _archiveDatabaseId=dbId;_archiveRecordIds=built.Ids;_archiveStatusCode="ready";
            UpdatePreviewDisplayWidth();ScheduleCardPreview();
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){_archiveStatusCode="cancelled";}
        catch(KpcException ex){_archiveStatusCode="failed";_archiveFailure=ex.Code.ToString();}
        catch(Exception ex) when(ex is not OutOfMemoryException){_archiveStatusCode="failed";_archiveFailure=ex.GetType().Name;}
        finally
        {
            credential=null;pending?.Dispose();
            if(_releaseBorrowedArchive)source.Dispose();
            _archiveBorrowedSource=null;_releaseBorrowedArchive=false;_archiveBuild=null;_archiveBuildEntries=[];cancel.Dispose();
            NotifyArchivePrint();
        }
    }

    public string ArchiveWidthCaption=>LArchive("Ширина, мм","Ширина, мм","Width, mm");
    public string ArchiveHeightCaption=>LArchive("Высота, мм","Висота, мм","Height, mm");
    public string ArchiveQrCaption=>LArchive("QR, мм (до 50)","QR, мм (до 50)","QR, mm (up to 50)");
    public string ArchiveTitleCaption=>LArchive("Название, пт","Назва, пт","Title, pt");
    public string ArchiveTemplateHint=>LArchive("Для смешанной печати используются размеры обычного шаблона. QR и обязательные подписи защищены от изменения контраста. Новый шаблон применяется при формировании нового архива.","Для змішаного друку використовуються розміри звичайного шаблону. QR і обов’язкові підписи захищені від зміни контрасту. Новий шаблон застосовується при формуванні нового архіву.","Mixed printing uses standard template dimensions. QR and mandatory captions keep their contrast. Template changes apply to newly prepared archives.");
    public bool ArchiveTemplateGeometry=>TemplateArchiveMode&&_selectedTemplateEditorSection?.Id is "archive-general" or "archive-data" or "archive-printing";
    public string ArchiveWidthText {get=>Num(_appearance.ArchiveWidthMm);set=>EditArchiveNumber(value,35,205,v=>_appearance.ArchiveWidthMm=v,nameof(ArchiveWidthText));}
    public string ArchiveHeightText {get=>Num(_appearance.ArchiveHeightMm);set=>EditArchiveNumber(value,45,292,v=>_appearance.ArchiveHeightMm=v,nameof(ArchiveHeightText));}
    public string ArchiveQrText {get=>Num(_appearance.ArchiveQrSizeMm);set=>EditArchiveNumber(value,30,50,v=>_appearance.ArchiveQrSizeMm=v,nameof(ArchiveQrText));}
    public string ArchiveTitleText {get=>Num(_appearance.ArchiveTitleSizePt);set=>EditArchiveNumber(value,6,12,v=>_appearance.ArchiveTitleSizePt=v,nameof(ArchiveTitleText));}
    private static string Num(double v)=>v.ToString("0.##",CultureInfo.InvariantCulture);
    private void EditArchiveNumber(string text,double min,double max,Action<double> set,string property)
    {
        if(!CanEditAppearance||!double.TryParse(text.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out double v)||!double.IsFinite(v)||v<min||v>max)return;
        set(v);Changed(property);AppearanceEdited();
    }
    private void NotifyArchiveTemplate()
    {
        foreach(var n in new[]{nameof(ArchiveTemplateGeometry),nameof(ArchiveWidthCaption),nameof(ArchiveHeightCaption),nameof(ArchiveQrCaption),nameof(ArchiveTitleCaption),nameof(ArchiveTemplateHint),nameof(ArchiveWidthText),nameof(ArchiveHeightText),nameof(ArchiveQrText),nameof(ArchiveTitleText)})Changed(n);
    }
    internal double ArchiveQrSize=>_appearance.ArchiveQrSizeMm;
    internal void SetQrDensityProfiles(int application,int archive)
    {
        _settings.ApplicationQrDensity=application==0?0:QrDensityProfiles.Normalize(application);
        _settings.ArchiveQrDensity=QrDensityProfiles.Normalize(archive);
        InvalidateArchiveJob();ScheduleCardPreview();
        PreferencesChanged?.Invoke(this,EventArgs.Empty);
    }
}
