using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using SkiaSharp;

namespace KeePassXCCardPrint.Services;

internal static class SrtNetworkCameraSource
{
    internal const int BatchBytes=65536, QueueBatches=128;
    private sealed record Packet(byte[] Bytes,int Length,long At,long Epoch):IDisposable
    {
        public void Dispose()=>ArrayPool<byte>.Shared.Return(Bytes,clearArray:true);
    }

    // Only the transport worker accesses the socket. On overload, explicitly mark
    // a gap; the consumer discards parser/decoder state before consuming new bytes.
    private static void Receive(SrtNative receiver,BlockingCollection<Packet> queue,int timeout,CancellationToken ct,Action<string>? diagnostic)
    {
        byte[] scratch=new byte[BatchBytes];byte[]? batch=null;
        int length=0;long first=0,nextStats=0,epoch=0,lastRx=Environment.TickCount64;string stats="";
        long messages=0,bytes=0;
        void Flush()
        {
            if(batch is null)return;
            var packet=new Packet(batch,length,first,epoch);batch=null;length=0;
            if(queue.TryAdd(packet))return;
            int dropped=0;
            while(queue.TryTake(out var old)){old.Dispose();dropped++;}
            // Ownership moves to the replacement record; the old record is not disposed twice.
            packet=packet with {Epoch=++epoch};
            if(!queue.TryAdd(packet)){packet.Dispose();throw new NetworkCameraException(NetworkCameraState.Error,"SRT: compressed transport queue overflow");}
            diagnostic?.Invoke(FormattableString.Invariant($"SRT RECOVERY queue overflow; discarded batches {dropped}"));
        }
        try
        {
            while(!ct.IsCancellationRequested)
            {
                int n=receiver.Read(scratch);long now=Environment.TickCount64;
                if(batch is not null&&(n==0||length+n>BatchBytes||now-first>=5))Flush();
                if(n>0)
                {
                    lastRx=now;messages++;bytes+=n;
                    if(batch is null){batch=ArrayPool<byte>.Shared.Rent(BatchBytes);first=now;}
                    scratch.AsSpan(0,n).CopyTo(batch.AsSpan(length));length+=n;
                    if(length==BatchBytes)Flush();
                }
                if(now>=nextStats)
                {
                    nextStats=now+1000;
                    if(NetworkCameraSource.CollectDiagnostics){stats=receiver.Statistics();diagnostic?.Invoke(stats+FormattableString.Invariant($" · APP Q {queue.Count}/{QueueBatches} · messages {messages} / bytes {bytes}"));}
                }
                if(now-lastRx>=timeout*1000L)throw new NetworkCameraException(NetworkCameraState.Timeout,"SRT: no transport data");
                if(n==0&&ct.WaitHandle.WaitOne(2))break;
            }
        }
        catch(NetworkCameraException ex)
        {throw new NetworkCameraException(ex.State,ex.Detail+(stats.Length>0?" · "+stats:""));}
        finally
        {
            if(batch is not null)ArrayPool<byte>.Shared.Return(batch,clearArray:true);
            CryptographicOperations.ZeroMemory(scratch);queue.CompleteAdding();
        }
    }

    // Demux runs on its own worker: even a CPU-bound decoder cannot cause TS
    // messages to pile up behind picture conversion. The AU queue owns copies.
    private static void Demux(BlockingCollection<Packet> packets,SrtAccessUnitQueue units,CancellationToken ct,Action<string>? diagnostic,Action<double> report)
    {
        using var demux=new MpegTsVideoDemuxer();long epoch=0;double total=0;
        void Gap(string reason){units.Gap();diagnostic?.Invoke("SRT RECOVERY "+reason);}
        try
        {
            foreach(var packet in packets.GetConsumingEnumerable(ct))using(packet)
            {
                if(packet.Epoch!=epoch){epoch=packet.Epoch;demux.Reset();Gap("transport queue gap");}
                long start=Stopwatch.GetTimestamp();
                demux.Push(packet.Bytes.AsSpan(0,packet.Length),(codec,bytes,time)=>
                {
                    bool key=AdaptiveVideoDecoder.Inspect(bytes,codec=="H265").Key;
                    string? recovery=units.Offer(codec,bytes,time,packet.At,key);
                    if(recovery is not null)diagnostic?.Invoke("SRT RECOVERY "+recovery);
                    return false;
                },()=>Gap("MPEG-TS discontinuity"));
                total+=Stopwatch.GetElapsedTime(start).TotalMilliseconds;report(total);
            }
        }
        finally{units.Complete();}
    }

