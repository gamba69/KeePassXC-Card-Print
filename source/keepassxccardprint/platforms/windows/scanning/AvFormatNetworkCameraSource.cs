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
    internal static Task Run(NetworkCameraProfile p,Uri uri,Func<SKBitmap,int,string,double,double?,VideoFrameTiming,bool> emit,CancellationToken ct,Action<string>? streamCodec,Action<string>? diagnostic)
        =>CameraNativeActivity.Start(()=>RunOwned(p,uri,emit,ct,streamCodec,diagnostic));

    // The decode owner is a dedicated worker, not the UI or a pool worker.
    // Open, decode, GPU transfer and codec destruction stay on this owner.
    private static void RunOwned(NetworkCameraProfile p,Uri uri,Func<SKBitmap,int,string,double,double?,VideoFrameTiming,bool> emit,CancellationToken ct,Action<string>? streamCodec,Action<string>? diagnostic)
    {
        if(!p.UsesFfmpeg||!p.Validate(out _))throw new NetworkCameraException(NetworkCameraState.Unsupported);
        // A legacy fingerprint is not a CA. Require explicit migration in the camera editor.
        if(p.Pin.Length!=0)throw new NetworkCameraException(NetworkCameraState.Certificate,"Confirm the camera certificate again as local PEM trust (legacy fingerprint).");
        if(!NetworkFfmpegManager.IsReady)throw new NetworkCameraException(NetworkCameraState.DecoderMissing);
        ct.ThrowIfCancellationRequested();
        using var activity=new CameraNativeActivity(ct);
        // Continuous streams have an exclusive demux reader and an exclusive
        // codec/GPU owner. Only ref-counted compressed packets cross that boundary.
        // Snapshot polling remains synchronous and reuses its CPU decoder.
        using var polling=new SnapshotDecoder(LiveVideoSetup.Current.Value??new LiveVideoSetup.Session(),activity);
        while(true)
        {
            ct.ThrowIfCancellationRequested();long pollStarted=Environment.TickCount64;
            bool snapshot;
            using(var input=new Input(p,uri,ct,activity))
            {
                snapshot=input.IsSnapshot;
                if(input.Receive(polling,emit,streamCodec,diagnostic))return;
            }
            if(!snapshot)return;
            // The request and decode consume part of the polling period.
            int remaining=(int)Math.Max(0,1000L/p.OutputFps(10)-(Environment.TickCount64-pollStarted));
            if(remaining>0&&ct.WaitHandle.WaitOne(remaining))ct.ThrowIfCancellationRequested();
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
        DirectVideoClock.Verify();PacketPipe.Verify();
        if(Timestamp(90000,1,90000,0)!=10_000_000||Timestamp(long.MinValue,1,90000,123)!=123||Timestamp(long.MaxValue,int.MaxValue,1,42)!=42)
            throw new InvalidDataException("FFmpeg demux timestamp");
    }
    // Run in the existing isolated FFmpeg validation worker before accepting DLLs.
    internal static unsafe void VerifyRuntime(FfmpegRuntime runtime)
    {
        VerifyLayout();PacketHeaders.Verify(runtime.Codec);nint f=runtime.Format;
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
    // AVPacket references are independent of AVFormatContext after av_read_frame.
    // The queue never transfers an AVFrame or exposes a codec/device pointer.
    private sealed class PacketItem(nint packet,int size,bool key,bool disposable,long at,double readMs,Action<nint> free,long receivedTimestamp=0):IDisposable
    {
        private nint _packet=packet;
        internal nint Packet=>_packet;
        internal readonly int Size=size;
        internal readonly bool Key=key,Disposable=disposable;
        internal readonly long At=at;
        internal readonly long ReceivedTimestamp=receivedTimestamp;
        internal readonly double ReadMs=readMs;
        internal long Epoch;
        public void Dispose(){nint value=Interlocked.Exchange(ref _packet,0);if(value!=0)free(value);}
    }
    // Transfer the native reference (including side data) out of the demux
    // header, instead of cloning it. Only EMPTY packet headers are pooled.
    // The pool lives longer than both the reader and the queue.
    private sealed unsafe class PacketHeaders:IDisposable
    {
        private readonly object _gate=new();
        private readonly Stack<nint> _idle=new(50);
        private readonly delegate* unmanaged[Cdecl]<nint> _alloc;
        private readonly delegate* unmanaged[Cdecl]<nint,nint,void> _move;
        private readonly delegate* unmanaged[Cdecl]<nint,void> _unref;
        private readonly delegate* unmanaged[Cdecl]<nint*,void> _free;
        private bool _closed;
        internal readonly Action<nint> Release;
        internal PacketHeaders(nint codec)
        {
            _alloc=(delegate* unmanaged[Cdecl]<nint>)NativeLibrary.GetExport(codec,"av_packet_alloc");
            _move=(delegate* unmanaged[Cdecl]<nint,nint,void>)NativeLibrary.GetExport(codec,"av_packet_move_ref");
            _unref=(delegate* unmanaged[Cdecl]<nint,void>)NativeLibrary.GetExport(codec,"av_packet_unref");
            _free=(delegate* unmanaged[Cdecl]<nint*,void>)NativeLibrary.GetExport(codec,"av_packet_free");
            Release=Return;
        }
        internal nint MoveFrom(nint source)
        {
            nint header;
            lock(_gate)
            {
                if(_closed)throw new ObjectDisposedException(nameof(PacketHeaders));
                header=_idle.Count==0?0:_idle.Pop();
            }
            if(header==0){header=_alloc();if(header==0)throw new OutOfMemoryException();}
            _move(header,source);return header;
        }
        private void Return(nint packet)
        {
            _unref(packet); // drop payload and side data before caching the header
            lock(_gate)
            {
                if(!_closed&&_idle.Count<50){_idle.Push(packet);return;}
            }
            _free(&packet);
        }
        public void Dispose()
        {
            // Called after the reader has joined and the pipe is drained.
            // No new renter is permitted; even a late Return frees its header.
            lock(_gate)_closed=true;
            while(true)
            {
                nint packet;
                lock(_gate){if(_idle.Count==0)return;packet=_idle.Pop();}
                _free(&packet);
            }
        }
        internal static void Verify(nint codec)
        {
            using var pool=new PacketHeaders(codec);
            var create=(delegate* unmanaged[Cdecl]<nint,int,int>)NativeLibrary.GetExport(codec,"av_new_packet");
            nint source=pool._alloc();if(source==0)throw new OutOfMemoryException();
            try
            {
                if(create(source,8)<0)throw new InvalidDataException("Packet move fixture allocation");
                var input=(PacketPrefix*)source;var data=input->Data;input->Pts=123;input->Flags=1;
                var header=pool.MoveFrom(source);
                try
                {
                    var packet=(PacketPrefix*)header;
                    if(input->Buffer!=0||input->Data!=0||input->Size!=0||packet->Data!=data||packet->Size!=8||packet->Pts!=123||packet->Flags!=1)
                        throw new InvalidDataException("Packet move ownership");
                }
                finally{pool.Return(header);}
                if(create(source,4)<0)throw new InvalidDataException("Packet reuse fixture allocation");
                var reused=pool.MoveFrom(source);
                try{if(reused!=header||((PacketPrefix*)reused)->Size!=4)throw new InvalidDataException("Packet header reuse");}
                finally{pool.Return(reused);}
            }
            finally{pool._free(&source);}
        }
    }
    private sealed class PacketPipe:IDisposable
    {
        private const int CountLimit=48;
        private const long ByteLimit=32L*1024*1024,AgeLimit=750;
        private readonly object _gate=new();
        private Queue<PacketItem> _items=new(CountLimit);
        private readonly DirectVideoClock _clock=new();
        private long _bytes,_epoch,_ingress,_skipped,_lastAt;
        private bool _waitingKey=true,_complete;
        internal readonly record struct State(long Ingress,long Skipped,long LastAt,long Age,int Count,long Lag,double? Fps,bool Timeline,long Epoch);
        internal State Stats(long now)
        {
            lock(_gate)return new(_ingress,_skipped,_lastAt,_items.TryPeek(out var item)?Math.Max(0,now-item.At):0,_items.Count,_clock.RelativeLag,_clock.SourceFps,_clock.HasTimeline,_epoch);
        }
        // Detach a whole queue under the monitor, then release native AVBuffer
        // references outside it. Neither producer nor decoder waits for another
        // owner's packet destruction while acquiring the queue lock.
        private Queue<PacketItem>? ResetLocked()
        {
            Queue<PacketItem>? retired=null;
            if(_items.Count!=0)
            {
                var replacement=new Queue<PacketItem>(CountLimit);
                retired=_items;_items=replacement;_skipped+=retired.Count;
            }
            _bytes=0;_epoch++;_waitingKey=true;return retired;
        }
        private static void Release(Queue<PacketItem>? retired)
        {
            if(retired is null)return;
            while(retired.TryDequeue(out var item))item.Dispose();
        }
        internal void Corrupt(long now,long time)
        {
            Queue<PacketItem>? retired;
            lock(_gate){_ingress++;_lastAt=now;_clock.Observe(time,now);_skipped++;retired=ResetLocked();Monitor.PulseAll(_gate);}
            Release(retired);
        }
        internal void Offer(PacketItem item,long time)
        {
            Queue<PacketItem>? retired=null;bool accepted=false;
            try
            {
                lock(_gate)
                {
                    _ingress++;_lastAt=item.At;_clock.Observe(time,item.At);
                    if(_complete){_skipped++;return;}
                    bool pressure=_items.Count>=CountLimit||_bytes+item.Size>ByteLimit||
                        _items.TryPeek(out var oldest)&&item.At-oldest.At>AgeLimit;
                    if(pressure)
                    {
                        // Only a demuxer-proven disposable packet can be dropped
                        // without breaking the reference chain.
                        if(item.Disposable&&!item.Key){_skipped++;return;}
                        retired=ResetLocked();
                    }
                    if(item.Size>ByteLimit||_waitingKey&&!item.Key){_skipped++;return;}
                    _waitingKey=false;item.Epoch=_epoch;_items.Enqueue(item);_bytes+=item.Size;accepted=true;Monitor.Pulse(_gate);
                }
            }
            finally
            {
                try{Release(retired);}
                finally{if(!accepted)item.Dispose();}
            }
        }
        internal PacketItem? Take(CancellationToken ct)
        {
            lock(_gate)
            {
                ct.ThrowIfCancellationRequested();
                if(_items.Count==0&&!_complete)Monitor.Wait(_gate,30);
                ct.ThrowIfCancellationRequested();
                if(!_items.TryDequeue(out var item))return null;
                _bytes-=item.Size;return item;
            }
        }
        internal bool Current(long epoch){lock(_gate)return epoch==_epoch;}
        internal bool HasBacklog(int count){lock(_gate)return _items.Count>=count;}
        internal void Discard(PacketItem item,bool gap)
        {
            Queue<PacketItem>? retired=null;
            lock(_gate)
            {
                _skipped++;
                if(gap&&item.Epoch==_epoch)retired=ResetLocked();
            }
            Release(retired);
        }
        internal void Complete(){lock(_gate){_complete=true;Monitor.PulseAll(_gate);}}
        public void Dispose()
        {
            Queue<PacketItem>? retired;
            lock(_gate){_complete=true;retired=ResetLocked();Monitor.PulseAll(_gate);}
            Release(retired);
        }
        internal static void Verify()
        {
            using var pipe=new PacketPipe();int freed=0;
            PacketItem Item(int id,bool key,long at,bool disposable=false)=>new((nint)id,1024,key,disposable,at,0,_=>
            {
                if(Monitor.IsEntered(pipe._gate))throw new InvalidDataException("Packet release under queue monitor");
                freed++;
            });
            pipe.Offer(Item(1,false,0),0);
            pipe.Offer(Item(2,true,1),10000);
            using(var first=pipe.Take(CancellationToken.None)??throw new InvalidDataException("Packet queue initial key"))
            {
                if(first.Packet!=2||freed!=1)throw new InvalidDataException("Packet queue first key ownership");
                pipe.Offer(Item(3,false,2),20000);
                pipe.Offer(Item(4,false,900,true),9000000);
                if(!pipe.Current(first.Epoch)||freed!=2)throw new InvalidDataException("Disposable pressure must preserve dependency epoch");
                pipe.Offer(Item(5,false,901),9010000);
                if(pipe.Current(first.Epoch)||freed!=4)throw new InvalidDataException("Packet queue overflow recovery");
                pipe.Offer(Item(6,true,902),9020000);
                using var recovered=pipe.Take(CancellationToken.None)??throw new InvalidDataException("Packet queue recovery key");
                if(recovered.Packet!=6||recovered.Epoch==first.Epoch)throw new InvalidDataException("Packet queue recovery epoch");
            }
            pipe.Complete();pipe.Dispose();
            if(freed!=6||pipe.Stats(1000).Count!=0)throw new InvalidDataException("Packet queue exactly-once release");
        }
    }
    private sealed class SnapshotDecoder(LiveVideoSetup.Session setup,CameraNativeActivity activity):IDisposable
    {
        internal readonly LiveVideoSetup.Session Setup=setup;
        internal AvCodecVideoDecoder? Decoder;
        internal LiveVideoSetup.Configuration? Config;
        internal long Revision=-1,Ingress,Decoded,Skipped,NextReport;
        internal (int Width,int Height,int Bits) Shape;
        internal void Release()
        {
            var decoder=Decoder;Decoder=null;var config=Config;Config=null;
            if(decoder is null)return;
            activity.SetDecoder("snapshot decoder release");
            try{decoder.Dispose();}finally{Setup.Closed(config);activity.SetDecoder("decoder release complete");}
        }
        public void Dispose()=>Release();
    }
    private sealed unsafe class Input:IDisposable
    {
        private readonly FfmpegRuntime _runtime;
        private readonly NetworkCameraProfile _p;
        private readonly CameraNativeActivity _activity;
        private readonly bool _tls,_rtsp;
        private readonly long _packetTimeoutMs,_initialPacketTimeoutMs,_pictureTimeoutMs,_initialPictureTimeoutMs;
        private byte[]? _expectedUrl;
        private bool _redirected;
        internal bool IsSnapshot{get;private set;}
        private readonly CancellationToken _ct;
        private nint _ctx,_packet,_options;
        private GCHandle _handle;private bool _opened;
        private long _deadline;
        private int _readerStop;
        private readonly delegate* unmanaged[Cdecl]<nint*,void> _close,_freePacket,_freeDict;
        private readonly delegate* unmanaged[Cdecl]<nint,void> _freeContext,_unref;
        private readonly delegate* unmanaged[Cdecl]<nint,nint,int> _read;
        private readonly delegate* unmanaged[Cdecl]<nint*,byte*,byte*,int,int> _dictSet;
        private static nint Get(nint lib,string name)=>NativeLibrary.GetExport(lib,name);
        internal Input(NetworkCameraProfile p,Uri uri,CancellationToken ct,CameraNativeActivity activity)
        {
            _p=p;_ct=ct;_activity=activity;_tls=uri.Scheme is "https" or "rtsps";_rtsp=uri.Scheme is "rtsp" or "rtsps";
            _packetTimeoutMs=p.PacketTimeoutMs;_initialPacketTimeoutMs=p.InitialPacketTimeoutMs;
            _pictureTimeoutMs=p.PictureTimeoutMs;_initialPictureTimeoutMs=p.InitialPictureTimeoutMs;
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
                Set("rw_timeout",(_initialPacketTimeoutMs*1000L).ToString(CultureInfo.InvariantCulture));
                string url=uri.AbsoluteUri;
                bool http=uri.Scheme is "http" or "https";
                string? demux=p.Srt?"mpegts":_rtsp?"rtsp":null;
                Set("format_whitelist",demux??"mpjpeg,mjpeg,jpeg_pipe");
                if(p.Srt)
                {
                    Set("protocol_whitelist","srt");
                    url=FormattableString.Invariant($"srt://{uri.Authority}?mode=caller&transtype=live&enforced_encryption=1&linger=0&latency={p.SrtLatencyMs*1000L}&connect_timeout={p.TimeoutSeconds*1000L}&timeout={_initialPacketTimeoutMs*1000L}");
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
                        Set("timeout",(_initialPacketTimeoutMs*1000L).ToString(CultureInfo.InvariantCulture));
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
        private void ReadDeadline(long lastVideo,bool received)=>Volatile.Write(ref _deadline,lastVideo+(received?_packetTimeoutMs:_initialPacketTimeoutMs));
        private bool Interrupted=>_ct.IsCancellationRequested||Volatile.Read(ref _readerStop)!=0||Environment.TickCount64>=Volatile.Read(ref _deadline);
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
        private void ReadPackets(PacketPipe pipe,PacketHeaders headers,int index,string codec,int timeNum,int timeDen)
        {
            long lastVideo=Environment.TickCount64;bool receivedVideo=false;
            try
            {
                while(Volatile.Read(ref _readerStop)==0)
                {
                    _ct.ThrowIfCancellationRequested();
                    if(Environment.TickCount64-lastVideo>=(receivedVideo?_packetTimeoutMs:_initialPacketTimeoutMs))throw Fail(NetworkCameraState.Timeout,"no video packets");
                    _activity.SetInput("av_read_frame");ReadDeadline(lastVideo,receivedVideo);long start=Stopwatch.GetTimestamp();int rc=_read(_ctx,_packet);
                    long receivedTimestamp=Stopwatch.GetTimestamp();
                    double readMs=Stopwatch.GetElapsedTime(start,receivedTimestamp).TotalMilliseconds;
                    try
                    {
                        if(Volatile.Read(ref _readerStop)!=0)return;
                        if(rc==-541478725){Check(0,"read");return;}
                        if(rc==Again){Check(0,"read");if(_ct.WaitHandle.WaitOne(2))_ct.ThrowIfCancellationRequested();continue;}
                        if(_rtsp&&!SameRtspUrl())_redirected=true;
                        Check(rc,"read");var packet=(PacketPrefix*)_packet;
                        if(packet->Stream!=index)continue;
                        if(packet->Size<=0||packet->Size>NetworkCameraSource.MaxFrameBytes||packet->Data==0)throw Fail(NetworkCameraState.Unsupported,"packet size");
                        long now=Environment.TickCount64;lastVideo=now;receivedVideo=true;
                        long stamp=packet->Dts!=long.MinValue?packet->Dts:codec=="MJPEG"?packet->Pts:long.MinValue;
                        long time=Timestamp(stamp,timeNum,timeDen,long.MinValue);
                        if((packet->Flags&2)!=0){pipe.Corrupt(now,time);continue;}
                        // av_packet_move_ref empties the source. Read all metadata
                        // from the transferred packet, not the old demux header.
                        nint reference=headers.MoveFrom(_packet);
                        var moved=(PacketPrefix*)reference;
                        PacketItem item;
                        try{item=new PacketItem(reference,moved->Size,codec=="MJPEG"||(moved->Flags&1)!=0,(moved->Flags&16)!=0,now,readMs,headers.Release,receivedTimestamp);}
                        catch{headers.Release(reference);throw;}
                        pipe.Offer(item,time); // transfers ownership at entry, including rejection
                    }
                    finally{_unref(_packet);}
                }
            }
            finally{_activity.SetInput("reader complete");pipe.Complete();}
        }
        internal bool Receive(SnapshotDecoder polling,Func<SKBitmap,int,string,double,double?,VideoFrameTiming,bool> emit,Action<string>? streamCodec,Action<string>? diagnostic)
        {
            _activity.SetInput("select video stream");_ct.ThrowIfCancellationRequested();
            var stream=SelectStream(out string codec);int index=stream->Index;
            var par=(ParametersPrefix*)stream->Parameters;
            if(par->ExtraSize<0||par->ExtraSize>65536||par->ExtraSize!=0&&par->Extra==0)
                throw Fail(NetworkCameraState.Unsupported,"codec parameters");
            // AVCodecParameters already contains the codec and often its profile.
            // HEVC Main (1) is 8 bit and Main10 (2) is 10 bit; other profiles
            // remain unknown until the first decoded picture confirms the depth.
            int bits=codec=="MJPEG"?8:par->BitsRaw is 8 or 10?par->BitsRaw:
                codec=="H265"?(par->Profile switch{1=>8,2=>10,_=>0}):0;
            var shape=(Width:par->Width,Height:par->Height,Bits:bits);
            string observed=codec=="H265"&&bits==10?"Main10":codec;
            streamCodec?.Invoke(observed);
            diagnostic?.Invoke("AVFORMAT connected / "+observed+FormattableString.Invariant($" / source format {par->Format} / raw bits {par->BitsRaw}"));
            var setup=polling.Setup;
            bool reuseSnapshot=IsSnapshot&&codec=="MJPEG";
            AvCodecVideoDecoder? decoder=null;LiveVideoSetup.Configuration? active=null;long revision=-1;
            bool opened=false,keepSnapshot=false;
            if(reuseSnapshot)
            {
                decoder=polling.Decoder;active=polling.Config;revision=polling.Revision;opened=decoder is not null;
                if(polling.Shape.Width>0)shape=polling.Shape;
                polling.Decoder=null;polling.Config=null; // transfer exclusive ownership to this call
            }
            else polling.Release();
            long ingress=reuseSnapshot?polling.Ingress:0,decoded=reuseSnapshot?polling.Decoded:0,skipped=reuseSnapshot?polling.Skipped:0;
            long nextReport=reuseSnapshot?polling.NextReport:0,lastVideo=Environment.TickCount64,lastPicture=lastVideo;
            bool receivedVideo=false,receivedPicture=false;
            bool waitingForKey=codec!="MJPEG";
            var pacer=new DirectVideoClock.Pacer(_p.Fps);
            var arrivals=new VideoPacketArrivals();object timeline=new();
            int presentationNum=stream->TimeNum,presentationDen=stream->TimeDen;
            // Dispose in reverse order: queue (all outstanding packet leases),
            // then the empty-header pool, then the owning input/runtime.
            using var headers=reuseSnapshot?null:new PacketHeaders(_runtime.Codec);
            using var pipe=reuseSnapshot?null:new PacketPipe();
            Task? reader=null;long epoch=-1,lastPressureOutput=-1;
            nint parameters=stream->Parameters,ownedParameters=0;
            var freeParameters=(delegate* unmanaged[Cdecl]<nint*,void>)Get(_runtime.Codec,"avcodec_parameters_free");
            string label="libavformat / "+_p.ProtocolLabel;string decoderLabel="",outputLabel="";
            void Report(long now)
            {
                if(now<nextReport)return;
                nextReport=now+500;
                var stats=pipe?.Stats(now);
                if(stats is { } live){ingress=live.Ingress;skipped=live.Skipped;}
                long lag=stats is { } q?Math.Max(q.Age,q.Timeline?q.Lag:0):0;
                setup.Observe(ingress,skipped,lag,opened?active?.Readback??"":"",stats?.Fps,stats.HasValue);
                if(NetworkCameraSource.CollectDiagnostics)diagnostic?.Invoke(FormattableString.Invariant($"AVFORMAT PIPE ingress {ingress} / decoded {decoded} / skipped {skipped} / queued {stats?.Count??0} / age {stats?.Age??0} ms / source FPS {stats?.Fps?.ToString("F1",CultureInfo.InvariantCulture)??"unknown"} / relative lag {lag} ms"));
            }
            void ReleaseDecoder()
            {
                arrivals.Clear();
                var previous=decoder;decoder=null;var previousConfig=active;active=null;opened=false;decoderLabel="";
                _activity.SetDecoder("decoder release begin");
                try{previous?.Dispose();}
                finally{setup.Closed(previousConfig);_activity.SetDecoder("decoder release complete");}
            }
            try
            {
                if(pipe is not null)
                {
                    // Copy stream parameters before the reader starts: demuxers may
                    // update AVStream while reading. Decoder sees an independent copy.
                    var alloc=(delegate* unmanaged[Cdecl]<nint>)Get(_runtime.Codec,"avcodec_parameters_alloc");
                    var copy=(delegate* unmanaged[Cdecl]<nint,nint,int>)Get(_runtime.Codec,"avcodec_parameters_copy");
                    ownedParameters=alloc();if(ownedParameters==0||copy(ownedParameters,parameters)<0)throw Fail(NetworkCameraState.VideoInitializationFailed,"parameter copy");
                    parameters=ownedParameters;int num=stream->TimeNum,den=stream->TimeDen;
                    reader=CameraNativeActivity.Start(()=>ReadPackets(pipe,headers!,index,codec,num,den));
                }
                while(true)
                {
                    _ct.ThrowIfCancellationRequested();long now=Environment.TickCount64;
                    if(pipe is not null)
                    {
                        if(reader!.IsFaulted)reader.GetAwaiter().GetResult();
                        var stats=pipe.Stats(now);if(stats.LastAt!=0){lastVideo=stats.LastAt;receivedVideo=true;}
                        Report(now);
                    }
                    if(now-lastVideo>=(receivedVideo?_packetTimeoutMs:_initialPacketTimeoutMs))throw Fail(NetworkCameraState.Timeout,"no video packets");
                    if(now-lastPicture>=(receivedPicture?_pictureTimeoutMs:_initialPictureTimeoutMs))
                    {
                        if(!setup.NoOutput(active,out bool advanced))throw Fail(NetworkCameraState.Timeout,"no decoded picture");
                        if(advanced){ReleaseDecoder();waitingForKey=codec!="MJPEG";}
                        lastPicture=now;
                    }
                    PacketItem? item=null;nint nativePacket=_packet;double receiveMs=0;int rc=0;long receivedTimestamp=0;
                    if(pipe is not null)
                    {
                        _activity.SetDecoder("native packet queue wait");item=pipe.Take(_ct);
                        if(item is null){if(reader!.IsCompleted){reader.GetAwaiter().GetResult();return false;}continue;}
                        nativePacket=item.Packet;receiveMs=item.ReadMs;receivedTimestamp=item.ReceivedTimestamp;
                    }
                    else
                    {
                        _activity.SetInput("av_read_frame");ReadDeadline(lastVideo,receivedVideo);long readStarted=Stopwatch.GetTimestamp();rc=_read(_ctx,_packet);
                        receivedTimestamp=Stopwatch.GetTimestamp();
                        receiveMs=Stopwatch.GetElapsedTime(readStarted,receivedTimestamp).TotalMilliseconds;
                    }
                    try
                    {
                        if(pipe is null)
                        {
                            if(rc==-541478725){Check(0,"read");return false;}
                            if(rc==Again){Check(0,"read");if(_ct.WaitHandle.WaitOne(2))_ct.ThrowIfCancellationRequested();continue;}
                            if(_rtsp&&!SameRtspUrl())_redirected=true;
                            Check(rc,"read");
                        }
                        var packet=(PacketPrefix*)nativePacket;
                        if(packet->Stream!=index)continue;
                        if(packet->Size<=0||packet->Size>NetworkCameraSource.MaxFrameBytes||packet->Data==0)throw Fail(NetworkCameraState.Unsupported,"packet size");
                        now=Environment.TickCount64;
                        if(pipe is null){lastVideo=now;receivedVideo=true;ingress++;Report(now);}
                        if(item is not null)
                        {
                            if(!pipe!.Current(item.Epoch)){pipe.Discard(item,false);continue;}
                            if(epoch!=item.Epoch)
                            {
                                if(epoch>=0){setup.Discontinuity(active);ReleaseDecoder();timeline=new object();}
                                epoch=item.Epoch;waitingForKey=codec!="MJPEG";
                            }
                            long age=Math.Max(0,now-item.At);
                            if(age>=250&&item.Disposable&&!item.Key){pipe.Discard(item,false);continue;}
                            if(age>750&&!item.Key){pipe.Discard(item,true);continue;}
                        }
                        if((packet->Flags&2)!=0){skipped++;setup.Discontinuity(active);ReleaseDecoder();waitingForKey=codec!="MJPEG";continue;}
                        bool key=codec=="MJPEG"||(packet->Flags&1)!=0;
                        if(waitingForKey&&!key){if(item is not null)pipe!.Discard(item,false);else if(skipped>0)skipped++;continue;}
                        if(key)
                        {
                            var (wanted,requestedRevision)=setup.AtKey(observed,shape);
                            if(decoder is null||active!=wanted||revision!=requestedRevision)
                            {
                                ReleaseDecoder();_ct.ThrowIfCancellationRequested();
                                active=wanted;revision=requestedRevision;
                                try
                                {
                                    var candidate=setup.Candidate(wanted)??throw Fail(NetworkCameraState.VideoInitializationFailed,"decoder unavailable");
                                    _activity.SetDecoder("create packet decoder");
                                    decoder=new AvCodecVideoDecoder(candidate.Adapter,wanted.Cpu,candidate.Interface,directPackets:true);
                                    waitingForKey=false; // native open is acknowledged only after send/receive succeeds
                                }
                                catch(NetworkCameraException ex)
                                {
                                    bool recover=setup.Failed(wanted,ex.Detail);ReleaseDecoder();waitingForKey=codec!="MJPEG";
                                    if(!recover)throw;continue;
                                }
                            }
                        }
                        if(decoder is null||active is null)continue;
                        _ct.ThrowIfCancellationRequested();
                        SKBitmap? bitmap=null;
                        long start=Stopwatch.GetTimestamp();
                        now=Environment.TickCount64; // decoder creation may have consumed a GOP
                        try
                        {
                            if(item is not null&&!pipe!.Current(item.Epoch)){pipe.Discard(item,false);continue;}
                            // Do not materialize old images while recovering; preserve reference decode.
                            bool fresh=item is null||now-item.At<=LiveVideoTiming.PreviewMaxAgeMs;
                            // Reserve the decode budget for reference pictures while
                            // catching up; expensive download/scale at most 10 Hz.
                            bool pressure=item is not null&&now-item.At>=100&&pipe!.HasBacklog(3);
                            bool due=fresh&&pacer.Due(now)&&(!pressure||lastPressureOutput<0||now-lastPressureOutput>=100);
                            arrivals.Add(packet->Pts,receivedTimestamp);
                            bitmap=decoder.DecodeNativePacket(codec,nativePacket,parameters,reuseSnapshot||due,_ct);
                        }
                        catch(NetworkCameraException ex) when(ex.State is NetworkCameraState.VideoInitializationFailed or NetworkCameraState.VideoDecodeFailed or NetworkCameraState.SystemCodecMissing)
                        {
                            bool recover=setup.Failed(active,ex.Detail);ReleaseDecoder();waitingForKey=codec!="MJPEG";
                            if(!recover)throw;continue;
                        }
                        double ms=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        try
                        {
                            if(!opened){setup.Opened(active);opened=true;}
                            int pictures=decoder.LastPictures;decoded+=pictures;setup.Decoded(active,revision,pictures);
                            if(pictures>0){lastPicture=Environment.TickCount64;receivedPicture=true;}
                            var actual=decoder.DirectShape;
                            if(pictures>0&&actual.Width>0&&actual.Height>0&&actual.Bits is 8 or 10)
                            {
                                bool changed=shape!=actual;
                                shape=actual;string next=codec=="H265"&&actual.Bits==10?"Main10":codec;
                                if(observed!=next){changed=true;observed=next;streamCodec?.Invoke(observed);}
                                // Confirm the provisional selection immediately, not one GOP later.
                                // A genuinely different decoder is still opened only at a key AU.
                                if(changed)setup.ConfirmShape(observed,actual);
                            }
                            _ct.ThrowIfCancellationRequested();
                            if(bitmap is null)continue;
                            now=Environment.TickCount64;
                            if(item is not null&&(!pipe!.Current(item.Epoch)||!LiveVideoTiming.PreviewFresh(item.At,now)))continue;
                            // Once admitted, deliver the selected frame; do not apply a second
                            // wall-clock limiter after paying the conversion cost.
                            if(!setup.Published(active,revision,decoder.OutputMetricToken,bitmap))continue;
                            if(!reuseSnapshot){pacer.Delivered(now);lastPressureOutput=now;}
                            if(decoderLabel!=decoder.Format){decoderLabel=decoder.Format;outputLabel=label+" / "+decoderLabel;}
                            long? arrival=arrivals.Take(decoder.OutputTime);
                            long pts=Timestamp(decoder.OutputTime??long.MinValue,presentationNum,presentationDen,long.MinValue);
                            var timing=new VideoFrameTiming(arrival,!reuseSnapshot&&pts!=long.MinValue?pts:null,timeline);
                            var owned=bitmap;bitmap=null; // emit owns the image even if it throws
                            if(emit(owned,packet->Size,outputLabel,receiveMs,ms,timing))return true;
                            if(reuseSnapshot){keepSnapshot=true;return false;} // exactly one picture per HTTP poll
                        }
                        finally{if(bitmap is not null)ScannerPixels.ClearAndDispose(bitmap);}
                    }
                    finally{if(item is not null)item.Dispose();else _unref(_packet);}
                }
            }
            finally
            {
                if(keepSnapshot&&decoder is not null&&opened&&!_ct.IsCancellationRequested)
                {
                    // AVCodecParameters were copied by avcodec_parameters_to_context.
                    // The CPU JPEG decoder can safely survive the closed HTTP input.
                    polling.Decoder=decoder;polling.Config=active;polling.Revision=revision;polling.Shape=shape;
                    polling.Ingress=ingress;polling.Decoded=decoded;polling.Skipped=skipped;polling.NextReport=nextReport;
                    decoder=null;active=null;
                }
                else
                {
                    // Signal the interrupt before freeing the codec. Input context,
                    // callback GCHandle and runtime remain alive until reader exits.
                    Volatile.Write(ref _readerStop,1);
                    try{ReleaseDecoder();}
                    finally
                    {
                        try{if(reader is not null)reader.GetAwaiter().GetResult();}
                        catch when(reader is {IsFaulted:true} or {IsCanceled:true}){}
                        finally{if(ownedParameters!=0)freeParameters(&ownedParameters);}
                    }
                }
            }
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
