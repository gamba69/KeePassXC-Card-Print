using System.Globalization;
using System.Text.Json;
using KeePassXCCardPrint.Archive;
using KeePassXCCardPrint.Models;
using KeePassXCCardPrint.Rendering;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.ViewModels;

public sealed partial class ShellViewModel
{
    // A disposable rendering cache, not a user-created archive. Its source,
    // selection and input key must match before output can be started.
    private sealed record LiveArchivePlan(KpcPrintPlan Plan,PhysicalCard[] Cards,CardAppearance Appearance,
        Guid[] Entries,VaultSnapshot Source,string Mode,string InputKey,string QrKey,string DisclosureKey);
    private LiveArchivePlan? _preparedArchive;
    private ArchivePrintOverrides _archiveOptions=new();
    private ArchiveRevisionCache _archiveRevisions=new();
    private KpcEncryptionContext? _archiveEncryption;
    private CancellationTokenSource? _archiveKeyDerivation;
    private string? _archiveDesiredKey,_archiveRunningKey,_archiveFailedKey;
    private bool _archiveBuildQueued;
    private long _archiveProtectionGeneration;
    private bool _archiveKeyRequired=>_archiveOptions.Encrypted && _archiveEncryption is null;
    private bool CanUseArchivePlan=>ShowArchivePrintSettings && !Busy && !_previewExporting &&
        _snapshot?.Archive is not null && _selectedCount>0 && !_archiveKeyRequired && _archiveKeyDerivation is null;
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
        job.Mode==_settings.PrintRepresentationMode && job.InputKey==_archiveDesiredKey &&
        job.Entries.SequenceEqual(SelectedArchiveEntries());
    private bool HasCurrentArchivePreviewLayout=>HasCurrentArchiveJob &&
        ReferenceEquals(_previewArchiveCards,_preparedArchive?.Cards);
    private bool ArchivePlanPending=>ShowArchivePrintSettings && !HasCurrentArchiveJob;
    private bool CanNavigateActualPreview=>!ArchivePlanPending && (!ShowArchivePrintSettings ||
        (HasCurrentArchivePreviewLayout && _previewCommittedRevision==_previewRevision));
    private bool RetainedArchiveFrame=>ShowArchivePrintSettings && _preparedArchive is not null && _previewScene is not null && !TemplatePreviewForced;
    private ArchivePreparationState ArchiveState => PrintRepresentation.ResolveArchivePreparationState(
        _archiveBuild is not null || _archiveKeyDerivation is not null, Busy, _snapshot is not null, _snapshot?.Archive is not null,
        _selectedCount, _previewExporting, HasCurrentArchiveJob, _archiveStatusCode);
    private PrintPreviewPrerequisite PreviewPrerequisite => PrintRepresentation.ResolvePreviewPrerequisite(
        _snapshot is not null, _selectedCount, Busy, TemplatePreviewForced);
    public bool CommonPreviewWaiting => PreviewPrerequisite != PrintPreviewPrerequisite.None;
    public bool CommonPreviewOpenVisible => PreviewPrerequisite == PrintPreviewPrerequisite.NoVault;
    public bool ShowPrintPreviewViewport => ShowOrdinaryPrintPreview && !CommonPreviewWaiting;
    public bool ArchivePreviewWaiting => !TemplatePreviewForced && !RetainedArchiveFrame && PrintRepresentation.ShowsArchivePreparation(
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
    public bool CanPrepareArchive => ShowArchivePrintSettings && !Busy && !_previewExporting && _archiveKeyDerivation is null &&
        _snapshot?.Archive is not null && _selectedCount>0;
    public bool ArchiveBuildActive=>_archiveBuild is not null || _archiveKeyDerivation is not null;
    public bool ArchiveRetryVisible=>_archiveFailedKey is not null && CanUseArchivePlan && !ArchiveBuildActive;
    public string ArchiveRetryLabel=>LArchive("Повторить расчёт","Повторити розрахунок","Retry calculation");
    public bool ArchivePasswordRequired=>_archiveKeyRequired && _archiveKeyDerivation is null;
    internal KpcPrintOptions CurrentArchiveOptions=>_archiveOptions.Resolve(_appearance);
    internal bool HasArchiveEncryptionKey=>_archiveEncryption is not null;
    public string CommonPreviewOpenLabel=>LArchive("Открыть базу…","Відкрити базу…","Open database…");
    public string ArchivePrepareLabel=>LArchive("Параметры архивной печати…","Параметри архівного друку…","Archive print settings…");
    public string ArchiveCancelLabel=>LArchive("Отмена","Скасувати","Cancel");
    public string ArchiveJobStatus=>ArchivePasswordRequired
        ? LArchive("Для зашифрованных карточек задайте пароль восстановления в параметрах печати.","Для зашифрованих карток задайте пароль відновлення в параметрах друку.","Set a recovery password in print settings for encrypted cards.")
        : ArchiveState switch
    {
        ArchivePreparationState.NoVault=>PreviewPrerequisiteMessage(PrintPreviewPrerequisite.NoVault),
        ArchivePreparationState.VaultBusy=>PreviewPrerequisiteMessage(PrintPreviewPrerequisite.VaultBusy),
        ArchivePreparationState.Unavailable=>LArchive("Архивные данные недоступны. Попробуйте заново открыть базу.","Архівні дані недоступні. Спробуйте повторно відкрити базу.","Archive data is unavailable. Try reopening the database."),
        ArchivePreparationState.NoSelection=>PreviewPrerequisiteMessage(PrintPreviewPrerequisite.NoSelection),
        ArchivePreparationState.Building=>LArchive("Формирование архивных карточек…","Формування архівних карток…","Preparing archive cards…"),
        ArchivePreparationState.Ready when _preparedArchive is { } j=>
            LArchive("Карточки: ","Картки: ","Cards: ")+j.Plan.Cards.Count+" "+LArchive("карточек","карток","cards")+" / "+j.Plan.SideCount+" "+LArchive("сторон","сторін","faces")+" · "+
            (j.Plan.Duplex?LArchive("Двусторонняя печать","Двосторонній друк","Duplex printing")+" · "+LArchive("Оборотов с данными: ","Зворотів із даними: ","Data backs: ")+j.Plan.Cards.Count(c=>c.ArchiveBack is not null):LArchive("Односторонняя печать","Односторонній друк","Single-sided printing"))+
            " · QR Q · "+QrDensityProfiles.Get(j.Plan.Profile.Density).Label(_settings.Language)+" · "+j.Plan.Profile.SideMm.ToString("0.##",CultureInfo.InvariantCulture)+" mm",
        ArchivePreparationState.Failed=>LArchive("Не удалось рассчитать карточки. Проверьте состав, геометрию и ограничения. ","Не вдалося розрахувати картки. Перевірте склад, геометрію та обмеження. ","Unable to calculate cards. Check contents, geometry and limits. ")+_archiveFailure,
        ArchivePreparationState.Cancelled=>LArchive("Формирование отменено.","Формування скасовано.","Preparation cancelled."),
        ArchivePreparationState.Exporting=>LArchive("Дождитесь завершения экспорта.","Дочекайтеся завершення експорту.","Wait for the export to finish."),
        _=>LArchive("Расчёт карточек…","Розрахунок карток…","Calculating cards…")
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
            nameof(ArchivePrepareLabel),nameof(ArchiveCancelLabel),nameof(ArchiveRetryVisible),nameof(ArchiveRetryLabel),nameof(ArchivePasswordRequired),
            nameof(PreviewCanGoBack),nameof(PreviewCanGoNext),nameof(PreviewDuplexAvailable),nameof(PreviewDuplexControlsVisible),nameof(PreviewHasCard),nameof(PreviewError),
            nameof(ShowOrdinaryPrintPreview),nameof(ShowArchivePrintControls),nameof(PreviewStandardRepresentationSelected),nameof(PreviewArchiveRepresentationSelected),nameof(PreviewAllRepresentationSelected),nameof(PreviewScene),nameof(PreviewPreviousScene),nameof(PrintReady),nameof(PreviewCardCount)})Changed(name);
    }
    private CardAppearance EffectivePrintAppearance=>ShowArchivePrintSettings && _preparedArchive is not null?_preparedArchive!.Appearance:_appearance;
    private IDisposable? BorrowActualArchivePreview()=>ShowArchivePrintSettings && HasCurrentArchiveJob?_preparedArchive!.Plan.Borrow():null;
    internal IDisposable? BorrowArchivePrintJob()=>!TemplatePreviewForced?BorrowActualArchivePreview():null;
    internal bool IsCurrentPrintableJob(IReadOnlyList<CardPrintSheet> sheets)=>PrintReady && ReferenceEquals(sheets,_previewSheets);
    public void CancelArchivePreparation()
    {
        _archiveFailedKey=_archiveDesiredKey;_archiveBuildQueued=false;
        _archiveBuild?.Cancel();_archiveKeyDerivation?.Cancel();
        _archiveStatusCode="cancelled";NotifyArchivePrint();
    }
    public void RetryAutomaticArchivePlan()
    {
        _archiveFailedKey=null;ScheduleCardPreview();
    }
    private void InvalidateArchiveJob()
    {
        _archiveBuild?.Cancel();_archiveBuildQueued=false;
        _archiveDesiredKey=null;_archiveFailedKey=null;
        var old=_preparedArchive;_preparedArchive=null;_archiveStatusCode="prepare";_archiveFailure=null;
        if(old is not null || _previewScene is not null)CloseCardPreview(resetTemplatePreview:false);
        old?.Plan.Dispose();
        NotifyArchivePrint();
    }
    private void ResetArchiveProtection()
    {
        _archiveProtectionGeneration++;
        _archiveKeyDerivation?.Cancel();_archiveKeyDerivation=null;
        _archiveEncryption?.Dispose();_archiveEncryption=null;
        _archiveRevisions.Dispose();_archiveRevisions=new();
    }
    private void CheckArchiveSelection()
    {
        var selected=SelectedArchiveEntries();
        if((_archiveBuild is not null && !_archiveBuildEntries.SequenceEqual(selected)) ||
            (_preparedArchive is { } job && !job.Entries.SequenceEqual(selected)))
            InvalidateArchiveJob();
        // No retained sealed payloads for an empty selection. Copies already
        // borrowed by an in-flight worker are disposed by that worker.
        _archiveRevisions.SetSelection(selected);
        NotifyArchivePrint();
    }
    // Called on the UI dispatcher before the ordinary source is released. The
    // sole archive worker may still read its detached graph; transfer disposal
    // ownership to the worker completion rather than zeroing buffers in flight.
    private void ReleaseArchiveForVaultClose()
    {
        InvalidateArchiveJob();
        ResetArchiveProtection();_archiveOptions=new(_settings.ArchivePrint);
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
    // Applying a settings dialog changes the inputs, never starts a special
    // manual archive workflow. A password is used only to derive a context.
    internal async Task ApplyArchivePrintOptionsAsync(KpcPrintOptions options,string? credential)
    {
        if(!CanPrepareArchive)return;
        if(options.Encrypted && _archiveEncryption is null && string.IsNullOrEmpty(credential))return;
        bool changeKey=options.Encrypted!=_archiveOptions.Encrypted || !string.IsNullOrEmpty(credential);
        bool changeProtection=changeKey || options.Anonymize!=_archiveOptions.Anonymized;
        // A no-op settings dialog does not discard the current print plan.
        if(!changeProtection && ArchivePrintOverrides.Key(options)==ArchivePrintOverrides.Key(CurrentArchiveOptions))return;
        InvalidateArchiveJob();
        if(changeKey)ResetArchiveProtection();
        else if(changeProtection){_archiveRevisions.Dispose();_archiveRevisions=new();}
        _archiveOptions.Apply(_appearance,options);
        _settings.ArchivePrint=_archiveOptions.Snapshot();
        PreferencesChanged?.Invoke(this,EventArgs.Empty);
        if(changeKey && options.Encrypted)
        {
            var snapshot=_snapshot;
            var generation=_archiveProtectionGeneration;
            var cancellation=new CancellationTokenSource();_archiveKeyDerivation=cancellation;
            KpcEncryptionContext? created=null;
            NotifyArchivePrint();
            try
            {
                created=await Task.Run(()=>KpcEncryptionContext.New(credential!,cancellation.Token),cancellation.Token);
                if(!cancellation.IsCancellationRequested && generation==_archiveProtectionGeneration && ReferenceEquals(snapshot,_snapshot))
                { _archiveEncryption=created;created=null; }
            }
            catch(OperationCanceledException) when(cancellation.IsCancellationRequested) { }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            { if(generation==_archiveProtectionGeneration)_archiveFailure=ex.GetType().Name; }
            finally
            {
                credential=null;created?.Dispose();
                if(ReferenceEquals(_archiveKeyDerivation,cancellation))_archiveKeyDerivation=null;
                cancellation.Dispose();NotifyArchivePrint();
            }
            if(generation!=_archiveProtectionGeneration || !ReferenceEquals(snapshot,_snapshot))return;
        }
        ScheduleCardPreview();
    }

    // Invoked by the shared preview scheduler. Sheet/zoom/navigation do not
    // change this key; a paper-only edit therefore uses the existing QR plan.
    private bool EnsureAutomaticArchivePlan()
    {
        if(!ShowArchivePrintSettings)return true;
        if(!CanUseArchivePlan){NotifyArchivePrint();return false;}
        var options=CurrentArchiveOptions;
        var appearance=SnapshotAppearance(_appearance);appearance.DuplexEnabled=options.Duplex;
        var mapping=CloneMap(_map);
        var entries=SelectedArchiveEntries();
        string mode=_settings.PrintRepresentationMode;
        int density=_settings.ArchiveQrDensity;
        string mappingKey=JsonSerializer.Serialize(mapping,VaultJsonContext.Default.DictionaryStringFieldRule);
        string prefixKey;
        try { prefixKey=string.Join(";",DomainPrefixStore.Load()); }
        catch(InvalidDataException){prefixKey="invalid";}
        string disclosure=ArchiveRevisionCache.Parts(string.Join(",",entries.Select(id=>id.ToString("N"))),ArchivePrintOverrides.Key(options),mappingKey,prefixKey,
            $"{appearance.ArchiveShowUserName}/{appearance.ArchiveShowUrl}/{appearance.ArchiveShowModified}");
        string appearanceKey=JsonSerializer.Serialize(appearance,CardAppearanceJsonContext.Default.CardAppearance);
        string key=ArchiveRevisionCache.Parts(mode,density.ToString(CultureInfo.InvariantCulture),appearance.ApplicationQrDensity.ToString(CultureInfo.InvariantCulture),disclosure,appearanceKey);
        if(_archiveDesiredKey!=key)
        {
            _archiveDesiredKey=key;_archiveFailedKey=null;_archiveFailure=null;_previewError="";Changed(nameof(PreviewError));
            // A retained old frame is permissible only for a cosmetic edit of
            // the same archive-only selection. Mixed output can expose fields
            // hidden by a template edit, so it is always cleared first.
            if(_preparedArchive is { } previous && (mode!=PrintRepresentation.Archive || previous.DisclosureKey!=disclosure))
            {
                CloseCardPreview(resetTemplatePreview:false); // retain the immutable plan as a possible QR cache only
            }
            else
            {
                _previewTimer.Stop();_previewCancellation?.Cancel();_prefetchCancellation?.Cancel();
                _previewRevision++;_previewCommittedRevision=-1;_appearanceBuildQueued=false;
                _previewCacheEpoch++;_previewCache.Clear();
                if(_previewScene is not null)PreviewUpdating=true;
            }
        }
        if(HasCurrentArchiveJob)return true;
        if(_archiveFailedKey==key){NotifyArchivePrint();return false;}
        if(_archiveBuild is not null)
        {
            if(_archiveRunningKey!=key || _archiveBuild.IsCancellationRequested){_archiveBuildQueued=true;_archiveBuild.Cancel();}
            NotifyArchivePrint();return false;
        }
        _ = BuildAutomaticArchivePlanAsync(options,appearance,mapping,entries,mode,density,key,disclosure,mappingKey,prefixKey);
        return false;
    }

    private async Task BuildAutomaticArchivePlanAsync(KpcPrintOptions options,CardAppearance appearance,
        Dictionary<string,FieldRule> mapping,Guid[] entries,string mode,int density,string key,string disclosure,string mappingKey,string prefixKey)
    {
        if(!CanUseArchivePlan || _archiveBuild is not null || _snapshot?.Archive is not { } source)return;
        var snapshot=_snapshot;
        var selected=VaultRecords.Where(r=>r.Selected).Select(SnapshotRecord).ToArray();
        var ordinaryAppearance=appearance;
        var knownIds=VaultRecords.Select(r=>new VaultRecord{Uuid=r.Uuid}).ToArray();
        var encryption=_archiveEncryption;var revisions=_archiveRevisions;
        bool verifyRealSource = !_isDemoMode;
        revisions.SetSelection(entries);
        var previous=_preparedArchive;
        using var previousLease=previous?.Plan.Borrow();
        if(_archiveDatabaseId==Guid.Empty)_archiveDatabaseId=Guid.NewGuid();
        Guid dbId=_archiveDatabaseId;
        var recordIds=_archiveRecordIds;
        var cancel=new CancellationTokenSource();_archiveBuild=cancel;_archiveBuildEntries=entries;
        _archiveRunningKey=key;_archiveBuildQueued=false;
        _archiveBorrowedSource=source;_releaseBorrowedArchive=false;_archiveStatusCode="building";
        var token=cancel.Token;NotifyArchivePrint();
        KpcPrintPlan? pending=null;
        bool committed=false;
        try
        {
            await Task.Delay(100,token); // same coalesced interaction as ordinary preview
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
                var revisionKeys=requests.Select(r=>ArchiveRevisionCache.Key(r,profile.FragmentCapacity,identity.RecordId(source,r.EntryId))).ToArray();
                string qrKey=ArchiveRevisionCache.Parts($"{profile}/{options.Duplex}/{options.OneRecordPerCard}/{options.Anonymize}/{options.Encrypted}",
                    $"{appearance.ArchiveShowUserName}/{appearance.ArchiveShowUrl}/{appearance.ArchiveShowModified}",mappingKey,prefixKey,ArchiveRevisionCache.Parts(revisionKeys));
                // Reuse complete QR matrices for unchanged physical plans.
                // Otherwise reuse sealed revisions at the same fragment capacity.
                // A changed capacity gets new revision IDs: old fragments must
                // not be mixed with a different range partition of one revision.
                bool reuse=previous is not null && previous.QrKey==qrKey;
                using var verification = verifyRealSource && !reuse ? KpcVerificationKey.TryLocal(create: false) : null;
                var plan=reuse?previous!.Plan:KpcPrintPlan.Build(source,identity,requests,options,profile,encryption,token,appearance,mapping,revisions,verification);
                try
                {
                    token.ThrowIfCancellationRequested();
                    revisions.RetainOnly(revisionKeys);
                    var cards=(mode==PrintRepresentation.All?ordinary.Concat(plan.Cards):plan.Cards).ToArray();
                    return (Plan:plan,Cards:cards,Ids:identity.ExportConfirmedMapping(),QrKey:qrKey,Reuse:reuse);
                }
                catch{if(!reuse)plan.Dispose();throw;}
            },token);
            if(!built.Reuse)pending=built.Plan;
            token.ThrowIfCancellationRequested();
            if(!ReferenceEquals(snapshot,_snapshot)||key!=_archiveDesiredKey||mode!=_settings.PrintRepresentationMode||!entries.SequenceEqual(SelectedArchiveEntries()))return;
            // Publish only complete, current immutable plans. No stale sheets
            // are printable while the common renderer consumes this result.
            _previewCommittedRevision=-1;
            var old=_preparedArchive;
            _preparedArchive=new(built.Plan,built.Cards,appearance,entries,snapshot,mode,key,built.QrKey,disclosure);pending=null;
            if(old is not null && !ReferenceEquals(old.Plan,built.Plan))old.Plan.Dispose();
            _archiveDatabaseId=dbId;_archiveRecordIds=built.Ids;_archiveStatusCode="ready";
            committed=true;
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested)
        { if(key==_archiveDesiredKey && !_archiveBuildQueued){_archiveStatusCode="cancelled";_archiveFailedKey=key;} }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            if(key==_archiveDesiredKey && !token.IsCancellationRequested)
            { _archiveStatusCode="failed";_archiveFailedKey=key;_archiveFailure=ex is KpcException k?k.Code.ToString():ex.GetType().Name; }
        }
        finally
        {
            pending?.Dispose();
            if(_releaseBorrowedArchive)source.Dispose();
            _archiveBorrowedSource=null;_releaseBorrowedArchive=false;_archiveBuild=null;_archiveBuildEntries=[];_archiveRunningKey=null;cancel.Dispose();
            bool queued=_archiveBuildQueued || (_archiveDesiredKey is not null && _archiveDesiredKey!=key);
            _archiveBuildQueued=false;
            if(committed) { UpdatePreviewDisplayWidth();ScheduleCardPreview(); }
            else if(queued && CanUseArchivePlan)ScheduleCardPreview();
            else if(key==_archiveDesiredKey && !HasCurrentArchiveJob)
            { PreviewUpdating=false;_previewError=ArchiveJobStatus;Changed(nameof(PreviewError)); }
            NotifyArchivePrint();
        }
    }

    public string ArchiveTemplateHint=>LArchive("Карточки автоматически обновляются по выбранным записям и шаблону. Образец не печатается.","Картки автоматично оновлюються за вибраними записами й шаблоном. Зразок не друкується.","Cards update automatically from the selected entries and template. Samples cannot be printed.");
    private void NotifyArchiveTemplate() => Changed(nameof(ArchiveTemplateHint));
    internal CardAppearance ArchiveTemplateDefaults
    {
        get
        {
            var a=SnapshotAppearance(_appearance);var options=CurrentArchiveOptions;
            a.DuplexEnabled=options.Duplex;a.ArchiveOneRecord=options.OneRecordPerCard;
            a.ArchiveScope=options.Mode switch{KpcSelectionMode.PrintedFields=>"printed",KpcSelectionMode.SelectedFields=>"selected",_=>"full"};
            a.ArchiveAttachments=options.Flags.HasFlag(KpcSelectionFlags.Attachments);
            a.ArchiveHistory=options.Flags.HasFlag(KpcSelectionFlags.History);
            a.ArchiveCustomIcons=options.Flags.HasFlag(KpcSelectionFlags.CustomIcons);
            return a;
        }
    }
    internal double ArchiveQrSize=>_appearance.ArchiveQrSizeMm;
    internal void SetQrDensityProfiles(int application,int archive)
    {
        _settings.ApplicationQrDensity=application==0?0:QrDensityProfiles.Normalize(application);
        _settings.ArchiveQrDensity=QrDensityProfiles.Normalize(archive);
        ScheduleCardPreview();
        PreferencesChanged?.Invoke(this,EventArgs.Empty);
    }
}
