using System.Runtime.InteropServices;
using System.Security.Cryptography;
using SkiaSharp;

namespace KeePassXCCardPrint.Services;

internal sealed unsafe partial class AvCodecVideoDecoder
{
    // The scanner keeps full geometry and original luma, but a small viewport
    // does not need a full-size BGRA image every time. Only owned CPU bytes
    // cross the decoder boundary. No AVFrame, codec, GPU device, swscale context
    // or decoder delegate is retained by the snapshot.
    private OwnedScalerPool? _directColorPool;
    private void CloseDirectColorPool(){var pool=_directColorPool;_directColorPool=null;pool?.Dispose();}
    private SKBitmap CreateDirectPicture(nint picture)
    {
        var src=(FramePrefix*)picture;
        var size=_viewport?.Choose(src->Width,src->Height)??(src->Width,src->Height);
        if((long)size.Item1*size.Item2*2>=(long)src->Width*src->Height||
            !LumaFormat(src,out bool full,out int bits,out int shift)||
            OwnedColorSnapshot.TryCopy(_runtime!,src) is not { } snapshot)
            return ConvertColor(picture,src->Width,src->Height,true);
        SKBitmap? carrier=null;
        try
        {
            carrier=ScannerVideoLuma.CreateCarrier(src->Width,src->Height,src->Data0,src->Linesize[0],full,bits,shift);
            // Capture only detached storage and values, never the decoder or an
            // AVFrame. The existing latest-frame presentation worker performs
            // scaling concurrently with the next decode. QR can start immediately.
            int colorWorkers=ColorWorkers;
            // A validation runtime may unload its DLLs; do not retain any of its
            // function pointers or contexts. Installed modules are process-owned.
            var pool=FfmpegRuntime.IsValidation?null:(_directColorPool??=new OwnedScalerPool());
            DeferredVideoPicture.Attach(carrier,fullColor=>fullColor?snapshot.RenderFull(colorWorkers,pool):
                snapshot.RenderPreview(size.Item1,size.Item2,colorWorkers,pool),snapshot.Dispose);
            var output=carrier;carrier=null;return output;
        }
        catch
        {
            try{if(carrier is not null)ScannerPixels.ClearAndDispose(carrier);}
            finally{snapshot.Dispose();}
            throw;
        }
    }

    private int DirectBits(FramePrefix* src)
        =>src->Format==_lumaP010||_luma10.Contains(src->Format)?10:
            _luma8.Contains(src->Format)||_lumaFull.Contains(src->Format)?8:0;

