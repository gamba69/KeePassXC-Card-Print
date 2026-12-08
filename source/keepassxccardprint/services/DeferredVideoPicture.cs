using System.Runtime.CompilerServices;
using SkiaSharp;

namespace KeePassXCCardPrint.Services;

// The scanner owns one target per view; AsyncLocal only carries that target into
// the transport's task and its decoder constructors, never across camera sessions.
internal sealed class VideoPreviewTarget
{
    internal static readonly AsyncLocal<VideoPreviewTarget?> Current=new();
    private sealed record Target(double Width,double Height,double Zoom,double Dpi,bool Rotate);
    private Target? _target;
    private long _displayed,_scanned,_paced,_holdMs;
    internal void MarkPaced(int hold){Interlocked.Increment(ref _paced);Interlocked.Add(ref _holdMs,hold);}
    internal string PacingReport=>FormattableString.Invariant($" / paced {Interlocked.Read(ref _paced)} / hold {Interlocked.Read(ref _holdMs)} ms");
    internal long Scanned=>Interlocked.Read(ref _scanned);
    internal void MarkScanned()=>Interlocked.Increment(ref _scanned);
    internal long Displayed=>Interlocked.Read(ref _displayed);
    internal void MarkDisplayed()=>Interlocked.Increment(ref _displayed);
    internal void Update(double width,double height,double zoom,double dpi,bool rotate)
    {
        if(!double.IsFinite(width)||!double.IsFinite(height)||!double.IsFinite(zoom)||!double.IsFinite(dpi)||width<2||height<2||zoom<=0||dpi<=0)return;
        var old=Volatile.Read(ref _target);
        if(old is not null&&old.Width==width&&old.Height==height&&old.Zoom==zoom&&old.Dpi==dpi&&old.Rotate==rotate)return;
        Volatile.Write(ref _target,new Target(width,height,zoom,dpi,rotate));
    }
    internal (int Width,int Height) Choose(int w,int h)
    {
        var t=Volatile.Read(ref _target);
        if(t is null||w<=0||h<=0)return (w,h);
        double scale=Math.Min(t.Width/(t.Rotate?h:w),t.Height/(t.Rotate?w:h))*t.Zoom*t.Dpi;
        if(scale>=1)return (w,h);
        // Bucket the long edge to avoid rebuilding swscale graphs on every tiny
        // window change. Always round up, never below the physical display need.
        int longest=Math.Max(w,h);
        int edge=(int)Math.Min(longest,Math.Max(256,Math.Ceiling(longest*scale/128)*128));
        return ((int)Math.Min(w,Math.Ceiling((double)w*edge/longest)),(int)Math.Min(h,Math.Ceiling((double)h*edge/longest)));
    }
    internal static void Verify()
    {
        var target=new VideoPreviewTarget();
        target.Update(1280,720,1,1,false);
        if(target.Choose(3840,2160)!=(1280,720))throw new InvalidDataException("Video viewport fit");
        target.Update(720,1280,1,1,true);
        if(target.Choose(3840,2160)!=(1280,720))throw new InvalidDataException("Video viewport rotation");
        target.Update(1280,720,1,1.5,false);
        if(target.Choose(3840,2160)!=(1920,1080))throw new InvalidDataException("Video viewport DPI");
        target.Update(1280,720,4,2,false);
        if(target.Choose(3840,2160)!=(3840,2160))throw new InvalidDataException("Video viewport original cap");
        target.Update(1,1,1,1,false);
        if(target.Choose(3840,2160)!=(3840,2160))throw new InvalidDataException("Video viewport transient layout");
    }
}