    internal static async Task Run(NetworkCameraProfile p,Uri uri,Func<SKBitmap,int,string,double,double?,bool> emit,CancellationToken ct,Action<string>? streamCodec,Action<string>? diagnostic=null)
    {
        if(LiveVideoSetup.Current.Value is null&&((p.Decoder is "auto" or "hardware" or "software")||p.DecoderFallback))
        {diagnostic?.Invoke("SRT STAGE decoder probe");VideoDecoderManager.ProbeAll(false,ct);}
        diagnostic?.Invoke("SRT STAGE transport connect");
        using var receiver=await SrtNative.Connect(p,uri,ct).ConfigureAwait(false);
        diagnostic?.Invoke("SRT STAGE transport connected");
        using var packets=new BlockingCollection<Packet>(QueueBatches);
        using var accessUnits=new SrtAccessUnitQueue();
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        double demuxTotal=0;
        var reader=Task.Factory.StartNew(()=>Receive(receiver,packets,p.TimeoutSeconds,stop.Token,diagnostic),CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
        var parser=Task.Factory.StartNew(()=>Demux(packets,accessUnits,stop.Token,diagnostic,value=>Volatile.Write(ref demuxTotal,value)),CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
        var tuning=new HevcWorkerTuning(Environment.ProcessorCount);
        AdaptiveVideoDecoder decoder=new(p.Decoder,p.DecoderFallback,streamCodec,tuning);
        var governor=new NativeVideoGovernor();
        var watch=Stopwatch.StartNew();long lastOutput=-1,deadline=p.TimeoutSeconds*1000L,epoch=-1,nextStage=0;
        int recoveriesWithoutPicture=0,resets=0;long processed=0,pictures=0,decoded=0,priorIngress=0,priorAt=0;
        double decodeTotal=0; (int Workers,double NativeMs,double ColorMs)? cpu=null;
        try
        {
            while(true)
            {
                ct.ThrowIfCancellationRequested();
                if(reader.IsFaulted)reader.GetAwaiter().GetResult();
                if(parser.IsFaulted)parser.GetAwaiter().GetResult();
                long now=watch.ElapsedMilliseconds;
                if(now>=deadline)
                {
                    var timeoutStats=accessUnits.Stats(Environment.TickCount64);
                    if(decoder.RecoverLiveTestTimeout(timeoutStats.Ingress,timeoutStats.Skipped,timeoutStats.Age,p.Fps)){deadline=now+p.TimeoutSeconds*1000L;recoveriesWithoutPicture=0;}
                    else
                    {
                        if(recoveriesWithoutPicture++!=0)throw new NetworkCameraException(NetworkCameraState.VideoDecodeFailed,"SRT: transport active but no decoded picture after recovery · "+decoder.LastFailure);
                        accessUnits.Gap();diagnostic?.Invoke("SRT RECOVERY picture timeout; wait for keyframe");deadline=now+p.TimeoutSeconds*1000L;
                    }
                }
                if(now>=nextStage)
                {
                    nextStage=now+1000;var stats=accessUnits.Stats(Environment.TickCount64);
                    decoder.ObserveLive(stats.Ingress,stats.Skipped,stats.Age,p.Fps);
                    double inputFps=(stats.Ingress-priorIngress)*1000d/Math.Max(1,now-priorAt);priorIngress=stats.Ingress;priorAt=now;
                    if(NetworkCameraSource.CollectDiagnostics)
                    {
                        string detail=FormattableString.Invariant($"SRT PIPE queue age {stats.Age} ms / depth {stats.Count} · ingress {inputFps:F1} fps / AU {stats.Ingress} / skipped {stats.Skipped} / disposable {stats.Disposable} · units {processed} / decoded {decoded} / output {pictures} · demux {Volatile.Read(ref demuxTotal):F1} ms / decode {decodeTotal:F1} ms · discontinuities {resets}");
                        if(cpu is { } c)detail+=FormattableString.Invariant($" · CPU workers {c.Workers} / native {c.NativeMs:F1} ms / color {c.ColorMs:F1} ms");
                        diagnostic?.Invoke(detail+accessUnits.Structure()+governor.Report()+decoder.ColorReport);
                    }
                }
                if(decoder.TakeReadyColor() is { } ready)
                {
                    if(!accessUnits.IsCurrent(epoch)){ScannerPixels.ClearAndDispose(ready);continue;}
                    long presented=watch.ElapsedMilliseconds;
                    // An asynchronous fixed-FPS GPU pipeline may finish multiple queued pictures.
                    // Enforce the output cap at publication as well as at submission.
                    if(p.Fps>0&&lastOutput>=0&&presented-lastOutput<1000d/p.Fps){ScannerPixels.ClearAndDispose(ready);continue;}
                    double interval=lastOutput<0?presented:presented-lastOutput;
                    lastOutput=presented;deadline=presented+p.TimeoutSeconds*1000L;recoveriesWithoutPicture=0;
                    pictures++;governor.Published(presented,decoder.OutputTime);
                    if(emit(ready,decoder.OutputBytes,"SRT / "+decoder.Format,interval,null))return;
                    continue;
                }
                using var unit=accessUnits.Take(50,ct);
                if(unit is null)
                {
                    if(parser.IsCompleted){parser.GetAwaiter().GetResult();reader.GetAwaiter().GetResult();throw new NetworkCameraException(NetworkCameraState.Error,"SRT: transport ended");}
                    continue;
                }
                if(unit.Epoch!=epoch)
                {
                    if(epoch>=0)
                    {
                        // Keep a healthy GPU device across verified random-access epochs.
                        // Preserve the original CPU and legacy decoder recovery policy.
                        if(!decoder.TryRecoverHardwareAtRandomAccess())
                        {decoder.Dispose();decoder=new AdaptiveVideoDecoder(p.Decoder,p.DecoderFallback,streamCodec,tuning);}
                        resets++;
                    }
                    epoch=unit.Epoch;
                    diagnostic?.Invoke("SRT STAGE random access picture");
                }
                now=watch.ElapsedMilliseconds;
                // Continue feeding reference pictures; only suppress expensive pixel
                // conversion for old delta frames. A recovery key is always eligible.
                long age=Math.Max(0,Environment.TickCount64-unit.At);
                bool due=governor.Due(p,now,age,unit.Key)&&(unit.Key||LiveVideoTiming.CompressedFresh(unit.At,Environment.TickCount64));
                if(age>=250&&unit.Disposable){accessUnits.MarkConsumerDiscard();continue;}
                long start=Stopwatch.GetTimestamp();var image=decoder.Decode(unit.Codec,unit.Bytes,unit.Time??now*10000,due,governor.Pressure,p.Fps==0,accessUnits.WakeConsumer);
                double decodeMs=Stopwatch.GetElapsedTime(start).TotalMilliseconds;decodeTotal+=decodeMs;processed++;governor.Observe(decodeMs,due?image is null?(bool?)null:true:false);
                cpu=decoder.CpuTiming;decoded+=decoder.DecodedPictures??(image is null?0:1);
                if(image is null)continue;
                if(!accessUnits.IsCurrent(unit.Epoch)){ScannerPixels.ClearAndDispose(image);continue;}
                pictures++;governor.Published(now,decoder.OutputTime??unit.Time);
                long complete=watch.ElapsedMilliseconds;
                double elapsed=lastOutput<0?complete:complete-lastOutput;
                lastOutput=complete;deadline=complete+p.TimeoutSeconds*1000L;recoveriesWithoutPicture=0;
                if(emit(image,unit.Bytes.Length,"SRT / "+decoder.Format,elapsed,decodeMs))return;
            }
        }
        finally
        {
            stop.Cancel();
            try{reader.GetAwaiter().GetResult();}catch when(reader.IsFaulted||reader.IsCanceled){}
            try{parser.GetAwaiter().GetResult();}catch when(parser.IsFaulted||parser.IsCanceled){}
            while(packets.TryTake(out var packet))packet.Dispose();decoder.Dispose();
        }
    }
}