    private static void VerifyOwnedColorSnapshot(FfmpegRuntime runtime)
    {
        OwnedColorSnapshot.VerifyPool();
        using(var pool=new OwnedScalerPool())
        {
            var key=new ScalerKey(4,4,0,1,1,1,1,1,2,2,1);
            var first=pool.Rent(runtime,key);pool.Return(first,true);
            var second=pool.Rent(runtime,key);
            if(!ReferenceEquals(first,second)){second.Dispose();throw new InvalidDataException("Scaler workspace reuse");}
            var concurrent=pool.Rent(runtime,key);
            try
            {
                if(ReferenceEquals(second,concurrent))throw new InvalidDataException("Scaler concurrent ownership");
                pool.Dispose(); // must not wait for checked-out CPU workspaces
                if(second.Context==0||concurrent.Context==0)throw new InvalidDataException("Scaler closed active workspace");
            }
            finally{pool.Return(second,true);pool.Return(concurrent,true);}
            if(second.Context!=0||concurrent.Context!=0)throw new InvalidDataException("Scaler close-on-return");
        }
        // Deliberately overwrite the source after copying: the reconstructed
        // full image must not depend on the decoder, input frame or source memory.
        var fmt=(delegate* unmanaged[Cdecl]<byte*,int>)Export(runtime.Util,"av_get_pix_fmt");
        using var renderPool=new OwnedScalerPool();
        foreach(int bits in new[]{8,10})
        {
            int format;byte[] name=System.Text.Encoding.ASCII.GetBytes((bits==8?"yuv420p":"yuv420p10le")+"\0");
            fixed(byte* n=name)format=fmt(n);
            int bytes=bits==8?1:2;byte[] y=new byte[16*bytes],u=new byte[4*bytes],v=new byte[4*bytes];
            for(int i=0;i<16;i++)
            {
                int value=i%4<2?(bits==8?16:64):(bits==8?235:940);
                y[i*bytes]=(byte)value;if(bytes==2)y[i*bytes+1]=(byte)(value>>8);
            }
            for(int i=0;i<4;i++){int mid=bits==8?128:512;u[i*bytes]=v[i*bytes]=(byte)mid;if(bytes==2)u[i*bytes+1]=v[i*bytes+1]=(byte)(mid>>8);}
            fixed(byte* yp=y,up=u,vp=v)
            {
                FramePrefix frame=default;frame.Width=4;frame.Height=4;frame.Format=format;frame.ColorRange=1;
                frame.ColorSpace=1;frame.ColorPrimaries=1;frame.ColorTransfer=1;frame.ChromaLocation=1;
                frame.Data0=(nint)yp;frame.Data1=(nint)up;frame.Data2=(nint)vp;
                frame.Linesize[0]=4*bytes;frame.Linesize[1]=frame.Linesize[2]=2*bytes;
                using var snapshot=OwnedColorSnapshot.TryCopy(runtime,&frame)??throw new InvalidDataException("Owned color fixture copy");
                Array.Clear(y);Array.Clear(u);Array.Clear(v);
                for(int pass=0;pass<3;pass++)
                {
                    var preview=snapshot.RenderPreview(2,2,1,renderPool);
                    try{if(preview.Width!=2||preview.Height!=2||preview.GetPixel(0,0).Alpha!=255)throw new InvalidDataException("Owned preview dimensions");}
                    finally{ScannerPixels.ClearAndDispose(preview);}
                }
                var result=snapshot.RenderFull(1,renderPool);
                try
                {
                    var black=result.GetPixel(0,1);var white=result.GetPixel(3,1);
                    if(result.Width!=4||result.Height!=4||black.Alpha!=255||white.Alpha!=255||black.Red>16||white.Red<239)
                        throw new InvalidDataException("Owned color fixture reconstruction");
                }
                finally{ScannerPixels.ClearAndDispose(result);}
            }
        }
    }

