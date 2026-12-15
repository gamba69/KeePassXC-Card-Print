using KeePassXCCardPrint.Rendering;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.ViewModels;

public sealed partial class ShellViewModel
{
    private ArchiveTemplateSampleSession? _archiveSampleSession;
    private CardPreviewPosition _archiveSamplePosition;
    private bool ArchiveSampleNavigationReady=>ArchiveTemplateSampleActive && _archiveSampleSession is not null && _templatePreviewCancellation is null;
    private bool CanStepArchiveSample(int direction)=>ArchiveSampleNavigationReady && _archiveSampleSession!.CanStep(_archiveSamplePosition,direction);

    private void ShowArchiveSampleFace(bool back)
    {
        if(!PreviewDuplexAvailable || back==_archiveSamplePosition.Back)
        { Changed(nameof(PreviewIsFront));Changed(nameof(PreviewIsBack));return; }
        NavigateArchiveSample(_archiveSamplePosition with { Back=back },PreviewTransitionReason.SideChange);
    }

    private string ArchiveSampleCount()
    {
        if(_archiveSampleSession is not { } sample)return "";
        string cards=PrintModeText("PrintCountCards"),sheets=PrintModeText("PrintCountSheets");
        return _archiveSamplePosition.Sheet
            ? $"{cards}: {sample.CardCount} · {sheets}: {sample.SheetNumber(_archiveSamplePosition)}/{sample.SheetCount}"
            : $"{cards}: {_archiveSamplePosition.Card+1}/{sample.CardCount} · {sheets}: {(sample.CanShowSheet?sample.SheetCount.ToString():"—")}";
    }

    private void NavigateArchiveSample(CardPreviewPosition requested,PreviewTransitionReason reason)
    {
        if(!ArchiveSampleNavigationReady || _archiveSampleSession is not { } sample)return;
        CancelTemplatePreview(keepArchiveScene:true);
        var cancellation=new CancellationTokenSource();
        _templatePreviewCancellation=cancellation;
        StartArchiveSampleStaleNotice();
        NotifyTemplatePreview();
        // Acquire the lease before yielding: mode changes may dispose the
        // session while the renderer is still replaying its QR matrices.
        _ = RenderArchiveSampleAsync(cancellation,requested,reason,reusable:sample,lease:sample.Borrow());
    }

    private async Task RenderArchiveSampleAsync(CancellationTokenSource cancellation,CardPreviewPosition requested,
        PreviewTransitionReason reason,Func<CancellationToken,ArchiveTemplateSampleSession>? create=null,
        ArchiveTemplateSampleSession? reusable=null,IDisposable? lease=null)
    {
        var token=cancellation.Token;
        ArchiveTemplateSampleSession? created=null;
        SkiaPreviewScene? scene=null;
        try
        {
            if(create is not null)await Task.Delay(85,token);
            var position=await Task.Run(async ()=>
            {
                await _previewRenderGate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    token.ThrowIfCancellationRequested();
                    if(create is not null)created=create(token);
                    var session=created??reusable??throw new InvalidOperationException("Missing sample session.");
                    var resolved=session.Resolve(requested);
                    scene=session.Render(resolved,token);
                    return resolved;
                }
                finally{_previewRenderGate.Release();}
            },token);
            if(token.IsCancellationRequested || !ReferenceEquals(_templatePreviewCancellation,cancellation) || !ArchiveTemplateSampleActive)return;
            // Only a fully rendered, current sample replaces the previous
            // session/cursor. No blank frame, stale count or half-applied page.
            if(created is not null)
            {
                var old=_archiveSampleSession;
                _archiveSampleSession=created;created=null;
                old?.Dispose();
            }
            _archiveSamplePosition=position;
            var next=scene!;scene=null;
            PresentArchiveSample(next,reason);
            _templatePreviewDemo=true;
            if(_archiveSampleSession?.CanShowSheet==false)
                _templatePreviewError=TemplateEditorLayout.L(_settings.Language,
                    "Карточка не помещается на выбранном листе или недоступна начальная позиция.",
                    "Картка не вміщується на вибраному аркуші або недоступна початкова позиція.",
                    "The card does not fit the selected sheet or the first slot is unavailable.");
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) { }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            if(ReferenceEquals(_templatePreviewCancellation,cancellation))
                _templatePreviewError=TemplateEditorLayout.L(_settings.Language,
                    "Не удалось построить образец архива. Проверьте размеры карточки, шапки, QR и подписей.",
                    "Не вдалося побудувати зразок архіву. Перевірте розміри картки, шапки, QR та підписів.",
                    "Unable to render the archive sample. Check card, header, QR and caption dimensions.");
        }
        finally
        {
            scene?.Dispose();created?.Dispose();lease?.Dispose();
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
}
