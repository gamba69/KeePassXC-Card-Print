namespace KeePassXCCardPrint.Services;

// Owned by the scanner dispatcher. The worker owns teardown until completion;
// a timeout changes only the UI wait, never the lifetime of native pointers.
internal sealed class CameraShutdown(bool record=true)
{
    private Task _completion=Task.CompletedTask;
    private Task? _timedOut;
    internal bool Pending=>!_completion.IsCompleted;
    internal void Begin(Func<Task> stop,bool hasSession)
    {
        if(!hasSession)return;
        if(record)CameraLifecycleLog.Mark("stop requested");
        var previous=_completion;
        Volatile.Write(ref _timedOut,null);
        var current=CameraNativeActivity.Start(()=>
        {
            try{stop().GetAwaiter().GetResult();if(record)CameraLifecycleLog.Mark("stop complete");}
            catch(Exception ex){if(record)CameraLifecycleLog.Mark("stop failed: "+NetworkCameraSource.SafeFailure(ex));}
        });
        _completion=Task.WhenAll(previous,current);
    }
    internal async Task<bool> WaitAsync(int milliseconds=5000)
    {
        var completion=_completion;
        if(ReferenceEquals(Volatile.Read(ref _timedOut),completion)&&!completion.IsCompleted)return false;
        try{await completion.WaitAsync(TimeSpan.FromMilliseconds(milliseconds)).ConfigureAwait(false);return true;}
        catch(TimeoutException){Volatile.Write(ref _timedOut,completion);if(record)CameraLifecycleLog.Mark("stop deadline: session cleanup pending");return false;}
    }
    internal static void Verify()
    {
        CameraNativeActivity.Verify();
        CameraHardwareSnapshot.Verify();
        var shutdown=new CameraShutdown(false);
        for(int i=0;i<100;i++)
        {
            using var cancel=new CancellationTokenSource();
            var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int disposed=0;
            shutdown.Begin(async()=>{await cancel.CancelAsync().ConfigureAwait(false);started.TrySetResult();await release.Task.ConfigureAwait(false);Interlocked.Increment(ref disposed);},true);
            try
            {
                started.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                if(!cancel.IsCancellationRequested||!shutdown.Pending)throw new InvalidDataException("Camera shutdown cancellation order");
                if(i==0)
                {
                    if(shutdown.WaitAsync(10).GetAwaiter().GetResult())throw new InvalidDataException("Camera shutdown deadline");
                    // A timed-out session must return immediately while still owned.
                    var repeated=shutdown.WaitAsync();
                    if(!repeated.IsCompletedSuccessfully||repeated.Result||!shutdown.Pending)
                        throw new InvalidDataException("Camera shutdown repeated pending wait");
                }
                if(Volatile.Read(ref disposed)!=0)throw new InvalidDataException("Camera shutdown released live ownership");
            }
            finally
            {
                release.TrySetResult();
                // The UI wait intentionally short-circuits after a timeout. Signal
                // release is not completion: await the actual ownership task with
                // its own bounded deadline, even if an assertion above failed.
                shutdown._completion.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            }
            if(!shutdown.WaitAsync().GetAwaiter().GetResult()||shutdown.Pending||Volatile.Read(ref disposed)!=1)
                throw new InvalidDataException("Camera shutdown completion");
        }
    }
}
