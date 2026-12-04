namespace KeePassXCCardPrint.Services;

// Session-local trials at natural decoder reopen boundaries. No mid-GOP restarts.
internal sealed class HevcWorkerTuning
{
    private readonly int[] _candidates;
    private readonly Dictionary<int,double> _scores=new();
    private int _active,_warmup,_count;private double _sum;
    internal HevcWorkerTuning(int logical)
    {
        int baseline=SoftwareHevcDecoder.WorkerBudget(logical);
        _candidates=new[]{baseline,Math.Min(16,Math.Max(1,logical-1)),Math.Max(1,baseline*2/3)}.Distinct().ToArray();
    }
    internal int Next()
    {
        if(_active>0&&_count>=6)_scores[_active]=_sum/_count;
        int next=_candidates.FirstOrDefault(x=>!_scores.ContainsKey(x));
        if(next==0)next=_scores.OrderBy(x=>x.Value).First().Key;
        _active=next;_warmup=_count=0;_sum=0;return next;
    }
    internal void Observe(int workers,double nativeMs)
    {
        if(workers!=_active||nativeMs<=0||!double.IsFinite(nativeMs)||_warmup++<2||_count>=24)return;
        _sum+=nativeMs;_count++;
    }
}
