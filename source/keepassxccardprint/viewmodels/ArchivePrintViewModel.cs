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
    private ArchivePreparationState ArchiveState => PrintRepresentation.ResolveArchivePreparationState(
        _archiveBuild is not null, Busy, _snapshot is not null, _snapshot?.Archive is not null,
        _selectedCount, _previewExporting, HasCurrentArchiveJob, _archiveStatusCode);
    private PrintPreviewPrerequisite PreviewPrerequisite => PrintRepresentation.ResolvePreviewPrerequisite(
        _snapshot is not null, _selectedCount, Busy, TemplatePreviewForced);
    public bool CommonPreviewWaiting => PreviewPrerequisite != PrintPreviewPrerequisite.None;
    public bool CommonPreviewOpenVisible => PreviewPrerequisite == PrintPreviewPrerequisite.NoVault;
    public bool ShowPrintPreviewViewport => ShowOrdinaryPrintPreview && !CommonPreviewWaiting;
    public bool ArchivePreviewWaiting => !TemplatePreviewForced && PrintRepresentation.ShowsArchivePreparation(
        _settings.PrintRepresentationMode, PreviewPrerequisite, HasCurrentArchiveJob);
    public string CommonPreviewTitle => PreviewPrerequisite == PrintPreviewPrerequisite.NoSelection
        ? LArchive("Карточки","Картки","Cards")
        : LArchive("База данных KeePassXC","База даних KeePassXC","KeePassXC database");
    public FluentIcons.Common.Icon CommonPreviewGlyph => PreviewPrerequisite == PrintPreviewPrerequisite.NoSelection
        ? FluentIcons.Common.Icon.DocumentOnePage : FluentIcons.Common.Icon.Database;
    public string CommonPreviewMessage => PreviewPrerequisiteMessage(PreviewPrerequisite);
    private string PreviewPrerequisiteMessage(PrintPreviewPrerequisite state) => state switch
    {
        PrintPreviewPrerequisite.NoVault => LArchive("Откройте базу данных для просмотра и печати карточек.","Відкрийте базу даних для перегляду та друку карток.","Open a database to preview and print cards."),
        PrintPreviewPrerequisite.NoSelection => LArchive("Выберите записи для просмотра и печати карточек.","Виберіть записи для перегляду та друку карток.","Select entries to preview and print cards."),
        PrintPreviewPrerequisite.VaultBusy => LArchive("Дождитесь завершения операции с базой.","Дочекайтеся завершення операції з базою.","Wait for the database operation to finish."),
        _ => ""
    };
    public bool CanPrepareArchive => ShowArchivePrintSettings && !Busy && !_previewExporting && _archiveBuild is null &&
        _snapshot?.Archive is not null && _selectedCount>0;
    public bool ArchiveBuildActive=>_archiveBuild is not null;
    public string CommonPreviewOpenLabel=>LArchive("Открыть базу…","Відкрити базу…","Open database…");
    public string ArchivePrepareLabel=>LArchive("Сформировать архив…","Сформувати архів…","Prepare archive…");
    public string ArchiveCancelLabel=>LArchive("Отмена","Скасувати","Cancel");
    public string ArchiveJobStatus=>ArchiveState switch
    {
        ArchivePreparationState.NoVault=>PreviewPrerequisiteMessage(PrintPreviewPrerequisite.NoVault),
        ArchivePreparationState.VaultBusy=>PreviewPrerequisiteMessage(PrintPreviewPrerequisite.VaultBusy),
        ArchivePreparationState.Unavailable=>LArchive("Архивные данные недоступны. Попробуйте заново открыть базу.","Архівні дані недоступні. Спробуйте повторно відкрити базу.","Archive data is unavailable. Try reopening the database."),
        ArchivePreparationState.NoSelection=>PreviewPrerequisiteMessage(PrintPreviewPrerequisite.NoSelection),
        ArchivePreparationState.Building=>LArchive("Формирование архивных карточек…","Формування архівних карток…","Preparing archive cards…"),
        ArchivePreparationState.Ready when _preparedArchive is { } j=>
            LArchive("Архив зафиксирован: ","Архів зафіксовано: ","Archive fixed: ")+j.Plan.Cards.Count+" "+LArchive("карточек","карток","cards")+" / "+j.Plan.SideCount+" "+LArchive("сторон","сторін","faces")+" · QR Q · "+QrDensityProfiles.Get(j.Plan.Profile.Density).Label(_settings.Language)+" · "+j.Plan.Profile.SideMm.ToString("0.##",CultureInfo.InvariantCulture)+" mm. "+
            LArchive("Для изменения состава или шаблона сформируйте новый архив.","Для зміни складу або шаблону сформуйте новий архів.","Prepare a new archive to change the selection or template."),
        ArchivePreparationState.Failed=>LArchive("Архив не сформирован. Проверьте состав, геометрию и ограничения. ","Архів не сформовано. Перевірте склад, геометрію та обмеження. ","Archive not prepared. Check selection, geometry and limits. ")+_archiveFailure,
        ArchivePreparationState.Cancelled=>LArchive("Формирование отменено.","Формування скасовано.","Preparation cancelled."),
        ArchivePreparationState.Exporting=>LArchive("Дождитесь завершения экспорта.","Дочекайтеся завершення експорту.","Wait for the export to finish."),
        _=>LArchive("Сформируйте архив для предпросмотра и печати карточек.","Сформуйте архів для попереднього перегляду та друку карток.","Prepare an archive to preview and print cards.")
    };
    private void NotifyPreviewPrerequisites()
    {
        foreach(var name in new[]{nameof(CommonPreviewWaiting),nameof(CommonPreviewOpenVisible),nameof(CommonPreviewOpenLabel),
            nameof(CommonPreviewTitle),nameof(CommonPreviewGlyph),nameof(CommonPreviewMessage),nameof(ShowPrintPreviewViewport),
            nameof(ArchivePreviewWaiting),nameof(PreviewSheetToggleEnabled)})Changed(name);
    }
    private void NotifyArchivePrint()
    {
        NotifyPreviewPrerequisites();
        foreach(var name in new[]{nameof(CanPrepareArchive),nameof(ArchiveBuildActive),nameof(ArchiveJobStatus),
            nameof(ArchivePrepareLabel),nameof(ArchiveCancelLabel),
            nameof(ShowOrdinaryPrintPreview),nameof(PreviewScene),nameof(PreviewPreviousScene),nameof(PrintReady),nameof(PreviewCardCount)})Changed(name);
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
                var headings=requests.Select(request=>
                {
                    var (entry,path)=identity.Find(source,request.EntryId,token);
                    return ArchiveTemplateStyle.HeaderRecord(source,entry,path,request.Selection,options.Anonymize,identity.RecordId(source,request.EntryId));
                }).ToArray();
                var profile=ArchiveTemplateStyle.Profile(appearance,options.QrSizeMm,density,headings,options.Anonymize);
                using var encryption=options.Encrypted?KpcEncryptionContext.New(credential??"",token):null;
                var plan=KpcPrintPlan.Build(source,identity,requests,options,profile,encryption,token,appearance);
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

    public string ArchiveTemplateHint=>LArchive("Размер, шапка, подвал и фон общие для обоих видов карточек. QR рассчитывается по свободной области. Для применения изменений сформируйте новый архив.","Розмір, шапка, колонтитул і тло спільні для обох видів карток. QR розраховується за вільною областю. Для застосування змін сформуйте новий архів.","Both card types share size, header, footer and background. QR size uses the available area. Prepare a new archive to apply template changes.");
    private void NotifyArchiveTemplate() => Changed(nameof(ArchiveTemplateHint));
    internal CardAppearance ArchiveTemplateDefaults=>SnapshotAppearance(_appearance);
    internal double ArchiveQrSize=>_appearance.ArchiveQrSizeMm;
    internal void SetQrDensityProfiles(int application,int archive)
    {
        _settings.ApplicationQrDensity=application==0?0:QrDensityProfiles.Normalize(application);
        _settings.ArchiveQrDensity=QrDensityProfiles.Normalize(archive);
        InvalidateArchiveJob();ScheduleCardPreview();
        PreferencesChanged?.Invoke(this,EventArgs.Empty);
    }
}