    private readonly record struct ScalerKey(int SourceWidth,int SourceHeight,int Format,int Range,int Primaries,int Transfer,int Space,int Chroma,int Width,int Height,int Workers);
    // A lease has exactly one active CPU owner; a short monitor protects only
    // idle slots. Closing never waits for a checked-out conversion. Native
    // workspaces are freed outside the monitor, and never contain GPU objects.
    private sealed class OwnedScalerPool:IDisposable
    {
        private readonly object _gate=new();
        private readonly List<ScalerWorkspace> _idle=new(2);
        private bool _closed;
        internal ScalerWorkspace Rent(FfmpegRuntime runtime,ScalerKey key)
        {
            ScalerWorkspace? retired=null;
            lock(_gate)
            {
                if(!_closed)
                {
                    for(int i=0;i<_idle.Count;i++)if(_idle[i].Key==key)
                    {var hit=_idle[i];_idle.RemoveAt(i);return hit;}
                    if(_idle.Count==2){retired=_idle[0];_idle.RemoveAt(0);}
                }
            }
            retired?.Dispose();return new ScalerWorkspace(runtime,key);
        }
        internal void Return(ScalerWorkspace workspace,bool reusable)
        {
            if(reusable)
            {
                lock(_gate)
                {
                    if(!_closed&&_idle.Count<2){_idle.Add(workspace);return;}
                }
            }
            workspace.Dispose();
        }
        public void Dispose()
        {
            ScalerWorkspace? first=null,second=null;
            lock(_gate)
            {
                if(_closed)return;_closed=true;
                if(_idle.Count>0)first=_idle[0];if(_idle.Count>1)second=_idle[1];_idle.Clear();
            }
            try{first?.Dispose();}finally{second?.Dispose();}
        }
    }
    private sealed class ScalerWorkspace:IDisposable
    {
        internal readonly ScalerKey Key;
        internal nint Source,Destination,Context;
        internal readonly int Bgra;
        internal readonly delegate* unmanaged[Cdecl]<nint*,int*,byte*,int,int,int,int,int> Fill;
        internal readonly delegate* unmanaged[Cdecl]<byte*,nuint,delegate* unmanaged[Cdecl]<nint,byte*,void>,nint,int,nint> Wrap;
        internal readonly delegate* unmanaged[Cdecl]<nint,nint,nint,int> Scale;
        private readonly delegate* unmanaged[Cdecl]<nint*,void> _free;
        private readonly delegate* unmanaged[Cdecl]<nint,void> _unref,_freeScaler;
        internal ScalerWorkspace(FfmpegRuntime runtime,ScalerKey key)
        {
            Key=key;nint u=runtime.Util,s=runtime.Scale;
            var allocate=(delegate* unmanaged[Cdecl]<nint>)Export(u,"av_frame_alloc");
            _free=(delegate* unmanaged[Cdecl]<nint*,void>)Export(u,"av_frame_free");
            _unref=(delegate* unmanaged[Cdecl]<nint,void>)Export(u,"av_frame_unref");
            Fill=(delegate* unmanaged[Cdecl]<nint*,int*,byte*,int,int,int,int,int>)Export(u,"av_image_fill_arrays");
            Wrap=(delegate* unmanaged[Cdecl]<byte*,nuint,delegate* unmanaged[Cdecl]<nint,byte*,void>,nint,int,nint>)Export(u,"av_buffer_create");
            var format=(delegate* unmanaged[Cdecl]<byte*,int>)Export(u,"av_get_pix_fmt");
            var scaler=(delegate* unmanaged[Cdecl]<nint>)Export(s,"sws_alloc_context");
            Scale=(delegate* unmanaged[Cdecl]<nint,nint,nint,int>)Export(s,"sws_scale_frame");
            _freeScaler=(delegate* unmanaged[Cdecl]<nint,void>)Export(s,"sws_freeContext");
            var option=(delegate* unmanaged[Cdecl]<nint,byte*,long,int,int>)Export(u,"av_opt_set_int");
            fixed(byte* name="bgra\0"u8)Bgra=format(name);
            try
            {
                Source=allocate();Destination=allocate();Context=scaler();
                if(Source==0||Destination==0||Context==0||Bgra<0)throw Fail("owned color allocation");
                fixed(byte* name="threads\0"u8)if(option(Context,name,key.Workers,0)<0)throw Fail("owned color threads");
            }
            catch{Dispose();throw;}
        }
        internal void ClearFrames(){_unref(Destination);_unref(Source);}
        public void Dispose()
        {
            if(Context!=0){_freeScaler(Context);Context=0;}
            if(Destination!=0){nint p=Destination;Destination=0;_free(&p);}
            if(Source!=0){nint p=Source;Source=0;_free(&p);}
        }
    }
    private sealed class OwnedColorSnapshot:IDisposable
    {
        private const long Budget=128L*1024*1024;
        private const int FrameLimit=64*1024*1024;
        // Count both checked-out and idle bytes against the same hard budget.
        // Idle blocks are always wiped; renting one requires no second clear.
        private static readonly object PoolGate=new();
        private static readonly List<(nint Pointer,int Size)> Pool=new();
        private const long CacheLimit=96L*1024*1024;
        private static long _ownedBytes,_idleBytes;
        private nint _pixels;
        private readonly int _size,_allocation,_width,_height,_format,_range,_primaries,_transfer,_space,_chroma;
        private OwnedColorSnapshot(nint pixels,int size,int allocation,FramePrefix* source)
        {
            _pixels=pixels;_size=size;_allocation=allocation;_width=source->Width;_height=source->Height;_format=source->Format;
            _range=source->ColorRange;_primaries=source->ColorPrimaries;_transfer=source->ColorTransfer;_space=source->ColorSpace;_chroma=source->ChromaLocation;
        }
        private static void EvictOldest()
        {
            var old=Pool[0];Pool.RemoveAt(0);_idleBytes-=old.Size;_ownedBytes-=old.Size;
            NativeMemory.AlignedFree((void*)old.Pointer);
        }
        private static nint Rent(int bytes)
        {
            lock(PoolGate)
            {
                for(int i=0;i<Pool.Count;i++)if(Pool[i].Size==bytes)
                {
                    var old=Pool[i];Pool.RemoveAt(i);_idleBytes-=bytes;return old.Pointer;
                }
                while(Pool.Count>0&&bytes>Budget-_ownedBytes)EvictOldest();
                if(bytes>Budget-_ownedBytes)return 0;
                _ownedBytes+=bytes;
            }
            nint pixels=0;
            try
            {
                pixels=(nint)NativeMemory.AlignedAlloc((nuint)bytes,64);
                if(pixels!=0)NativeMemory.Clear((void*)pixels,(nuint)bytes);
                return pixels;
            }
            finally{if(pixels==0)lock(PoolGate)_ownedBytes-=bytes;}
        }
        private static void Return(nint pixels,int bytes)
        {
            CryptographicOperations.ZeroMemory(new Span<byte>((void*)pixels,bytes));
            lock(PoolGate)
            {
                while(Pool.Count>0&&(Pool.Count>=4||_idleBytes+bytes>CacheLimit))EvictOldest();
                if(bytes<=CacheLimit)
                {
                    try{Pool.Add((pixels,bytes));_idleBytes+=bytes;return;}catch(OutOfMemoryException){}
                }
                _ownedBytes-=bytes;
            }
            NativeMemory.AlignedFree((void*)pixels);
        }
        internal static void VerifyPool()
        {
            nint p=Rent(4096);if(p==0)throw new OutOfMemoryException();
            new Span<byte>((void*)p,4096).Fill(0xA5);Return(p,4096);
            nint q=Rent(4096);if(q==0)throw new OutOfMemoryException();
            try
            {
                if(q!=p)throw new InvalidDataException("Color pool reuse");
                foreach(byte value in new ReadOnlySpan<byte>((void*)q,4096))if(value!=0)throw new InvalidDataException("Color pool wipe");
            }
            finally{Return(q,4096);}
        }
        internal static OwnedColorSnapshot? TryCopy(FfmpegRuntime runtime,FramePrefix* source)
        {
            // av_image_* handles plane geometry, subsampling and negative stride;
            // only software formats already admitted by LumaFormat reach here.
            var getSize=(delegate* unmanaged[Cdecl]<int,int,int,int,int>)Export(runtime.Util,"av_image_get_buffer_size");
            var fillLines=(delegate* unmanaged[Cdecl]<int*,int,int,int>)Export(runtime.Util,"av_image_fill_linesizes");
            int* minLines=stackalloc int[4]{0,0,0,0};
            if(fillLines(minLines,source->Format,source->Width)<0)return null;
            nint* planes=&source->Data0;
            for(int i=0;i<4;i++)
                if(minLines[i]>0&&(planes[i]==0||Math.Abs((long)source->Linesize[i])<minLines[i]))return null;
            int size=getSize(source->Format,source->Width,source->Height,64);
            if(size<=0||size>FrameLimit)return null;
            int allocation=checked((size+127)&~63);
            nint pixels=Rent(allocation);if(pixels==0)return null;
            try
            {
                // The allocator or previous return already cleared padding.
                var copy=(delegate* unmanaged[Cdecl]<byte*,int,nint*,int*,int,int,int,int,int>)Export(runtime.Util,"av_image_copy_to_buffer");
                if(copy((byte*)pixels,size,&source->Data0,source->Linesize,source->Format,source->Width,source->Height,64)!=size)return null;
                var result=new OwnedColorSnapshot(pixels,size,allocation,source);pixels=0;return result;
            }
            finally
            {
                if(pixels!=0)Return(pixels,allocation);
            }
        }
        internal SKBitmap RenderFull(int workers=1,OwnedScalerPool? pool=null)=>Render(_width,_height,workers,pool);
        internal SKBitmap RenderPreview(int width,int height,int workers,OwnedScalerPool? pool=null)
        {
            try{return Render(width,height,workers,pool);}
            catch(NetworkCameraException) when(width!=_width||height!=_height){return RenderFull(workers,pool);}
        }
        private SKBitmap Render(int width,int height,int workers,OwnedScalerPool? pool)
        {
            // Snapshot lease protects its bytes. Workspaces hold no frame or
            // bitmap references when idle. The dynamic swscale API caches its
            // graph across matching frames and reconfigures on a format change.
            nint pixels=_pixels;if(pixels==0)throw new ObjectDisposedException(nameof(OwnedColorSnapshot));
            using var runtime=FfmpegRuntime.OpenInstalled();
            var key=new ScalerKey(_width,_height,_format,_range,_primaries,_transfer,_space,_chroma,width,height,Math.Max(1,workers));
            var workspace=pool?.Rent(runtime,key)??new ScalerWorkspace(runtime,key);
            SKBitmap? bitmap=null;bool success=false;
            try
            {
                var src=(FramePrefix*)workspace.Source;var dst=(FramePrefix*)workspace.Destination;
                src->Width=_width;src->Height=_height;src->Format=_format;src->ExtendedData=workspace.Source;
                src->ColorRange=_range;src->ColorPrimaries=_primaries;src->ColorTransfer=_transfer;src->ColorSpace=_space;src->ChromaLocation=_chroma;
                if(workspace.Fill(&src->Data0,src->Linesize,(byte*)pixels,_format,_width,_height,64)!=_size)throw Fail("owned color layout");
                src->Buffer0=workspace.Wrap((byte*)pixels,(nuint)_allocation,&BorrowedPixels,0,1);
                if(src->Buffer0==0)throw Fail("owned color reference");
                bitmap=VideoBitmapBuffer.Create(width,height);
                dst->Width=width;dst->Height=height;dst->Format=workspace.Bgra;
                dst->Data0=bitmap.GetPixels();dst->Linesize[0]=bitmap.RowBytes;dst->ExtendedData=workspace.Destination;
                dst->Buffer0=workspace.Wrap((byte*)dst->Data0,checked((nuint)((long)bitmap.RowBytes*height+64)),&BorrowedPixels,0,0);
                if(dst->Buffer0==0)throw Fail("owned output reference");
                int rc=workspace.Scale(workspace.Context,workspace.Destination,workspace.Source);if(rc<0)throw Fail("owned color conversion",rc);
                if(dst->Data0!=bitmap.GetPixels()||dst->Width!=width||dst->Height!=height||dst->Linesize[0]!=bitmap.RowBytes)throw Fail("owned output layout");
                success=true;return bitmap;
            }
            finally
            {
                try
                {
                    // Unref before making the workspace reusable, and before
                    // either Skia or the snapshot can reclaim its backing storage.
                    workspace.ClearFrames();
                    if(pool is null)workspace.Dispose();else pool.Return(workspace,success);
                }
                finally
                {
                    if(!success&&bitmap is not null)ScannerPixels.ClearAndDispose(bitmap);
                    GC.KeepAlive(bitmap);GC.KeepAlive(this);
                }
            }
        }
        public void Dispose()
        {
            nint pixels=Interlocked.Exchange(ref _pixels,0);if(pixels==0)return;
            try{Return(pixels,_allocation);}
            finally{GC.SuppressFinalize(this);}
        }
        ~OwnedColorSnapshot(){Dispose();}
    }
}
