namespace KeePassXCCardPrint.Services;

// Coordinates in the original image (not zoomed/rotated preview coordinates).
internal sealed record ScannerSearchRegion(float X, float Y, float Width, float Height);
internal sealed record ScannerAreaQuality(double Detail,double Light,int Contrast,double Edge);
internal sealed record ScannerQrQuality(ScannerSearchRegion Region, float SidePixels, int Modules,
    bool EstimatedDimension, double ModulePixels, double Detail, double Light, int Contrast,
    double EdgeStrength, bool Decoded);

// Only numeric measurements are retained; the rolling window never retains frames or payloads.
internal sealed class ScannerMetricWindow
{
    internal const long WindowMs = 30_000;
    internal const long GapMs = 4_000;
    // Keep the full time window even at 240 FPS; this is only an emergency memory bound.
    internal const int MaxSamples = 8192;
    private readonly Queue<(long Time, double Value)> _samples = new();
    private long _lastSampleTime;
    internal void Add(long now, double? value)
    {
        Trim(now);
        if (value is double v && double.IsFinite(v)) {_samples.Enqueue((now,v));_lastSampleTime=now;}
        while (_samples.Count > MaxSamples) _samples.Dequeue();
    }
    internal void Trim(long now)
    { while (_samples.TryPeek(out var v) && now-v.Time > WindowMs) _samples.Dequeue(); }
    internal void Clear() => _samples.Clear();
    internal int Count => _samples.Count;
    internal bool Recent(long now) => _samples.Count>0 && now-_lastSampleTime<=GapMs;
    internal double? Percentile(double fraction)
    {
        if (_samples.Count == 0) return null;
        var sorted = _samples.Select(v=>v.Value).Order().ToArray();
        int i = Math.Clamp((int)Math.Ceiling(fraction*sorted.Length)-1,0,sorted.Length-1);
        return sorted[i];
    }
    internal (long Time, double Value)[] Points() => _samples.ToArray();

    // Select the nearest original measurement at a time on the displayed axis.
    // Never invent values in missing intervals or outside the observed range.
    internal static (long Time,double Value)? PickSample((long Time,double Value)[] points,
        long right,long target,long edgeTolerance)
    {
        if(target>right||right-target>WindowMs)return null;
        (long Time,double Value)? before=null,after=null;
        foreach(var p in points)
        {
            if(p.Time>right||right-p.Time>WindowMs||!double.IsFinite(p.Value))continue;
            if(p.Time<=target)before=p;
            else{after=p;break;}
        }
        if(before is not { } left)return after is { } first&&first.Time-target<=edgeTolerance?first:null;
        if(after is not { } last)return target-left.Time<=edgeTolerance?left:null;
        long a=target-left.Time,b=last.Time-target;
        if(last.Time-left.Time>GapMs&&Math.Min(a,b)>edgeTolerance)return null;
        return a<=b?left:last;
    }

    // Reduce only the drawing data, never the measurements or percentiles. Keep
    // real time on X and never average across a missing-data interval.
    internal static (long Time,double Value,bool GapBefore)[] PlotPoints(
        (long Time,double Value)[] points,long right,int columns)
    {
        columns=Math.Max(1,columns);
        var result=new List<(long Time,double Value,bool GapBefore)>();
        long previous=0,last=0;double sum=0;int count=0,column=-1;bool gapBefore=false;
        void Flush()
        {
            if(count==0)return;
            result.Add((last,sum/count,gapBefore));count=0;sum=0;
        }
        foreach(var p in points)
        {
            long age=right-p.Time;
            if(age<0||age>WindowMs||!double.IsFinite(p.Value))continue;
            int nextColumn=(int)((WindowMs-age)*(double)columns/WindowMs);
            bool gap=count>0&&p.Time-previous>GapMs;
            if(count>0&&(nextColumn!=column||gap)){Flush();gapBefore=gap;}
            if(count==0)column=nextColumn;
            sum+=p.Value;count++;last=previous=p.Time;
        }
        Flush();return result.ToArray();
    }
}

// Stopwatch measures short local processing durations independently of the
// coarse tick counter used for mailbox freshness and time-window bookkeeping.
internal static class ScannerPreviewTiming
{
    internal static double Milliseconds(long receivedTimestamp,long presentedTimestamp)
        => System.Diagnostics.Stopwatch.GetElapsedTime(receivedTimestamp,presentedTimestamp).TotalMilliseconds;
}
