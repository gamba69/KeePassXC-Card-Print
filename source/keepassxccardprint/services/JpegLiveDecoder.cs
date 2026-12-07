using System.Diagnostics;
using System.Security.Cryptography;
using SkiaSharp;

namespace KeePassXCCardPrint.Services;

// The transport owner is the only publisher. Workers never touch the camera,
// its queue or the session selection. Each worker owns one independent codec.
internal sealed class JpegLiveDecoder : IDisposable
{
    private readonly LiveVideoSetup.Session _setup=LiveVideoSetup.Current.Value??new LiveVideoSetup.Session();
    private LiveVideoSetup.Configuration? _config;
    private AvCodecVideoDecoder?[] _workers=[];
    private readonly Queue<Job> _jobs=new();
    private readonly SortedDictionary<long,Input> _nativePending=new();
    private Picture? _ready;
    private long _revision=-1,_sequence,_dropped;
    internal long QueueAge {get;set;}
    internal bool HasPending=>_ready is not null||_jobs.Count>0;
    private sealed record Input(int Bytes,long At,double ReceiveMs,(int Width,int Height,int Bits) Shape,long? Window);
    internal sealed record Picture(SKBitmap Bitmap,int Bytes,long At,double ReceiveMs,double DecodeMs,string Format,long Revision,long? Window);
    private sealed record Job(int Worker,long At,Task<Picture> Work);
    private long PendingAge(long now)
    {
        long age=0;
        if(_jobs.TryPeek(out var head))age=Math.Max(age,now-head.At);
        if(_nativePending.Count>0)age=Math.Max(age,now-_nativePending.First().Value.At);
        if(_ready is { } ready)age=Math.Max(age,now-ready.At);
        return age;
    }
    internal void DiscardInput()=>_dropped++;

