namespace KeePassXCCardPrint.Services;

// Observe compressed-queue pressure, but do not suppress useful pictures in
// automatic mode: the measured saving in 12.1.10 did not improve continuity.
// Explicit output FPS limits and transport freshness checks remain in force.
internal sealed class NativeVideoGovernor
{
    private bool _pressure;
    private long _quietSince=-1,_last=-1;
    private double _convertedMs,_referenceMs;private int _convertedCount,_referenceCount;
    private long _suppressed;
    private readonly VideoIntervalWindow _media=new();
    private long? _previousPts;
    internal bool Pressure=>_pressure;
    internal bool Due(NetworkCameraProfile profile,long now,long age,bool key,bool independent=false)
    {
        if(independent)return LiveVideoTiming.OutputDue(profile,_last,now);
        if(age>=250){_pressure=true;_quietSince=-1;}
        else if(_pressure)
        {
            if(age<=80){if(_quietSince<0)_quietSince=now;else if(now-_quietSince>=2000)_pressure=false;}
            else _quietSince=-1;
        }
        // One shared millisecond-quantized cap for submission and publication.
        // Never introduce an automatic output limit based on decoder call time.
        bool due=LiveVideoTiming.OutputDue(profile,_last,now);
        if(!due)_suppressed++;
        return due;
    }
    internal void Observe(double ms,bool? converted=null)
    {
        if(!double.IsFinite(ms)||ms<=0||ms>=2000)return;
        if(converted==true){_convertedMs=_convertedCount==0?ms:.9*_convertedMs+.1*ms;_convertedCount=Math.Min(100,_convertedCount+1);}
        else if(converted==false){_referenceMs=_referenceCount==0?ms:.9*_referenceMs+.1*ms;_referenceCount=Math.Min(100,_referenceCount+1);}
    }
    internal void Published(long now,long? pts)
    {
        _last=now;
        if(pts is long value)
        {
            if(_previousPts is long previous&&value>previous)
                _media.Add(Math.Min(60000,(value-previous)/10000d));
            _previousPts=value;
        }
    }
    // These are submitted AU timestamps, not decoded-picture PTS (reordering
    // backends may return a different picture). Do not label as glass latency.
    internal string Report()
    {
        var (p95,max)=_media.Snapshot();
        return FormattableString.Invariant($" · pressure {(_pressure?1:0)} / conversion suppressed {_suppressed} / emit {_convertedMs:F1} ms / reference {_referenceMs:F1} ms · AU PTS P95 {p95:F0} ms / max {max:F0} ms");
    }
    internal static void Verify()
    {
        var p=new NetworkCameraProfile{Fps=0};var g=new NativeVideoGovernor();
        if(!g.Due(p,1000,0,false))throw new InvalidDataException("Governor initial picture");
        g.Published(1000,0);g.Observe(90);
        if(!g.Due(p,1020,400,false)||!g.Pressure)throw new InvalidDataException("Governor auto keeps output under pressure");
        if(!g.Due(p,1160,300,true))throw new InvalidDataException("Governor random access");
        g.Published(1160,3_000_000);g.Due(p,1200,0,false);
        g.Due(p,2300,0,false);if(!g.Pressure)throw new InvalidDataException("Governor hysteresis");
        g.Due(p,3301,0,false);if(g.Pressure)throw new InvalidDataException("Governor release");
        var flat=new NativeVideoGovernor();for(int i=0;i<10;i++){flat.Observe(90,true);flat.Observe(89,false);}
        flat.Published(1000,null);if(!flat.Due(p,1020,500,false))throw new InvalidDataException("Governor no useless suppression");
        p.Fps=5;g.Published(4000,null);if(g.Due(p,4100,500,true))throw new InvalidDataException("Governor explicit cap");
        p.Fps=30;g.Published(5000,null);
        if(!g.Due(p,5033,0,false)||g.Due(p,5032,0,false)||g.Due(p,5000,0,false))throw new InvalidDataException("Governor quantized 30 FPS cap");
    }
}

// Fixed-size window; no per-frame allocation and no retained image or URL data.
// Snapshot is called at the low-frequency diagnostic boundary.
internal sealed class VideoIntervalWindow
{
    private readonly double[] _values=new double[128];private int _next,_count;
    internal void Add(double value)
    {if(!double.IsFinite(value)||value<0)return;_values[_next]=value;_next=(_next+1)%_values.Length;_count=Math.Min(_count+1,_values.Length);}
    internal void Clear(){_next=_count=0;}
    internal (double P95,double Max) Snapshot()
    {
        if(_count==0)return (0,0);
        var sorted=_values.AsSpan(0,_count).ToArray();Array.Sort(sorted);
        return (sorted[(int)Math.Ceiling(sorted.Length*.95)-1],sorted[^1]);
    }
}
