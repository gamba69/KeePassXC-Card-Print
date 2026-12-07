using System.Diagnostics;
using System.Runtime.InteropServices;

namespace KeePassXCCardPrint.Services;

// Pinned FFmpeg public device prefixes and the Windows SDK D3D11 COM ABI.
// The color worker owns the staging ring; it never waits for the GPU while
// holding FFmpeg's device lock. Only CPU-owned AVFrames leave this worker.
internal sealed unsafe partial class AvCodecVideoDecoder
{
    [StructLayout(LayoutKind.Explicit)]
    private struct D3D11DeviceContextPrefix
    {
        [FieldOffset(16)] public nint HardwareContext;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11DeviceFields
    {
        public nint Device,Context,VideoDevice,VideoContext;
        public nint Lock,Unlock,LockContext;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct TextureDescription
    {
        public uint Width,Height,MipLevels,ArraySize,Format,SampleCount,SampleQuality,Usage,BindFlags,CpuAccessFlags,MiscFlags;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MappedTexture { public nint Data;public uint RowPitch,DepthPitch; }
    private sealed class StagingSlot
    {
        internal nint Texture,Device,Source;
        internal GpuBufferKey Key;
        internal long At,Submitted,Sequence;
        internal int Bytes;
        internal long? MetricToken;
        internal bool Flushed;
    }
    private const int StagingCapacity=3;
    private const int StillDrawing=unchecked((int)0x887A000A);
    private const int StagingTimeoutMs=1500;
    private StagingSlot[]? _staging;
    private bool _stagingDisabled;
    private string _readbackMode="staging";
    private int _readbackFps;
    private long _lastReadbackOffer,_stagingSequence,_stageSubmitted,_stageReady,_stageBusy,_stageStale,_stageFallbacks,_stageFlushes,_stageLatencyTicks,_stageMapTicks,_stageCopyTicks,_stageSubmitTicks,_stageLimited;
    private int _stageDepth;
    private delegate* unmanaged[Cdecl]<nint,int,int> _gpuGetBuffer;

    private void InitializeStaging()
    {
        _gpuGetBuffer=(delegate* unmanaged[Cdecl]<nint,int,int>)Export(_util,"av_frame_get_buffer");
        // Optional controlled diagnostic overrides; default requires no setup.
        // Only live GPU output is affected; ordinary probes remain synchronous.
        string? mode=Environment.GetEnvironmentVariable("KPC_D3D11_READBACK");
        if(mode is "ffmpeg" or "off")_readbackMode=mode;
        if(int.TryParse(Environment.GetEnvironmentVariable("KPC_D3D11_READBACK_FPS"),out int fps)&&fps is >=1 and <=120)_readbackFps=fps;
    }
    private bool OfferGpuColor()
    {
        if(_readbackMode=="off"){_stageLimited++;return false;}
        long now=Stopwatch.GetTimestamp();
        if(_readbackFps>0&&_lastReadbackOffer!=0&&Stopwatch.GetElapsedTime(_lastReadbackOffer,now).TotalSeconds<1d/_readbackFps)
        {_stageLimited++;return false;}
        _lastReadbackOffer=now;return true;
    }
    private static nint ComMethod(nint instance,int index)=>((nint*)(*(nint*)instance))[index];
    private static void ReleaseTexture(nint texture)
    {
        if(texture!=0)((delegate* unmanaged[Stdcall]<nint,uint>)ComMethod(texture,2))(texture);
    }
    private static D3D11DeviceFields* ReadbackDevice(nint source)
    {
        var frame=(FramePrefix*)source;
        if(frame->HardwareFrames==0)return null;
        var reference=(GpuBufferRef*)frame->HardwareFrames;
        if(reference->Data==0)return null;
        var frames=(GpuFramesContext*)reference->Data;
        if(frames->DeviceContext==0)return null;
        var context=(D3D11DeviceContextPrefix*)frames->DeviceContext;
        var device=(D3D11DeviceFields*)context->HardwareContext;
        return device!=null&&device->Device!=0&&device->Context!=0&&device->Lock!=0&&device->Unlock!=0?device:null;
    }
    private static bool UnsupportedStaging(int hr)=>hr==unchecked((int)0x80070057)||hr==unchecked((int)0x80004001)||hr==unchecked((int)0x887A0004);
    private bool SubmitStaging(StagingSlot slot,nint source,long at,int bytes,long? metricToken)
    {
        var key=ReadbackKey((FramePrefix*)source);var dev=ReadbackDevice(source);
        var src=(FramePrefix*)source;
        uint expected=key.Format==_gpuNv12?103u:key.Format==_gpuP010?104u:0u; // DXGI_FORMAT_NV12/P010
        if(expected==0||dev==null||(long)key.Width*key.Height>GpuReadbackMaxPixels||(key.Width&1)!=0||(key.Height&1)!=0)return false;
        long start=Stopwatch.GetTimestamp();
        TextureDescription desc=default;
        // ID3D11Texture2D::GetDesc is immutable, and the AVFrame retains the texture.
        ((delegate* unmanaged[Stdcall]<nint,TextureDescription*,void>)ComMethod(src->Data0,10))(src->Data0,&desc);
        if(desc.Format!=expected||desc.Width!=(uint)key.Width||desc.Height!=(uint)key.Height||desc.MipLevels!=1||desc.SampleCount!=1||
           (long)src->Data1<0||(ulong)src->Data1>=desc.ArraySize)return false;
        if(slot.Texture!=0&&(slot.Device!=dev->Device||slot.Key!=key)){ReleaseTexture(slot.Texture);slot.Texture=0;}
        if(slot.Texture==0)
        {
            desc.ArraySize=1;desc.Usage=3;desc.BindFlags=0;desc.CpuAccessFlags=0x20000;desc.MiscFlags=0; // STAGING / CPU_ACCESS_READ
            nint texture=0;
            int hr=((delegate* unmanaged[Stdcall]<nint,TextureDescription*,nint,nint*,int>)ComMethod(dev->Device,5))(dev->Device,&desc,0,&texture);
            if(hr<0||texture==0)
            {
                ReleaseTexture(texture);
                if(UnsupportedStaging(hr))return false;
                throw Fail("staging allocation",hr);
            }
            slot.Texture=texture;slot.Device=dev->Device;slot.Key=key;
        }
        ((delegate* unmanaged[Cdecl]<nint,void>)dev->Lock)(dev->LockContext);
        try
        {
            // Copy entire subresource: planar NV12/P010 alignment and the actual
            // coded surface geometry are preserved. GPU execution is asynchronous.
            ((delegate* unmanaged[Stdcall]<nint,nint,uint,uint,uint,uint,nint,uint,nint,void>)ComMethod(dev->Context,46))
                (dev->Context,slot.Texture,0,0,0,0,src->Data0,(uint)src->Data1,0);
        }
        finally{((delegate* unmanaged[Cdecl]<nint,void>)dev->Unlock)(dev->LockContext);}
        slot.Source=source;slot.At=at;slot.Bytes=bytes;slot.MetricToken=metricToken;slot.Submitted=Stopwatch.GetTimestamp();slot.Sequence=++_stagingSequence;slot.Flushed=false;
        Interlocked.Increment(ref _stageSubmitted);Interlocked.Increment(ref _stageDepth);
        Interlocked.Add(ref _stageSubmitTicks,Stopwatch.GetTimestamp()-start);
        return true;
    }
    private int TryMapStaging(StagingSlot slot,out MappedTexture mapped)
    {
        var dev=ReadbackDevice(slot.Source);if(dev==null)throw Fail("staging device unavailable");
        MappedTexture result=default;int hr;
        long start=Stopwatch.GetTimestamp();
        ((delegate* unmanaged[Cdecl]<nint,void>)dev->Lock)(dev->LockContext);
        try
        {
            // D3D11_MAP_READ / D3D11_MAP_FLAG_DO_NOT_WAIT. Never block on Map.
            hr=((delegate* unmanaged[Stdcall]<nint,nint,uint,int,uint,MappedTexture*,int>)ComMethod(dev->Context,14))
                (dev->Context,slot.Texture,0,1,0x100000,&result);
        }
        finally{((delegate* unmanaged[Cdecl]<nint,void>)dev->Unlock)(dev->LockContext);}
        Interlocked.Add(ref _stageMapTicks,Stopwatch.GetTimestamp()-start);
        mapped=result;return hr;
    }
    private static void UnmapStaging(StagingSlot slot)
    {
        var dev=ReadbackDevice(slot.Source);if(dev==null)throw Fail("staging device unavailable");
        ((delegate* unmanaged[Cdecl]<nint,void>)dev->Lock)(dev->LockContext);
        try{((delegate* unmanaged[Stdcall]<nint,nint,uint,void>)ComMethod(dev->Context,15))(dev->Context,slot.Texture,0);}
        finally{((delegate* unmanaged[Cdecl]<nint,void>)dev->Unlock)(dev->LockContext);}
    }
    private void FlushStaging(StagingSlot slot)
    {
        var dev=ReadbackDevice(slot.Source);if(dev==null)throw Fail("staging device unavailable");
        ((delegate* unmanaged[Cdecl]<nint,void>)dev->Lock)(dev->LockContext);
        try{((delegate* unmanaged[Stdcall]<nint,void>)ComMethod(dev->Context,111))(dev->Context);}
        finally{((delegate* unmanaged[Cdecl]<nint,void>)dev->Unlock)(dev->LockContext);}
        slot.Flushed=true;Interlocked.Increment(ref _stageFlushes);
    }
    private void DropStagingPicture()
    {
        lock(_colorGate){_colorDropped++;_colorPendingDropped++;}
        Interlocked.Increment(ref _stageStale);
    }
    private nint DetachStaging(StagingSlot slot)
    {
        nint source=slot.Source;slot.Source=0;Interlocked.Decrement(ref _stageDepth);return source;
    }
    private void ReleaseStaging()
    {
        if(_staging is not { } slots)return;
        foreach(var slot in slots)
        {
            // Submitted copies precede later decoder writes on the same immediate
            // context. D3D11 retains submitted resources until commands retire.
            ReleaseTexture(slot.Texture);slot.Texture=0;
            if(slot.Source!=0){FreePicture(DetachStaging(slot));DropStagingPicture();}
        }
        _staging=null;
    }
    private void DisableStaging()
    {
        _stagingDisabled=true;Interlocked.Increment(ref _stageFallbacks);ReleaseStaging();
    }
    // Called only by the existing color worker. Drain the oldest completed copy,
    // then fill free slots with the newest available decoded surface. At most
    // three staging copies plus one latest pending AVFrame are retained.
    private bool NextGpuColor(nint downloaded,out nint frame,out long at,out int bytes,out bool direct,out long? metricToken)
    {
        frame=0;at=0;bytes=0;direct=false;metricToken=null;
        while(true)
        {
            lock(_colorGate){if(_colorStopping)return false;}
            if(_readbackMode!="staging"||_stagingDisabled)
            {
                lock(_colorGate)
                {
                    while(!_colorStopping&&_pendingColor==0)Monitor.Wait(_colorGate);
                    if(_colorStopping)return false;
                    frame=_pendingColor;at=_pendingAt;bytes=_pendingBytes;metricToken=_pendingMetricToken;_pendingColor=0;return true;
                }
            }
            _staging??=[new(),new(),new()];
            StagingSlot? oldest=null,free=null;
            foreach(var slot in _staging)
            {
                if(slot.Source==0)free??=slot;
                else if(oldest is null||slot.Sequence<oldest.Sequence)oldest=slot;
            }
            if(oldest is not null)
            {
                int hr=TryMapStaging(oldest,out var map);
                if(hr>=0)
                {
                    bool fresh=Environment.TickCount64-oldest.At<=PictureFreshMs;
                    try
                    {
                        if(fresh)
                        {
                            long copy=Stopwatch.GetTimestamp();
                            DownloadGpuPicture(downloaded,oldest.Source,&map,oldest.Key.Height,oldest.MetricToken);
                            Interlocked.Add(ref _stageCopyTicks,Stopwatch.GetTimestamp()-copy);
                        }
                    }
                    finally{UnmapStaging(oldest);}
                    Interlocked.Increment(ref _stageReady);
                    Interlocked.Add(ref _stageLatencyTicks,Stopwatch.GetTimestamp()-oldest.Submitted);
                    frame=DetachStaging(oldest);at=oldest.At;bytes=oldest.Bytes;metricToken=oldest.MetricToken;
                    if(fresh){direct=true;return true;}
                    FreePicture(frame);frame=0;DropStagingPicture();continue;
                }
                if(hr!=StillDrawing)
                {
                    if(!UnsupportedStaging(hr))throw Fail("staging map",hr);
                    frame=DetachStaging(oldest);at=oldest.At;bytes=oldest.Bytes;metricToken=oldest.MetricToken;DisableStaging();return true;
                }
                Interlocked.Increment(ref _stageBusy);
                double elapsed=Stopwatch.GetElapsedTime(oldest.Submitted).TotalMilliseconds;
                if(elapsed>StagingTimeoutMs)throw Fail("staging timeout");
                // Flush only an idle tail, not every copy. Some drivers defer
                // submission until more immediate-context commands arrive.
                bool idle;lock(_colorGate)idle=_pendingColor==0;
                if(idle&&!oldest.Flushed&&elapsed>=40)FlushStaging(oldest);
            }
            if(free is not null)
            {
                lock(_colorGate)
                {
                    if(_colorStopping)return false;
                    frame=_pendingColor;at=_pendingAt;bytes=_pendingBytes;metricToken=_pendingMetricToken;_pendingColor=0;
                }
                if(frame!=0)
                {
                    if(Environment.TickCount64-at>PictureFreshMs){FreePicture(frame);frame=0;DropStagingPicture();continue;}
                    Interlocked.Add(ref _gpuQueueMs,Math.Max(0,Environment.TickCount64-at));
                    try
                    {
                        if(!SubmitStaging(free,frame,at,bytes,metricToken)){DisableStaging();return true;}
                        frame=0;continue; // ownership transferred to the staging slot
                    }
                    catch{FreePicture(frame);frame=0;throw;}
                }
            }
            lock(_colorGate)
            {
                if(_colorStopping)return false;
                if(oldest is not null)Monitor.Wait(_colorGate,2);
                else if(_pendingColor==0)Monitor.Wait(_colorGate);
            }
        }
    }
    private static void CopyMappedPlane(byte* src,int pitch,byte* dst,int stride,int rowBytes,int rows)
    {
        if(src==null||dst==null||pitch<rowBytes||stride<rowBytes||rowBytes<=0||rows<=0)throw Fail("staging plane layout");
        for(int y=0;y<rows;y++)Buffer.MemoryCopy(src+(long)y*pitch,dst+(long)y*stride,rowBytes,rowBytes);
    }
    private void TransferStagedPixels(nint destination,GpuBufferKey key,MappedTexture* mapped,int codedHeight)
    {
        var dst=(FramePrefix*)destination;
        if(dst->Buffer0==0)
        {
            dst->Format=key.Format;dst->Width=key.Width;dst->Height=key.Height;
            int rc=_gpuGetBuffer(destination,0);if(rc<0)throw Fail("staging CPU allocation",rc);
        }
        int sampleBytes=key.Format==_gpuNv12?1:2;
        int yBytes=checked(key.VisibleWidth*sampleBytes),uvBytes=checked(((key.VisibleWidth+1)&~1)*sampleBytes);
        int pitch=checked((int)mapped->RowPitch);
        if(mapped->Data==0||pitch<uvBytes||codedHeight<key.VisibleHeight||(long)pitch*codedHeight>512L*1024*1024)
            throw Fail("staging mapped layout");
        byte* luma=(byte*)mapped->Data;
        // A mapped planar D3D11 texture places chroma after the CODED height,
        // not the visible height; RowPitch applies to both planes.
        byte* chroma=luma+(long)pitch*codedHeight;
        CopyMappedPlane(luma,pitch,(byte*)dst->Data0,dst->Linesize[0],yBytes,key.VisibleHeight);
        CopyMappedPlane(chroma,pitch,(byte*)dst->Data1,dst->Linesize[1],uvBytes,(key.VisibleHeight+1)/2);
        dst->Width=key.VisibleWidth;dst->Height=key.VisibleHeight;
    }
    private string StagingReport()=>FormattableString.Invariant($" / readback mode {(_stagingDisabled?"ffmpeg":_readbackMode)} / readback fps cap {_readbackFps} / limited {_stageLimited} / staging submitted {Interlocked.Read(ref _stageSubmitted)} / staging ready {Interlocked.Read(ref _stageReady)} / staging depth {Volatile.Read(ref _stageDepth)} / staging busy {Interlocked.Read(ref _stageBusy)} / staging stale {Interlocked.Read(ref _stageStale)} / staging fallback {Interlocked.Read(ref _stageFallbacks)} / staging flush {Interlocked.Read(ref _stageFlushes)} / staging latency per frame {GpuMilliseconds(Interlocked.Read(ref _stageLatencyTicks))/Math.Max(1,Interlocked.Read(ref _stageReady)):F2} ms / staging submit total {GpuMilliseconds(Interlocked.Read(ref _stageSubmitTicks)):F1} ms / staging map total {GpuMilliseconds(Interlocked.Read(ref _stageMapTicks)):F1} ms / staging copy total {GpuMilliseconds(Interlocked.Read(ref _stageCopyTicks)):F1} ms");
    internal static void VerifyStaging()
    {
        if(IntPtr.Size!=8)return;
        if(sizeof(TextureDescription)!=44||sizeof(MappedTexture)!=16||Marshal.OffsetOf<D3D11DeviceFields>(nameof(D3D11DeviceFields.Lock)).ToInt32()!=32||
            Marshal.OffsetOf<D3D11DeviceFields>(nameof(D3D11DeviceFields.LockContext)).ToInt32()!=48||StagingCapacity!=3)
            throw new InvalidDataException("D3D11 staging ABI");
        byte* source=stackalloc byte[12]{1,2,3,99,99,99,4,5,6,99,99,99};
        byte* dest=stackalloc byte[8];new Span<byte>(dest,8).Fill(42);
        CopyMappedPlane(source,6,dest,4,3,2);
        if(dest[0]!=1||dest[2]!=3||dest[3]!=42||dest[4]!=4||dest[6]!=6||dest[7]!=42)
            throw new InvalidDataException("D3D11 staging row pitch");
    }
}