    // Read only SOF geometry; do not decode the picture twice or allocate a
    // second compressed buffer. Support ordinary 8-bit baseline/progressive
    // JPEG and reject invalid segment lengths before opening a decoder.
    internal static bool TryShape(ReadOnlySpan<byte> bytes,out (int Width,int Height,int Bits) shape)
    {
        shape=default;
        if(bytes.Length is <4 or >NetworkCameraSource.MaxFrameBytes||bytes[0]!=0xff||bytes[1]!=0xd8||bytes[^2]!=0xff||bytes[^1]!=0xd9)return false;
        int at=2;
        while(at<bytes.Length-1)
        {
            if(bytes[at++]!=0xff)return false;
            while(at<bytes.Length&&bytes[at]==0xff)at++;
            if(at>=bytes.Length)return false;
            int marker=bytes[at++];
            if(marker is 0xda or 0xd9 or 0x00 or 0xd8)return false;
            if(marker==0x01||marker is >=0xd0 and <=0xd7)continue;
            if(at>bytes.Length-2)return false;
            int len=(bytes[at]<<8)|bytes[at+1];
            if(len<2||len>bytes.Length-at)return false;
            if(marker is 0xc0 or 0xc1 or 0xc2)
            {
                if(len<8)return false;
                int bits=bytes[at+2],h=(bytes[at+3]<<8)|bytes[at+4],w=(bytes[at+5]<<8)|bytes[at+6];
                int components=bytes[at+7];
                if(bits!=8||w<1||h<1||(long)w*h>32_000_000||components<1||len!=8+3*components)return false;
                shape=(w,h,bits);return true;
            }
            at+=len;
        }
        return false;
    }
    private static NetworkCameraException Failure(string reason)=>new(NetworkCameraState.VideoDecodeFailed,reason);
    private void Open(LiveVideoSetup.Configuration wanted,long revision)
    {
        Close();_config=wanted;_revision=revision;
        _workers=new AvCodecVideoDecoder?[wanted.JpegWorkers];
        if(wanted.Id!="skia-jpeg")
        {
            var candidate=_setup.Candidate(wanted)??throw new NetworkCameraException(NetworkCameraState.VideoInitializationFailed,"MJPEG decoder unavailable");
            if(!candidate.IsAvCodec)throw new NetworkCameraException(NetworkCameraState.VideoInitializationFailed,"MJPEG decoder not registered");
            for(int i=0;i<_workers.Length;i++)
            {
                var native=new AvCodecVideoDecoder(candidate.Adapter,wanted.Cpu,candidate.Interface);
                _workers[i]=native;native.PreferReadback(wanted.Readback);
            }
        }
        _setup.Opened(wanted);
    }
    private Picture MakePicture(SKBitmap bitmap,Input input,double elapsed,string format,long revision)
    {
        if(bitmap.Width!=input.Shape.Width||bitmap.Height!=input.Shape.Height)
        {ScannerPixels.ClearAndDispose(bitmap);throw Failure("MJPEG picture geometry mismatch");}
        return new(bitmap,input.Bytes,input.At,input.ReceiveMs,elapsed,format,revision,input.Window);
    }
    // A separate AVCodecContext per worker. The software MJPEG decoder is not
    // frame-threaded: a complete input picture must produce its own output.
    private Picture DecodeSoftware(int worker,byte[] bytes,Input input,long sequence,long revision)
    {
        var token=input.Window;long start=Stopwatch.GetTimestamp();
        var native=_workers[worker];
        SKBitmap? bitmap=native is null?NetworkCameraSource.DecodeJpeg(bytes):native.Decode("MJPEG",bytes,sequence,true,inputMetricToken:input.Window,useInputMetricToken:true);
        double elapsed=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if(native is null)_setup.RecordDecode(token,elapsed);
        else if(bitmap is null||native.OutputTime!=sequence||native.LastPictures!=1)
        {if(bitmap is not null)ScannerPixels.ClearAndDispose(bitmap);throw Failure("MJPEG software decoder did not return its input picture");}
        if(bitmap is null)throw Failure("MJPEG software picture missing");
        return MakePicture(bitmap,input,elapsed,native?.Format??"SkiaSharp",revision);
    }
    private void DecodeHardware(byte[] bytes,Input input,long sequence,long revision)
    {
        var native=_workers[0]!;long start=Stopwatch.GetTimestamp();
        // QSV/CUVID may delay pictures even at minimum depth. Associate the
        // output with its own PTS, never with the packet that happened to drain it.
        _nativePending.Add(sequence,input);
        var bitmap=native.Decode("MJPEG",bytes,sequence,true,inputMetricToken:input.Window,useInputMetricToken:true);
        if(bitmap is null)
        {
            if(_nativePending.Count>12)throw Failure("MJPEG hardware output exceeded bounded delay");
            return;
        }
        if(native.OutputTime is not long pts||!_nativePending.TryGetValue(pts,out var original))
        {ScannerPixels.ClearAndDispose(bitmap);throw Failure("MJPEG hardware output timestamp mismatch");}
        _nativePending.Remove(pts);
        // The existing native decoder retains the most recent drained picture.
        // Any earlier undelivered PTS are drops, not successful publications.
        foreach(long old in _nativePending.Keys.TakeWhile(k=>k<pts).ToArray())
        {_nativePending.Remove(old);_dropped++;}
        _ready=MakePicture(bitmap,original,Stopwatch.GetElapsedTime(start).TotalMilliseconds,native.Format,revision);
    }
    internal void Offer(byte[] bytes,long at,double receiveMs)
    {
        if(!TryShape(bytes,out var shape))throw new NetworkCameraException(NetworkCameraState.Unsupported,"Unsupported MJPEG picture geometry");
        var (wanted,revision)=_setup.AtKey("MJPEG",shape);
        try
        {
            if(_config!=wanted||_revision!=revision)Open(wanted,revision);
            var input=new Input(bytes.Length,at,receiveMs,shape,_setup.MetricToken(revision));long sequence=checked(++_sequence*100_000);
            if(_ready is not null){ScannerPixels.ClearAndDispose(_ready.Bitmap);_ready=null;_dropped++;}
            if(wanted.Cpu is null){DecodeHardware(bytes,input,sequence,revision);return;}
            if(_workers.Length==1){_ready=DecodeSoftware(0,bytes,input,sequence,revision);return;}
            int slot=Enumerable.Range(0,_workers.Length).FirstOrDefault(i=>_jobs.All(j=>j.Worker!=i),-1);
            if(slot<0){_dropped++;return;}
            // The HTTP/RTSP packet owner wipes its buffer on return. Workers
            // therefore own one bounded private copy, wiped even on failure.
            byte[] copy=bytes.ToArray();
            try
            {
                var task=Task.Run(()=>{try{return DecodeSoftware(slot,copy,input,sequence,revision);}finally{CryptographicOperations.ZeroMemory(copy);}});
                _jobs.Enqueue(new(slot,at,task));
            }
            catch{CryptographicOperations.ZeroMemory(copy);throw;}
        }
        catch(NetworkCameraException ex){HandleFailure(wanted,ex);}
    }
    private void HandleFailure(LiveVideoSetup.Configuration wanted,NetworkCameraException ex)
    {
        bool advance=_setup.Failed(wanted,ex.Detail.Length>0?ex.Detail:"MJPEG decode failure");Close();
        if(!advance)throw ex;
    }
    // Strict submission order; a completed newer picture never overtakes an
    // earlier one. Slow head / full pool causes bounded drops, not backlog.
    private static Job? CompletedHead(Queue<Job> jobs)=>jobs.TryPeek(out var first)&&first.Work.IsCompleted?jobs.Dequeue():null;
    internal Picture? TakeReady()
    {
        if(_config is not { } config)return null;
        if(!_setup.JpegCurrent(config,_revision)){Close();return null;}
        Picture? picture=_ready;_ready=null;
        if(picture is null&&CompletedHead(_jobs) is { } job)
        {
            try{picture=job.Work.GetAwaiter().GetResult();}
            catch(NetworkCameraException ex){HandleFailure(config,ex);return null;}
        }
        if(picture is null)return null;
        if(!_setup.JpegDecoded(config,picture.Revision,picture.Window))
        {ScannerPixels.ClearAndDispose(picture.Bitmap);return null;}
        return picture;
    }
    internal bool Delivered(Picture picture)=>_config is { } config&&_setup.Published(config,picture.Revision,picture.Window,picture.Bitmap);
    internal void Drop(Picture picture){_dropped++;ScannerPixels.ClearAndDispose(picture.Bitmap);}
    internal void Observe(long ingress,long skipped,long age)=>_setup.Observe(ingress,skipped+_dropped,Math.Max(age,PendingAge(Environment.TickCount64)),_config is null?"":_config.Cpu is null?_workers.FirstOrDefault()?.GpuReadbackMode??"":"native");
    internal bool RecoverTimeout(long ingress,long skipped,long age)
    {
        Observe(ingress,skipped,age);
        if(!_setup.NoOutput(_config,out bool advanced))return false;
        if(advanced)Close();return true;
    }
    internal void Discontinuity(){_setup.Discontinuity(_config);Close();}
    private void Close()
    {
        // Join before freeing any context or reusing slots. No old task may
        // publish or write to a replacement decoder, even on cancellation.
        if(_ready is not null){ScannerPixels.ClearAndDispose(_ready.Bitmap);_ready=null;}
        while(_jobs.TryDequeue(out var job))
        {try{ScannerPixels.ClearAndDispose(job.Work.GetAwaiter().GetResult().Bitmap);}catch(Exception){/* stale work is discarded on close */}}
        foreach(var native in _workers)native?.Dispose();
        _workers=[];_nativePending.Clear();_setup.Closed(_config);_config=null;_revision=-1;
    }
    public void Dispose()=>Close();
    internal static void Verify()
    {
        byte[] frame=[0xff,0xd8,0xff,0xe0,0,2,0xff,0xc0,0,11,8,0,16,0,32,1,1,0x11,0,0xff,0xd9];
        if(!TryShape(frame,out var shape)||shape!=(32,16,8))throw new InvalidDataException("MJPEG SOF dimensions");
        frame[9]=255;if(TryShape(frame,out _))throw new InvalidDataException("MJPEG segment length validation");
        frame[9]=11;frame[10]=12;if(TryShape(frame,out _))throw new InvalidDataException("MJPEG unsupported precision");
        var first=new TaskCompletionSource<Picture>();var second=new TaskCompletionSource<Picture>();
        var ordered=new Queue<Job>();ordered.Enqueue(new(0,100,first.Task));ordered.Enqueue(new(1,110,second.Task));
        second.SetCanceled();if(CompletedHead(ordered) is not null||ordered.Count!=2)throw new InvalidDataException("MJPEG output overtook earlier job");
        first.SetCanceled();if(CompletedHead(ordered)?.Worker!=0||CompletedHead(ordered)?.Worker!=1||CompletedHead(ordered) is not null)
            throw new InvalidDataException("MJPEG ordered completion ownership");
    }
}
