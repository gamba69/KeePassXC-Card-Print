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
    double Fps,double Cpu,double CallP95,int Inputs,int Pictures,int Dropped,double Seconds,string ActualMode,double IntervalP95=0,double MaxGap=0,string Error="")
{
    internal bool Valid=>Status=="ok"&&double.IsFinite(Fps)&&Fps>0;
    internal bool Sustainable=>Valid&&Fps>=28.5&&Inputs>=285&&Pictures>=Inputs-15&&IntervalP95<=75&&MaxGap<=250;
    internal string Report=>FormattableString.Invariant($"{Width}×{Height} / {ActualMode}: {Status}; {Fps:F1} FPS; CPU {Cpu:F1}%; output P95 {IntervalP95:F1} ms / max {MaxGap:F1} ms; call P95 {CallP95:F1} ms; input {Inputs}; pictures {Pictures}; dropped {Dropped}; {Seconds:F2} s {Error}");
}
internal sealed record DecoderBenchmarkCache(string Fingerprint,DecoderBenchmarkResult[] Results);
[JsonSerializable(typeof(DecoderBenchmarkCache))]
internal partial class DecoderBenchmarkJson:JsonSerializerContext { }

// Synthetic public data only. Separate from cloud settings and decoder compatibility cache.
internal static class DecoderBenchmark
{
    internal static readonly BenchmarkSize[] Sizes=[new(1280,720,4),new(1920,1080,8),new(2560,1440,12),new(3840,2160,20)];
    internal static readonly string[] Codecs=["H264","H265","Main10"];
    internal const int SourceFps=30,Frames=300;
    private const int MaxBytes=48*1024*1024;
    private const string Revision="benchmark-v2";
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
            var legacy=new FileInfo(Path.Combine(Root,"benchmark-v1",Path.GetFileName(path)));if(legacy.Exists)bytes+=legacy.Length;
        }
        return(count,bytes);
    }
    private static string Fingerprint()=>Revision+"/live-pipeline-v3\n"+VideoDecoderManager.BenchmarkFingerprint();
    private static DecoderBenchmarkCache Load()
    {
        string runtime=NetworkFfmpegManager.InstalledVersion??"missing";
        if(_runtimeVersion!=runtime){_runtimeVersion=runtime;_fingerprint=null;_cache=null;}
        string fingerprint=_fingerprint??=Fingerprint();
        if(_cache?.Fingerprint==fingerprint)return _cache;
        try
        {
            if(File.Exists(CachePath)&&new FileInfo(CachePath).Length<=512*1024)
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
            var previous=Load();var list=previous.Results.Where(r=>!(r.Id==result.Id&&r.Codec==result.Codec&&r.Width==result.Width&&r.Height==result.Height&&r.Mode==result.Mode)).ToList();
            list.Add(result);var next=new DecoderBenchmarkCache(previous.Fingerprint,list.TakeLast(1024).ToArray());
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
                foreach(string f in new[]{p,p+".tmp",legacy,legacy+".tmp"})if(File.Exists(f))File.Delete(f);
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
        DecoderBenchmarkResult[] known=ReadResults();
        DecoderBenchmarkResult? Best(VideoDecoderCandidate c)=>BestPipeline(known,c.Id,codec,width,height,target,c.IsD3D11AvCodec);
        int Tier(DecoderBenchmarkResult? r)=>r is null?1:r.Sustainable&&r.Fps>=target*.95&&target<=SourceFps?0:2;
        return candidates.Select(c=>(Candidate:c,Result:Best(c))).OrderBy(x=>Tier(x.Result))
            .ThenBy(x=>x.Result is { Sustainable:true } r?r.Cpu:0)
            .ThenByDescending(x=>x.Result?.Fps??0).Select(x=>x.Candidate).ToArray();
    }
    private static DecoderBenchmarkResult? BestPipeline(DecoderBenchmarkResult[] known,string id,string codec,int width,int height,double target,bool gpu)
    {
        string? forced=Environment.GetEnvironmentVariable("KPC_D3D11_READBACK");
        if(gpu&&forced=="off")return null;
        return known.Where(r=>r.Id==id&&r.Codec==codec&&r.Width==width&&r.Height==height&&r.Valid&&r.Mode==r.ActualMode&&(!gpu||forced!="ffmpeg"||r.Mode=="ffmpeg"))
            .OrderBy(r=>r.Sustainable?0:1).ThenBy(r=>r.Sustainable?r.Cpu:0).ThenByDescending(r=>r.Fps).ThenBy(r=>r.IntervalP95).FirstOrDefault();
    }
    internal static DecoderBenchmarkResult? DisplayResult(string id,string codec,int width,int height)
    {
        var known=ReadResults();var best=BestPipeline(known,id,codec,width,height,SourceFps,id.StartsWith("ffmpeg-d3d11va-",StringComparison.Ordinal));
        return best??known.Where(r=>r.Id==id&&r.Codec==codec&&r.Width==width&&r.Height==height).OrderByDescending(r=>r.Pictures).FirstOrDefault();
    }
    internal static string? PreferredReadback(string id,string codec,int width,int height,double target)
    {
        if(width<=0||height<=0||Environment.GetEnvironmentVariable("KPC_D3D11_READBACK") is "off" or "ffmpeg")return null;
        return BestPipeline(ReadResults(),id,codec,width,height,target,true)?.Mode;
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
    private static void Generate(BenchmarkSize s,string codec,bool recreate,CancellationToken ct)
    {
        string path=PathFor(s,codec);
        if(!recreate&&File.Exists(path))try{_=Read(s,codec);return;}catch(InvalidDataException){}
        if(!NetworkFfmpegManager.IsReady)throw new InvalidOperationException("Update the integrated FFmpeg component to GPL Shared.");
        using var runtime=FfmpegRuntime.OpenInstalled();
        Directory.CreateDirectory(Streams);string tmp=path+".tmp";
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromMinutes(15));
        try
        {
            using(var output=new FileStream(tmp,FileMode.Create,FileAccess.Write,FileShare.None,65536))
                BenchmarkEncoder.Encode(runtime,s,codec,Frames,output,MaxBytes,timeout.Token);
            ct.ThrowIfCancellationRequested();
            var units=Split(File.ReadAllBytes(tmp),codec!="H264");
            if(BenchmarkStreamFormat.Inspect(units[0],codec!="H264")!=(s.Width,s.Height,codec=="Main10"?10:8))throw new InvalidDataException("Generated stream SPS does not match requested geometry or bit depth: "+codec);
            File.Move(tmp,path,true);
            string legacy=Path.Combine(Root,"benchmark-v1",Path.GetFileName(path));
            if(File.Exists(legacy))try{File.Delete(legacy);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw new IOException("Encoder generation exceeded the 15-minute limit: "+codec);}
        finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    internal static async Task Prepare(BenchmarkSize[] sizes,string[] codecs,bool recreate,IProgress<string> progress,CancellationToken ct)
    {
        if(!await Work.WaitAsync(0,ct).ConfigureAwait(false))throw new IOException("Benchmark busy");
        try{foreach(var s in sizes)foreach(var codec in codecs){ct.ThrowIfCancellationRequested();progress.Report($"{s} / {codec}");Generate(s,codec,recreate,ct);}}
        finally{Work.Release();}
    }
    internal static async Task Run(VideoDecoderCandidate[] candidates,BenchmarkSize[] sizes,string[] codecs,IProgress<string> progress,CancellationToken ct)
    {
        if(!await Work.WaitAsync(0,ct).ConfigureAwait(false))throw new IOException("Benchmark busy");
        try
        {
            foreach(var s in sizes)foreach(var codec in codecs)
            {
                ct.ThrowIfCancellationRequested();if(!candidates.Any(c=>VideoDecoderManager.Supports(c,codec)))continue;
                progress.Report($"{s} / {codec} · stream");Generate(s,codec,false,ct);
                byte[][] units=Read(s,codec);
                foreach(var c in candidates.Where(c=>VideoDecoderManager.Supports(c,codec)))
                {
                    // Only actual live readback strategies. No synthetic GPU fence or decode-only path.
                    string[] modes=c.IsD3D11AvCodec? ["staging","ffmpeg"] : ["native"];
                    foreach(string mode in modes)
                    {
                        ct.ThrowIfCancellationRequested();progress.Report($"{c.Label} / {codec} / {s}");
                        var result=Measure(c,s,codec,mode,units,ct);
                        ct.ThrowIfCancellationRequested();Save(result);
                    }
                }
            }
        }
        finally{Work.Release();}
    }
    private static DecoderBenchmarkResult Measure(VideoDecoderCandidate c,BenchmarkSize size,string codec,string mode,byte[][] units,CancellationToken ct)
    {
        string actual=codec=="H264"?"H264":"H265";int profile=codec=="Main10"?2:codec=="H265"?1:0;
        var oldTarget=VideoPreviewTarget.Current.Value;var oldTuning=AvCodecThreadTuning.Current.Value;
        var target=new VideoPreviewTarget();target.Update(640,360,1,1,false);
        VideoPreviewTarget.Current.Value=target;AvCodecThreadTuning.Current.Value=null;
        int sent=0,pictures=0;bool checking=false,checkedImage=false;
        string status="ok",error="",effective=mode;double seconds=0,cpu=0;long previous=0;double maxGap=0;
        var calls=new List<double>();var intervals=new List<double>();var clock=new Stopwatch();
        DecoderBackend? decoder=null;
        using var wake=new AutoResetEvent(false);using var process=Process.GetCurrentProcess();
        try
        {
            decoder=new DecoderBackend(c);decoder.PreferReadback(mode);
            void Consume(SKBitmap? image)
            {
                if(image is null)return;
                try
                {
                    if(image.Width!=size.Width||image.Height!=size.Height)throw new InvalidDataException("Wrong benchmark dimensions");
                    if(!checkedImage)
                    {
                        var full=DeferredVideoPicture.Full(image);
                        if(full.GetPixel(35,35).Red<160||full.GetPixel(59,59).Red>95)throw new InvalidDataException("Wrong marker pixels");
                        checkedImage=true;
                    }
                    _=DeferredVideoPicture.Preview(image);
                    if(checking&&decoder.OutputTime is long pts&&pts>60L*1_000_000L)
                    {
                        long now=Stopwatch.GetTimestamp();double gap=previous==0?clock.Elapsed.TotalMilliseconds:Stopwatch.GetElapsedTime(previous,now).TotalMilliseconds;
                        previous=now;intervals.Add(gap);maxGap=Math.Max(maxGap,gap);pictures++;
                    }
                }
                finally{ScannerPixels.ClearAndDispose(image);}
            }
            void Poll(){while(decoder.TakeReadyColor() is { } image)Consume(image);}
            // Use the same async decoder, latest-frame mailbox and preview as the camera.
            // Warm up for two seconds at the actual stream rate, without a special fence.
            void Feed(int i,bool timed)
            {
                ct.ThrowIfCancellationRequested();long at=Stopwatch.GetTimestamp();
                var image=decoder.Decode(actual,units[i%units.Length],(i+1L)*1_000_000L,true,profile,false,true,()=>wake.Set());
                if(timed){sent++;calls.Add(Stopwatch.GetElapsedTime(at).TotalMilliseconds);}
                Consume(image);Poll();
            }
            clock.Start();
            for(int i=0;i<60;i++)
            {
                while(clock.Elapsed.TotalSeconds<i/(double)SourceFps){ct.ThrowIfCancellationRequested();Poll();wake.WaitOne(2);}
                Feed(i,false);
                if(clock.Elapsed.TotalSeconds>10)break;
            }
            // Begin at a complete IDR (the next closed GOP),
            // and use new PTS above the warmup range to exclude late warmup output.
            var cpuAt=process.TotalProcessorTime;checking=true;clock.Restart();
            try
            {
                for(int i=0;i<Frames;i++)
                {
                    while(clock.Elapsed.TotalSeconds<i/(double)SourceFps){ct.ThrowIfCancellationRequested();Poll();wake.WaitOne(2);}
                    if(clock.Elapsed.TotalSeconds>=10)break;
                    Feed(60+i,true);
                }
                while(clock.Elapsed.TotalSeconds<10){ct.ThrowIfCancellationRequested();Poll();wake.WaitOne(2);}
            }
            finally
            {
                clock.Stop();seconds=clock.Elapsed.TotalSeconds;
                cpu=(process.TotalProcessorTime-cpuAt).TotalSeconds/Math.Max(.001,seconds)/Environment.ProcessorCount*100;
                maxGap=Math.Max(maxGap,previous==0?seconds*1000:Stopwatch.GetElapsedTime(previous).TotalMilliseconds);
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
            try{if(decoder is not null){effective=decoder.LiveReadback;}}
            finally
            {
                try{decoder?.Dispose();}
                catch(Exception ex) when(ex is not OperationCanceledException){status="decode-failed";error+=" / cleanup: "+ex.Message;}
                finally{VideoPreviewTarget.Current.Value=oldTarget;AvCodecThreadTuning.Current.Value=oldTuning;}
            }
        }
        double P95(List<double> a){a.Sort();return a.Count==0?0:a[Math.Max(0,(int)Math.Ceiling(a.Count*.95)-1)];}
        int dropped=Math.Max(0,sent-pictures); // includes frames not delivered within the measurement window
        return new(c.Id,codec,size.Width,size.Height,mode,status,pictures/Math.Max(.001,seconds),Math.Clamp(cpu,0,100),P95(calls),sent,pictures,dropped,seconds,effective,P95(intervals),maxGap,error);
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
