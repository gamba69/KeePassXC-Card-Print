namespace KeePassXCCardPrint.Services;

// Caller serializes access. A monotonic, bounded five-second window; counts
// actual events, not the reciprocal of the last inter-frame interval.
internal sealed class LiveFrameRates
{
    internal const int WindowMs=5000;
    private const int MaxEvents=4096;
    private readonly Queue<long>[] _events=[new(),new(),new()];
    private long _started,_recognitionStarted;
    internal void Reset(long now)
    {
        foreach(var q in _events)q.Clear();_started=_recognitionStarted=now;
    }
    internal void ResetRecognition(long now)
    { _events[1].Clear();_recognitionStarted=now; }
    private static void Trim(Queue<long> q,long now)
    {while(q.TryPeek(out long at)&&now-at>=WindowMs)q.Dequeue();}
    internal void Mark(int kind,long now)
    {
        var q=_events[kind];Trim(q,now);
        if(q.Count==MaxEvents)q.Dequeue();q.Enqueue(now);
    }
    internal (double Receive,double Recognition,double Preview) Read(long now)
    {
        foreach(var q in _events)Trim(q,now);
        double duration=Math.Clamp(now-_started,1000,WindowMs)/1000d;
        double recognitionDuration=Math.Clamp(now-_recognitionStarted,1000,WindowMs)/1000d;
        return (_events[0].Count/duration,_events[1].Count/recognitionDuration,_events[2].Count/duration);
    }
    // The dashboard needs actual cadence variations, not quantized five-second counts.
    internal (double Receive,double Recognition,double Preview) ReadTrend(long now)
        =>(Trend(_events[0],now,_started),Trend(_events[1],now,_recognitionStarted),Trend(_events[2],now,_started));
    private double Trend(Queue<long> events,long now,long started)
    {
        Trim(events,now);
        long first=0,last=0;int count=0;
        foreach(long at in events)
        {
            if(at>now||now-at>=1000)continue;
            if(count++==0)first=at;
            last=at;
        }
        if(count==0)return 0;
        if(count==1||last==first)return count*1000d/Math.Clamp(now-started,250,1000);
        double mean=(last-first)/(double)(count-1);
        // Include an overdue next frame in the denominator, rather than reporting
        // a healthy cadence indefinitely while the stream is stalled.
        double span=Math.Max(last-first,now-first-mean);
        return (count-1)*1000d/span;
    }
}
