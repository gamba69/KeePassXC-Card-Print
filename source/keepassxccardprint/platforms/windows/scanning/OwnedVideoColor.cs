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
            DeferredVideoPicture.Attach(carrier,fullColor=>fullColor?snapshot.RenderFull(colorWorkers):
                snapshot.RenderPreview(size.Item1,size.Item2,colorWorkers),snapshot.Dispose);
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
        // Deliberately overwrite the source after copying: the reconstructed
        // full image must not depend on the decoder, input frame or source memory.
        var fmt=(delegate* unmanaged[Cdecl]<byte*,int>)Export(runtime.Util,"av_get_pix_fmt");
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
                var preview=snapshot.RenderPreview(2,2,1);
                try{if(preview.Width!=2||preview.Height!=2)throw new InvalidDataException("Owned preview dimensions");}
                finally{ScannerPixels.ClearAndDispose(preview);}
                var result=snapshot.RenderFull();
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
        internal SKBitmap RenderFull(int workers=1)=>Render(_width,_height,workers);
        internal SKBitmap RenderPreview(int width,int height,int workers)
        {
            try{return Render(width,height,workers);}
            catch(NetworkCameraException) when(width!=_width||height!=_height){return RenderFull(workers);}
        }
        private SKBitmap Render(int width,int height,int workers)
        {
            // DeferredVideoPicture serializes rendering/release of THIS snapshot.
            // This worker has its own software-only AVFrames and scaler; all
            // temporary references die before returning, independent of camera stop.
            nint pixels=_pixels;if(pixels==0)throw new ObjectDisposedException(nameof(OwnedColorSnapshot));
            using var runtime=FfmpegRuntime.OpenInstalled();
            nint u=runtime.Util,s=runtime.Scale;
            var allocate=(delegate* unmanaged[Cdecl]<nint>)Export(u,"av_frame_alloc");
            var free=(delegate* unmanaged[Cdecl]<nint*,void>)Export(u,"av_frame_free");
            var fill=(delegate* unmanaged[Cdecl]<nint*,int*,byte*,int,int,int,int,int>)Export(u,"av_image_fill_arrays");
            var wrap=(delegate* unmanaged[Cdecl]<byte*,nuint,delegate* unmanaged[Cdecl]<nint,byte*,void>,nint,int,nint>)Export(u,"av_buffer_create");
            var format=(delegate* unmanaged[Cdecl]<byte*,int>)Export(u,"av_get_pix_fmt");
            var scaler=(delegate* unmanaged[Cdecl]<nint>)Export(s,"sws_alloc_context");
            var scale=(delegate* unmanaged[Cdecl]<nint,nint,nint,int>)Export(s,"sws_scale_frame");
            var freeScaler=(delegate* unmanaged[Cdecl]<nint,void>)Export(s,"sws_freeContext");
            nint source=0,destination=0,context=0;SKBitmap? bitmap=null;bool success=false;
            try
            {
                source=allocate();destination=allocate();context=scaler();
                if(source==0||destination==0||context==0)throw Fail("owned color allocation");
                var option=(delegate* unmanaged[Cdecl]<nint,byte*,long,int,int>)Export(u,"av_opt_set_int");
                fixed(byte* key="threads\0"u8)if(option(context,key,Math.Max(1,workers),0)<0)throw Fail("owned color threads");
                var src=(FramePrefix*)source;var dst=(FramePrefix*)destination;
                src->Width=_width;src->Height=_height;src->Format=_format;src->ExtendedData=source;
                src->ColorRange=_range;src->ColorPrimaries=_primaries;src->ColorTransfer=_transfer;src->ColorSpace=_space;src->ChromaLocation=_chroma;
                if(fill(&src->Data0,src->Linesize,(byte*)pixels,_format,_width,_height,64)!=_size)throw Fail("owned color layout");
                // A single read-only buffer covers all planes. No FFmpeg allocator
                // owns the snapshot; the no-op release callback cannot free it.
                src->Buffer0=wrap((byte*)pixels,(nuint)_allocation,&BorrowedPixels,0,1);
                if(src->Buffer0==0)throw Fail("owned color reference");
                bitmap=VideoBitmapBuffer.Create(width,height);
                dst->Width=width;dst->Height=height;fixed(byte* name="bgra\0"u8)dst->Format=format(name);
                dst->Data0=bitmap.GetPixels();dst->Linesize[0]=bitmap.RowBytes;dst->ExtendedData=destination;
                dst->Buffer0=wrap((byte*)dst->Data0,checked((nuint)((long)bitmap.RowBytes*height+64)),&BorrowedPixels,0,0);
                if(dst->Buffer0==0||dst->Format<0)throw Fail("owned output reference");
                int rc=scale(context,destination,source);if(rc<0)throw Fail("owned color conversion",rc);
                if(dst->Data0!=bitmap.GetPixels()||dst->Width!=width||dst->Height!=height||dst->Linesize[0]!=bitmap.RowBytes)throw Fail("owned output layout");
                success=true;return bitmap;
            }
            finally
            {
                try{if(context!=0)freeScaler(context);}
                finally
                {
                    if(destination!=0)free(&destination);if(source!=0)free(&source);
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
