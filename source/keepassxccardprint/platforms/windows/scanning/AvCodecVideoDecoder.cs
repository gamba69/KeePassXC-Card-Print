using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using SkiaSharp;

namespace KeePassXCCardPrint.Services;

// Use only the already installed, version-pinned LGPL FFmpeg runtime. No CLI,
// downloads, URL handling, or fallback to a DLL discovered on PATH. The public
// struct prefixes below are checked against FFmpeg commit 836df4e858 (x64).
// All other native objects are opaque and allocated/freed by the same libraries.
internal sealed unsafe partial class AvCodecVideoDecoder : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct PacketPrefix { public nint Buffer;public long Pts,Dts;public nint Data;public int Size; }
    [StructLayout(LayoutKind.Sequential)]
    private struct FramePrefix
    {
        public nint Data0,Data1,Data2,Data3,Data4,Data5,Data6,Data7;
        public fixed int Linesize[8];
        public nint ExtendedData;
        public int Width,Height,Samples,Format;
        public int PictureType,AspectNum,AspectDen;
        public long Pts,PacketDts;
        public int TimeBaseNum,TimeBaseDen,Quality;
        public nint Opaque;
        public int RepeatPicture,SampleRate;
        public nint Buffer0,Buffer1,Buffer2,Buffer3,Buffer4,Buffer5,Buffer6,Buffer7,ExtendedBuffers;
        public int ExtendedBufferCount;
        public nint SideData;
        public int SideDataCount,Flags,ColorRange,ColorPrimaries,ColorTransfer,ColorSpace,ChromaLocation;
        // Remaining public prefix through AVFrame.hw_frames_ctx (FFmpeg 63 x64).
        public long BestEffortTimestamp;
        public nint Metadata;
        public int DecodeErrorFlags;
        public nint HardwareFrames;
    }
    private FfmpegRuntime? _runtime;
    private readonly int _adapter;
    private readonly bool _directPackets;
    private readonly VideoHardwareInterface? _hardwareInterface;
    private IAvCodecHardwareContext? _hardware;
    internal int? HardwareStage=>_hardware?.Stage;
    private nint _util,_codec,_scale,_context,_packet,_frame,_selected,_rgb,_sws;
    private delegate* unmanaged[Cdecl]<nint,nint> _allocContext;
    private delegate* unmanaged[Cdecl]<nint,nint,nint,int> _open;
    private delegate* unmanaged[Cdecl]<nint*,void> _freeContext,_freePacket,_freeFrame;
    private delegate* unmanaged[Cdecl]<nint> _allocPacket,_allocFrame,_allocSws;
    private delegate* unmanaged[Cdecl]<nint,int,int> _newPacket;
    private delegate* unmanaged[Cdecl]<nint,void> _unrefPacket,_unrefFrame,_freeSws;
    private delegate* unmanaged[Cdecl]<nint,nint,void> _moveFrame;
    private delegate* unmanaged[Cdecl]<nint,nint> _cloneFrame;
    private delegate* unmanaged[Cdecl]<nint,nint,int> _send,_receive;
    private delegate* unmanaged[Cdecl]<byte*,nint> _findDecoder;
    private delegate* unmanaged[Cdecl]<byte*,int> _pixelFormat;
    private delegate* unmanaged[Cdecl]<nint,byte*,long,int,int> _setOption;
    private delegate* unmanaged[Cdecl]<nint,nint,nint,int> _scaleFrame;
    private delegate* unmanaged[Cdecl]<byte*,nuint,delegate* unmanaged[Cdecl]<nint,byte*,void>,nint,int,nint> _wrapBuffer;
    private string? _openedCodec;
    private readonly VideoPreviewTarget? _viewport=VideoPreviewTarget.Current.Value;
    private readonly AvCodecThreadTuning.Plan? _fixedCpuPlan;
    private AvCodecThreadTuning.Plan _threadPlan=AvCodecThreadTuning.Baseline(Environment.ProcessorCount);
    private readonly object _renderGate=new(),_originalGate=new();
    private bool _decoderDisposed;
    private int _originals;
    private long _originalBytes,_previewRendered,_fullRendered,_deferredFrames;
    private int _previewWidth,_previewHeight;
    private const int OriginalLimit=12;
    private const long OriginalByteLimit=192L*1024*1024;
    private readonly object _colorGate=new();
    private Task? _colorWorker;
    private bool _colorStopping;
    private nint _pendingColor;
    private long _pendingAt;
    private sealed record ReadyPicture(SKBitmap Bitmap,long At,long Pts,int Bytes,long? MetricToken);
    private readonly Queue<ReadyPicture> _readyColor=new();
    private object _presentationSource=new();
    private const int ReadyCapacity=2;
    private int _pendingBytes;
    private long? _pendingMetricToken;
    private Action? _colorReady;
    // Bounded packet metadata, not packet data. Output PTS can refer to an older AU.
    private readonly (long Pts,int Bytes,long Submitted,long? MetricToken)[] _packetSizes=new (long,int,long,long?)[64];
    private int _packetSizeIndex;
    private long _colorDelivered,_colorPendingDropped,_colorReadyDropped;
    internal int OutputBytes {get;private set;}
    internal long? OutputMetricToken {get;private set;}
    private Exception? _colorFailure;
    private long _colorQueued,_colorCompleted,_colorDropped;
    private double _lastColorMs;
    private readonly HashSet<int> _luma8=[];
    private readonly HashSet<int> _lumaFull=[];
    private readonly HashSet<int> _luma10=[];
    private int _lumaP010=-1;
    private const int ColorFreshMs=250;
    // Hardware readback may legitimately complete later than CPU conversion.
    // Queues remain bounded; old epochs are discarded by StopColor/recovery.
    private const int GpuFreshMs=2000;
    private int PictureFreshMs=>_hardware is null?ColorFreshMs:GpuFreshMs;
    private int _gpuWidth,_gpuHeight,_gpuBits;
    internal (int Width,int Height,int Bits) GpuGeometry=>(_gpuWidth,_gpuHeight,_gpuBits);
    internal string GpuReadbackMode=>Volatile.Read(ref _stagingDisabled)?"ffmpeg":_readbackMode;
    internal int ColorWorkers=>_threadPlan.ColorWorkers;
    internal long? OutputTime {get;private set;}
    internal string ColorReport
    {
        get {lock(_colorGate)return FormattableString.Invariant($" · color workers {ColorWorkers} / color queued {_colorQueued} / color completed {_colorCompleted} / color skipped {_colorDropped} / color delivered {_colorDelivered} / pending skipped {_colorPendingDropped} / ready skipped {_colorReadyDropped} / deferred {Interlocked.Read(ref _deferredFrames)} / preview converted {Interlocked.Read(ref _previewRendered)} / full converted {Interlocked.Read(ref _fullRendered)} / preview {Volatile.Read(ref _previewWidth)} x {Volatile.Read(ref _previewHeight)} / originals {Volatile.Read(ref _originals)} / thread mode {_threadPlan.Mode}")+(_viewport?.PacingReport??"")+GpuReport();}
    }
    private int _bgra;
    internal int Workers=>_threadPlan.Workers;
    internal int LastPictures { get; private set; }
    internal double LastNativeMs { get; private set; }
    internal double LastColorMs=>Volatile.Read(ref _lastColorMs);
    internal string Format { get; private set; }="libavcodec CPU";
    private static NetworkCameraException Fail(string stage,int code=0)=>new(NetworkCameraState.VideoDecodeFailed,$"libavcodec / {stage} / {code}");
    private static NetworkCameraException Init(string stage,int code=0)=>new(NetworkCameraState.VideoInitializationFailed,$"libavcodec / {stage} / {code}");
    private static nint Export(nint module,string name)=>NativeLibrary.GetExport(module,name);
    // Preserve the original constructor for CPU and existing diagnostic callers.
    internal AvCodecVideoDecoder(int adapter=-1,AvCodecThreadTuning.Plan? fixedCpuPlan=null)
        :this(adapter,fixedCpuPlan,adapter>=0?VideoHardwareRegistry.D3D11:null) { }
    internal AvCodecVideoDecoder(int adapter,AvCodecThreadTuning.Plan? fixedCpuPlan,VideoHardwareInterface? hardwareInterface,bool directPackets=false)
    {
        _adapter=adapter;_fixedCpuPlan=fixedCpuPlan;_hardwareInterface=hardwareInterface;_directPackets=directPackets;
        try
        {
            if(!OperatingSystem.IsWindows()||IntPtr.Size!=8)throw Init("unsupported platform");
            if((adapter>=0)!=(hardwareInterface is not null)||hardwareInterface is {Implemented:false})throw Init("unregistered hardware interface");
            if(!FfmpegRuntime.IsValidation&&!NetworkFfmpegManager.IsReady)throw Init("install FFmpeg runtime");
            _runtime=FfmpegRuntime.OpenInstalled();
            _util=_runtime.Util;_codec=_runtime.Codec;_scale=_runtime.Scale;
            if(hardwareInterface?.CreateContext is { } create)
            {
                _hardware=create(_runtime,_adapter);
                if(_directPackets)_readbackMode="ffmpeg";else InitializeGpuPipeline();
            }
            FfmpegDeviceTrace.Silence(_util); // no unsolicited native stream logs
            _allocContext=(delegate* unmanaged[Cdecl]<nint,nint>)Export(_codec,"avcodec_alloc_context3");
            _open=(delegate* unmanaged[Cdecl]<nint,nint,nint,int>)Export(_codec,"avcodec_open2");
            _freeContext=(delegate* unmanaged[Cdecl]<nint*,void>)Export(_codec,"avcodec_free_context");
            _allocPacket=(delegate* unmanaged[Cdecl]<nint>)Export(_codec,"av_packet_alloc");
            _freePacket=(delegate* unmanaged[Cdecl]<nint*,void>)Export(_codec,"av_packet_free");
            _newPacket=(delegate* unmanaged[Cdecl]<nint,int,int>)Export(_codec,"av_new_packet");
            _unrefPacket=(delegate* unmanaged[Cdecl]<nint,void>)Export(_codec,"av_packet_unref");
            _send=(delegate* unmanaged[Cdecl]<nint,nint,int>)Export(_codec,"avcodec_send_packet");
            _receive=(delegate* unmanaged[Cdecl]<nint,nint,int>)Export(_codec,"avcodec_receive_frame");
            _findDecoder=(delegate* unmanaged[Cdecl]<byte*,nint>)Export(_codec,"avcodec_find_decoder_by_name");
            _allocFrame=(delegate* unmanaged[Cdecl]<nint>)Export(_util,"av_frame_alloc");
            _freeFrame=(delegate* unmanaged[Cdecl]<nint*,void>)Export(_util,"av_frame_free");
            _unrefFrame=(delegate* unmanaged[Cdecl]<nint,void>)Export(_util,"av_frame_unref");
            _moveFrame=(delegate* unmanaged[Cdecl]<nint,nint,void>)Export(_util,"av_frame_move_ref");
            _cloneFrame=(delegate* unmanaged[Cdecl]<nint,nint>)Export(_util,"av_frame_clone");
            _wrapBuffer=(delegate* unmanaged[Cdecl]<byte*,nuint,delegate* unmanaged[Cdecl]<nint,byte*,void>,nint,int,nint>)Export(_util,"av_buffer_create");
            _pixelFormat=(delegate* unmanaged[Cdecl]<byte*,int>)Export(_util,"av_get_pix_fmt");
            _setOption=(delegate* unmanaged[Cdecl]<nint,byte*,long,int,int>)Export(_util,"av_opt_set_int");
            _allocSws=(delegate* unmanaged[Cdecl]<nint>)Export(_scale,"sws_alloc_context");
            _freeSws=(delegate* unmanaged[Cdecl]<nint,void>)Export(_scale,"sws_freeContext");
            _scaleFrame=(delegate* unmanaged[Cdecl]<nint,nint,nint,int>)Export(_scale,"sws_scale_frame");
            fixed(byte* name="bgra\0"u8)_bgra=_pixelFormat(name);
            if(_bgra<0)throw Init("pixel format");
            foreach(string fmt in new[]{"yuv420p","yuv422p","yuv444p","yuv440p","nv12","nv21"})
            {
                int value=PixelFormat(fmt);if(value>=0)_luma8.Add(value);
            }
            foreach(string fmt in new[]{"yuvj420p","yuvj422p","yuvj444p","yuvj440p"})
            {
                int value=PixelFormat(fmt);if(value>=0)_lumaFull.Add(value);
            }
            // P010 stores its 10 meaningful bits in the high end of each 16-bit word.
            // Keep its explicit alignment distinct from planar 10-bit formats.
            _lumaP010=PixelFormat("p010le");
            foreach(string fmt in new[]{"yuv420p10le","yuv422p10le","yuv444p10le","yuv440p10le"})
            {
                int value=PixelFormat(fmt);if(value>=0)_luma10.Add(value);
            }
            if(!_directPackets)_packet=_allocPacket();_frame=_allocFrame();_selected=_allocFrame();_rgb=_allocFrame();_sws=_allocSws();
            if((!_directPackets&&_packet==0)||_frame==0||_selected==0||_rgb==0||_sws==0)throw Init("allocation");
            fixed(byte* name="threads\0"u8)
            {
                int rc=_setOption(_sws,name,ColorWorkers,0);if(rc<0)throw Init("color threads",rc);
            }
        }
        catch(NetworkCameraException){Dispose();throw;}
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or EntryPointNotFoundException or DllNotFoundException or BadImageFormatException)
        {Dispose();throw Init("runtime unavailable",ex.HResult);}
        catch{Dispose();throw;}
    }
    private int PixelFormat(string name)
    {
        var bytes=System.Text.Encoding.ASCII.GetBytes(name+"\0");
        fixed(byte* p=bytes)return _pixelFormat(p);
    }
    private void Option(ReadOnlySpan<byte> name,long value,int searchFlags=0)
    {
        fixed(byte* p=name){int rc=_setOption(_context,p,value,searchFlags);if(rc<0)throw NativeError(NetworkCameraState.VideoInitializationFailed,"decoder option",rc);}
    }
    private bool IsQsv=>_hardwareInterface?.DeviceType=="qsv";
    private bool SurfaceInData3=>IsQsv||_hardwareInterface?.DeviceType=="dxva2";
    // Non-D3D11 decode and both download policies share a native gate.
    // Allocation reuse is independent of native surface synchronization.
    private bool SerializeNative=>_hardwareInterface is not null&&_hardwareInterface!=VideoHardwareRegistry.D3D11;
    private readonly object _qsvNativeGate=new();
    private NetworkCameraException NativeError(NetworkCameraState state,string stage,int rc)=>
        new(state,$"libavcodec {_hardwareInterface?.Label??"CPU"} / {stage} / {_runtime?.Error(rc)??rc.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
    private int SendPacket()
    {
        CameraNativeActivity.Current.Value?.SetDecoder("avcodec_send_packet");
        if(!SerializeNative)return _send(_context,_packet);
        lock(_qsvNativeGate)return _send(_context,_packet);
    }
    private int ReceivePicture()
    {
        CameraNativeActivity.Current.Value?.SetDecoder("avcodec_receive_frame");
        if(!SerializeNative)return _receive(_context,_frame);
        lock(_qsvNativeGate)return _receive(_context,_frame);
    }
    private static bool HasDecodedSurface(FramePrefix* frame,bool data3)=>data3?frame->Data3!=0&&frame->Buffer0!=0&&frame->HardwareFrames!=0:frame->Data0!=0;
    internal static void VerifyQsvSurface()
    {
        FramePrefix frame=default;frame.Data0=1;
        if(!HasDecodedSurface(&frame,false)||HasDecodedSurface(&frame,true))throw new InvalidDataException("QSV CPU surface accepted");
        frame.Data0=0;frame.Data3=1;frame.Buffer0=1;frame.HardwareFrames=1;
        if(!HasDecodedSurface(&frame,true)||HasDecodedSurface(&frame,false))throw new InvalidDataException("QSV surface layout");
        frame.HardwareFrames=0;
        if(HasDecodedSurface(&frame,true))throw new InvalidDataException("QSV/DXVA2 missing frames context");
        frame.HardwareFrames=1;frame.Buffer0=0;
        if(HasDecodedSurface(&frame,true))throw new InvalidDataException("QSV/DXVA2 missing surface ownership");
    }
    private void Open(string codec,bool deferredColor,nint parameters=0)
    {
        if(_openedCodec==codec)return;
        if(_openedCodec is not null)throw Fail("codec changed");
        string baseName=codec switch{"H264"=>"h264","H265"=>"hevc","MJPEG"=>"mjpeg",_=>throw Init("unsupported codec")};
        string decoderName=_hardwareInterface?.DecoderName(baseName)??baseName;
        var name=System.Text.Encoding.ASCII.GetBytes(decoderName+"\0");
        nint decoder;fixed(byte* p=name)decoder=_findDecoder(p);
        if(decoder==0)throw Init("codec unavailable: "+decoderName);
        _threadPlan=_hardware is null&&_fixedCpuPlan is { } plan?plan:AvCodecThreadTuning.Baseline(Environment.ProcessorCount);
        OpenContext(decoder,codec=="MJPEG",parameters);
        _openedCodec=codec;Format=_hardware is null?$"libavcodec CPU {codec}":$"libavcodec {_hardwareInterface!.Label} adapter {_adapter} {codec}";
    }
    private void OpenContext(nint decoder,bool jpeg,nint parameters=0)
    {
        _context=_allocContext(decoder);if(_context==0)throw Init("allocation");
        if(parameters!=0)
        {
            var copy=(delegate* unmanaged[Cdecl]<nint,nint,int>)Export(_codec,"avcodec_parameters_to_context");
            int result=copy(_context,parameters);if(result<0)throw Init("codec parameters",result);
        }
        Option("threads\0"u8,_hardware is null?Workers:1);Option("thread_type\0"u8,_hardware is null?_threadPlan.Mode:0);
        // Named QSV decoder private option, AV_OPT_SEARCH_CHILDREN. A depth
        // of one avoids deliberate additional latency in the live scanner.
        if(IsQsv)Option("async_depth\0"u8,1,1);
        // CUVID honors AV_CODEC_FLAG_LOW_DELAY by setting display delay to zero.
        // Only apply this to independent JPEG, never alter predictive codecs.
        if(jpeg&&_hardwareInterface?.Key=="cuvid")Option("flags\0"u8,1<<19);
        if(_hardware is not null)
        {
            long deviceStart=Stopwatch.GetTimestamp();
            _hardware.Bind(_context,decoder);
            _gpuDeviceTicks+=Stopwatch.GetTimestamp()-deviceStart;
            _gpuDeviceCreates++;
            // Three in-flight staging copies, one pending, and one selected/receive frame.
            // Additional surfaces are reserved only for the hardware decoder.
            Option("extra_hw_frames\0"u8,_readbackMode=="staging"?StagingCapacity+3:3);
        }
        Option("max_pixels\0"u8,32_000_000);Option("err_detect\0"u8,8); // AV_EF_EXPLODE
        fixed(byte* name="threads\0"u8)
        {int r=_setOption(_sws,name,ColorWorkers,0);if(r<0)throw Init("color threads",r);}
        long openStart=_hardware is null?0:Stopwatch.GetTimestamp();
        int rc=_open(_context,decoder,0);if(rc<0)throw NativeError(NetworkCameraState.VideoInitializationFailed,"open",rc);
        if(_hardware is not null)_gpuOpenTicks+=Stopwatch.GetTimestamp()-openStart;
    }
    private void Drain(bool emit)
    {
        for(int i=0;i<64;i++)
        {
            int rc=ReceivePicture();
            if(rc==-11)return; // AVERROR(EAGAIN), Windows errno
            if(rc<0)throw NativeError(NetworkCameraState.VideoDecodeFailed,"receive",rc);
            try
            {
                var f=(FramePrefix*)_frame;
                if(f->Width<=0||f->Height<=0||(long)f->Width*f->Height>32_000_000||f->Format<0)throw Fail("dimensions");
                _hardware?.RequireSurface(f->Format);
                if(!HasDecodedSurface(f,SurfaceInData3))throw Fail("decoded surface layout");
                if(_hardware is not null)
                {
                    var key=ReadbackKey(f);_gpuWidth=f->Width;_gpuHeight=f->Height;
                    _gpuBits=key.Format==_gpuNv12?8:key.Format==_gpuP010?10:0;
                }
                LastPictures++;
                if(emit)
                {
                    // Retain only the latest decoded surface. The live worker owns
                    // its independent AVFrame reference, not a borrowed decoder pointer.
                    if(_hardware is not null&&HasDecodedSurface((FramePrefix*)_selected,SurfaceInData3))_gpuDrainDropped++;
                    _unrefFrame(_selected);_moveFrame(_selected,_frame);
                }
            }
            finally{_unrefFrame(_frame);}
        }
        throw Fail("picture queue limit");
    }
    internal SKBitmap? Decode(string codec,byte[] bytes,long time,bool emit,bool deferredColor=false,Action? colorReady=null,bool pressure=false,long? inputMetricToken=null,bool useInputMetricToken=false)
    {
        if(bytes.Length is <=0 or >NetworkCameraSource.MaxFrameBytes)throw Fail("input size");
        LastPictures=0;LastNativeMs=0;OutputTime=null;OutputBytes=0;OutputMetricToken=null;
        if(deferredColor){lock(_colorGate){if(_colorFailure is not null)throw _colorFailure is NetworkCameraException known?known:Fail("color worker",_colorFailure.HResult);_colorReady??=colorReady;}}
        if(!deferredColor)Volatile.Write(ref _lastColorMs,0);
        var metricToken=useInputMetricToken?inputMetricToken:_metricSession?.MetricToken(_metricRevision);
        long start=Stopwatch.GetTimestamp();
        CameraNativeActivity.Current.Value?.SetDecoder("open codec and hardware device");
        Open(codec,deferredColor);
        long gpuDecodeStart=_hardware is null?0:Stopwatch.GetTimestamp();
        try
        {
            int rc=_newPacket(_packet,bytes.Length);if(rc<0)throw Fail("packet allocation",rc);
            var packet=(PacketPrefix*)_packet;
            if(packet->Data==0||packet->Size!=bytes.Length)throw Fail("packet layout");
            bytes.AsSpan().CopyTo(new Span<byte>((void*)packet->Data,bytes.Length)); // av_new_packet provides padding
            packet->Pts=time;packet->Dts=long.MinValue;
            long submitted=Stopwatch.GetTimestamp();
            _packetSizes[_packetSizeIndex]=(time,bytes.Length,submitted,metricToken);_packetSizeIndex=(_packetSizeIndex+1)%_packetSizes.Length;
            rc=SendPacket();
            if(rc==-11){Drain(emit);rc=SendPacket();}
            if(rc<0)throw NativeError(NetworkCameraState.VideoDecodeFailed,"send",rc);
            Drain(emit);
            LastNativeMs=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            _metricSession?.RecordDecode(metricToken,LastNativeMs);
            if(_hardware is not null)
            {
                _gpuDecodeTicks+=Stopwatch.GetTimestamp()-gpuDecodeStart;
                _gpuInputs++;_gpuSurfaces+=LastPictures;
            }
            if(deferredColor)
            {
                // Move the AVFrame reference, not its pixel planes. The decoder may
                // immediately accept the next compressed AU while color runs elsewhere.
                if(emit&&LastPictures>0&&(_hardware is null||OfferGpuColor()))QueueColor();
                return null; // completion wakes the transport owner independently of incoming AUs
            }
            if(!emit||LastPictures==0)return null;
            long color=Stopwatch.GetTimestamp();
            OutputTime=FrameTime(_selected);var metadata=PacketMetadata(OutputTime);OutputBytes=metadata.Bytes;OutputMetricToken=metadata.MetricToken;
            if(_hardware is null)
            {
                CameraNativeActivity.Current.Value?.SetDecoder("CPU color conversion");
                try{return ConvertPicture(_selected);}finally{Volatile.Write(ref _lastColorMs,Stopwatch.GetElapsedTime(color).TotalMilliseconds);}
            }
            // The live input and diagnostic probes use the same serial native
            // decode/readback path; no GPU surface survives in a published frame.
            nint downloaded=_allocFrame();if(downloaded==0)throw Fail("readback frame allocation");
            try
            {
                CameraNativeActivity.Current.Value?.SetDecoder("GPU frame transfer");
                DownloadGpuPicture(downloaded,_selected,metricToken:OutputMetricToken);
                CameraNativeActivity.Current.Value?.SetDecoder("GPU frame color conversion");
                color=Stopwatch.GetTimestamp();
                Format=$"libavcodec {_hardwareInterface!.Label} adapter {_adapter} {_openedCodec} / {_hardware.PixelName(((FramePrefix*)downloaded)->Format)}";
                return ConvertPicture(downloaded);
            }
            finally{FreePicture(downloaded);Volatile.Write(ref _lastColorMs,Stopwatch.GetElapsedTime(color).TotalMilliseconds);}
        }
        finally{_unrefPacket(_packet);_unrefFrame(_selected);}
    }
    private static long? FrameTime(nint frame)
    {
        long pts=((FramePrefix*)frame)->Pts;return pts==long.MinValue?null:pts;
    }
    private (int Bytes,long Submitted,long? MetricToken) PacketMetadata(long? pts)
    {
        if(pts is not long value)return default;
        for(int i=1;i<=_packetSizes.Length;i++)
        {
            var item=_packetSizes[(_packetSizeIndex+_packetSizes.Length-i)%_packetSizes.Length];
            if(item.Bytes>0&&item.Pts==value)return (item.Bytes,item.Submitted,item.MetricToken);
        }
        return default;
    }
    private void FreePicture(nint picture){if(picture!=0)_freeFrame(&picture);}
    private void QueueColor()
    {
        lock(_colorGate)
        {
            if(_colorFailure is not null)throw _colorFailure is NetworkCameraException known?known:Fail("color worker",_colorFailure.HResult);
            if(_colorStopping)throw Fail("color stopped");
            _colorWorker??=Task.Factory.StartNew(ColorLoop,CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
            // Reuse an unconsumed AVFrame header and release its previous reference.
            nint next=_pendingColor;
            if(next!=0){_unrefFrame(next);_colorDropped++;_colorPendingDropped++;}
            else {next=_allocFrame();if(next==0)throw Fail("picture allocation");}
            var metadata=PacketMetadata(FrameTime(_selected));_pendingBytes=metadata.Bytes;_pendingMetricToken=metadata.MetricToken;
            _moveFrame(next,_selected);_pendingColor=next;_pendingAt=Environment.TickCount64;
            _colorQueued++;Monitor.PulseAll(_colorGate);
        }
    }
    // Only the transport owner calls this. No UI or transport callback runs on
    // the color worker, and there is no dependency on a new compressed AU.
    internal SKBitmap? TakeReadyColor()
    {
        while(true)
        {
            ReadyPicture picture;
            lock(_colorGate)
            {
                if(_colorFailure is not null)throw _colorFailure is NetworkCameraException known?known:Fail("color worker",_colorFailure.HResult);
                if(!_readyColor.TryDequeue(out var next))return null;
                picture=next;
                // Preserve FIFO in the healthy path; under overload prefer a newer
                // ready picture, but do not starve the scanner if this is the only one.
                long age=Environment.TickCount64-picture.At;
                if(age<=PictureFreshMs&&(_hardware is null||age<=ColorFreshMs||_readyColor.Count==0))
                {
                    _colorDelivered++;OutputTime=picture.Pts==long.MinValue?null:picture.Pts;
                    OutputBytes=picture.Bytes;OutputMetricToken=picture.MetricToken;
                    VideoPresentationClock.Tag(picture.Bitmap,_presentationSource,picture.Pts);
                    return picture.Bitmap;
                }
                _colorDropped++;_colorReadyDropped++;
            }
            ScannerPixels.ClearAndDispose(picture.Bitmap);
        }
    }
    private void ColorLoop()
    {
        nint downloaded=0;
        try
        {
            while(true)
            {
                nint frame;long at;int bytes;long? metricToken;bool direct=false;
                if(_hardware is not null)
                {
                    if(downloaded==0){downloaded=_allocFrame();if(downloaded==0)throw Fail("readback frame allocation");}
                    if(!NextGpuColor(downloaded,out frame,out at,out bytes,out direct,out metricToken))return;
                }
                else lock(_colorGate)
                {
                    while(!_colorStopping&&_pendingColor==0)Monitor.Wait(_colorGate);
                    if(_colorStopping)return;
                    frame=_pendingColor;at=_pendingAt;bytes=_pendingBytes;metricToken=_pendingMetricToken;_pendingColor=0;
                }
                SKBitmap? image=null;
                try
                {
                    if(Environment.TickCount64-at>PictureFreshMs){lock(_colorGate){_colorDropped++;_colorPendingDropped++;}continue;}
                    long pts=FrameTime(frame)??long.MinValue;
                    nint cpuPicture=frame;
                    if(_hardware is not null)
                    {
                        if(!direct)
                        {
                            Interlocked.Add(ref _gpuQueueMs,Math.Max(0,Environment.TickCount64-at));
                            Volatile.Write(ref _gpuInFlight,1);
                            DownloadGpuPicture(downloaded,frame,metricToken:metricToken); // FFmpeg compatibility path
                        }
                        // Release the decoder surface immediately, before QR/color work.
                        FreePicture(frame);frame=0;Volatile.Write(ref _gpuInFlight,0);
                        cpuPicture=downloaded;
                    }
                    long start=Stopwatch.GetTimestamp();
                    image=CreateDeferredPicture(cpuPicture);
                    if(image is null)
                    {
                        image=ConvertPicture(cpuPicture);
                        Volatile.Write(ref _lastColorMs,Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                        Volatile.Write(ref _previewWidth,image.Width);Volatile.Write(ref _previewHeight,image.Height);
                    }
                    if(_hardware is not null)
                    {
                        Interlocked.Add(ref _gpuPrepareTicks,Stopwatch.GetTimestamp()-start);
                        Interlocked.Increment(ref _gpuPrepared);
                    }
                    ReadyPicture? old=null;bool notify=false;
                    lock(_colorGate)
                    {
                        _colorCompleted++;
                        if(!_colorStopping&&Environment.TickCount64-at<=PictureFreshMs)
                        {
                            if(_readyColor.Count==ReadyCapacity){old=_readyColor.Dequeue();_colorDropped++;_colorReadyDropped++;}
                            _readyColor.Enqueue(new ReadyPicture(image,at,pts,bytes,metricToken));image=null;notify=true;
                        }
                        else {_colorDropped++;_colorReadyDropped++;}
                    }
                    // Do not hold the color lock while waking the AU queue.
                    // Publish the reference before signalling; the queue latches the wake.
                    // Dispose the displaced frame even if the wake callback fails.
                    if(old is not null)ScannerPixels.ClearAndDispose(old.Bitmap);
                    if(notify)_colorReady?.Invoke();
                }
                finally
                {
                    if(image is not null)ScannerPixels.ClearAndDispose(image);
                    FreePicture(frame);
                    if(downloaded!=0)_unrefFrame(downloaded);
                    if(_hardware is not null)Volatile.Write(ref _gpuInFlight,0);
                }
            }
        }
        catch(Exception ex)
        {
            lock(_colorGate){_colorFailure=ex;Monitor.PulseAll(_colorGate);}
            // Wake the transport even if no further AU arrives.
            try{_colorReady?.Invoke();}catch(Exception){}
        }
        finally{try{ReleaseStaging();}finally{FreePicture(downloaded);}}
    }
    private void StopColor()
    {
        nint pending;ReadyPicture[] ready;Task? worker;
        lock(_colorGate)
        {
            _colorStopping=true;pending=_pendingColor;_pendingColor=0;
            ready=_readyColor.ToArray();_readyColor.Clear();worker=_colorWorker;
            Monitor.PulseAll(_colorGate);
        }
        // Join before releasing any AVFrame allocator, scaler, codec or DLL lease.
        try{worker?.GetAwaiter().GetResult();}
        catch(Exception ex){lock(_colorGate)_colorFailure??=ex;}
        finally
        {
            try{FreePicture(pending);}
            finally{foreach(var picture in ready)ScannerPixels.ClearAndDispose(picture.Bitmap);}
        }
    }
    [UnmanagedCallersOnly(CallConvs=new[]{typeof(CallConvCdecl)})]
    private static void BorrowedPixels(nint opaque,byte* data){} // SKBitmap owns this allocation
    private bool LumaFormat(FramePrefix* src,out bool full,out int bits,out int shift)
    {
        full=_lumaFull.Contains(src->Format)||src->ColorRange==2;
        bool p010=_lumaP010>=0&&src->Format==_lumaP010;
        shift=p010?6:0;
        bits=p010||_luma10.Contains(src->Format)?10:8;
        return (full||src->ColorRange==1)&&(p010||_luma8.Contains(src->Format)||_lumaFull.Contains(src->Format)||_luma10.Contains(src->Format))&&
            src->Data0!=0&&Math.Abs((long)src->Linesize[0])>=(long)src->Width*(bits==10?2:1);
    }
    private SKBitmap? CreateDeferredPicture(nint picture)
    {
        var target=_viewport;var src=(FramePrefix*)picture;
        int w=src->Width,h=src->Height;
        // Unknown range/packing, probes, and an original-sized viewport retain
        // the established BGRA path. Never expose an invalid luma carrier.
        if(target is null||target.Choose(w,h)==(w,h)||!LumaFormat(src,out bool full,out int bits,out int shift))return null;
        long bytes=0;
        for(int i=0;i<4;i++)bytes+=Math.Abs((long)src->Linesize[i])*h; // conservative bound incl. chroma
        nint original;
        lock(_originalGate)
        {
            if(_decoderDisposed||_originals>=OriginalLimit||bytes<=0||bytes>OriginalByteLimit-_originalBytes)return null;
            original=_cloneFrame(picture);if(original==0)return null;
            _originals++;_originalBytes+=bytes;
        }
        SKBitmap? carrier=null;
        try
        {
            carrier=ScannerVideoLuma.CreateCarrier(w,h,src->Data0,src->Linesize[0],full,bits,shift);
            DeferredVideoPicture.Attach(carrier,fullColor=>RenderDeferred(original,w,h,fullColor),()=>ReleaseOriginal(original,bytes));
            Interlocked.Increment(ref _deferredFrames);return carrier;
        }
        catch
        {
            if(carrier is not null)ScannerPixels.ClearAndDispose(carrier);
            ReleaseOriginal(original,bytes);throw;
        }
    }
    private SKBitmap RenderDeferred(nint picture,int w,int h,bool full)
    {
        lock(_renderGate)
        {
            long start=Stopwatch.GetTimestamp();
            try
            {
                var size=full?(w,h):_viewport!.Choose(w,h);
                SKBitmap image;
                try{image=ConvertColor(picture,size.Item1,size.Item2,false);}
                catch(NetworkCameraException) when(size!=(w,h))
                {image=ConvertColor(picture,w,h,false);} // supported original color fallback
                if(_hardware is not null)
                {
                    Interlocked.Add(ref _gpuRenderTicks,Stopwatch.GetTimestamp()-start);
                    Interlocked.Increment(ref _gpuRendered);
                }
                if(full)Interlocked.Increment(ref _fullRendered);
                else
                {
                    Interlocked.Increment(ref _previewRendered);
                    Volatile.Write(ref _previewWidth,image.Width);Volatile.Write(ref _previewHeight,image.Height);
                    Volatile.Write(ref _lastColorMs,Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                }
                return image;
            }
            catch(Exception ex)
            {
                lock(_colorGate)_colorFailure??=ex;
                throw;
            }
        }
    }
    private void ReleaseOriginal(nint picture,long bytes)
    {
        lock(_originalGate)
        {
            FreePicture(picture);_originals--;_originalBytes-=bytes;
            if(_decoderDisposed&&_originals==0)ReleaseRuntime();
        }
    }
    private SKBitmap ConvertPicture(nint picture)
    {
        lock(_renderGate)
        {
            var src=(FramePrefix*)picture;
            return ConvertColor(picture,src->Width,src->Height,true);
        }
    }
    private SKBitmap ConvertColor(nint picture,int w,int h,bool attachLuma)
    {
        var src=(FramePrefix*)picture;var dst=(FramePrefix*)_rgb;
        // The bitmap allocation is independent of the decoder/runtime. The
        // dynamic swscale graph scales directly from YUV to the requested BGRA.
        var bitmap=VideoBitmapBuffer.Create(w,h);
        _unrefFrame(_rgb);
        try
        {
            dst->Width=w;dst->Height=h;dst->Format=_bgra;
            dst->Data0=bitmap.GetPixels();dst->Linesize[0]=bitmap.RowBytes;dst->ExtendedData=_rgb;
            dst->Buffer0=_wrapBuffer((byte*)dst->Data0,checked((nuint)((long)bitmap.RowBytes*h+64)),&BorrowedPixels,0,0);
            if(dst->Buffer0==0)throw Fail("pixel reference");
            int rc=_scaleFrame(_sws,_rgb,picture);if(rc<0)throw Fail("color",rc);
            if(dst->Data0!=bitmap.GetPixels()||dst->Width!=w||dst->Height!=h||dst->Linesize[0]!=bitmap.RowBytes)throw Fail("output layout");
            if(attachLuma&&LumaFormat(src,out bool full,out int bits,out int shift))
                ScannerVideoLuma.Attach(bitmap,src->Data0,src->Linesize[0],full,bits,shift);
            return bitmap;
        }
        catch{_unrefFrame(_rgb);ScannerPixels.ClearAndDispose(bitmap);throw;}
        finally{_unrefFrame(_rgb);GC.KeepAlive(bitmap);}
    }
    public void Dispose()
    {
        if(_directPackets)
        {
            if(_decoderDisposed)return;
            _decoderDisposed=true;
            CameraNativeActivity.Current.Value?.SetDecoder("release native packet decoder frames");
            if(_packet!=0){nint v=_packet;_packet=0;_freePacket(&v);}
            if(_directDownload!=0){nint v=_directDownload;_directDownload=0;_freeFrame(&v);}
            if(_frame!=0){nint v=_frame;_frame=0;_freeFrame(&v);}
            if(_selected!=0){nint v=_selected;_selected=0;_freeFrame(&v);}
            CameraNativeActivity.Current.Value?.SetDecoder("avcodec_free_context");
            if(_context!=0){nint v=_context;_context=0;_freeContext(&v);}
            // CPU scaling leases are independent of this codec; never wait for a
            // checked-out workspace during GPU teardown.
            try{CloseDirectColorPool();}finally{ReleaseRuntime();}return;
        }
        CameraNativeActivity.Current.Value?.SetDecoder("stop color worker");
        StopColor();
        lock(_originalGate)
        {
            if(_decoderDisposed)return;
            _decoderDisposed=true;
            CameraNativeActivity.Current.Value?.SetDecoder("avcodec_free_context");
            if(_context!=0){nint v=_context;_context=0;_freeContext(&v);}
            CameraNativeActivity.Current.Value?.SetDecoder("free decoder frames and surfaces");
            if(_packet!=0){nint v=_packet;_packet=0;_freePacket(&v);}
            if(_frame!=0){nint v=_frame;_frame=0;_freeFrame(&v);}
            if(_selected!=0){nint v=_selected;_selected=0;_freeFrame(&v);}
            if(_hardware is not null)FreeGpuReadbackPool();
            // An outstanding scanner lease may still materialize its exact
            // original, even after transport stop/recovery. Keep only the
            // conversion context and loaded modules alive until the last ref.
            if(_originals==0)ReleaseRuntime();
        }
    }
    private void ReleaseRuntime()
    {
        if(_rgb!=0){nint v=_rgb;_rgb=0;_freeFrame(&v);}
        if(_sws!=0){_freeSws(_sws);_sws=0;}
        _scale=_codec=_util=0;
        CameraNativeActivity.Current.Value?.SetDecoder("release decoder DLL lease");
        _runtime?.Dispose();_runtime=null;
    }
    internal static void VerifyLayout()
    {
        AvCodecThreadTuning.Verify();
        if(IntPtr.Size!=8)return;
        if(Marshal.OffsetOf<PacketPrefix>(nameof(PacketPrefix.Data)).ToInt32()!=24||Marshal.OffsetOf<PacketPrefix>(nameof(PacketPrefix.Size)).ToInt32()!=32||
            Marshal.OffsetOf<FramePrefix>(nameof(FramePrefix.Width)).ToInt32()!=104||Marshal.OffsetOf<FramePrefix>(nameof(FramePrefix.Format)).ToInt32()!=116||
            Marshal.OffsetOf<FramePrefix>(nameof(FramePrefix.Pts)).ToInt32()!=136||Marshal.OffsetOf<FramePrefix>(nameof(FramePrefix.Buffer0)).ToInt32()!=184||
            Marshal.OffsetOf<FramePrefix>(nameof(FramePrefix.ColorRange)).ToInt32()!=280||
            Marshal.OffsetOf<FramePrefix>(nameof(FramePrefix.HardwareFrames)).ToInt32()!=328)
            throw new InvalidDataException("FFmpeg x64 public prefix layout");
    }
}
