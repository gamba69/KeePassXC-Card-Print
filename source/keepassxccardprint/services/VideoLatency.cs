using System.Diagnostics;

namespace KeePassXCCardPrint.Services;

// No absolute camera clock: timestamps are monotonic local ticks and 100 ns media ticks.
internal readonly record struct VideoFrameTiming(long? ReceivedTimestamp,long? PresentationTicks,object Timeline);

// Decoder output may belong to an older packet. Never substitute the latest
// input timestamp. Bounded ring, owner-thread only; ambiguous PTS are unknown.
internal sealed class VideoPacketArrivals
{
    private const int Capacity=512;
    private readonly (long Pts,long? At,bool Used)[] _entries=new (long,long?,bool)[Capacity];
    private int _next;
    internal void Clear(){Array.Clear(_entries);_next=0;}
    internal void Add(long pts,long at)
    {
        if(pts==long.MinValue)return;
        bool duplicate=false;
        for(int i=0;i<Capacity;i++)if(_entries[i].Used&&_entries[i].Pts==pts)
        { _entries[i]=(pts,null,true);duplicate=true; }
        if(duplicate)return;
        _entries[_next]=(pts,at,true);_next=(_next+1)%Capacity;
    }
    internal long? Take(long? pts)
    {
        if(!pts.HasValue)return null;
        for(int i=0;i<Capacity;i++)if(_entries[i].Used&&_entries[i].Pts==pts.Value)
        {
            var at=_entries[i].At;_entries[i]=(pts.Value,null,true);return at;
        }
        return null;
    }
}

// UI owner only. Baseline is the minimum observed local-minus-media offset
// in this continuous presentation timeline. It does not reveal initial latency.
internal sealed class VideoLatencyClock
{
    private object? _timeline;
    private int _generation,_epoch;
    private long _firstPts,_lastPts,_firstPresented;
    private bool _started;
    private double _baseline;
    internal void Reset(){_timeline=null;_started=false;_baseline=0;}
    internal static double? Valid(double value)=>double.IsFinite(value)&&value>=0?value:null;
    internal static (double? Value,int Kind) Maximum(double? processing,double? lag)
    {
        if(processing.HasValue&&(!lag.HasValue||processing.Value>=lag.Value))return (processing,1);
        return lag.HasValue?(lag,2):(null,0);
    }
    internal (double? Processing,double? Lag) Measure(VideoFrameTiming? timing,long presented,int generation,int epoch)
    {
        if(timing is not { } frame){Reset();return (null,null);}
        double? processing=frame.ReceivedTimestamp is long at&&at<=presented?Valid(Stopwatch.GetElapsedTime(at,presented).TotalMilliseconds):null;
        if(!ReferenceEquals(_timeline,frame.Timeline)||_generation!=generation||_epoch!=epoch)
        {Reset();_timeline=frame.Timeline;_generation=generation;_epoch=epoch;}
        if(frame.PresentationTicks is not long pts){_started=false;return (processing,null);}
        if(!_started||pts<_lastPts||(Int128)pts-_lastPts>50_000_000||presented<_firstPresented)
        {
            _started=true;_firstPts=_lastPts=pts;_firstPresented=presented;_baseline=0;
            return (processing,null);
        }
        if(pts==_lastPts)return (processing,null);
        _lastPts=pts;
        double mediaMs=(double)((Int128)pts-_firstPts)/10_000;
        double offset=Stopwatch.GetElapsedTime(_firstPresented,presented).TotalMilliseconds-mediaMs;
        _baseline=Math.Min(_baseline,offset);
        return (processing,Math.Max(0,offset-_baseline));
    }
    internal static void Verify()
    {
        var packets=new VideoPacketArrivals();packets.Add(20,200);packets.Add(10,100);
        if(packets.Take(10)!=100||packets.Take(20)!=200||packets.Take(20)!=null||packets.Take(null)!=null)throw new InvalidDataException("Video frame arrival matching");
        packets.Add(30,300);packets.Add(30,301);if(packets.Take(30)!=null)throw new InvalidDataException("Ambiguous video PTS");
        packets.Clear();if(packets.Take(10)!=null)throw new InvalidDataException("Video arrival reset");
        var clock=new VideoLatencyClock();object source=new();long t=Stopwatch.Frequency;
        var initial=clock.Measure(new VideoFrameTiming(t,0,source),t,1,1);
        if(initial.Processing!=0||initial.Lag.HasValue)throw new InvalidDataException("Unknown initial lag");
        var normal=clock.Measure(new VideoFrameTiming(t+t/10,1_000_000,source),t+t/10,1,1);
        var delayed=clock.Measure(new VideoFrameTiming(t+t/5,2_000_000,source),t+t/2,1,1);
        if(normal.Lag is not double n||Math.Abs(n)>1||delayed.Lag is not double lag||Math.Abs(lag-300)>1||delayed.Processing is not double proc||Math.Abs(proc-300)>1)throw new InvalidDataException("Video latency timeline");
        if(clock.Measure(new VideoFrameTiming(null,0,new object()),t*2,1,1).Lag.HasValue)throw new InvalidDataException("Video timeline reconnect");
        if(Maximum(20,50)!=(50d,2)||Maximum(50,20)!=(50d,1)||Maximum(null,20)!=(20d,2)||Maximum(null,null)!=((double?)null,0))throw new InvalidDataException("Video delay maximum");
    }
}
