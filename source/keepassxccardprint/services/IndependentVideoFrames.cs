using System.Runtime.ExceptionServices;
using System.Threading.Channels;

namespace KeePassXCCardPrint.Services;

// Only for complete independent frames (JPEG or raw pixels), never compressed
// predictive access units. One queued frame, one reader-owned frame and one
// consumer-owned frame. The caller transfers ownership on Offer.
internal sealed class IndependentVideoFrames<T> : IDisposable where T:class,IDisposable
{
    private readonly Channel<T> _channel;
    private long _received,_dropped;
    internal IndependentVideoFrames()
    {
        _channel=Channel.CreateBounded<T>(new BoundedChannelOptions(1)
        {SingleReader=true,SingleWriter=true,FullMode=BoundedChannelFullMode.DropOldest,AllowSynchronousContinuations=false},
        old=>{Interlocked.Increment(ref _dropped);old.Dispose();});
    }
    internal long Received=>Interlocked.Read(ref _received);
    internal long Dropped=>Interlocked.Read(ref _dropped);
    internal void Offer(T frame)
    {
        if(_channel.Writer.TryWrite(frame))Interlocked.Increment(ref _received);
        else frame.Dispose();
    }
    internal void Complete(Exception? error=null)=>_channel.Writer.TryComplete(error);
    internal ValueTask<bool> Wait(CancellationToken ct)=>_channel.Reader.WaitToReadAsync(ct);
    internal bool TryTake(out T? frame)=>_channel.Reader.TryRead(out frame);
    public void Dispose(){Complete();while(_channel.Reader.TryRead(out var frame))frame.Dispose();}
}

internal static class IndependentVideoPipeline
{
    // The producer is independent of CPU conversion. All work is joined before
    // the caller disposes its reader/stream. Successful emit transfers bitmap ownership.
    internal static async Task Run<T>(Func<CancellationToken,Task<T>> receive,Func<T,bool> consume,
        CancellationToken ct,Action<long,long>? metrics=null,Func<bool>? pump=null,Func<bool>? pending=null) where T:class,IDisposable
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var frames=new IndependentVideoFrames<T>();
        Exception? failure=null;
        var producer=Task.Run(async()=>
        {
            try{while(!stop.IsCancellationRequested)frames.Offer(await receive(stop.Token).ConfigureAwait(false));}
            catch(Exception ex){failure=ex;}
            finally{frames.Complete();}
        });
        try
        {
            long next=0;
            void Report()
            {
                long now=Environment.TickCount64;
                if(now>=next){next=now+1000;metrics?.Invoke(frames.Received,frames.Dropped);}
            }
            while(true)
            {
                stop.Token.ThrowIfCancellationRequested();
                if(pump?.Invoke()==true)return;
                // A worker can finish before the next network picture. Keep one
                // outstanding channel wait; poll only while jobs are in flight.
                var wait=frames.Wait(stop.Token).AsTask();
                while(!wait.IsCompleted&&pending?.Invoke()==true)
                {
                    if(await Task.WhenAny(wait,Task.Delay(8,stop.Token)).ConfigureAwait(false)==wait)break;
                    stop.Token.ThrowIfCancellationRequested();
                    if(pump?.Invoke()==true)return;
                    Report();
                }
                if(!await wait.ConfigureAwait(false))break;
                if(!frames.TryTake(out var frame)||frame is null)continue;
                using(frame)
                {
                    stop.Token.ThrowIfCancellationRequested();
                    if(consume(frame))return;
                }
                Report();
            }
            await producer.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if(failure is not null)ExceptionDispatchInfo.Capture(failure).Throw();
        }
        finally{stop.Cancel();await producer.ConfigureAwait(false);}
    }
}
