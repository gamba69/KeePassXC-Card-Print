namespace KeePassXCCardPrint.Services;

internal static class IndependentVideoFrameSelfTests
{
    private sealed class Frame(int id):IDisposable
    {
        internal int Id=>id;
        internal int Releases;
        public void Dispose()=>Interlocked.Increment(ref Releases);
    }
    private static void Require(bool value,string message)
    {if(!value)throw new InvalidOperationException("Independent video frames: "+message);}
    internal static void Run()
    {
        using var queue=new IndependentVideoFrames<Frame>();
        var a=new Frame(1);var b=new Frame(2);var c=new Frame(3);
        queue.Offer(a);queue.Offer(b);queue.Offer(c);
        Require(a.Releases==1&&b.Releases==1&&queue.Dropped==2&&queue.Received==3,"bounded latest slot");
        Require(queue.TryTake(out var last)&&ReferenceEquals(last,c)&&last!.Id==3,"latest frame");
        last!.Dispose();Require(c.Releases==1,"consumer ownership");
        var d=new Frame(4);queue.Offer(d);queue.Complete();queue.Dispose();
        Require(d.Releases==1,"shutdown clears queued frame");
        var e=new Frame(5);queue.Offer(e);Require(e.Releases==1,"rejected frame ownership");
        // Slow consumer must not prevent the producer from replacing frames.
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var entered=new ManualResetEventSlim();using var produced=new ManualResetEventSlim();
        int n=0;var all=new System.Collections.Concurrent.ConcurrentBag<Frame>();
        IndependentVideoPipeline.Run<Frame>(async ct=>
        {
            int i=Interlocked.Increment(ref n);
            if(i==2)await Task.Run(()=>entered.Wait(ct),ct).ConfigureAwait(false);
            if(i>16){produced.Set();await Task.Delay(Timeout.Infinite,ct).ConfigureAwait(false);}
            var f=new Frame(i);all.Add(f);return f;
        },f=>
        {
            entered.Set();Require(produced.Wait(TimeSpan.FromSeconds(3)),"reader blocked by consumer");return true;
        },timeout.Token).GetAwaiter().GetResult();
        Require(all.Count==16&&all.All(f=>f.Releases==1),"all ownership released once");
        var lone=new Frame(17);int reads=0,polls=0;bool waiting=false;
        IndependentVideoPipeline.Run<Frame>(async ct=>
        {
            if(Interlocked.Increment(ref reads)==1)return lone;
            await Task.Delay(Timeout.Infinite,ct).ConfigureAwait(false);
            throw new InvalidOperationException("Unexpected second frame");
        },_=>{waiting=true;return false;},timeout.Token,
            pump:()=>waiting&&++polls>=3,pending:()=>waiting).GetAwaiter().GetResult();
        Require(lone.Releases==1&&polls==3,"drain worker without additional ingress");
    }
}
