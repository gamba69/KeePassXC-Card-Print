using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.Rendering;

// UI-thread-owned synthetic preview only. Present consumes the caller's scene
// reference; Clear releases everything on representation change or vault close.
internal sealed class ArchiveTemplatePreviewFrames : IDisposable
{
    internal SkiaPreviewScene? Current { get; private set; }
    internal SkiaPreviewScene? Previous { get; private set; }
    internal double PreviousOpacity { get; private set; }

    internal bool Present(SkiaPreviewScene next,bool animate)
    {
        var old=Current;
        // During a rapid edit retain the visually dominant picture, like the
        // actual-card preview. Never insert a blank frame between samples.
        if(animate && Previous is not null && PreviousOpacity>.5)
        {
            old?.Dispose();
            old=Previous;
            Previous=null;
        }
        StopFade();
        Current=next;
        if(animate && old is not null)
        {
            Previous=old;
            PreviousOpacity=1;
            return true;
        }
        old?.Dispose();
        return false;
    }

    internal void Advance(double progress)
    {
        if(Previous is null)return;
        if(progress>=1) StopFade();
        else PreviousOpacity=PreviewTransitionPolicy.OldOpacity(progress);
    }

    internal void StopFade()
    {
        var old=Previous;
        Previous=null;
        PreviousOpacity=0;
        old?.Dispose();
    }

    internal void Clear()
    {
        StopFade();
        var old=Current;
        Current=null;
        old?.Dispose();
    }

    public void Dispose()=>Clear();
}
