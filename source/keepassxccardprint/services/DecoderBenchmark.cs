using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using SkiaSharp;

namespace KeePassXCCardPrint.Services;

internal readonly record struct BenchmarkSize(int Width,int Height,int Rate)
{
    public override string ToString()=>$"{Width} × {Height}";
}
internal sealed record DecoderBenchmarkResult(string Id,string Codec,int Width,int Height,string Mode,string Status,
    double Fps,double Cpu,double CallP95,int Inputs,int Pictures,int Dropped,double Seconds,string ActualMode,double IntervalP95=0,double MaxGap=0,string Error="",int TargetFps=30,string CpuPlan="",long QueueSkipped=0,long QueuePeak=0)
{
    internal bool Valid=>Status=="ok"&&double.IsFinite(Fps)&&Fps>0;
    internal bool Sustainable=>Valid&&TargetFps>0&&Fps>=TargetFps*.95&&Inputs>=TargetFps*9.5&&Pictures>=Inputs*.95&&QueueSkipped==0&&QueuePeak<=250&&IntervalP95<=2250d/TargetFps&&MaxGap<=Math.Max(250,4000d/TargetFps);
    internal string Report=>FormattableString.Invariant($"{Width}×{Height} / {ActualMode}: {Status}; {Fps:F1}/{TargetFps} FPS; CPU plan {CpuPlan}; queue skipped {QueueSkipped}; queue peak {QueuePeak} ms; CPU {Cpu:F1}%; output P95 {IntervalP95:F1} ms / max {MaxGap:F1} ms; call P95 {CallP95:F1} ms; input {Inputs}; pictures {Pictures}; dropped {Dropped}; {Seconds:F2} s {Error}");
}
internal readonly record struct BenchmarkProgress(string Phase,string Mode,double Current,double Fraction);
internal sealed record DecoderBenchmarkCache(string Fingerprint,DecoderBenchmarkResult[] Results);
[JsonSerializable(typeof(DecoderBenchmarkCache))]
internal partial class DecoderBenchmarkJson:JsonSerializerContext { }

