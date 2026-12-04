namespace KeePassXCCardPrint.Services;

// Caller serializes access. A monotonic, bounded five-second window; counts
// actual events, not the reciprocal of the last inter-frame interval.
internal sealed class LiveFrameRates
{
    internal const int WindowMs=5000;
    private const int MaxEvents=4096;
    private readonly Queue<long>[] _events=[new(),new(),new()];
    private long _started;
    internal void Reset(long now)
    {
        foreach(var q in _events)q.Clear();_started=now;
    }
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
        return (_events[0].Count/duration,_events[1].Count/duration,_events[2].Count/duration);
    }
}
