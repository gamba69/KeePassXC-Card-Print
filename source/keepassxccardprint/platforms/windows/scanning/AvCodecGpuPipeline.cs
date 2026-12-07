using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;

namespace KeePassXCCardPrint.Services;

// Shared libavcodec GPU pipeline. The live consumer owns one pending and one
// in-flight surface; only CPU-backed AVFrames can reach scanner leases.
// The decoder owner and the readback worker use FFmpeg's device locking.
internal sealed unsafe partial class AvCodecVideoDecoder
{
    // Pinned public AVBufferRef and AVHWFramesContext prefixes, Windows x64.
    [StructLayout(LayoutKind.Explicit)]
    private struct GpuBufferRef
    {
        [FieldOffset(8)] public nint Data;
    }
    [StructLayout(LayoutKind.Explicit)]
    private struct GpuFramesContext
    {
        [FieldOffset(16)] public nint DeviceContext;
        [FieldOffset(60)] public int Format;
        [FieldOffset(64)] public int SoftwareFormat;
        [FieldOffset(68)] public int Width;
        [FieldOffset(72)] public int Height;
    }
    private readonly record struct GpuBufferKey(int Format,int Width,int Height,int VisibleWidth,int VisibleHeight);
    private const int GpuReadbackSlots=3;
    private const long GpuReadbackMaxPixels=16_000_000;
    private nint[]? _gpuReadbackPool;
    private GpuBufferKey _gpuBufferKey;
    private delegate* unmanaged[Cdecl]<nint,int> _gpuWritable;
    private delegate* unmanaged[Cdecl]<nint,nint,int> _gpuFrameRef;
    private delegate* unmanaged[Cdecl]<nint,void> _gpuFlush;
    private int _gpuNv12=-1,_gpuP010=-1,_gpuYuv420=-1,_gpuYuv42010=-1,_gpuInFlight;
    private long _gpuDeviceCreates,_gpuDeviceTicks,_gpuOpenTicks,_gpuFlushes,_gpuFlushTicks;
    private long _gpuInputs,_gpuSurfaces,_gpuDecodeTicks,_gpuDrainDropped;
    private long _gpuReadbacks,_gpuReadbackTicks,_gpuQueueMs,_gpuPrepared,_gpuPrepareTicks;
    private long _gpuPoolHits,_gpuPoolAllocations,_gpuPoolMisses,_gpuRenderTicks,_gpuRendered;
    private void InitializeGpuPipeline()
    {
        _gpuWritable=(delegate* unmanaged[Cdecl]<nint,int>)Export(_util,"av_frame_is_writable");
        _gpuFrameRef=(delegate* unmanaged[Cdecl]<nint,nint,int>)Export(_util,"av_frame_ref");
        _gpuFlush=(delegate* unmanaged[Cdecl]<nint,void>)Export(_codec,"avcodec_flush_buffers");
        var pixelFormat=(delegate* unmanaged[Cdecl]<byte*,int>)Export(_util,"av_get_pix_fmt");
        fixed(byte* name="nv12\0"u8)_gpuNv12=pixelFormat(name);
        fixed(byte* name="p010le\0"u8)_gpuP010=pixelFormat(name);
        fixed(byte* name="yuv420p\0"u8)_gpuYuv420=pixelFormat(name);
        fixed(byte* name="yuv420p10le\0"u8)_gpuYuv42010=pixelFormat(name);
        _gpuReadbackPool=new nint[GpuReadbackSlots];
        if(_hardwareInterface is {SupportsStaging:true})InitializeStaging();
        else _readbackMode="ffmpeg";
    }
    private static GpuBufferKey ReadbackKey(FramePrefix* src)
    {
        if(src->HardwareFrames==0)throw Fail("missing hardware frames context");
        var reference=(GpuBufferRef*)src->HardwareFrames;
        if(reference->Data==0)throw Fail("missing hardware frames data");
        var ctx=(GpuFramesContext*)reference->Data;
        if(ctx->Format!=src->Format||ctx->SoftwareFormat<0||ctx->Width<src->Width||ctx->Height<src->Height||
            ctx->Width<=0||ctx->Height<=0||(long)ctx->Width*ctx->Height>40_000_000)
            throw Fail("hardware frames context layout");
        return new(ctx->SoftwareFormat,ctx->Width,ctx->Height,src->Width,src->Height);
    }
    // Only layouts with known plane geometry enter the new pool. The first
    // allocation is still made by FFmpeg, not by managed/native vendor code.
    private static bool PoolGeometry(GpuBufferKey key,int nv12,int p010,int yuv420,int yuv42010,bool qsv)
    {
        if(key.Format<0||key.Width<=0||key.Height<=0||key.VisibleWidth<=0||key.VisibleHeight<=0||
            key.VisibleWidth>key.Width||key.VisibleHeight>key.Height||(long)key.Width*key.Height>GpuReadbackMaxPixels||
            (key.Width&1)!=0||(key.Height&1)!=0)return false;
        bool semiplanar=key.Format==nv12||key.Format==p010;
        // QSV requires padded surfaces. Avoid its realignment/child transfer
        // path for a reused buffer whose geometry is not known to be suitable.
        return qsv?semiplanar&&(key.Width&15)==0&&(key.Height&31)==0:
            semiplanar||key.Format==yuv420||key.Format==yuv42010;
    }
    private static bool PoolLayout(FramePrefix* frame,GpuBufferKey key,int nv12,int p010,int yuv42010,bool qsv)
    {
        if(frame->Format!=key.Format||frame->HardwareFrames!=0||frame->Buffer0==0||frame->Data0==0||frame->Data1==0)return false;
        bool semiplanar=key.Format==nv12||key.Format==p010;
        int bytes=key.Format==p010||key.Format==yuv42010?2:1;
        int luma=key.Width*bytes,chroma=semiplanar?luma:luma/2;
        if(frame->Linesize[0]<luma||frame->Linesize[1]<chroma||
            !semiplanar&&(frame->Data2==0||frame->Linesize[2]<chroma))return false;
        return !qsv||frame->Linesize[0]==frame->Linesize[1]&&(frame->Linesize[0]&15)==0;
    }
    private void TransferGpuPixels(nint destination,nint source,MappedTexture* mapped,GpuBufferKey key,int codedHeight)
    {
        if(SerializeNative)
        {
            if(mapped!=null)throw Fail("non-D3D11 staging is not supported");
            // Both fresh and pooled downloads must use the same native gate as
            // send/receive. No CPU preview or QR work takes this lock.
            lock(_qsvNativeGate)_hardware!.TransferPixels(destination,source);
        }
        else if(mapped==null)_hardware!.TransferPixels(destination,source);
        else TransferStagedPixels(destination,key,mapped,codedHeight);
    }
    private void FreeGpuReadbackPool()
    {
        if(_gpuReadbackPool is not { } pool)return;
        for(int i=0;i<pool.Length;i++){FreePicture(pool[i]);pool[i]=0;}
        _gpuBufferKey=default;
    }
    // One caller at a time: either the synchronous probe or the live worker.
    // Pool slots hold pixels only, never metadata or GPU references. A slot
    // cannot be overwritten while an original-image lease still references it.
    private readonly LiveVideoSetup.Session? _metricSession=LiveVideoSetup.Current.Value;
    private readonly long? _metricRevision=LiveVideoSetup.Current.Value?.CurrentRevision();
    private void DownloadGpuPicture(nint destination,nint source,MappedTexture* mapped=null,int codedHeight=0,long? metricToken=null)
    {
        var hw=_hardware!;var src=(FramePrefix*)source;
        long start=Stopwatch.GetTimestamp();
        var key=ReadbackKey(src);
        var pool=_gpuReadbackPool!;
        if(key!=_gpuBufferKey){FreeGpuReadbackPool();_gpuBufferKey=key;}
        nint slot=0;int slotIndex=-1;
        bool pooled=SerializeNative&&_readbackMode=="pooled";
        if(pooled&&!PoolGeometry(key,_gpuNv12,_gpuP010,_gpuYuv420,_gpuYuv42010,IsQsv))
            throw Fail("pooled readback unsupported surface geometry");
        // Preserve both existing D3D11 paths exactly. For other APIs the
        // ordinary FFmpeg mode remains unpooled; only the new candidate reuses.
        if(pooled||(!SerializeNative&&(key.Format==_gpuNv12||key.Format==_gpuP010)&&(long)key.Width*key.Height<=GpuReadbackMaxPixels))
        {
            for(int i=0;i<pool.Length;i++)
                if(pool[i]!=0&&_gpuWritable(pool[i])>0){slot=pool[i];slotIndex=i;break;}
            if(slot==0)
                for(int i=0;i<pool.Length;i++)if(pool[i]==0)
                {
                    slot=_allocFrame();if(slot==0)throw Fail("readback pool allocation");
                    pool[i]=slot;slotIndex=i;break;
                }
        }
        if(slot!=0)
        {
            var frame=(FramePrefix*)slot;bool reuse=frame->Buffer0!=0;
            try
            {
                // FFmpeg allocates using coded surface dimensions, then restores
                // visible dimensions. The reusable allocation has that same size.
                if(reuse)
                {
                    if(pooled&&!PoolLayout(frame,key,_gpuNv12,_gpuP010,_gpuYuv42010,IsQsv))throw Fail("pooled readback buffer layout");
                    frame->Width=key.Width;frame->Height=key.Height;
                }
                TransferGpuPixels(slot,source,mapped,key,codedHeight);
                frame->Width=key.VisibleWidth;frame->Height=key.VisibleHeight;
                if(frame->Format!=key.Format||frame->Buffer0==0||frame->Data0==0)throw Fail("readback pool format");
                if(pooled&&!PoolLayout(frame,key,_gpuNv12,_gpuP010,_gpuYuv42010,IsQsv))throw Fail("pooled readback buffer layout");
                int rc=_gpuFrameRef(destination,slot);if(rc<0)throw Fail("readback reference",rc);
                if(reuse)Interlocked.Increment(ref _gpuPoolHits);else Interlocked.Increment(ref _gpuPoolAllocations);
            }
            catch{FreePicture(slot);pool[slotIndex]=0;throw;}
        }
        else
        {
            // Bounded pool, not an unbounded wait on UI/QR leases. The existing
            // original-frame byte limit bounds any retained transient allocation.
            // A busy slot is never overwritten; a transient download is part
            // of the pooled policy, not a hidden change of decoder configuration.
            Interlocked.Increment(ref _gpuPoolMisses);
            TransferGpuPixels(destination,source,mapped,key,codedHeight);
        }
        hw.CopyProperties(destination,source);
        var cpu=(FramePrefix*)destination;
        if(cpu->Width!=src->Width||cpu->Height!=src->Height||cpu->Data0==0||cpu->Format!=key.Format||cpu->HardwareFrames!=0)
            throw Fail("GPU readback layout");
        long elapsedTicks=Stopwatch.GetTimestamp()-start;
        Interlocked.Add(ref _gpuReadbackTicks,elapsedTicks);
        _metricSession?.RecordReadback(metricToken,elapsedTicks*1000d/Stopwatch.Frequency);
        Interlocked.Increment(ref _gpuReadbacks);
    }
    // Only called by the decode owner on a verified random-access epoch change.
    // A failed readback/decoder is not reused; ordinary fallback remains intact.
    internal bool TryRecoverGpuAtRandomAccess()
    {
        if(_hardware is null||_context==0||_openedCodec is null||_decoderDisposed)return false;
        long start=Stopwatch.GetTimestamp();
        StopColor(); // joins worker and discards unpublished old-epoch pictures
        lock(_colorGate)
        {
            if(_colorFailure is not null)return false;
            _colorWorker=null;_colorStopping=false;
        }
        _unrefPacket(_packet);_unrefFrame(_frame);_unrefFrame(_selected);
        _gpuFlush(_context); // retain AVCodecContext.hw_device_ctx
        _lastReadbackOffer=0;
        Array.Clear(_packetSizes);_packetSizeIndex=0;_presentationSource=new();OutputTime=null;OutputBytes=0;OutputMetricToken=null;LastPictures=0;
        _gpuFlushes++;_gpuFlushTicks+=Stopwatch.GetTimestamp()-start;
        return true;
    }
    private static double GpuMilliseconds(long ticks)=>ticks*1000d/Stopwatch.Frequency;
    // Cumulative counts and elapsed call times, not GPU-engine execution time.
    // Readback includes driver locking and synchronization; decode may wait on
    // that same mutex. The two wall-time totals may overlap.
    private string GpuReport()
    {
        if(_hardware is null)return "";
        long reads=Interlocked.Read(ref _gpuReadbacks),prepared=Interlocked.Read(ref _gpuPrepared);
        return FormattableString.Invariant($" · GPU {_hardwareInterface!.Label} adapter {_adapter} / device creates {_gpuDeviceCreates} / device {GpuMilliseconds(_gpuDeviceTicks):F1} ms / open {GpuMilliseconds(_gpuOpenTicks):F1} ms / inputs {_gpuInputs} / surfaces {_gpuSurfaces} / decode calls {GpuMilliseconds(_gpuDecodeTicks):F1} ms / decode per AU {GpuMilliseconds(_gpuDecodeTicks)/Math.Max(1,_gpuInputs):F2} ms / readbacks {reads} / readback {GpuMilliseconds(Interlocked.Read(ref _gpuReadbackTicks)):F1} ms / readback per frame {GpuMilliseconds(Interlocked.Read(ref _gpuReadbackTicks))/Math.Max(1,reads):F2} ms / prepare {prepared} / prepare per frame {GpuMilliseconds(Interlocked.Read(ref _gpuPrepareTicks))/Math.Max(1,prepared):F2} ms / render {Interlocked.Read(ref _gpuRendered)} / render per frame {GpuMilliseconds(Interlocked.Read(ref _gpuRenderTicks))/Math.Max(1,Interlocked.Read(ref _gpuRendered)):F2} ms / readback queue wait {Interlocked.Read(ref _gpuQueueMs)/(double)Math.Max(1,reads):F1} ms / pending {(_pendingColor!=0?1:0)} / in flight {Volatile.Read(ref _gpuInFlight)} / drain dropped {_gpuDrainDropped} / pool reused {Interlocked.Read(ref _gpuPoolHits)} / pool allocated {Interlocked.Read(ref _gpuPoolAllocations)} / pool transient {Interlocked.Read(ref _gpuPoolMisses)} / flushes {_gpuFlushes} / flush {GpuMilliseconds(_gpuFlushTicks):F1} ms")+StagingReport();
    }
    internal static void VerifyGpuPipeline()
    {
        if(IntPtr.Size!=8)return;
        if(Marshal.OffsetOf<GpuBufferRef>(nameof(GpuBufferRef.Data)).ToInt32()!=8||
           Marshal.OffsetOf<GpuFramesContext>(nameof(GpuFramesContext.SoftwareFormat)).ToInt32()!=64||
           Marshal.OffsetOf<FramePrefix>(nameof(FramePrefix.HardwareFrames)).ToInt32()!=328)
            throw new InvalidDataException("GPU readback public ABI");
        GpuFramesContext ctx=default;ctx.Format=71;ctx.SoftwareFormat=23;ctx.Width=1920;ctx.Height=1088;
        GpuBufferRef reference=default;reference.Data=(nint)(&ctx);
        FramePrefix frame=default;frame.Format=71;frame.Width=1920;frame.Height=1080;frame.HardwareFrames=(nint)(&reference);
        var key=ReadbackKey(&frame);
        if(key!=new GpuBufferKey(23,1920,1088,1920,1080)||GpuReadbackSlots!=3)throw new InvalidDataException("GPU readback geometry");
        if(!PoolGeometry(key,23,159,0,62,true)||!PoolGeometry(key with {Format=0},23,159,0,62,false)||
            PoolGeometry(key with {Format=0},23,159,0,62,true)||PoolGeometry(key with {Height=1080},23,159,0,62,true)||
            PoolGeometry(key with {Width=1919},23,159,0,62,false)||PoolGeometry(key with {Width=8192,Height=8192},23,159,0,62,false)||
            PoolGeometry(key with {Format=-1},23,159,0,62,false))throw new InvalidDataException("Pooled readback surface admission");
        FramePrefix cpu=default;cpu.Format=23;cpu.Buffer0=1;cpu.Data0=1;cpu.Data1=2;cpu.Linesize[0]=cpu.Linesize[1]=1920;
        if(!PoolLayout(&cpu,key,23,159,62,true))throw new InvalidDataException("Pooled NV12 layout");
        cpu.Linesize[1]=1919;
        if(PoolLayout(&cpu,key,23,159,62,true))throw new InvalidDataException("Pooled short pitch accepted");
        cpu.Linesize[1]=1920;cpu.HardwareFrames=1;
        if(PoolLayout(&cpu,key,23,159,62,false))throw new InvalidDataException("GPU-backed pooled destination accepted");
        cpu.HardwareFrames=0;cpu.Format=0;cpu.Linesize[1]=cpu.Linesize[2]=960;
        if(PoolLayout(&cpu,key with {Format=0},23,159,62,false))throw new InvalidDataException("Pooled missing chroma plane accepted");
        cpu.Data2=3;
        if(!PoolLayout(&cpu,key with {Format=0},23,159,62,false))throw new InvalidDataException("Pooled planar layout");
        frame.Height=1100;
        try{ReadbackKey(&frame);}catch(NetworkCameraException){return;}
        throw new InvalidDataException("GPU readback accepted invalid geometry");
    }
}