// Synthetic public data only. Separate from cloud settings and decoder compatibility cache.
internal static class DecoderBenchmark
{
    internal static readonly BenchmarkSize[] Sizes=[new(1280,720,4),new(1920,1080,8),new(2560,1440,12),new(3840,2160,20)];
    internal static readonly string[] Codecs=["H264","H265","Main10"];
    internal const int SourceFps=30,Frames=300;
    internal static readonly int[] Rates=[5,10,12,15,24,25,30,60];
    internal static readonly AsyncLocal<AvCodecThreadTuning.Plan?> CpuOverride=new();
    internal static string PlanKey(AvCodecThreadTuning.Plan plan)=>$"{plan.Workers}/{plan.Mode}/{plan.ColorWorkers}";
    internal static AvCodecThreadTuning.Plan DefaultPlan=>AvCodecThreadTuning.Baseline(Environment.ProcessorCount);
    private const int MaxBytes=64*1024*1024;
    private const string Revision="benchmark-v3";
    private static string Root=>Path.Combine(SettingsLocation.AppDataRoot,"scanner-benchmark");
    private static string Streams=>Path.Combine(Root,Revision);
    private static string CachePath=>Path.Combine(Root,"results.json");
    private static readonly SemaphoreSlim Work=new(1,1);
    private static readonly object Gate=new();
    private static DecoderBenchmarkCache? _cache;
    private static string? _fingerprint,_runtimeVersion;
    private static string PathFor(BenchmarkSize s,string codec)
    {
        if(!Sizes.Contains(s)||!Codecs.Contains(codec))throw new ArgumentException("Benchmark format");
        return Path.Combine(Streams,$"{s.Width}x{s.Height}-{codec}.annexb");
    }
    internal static (int Count,long Bytes) Inventory()
    {
        int count=0;long bytes=0;
        foreach(var s in Sizes)foreach(var codec in Codecs)
        {
            string path=PathFor(s,codec);var f=new FileInfo(path);if(f.Exists&&f.Length is >0 and <=MaxBytes){count++;bytes+=f.Length;}
            foreach(string revision in new[]{"benchmark-v1","benchmark-v2"}){var legacy=new FileInfo(Path.Combine(Root,revision,Path.GetFileName(path)));if(legacy.Exists)bytes+=legacy.Length;}
        }
        return(count,bytes);
    }
    private static string Fingerprint()=>Revision+"/live-pipeline-v4\n"+VideoDecoderManager.BenchmarkFingerprint();
    private static DecoderBenchmarkCache Load()
    {
        string runtime=NetworkFfmpegManager.InstalledVersion??"missing";
        if(_runtimeVersion!=runtime){_runtimeVersion=runtime;_fingerprint=null;_cache=null;}
        string fingerprint=_fingerprint??=Fingerprint();
        if(_cache?.Fingerprint==fingerprint)return _cache;
        try
        {
            if(File.Exists(CachePath)&&new FileInfo(CachePath).Length<=2*1024*1024)
            {
                var saved=JsonSerializer.Deserialize(File.ReadAllBytes(CachePath),DecoderBenchmarkJson.Default.DecoderBenchmarkCache);
                if(saved?.Fingerprint==fingerprint&&saved.Results is not null)return _cache=saved;
            }
        }
        catch(IOException){}catch(UnauthorizedAccessException){}catch(JsonException){}
        return _cache=new(fingerprint,[]);
    }
    private static DecoderBenchmarkResult[] ReadResults()
    {
        lock(Gate)
        {
            if(_cache is null&&!File.Exists(CachePath))return [];
            // A corrupt/unavailable optional cache must never prevent a live camera from opening.
            try{return Load().Results;}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or NetworkCameraException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException){return [];}
        }
    }
    internal static DecoderBenchmarkResult[] Results(string id,string codec)=>ReadResults().Where(r=>r.Id==id&&r.Codec==codec).ToArray();
    private static void Save(DecoderBenchmarkResult result)
    {
        lock(Gate)
        {
            var previous=Load();var list=previous.Results.Where(r=>!(r.Id==result.Id&&r.Codec==result.Codec&&r.Width==result.Width&&r.Height==result.Height&&r.Mode==result.Mode&&r.TargetFps==result.TargetFps&&r.CpuPlan==result.CpuPlan)).ToList();
            list.Add(result);var next=new DecoderBenchmarkCache(previous.Fingerprint,list.TakeLast(4096).ToArray());
            Directory.CreateDirectory(Root);string tmp=CachePath+".tmp";
            try{File.WriteAllBytes(tmp,JsonSerializer.SerializeToUtf8Bytes(next,DecoderBenchmarkJson.Default.DecoderBenchmarkCache));File.Move(tmp,CachePath,true);_cache=next;}
            finally{if(File.Exists(tmp))File.Delete(tmp);}
        }
    }
    internal static void Delete(bool results)
    {
        if(!Work.Wait(0))throw new IOException("Benchmark busy");
        try
        {
            if(results){lock(Gate){if(File.Exists(CachePath))File.Delete(CachePath);_cache=null;_fingerprint=null;}return;}
            // Delete only our known generated files, never an arbitrary user path.
            foreach(var s in Sizes)foreach(var codec in Codecs)
            {
                string p=PathFor(s,codec),legacy=Path.Combine(Root,"benchmark-v1",Path.GetFileName(p));
                string v2=Path.Combine(Root,"benchmark-v2",Path.GetFileName(p));
                foreach(string f in new[]{p,p+".tmp",legacy,legacy+".tmp",v2,v2+".tmp"})if(File.Exists(f))File.Delete(f);
            }
            string marker=Path.Combine(Root,"benchmark-v1","marker.tmp.pbm");if(File.Exists(marker))File.Delete(marker);
        }
        finally{Work.Release();}
    }
    // Rank only exact-size measurements and successful output, never decode-call FPS.
    // Unknown rates remain eligible; missing measurements are not unsupported.
    internal static VideoDecoderCandidate[] Rank(VideoDecoderCandidate[] candidates,string codec,int width,int height,double target)
    {
        if(width<=0||height<=0||!double.IsFinite(target)||target<=0)return candidates;
        var known=ReadResults();var plan=DefaultPlan;
        var calibration=AvCodecThreadTuning.Current.Value?.Snapshot();
        if(calibration?.Source is { } source&&source.Width==width&&source.Height==height&&Math.Abs(source.MediaFps-target)<=Math.Max(.5,target*.03)&&calibration.Codec==(codec=="H264"?"H264":"H265"))plan=calibration.Saved??calibration.Active;
        DecoderBenchmarkResult? Best(VideoDecoderCandidate c)=>BestPipeline(known,c.Id,codec,width,height,target,c.IsD3D11AvCodec,PlanKey(plan));
        LiveDecoderSample? Live(VideoDecoderCandidate c)=>LiveDecoderPerformance.Samples(c.Id,codec).FirstOrDefault(r=>r.Width==width&&r.Height==height&&r.FpsCap==0&&Math.Abs(r.InputFps-target)<=Math.Max(.5,target*.03)&&r.Status is "adequate" or "insufficient" or "unstable");
        int Tier(DecoderBenchmarkResult? r,LiveDecoderSample? l)=>l is not null?(l.Status=="adequate"?0:4):r is null?2:r.Sustainable?1:3;
        return candidates.Select(c=>(Candidate:c,Result:Best(c),Live:Live(c))).OrderBy(x=>Tier(x.Result,x.Live))
            .ThenBy(x=>x.Result is { Sustainable:true } r?r.Cpu:0).ThenByDescending(x=>x.Live?.OutputFps??x.Result?.Fps??0).Select(x=>x.Candidate).ToArray();
    }
    private static DecoderBenchmarkResult? BestPipeline(DecoderBenchmarkResult[] known,string id,string codec,int width,int height,double target,bool gpu,string plan)
    {
        string? forced=Environment.GetEnvironmentVariable("KPC_D3D11_READBACK");
        if(gpu&&forced=="off")return null;
        return known.Where(r=>r.Id==id&&r.Codec==codec&&r.Width==width&&r.Height==height&&r.TargetFps==(int)Math.Round(target)&&r.Valid&&r.Mode==r.ActualMode&&
            (gpu?forced!="ffmpeg"||r.Mode=="ffmpeg":r.CpuPlan==plan))
            .OrderBy(r=>r.Sustainable?0:1).ThenBy(r=>r.Sustainable?r.Cpu:0).ThenByDescending(r=>r.Fps).ThenBy(r=>r.IntervalP95).FirstOrDefault();
    }
    internal static DecoderBenchmarkResult? DisplayResult(string id,string codec,int width,int height,int fps=SourceFps,AvCodecThreadTuning.Plan? plan=null)
    {
        var known=ReadResults();bool gpu=id.StartsWith("ffmpeg-d3d11va-",StringComparison.Ordinal);string key=PlanKey(plan??DefaultPlan);
        var best=BestPipeline(known,id,codec,width,height,fps,gpu,key);
        return best??known.Where(r=>r.Id==id&&r.Codec==codec&&r.Width==width&&r.Height==height&&r.TargetFps==fps&&(gpu||r.CpuPlan==key)).OrderByDescending(r=>r.Pictures).FirstOrDefault();
    }
    internal static string? PreferredReadback(string id,string codec,int width,int height,double target)
    {
        if(width<=0||height<=0||Environment.GetEnvironmentVariable("KPC_D3D11_READBACK") is "off" or "ffmpeg")return null;
        var live=LiveDecoderPerformance.Samples(id,codec).FirstOrDefault(r=>r.Width==width&&r.Height==height&&r.FpsCap==0&&Math.Abs(r.InputFps-target)<=Math.Max(.5,target*.03)&&r.Status=="adequate"&&r.Readback is "staging" or "ffmpeg");
        return live?.Readback??BestPipeline(ReadResults(),id,codec,width,height,target,true,"")?.Mode;
    }
    // AUD-delimited elementary streams. Generated by a software encoder with
    // repeat headers, closed GOP, no B frames. Reject incomplete/corrupt cache.
    internal static byte[][] Split(byte[] data,bool hevc,int expected=Frames)
    {
        var starts=new List<int>();
        for(int i=0;i+3<data.Length;)
        {
            int n=data[i]==0&&data[i+1]==0?(data[i+2]==1?3:data[i+2]==0&&data[i+3]==1?4:0):0;
            if(n==0){i++;continue;}
            int h=i+n;if(h>=data.Length)break;
            int type=hevc?(data[h]>>1)&63:data[h]&31;
            if(type==(hevc?35:9))starts.Add(i);
            if(starts.Count>expected)throw new InvalidDataException("Unexpected AUD count");
            i=h+1;
        }
        if(starts.Count!=expected)throw new InvalidDataException("Incomplete benchmark stream");
        starts[0]=0; // include any parameter sets preceding first AUD
        var result=new byte[expected][];
        for(int i=0;i<expected;i++)
        {
            int end=i+1<expected?starts[i+1]:data.Length,length=end-starts[i];
            if(length<=0||length>NetworkCameraSource.MaxFrameBytes)throw new InvalidDataException("Benchmark AU size");
            result[i]=data.AsSpan(starts[i],length).ToArray();
        }
        return result;
    }
    private static byte[][] Read(BenchmarkSize s,string codec)
    {
        string p=PathFor(s,codec);long size=new FileInfo(p).Length;
        if(size<=0||size>MaxBytes)throw new InvalidDataException("Benchmark file size");
        return Split(File.ReadAllBytes(p),codec!="H264");
    }
    // A real QR marker, fixed synthetic payload "KPC decoder benchmark v1".
    internal const string Marker="""
000000000000000000000000000000000
000000000000000000000000000000000
000000000000000000000000000000000
000000000000000000000000000000000
000011111110010101110011111110000
000010000010111011110010000010000
000010111010001110001010111010000
000010111010000100100010111010000
000010111010101100110010111010000
000010000010011101011010000010000
000011111110101010101011111110000
000000000000010111100000000000000
000010101010000101001000100100000
000001010101010111101110010100000
000000111011000011101110110110000
000011100101000101001000010100000
000000111011110001011110000010000
000000100001010100001010010000000
000010000011101001100011001110000
000001001100000101111110100010000
000010111111110011101111100000000
000000000000111111011000100100000
000011111110000110111010101110000
000010000010011011001000100100000
000010111010100111001111100000000
000010111010010101111101100000000
000010111010111001001001111010000
000010000010001101011100100100000
000011111110101001111010100110000
000000000000000000000000000000000
000000000000000000000000000000000
000000000000000000000000000000000
000000000000000000000000000000000
""";
    private static void Generate(BenchmarkSize s,string codec,bool recreate,CancellationToken ct,Action<double>? progress=null)
    {
        string path=PathFor(s,codec);
        if(!recreate&&File.Exists(path))try{_=Read(s,codec);progress?.Invoke(1);return;}catch(InvalidDataException){}
        if(!NetworkFfmpegManager.IsReady)throw new InvalidOperationException("Update the integrated FFmpeg component to GPL Shared.");
        using var runtime=FfmpegRuntime.OpenInstalled();
        Directory.CreateDirectory(Streams);string tmp=path+".tmp";
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromMinutes(15));
        try
        {
            using(var output=new FileStream(tmp,FileMode.Create,FileAccess.Write,FileShare.None,65536))
                BenchmarkEncoder.Encode(runtime,s,codec,Frames,output,MaxBytes,timeout.Token,progress);
            ct.ThrowIfCancellationRequested();
            var units=Split(File.ReadAllBytes(tmp),codec!="H264");
            if(BenchmarkStreamFormat.Inspect(units[0],codec!="H264")!=(s.Width,s.Height,codec=="Main10"?10:8))throw new InvalidDataException("Generated stream SPS does not match requested geometry or bit depth: "+codec);
            File.Move(tmp,path,true);
            foreach(string revision in new[]{"benchmark-v1","benchmark-v2"})
            {string legacy=Path.Combine(Root,revision,Path.GetFileName(path));if(File.Exists(legacy))try{File.Delete(legacy);}catch(IOException){}catch(UnauthorizedAccessException){}}
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw new IOException("Encoder generation exceeded the 15-minute limit: "+codec);}
        finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    internal static async Task Prepare(BenchmarkSize[] sizes,string[] codecs,bool recreate,IProgress<string> progress,CancellationToken ct,Action<BenchmarkProgress>? report=null)
    {
        if(!await Work.WaitAsync(0,ct).ConfigureAwait(false))throw new IOException("Benchmark busy");
        try
        {
            int completed=0,total=sizes.Length*codecs.Length;
            foreach(var s in sizes)foreach(var codec in codecs)
            {
                ct.ThrowIfCancellationRequested();progress.Report($"{s} / {codec}");
                report?.Invoke(new("stream","",0,(double)completed/Math.Max(1,total)));
                Generate(s,codec,recreate,ct,p=>report?.Invoke(new("stream","",p,(completed+p)/Math.Max(1,total))));
                completed++;
            }
        }
        finally{Work.Release();}
    }
    internal static async Task Run(VideoDecoderCandidate[] candidates,BenchmarkSize[] sizes,string[] codecs,IProgress<string> progress,CancellationToken ct,int fps=SourceFps,AvCodecThreadTuning.Plan? plan=null,Action<BenchmarkProgress>? report=null)
    {
        if(fps is <5 or >60)throw new ArgumentOutOfRangeException(nameof(fps));
        if(!await Work.WaitAsync(0,ct).ConfigureAwait(false))throw new IOException("Benchmark busy");
        try
        {
            foreach(var s in sizes)foreach(var codec in codecs)
            {
                ct.ThrowIfCancellationRequested();if(!candidates.Any(c=>VideoDecoderManager.Supports(c,codec)))continue;
                var supported=candidates.Where(c=>VideoDecoderManager.Supports(c,codec)).ToArray();
                int steps=1+supported.Sum(c=>c.IsD3D11AvCodec?2:1),step=0;
                progress.Report($"{s} / {codec} · stream");
                report?.Invoke(new("stream","",0,0));
                Generate(s,codec,false,ct,p=>report?.Invoke(new("stream","",p,p/steps)));
                step++;
                byte[][] units=Read(s,codec);
                foreach(var c in candidates.Where(c=>VideoDecoderManager.Supports(c,codec)))
                {
                    // Only actual live readback strategies. No synthetic GPU fence or decode-only path.
                    string[] modes=c.IsD3D11AvCodec? ["staging","ffmpeg"] : ["native"];
                    foreach(string mode in modes)
                    {
                        ct.ThrowIfCancellationRequested();progress.Report($"{c.Label} / {codec} / {s}");
                        report?.Invoke(new("warmup",mode,0,(double)step/steps));
                        var result=Measure(c,s,codec,mode,units,ct,fps,plan??DefaultPlan,(phase,p)=>report?.Invoke(new(phase,mode,p,(step+p)/steps)));
                        ct.ThrowIfCancellationRequested();Save(result);step++;
                        report?.Invoke(new("complete",mode,1,(double)step/steps));
                    }
                }
            }
        }
        finally{Work.Release();}
    }
    private static DecoderBenchmarkResult Measure(VideoDecoderCandidate c,BenchmarkSize size,string codec,string mode,byte[][] units,CancellationToken ct,int fps,AvCodecThreadTuning.Plan plan,Action<string,double>? progress=null)
    {
        string actual=codec=="H264"?"H264":"H265";int profile=codec=="Main10"?2:codec=="H265"?1:0;
        var oldTarget=VideoPreviewTarget.Current.Value;var oldTuning=AvCodecThreadTuning.Current.Value;var oldPlan=CpuOverride.Value;
        var target=new VideoPreviewTarget();target.Update(960,540,1,1,false);
        VideoPreviewTarget.Current.Value=target;AvCodecThreadTuning.Current.Value=null;CpuOverride.Value=c.Hardware?null:plan;
        const int warm=2,duration=10;int expected=fps*duration,pictures=0,sent=0;long epoch=-1,queuePeak=0,queueSkipped=0;
        bool checkedImage=false,checking=false;string status="ok",error="",effective=mode;
        double seconds=0,cpu=0,maxGap=0;long previous=0,skippedAt=0;
        var calls=new List<double>();var intervals=new List<double>();var clock=new Stopwatch();int reported=-1;
        using var process=Process.GetCurrentProcess();var cpuAt=process.TotalProcessorTime;
        using var queue=new SrtAccessUnitQueue();using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var governor=new NativeVideoGovernor();var profileSettings=new NetworkCameraProfile{Fps=0};
        DecoderBackend? decoder=null;Task? producer=null;
        try
        {
            // A separate paced producer never waits for decode. Use the same bounded AU queue,
            // reference-frame discard rules and epoch recovery as the real transports.
            var keys=units.Select(u=>AdaptiveVideoDecoder.Inspect(u,actual=="H265").Key).ToArray();
            decoder=new DecoderBackend(c);decoder.PreferReadback(mode);clock.Start();
            producer=Task.Factory.StartNew(()=>
            {
                try
                {
                    for(int i=0;i<fps*(warm+duration);i++)
                    {
                        double due=i/(double)fps;
                        while(clock.Elapsed.TotalSeconds<due){stop.Token.ThrowIfCancellationRequested();stop.Token.WaitHandle.WaitOne(1);}
                        stop.Token.ThrowIfCancellationRequested();int index=i%units.Length;
                        queue.Offer(actual,units[index],(i+1L)*10_000_000/fps,Environment.TickCount64,keys[index]);
                    }
                }
                finally{queue.Complete();}
            },stop.Token,TaskCreationOptions.LongRunning,TaskScheduler.Default);
            void Consume(SKBitmap? image)
            {
                if(image is null)return;
                try
                {
                    if(!queue.IsCurrent(epoch))return;
                    if(image.Width!=size.Width||image.Height!=size.Height)throw new InvalidDataException("Wrong benchmark dimensions");
                    if(!checkedImage)
                    {
                        var full=DeferredVideoPicture.Full(image);
                        if(full.GetPixel(35,35).Red<160||full.GetPixel(59,59).Red>95)throw new InvalidDataException("Wrong marker pixels");
                        checkedImage=true;
                    }
                    _=DeferredVideoPicture.Preview(image);target.MarkDisplayed();
                    long now=Stopwatch.GetTimestamp();governor.Published(clock.ElapsedMilliseconds,decoder!.OutputTime);
                    if(checking&&clock.Elapsed.TotalSeconds<warm+duration&&decoder.OutputTime is long pts&&pts>warm*10_000_000L)
                    {
                        double gap=previous==0?Math.Max(0,(clock.Elapsed.TotalSeconds-warm)*1000):Stopwatch.GetElapsedTime(previous,now).TotalMilliseconds;
                        previous=now;intervals.Add(gap);maxGap=Math.Max(maxGap,gap);pictures++;
                    }
                }
                finally{ScannerPixels.ClearAndDispose(image);}
            }
            while(clock.Elapsed.TotalSeconds<warm+duration)
            {
                ct.ThrowIfCancellationRequested();if(producer.IsFaulted)producer.GetAwaiter().GetResult();
                int percent=Math.Min(99,(int)(clock.Elapsed.TotalSeconds*100/(warm+duration)));
                if(percent!=reported){reported=percent;progress?.Invoke(clock.Elapsed.TotalSeconds<warm?"warmup":"measure",percent/100d);}
                var stats=queue.Stats(Environment.TickCount64);
                if(!checking&&clock.Elapsed.TotalSeconds>=warm){checking=true;cpuAt=process.TotalProcessorTime;skippedAt=stats.Skipped;}
                if(checking)queuePeak=Math.Max(queuePeak,stats.Age);
                if(decoder.TakeReadyColor() is { } ready){Consume(ready);continue;}
                using var unit=queue.Take(5,ct);if(unit is null){if(stats.Complete)stop.Token.WaitHandle.WaitOne(1);continue;}
                if(unit.Epoch!=epoch)
                {
                    if(epoch>=0&&!decoder.TryRecoverHardwareAtRandomAccess()){decoder.Dispose();decoder=new DecoderBackend(c);decoder.PreferReadback(mode);}
                    epoch=unit.Epoch;
                }
                long age=Math.Max(0,Environment.TickCount64-unit.At);long now=clock.ElapsedMilliseconds;
                if(age>=250&&unit.Disposable){queue.MarkConsumerDiscard();continue;}
                bool due=governor.Due(profileSettings,now,age,unit.Key)&&(unit.Key||LiveVideoTiming.CompressedFresh(unit.At,Environment.TickCount64));
                long at=Stopwatch.GetTimestamp();var image=decoder.Decode(actual,unit.Bytes,unit.Time??now*10000,due,profile,governor.Pressure,true,queue.WakeConsumer);
                double elapsed=Stopwatch.GetElapsedTime(at).TotalMilliseconds;governor.Observe(elapsed,due?image is null?(bool?)null:true:false);
                if(checking){sent++;calls.Add(elapsed);}Consume(image);
            }
            effective=decoder.LiveReadback;
            if(!checkedImage||pictures==0){status="invalid-output";error="No valid live output";}
            else if(effective!=mode){status="invalid-output";error="Requested readback mode was not used";}
        }
        catch(NetworkCameraException ex){status="decode-failed";error=$"{ex.State}: {ex.Detail}; stage {decoder?.Stage}; exception HRESULT 0x{ex.HResult:X8}";}
        catch(InvalidDataException ex){status="invalid-output";error=ex.Message;}
        catch(Exception ex) when(ex is IOException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException){status="decode-failed";error=$"{ex.GetType().Name}: {ex.Message}";}
        finally
        {
            seconds=Math.Clamp(clock.Elapsed.TotalSeconds-warm,0,duration);
            cpu=(process.TotalProcessorTime-cpuAt).TotalSeconds/Math.Max(.001,seconds)/Environment.ProcessorCount*100;
            maxGap=Math.Max(maxGap,previous==0?seconds*1000:Stopwatch.GetElapsedTime(previous).TotalMilliseconds);
            stop.Cancel();try{producer?.GetAwaiter().GetResult();}catch(OperationCanceledException){}catch(Exception ex){status="decode-failed";error+=" / producer: "+ex.GetType().Name;}
            var stats=queue.Stats(Environment.TickCount64);queueSkipped=Math.Max(0,stats.Skipped-skippedAt);queuePeak=Math.Max(queuePeak,stats.Age);
            sent=(int)Math.Clamp(stats.Ingress-warm*fps,0,expected);
            try{if(decoder is not null)effective=decoder.LiveReadback;decoder?.Dispose();}
            catch(Exception ex) when(ex is not OperationCanceledException){status="decode-failed";error+=" / cleanup: "+ex.Message;}
            finally{VideoPreviewTarget.Current.Value=oldTarget;AvCodecThreadTuning.Current.Value=oldTuning;CpuOverride.Value=oldPlan;}
        }
        double P95(List<double> a){a.Sort();return a.Count==0?0:a[Math.Max(0,(int)Math.Ceiling(a.Count*.95)-1)];}
        return new(c.Id,codec,size.Width,size.Height,mode,status,pictures/Math.Max(.001,seconds),Math.Clamp(cpu,0,100),P95(calls),sent,pictures,Math.Max(0,sent-pictures),seconds,effective,P95(intervals),maxGap,error,fps,c.Hardware?"":PlanKey(plan),queueSkipped,queuePeak);
    }
    internal static void Verify()
    {
        BenchmarkEncoder.VerifyMarker();
        byte[] h264=[0,0,0,1,9,240,0,0,1,5,128,0,0,0,1,9,240,0,0,1,1,128];
        var a=Split(h264,false,2);if(a.Length!=2||a[0].Length!=11||a[1].Length!=11)throw new InvalidDataException("Benchmark AUD split");
        try{_=Split(h264,false,3);}catch(InvalidDataException){return;}
        throw new InvalidDataException("Benchmark accepted truncated stream");
    }
}
