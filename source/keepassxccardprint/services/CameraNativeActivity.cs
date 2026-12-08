namespace KeePassXCCardPrint.Services;

// One activity object per connection attempt. Fixed stage names only, never
// endpoints, options, credentials, packet contents or arbitrary exception text.
internal sealed class CameraNativeActivity:IDisposable
{
    internal static readonly AsyncLocal<CameraNativeActivity?> Current=new();
    private static long _nextId;
    private readonly long _id=Interlocked.Increment(ref _nextId);
    private readonly bool _record;
    private readonly CameraNativeActivity? _previous;
    private readonly CancellationTokenRegistration _registration;
    private string _input="not started",_decoder="not started";
    private int _stopping,_finished;
    internal CameraNativeActivity(CancellationToken ct,bool record=true)
    {
        _record=record;_previous=Current.Value;Current.Value=this;
        if(record)Mark("start");
        _registration=ct.Register(static state=>((CameraNativeActivity)state!).BeginStop(),this);
    }
    internal static Task Start(Action action)=>Task.Factory.StartNew(action,CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
    internal void SetInput(string stage)=>Volatile.Write(ref _input,stage);
    internal void SetDecoder(string stage)=>Volatile.Write(ref _decoder,stage);
    internal string Snapshot()=>"input="+Volatile.Read(ref _input)+"; decoder="+Volatile.Read(ref _decoder);
    private void Mark(string stage)=>CameraLifecycleLog.Mark("native session "+_id+" / "+stage+" / "+Snapshot());
    internal void BeginStop()
    {
        if(Interlocked.Exchange(ref _stopping,1)!=0||!_record)return;
        Mark("stop requested");
        // Diagnostics only: never abort or free a running unmanaged call.
        _=Task.Run(async()=>
        {
            await Task.Delay(3000).ConfigureAwait(false);
            if(Volatile.Read(ref _finished)!=0)return;
            Mark("still stopping after 3s");
            await Task.Delay(7000).ConfigureAwait(false);
            if(Volatile.Read(ref _finished)==0)Mark("still stopping after 10s");
        });
    }
    internal static void Finish(Action cancel,Action releaseDecoder,Task producer,CameraNativeActivity activity)
    {
        try{cancel();}
        finally
        {
            try{releaseDecoder();}
            finally
            {
                try{producer.GetAwaiter().GetResult();}
                catch when(producer.IsFaulted||producer.IsCanceled){}
                if(activity._record)activity.Mark("transport joined");
            }
        }
    }
    public void Dispose()
    {
        Volatile.Write(ref _finished,1);_registration.Dispose();
        if(_record)Mark("complete");
        if(ReferenceEquals(Current.Value,this))Current.Value=_previous;
    }
    internal static void Verify()
    {
        using var ct=new CancellationTokenSource();
        using var activity=new CameraNativeActivity(ct.Token,false);
        activity.SetInput("avformat_close_input");activity.SetDecoder("avcodec_free_context");
        if(activity.Snapshot()!="input=avformat_close_input; decoder=avcodec_free_context")throw new InvalidDataException("Native activity stage");
        var closing=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var released=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool ownThread=false,cancelFirst=false;
        Task worker=Start(()=>
        {
            ownThread=!Thread.CurrentThread.IsThreadPoolThread&&ReferenceEquals(Current.Value,activity);
            Finish(ct.Cancel,()=>{cancelFirst=ct.IsCancellationRequested;released.TrySetResult();},closing.Task,activity);
        });
        try
        {
            released.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            if(!ownThread||!cancelFirst||worker.IsCompleted)throw new InvalidDataException("Native stop ownership/order");
        }
        finally{closing.TrySetResult();worker.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();}
    }
}
