namespace KeePassXCCardPrint.Services;

// A single bounded initial DXGI inventory. A driver call cannot be aborted by
// managed code. Its owner remains alive if it stalls, but subsequent consumers
// never wait for it or launch a competing probe. Keep the selected snapshot
// stable for the process lifetime (including the fallback / calibration key).
internal sealed class CameraHardwareSnapshot
{
    private readonly Lazy<Task<string>> _probe;
    private readonly int _timeout;
    private readonly Action<string>? _stage;
    private string? _snapshot;
    internal CameraHardwareSnapshot(Func<string> read,int timeoutMilliseconds,Action<string>? stage=null)
    {
        _timeout=timeoutMilliseconds;_stage=stage;
        _probe=new Lazy<Task<string>>(()=>Task.Factory.StartNew(()=>
        {
            stage?.Invoke("DXGI query enter");
            try
            {
                string result=read();stage?.Invoke("DXGI query returned");return result;
            }
            catch(Exception){stage?.Invoke("DXGI query failed");return "";}
        },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default));
    }
    internal string Get()
    {
        if(Volatile.Read(ref _snapshot) is { } cached)return cached;
        Task<string> probe=_probe.Value;
        // Wait only on the first snapshot, never on the underlying driver after
        // the deadline. Task.Wait(timeout) does not require a pool timer callback.
        bool ready=probe.Wait(_timeout);
        string value=ready?probe.GetAwaiter().GetResult():"";
        string? previous=Interlocked.CompareExchange(ref _snapshot,value,null);
        if(previous is null&&!ready)_stage?.Invoke("deadline; CPU-only inventory until restart");
        return previous??value;
    }
    internal static void Verify()
    {
        int calls=0;
        var good=new CameraHardwareSnapshot(()=>{Interlocked.Increment(ref calls);return "adapter";},5000);
        for(int i=0;i<100;i++)if(good.Get()!="adapter")throw new InvalidDataException("Camera inventory snapshot");
        if(calls!=1)throw new InvalidDataException("Camera inventory repeated native query");
        using var release=new ManualResetEventSlim(false);
        var stuck=new CameraHardwareSnapshot(()=>{Interlocked.Increment(ref calls);release.Wait();return "late adapter";},20);
        try
        {
            if(stuck.Get()!=""||stuck.Get()!="")throw new InvalidDataException("Camera inventory deadline fallback");
        }
        finally
        {
            release.Set();stuck._probe.Value.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        }
        if(stuck.Get()!=""||calls!=2)throw new InvalidDataException("Camera inventory stable fallback");
    }
}
