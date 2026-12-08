namespace KeePassXCCardPrint.Services;

// One connection owner; no locks or allocations in the packet hot path.
internal sealed class DirectVideoClock
{
    private long _origin,_last,_wall,_windowStart,_windowCount;
    private bool _started;
    internal bool HasTimeline {get;private set;}
    private long _baseline;
    internal double? SourceFps {get;private set;}
    internal long RelativeLag {get;private set;}
    internal void Observe(long timestamp,long now)
    {
        // Timestamp in 100 ns ticks. DTS is preferred; do not feed reordered PTS.
        if(timestamp==long.MinValue){_started=false;HasTimeline=false;SourceFps=null;RelativeLag=0;return;}
        if(!_started||timestamp<_last||(Int128)timestamp-_last>50_000_000)
        {
            _started=true;HasTimeline=false;_origin=_last=_windowStart=timestamp;_wall=now;_baseline=0;_windowCount=0;RelativeLag=0;SourceFps=null;return;
        }
        if(timestamp==_last)return;
        HasTimeline=true;
        _last=timestamp;_windowCount++;
        long sourceMs=(long)(((Int128)timestamp-_origin)/10_000);
        long offset=now-_wall-sourceMs;_baseline=Math.Min(_baseline,offset);
        RelativeLag=Math.Max(0,offset-_baseline);
        long span=(long)(((Int128)timestamp-_windowStart)/10_000);
        if(span>=1500&&_windowCount>=4)
        {
            double fps=_windowCount*1000d/span;
            if(fps is >=1 and <=120)SourceFps=Math.Round(fps,1);
            else SourceFps=null;
            _windowStart=timestamp;_windowCount=0;
        }
    }
    // A deadline is advanced from its phase, not from every actual delivery.
    // Otherwise 30 -> 25 FPS degenerates to 15 FPS on a 30 FPS input.
    internal sealed class Pacer(int fps)
    {
        private double _next=-1;
        internal bool Due(long now)=>fps==0||_next<0||now>=Math.Floor(_next);
        internal void Delivered(long now)
        {
            if(fps==0)return;
            double period=1000d/fps;
            if(_next<0||now-_next>=period)_next=now+period;
            else _next+=period;
        }
    }
    internal static void Verify()
    {
        var clock=new DirectVideoClock();
        for(int i=0;i<=60;i++)clock.Observe(i*10_000_000L/30,i*1000L/30);
        if(clock.SourceFps!=30||clock.RelativeLag>2)throw new InvalidDataException("Source timeline rate");
        clock.Observe(61*10_000_000L/30,3000);
        if(clock.RelativeLag<900)throw new InvalidDataException("Relative stream lag");
        clock.Observe(0,3100);
        if(clock.SourceFps is not null||clock.RelativeLag!=0)throw new InvalidDataException("Timeline discontinuity");
        foreach(int cap in new[]{10,24,25,30})
        {
            var pacer=new Pacer(cap);int count=0;
            for(int i=0;i<300;i++){long now=i*1000L/30;if(pacer.Due(now)){count++;pacer.Delivered(now);}}
            if(Math.Abs(count-cap*10)>1)throw new InvalidDataException("Phase locked output rate");
        }
        var delayed=new Pacer(25);delayed.Delivered(0);delayed.Delivered(1000);
        if(delayed.Due(1001)||!delayed.Due(1040))throw new InvalidDataException("No output burst after stall");
    }
}
