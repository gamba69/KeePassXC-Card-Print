using System.Collections.Concurrent;
using System.Globalization;

namespace KeePassXCCardPrint.Services;

internal static class CameraLifecycleLog
{
    private static readonly ConcurrentQueue<string> Queue=new();
    private static int _queued,_scheduled;
    internal static void Mark(string stage)
    {
        if(Interlocked.Increment(ref _queued)>128){Interlocked.Decrement(ref _queued);return;}
        Queue.Enqueue(DateTimeOffset.UtcNow.ToString("O",CultureInfo.InvariantCulture)+" "+stage);
        Schedule();
    }
    private static void Schedule()
    {if(Interlocked.CompareExchange(ref _scheduled,1,0)==0)_=Task.Run(Drain);}
    private static void Drain()
    {
        try
        {
            while(Queue.TryDequeue(out var line))
            {
                Interlocked.Decrement(ref _queued);
                try
                {
                    string root=SettingsLocation.AppDataRoot;Directory.CreateDirectory(root);
                    string file=Path.Combine(root,"camera-lifecycle.log");
                    if(File.Exists(file)&&new FileInfo(file).Length>=65536)
                        File.Move(file,file+".previous",true);
                    File.AppendAllText(file,line+Environment.NewLine);
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException){}
            }
        }
        finally
        {
            Interlocked.Exchange(ref _scheduled,0);
            if(!Queue.IsEmpty)Schedule();
        }
    }
}
