using System.Diagnostics;

namespace KeePassXCCardPrint.Services;

internal sealed record VideoTrialMetrics(double? QueueP95,double? GapP95,double? DecodeP95,double? ReadbackP95,double? PeakWorkingSetMiB,
    int QueueCount,int GapCount,int DecodeCount,int ReadbackCount)
{
    internal bool Valid=>new[]{QueueP95,GapP95,DecodeP95,ReadbackP95,PeakWorkingSetMiB}.All(v=>!v.HasValue||double.IsFinite(v.Value)&&v.Value>=0)&&
        QueueCount>=0&&GapCount>=0&&DecodeCount>=0&&ReadbackCount>=0;
}

// Session gate owns all writes. Fixed storage prevents unbounded growth at high frame rates.
// If the window exceeds capacity, the percentile uses the most recent 4096 samples.
internal sealed class VideoTrialSamples
{
    internal sealed class Series
    {
        private readonly double[] _values=new double[4096];
        private int _next;
        internal int Count {get;private set;}
        internal void Reset(){_next=0;Count=0;}
        internal void Add(double value)
        {
            if(!double.IsFinite(value)||value<0)return;
            _values[_next]=value;_next=(_next+1)%_values.Length;Count=Math.Min(Count+1,_values.Length);
        }
        internal double? P95()
        {
            if(Count==0)return null;
            var sorted=_values.AsSpan(0,Count).ToArray();Array.Sort(sorted);
            return sorted[(int)Math.Ceiling(.95*Count)-1];
        }
    }
    internal readonly Series Queue=new(),Gap=new(),Decode=new(),Readback=new();
    private long _memoryAt=long.MinValue;
    private double? _memoryPeak;
    internal void Reset(){Queue.Reset();Gap.Reset();Decode.Reset();Readback.Reset();_memoryAt=long.MinValue;_memoryPeak=null;}
    internal void SampleMemory(long now)
    {
        if(_memoryAt!=long.MinValue&&now-_memoryAt<250)return;
        _memoryAt=now;
        using var process=Process.GetCurrentProcess();
        double mib=process.WorkingSet64/1048576d;
        _memoryPeak=Math.Max(_memoryPeak??0,mib);
    }
    internal VideoTrialMetrics Snapshot()=>new(Queue.P95(),Gap.P95(),Decode.P95(),Readback.P95(),_memoryPeak,Queue.Count,Gap.Count,Decode.Count,Readback.Count);
    internal static void Verify()
    {
        var samples=new VideoTrialSamples();
        if(samples.Snapshot().QueueP95.HasValue||samples.Snapshot().ReadbackP95.HasValue)throw new InvalidDataException("Missing trial metric must not be zero");
        for(int i=100;i>=1;i--)samples.Queue.Add(i);
        if(samples.Queue.P95()!=95||samples.Queue.Count!=100)throw new InvalidDataException("Nearest-rank P95");
        samples.Gap.Add(0);samples.Gap.Add(double.NaN);
        if(samples.Gap.P95()!=0||samples.Gap.Count!=1)throw new InvalidDataException("Valid zero and invalid timing");
        for(int i=0;i<4200;i++)samples.Decode.Add(i);
        if(samples.Decode.Count!=4096||samples.Decode.P95()!=3995)throw new InvalidDataException("Bounded trial samples");
        samples.Reset();if(samples.Snapshot().DecodeP95.HasValue||samples.Queue.Count!=0)throw new InvalidDataException("Trial window reset");
    }
}