// The carrier has full source geometry and immutable Y pixels. Only explicit
// presentation/full-color access materializes RGB. Every consumer owns a
// ScannerPixels lease; the last lease releases the native source and both RGB
// caches. The carrier key is deliberately NOT referenced by this value.
internal sealed class DeferredVideoPicture:IDisposable
{
    private static readonly ConditionalWeakTable<SKBitmap,DeferredVideoPicture> Frames=new();
    private readonly object _gate=new();
    private readonly int _width,_height;
    private Func<bool,SKBitmap>? _render;
    private Action? _release;
    private SKBitmap? _preview,_full;
    private bool _disposed;
    private DeferredVideoPicture(int width,int height,Func<bool,SKBitmap> render,Action release)
    {_width=width;_height=height;_render=render;_release=release;}
    internal static void Attach(SKBitmap carrier,Func<bool,SKBitmap> render,Action release)
    {
        var picture=new DeferredVideoPicture(carrier.Width,carrier.Height,render,release);
        try{Frames.Add(carrier,picture);}
        catch{picture._release=null;picture._render=null;GC.SuppressFinalize(picture);throw;}
    }
    // The scaled preview is already complete. Only full color reconstruction
    // remains deferred, from independently owned CPU bytes.
    internal static void AttachPrepared(SKBitmap carrier,SKBitmap preview,Func<bool,SKBitmap> render,Action release)
    {
        if(preview.Width<=0||preview.Height<=0||preview.Width>carrier.Width||preview.Height>carrier.Height||
            preview.Width==carrier.Width&&preview.Height==carrier.Height)throw new ArgumentException("Prepared preview geometry");
        var picture=new DeferredVideoPicture(carrier.Width,carrier.Height,render,release){_preview=preview};
        try{Frames.Add(carrier,picture);}
        catch{picture._preview=null;picture._release=null;picture._render=null;GC.SuppressFinalize(picture);throw;}
    }
    internal static bool Has(SKBitmap carrier)=>Frames.TryGetValue(carrier,out _);
    internal static SKBitmap Preview(SKBitmap carrier)=>Frames.TryGetValue(carrier,out var picture)?picture.Get(false):carrier;
    internal static SKBitmap Full(SKBitmap carrier)=>Frames.TryGetValue(carrier,out var picture)?picture.Get(true):carrier;
    // The caller holds a live lease, so a published bitmap cannot be disposed.
    internal static SKBitmap? PreparedPreview(SKBitmap carrier)=>Frames.TryGetValue(carrier,out var picture)
        ?Volatile.Read(ref picture._preview)??Volatile.Read(ref picture._full):carrier;
    internal static void Clear(SKBitmap carrier)
    {if(Frames.TryGetValue(carrier,out var picture)&&Frames.Remove(carrier))picture.Dispose();}
    private void ReleaseSource()
    {
        var release=_release;_release=null;_render=null;release?.Invoke();
    }
    private SKBitmap Get(bool full)
    {
        lock(_gate)
        {
            if(_disposed)throw new ObjectDisposedException(nameof(DeferredVideoPicture));
            if(full&&_full is not null)return _full;
            if(!full&&_preview is not null)return _preview;
            if(_full is not null)return _full;
            var image=(_render??throw new InvalidOperationException("Video source released"))(full);
            if(image.Width==_width&&image.Height==_height)
            {
                Volatile.Write(ref _full,image);if(!full)Volatile.Write(ref _preview,image);ReleaseSource();return image;
            }
            if(full){ScannerPixels.ClearAndDispose(image);throw new InvalidOperationException("Full video geometry mismatch");}
            Volatile.Write(ref _preview,image);return image;
        }
    }
    public void Dispose()
    {
        lock(_gate)
        {
            if(_disposed)return;_disposed=true;
            try{ReleaseSource();}
            finally
            {
                if(_preview is not null&&!ReferenceEquals(_preview,_full))ScannerPixels.ClearAndDispose(_preview);
                if(_full is not null)ScannerPixels.ClearAndDispose(_full);
                _preview=_full=null;
            }
        }
        GC.SuppressFinalize(this);
    }
    ~DeferredVideoPicture(){try{Dispose();}catch{}}
    internal static void Verify()
    {
        var carrier=VideoBitmapBuffer.Create(8,4);int rendered=0,released=0;
        Attach(carrier,full=>{rendered++;return VideoBitmapBuffer.Create(full?8:4,full?4:2);},()=>released++);
        using(var owner=new ScannerPixels(carrier))
        using(var share=owner.Share())
        {
            if(!owner.HasDeferred||owner.AnalysisBitmap.Width!=8||rendered!=0)throw new InvalidDataException("Deferred analysis geometry");
            if(owner.PreparedPresentationBitmap is not null||rendered!=0)throw new InvalidDataException("Prepared preview must not render");
            if(share.PresentationBitmap.Width!=4||rendered!=1||released!=0)throw new InvalidDataException("Deferred preview");
            if(owner.PreparedPresentationBitmap?.Width!=4||rendered!=1)throw new InvalidDataException("Prepared preview cache");
            if(owner.Bitmap.Width!=8||rendered!=2||released!=1)throw new InvalidDataException("Deferred full color");
            if(!ReferenceEquals(owner.Bitmap,share.Bitmap)||rendered!=2)throw new InvalidDataException("Deferred color cache");
        }
        if(released!=1)throw new InvalidDataException("Deferred source double release");
        var unused=VideoBitmapBuffer.Create(4,2);
        Attach(unused,_=>throw new InvalidDataException("Unused picture was converted"),()=>released++);
        ScannerPixels.ClearAndDispose(unused);
        if(released!=2)throw new InvalidDataException("Unused source release");
        var alias=VideoBitmapBuffer.Create(4,2);
        Attach(alias,_=>{rendered++;return VideoBitmapBuffer.Create(4,2);},()=>released++);
        using(var owner=new ScannerPixels(alias))
            if(!ReferenceEquals(owner.PresentationBitmap,owner.Bitmap)||rendered!=3||released!=3)throw new InvalidDataException("Full preview reuse");
        if(released!=3)throw new InvalidDataException("Full preview release");
        var prepared=VideoBitmapBuffer.Create(8,4);var small=VideoBitmapBuffer.Create(4,2);
        AttachPrepared(prepared,small,full=>
        {
            if(!full)throw new InvalidDataException("Prepared preview was rendered again");
            rendered++;return VideoBitmapBuffer.Create(8,4);
        },()=>released++);
        using(var owner=new ScannerPixels(prepared))
        {
            if(!ReferenceEquals(owner.PreparedPresentationBitmap,small)||!ReferenceEquals(owner.PresentationBitmap,small)||rendered!=3)
                throw new InvalidDataException("Prepared independent preview");
            if(owner.Bitmap.Width!=8||rendered!=4||released!=4)throw new InvalidDataException("Prepared full reconstruction");
        }
        if(released!=4)throw new InvalidDataException("Prepared release once");
    }
}
