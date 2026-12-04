namespace KeePassXCCardPrint.Services;

// Relative media/wall clock drift, NOT camera-to-display latency. Use only
// monotonic local time and FFmpeg's validated numeric output timestamps.
internal sealed class FfmpegMediaClock
{
    private long _firstWall=-1,_previousWall;private double _firstMedia,_previousMedia,_bestOffset;
    private int _slow;
    internal (double LagMs,double Rate,bool Recover) Observe(long wall,double mediaUs)
    {
        double media=mediaUs/1000d;
        if(!double.IsFinite(media)||media<0)return (0,0,false);
        if(_firstWall<0||wall<=_previousWall||media<_previousMedia||wall-_previousWall>5000||media-_previousMedia>10000)
        {
            _firstWall=_previousWall=wall;_firstMedia=_previousMedia=media;_bestOffset=0;_slow=0;return (0,1,false);
        }
        double rate=(media-_previousMedia)/(wall-_previousWall);
        double offset=(wall-_firstWall)-(media-_firstMedia);
        _bestOffset=Math.Min(_bestOffset,offset);
        double lag=Math.Max(0,offset-_bestOffset);
        _previousWall=wall;_previousMedia=media;
        // Do not confuse one missed progress interval or startup probing with chronic lag.
        _slow=wall-_firstWall>=5000&&lag>=2500&&rate<0.98?_slow+1:0;
        return (lag,rate,_slow>=3);
    }
    internal static void Verify()
    {
        var clock=new FfmpegMediaClock();bool recovery=false;
        for(int i=0;i<20;i++)recovery|=clock.Observe(1000L+i*1000,i*1_000_000d).Recover;
        if(recovery)throw new InvalidDataException("Real-time FFmpeg recovery");
        clock=new();for(int i=0;i<25;i++)recovery|=clock.Observe(1000L+i*1000,i*800_000d).Recover;
        if(!recovery)throw new InvalidDataException("Sustained FFmpeg lag not detected");
        if(clock.Observe(27000,0).Recover)throw new InvalidDataException("FFmpeg timestamp reset");
    }
}
