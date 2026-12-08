using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using SkiaSharp;

namespace KeePassXCCardPrint.Services;

// FFmpeg 63 x64 input ABI, checked against upstream 836df4e858. All native
// allocations belong to their allocating libraries. No executable, subprocess pipe, or PATH lookup.
internal static class AvFormatNetworkCameraSource
{
    internal static Task Run(NetworkCameraProfile p,Uri uri,Func<SKBitmap,int,string,double,double?,bool> emit,CancellationToken ct,Action<string>? streamCodec,Action<string>? diagnostic)
        =>CameraNativeActivity.Start(()=>RunOwned(p,uri,emit,ct,streamCodec,diagnostic));

    // The decode owner is a dedicated worker, not the UI or a pool worker.
    // Open, decode, GPU transfer and codec destruction stay on this owner.
    private static void RunOwned(NetworkCameraProfile p,Uri uri,Func<SKBitmap,int,string,double,double?,bool> emit,CancellationToken ct,Action<string>? streamCodec,Action<string>? diagnostic)
    {
        if(!p.UsesFfmpeg||!p.Validate(out _))throw new NetworkCameraException(NetworkCameraState.Unsupported);
        // A legacy fingerprint is not a CA. Require explicit migration in the camera editor.
        if(p.Pin.Length!=0)throw new NetworkCameraException(NetworkCameraState.Certificate,"Confirm the camera certificate again as local PEM trust (legacy fingerprint).");
        if(!NetworkFfmpegManager.IsReady)throw new NetworkCameraException(NetworkCameraState.DecoderMissing);
        ct.ThrowIfCancellationRequested();
        using var activity=new CameraNativeActivity(ct);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var queue=new VideoAccessUnitQueue();
        var producer=Task.Factory.StartNew(()=>
        {
            try
            {
                while(true)
                {
                    stop.Token.ThrowIfCancellationRequested();
                    using(var input=new Input(p,uri,stop.Token,activity))
                    {
                        input.Receive(queue,diagnostic);
                        if(!input.IsSnapshot)break;
                    }
                    // Single-image endpoints are polling sources, not failed streams.
                    if(stop.Token.WaitHandle.WaitOne(Math.Max(1,1000/p.OutputFps(10))))break;
                }
            }
            finally{activity.SetInput("producer complete");queue.Complete();}
        },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
        AdaptiveVideoDecoder? ownedDecoder=null;
        try
        {
            activity.SetDecoder("adaptive decoder creation");
            var decoder=ownedDecoder=new AdaptiveVideoDecoder(streamCodec);
            var governor=new NativeVideoGovernor();
            long last=-1,epoch=-1,deadline=Environment.TickCount64+p.TimeoutSeconds*1000L,nextReport=0;
            int recoveries=0;long received=0,decoded=0;
            string label="libavformat / "+p.ProtocolLabel;
            bool Publish(SKBitmap bitmap,int bytes,string format,double? decodeMs)
            {
                long now=Environment.TickCount64;
                if(ct.IsCancellationRequested||!queue.IsCurrent(epoch)||!LiveVideoTiming.OutputDue(p,last,now)){ScannerPixels.ClearAndDispose(bitmap);return false;}
                double elapsed=last<0?0:now-last;last=now;deadline=now+p.TimeoutSeconds*1000L;recoveries=0;
                return emit(bitmap,bytes,label+" / "+format,elapsed,decodeMs);
            }
            while(true)
            {
                ct.ThrowIfCancellationRequested();
                if(producer.IsFaulted)producer.GetAwaiter().GetResult();
                long now=Environment.TickCount64;
                if(now>=deadline)
                {
                    var stats=queue.Stats(now);
                    activity.SetDecoder("decoder timeout recovery");
                    if(decoder.RecoverLiveTestTimeout(stats.Ingress,stats.Skipped,stats.Age,p.Fps))recoveries=0;
                    else if(recoveries++!=0||stats.Ingress==0)throw new NetworkCameraException(NetworkCameraState.Timeout,"FFmpeg: no delivered picture");
                    else queue.Gap();
                    deadline=now+p.TimeoutSeconds*1000L;
                }
                if(now>=nextReport)
                {
                    nextReport=now+1000;var stats=queue.Stats(now);
                    decoder.ObserveLive(stats.Ingress,stats.Skipped,stats.Age,p.Fps);
                    if(NetworkCameraSource.CollectDiagnostics)diagnostic?.Invoke(FormattableString.Invariant($"AVFORMAT PIPE ingress {stats.Ingress} / skipped {stats.Skipped} / queue {stats.Count} / age {stats.Age} ms · submitted {received} / decoded {decoded}")+queue.Structure()+governor.Report()+decoder.ColorReport);
                }
                activity.SetDecoder("compressed queue wait");
                using var unit=queue.Take(30,ct);
                ct.ThrowIfCancellationRequested();
                if(unit is null)
                {
                    if(producer.IsCompleted){producer.GetAwaiter().GetResult();throw new NetworkCameraException(NetworkCameraState.Error,"FFmpeg: stream ended");}
                    continue;
                }
                if(unit.Epoch!=epoch)
                {
                    if(epoch>=0)
                    {
                        activity.SetDecoder("random access recovery");
                        decoder.RecoverAtRandomAccess();
                    }
                    epoch=unit.Epoch;
                }
                now=Environment.TickCount64;long age=Math.Max(0,now-unit.At);received++;
                bool independent=unit.Codec=="MJPEG";
                if(age>=250&&unit.Disposable){queue.MarkConsumerDiscard();continue;}
                bool due=governor.Due(p,now,age,unit.Key,independent)&&(independent?LiveVideoTiming.PreviewFresh(unit.At,now):unit.Key||LiveVideoTiming.CompressedFresh(unit.At,now));
                if(independent&&!due){queue.MarkConsumerDiscard();continue;}
                ct.ThrowIfCancellationRequested();
                activity.SetDecoder("decode and synchronous readback");
                long start=Stopwatch.GetTimestamp();
                // Do not concurrently submit compressed packets and download GPU
                // surfaces. A decoder may wait for a surface while its download
                // worker waits for the same native gate. The synchronous path
                // yields independent CPU pixels; no deferred AVFrame crosses
                // the session boundary into preview/recognition ownership.
                var bitmap=decoder.Decode(unit.Codec,unit.Bytes,unit.Time??now*10000,due,governor.Pressure,
                    deferredColor:false,colorReady:null,demuxShape:unit.Shape);
                double ms=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if(ct.IsCancellationRequested)
                {
                    if(bitmap is not null)ScannerPixels.ClearAndDispose(bitmap);
                    ct.ThrowIfCancellationRequested();
                }
                activity.SetDecoder("deliver decoded picture");
                governor.Observe(ms,due?bitmap is null?(bool?)null:true:false);decoded+=decoder.DecodedPictures??(bitmap is null?0:1);
                if(bitmap is null)continue;
                now=Environment.TickCount64;
                if(!queue.IsCurrent(epoch)||!LiveVideoTiming.OutputDue(p,last,now)){ScannerPixels.ClearAndDispose(bitmap);continue;}
                governor.Published(now,decoder.OutputTime??unit.Time);decoder.Published(bitmap);
                if(Publish(bitmap,decoder.OutputBytes,decoder.Format,ms))return;
            }
        }
        finally
        {
            activity.BeginStop();
            // Transport and decoder own separate native contexts and runtime
            // leases. Cancel input first, release the codec on its owner, and
            // join the producer before disposing its queue/token. A stalled
            // avformat_close_input must not keep the codec alive unnecessarily.
            CameraNativeActivity.Finish(stop.Cancel,()=>
            {
                activity.SetDecoder("decoder release begin");
                ownedDecoder?.Dispose();
                activity.SetDecoder("decoder release complete");
            },producer,activity);
        }
    }

    // Public prefixes only. Pointer-size and layout checks also run without FFmpeg.
    [StructLayout(LayoutKind.Sequential)]
    private struct FormatPrefix
    {
        public nint Class,Input,Output,Private,Io;
        public int ContextFlags;public uint StreamCount;public nint Streams;
        public uint StreamGroupCount;public nint StreamGroups;public uint ChapterCount;public nint Chapters,Url;
        public long Start,Duration,BitRate;public uint PacketSize;public int MaxDelay,Flags;
        public long ProbeSize,AnalyzeDuration;public nint Key;public int KeyLength;public uint ProgramCount;public nint Programs;
        public int VideoCodec,AudioCodec,SubtitleCodec,DataCodec;public nint Metadata;public long StartRealtime;
        public int FpsProbe,ErrorRecognition;public nint Interrupt,Opaque;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct StreamPrefix {public nint Class;public int Index,Id;public nint Parameters,Private;public int TimeNum,TimeDen;}
    [StructLayout(LayoutKind.Sequential)]
    private struct ParametersPrefix {public int Type,Codec;public uint Tag;public nint Extra;public int ExtraSize;public nint CodedSideData;public int CodedSideDataCount,Format;public long BitRate;public int BitsCoded,BitsRaw,Profile,Level,Width,Height;}
    [StructLayout(LayoutKind.Sequential)]
    private struct PacketPrefix {public nint Buffer;public long Pts,Dts;public nint Data;public int Size,Stream,Flags;}
    private const int Exit=-1414092869, Again=-11;
    private static NetworkCameraException Fail(NetworkCameraState state,string stage,int code=0)=>new(state,$"libavformat / {stage} / {code}");
    private static unsafe long Timestamp(long pts,int num,int den,long fallback)
    {
        if(pts==long.MinValue||num<=0||den<=0)return fallback;
        Int128 ticks=(Int128)pts*num*10_000_000/den;
        return ticks<long.MinValue||ticks>long.MaxValue?fallback:(long)ticks;
    }
    internal static unsafe void VerifyLayout()
    {
        if(IntPtr.Size!=8||sizeof(FormatPrefix)!=232||Marshal.OffsetOf<FormatPrefix>(nameof(FormatPrefix.Streams)).ToInt64()!=48||
            Marshal.OffsetOf<FormatPrefix>(nameof(FormatPrefix.ProbeSize)).ToInt64()!=136||Marshal.OffsetOf<FormatPrefix>(nameof(FormatPrefix.Interrupt)).ToInt64()!=216||
            sizeof(StreamPrefix)!=40||sizeof(ParametersPrefix)!=80||Marshal.OffsetOf<ParametersPrefix>(nameof(ParametersPrefix.Width)).ToInt64()!=72||Marshal.OffsetOf<PacketPrefix>(nameof(PacketPrefix.Stream)).ToInt64()!=36)
            throw new InvalidDataException("FFmpeg format ABI layout");
        if(Timestamp(90000,1,90000,0)!=10_000_000||Timestamp(long.MinValue,1,90000,123)!=123||Timestamp(long.MaxValue,int.MaxValue,1,42)!=42)
            throw new InvalidDataException("FFmpeg demux timestamp");
    }
    // Run in the existing isolated FFmpeg validation worker before accepting DLLs.
    internal static unsafe void VerifyRuntime(FfmpegRuntime runtime)
    {
        VerifyLayout();nint f=runtime.Format;
        var alloc=(delegate* unmanaged[Cdecl]<nint>)NativeLibrary.GetExport(f,"avformat_alloc_context");
        var free=(delegate* unmanaged[Cdecl]<nint,void>)NativeLibrary.GetExport(f,"avformat_free_context");
        var stream=(delegate* unmanaged[Cdecl]<nint,nint,nint>)NativeLibrary.GetExport(f,"avformat_new_stream");
        var opt=(delegate* unmanaged[Cdecl]<nint,byte*,long,int,int>)NativeLibrary.GetExport(runtime.Util,"av_opt_set_int");
        nint ctx=alloc();if(ctx==0)throw new InvalidDataException("FFmpeg format allocation");
        try
        {
            var c=(FormatPrefix*)ctx;
            fixed(byte* key="probesize\0"u8)if(opt(ctx,key,123456,0)<0||c->ProbeSize!=123456)throw new InvalidDataException("FFmpeg format option layout");
            nint s=stream(ctx,0);
            if(s==0||c->StreamCount!=1||c->Streams==0||*(nint*)c->Streams!=s||((StreamPrefix*)s)->Index!=0||((StreamPrefix*)s)->Parameters==0)
                throw new InvalidDataException("FFmpeg stream layout");
            foreach(string name in new[]{"avformat_open_input","avformat_find_stream_info","av_read_frame","avformat_close_input","av_find_input_format","avio_enum_protocols","avformat_configuration"})NativeLibrary.GetExport(f,name);
            var find=(delegate* unmanaged[Cdecl]<byte*,nint>)NativeLibrary.GetExport(f,"av_find_input_format");
            fixed(byte* name="rtsp\0"u8)if(find(name)==0)throw new InvalidDataException("FFmpeg RTSP demuxer missing");
            fixed(byte* name="mpegts\0"u8)if(find(name)==0)throw new InvalidDataException("FFmpeg MPEG-TS demuxer missing");
            fixed(byte* name="mpjpeg\0"u8)if(find(name)==0)throw new InvalidDataException("FFmpeg MJPEG demuxer missing");
            fixed(byte* name="jpeg_pipe\0"u8)if(find(name)==0)throw new InvalidDataException("FFmpeg JPEG demuxer missing");
            var protocols=new HashSet<string>(StringComparer.Ordinal);
            var enumerate=(delegate* unmanaged[Cdecl]<nint*,int,nint>)NativeLibrary.GetExport(f,"avio_enum_protocols");
            nint opaque=0,value;while((value=enumerate(&opaque,0))!=0)protocols.Add(Marshal.PtrToStringUTF8(value)??"");
            foreach(string required in new[]{"http","https","tls","tcp","udp","rtp","srt"})
                if(!protocols.Contains(required))throw new InvalidDataException("FFmpeg input protocol missing: "+required);
        }
        finally{free(ctx);}
    }
    private sealed unsafe class Input:IDisposable
    {
        private readonly FfmpegRuntime _runtime;
        private readonly NetworkCameraProfile _p;
        private readonly CameraNativeActivity _activity;
        private readonly bool _tls,_rtsp;
        private byte[]? _expectedUrl;
        private bool _redirected;
        internal bool IsSnapshot{get;private set;}
        private readonly CancellationToken _ct;
        private nint _ctx,_packet,_options;
        private GCHandle _handle;private bool _opened;
        private long _deadline;
        private readonly delegate* unmanaged[Cdecl]<nint*,void> _close,_freePacket,_freeDict;
        private readonly delegate* unmanaged[Cdecl]<nint,void> _freeContext,_unref;
        private readonly delegate* unmanaged[Cdecl]<nint,nint,int> _read;
        private readonly delegate* unmanaged[Cdecl]<nint*,byte*,byte*,int,int> _dictSet;
        private static nint Get(nint lib,string name)=>NativeLibrary.GetExport(lib,name);
        internal Input(NetworkCameraProfile p,Uri uri,CancellationToken ct,CameraNativeActivity activity)
        {
            _p=p;_ct=ct;_activity=activity;_tls=uri.Scheme is "https" or "rtsps";_rtsp=uri.Scheme is "rtsp" or "rtsps";
            _ct.ThrowIfCancellationRequested();
            _activity.SetInput("load input runtime");
            _runtime=FfmpegRuntime.OpenInstalled();
            try
            {
                nint f=_runtime.Format,u=_runtime.Util,c=_runtime.Codec;
                _close=(delegate* unmanaged[Cdecl]<nint*,void>)Get(f,"avformat_close_input");
                _freeContext=(delegate* unmanaged[Cdecl]<nint,void>)Get(f,"avformat_free_context");
                _freePacket=(delegate* unmanaged[Cdecl]<nint*,void>)Get(c,"av_packet_free");
                _unref=(delegate* unmanaged[Cdecl]<nint,void>)Get(c,"av_packet_unref");
                _freeDict=(delegate* unmanaged[Cdecl]<nint*,void>)Get(u,"av_dict_free");
                _dictSet=(delegate* unmanaged[Cdecl]<nint*,byte*,byte*,int,int>)Get(u,"av_dict_set");
                _read=(delegate* unmanaged[Cdecl]<nint,nint,int>)Get(f,"av_read_frame");
                FfmpegDeviceTrace.Silence(u);
                _ctx=((delegate* unmanaged[Cdecl]<nint>)Get(f,"avformat_alloc_context"))();
                _packet=((delegate* unmanaged[Cdecl]<nint>)Get(c,"av_packet_alloc"))();
                if(_ctx==0||_packet==0)throw Fail(NetworkCameraState.VideoInitializationFailed,"allocation");
                _handle=GCHandle.Alloc(this);var context=(FormatPrefix*)_ctx;
                context->Interrupt=(nint)(delegate* unmanaged[Cdecl]<nint,int>)&Interrupt;
                context->Opaque=GCHandle.ToIntPtr(_handle);
                Set("max_streams","16");Set("probesize","524288");Set("analyzeduration","1000000");Set("codec_whitelist","h264,hevc,mjpeg");
                Set("rw_timeout",(p.TimeoutSeconds*1_000_000L).ToString(CultureInfo.InvariantCulture));
                string url=uri.AbsoluteUri;
                bool http=uri.Scheme is "http" or "https";
                string? demux=p.Srt?"mpegts":_rtsp?"rtsp":null;
                Set("format_whitelist",demux??"mpjpeg,mjpeg,jpeg_pipe");
                if(p.Srt)
                {
                    Set("protocol_whitelist","srt");
                    url=FormattableString.Invariant($"srt://{uri.Authority}?mode=caller&transtype=live&enforced_encryption=1&linger=0&latency={p.SrtLatencyMs*1000L}&connect_timeout={p.TimeoutSeconds*1000L}&timeout={p.TimeoutSeconds*1000000L}");
                    if(p.SrtEncrypted)Set("passphrase",p.SrtPassphrase);
                }
                else
                {
                    if(p.User.Length!=0)
                    {
                        string auth=Uri.EscapeDataString(p.User)+":"+Uri.EscapeDataString(p.Password);
                        if(auth.Length>511)throw Fail(NetworkCameraState.Unsupported,"encoded credentials too long");
                        url=uri.Scheme+"://"+auth+"@"+url[(uri.Scheme.Length+3)..];
                    }
                    if(http)
                    {
                        Set("protocol_whitelist",_tls?"https,tls,tcp":"http,tcp");
                        Set("max_redirects","0");Set("http_proxy","");Set("reconnect","0");
                        Set("headers","Cache-Control: no-cache, no-store\r\nAccept: image/jpeg, multipart/x-mixed-replace\r\n");
                    }
                    else
                    {
                        Set("protocol_whitelist",_tls?"tls,tcp":"tcp,udp,rtp");
                        Set("rtsp_transport",p.RtspUdp?"udp":"tcp");Set("allowed_media_types","video");
                        Set("timeout",(p.TimeoutSeconds*1_000_000L).ToString(CultureInfo.InvariantCulture));
                    }
                    if(_tls)
                    {
                        Set("tls_verify","1");Set("verifyhost",uri.IdnHost);
                        if(p.CaFile.Length!=0)
                        {
                            string config=Marshal.PtrToStringUTF8(((delegate* unmanaged[Cdecl]<nint>)Get(f,"avformat_configuration"))())??"";
                            if(!config.Contains("--enable-openssl",StringComparison.Ordinal)&&!config.Contains("--enable-gnutls",StringComparison.Ordinal))
                                throw Fail(NetworkCameraState.Certificate,"runtime CA-file backend not established");
                            Set("ca_file",p.CaFile);
                        }
                    }
                }
                var find=(delegate* unmanaged[Cdecl]<byte*,nint>)Get(f,"av_find_input_format");
                nint format=0;
                if(demux is not null)
                {
                    var name=Encoding.ASCII.GetBytes(demux+"\0");fixed(byte* n=name)format=find(n);
                    if(format==0)throw Fail(NetworkCameraState.DecoderMissing,"demuxer unavailable");
                }
                var open=(delegate* unmanaged[Cdecl]<nint*,byte*,nint,nint*,int>)Get(f,"avformat_open_input");
                byte[] utf8=Encoding.UTF8.GetBytes(url+"\0");int rc;
                // RTSP redirects update AVFormatContext.url. Interrupt network operations
                // on a changed URL and check again before accepting any packets.
                if(_rtsp)_expectedUrl=(byte[])utf8.Clone();
                try
                {
                    _ct.ThrowIfCancellationRequested();_activity.SetInput("avformat_open_input");
                    ResetDeadline();fixed(byte* addr=utf8)fixed(nint* ctx=&_ctx,opts=&_options)rc=open(ctx,addr,format,opts);
                }
                finally{CryptographicOperations.ZeroMemory(utf8);}
                _opened=rc>=0;
                if(_opened&&_rtsp&&!SameRtspUrl())_redirected=true;
                Check(rc,"open");
                if(http)RequireConsumed("max_redirects");
                if(_tls){RequireConsumed("tls_verify",NetworkCameraState.Certificate);RequireConsumed("verifyhost",NetworkCameraState.Certificate);if(p.CaFile.Length!=0)RequireConsumed("ca_file",NetworkCameraState.Certificate);}
                if(http)
                {
                    nint actual=((FormatPrefix*)_ctx)->Input;
                    fixed(byte* name="jpeg_pipe\0"u8)IsSnapshot=actual==find(name);
                    fixed(byte* name="mjpeg\0"u8)IsSnapshot|=actual==find(name);
                }
                if(p.SrtEncrypted)
                {
                    // An unused secret option must never be mistaken for an encrypted connection.
                    RequireConsumed("passphrase",NetworkCameraState.Authentication);
                }
                // RTSP has its stream parameters from SDP. TS may need a bounded
                // probe to discover PAT/PMT; retain the packets from probing.
                if(p.Srt)
                {
                    _ct.ThrowIfCancellationRequested();_activity.SetInput("avformat_find_stream_info");
                    ResetDeadline();rc=((delegate* unmanaged[Cdecl]<nint,nint,int>)Get(f,"avformat_find_stream_info"))(_ctx,0);
                    Check(rc,"stream info");
                }
            }
            catch{Dispose();throw;}
        }
        private void RequireConsumed(string name,NetworkCameraState state=NetworkCameraState.Unsupported)
        {
            var get=(delegate* unmanaged[Cdecl]<nint,byte*,nint,int,nint>)Get(_runtime.Util,"av_dict_get");
            byte[] key=Encoding.ASCII.GetBytes(name+"\0");
            fixed(byte* p=key)if(get(_options,p,0,0)!=0)throw Fail(state,"required input option not consumed: "+name);
        }
        private bool SameRtspUrl()
        {
            if(_expectedUrl is not { } expected||_ctx==0)return true;
            byte* actual=(byte*)((FormatPrefix*)_ctx)->Url;
            if(actual==null||*actual==0)return !_opened;
            for(int i=0;i<expected.Length;i++)if(actual[i]!=expected[i])return false;
            return true;
        }
        private void Set(string key,string value)
        {
            byte[] k=Encoding.ASCII.GetBytes(key+"\0"),v=Encoding.UTF8.GetBytes(value+"\0");
            try{fixed(byte* a=k,b=v)fixed(nint* dict=&_options)if(_dictSet(dict,a,b,0)<0)throw Fail(NetworkCameraState.VideoInitializationFailed,"input option");}
            finally{CryptographicOperations.ZeroMemory(v);}
        }
        private void ResetDeadline()=>Volatile.Write(ref _deadline,Environment.TickCount64+_p.TimeoutSeconds*1000L);
        private bool Interrupted=>_ct.IsCancellationRequested||Environment.TickCount64>=Volatile.Read(ref _deadline);
        [UnmanagedCallersOnly(CallConvs=new[]{typeof(CallConvCdecl)})]
        private static int Interrupt(nint opaque)
        {
            try
            {
                var self=(Input)GCHandle.FromIntPtr(opaque).Target!;
                if(self.Interrupted)return 1;
                if(self._rtsp&&!self.SameRtspUrl()){self._redirected=true;return 1;}
                return 0;
            }
            catch{return 1;}
        }
        private void Check(int code,string stage)
        {
            _ct.ThrowIfCancellationRequested();
            if(_redirected)throw Fail(_tls?NetworkCameraState.Certificate:NetworkCameraState.Unsupported,"RTSP redirect rejected");
            if(Interrupted||code==Exit)throw Fail(NetworkCameraState.Timeout,stage,code);
            if(code<0)throw Fail(code==-825242872||code==-858797304?NetworkCameraState.Authentication:_tls&&stage=="open"?NetworkCameraState.Certificate:NetworkCameraState.Error,stage,code);
        }
        private StreamPrefix* SelectStream(out string codec)
        {
            var format=(FormatPrefix*)_ctx;
            if(format->StreamCount>16||format->Streams==0)throw Fail(NetworkCameraState.Unsupported,"stream count");
            var name=(delegate* unmanaged[Cdecl]<int,nint>)Get(_runtime.Codec,"avcodec_get_name");
            for(int i=0;i<(int)format->StreamCount;i++)
            {
                var stream=(StreamPrefix*)((nint*)format->Streams)[i];if(stream==null||stream->Parameters==0)continue;
                var par=(ParametersPrefix*)stream->Parameters;if(par->Type!=0)continue;
                codec=Marshal.PtrToStringUTF8(name(par->Codec)) switch{"h264"=>"H264","hevc"=>"H265","mjpeg"=>"MJPEG",_=>""};
                if(codec.Length!=0)return stream;
            }
            throw Fail(NetworkCameraState.Unsupported,"no supported video stream");
        }
        internal void Receive(VideoAccessUnitQueue queue,Action<string>? diagnostic)
        {
            _activity.SetInput("select video stream");
            _ct.ThrowIfCancellationRequested();
            var stream=SelectStream(out string codec);int index=stream->Index,timeNum=stream->TimeNum,timeDen=stream->TimeDen;
            byte[][] headers=[];bool hevc=codec=="H265",jpeg=codec=="MJPEG";
            try
            {
                var par=(ParametersPrefix*)stream->Parameters;
                if(!jpeg&&par->ExtraSize>0)
                {
                    if(par->Extra==0||par->ExtraSize>65536)throw Fail(NetworkCameraState.Unsupported,"codec parameters");
                    byte[] extra=new ReadOnlySpan<byte>((void*)par->Extra,par->ExtraSize).ToArray();
                    try{VideoNalUnits.UpdateHeaders(codec,AnnexBUnits.Split(extra).ToArray(),ref headers);}
                    finally{CryptographicOperations.ZeroMemory(extra);}
                }
                diagnostic?.Invoke("AVFORMAT connected / "+codec+FormattableString.Invariant($" / source format {par->Format} / raw bits {par->BitsRaw}"));
                long lastVideo=Environment.TickCount64;
                while(true)
                {
                    _ct.ThrowIfCancellationRequested();
                    if(Environment.TickCount64-lastVideo>=_p.TimeoutSeconds*1000L)throw Fail(NetworkCameraState.Timeout,"no video packets");
                    _activity.SetInput("av_read_frame");
                    ResetDeadline();int rc=_read(_ctx,_packet);
                    _activity.SetInput("process compressed packet");
                    try
                    {
                        if(rc==-541478725){Check(0,"read");return;}
                        if(rc==Again){Check(0,"read");if(_ct.WaitHandle.WaitOne(2))_ct.ThrowIfCancellationRequested();continue;}
                        if(_rtsp&&!SameRtspUrl())_redirected=true;
                        Check(rc,"read");
                        var packet=(PacketPrefix*)_packet;
                        if(packet->Stream!=index)continue;
                        if((packet->Flags&2)!=0){queue.Gap();continue;}
                        if(packet->Size<=0||packet->Size>NetworkCameraSource.MaxFrameBytes||packet->Data==0)throw Fail(NetworkCameraState.Unsupported,"packet size");
                        long now=Environment.TickCount64;lastVideo=now;
                        byte[]? bytes=new ReadOnlySpan<byte>((void*)packet->Data,packet->Size).ToArray();
                        try
                        {
                            bool key=jpeg;
                            if(!jpeg)
                            {
                                var nals=AnnexBUnits.Split(bytes).ToArray();
                                if(nals.Length==0||nals.Any(n=>VideoNalUnits.NalType(n,hevc)<0)){queue.Gap();continue;}
                                VideoNalUnits.UpdateHeaders(codec,nals,ref headers);
                                key=nals.Any(n=>VideoNalUnits.RandomAccess(VideoNalUnits.NalType(n,hevc),hevc));
                                if(key)
                                {
                                    var types=nals.Select(n=>VideoNalUnits.NalType(n,hevc)).ToHashSet();
                                    if(headers.Any(h=>!types.Contains(VideoNalUnits.NalType(h,hevc))))
                                    {
                                        var complete=VideoNalUnits.Assemble(codec,nals,headers);
                                        CryptographicOperations.ZeroMemory(bytes);bytes=complete;
                                    }
                                }
                            }
                            long ticks=Timestamp(packet->Pts==long.MinValue?packet->Dts:packet->Pts,timeNum,timeDen,now*10000);
                            _ct.ThrowIfCancellationRequested();
                            var owned=bytes;bytes=null;
                            string? recovery=queue.Offer(codec,owned,ticks,now,key,takeOwnership:true,shape:(par->Width,par->Height,jpeg?8:par->BitsRaw));
                            if(recovery is not null)diagnostic?.Invoke("AVFORMAT RECOVERY "+recovery);
                        }
                        finally{if(bytes is not null)CryptographicOperations.ZeroMemory(bytes);}
                    }
                    finally{_unref(_packet);}
                }
            }
            finally{foreach(var h in headers)CryptographicOperations.ZeroMemory(h);}
        }
        public void Dispose()
        {
            // Never let RTSP teardown wait for a network timeout after cancellation.
            Volatile.Write(ref _deadline,0);
            _activity.SetInput("av_packet_free");
            if(_packet!=0)fixed(nint* p=&_packet)_freePacket(p);
            // The callback handle and runtime must outlive native close. SRT
            // cleanup can block inside libsrt even after the interrupt fires.
            _activity.SetInput(_opened?"avformat_close_input":"avformat_free_context");
            if(_ctx!=0){if(_opened)fixed(nint* p=&_ctx)_close(p);else{_freeContext(_ctx);_ctx=0;}}
            _activity.SetInput("free input options and callback");
            if(_options!=0)fixed(nint* p=&_options)_freeDict(p);
            if(_handle.IsAllocated)_handle.Free();if(_expectedUrl is not null)CryptographicOperations.ZeroMemory(_expectedUrl);
            _activity.SetInput("release input DLL lease");_runtime.Dispose();_activity.SetInput("input closed");
        }
    }
}
