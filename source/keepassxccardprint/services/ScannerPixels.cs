using SkiaSharp;

namespace KeePassXCCardPrint.Services;

// One immutable-by-contract pixel buffer, shared by the latest/best frame,
// preview and recognition workers. Each lease can be disposed independently.
internal sealed class ScannerPixels : IDisposable
{
    private sealed class Storage(SKBitmap bitmap,bool releaseOnDispatcher)
    {
        internal readonly SKBitmap Bitmap=bitmap;
        internal readonly bool ReleaseOnDispatcher=releaseOnDispatcher;
        internal int References=1;
    }
    private Storage? _storage;
    internal ScannerPixels(SKBitmap bitmap,bool releaseOnDispatcher=false)=>_storage=new Storage(bitmap,releaseOnDispatcher);
    private ScannerPixels(Storage storage)=>_storage=storage;
    internal SKBitmap AnalysisBitmap=>_storage?.Bitmap??throw new ObjectDisposedException(nameof(ScannerPixels));
    internal SKBitmap Bitmap=>DeferredVideoPicture.Full(AnalysisBitmap);
    internal SKBitmap PresentationBitmap=>DeferredVideoPicture.Preview(AnalysisBitmap);
    internal SKBitmap? PreparedPresentationBitmap=>DeferredVideoPicture.PreparedPreview(AnalysisBitmap);
    internal bool HasDeferred=>DeferredVideoPicture.Has(AnalysisBitmap);
    // Share only while the caller owns a live lease (or under the sample lock).
    internal ScannerPixels Share()
    {
        var storage=_storage??throw new ObjectDisposedException(nameof(ScannerPixels));
        Interlocked.Increment(ref storage.References);
        return new ScannerPixels(storage);
    }
    public void Dispose()
    {
        var storage=Interlocked.Exchange(ref _storage,null);
        if(storage is null||Interlocked.Decrement(ref storage.References)!=0)return;
        // Final native release may enter FFmpeg or its runtime lease. Keep it
        // away from the dispatcher for live camera leases only.
        if(storage.ReleaseOnDispatcher&&DeferredVideoPicture.Has(storage.Bitmap)&&Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
            _=Task.Run(()=>ClearAndDispose(storage.Bitmap));
        else ClearAndDispose(storage.Bitmap);
    }
    internal static unsafe void ClearAndDispose(SKBitmap bitmap)
    {
        LiveVideoSetup.ForgetPicture(bitmap);
        try{DeferredVideoPicture.Clear(bitmap);}
        finally
        {
            try
            {
                bool carrierCleared=ScannerVideoLuma.ClearForDisposal(bitmap);
                if(!carrierCleared&&!VideoBitmapBuffer.TryClear(bitmap)&&bitmap.GetPixels()!=IntPtr.Zero)
                    System.Security.Cryptography.CryptographicOperations.ZeroMemory(new Span<byte>((void*)bitmap.GetPixels(),bitmap.ByteCount));
            }
            finally{bitmap.Dispose();}
        }
    }
    internal static unsafe SKBitmap CopyBgra(IntPtr pixels,int width,int height)
    {
        if(pixels==IntPtr.Zero||width<1||height<1||(long)width*height>32_000_000)throw new NetworkCameraException(NetworkCameraState.Unsupported);
        var bitmap=new SKBitmap(new SKImageInfo(width,height,SKColorType.Bgra8888,SKAlphaType.Opaque));
        try
        {
            if(bitmap.GetPixels()==IntPtr.Zero)throw new NetworkCameraException(NetworkCameraState.Unsupported);
            int stride=checked(width*4),rowBytes=bitmap.RowBytes;
            for(int y=0;y<height;y++)new ReadOnlySpan<byte>((byte*)pixels+y*stride,stride).CopyTo(new Span<byte>((byte*)bitmap.GetPixels()+y*rowBytes,stride));
            return bitmap;
        }
        catch{ClearAndDispose(bitmap);throw;}
    }
}
