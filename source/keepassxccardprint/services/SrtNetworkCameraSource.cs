using System.Diagnostics;
using System.Security.Cryptography;
using SkiaSharp;

namespace KeePassXCCardPrint.Services;

internal static class SrtNetworkCameraSource
{
    internal static async Task Run(NetworkCameraProfile p,Uri uri,Func<SKBitmap,int,string,double,double?,bool> emit,CancellationToken ct,Action<string>? streamCodec)
    {
        using var receiver=await SrtNative.Connect(p,uri,ct).ConfigureAwait(false);
        using var demux=new MpegTsVideoDemuxer();
        using var decoder=new AdaptiveVideoDecoder(p.Decoder,p.DecoderFallback,streamCodec);
        byte[] buffer=new byte[65536];
        var watch=Stopwatch.StartNew();long last=-1,deadline=p.TimeoutSeconds*1000L;
        try
        {
            bool Picture(string codec,byte[] unit,long? time)
            {
                ct.ThrowIfCancellationRequested();
                long now=watch.ElapsedMilliseconds;
                if(now>=deadline)throw new NetworkCameraException(NetworkCameraState.Timeout,decoder.LastFailure);
                bool due=last<0||now-last>=1000/p.Fps;
                var timer=Stopwatch.StartNew();
                var image=decoder.Decode(codec,unit,time??now*10000,due);
                if(image is null)return false;
                double decodeMs=timer.Elapsed.TotalMilliseconds;long complete=watch.ElapsedMilliseconds;
                double elapsed=last<0?complete:complete-last;last=complete;deadline=complete+p.TimeoutSeconds*1000L;
                return emit(image,unit.Length,"SRT / "+decoder.Format,elapsed,decodeMs);
            }
            while(true)
            {
                ct.ThrowIfCancellationRequested();
                if(watch.ElapsedMilliseconds>=deadline)throw new NetworkCameraException(NetworkCameraState.Timeout,decoder.LastFailure);
                int n=receiver.Read(buffer);
                // Keep the decoder on one worker after Connect (native MF/D3D resources).
                if(n==0){if(ct.WaitHandle.WaitOne(5))ct.ThrowIfCancellationRequested();continue;}
                // The bridge checks actual receive KM state before returning data.
                if(demux.Push(buffer.AsSpan(0,n),Picture))return;
            }
        }
        finally{CryptographicOperations.ZeroMemory(buffer);}
    }
}
