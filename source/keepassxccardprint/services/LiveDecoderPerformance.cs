namespace KeePassXCCardPrint.Services;

// Observations of a paced camera, not an offline maximum-throughput benchmark.
// No camera identifiers, endpoints, packet data or images are retained.
internal sealed record LiveDecoderSample(string Id,string Codec,int Width,int Height,int Bits,string Readback,int FpsCap,
    double Seconds,double InputFps,double? DecodedFps,double OutputFps,long Skipped,long QueueAge,string Status)
{
    internal string Report=>FormattableString.Invariant($" · performance {Status} / resolution {Width} x {Height} / bitness {Bits} / readback mode {Readback} / cap {FpsCap} / window {Seconds:F1} s / input fps {InputFps:F1} / decoded fps {(DecodedFps is double d?d.ToString("F1",System.Globalization.CultureInfo.InvariantCulture):"unmeasured")} / delivered fps {OutputFps:F1} / skipped {Skipped} / queue peak {QueueAge} ms");
}
internal sealed class LiveDecoderPerformance
{
    private static readonly object Gate=new();
    private static readonly List<LiveDecoderSample> Recent=new();
    private const int Capacity=128;
    private const long WindowMs=5000;
    private long _start=-1,_ingress,_skipped,_decoded,_output,_baseDecoded,_baseOutput,_peakAge;
    private bool _hasDecoded,_pressure;
    private int _width,_height,_slow;
    private (string Id,string Codec,int Width,int Height,int Bits,string Readback,int Cap)? _key;
    private LiveDecoderSample? _latest;
    internal bool ShouldSwitch=>_slow>=2;
    internal double MeasuredInputFps=>_latest?.InputFps??0;
    internal string Report=>_latest?.Report??"";
    internal void Reset()
    {
        _start=-1;_key=null;_latest=null;_slow=0;_decoded=_output=_peakAge=0;
        _hasDecoded=_pressure=false;_width=_height=0;
    }
    internal void Input(int? pictures,bool pressure)
    {
        if(pictures is int count){_hasDecoded=true;_decoded+=Math.Max(0,count);}
        _pressure|=pressure;
    }
    internal void Output(int width,int height)
    {
        if(width<=0||height<=0)return;
        _width=width;_height=height;_output++;
    }
    internal static string Classify(double input,double output,long skipped,long queueAge,int cap,string readback)
    {
        if(readback=="off")return "decode-only";
        if(cap>0)return "limited";
        if(input<1)return "unmeasured";
        // A paced 30 fps source cannot demonstrate 39 fps headroom. Allow a
        // small measurement tolerance, not a claim of offline capacity.
        if(output<input*.95)return "insufficient";
        return skipped==0&&queueAge<=100?"adequate":"unstable";
    }
    internal void Observe(string id,string codec,int width,int height,int bits,string readback,long ingress,long skipped,long queueAge,int cap,long now)
    {
        if(width<=0||height<=0){width=_width;height=_height;}
        if(width<=0||height<=0)return;
        var key=(id,codec,width,height,bits,readback,cap);
        void StartWindow()
        {
            _key=key;_start=now;_ingress=ingress;_skipped=skipped;
            _baseDecoded=_decoded;_baseOutput=_output;_peakAge=queueAge;_pressure=false;
        }
        if(_key is not { } previous||previous!=key||_start<0||ingress<_ingress||skipped<_skipped||now<_start)
        {_latest=null;_slow=0;StartWindow();return;}
        _peakAge=Math.Max(_peakAge,queueAge);
        if(now-_start<WindowMs)return;
        double seconds=(now-_start)/1000d;
        double input=(ingress-_ingress)/seconds,output=(_output-_baseOutput)/seconds;
        double? decoded=_hasDecoded?(_decoded-_baseDecoded)/seconds:null;
        long lost=skipped-_skipped;
        string status=Classify(input,output,lost,_peakAge,cap,readback);
        _latest=new(id,codec,width,height,bits,readback,cap,seconds,input,decoded,output,lost,_peakAge,status);
        // Require both evidence of saturation and persistent loss of throughput.
        // Packet loss by itself, an explicit output cap, or diagnostic off mode
        // must never cause a performance fallback.
        bool overload=status=="insufficient"&&input>=10&&_pressure&&lost>0&&_peakAge>=250;
        _slow=overload?Math.Min(2,_slow+1):0;
        if(status!="unmeasured")Save(_latest);
        StartWindow();
    }
    private static void Save(LiveDecoderSample sample)
    {
        // Group nearby nominal source rates without conflating 25/30/60 fps.
        int rate=(int)Math.Clamp(Math.Round(sample.InputFps),0,1000);
        lock(Gate)
        {
            Recent.RemoveAll(s=>s.Id==sample.Id&&s.Codec==sample.Codec&&s.Width==sample.Width&&s.Height==sample.Height&&s.Bits==sample.Bits&&
                s.Readback==sample.Readback&&s.FpsCap==sample.FpsCap&&(int)Math.Clamp(Math.Round(s.InputFps),0,1000)==rate);
            if(Recent.Count>=Capacity)Recent.RemoveAt(0);
            Recent.Add(sample);
        }
    }
    internal static LiveDecoderSample[] Samples(string id,string codec)
    {lock(Gate)return Recent.AsEnumerable().Reverse().Where(s=>s.Id==id&&s.Codec==codec).Take(8).ToArray();}
    internal static void Verify()
    {
        if(Classify(30,29.6,0,0,0,"staging")!="adequate"||Classify(30,3,0,0,0,"staging")!="insufficient"||
           Classify(30,30,10,500,0,"staging")!="unstable"||Classify(30,5,0,0,5,"staging")!="limited"||
           Classify(30,0,0,0,0,"off")!="decode-only")throw new InvalidDataException("Live decoder classification");
        var p=new LiveDecoderPerformance();p.Observe("test","H265",3840,2160,8,"staging",0,0,0,0,1000);
        for(int window=1;window<=2;window++)
        {
            for(int i=0;i<50;i++)p.Input(1,true);
            for(int i=0;i<20;i++)p.Output(3840,2160);
            p.Observe("test","H265",3840,2160,8,"staging",150*window,80*window,500,0,1000+5000*window);
            if(p.ShouldSwitch!=(window==2))throw new InvalidDataException("Live decoder fallback hysteresis");
        }
        p.Observe("test","H265",1920,1080,8,"staging",300,160,0,0,12000);
        if(p.ShouldSwitch)throw new InvalidDataException("Live decoder geometry reset");
        lock(Gate)Recent.RemoveAll(s=>s.Id=="test");
    }
}
