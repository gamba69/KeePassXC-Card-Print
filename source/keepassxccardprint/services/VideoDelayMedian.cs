namespace KeePassXCCardPrint.Services;

// Causal one-second median of per-frame maxima. Select an actual upper-middle
// sample, not an interpolated value with an ambiguous component label.
internal sealed class VideoDelayMedian
{
    internal const long WindowMs=1000;
    private readonly Queue<(long Time,double Value,int Kind)> _samples=new();
    private object? _timeline;
    private int _generation,_epoch;
    private long? _lastPts;
    internal void Reset(){_samples.Clear();_timeline=null;_lastPts=null;}
    internal (double? Value,int Kind) Add(long now,double? value,int kind,VideoFrameTiming? timing,int generation,int epoch)
    {
        var pts=timing?.PresentationTicks;
        if(!ReferenceEquals(_timeline,timing?.Timeline)||_generation!=generation||_epoch!=epoch||
            pts is long p&&_lastPts is long previous&&(p<previous||(Int128)p-previous>50_000_000))
            Reset();
        _timeline=timing?.Timeline;_generation=generation;_epoch=epoch;_lastPts=pts;
        if(value is not double v||!double.IsFinite(v)||v<0||kind is not (1 or 2))
        { _samples.Clear();return (null,0); }
        while(_samples.TryPeek(out var first)&&now-first.Time>=WindowMs)_samples.Dequeue();
        if(_samples.Count>=ScannerMetricWindow.MaxSamples)_samples.Dequeue();
        _samples.Enqueue((now,v,kind));
        var sorted=_samples.OrderBy(x=>x.Value).ToArray();
        var median=sorted[sorted.Length/2];return (median.Value,median.Kind);
    }
}
