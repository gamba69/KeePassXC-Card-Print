using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SkiaSharp;

namespace KeePassXCCardPrint.Services;

// A selection is an exact working configuration, not a vendor preference.
// No frames, endpoints, credentials or QR payloads enter the calibration store.
internal static class LiveVideoSetup
{
    internal sealed record Configuration(string Id,AvCodecThreadTuning.Plan? Cpu,string Readback,int JpegParallel=0)
    {
        internal bool Valid=>JpegParallel==0&&
            (Id=="libavcodec"?Cpu is {Valid:true}&&Readback=="native":
            Cpu is null&&VideoHardwareRegistry.Find(Id) is {Implemented:true} entry&&entry.SupportsReadback(Readback));
    }
    internal sealed record Source(string Codec,int Width,int Height,int Bits,double Fps,int Cap)
    {
        internal bool Valid=>(Codec is "H264" or "H265" or "Main10" or "MJPEG")&&Width>0&&Height>0&&(Bits is 8 or 10)&&(Codec!="MJPEG"||Bits==8)&&double.IsFinite(Fps)&&Fps is >=1 and <=120&&Cap is >=0 and <=30;
        internal bool SameShape(Source other)=>Codec==other.Codec&&Width==other.Width&&Height==other.Height&&Bits==other.Bits&&Cap==other.Cap;
        internal bool Matches(Source other)=>SameShape(other)&&Math.Abs(Fps-other.Fps)<=Math.Max(.6,Math.Min(Fps,other.Fps)*.05);
    }
    internal const int CurrentMeasurementRevision=6;
    internal sealed record Policy(int FpsPercent=95,int CadencePercent=5,int MaxLagMs=250,int MaxGapMs=250,int MaxLost=0,int MaxRecoveries=0,int MinQr=0,int MaxCpu=100,bool Quick=true,int GapFrames=4)
    {
        internal bool Valid=>FpsPercent is >=50 and <=100&&CadencePercent is >=1 and <=25&&MaxLagMs is >=50 and <=2000&&MaxGapMs is >=50 and <=2000&&MaxLost is >=0 and <=100&&MaxRecoveries is >=0 and <=10&&MinQr is >=0 and <=120&&MaxCpu is >=1 and <=100&&GapFrames is >=1 and <=12;
        internal double ScreeningSeconds(double nominal)=>Quick?Math.Clamp(100/Math.Max(1,nominal),5,10):10;
    }
    private static Policy? _policy;
    private static string PolicyPath=>Path.Combine(SettingsLocation.AppDataRoot,"video-optimization-policy.json");
    internal static Policy CurrentPolicy
    {
        get
        {
            if(Volatile.Read(ref _policy) is { } cached)return cached;
            lock(FileGate)
            {
                if(_policy is not null)return _policy;
                Policy? p=null;
                try{var file=new FileInfo(PolicyPath);if(file.Exists&&file.Length<=16384){using var stream=file.OpenRead();p=JsonSerializer.Deserialize(stream,LiveVideoSetupJson.Default.Policy);}}catch{}
                p=p is {Valid:true}?p:new Policy();Volatile.Write(ref _policy,p);return p;
            }
        }
    }
    internal static void SavePolicy(Policy policy)
    {
        if(!policy.Valid)throw new ArgumentOutOfRangeException(nameof(policy));
        lock(FileGate)
        {
            Directory.CreateDirectory(SettingsLocation.AppDataRoot);string temp=PolicyPath+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(stream,policy,LiveVideoSetupJson.Default.Policy);stream.Flush(true);}File.Move(temp,PolicyPath,true);Volatile.Write(ref _policy,policy);}
            finally{try{File.Delete(temp);}catch{}}
        }
    }
    internal sealed record Result(Configuration Config,bool Passed,double Input,double Decode,double Delivery,double Preview,double Qr,double Cpu,long Skipped,long QueuePeak,double Gap,string Reason,double Seconds=0,int Recoveries=0,bool FastQr=false,VideoTrialMetrics? Metrics=null,int MeasurementRevision=0)
    {
        internal bool Valid=>Config is {Valid:true}&&Reason is not null&&new[]{Input,Decode,Delivery,Preview,Qr,Cpu,Gap}.All(x=>double.IsFinite(x)&&x>=0)&&Skipped>=0&&QueuePeak>=0&&double.IsFinite(Seconds)&&Seconds>=0&&Recoveries>=0&&(Metrics is null||Metrics.Valid);
        // A completed, degraded measurement with actual delivered pictures can be
        // selected manually. A fatal error, partial trial or readback mismatch cannot.
        internal bool Working=>Valid&&(Passed||Seconds>0&&Decode>0&&Delivery>0&&Preview>0&&Reason is "slow" or "queue" or "gap" or "recovery" or "qr" or "cpu");
    }
    internal sealed record Report(string Key,Source Source,Configuration Primary,Configuration? Reserve,Result[] Results,DateTimeOffset Date)
    {
        // Primary is the preferred category; Reserve stores the other category,
        // even when CPU is preferred. Only GPU -> CPU is an automatic fallback.
        internal bool Valid=>Key is {Length:64}&&Source is {Valid:true}&&Primary is {Valid:true}&&
            (Reserve is null||Reserve.Valid&&(Reserve.Cpu is null)!=(Primary.Cpu is null))&&Results is {Length:>0 and <=128}&&Results.All(x=>x is {Valid:true})&&
            Results.Any(r=>r.Config==Primary&&r.Working)&&(Reserve is null||Results.Any(r=>r.Config==Reserve&&r.Working));
    }
    internal sealed record Store(Report[] Reports);
    internal sealed record Snapshot(Source? Source,Configuration? Active,Configuration? Primary,Configuration? Reserve,Result[] Results,
        bool Running,int Completed,int Total,double Progress,string Stage,Configuration? Testing,string Error,Result? Before,bool OnReserve,double? CurrentRemainingSeconds=null,double? TotalRemainingSeconds=null,bool AssignmentPending=false);
    internal static readonly AsyncLocal<Session?> Current=new();
    // A bitmap carries the measurement that actually produced it. A queued UI
    // or QR task cannot acquire the identity of a later decoder trial.
    private sealed record FrameEvidence(Session Session,long Revision,long? Window);
    private static readonly ConditionalWeakTable<SKBitmap,FrameEvidence> Evidence=new();
    internal static void ForgetPicture(SKBitmap bitmap)=>Evidence.Remove(bitmap);
    internal static Configuration Default=>new("libavcodec",AvCodecThreadTuning.Baseline(Environment.ProcessorCount),"native");
    internal static Configuration DefaultFor(Source? source)=>Default;
    internal static VideoDecoderCandidate[] Inventory()=>VideoDecoderManager.Candidates().ToArray();
    internal static Configuration[] Configurations(VideoDecoderCandidate[] inventory,Source? source=null)
    {
        if(source?.Codec=="MJPEG")return [Default];
        return new[]{Default}
            .Concat(AvCodecThreadTuning.CalibrationPlans(Environment.ProcessorCount).Select(p=>new Configuration("libavcodec",p,"native")))
            .Concat(inventory.Where(c=>c.Hardware&&c.IsAvCodec).Select(c=>new Configuration(c.Id,null,"ffmpeg")))
            .Distinct().ToArray();
    }
    // Legacy modes can still be deserialized, but only standard GPU transfer is selectable.
    internal static bool CanTest(Configuration c)=>c.Valid&&(c.Cpu is not null||c.Readback=="ffmpeg"&&VideoHardwareRegistry.Find(c.Id)?.CanTest("ffmpeg")==true);
    private static readonly object FileGate=new();
    // Unapplied results survive camera stop/start, but never silently become a
    // saved pair. Bound the process-local cache and match the full source key.
    private sealed record Draft(string Key,Source Source,Result[] Results,Result? Before);
    private static readonly object DraftGate=new();
    private static readonly List<Draft> Drafts=[];
    private static Draft? FindDraft(string key,Source source)
    {lock(DraftGate)return Drafts.LastOrDefault(d=>d.Key==key&&d.Source.Matches(source));}
    internal static Snapshot? LatestDraft(string key,VideoDecoderCandidate[] inventory)
    {
        Draft? draft;
        lock(DraftGate)draft=Drafts.LastOrDefault(d=>d.Key==key);
        if(draft is null)return null;
        var saved=Saved(key).FirstOrDefault(r=>r.Source.Matches(draft.Source));
        var pair=Propose(draft.Results,inventory,saved);
        return new(draft.Source,null,pair.Primary,pair.Reserve,draft.Results,false,0,0,0,"canceled",null,"interrupted",draft.Before,false);
    }
    private static void ForgetDraft(string key,Source? source)
    {lock(DraftGate)Drafts.RemoveAll(d=>d.Key==key&&(source is null||d.Source.Matches(source)));}
    private static void RememberDraft(Draft draft)
    {
        lock(DraftGate)
        {
            Drafts.RemoveAll(d=>d.Key==draft.Key&&d.Source.Matches(draft.Source));
            if(Drafts.Count>=32)Drafts.RemoveAt(0);
            Drafts.Add(draft);
        }
    }
    private static int _retired;
    internal static void RemoveRetiredArtifacts()
    {
        if(Interlocked.Exchange(ref _retired,1)!=0)return;
        // Removal only: never deserialize an obsolete decoder cache or calibration.
        // Restrict cleanup to exact app-owned names, without following reparse points.
        try
        {
            string root=SettingsLocation.AppDataRoot;
            foreach(string name in new[]{"scanner-decoders.json","video-decoder-calibration.json"})
            {
                string path=Path.Combine(root,name);if(File.Exists(path))File.Delete(path);
            }
            string directory=Path.Combine(root,"scanner-benchmark");
            if(Directory.Exists(directory)&&!File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
            {
                string cache=Path.Combine(directory,"results.json");if(File.Exists(cache))File.Delete(cache);
                foreach(string revision in new[]{"benchmark-v1","benchmark-v2","benchmark-v3"})
                {
                    string child=Path.Combine(directory,revision);
                    if(!Directory.Exists(child)||File.GetAttributes(child).HasFlag(FileAttributes.ReparsePoint))continue;
                    foreach(string file in Directory.EnumerateFiles(child))
                        if(file.EndsWith(".annexb",StringComparison.OrdinalIgnoreCase)||file.EndsWith(".annexb.tmp",StringComparison.OrdinalIgnoreCase)||Path.GetFileName(file)=="marker.tmp.pbm")File.Delete(file);
                    if(!Directory.EnumerateFileSystemEntries(child).Any())Directory.Delete(child);
                }
                if(!Directory.EnumerateFileSystemEntries(directory).Any())Directory.Delete(directory);
            }
        }
        catch(IOException){Interlocked.Exchange(ref _retired,0);}
        catch(UnauthorizedAccessException){Interlocked.Exchange(ref _retired,0);}
    }
    internal static void ResetAll()
    {
        lock(FileGate){if(File.Exists(PathName))File.Delete(PathName);if(File.Exists(PathName+".bak"))File.Delete(PathName+".bak");if(File.Exists(PolicyPath))File.Delete(PolicyPath);Volatile.Write(ref _policy,null);}
        lock(DraftGate)Drafts.Clear();
        VideoCompatibilityCache.ResetAll();
        RemoveRetiredArtifacts();
    }
    private static string PathName=>Path.Combine(SettingsLocation.AppDataRoot,"video-live-setup.json");
    private static string KeyWithRuntime(string profile,int cap,string runtimeIdentity)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        "live-setup-native-packets-v2\n"+profile+"\n"+cap+"\n"+VideoDecoderManager.HardwareFingerprint(runtimeIdentity))));
    internal static string Key(string profile,int cap)
    {
        string stable=KeyWithRuntime(profile,cap,NetworkFfmpegManager.LegacyVersion);
        string missing=KeyWithRuntime(profile,cap,"ffmpeg-missing");
        // MJPEG profiles could previously be optimized with SkiaSharp alone.
        // Migrate these old keys once; never overwrite newer stable assignments.
        lock(FileGate)
        {
            // Preserve the original legacy entries. Never rewrite a store which
            // could not be read, and never discard unrelated historical reports.
            var state=ReadArchiveCore();
            var all=state.Reports;
            if(state.Error.Length==0)
            {
                var moved=all.Where(r=>r.Key==missing&&r.Valid&&!all.Any(x=>x.Key==stable&&x.Valid&&x.Source.Matches(r.Source)))
                    .Select(r=>r with {Key=stable}).ToArray();
                if(moved.Length>0)
                    try{Write(moved.Concat(all).OrderByDescending(r=>r.Date).ToArray());}
                    catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
        return stable;
    }
    // Persistence, display and applicability are distinct. A report may be
    // readable even when its hardware configuration is no longer supported.
    internal sealed record ArchiveState(Report[] Reports,string Error);
    private static ArchiveState ReadArchiveCore()
    {
        try
        {
            using var stream=new FileStream(PathName,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(stream.Length>4_000_000)return new([],"too-large");
            var store=JsonSerializer.Deserialize(stream,LiveVideoSetupJson.Default.Store);
            if(store?.Reports is not { } reports||reports.Length>128||reports.Any(r=>r is null))return new([],"invalid");
            return new(reports,"");
        }
        catch(FileNotFoundException){return new([],"");}
        catch(DirectoryNotFoundException){return new([],"");}
        catch(JsonException){return new([],"invalid");}
        catch(IOException){return new([],"read-error");}
        catch(UnauthorizedAccessException){return new([],"read-error");}
    }
    internal static ArchiveState Archive(){lock(FileGate)return ReadArchiveCore();}
    private static Report[] ReadForWrite()
    {
        var state=ReadArchiveCore();
        if(state.Error.Length!=0)throw new IOException("Decoder report store: "+state.Error);
        return state.Reports;
    }
    internal static bool ReadableReport(Report r)=>r.Key is {Length:64}&&r.Source is {Valid:true}&&r.Results is {Length:>0 and <=128};
    internal static Result[] ReadableRows(Report r)=>(r.Results??[]).Where(x=>x is not null&&x.Config is {Id:{Length:>0 and <=80}}&&x.Reason is not null).ToArray();
    private static Report[] Read()=>ReadArchiveCore().Reports.Where(ReadableReport).Select(NormalizeLegacy).Where(r=>r.Valid).ToArray();
    // Keep the old preferred configuration and measurements. A legacy reserve
    // in the same category is replaced by the best proven opposite category.
    private static Report NormalizeLegacy(Report r)
    {
        if(r.Primary is null||r.Results is null||r.Reserve is null||(r.Primary.Cpu is null)!=(r.Reserve.Cpu is null))return r;
        return r with {Reserve=Best(r.Results.Where(x=>x is {Valid:true}),r.Primary.Cpu is not null)};
    }
    internal static Report[] Saved(string key){lock(FileGate)return Read().Where(r=>r.Key==key).OrderByDescending(r=>r.Date).ToArray();}
    private static void Write(Report[] reports)
    {
        if(reports.Length>128)throw new IOException("Decoder report store is full.");
        Directory.CreateDirectory(SettingsLocation.AppDataRoot);string tmp=PathName+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {JsonSerializer.Serialize(stream,new Store(reports),LiveVideoSetupJson.Default.Store);if(stream.Length>4_000_000)throw new IOException("Decoder report store is full.");stream.Flush(true);}
            // Replace atomically and retain the previous on-disk store.
            if(File.Exists(PathName))File.Replace(tmp,PathName,PathName+".bak",true);
            else File.Move(tmp,PathName);
        }
        finally{try{File.Delete(tmp);}catch{}}
    }
    internal static Report Save(string key,Source source,Result[] rows,Configuration primary,Configuration? reserve)
    {
        var r=new Report(key,source,primary,reserve,rows,DateTimeOffset.UtcNow);
        if(!r.Valid)throw new InvalidOperationException("Only working configurations of different decoder categories may be assigned");
        lock(FileGate){Write(new[]{r}.Concat(ReadForWrite().Where(x=>x.Key!=key||x.Source is null||!x.Source.Matches(source))).ToArray());}
        ForgetDraft(key,source);return r;
    }
    // An opaque old key cannot establish camera identity. Only an explicit UI
    // confirmation may copy its report; never infer identity from resolution.
    internal static bool CanRestore(Report r,string key,int cap,VideoDecoderCandidate[] inventory,Source? observed)
        =>r.Valid&&r.Key!=key&&r.Source.Cap==cap&&(observed is null||r.Source.Matches(observed))&&
            new[]{r.Primary,r.Reserve}.OfType<Configuration>().All(c=>CanTest(c)&&inventory.Any(i=>i.Id==c.Id));
    internal static bool RestoreReport(Report r,string key,int cap,VideoDecoderCandidate[] inventory,Source? observed)
    {
        if(!CanRestore(r,key,cap,inventory,observed))return false;
        lock(FileGate)
        {
            var all=ReadForWrite();
            var original=all.FirstOrDefault(x=>x.Key==r.Key&&x.Date==r.Date&&x.Source==r.Source);
            if(original is null||!CanRestore(original,key,cap,inventory,observed)||all.Any(x=>x.Key==key&&x.Source is not null&&x.Source.Matches(r.Source)))return false;
            Write(new[]{original with {Key=key}}.Concat(all).ToArray());
        }
        ForgetDraft(key,r.Source);return true;
    }
    internal static void Reset(string key,Source? source)
    {lock(FileGate)Write(ReadForWrite().Where(r=>r.Key!=key||source is not null&&(r.Source is null||!r.Source.Matches(source))).ToArray());ForgetDraft(key,source);VideoCompatibilityCache.ResetProfile(key,source);}
    // Rank independently within each category. Degraded paths are visible and
    // manually selectable, but never recommended as stable winners.
    internal static Configuration? Best(IEnumerable<Result> results,bool hardware)
    {
        var passing=results.Where(r=>r.Passed&&(r.Config.Cpu is null)==hardware).ToArray();if(passing.Length==0)return null;
        // Old successful results remain assignable, but never rank unlike
        // measurement generations against each other if current evidence exists.
        var current=passing.Where(r=>r.MeasurementRevision==CurrentMeasurementRevision).ToArray();
        if(current.Length!=0)passing=current;
        // Legacy results used an unspecified QR mode. Do not compare those counts.
        double qr=passing.All(r=>r.FastQr)?passing.Max(r=>r.Qr):0;
        var eligible=passing.Where(r=>qr<.5||r.Qr>=qr*.85).ToArray();
        // Use comparable end-of-pipeline observations as tie breakers. Do not
        // compare native copy-call P95 against asynchronous staging-map P95,
        // which excludes GPU wait time, or treat missing legacy data as zero.
        bool gaps=eligible.All(r=>r.Metrics?.GapP95 is not null),queues=eligible.All(r=>r.Metrics?.QueueP95 is not null);
        return eligible.OrderBy(r=>r.Cpu).ThenBy(r=>gaps?r.Metrics!.GapP95:0d).ThenBy(r=>queues?r.Metrics!.QueueP95:0d)
            .ThenBy(r=>r.Gap).ThenBy(r=>r.QueuePeak).ThenByDescending(r=>r.Preview).First().Config;
    }
    internal static Configuration? BestWorking(IEnumerable<Result> results,bool hardware)
    {
        var candidates=results.Where(r=>r.Working&&(r.Config.Cpu is null)==hardware).ToArray();
        return Best(candidates,hardware)??candidates.OrderByDescending(r=>r.MeasurementRevision==CurrentMeasurementRevision)
            .ThenByDescending(r=>Math.Min(r.Preview,r.Delivery)).ThenByDescending(r=>r.FastQr?r.Qr:0).ThenBy(r=>r.Cpu).FirstOrDefault()?.Config;
    }
    internal static Result[] Regrade(Result[] rows,Source source,Policy policy)
    {
        return rows.Select(r=>
        {
            // Never reinterpret compatibility, incomplete, unmeasured or source/readback failures.
            if(!r.Working||r.Seconds<=0||!r.FastQr||r.MeasurementRevision!=CurrentMeasurementRevision)return r;
            double expected=source.Cap>0?Math.Min(source.Fps,source.Cap):source.Fps;
            string reason=PerformanceGrade(r.Input,source.Fps,expected,r.Decode,r.Delivery,r.Preview,r.Skipped,r.QueuePeak,r.Gap,r.Recoveries,r.Qr,r.Cpu,policy);
            return r.Passed==(reason.Length==0)&&r.Reason==reason?r:r with {Passed=reason.Length==0,Reason=reason};
        }).ToArray();
    }
    private static string PerformanceGrade(double input,double nominal,double expected,double decode,double delivery,double preview,long lost,long peak,double gap,int recoveries,double qr,double cpu,Policy p)
        =>lost>p.MaxLost||peak>p.MaxLagMs?"queue":recoveries>p.MaxRecoveries?"recovery":
            input<nominal*p.FpsPercent/100d||decode<input*p.FpsPercent/100d||delivery<expected*p.FpsPercent/100d||preview<expected*p.FpsPercent/100d?"slow":
            gap>Math.Max(p.MaxGapMs,p.GapFrames*1000d/Math.Max(1,expected))?"gap":qr<p.MinQr?"qr":cpu>p.MaxCpu?"cpu":"";
    internal static (Configuration? Primary,Configuration? Reserve) Order(Configuration? gpu,Configuration? cpu,bool preferHardware)
        =>gpu is null?(cpu,null):cpu is null?(gpu,null):preferHardware?(gpu,cpu):(cpu,gpu);
    internal static (Configuration? Primary,Configuration? Reserve) Recommend(IEnumerable<Result> results,VideoDecoderCandidate[] inventory)
        =>Order(Best(results,true),Best(results,false),true);
    internal static (Configuration? Primary,Configuration? Reserve) RecommendAvailable(IEnumerable<Result> results,VideoDecoderCandidate[] inventory)
        =>Recommend(results.Where(r=>r.Config.Valid&&CanTest(r.Config)&&inventory.Any(c=>c.Id==r.Config.Id)),inventory);
    internal static bool NeedsMeasurement(Result? r)=>r is null||r.Working&&!r.FastQr||r.Reason is "partial" or "interrupted" or "no-key"||
        r.Working&&r.MeasurementRevision!=CurrentMeasurementRevision||r.Reason.StartsWith("previous-partial",StringComparison.Ordinal)||r.Reason.StartsWith("previous-interrupted",StringComparison.Ordinal)||r.Reason.StartsWith("previous-no-key",StringComparison.Ordinal);
    private static Configuration? Backup(IEnumerable<Result> results,Configuration primary,VideoDecoderCandidate[] inventory)
        =>primary.Cpu is null?Best(results,false):null;
    private static (Configuration? Primary,Configuration? Reserve) Propose(Result[] rows,VideoDecoderCandidate[] inventory,Report? saved,Configuration? confirmedPrimary=null,Configuration? confirmedBackup=null)
    {
        var available=rows.Where(r=>r.Config.Valid&&CanTest(r.Config)&&inventory.Any(c=>c.Id==r.Config.Id)).ToArray();
        var assigned=new[]{saved?.Primary,saved?.Reserve};
        Configuration? Pick(bool hardware)=>assigned.FirstOrDefault(c=>c is not null&&(c.Cpu is null)==hardware&&available.Any(r=>r.Config==c&&r.Working))??new[]{confirmedPrimary,confirmedBackup}.FirstOrDefault(c=>c is not null&&(c.Cpu is null)==hardware&&available.Any(r=>r.Config==c&&r.Passed))??Best(available,hardware);
        return Order(Pick(true),Pick(false),saved is null||saved.Primary.Cpu is null);
    }
    private static string Assessment(double input,double nominal,double expected,double decode,double delivery,double preview,long lost,long peak,double gap,int recoveries,bool modeMismatch,bool timelineKnown=false,double? actualTimeline=null,Policy? policy=null,double qr=0,double cpu=0)
    {
        var p=policy??new Policy();double tolerance=Math.Max(.6,nominal*p.CadencePercent/100d);
        if(modeMismatch)return "readback";
        if(input<1||!timelineKnown&&Math.Abs(input-nominal)>tolerance||timelineKnown&&actualTimeline is double cadence&&Math.Abs(cadence-nominal)>tolerance)return "cadence";
        return PerformanceGrade(input,timelineKnown?nominal:input,expected,decode,delivery,preview,lost,peak,gap,recoveries,qr,cpu,p);
    }
    internal sealed class Session
    {
        private readonly object _gate=new();
        private readonly string _key;
        private readonly int _cap;
        private readonly VideoPreviewTarget _viewport;
        private readonly VideoDecoderCandidate[] _inventory;
        private Report[] _saved;
        private Source? _source;
        private Configuration _desired;
        private Configuration? _active,_restore;
        private Report? _applied;
        private bool _onReserve,_running,_confirmed,_draft,_confirmPair;
        private Configuration? _confirming,_confirmedPrimary,_confirmedBackup;
        private long _revision;
        private readonly List<Result> _rows=[];
        private Configuration[] _order=[];
        private int _index,_total;
        private long _requested,_opened,_window=-1,_sourceAt=-1,_sourceIngress,_lastIngress=-1,_lastSkipped,_lastObservation=-1,_lastIngressAt=-1;
        private long _startInput,_startSkipped,_startDecoded,_startDelivery,_startPreview,_startQr,_decoded,_delivered,_peak;
        private long _lastOutput=-1,_trialOpened;
        private double _gap,_cpuStart;
        private double? _timelineFps;
        private bool _timelineRateKnown;
        private int _recoveries,_transportRetries;
        private bool _warmupDone,_reconnecting;
        private VideoCompatibilityCache.Batch? _compatibility;
        private Policy _trialPolicy=new();
        private double _trialSeconds=10,_setupSeconds=0;
        private int _setupCount;
        private Configuration? _pendingPrimary,_pendingReserve;
        private long _probeDecoded,_probeDelivered,_probeIngress;
        private long _fastScans,_trialPreview;
        private readonly VideoTrialSamples _trialSamples=new();
        private long _metricWindow;
        private bool MeasuringMetrics=>_running&&_warmupDone&&_window>=0&&_active==_desired;
        // Bind asynchronous work to both the decoder revision and the measurement window.
        internal long CurrentRevision(){lock(_gate)return _revision;}
        internal long? MetricToken(long? revision=null)
        {lock(_gate)return MeasuringMetrics&&(!revision.HasValue||revision.Value==_revision)?_metricWindow:null;}
        internal void RecordDecode(long? token,double ms)
        {lock(_gate)if(token.HasValue&&MeasuringMetrics&&token.Value==_metricWindow)_trialSamples.Decode.Add(ms);}
        internal void RecordReadback(long? token,double ms)
        {lock(_gate)if(token.HasValue&&MeasuringMetrics&&token.Value==_metricWindow)_trialSamples.Readback.Add(ms);}
        private long _healthAt=-1,_healthInput,_healthSkipped,_healthDecoded,_healthDelivery,_healthPeak;
        private int _bad,_rateChange;
        private bool _modeMismatch;
        private double _progress;
        private string _stage="",_error="";
        private Result? _before;
        internal Session(string profile,int cap,VideoPreviewTarget viewport,CancellationToken ct=default,Action<string>? stage=null)
        {
            ct.ThrowIfCancellationRequested();stage?.Invoke("retired settings cleanup");
            RemoveRetiredArtifacts();
            ct.ThrowIfCancellationRequested();stage?.Invoke("hardware fingerprint and settings key");
            _key=Key(profile,cap);_cap=cap;_viewport=viewport;
            ct.ThrowIfCancellationRequested();stage?.Invoke("decoder inventory");
            _inventory=Inventory();
            ct.ThrowIfCancellationRequested();stage?.Invoke("saved decoder settings");
            _saved=Saved(_key);_desired=Default;_requested=Environment.TickCount64;
            var archive=Archive();
            stage?.Invoke($"decoder reports: key={_key[..12]}; matching={_saved.Length}; stored={archive.Reports.Length}; read={ (archive.Error.Length==0?"ok":archive.Error)}");
            ct.ThrowIfCancellationRequested();
        }
        // The connection-check path uses the same decoder state machine, but
        // never imports or writes a calibration and never runs an optimization.
        internal Session()
        {
            _key="";_cap=0;_viewport=new VideoPreviewTarget();_inventory=[new("libavcodec","CPU / FFmpeg",0,-1,false)];
            _saved=[];_desired=Default;_requested=Environment.TickCount64;
        }
        internal string StoreKey=>_key;
        internal void ReloadSavedSelection()
        {
            lock(_gate)
            {
                if(_key.Length==0)return;
                _saved=Saved(_key);
                if(_running||_source is not {Valid:true} source)return;
                if(_saved.FirstOrDefault(r=>r.Source.Matches(source)) is not { } report)return;
                _applied=report;_onReserve=false;_rows.Clear();_draft=false;
                Request(SavedTarget(),Environment.TickCount64);
            }
        }
        internal VideoDecoderCandidate? Candidate(Configuration c)=>_inventory.FirstOrDefault(x=>x.Id==c.Id);
        internal string Label(Configuration c)=>Candidate(c)?.Label??c.Id;
        internal bool Available(Configuration c)=>CanTest(c)&&Candidate(c) is not null&&
            (NetworkFfmpegManager.IsReady||FfmpegRuntime.IsValidation)&&
            (_source?.Codec!="MJPEG"||c==Default);
        private Configuration SavedTarget()
        {
            if(_applied is { } saved)
            {
                if(Available(saved.Primary))return saved.Primary;
                if(saved.Reserve is {Cpu:not null} reserve&&Available(reserve)){_onReserve=true;return reserve;}
            }
            return DefaultFor(_source);
        }
        private Configuration? NextBootstrap(Configuration current)
        {
            if(_running||_applied is not null||_source is not { } source||current.Cpu is null||source.Codec=="MJPEG")return null;
            Configuration[] plans=
                AvCodecThreadTuning.BootstrapPlans(Environment.ProcessorCount).Select(p=>new Configuration("libavcodec",p,"native")).ToArray();
            int index=Array.IndexOf(plans,current);return index>=0&&index+1<plans.Length?plans[index+1]:null;
        }
        // Worker completions from obsolete requests must not enter the next trial.
        private bool CurrentDecoder(Configuration config,long revision)=>_revision==revision&&_desired==config&&_active==config;
        private bool IncludeWindow(long? window)=>!MeasuringMetrics||window==_metricWindow;
        internal bool Published(Configuration config,long revision,long? window,SKBitmap bitmap)
        {
            lock(_gate)
            {
                if(!CurrentDecoder(config,revision))return false;
                if(IncludeWindow(window))Delivered();
                // ConditionalWeakTable owns no pixel storage; a frame stamp is
                // removed on last pixel release, even when preview never sees it.
                // Live preview outside a measurement needs no per-frame evidence allocation.
                if(MeasuringMetrics&&window==_metricWindow){Evidence.Remove(bitmap);Evidence.Add(bitmap,new(this,revision,window));}
                return true;
            }
        }
        private bool InMeasuredWindow(SKBitmap bitmap)=>MeasuringMetrics&&Evidence.TryGetValue(bitmap,out var e)&&
            ReferenceEquals(e.Session,this)&&e.Revision==_revision&&e.Window==_metricWindow;
        internal void Previewed(SKBitmap bitmap)
        {lock(_gate)if(InMeasuredWindow(bitmap))_trialPreview++;}
        internal static void VerifyEvidence()
        {
            var s=new Session();var c=Default;long now=Environment.TickCount64;
            s._running=true;s._desired=c;s._active=c;s._warmupDone=true;s._window=now;s._metricWindow=1;
            using var first=new SKBitmap(2,2);using var stale=new SKBitmap(2,2);using var other=new SKBitmap(2,2);
            if(!s.Published(c,0,1,first)||!s.Published(c,0,null,stale)||s.Published(c,1,1,other))throw new InvalidDataException("Video publication revision");
            s.Previewed(first);s.Previewed(stale);s.Previewed(other);
            var token=s.RecognitionTrial(first).Revision;s.CompleteRecognition(token);
            if(s._delivered!=1||s._trialPreview!=1||s._fastScans!=1||s.RecognitionTrial(stale).Revision.HasValue)throw new InvalidDataException("Video measured frame provenance");
            s._metricWindow++;s.Previewed(first);s.CompleteRecognition(token);
            if(s._trialPreview!=1||s._fastScans!=1||s.RecognitionTrial(first).Revision.HasValue)throw new InvalidDataException("Video stale window exclusion");
            ForgetPicture(first);ForgetPicture(stale);
        }
        internal static void VerifyStartupSelection()
        {
            var cpu=Default;var gpu=new Configuration("ffmpeg-d3d11va-0-1234",null,"ffmpeg");
            var key=new string('a',64);var date=DateTimeOffset.UtcNow;
            var main=new Source("H265",3840,2160,8,24,0);
            var saved=new Report(key,main,gpu,cpu,[],date);
            var older=saved with {Source=main with {Fps=30},Date=date.AddDays(-1)};
            var ten=saved with {Source=new Source("Main10",3840,2160,10,24,0),Date=date.AddDays(-2)};
            var reports=new[]{older,ten,saved};
            if(StartupReport(reports,"H265",(3840,2160,0),0)!=saved||
                StartupReport(reports,"H265",(3840,2160,8),0,older)!=older||
                StartupReport(reports,"Main10",(3840,2160,10),0)!=ten||
                StartupReport(reports,"H264",(3840,2160,0),0) is not null||
                StartupReport(reports,"H265",(1920,1080,0),0) is not null||
                StartupReport(reports,"H265",(3840,2160,8),24) is not null)
                throw new InvalidDataException("Saved decoder startup shape selection");
            // Simulate an already requested provisional GPU without native hardware.
            var s=new Session();s._saved=reports;s._applied=saved;s._desired=gpu;s._revision=7;
            s.ConfirmShape("H265",(3840,2160,8));s.DiscoverRate(24,1000,24);
            if(s._revision!=7||s._desired!=gpu||s._source?.Fps!=24)
                throw new InvalidDataException("Confirming source must not reopen saved GPU");
            // A failed provisional GPU must not be retried when depth/FPS are confirmed.
            var reserve=new Session();reserve._saved=reports;reserve._applied=saved;reserve._desired=cpu;reserve._onReserve=true;reserve._revision=8;
            reserve.ConfirmShape("H265",(3840,2160,8));reserve.DiscoverRate(24,1000,24);
            if(reserve._revision!=8||reserve._desired!=cpu||!reserve._onReserve)
                throw new InvalidDataException("Confirming source must retain CPU reserve");
        }
        internal static void VerifyInterrupted()
        {
            var s=new Session();var c=Default;
            var good=new Result(c,true,24,24,24,24,10,12,0,0,45,"",10,FastQr:true);
            s._source=new Source("H265",1920,1080,8,24,0);s._draft=true;s._running=true;
            s.Record(good);s.Record(good with {Passed=false,Reason="partial",Seconds=2});
            s.TransportLost(true);
            var state=s.ReadState();
            if(state.Running||state.Primary!=c||state.Results.Length!=1||state.Results[0]!=good||state.Error!="interrupted")
                throw new InvalidDataException("Interrupted optimization retains completed evidence");
            s.Record(good with {Passed=false,Reason="decoder failure",Seconds=2});
            if(s.ReadState().Results[0].Working)throw new InvalidDataException("Actual failure invalidates previous evidence");
        }
        internal Snapshot ReadState()
        {
            lock(_gate)
            {
                var rows=SelectionRows();
                var proposed=(_applied?.Primary,_applied?.Reserve);
                if(_draft)proposed=Propose(rows,_inventory,_applied,_stage=="done"&&_confirmPair?_confirmedPrimary:null,_stage=="done"&&_confirmPair?_confirmedBackup:null);
                if(_draft)
                {
                    var available=rows.Where(r=>CanTest(r.Config)&&Candidate(r.Config) is not null).ToArray();
                    var pair=new[]{proposed.Item1,proposed.Item2};
                    var gpu=pair.FirstOrDefault(c=>c is {Cpu:null})??BestWorking(available,true);
                    var cpu=pair.FirstOrDefault(c=>c is {Cpu:not null})??BestWorking(available,false);
                    proposed=Order(gpu,cpu,_applied?.Primary.Cpu is null);
                }
                double? current=null,total=null;
                if(_running)
                {
                    long now=Environment.TickCount64;double overhead=_setupCount>0?Math.Clamp(_setupSeconds/_setupCount,0.5,15):3;
                    current=_warmupDone&&_window>=0?Math.Max(0,_trialSeconds-(now-_window)/1000d):Math.Max(1,overhead-(now-_requested)/1000d)+_trialSeconds;
                    int screens=_confirmed?0:Math.Max(0,_order.Length-_index-1);
                    int confirmations=Math.Max(0,_total-_index-1-screens);
                    total=current+screens*(_trialPolicy.ScreeningSeconds(_source?.Fps??24)+overhead)+confirmations*(10+overhead);
                }
                return new(_source,_active,proposed.Item1,proposed.Item2,rows,_running,_index,_total,_progress,_stage,_running?_desired:null,_error,_before,_onReserve,current,total,_pendingPrimary is not null);
            }
        }
        private void Request(Configuration c,long now)
        {
            _desired=c;_revision++;_requested=now;_opened=_trialOpened=0;_window=-1;_progress=0;_stage="key";
            _trialSeconds=_running&&_confirmPair&&!_confirmed?_trialPolicy.ScreeningSeconds(_source?.Fps??24):10;
            _modeMismatch=_warmupDone=_reconnecting=false;_recoveries=0;_lastOutput=-1;_healthAt=-1;_bad=0;
        }
        private Result[] SelectionRows()
        {
            var rows=_draft?_rows.ToArray():_applied?.Results??[];
            return !_running&&_source is {Valid:true} source?Regrade(rows,source,CurrentPolicy):rows;
        }
        private void RestoreDraft()
        {
            if(_key.Length==0||_draft||_source is not {Valid:true} source||FindDraft(_key,source) is not { } draft)return;
            _rows.Clear();_rows.AddRange(draft.Results);_before=draft.Before;_draft=true;
            _confirmPair=false;_confirmedPrimary=_confirmedBackup=null;
        }
        private Configuration[] Plans()=>new[]{_active??_desired}.Concat(Configurations(_inventory,_source)).Where(c=>Available(c)&&CanTest(c)).Distinct().Take(128).ToArray();
        internal bool Begin(Configuration? only=null,bool remaining=false)
        {
            lock(_gate)
            {
                if(_key.Length==0||_running||_source is not {Valid:true} source||_active is null||only is not null&&remaining)return false;
                var existing=SelectionRows();var plans=Plans();
                if(only is not null)plans=plans.Where(c=>c==only).ToArray();
                else if(remaining)plans=plans.Where(c=>NeedsMeasurement(existing.FirstOrDefault(r=>r.Config==c))).ToArray();
                if(plans.Length==0)return false;
                // Preflight does not open a second camera or claim measured FPS.
                // A selected retry bypasses the cached driver check.
                var compatibility=VideoCompatibilityCache.Open(_key,source);_compatibility=compatibility;
                var blocked=compatibility.Preflight(plans,only is not null);
                var runnable=plans.Where(c=>!blocked.ContainsKey(c)).OrderBy(c=>c==_active?-1:compatibility.Priority(c)).ToArray();
                // Preserve the pre-test restore target if the previous switch has not yet completed.
                _restore=_active==_desired?_active:_desired;
                _order=runnable;_rows.Clear();_rows.AddRange(existing);
                // Retain completed evidence until a new trial actually completes or fails.
                if(only is null&&!remaining)_before=null;
                _draft=true;_confirmPair=only is null;_error="";_running=true;_confirmed=false;_confirming=_confirmedPrimary=_confirmedBackup=null;
                _trialPolicy=CurrentPolicy;_setupCount=0;_setupSeconds=0;
                _index=0;_transportRetries=0;_total=_order.Length+(_confirmPair?2:0);
                foreach(var (config,reason) in blocked)
                {
                    // Preserve prior measurements as historical evidence, not as
                    // a successful measurement of this failed compatibility check.
                    Record(new(config,false,0,0,0,0,0,0,0,0,0,reason));
                }
                RememberDraft(new(_key,source,_rows.ToArray(),_before));
                if(_order.Length==0){Finish(Environment.TickCount64);return true;}
                Request(_order[0],Environment.TickCount64);return true;
            }
        }
        private Configuration RestoreTarget(bool interrupted)
        {
            var restore=_restore??_applied?.Primary??DefaultFor(_source);
            // Do not leave an unassigned camera on a failed experimental path.
            // Saved pairs are never changed implicitly; this is session-local recovery.
            if(_rows.Any(r=>r.Config==restore&&!r.Working&&r.Reason!="partial"&&r.Reason!="no-key")||
                interrupted&&_applied is null&&_rows.Any(r=>r.Config==restore&&!r.Passed))
            {
                if(_applied?.Reserve is {Cpu:not null} backup&&Available(backup)&&!_rows.Any(r=>r.Config==backup&&!r.Working))
                {_onReserve=true;return backup;}
                return RecommendAvailable(_rows,_inventory).Primary??DefaultFor(_source);
            }
            return restore;
        }
        internal void Cancel(string reason="canceled")
        {
            lock(_gate)if(_running)
            {
                long now=Environment.TickCount64;
                // Preserve completed and partial measurements. A canceled run is not
                // an approved replacement for the saved primary/reserve pair.
                if(_window>=0&&now>_window)
                    Record(Measure(now,"partial"));
                _compatibility?.Flush();_compatibility=null;
                _running=false;_error=reason;_confirming=null;CommitPendingAssignment();
                Request(RestoreTarget(reason!="canceled"),now);_sourceAt=-1;_stage="canceled";
            }
        }
        internal void Tick()
        {
            lock(_gate)
            {
                if(!_running)return;
                long now=Environment.TickCount64;
                if(_reconnecting){if(now-_requested>30000)Cancel("no-stream");return;}
                if(_lastIngressAt>=0&&now-_lastIngressAt>15000||_lastObservation>=0&&now-_lastObservation>15000){Cancel("no-stream");return;}
                // Keyframe timeout is a result for this trial, not the end of the run.
                // Never step through all devices on a disconnected source.
                if(_trialOpened==0&&now-_requested>15000&&_lastIngressAt>=0&&now-_lastIngressAt<2500)
                    Next(Measure(now,"no-key"),now);
            }
        }
        internal bool Apply(Configuration primary,Configuration? reserve)
        {
            lock(_gate)
            {
                if(_key.Length==0||_source is not {Valid:true} source||!Available(primary)||!CanTest(primary)||reserve is not null&&(!Available(reserve)||!CanTest(reserve)))return false;
                var rows=SelectionRows();
                if(!rows.Any(r=>r.Config==primary&&r.Working)||reserve is not null&&((reserve.Cpu is null)==(primary.Cpu is null)||!rows.Any(r=>r.Config==reserve&&r.Working)))return false;
                if(_running)
                {
                    // The user's selection is queued; no disk flush or decoder switch may contaminate the timed test.
                    _pendingPrimary=primary;_pendingReserve=reserve;return true;
                }
                _applied=Save(_key,source,rows,primary,reserve);_saved=Saved(_key);_onReserve=false;_error="";
                _rows.Clear();_draft=false;Request(primary,Environment.TickCount64);return true;
            }
        }
        private void CommitPendingAssignment()
        {
            var primary=_pendingPrimary;var reserve=_pendingReserve;_pendingPrimary=_pendingReserve=null;
            if(primary is null)return;
            if(_source is not {Valid:true} source||!Available(primary)||!_rows.Any(r=>r.Config==primary&&r.Working)||
                reserve is not null&&(!Available(reserve)||!_rows.Any(r=>r.Config==reserve&&r.Working)))
            {_error="selection-invalid";return;}
            try
            {
                _applied=Save(_key,source,_rows.ToArray(),primary,reserve);_saved=Saved(_key);_restore=primary;_onReserve=false;
                RememberDraft(new(_key,source,_rows.ToArray(),_before));
            }
            catch{_error="selection-save";}
        }
        internal void ResetSelection()
        {
            lock(_gate)
            {
                if(_key.Length==0||_running)return;Reset(_key,_source);_saved=Saved(_key);_applied=null;_rows.Clear();_draft=false;_before=null;_onReserve=false;_error="";
                Request(DefaultFor(_source),Environment.TickCount64);
            }
        }
        // Missing container metadata is not a reason to instantiate a CPU decoder.
        // The saved report is scoped to the same camera/hardware/FPS-cap key.
        // Known values must agree; unknown dimensions/depth are provisional only.
        private static bool MatchesKnown(Source source,string codec,(int Width,int Height,int Bits) shape,int cap)
            =>source.Cap==cap&&(source.Codec==codec||codec=="H265"&&shape.Bits==0&&source.Codec=="Main10")&&
                (shape.Width<=0||source.Width==shape.Width)&&(shape.Height<=0||source.Height==shape.Height)&&
                (shape.Bits is not (8 or 10)||source.Bits==shape.Bits);
        private static Report? StartupReport(IEnumerable<Report> saved,string codec,(int Width,int Height,int Bits) shape,int cap,Report? preferred=null)
        {
            var matching=saved.Where(r=>MatchesKnown(r.Source,codec,shape,cap)).ToArray();
            // Multiple tested source rates are possible. Prefer the already selected
            // report, otherwise the most recent explicit assignment for this camera.
            return preferred is not null&&matching.Contains(preferred)?preferred:
                matching.OrderByDescending(r=>r.Date).FirstOrDefault();
        }
        private void SelectObservedReport(Report? report,long now)
        {
            var previous=_applied;
            if(previous==report)return; // confirmation must not reopen an identical decoder
            _applied=report;
            // Preserve a working CPU reserve while validating another report for
            // the same failed GPU; do not retry it just because the FPS became known.
            bool keepReserve=_onReserve&&report is not null&&previous?.Primary==report.Primary&&
                (_desired==report.Reserve||_desired==DefaultFor(_source));
            if(keepReserve)return;
            _onReserve=false;
            var target=SavedTarget();
            if(target!=_desired)Request(target,now);
        }
        private void UpdateSourceShape(string codec,(int Width,int Height,int Bits) shape)
        {
            if(shape.Width<=0||shape.Height<=0||shape.Bits is not (8 or 10))return;
            var next=new Source(codec,shape.Width,shape.Height,shape.Bits,0,_cap);
            if(_source is not null&&_source.SameShape(next))return;
            bool changed=_source is not null;
            if(_running)Cancel("source-changed");
            _source=next;_sourceAt=-1;_rateChange=0;_timelineRateKnown=false;_timelineFps=null;
            _rows.Clear();_draft=false;_before=null;_healthAt=-1;_bad=0;
            long now=Environment.TickCount64;
            var report=StartupReport(_saved,codec,shape,_cap,_applied);
            if(report is not null||_applied is not null)SelectObservedReport(report,now);
            else if(changed||!Available(_desired)||next.Codec=="MJPEG")
            {
                _onReserve=false;
                var target=DefaultFor(next);if(target!=_desired)Request(target,now);
            }
        }
        // Called on a complete random-access AU, before the old decoder is released.
        internal (Configuration Config,long Revision) AtKey(string codec,(int Width,int Height,int Bits) shape)
        {
            lock(_gate)
            {
                if(shape.Width>0&&shape.Height>0&&shape.Bits is 8 or 10)UpdateSourceShape(codec,shape);
                else if(_source is null&&_applied is null&&!_running)
                {
                    var report=StartupReport(_saved,codec,shape,_cap);
                    if(report is not null)SelectObservedReport(report,Environment.TickCount64);
                }
                return (_desired,_revision);
            }
        }
        internal void ConfirmShape(string codec,(int Width,int Height,int Bits) shape)
        {lock(_gate)UpdateSourceShape(codec,shape);}
        internal void Opened(Configuration c)
        {
            lock(_gate)
            {
                _active=c;_opened=Environment.TickCount64;
                if(_running&&c==_desired)
                {
                    if(_trialOpened==0)
                    {
                        _trialOpened=_opened;_stage="probe";
                        _probeDecoded=_decoded;_probeDelivered=_delivered;_probeIngress=_lastIngress;
                        // Even a driver that fails before the next periodic sample
                        // can have produced pictures; retain the early window.
                        if(_lastIngress>=0)StartWindow(_opened,_lastIngress,_lastSkipped,0);
                    }
                    _reconnecting=false;
                }
                else if(_stage=="key")_stage="";
            }
        }
        internal void Closed(Configuration? c)
        {
            lock(_gate)if(c is not null&&_active==c)
            {
                _active=null;_opened=0;
                // Reopening the same test after a queue epoch change must not reset
                // its measurement or restart its deadline. Count the lost time.
                if(_running&&_desired==c)_stage="recovery";
            }
        }
        internal void Decoded(Configuration config,long revision,int count)
        {lock(_gate)if(CurrentDecoder(config,revision))_decoded+=Math.Max(0,count);}
        private void Delivered()
        {
            lock(_gate)
            {
                _delivered++;long now=Environment.TickCount64;
                if(_running&&_active==_desired&&_window>=0&&_lastOutput>=0)
                {
                    long interval=now-_lastOutput;_gap=Math.Max(_gap,interval);
                    if(MeasuringMetrics)_trialSamples.Gap.Add(interval);
                }
                if(!_running||_active==_desired)_lastOutput=now;
            }
        }
        // A trial token is captured when recognition is scheduled, not at completion.
        // Fast is forced during probe and measurement, while only work started
        // within the measured revision contributes to the independent counter.
        internal (bool Fast,long? Revision) RecognitionTrial(SKBitmap bitmap)
        {
            lock(_gate)return (_running,InMeasuredWindow(bitmap)?(long?)_metricWindow:null);
        }
        internal void CompleteRecognition(long? window)
        {
            lock(_gate)if(window.HasValue&&MeasuringMetrics&&window.Value==_metricWindow)_fastScans++;
        }
        private static double ProcessCpu(){using var p=Process.GetCurrentProcess();return p.TotalProcessorTime.TotalSeconds;}
        private void Record(Result row)
        {
            // A failed preflight or retry without completed measurements must
            // not erase earlier numbers or mislabel them as a new successful test.
            var previous=_rows.FirstOrDefault(r=>r.Config==row.Config);
            if(row.Reason=="partial"&&previous is {Seconds:>0})return;
            if(!row.Passed&&row.Seconds==0&&previous is {Seconds:>0})
                row=previous with {Passed=false,Reason="previous-"+row.Reason};
            _rows.RemoveAll(r=>r.Config==row.Config);_rows.Add(row);
            if(_draft&&_key.Length!=0&&_source is {Valid:true} source)
                RememberDraft(new(_key,source,_rows.ToArray(),_before));
        }
        private void StartWindow(long now,long ingress,long skipped,long age)
        {
            _window=now;_startInput=ingress;_startSkipped=skipped;_startDecoded=_decoded;_startDelivery=_delivered;
            _startPreview=_trialPreview;_startQr=_fastScans;_cpuStart=ProcessCpu();_peak=age;_gap=0;_lastOutput=-1;
            _metricWindow++;_trialSamples.Reset();
        }
        private Result Measure(long now,string? failure=null)
        {
            if(_window<0||now<=_window)
                return new(_desired,false,0,0,0,0,0,0,0,0,0,failure??"no-output",0,_recoveries);
            double seconds=(now-_window)/1000d;
            double input=Math.Max(0,_lastIngress-_startInput)/seconds,decode=(_decoded-_startDecoded)/seconds,delivery=(_delivered-_startDelivery)/seconds;
            double preview=(_trialPreview-_startPreview)/seconds,qr=(_fastScans-_startQr)/seconds;
            double cpu=Math.Clamp((ProcessCpu()-_cpuStart)/seconds/Math.Max(1,Environment.ProcessorCount)*100,0,100);
            long lost=Math.Max(0,_lastSkipped-_startSkipped);
            double nominal=_source?.Fps??0,required=_timelineRateKnown&&nominal>0?nominal:input;
            double expected=_cap>0?Math.Min(required,_cap):required;
            double gap=_lastOutput>=0?Math.Max(_gap,now-_lastOutput):_gap;
            string reason=failure??Assessment(input,nominal,expected,decode,delivery,preview,lost,_peak,gap,_recoveries,_modeMismatch,_timelineRateKnown,_timelineFps,_trialPolicy,qr,cpu);
            return new(_desired,reason.Length==0,input,decode,delivery,preview,qr,cpu,lost,_peak,gap,reason,seconds,_recoveries,_warmupDone,_warmupDone?_trialSamples.Snapshot():null,CurrentMeasurementRevision);
        }
        private void Next(Result row,long now)
        {
            if(_index==0&&!_confirmed&&_before is null)_before=row;
            if(_warmupDone&&_window>=_requested){_setupSeconds+=Math.Clamp((_window-_requested)/1000d,0,15);_setupCount++;}
            _compatibility?.Remember(row);
            Record(row);_index++;_transportRetries=0;
            if(!_confirmed&&_index<_order.Length){Request(_order[_index],now);return;}
            if(!_confirmPair){Finish(now);return;}
            if(!_confirmed)
            {
                _confirmed=true;_confirming=RecommendAvailable(_rows,_inventory).Primary;
                if(_confirming is not null){Request(_confirming,now);return;}
            }
            else if(_confirmedPrimary is null)
            {
                if(row.Passed)_confirmedPrimary=row.Config;
                else if(RecommendAvailable(_rows,_inventory).Primary is { } next)
                {_confirming=next;_total++;Request(next,now);return;}
                if(_confirmedPrimary is { } primary&&Backup(_rows,primary,_inventory) is { } backup)
                {_confirming=backup;Request(backup,now);return;}
            }
            else
            {
                if(row.Passed)_confirmedBackup=row.Config;
                else if(Backup(_rows,_confirmedPrimary,_inventory) is { } next)
                {_confirming=next;_total++;Request(next,now);return;}
            }
            Finish(now);
        }
        private void Finish(long now)
        {
            _compatibility?.Flush();_compatibility=null;
            _total=_index;
            _running=false;_confirming=null;CommitPendingAssignment();
            var target=_applied is not null?RestoreTarget(true):RecommendAvailable(_rows,_inventory).Primary??RestoreTarget(true);
            Request(target,now);_sourceAt=-1;_stage="done";_progress=1;
            if(_error.Length==0&&RecommendAvailable(_rows,_inventory).Primary is null)_error="no-pass";
        }
        internal bool Failed(Configuration config,string reason)
        {
            lock(_gate)
            {
                long now=Environment.TickCount64;
                if(_running&&_desired==config)
                {
                    var result=_warmupDone?Measure(now,reason):new Result(config,false,0,0,0,0,0,0,0,0,0,"compat-probe / "+reason);
                    Next(result,now);return true;
                }
                if(_running||config!=_desired)return true;
                if(_applied is { } selected&&config==selected.Primary&&config.Cpu is null&&!_onReserve&&selected.Reserve is {Cpu:not null} backup&&Available(backup))
                {_onReserve=true;Request(backup,now);_error="reserve";return true;}
                var baseline=DefaultFor(_source);
                if(_applied is not null&&config!=baseline&&Available(baseline))
                {_onReserve=true;Request(baseline,now);_error="reserve";return true;}
                if(reason=="overload"&&NextBootstrap(config) is { } next){Request(next,now);return true;}
                _error=reason;return false;
            }
        }
        private void DiscoverRate(long ingress,long now,double? timelineFps)
        {
            if(_source is null)return;
            // Prefer camera media time over processing speed. Never replace a
            // known media cadence with a slow decoder's wall-clock throughput.
            bool timed=timelineFps is >=1 and <=120;
            if(!timed&&_timelineRateKnown)return;
            if(_sourceAt<0||ingress<_sourceIngress){_sourceAt=now;_sourceIngress=ingress;if(!timed)return;}
            if(_source.Fps>0&&now-_sourceAt<3000)return;
            if(!timed&&now-_sourceAt<3000)return;
            double fps=timed?timelineFps!.Value:(ingress-_sourceIngress)*1000d/Math.Max(1,now-_sourceAt);
            _sourceAt=now;_sourceIngress=ingress;
            if(fps is <1 or >120)return;
            if(timed)_timelineRateKnown=true;
            // Round near integer broadcast rates; allow the normal 29.97/30 tolerance.
            double nominal=Math.Round(fps,1);
            if(_source.Fps<=0)
            {
                _source=_source with {Fps=nominal};RestoreDraft();
                var matched=_saved.FirstOrDefault(r=>r.Source.Matches(_source));
                SelectObservedReport(matched,now);
                if(_key.Length>=12)CameraLifecycleLog.Mark($"decoder report match / {_key[..12]} / {_source.Codec} {_source.Width}x{_source.Height} {_source.Bits}bit {_source.Fps:F1}fps / {(matched is null?"not found":"found")}");
            }
            else if(Math.Abs(fps-_source.Fps)>Math.Max(.6,_source.Fps*.05))
            {
                if(++_rateChange>=3)
                {
                    if(_running)Cancel("source-changed");
                    _source=_source with {Fps=nominal};_rateChange=0;_rows.Clear();_draft=false;_before=null;RestoreDraft();
                    _healthAt=-1;_bad=0;
                    var report=_saved.FirstOrDefault(r=>r.Source.Matches(_source));
                    if(report is null&&_applied is null)
                    {
                        _onReserve=false;
                        var target=DefaultFor(_source);if(target!=_desired)Request(target,now);
                    }
                    else SelectObservedReport(report,now);
                }
            }
            else _rateChange=0;
        }
        internal void Observe(long ingress,long skipped,long age,string actualMode,double? timelineFps=null,bool lagKnown=true)
        {
            lock(_gate)
            {
                long now=Environment.TickCount64;
                if(_lastIngress>=0&&(ingress<_lastIngress||skipped<_lastSkipped))
                {
                    // Raw queue counters can restart at a new transport session.
                    // Never subtract the old baseline from the new counters.
                    if(_running)
                    {
                        if(_transportRetries++==0){if(_window>=0&&now>_window)Record(Measure(now,"partial"));Request(_desired,now);}
                        else Cancel("interrupted");
                    }
                    _sourceAt=-1;_healthAt=-1;_bad=0;
                }
                _timelineFps=timelineFps is >=1 and <=120?timelineFps:null;
                bool quiet=(!lagKnown||age<=100)&&(_lastIngress<0||skipped==_lastSkipped)&&_active==_desired;
                if(ingress!=_lastIngress)_lastIngressAt=now;
                _lastIngress=ingress;_lastSkipped=skipped;_lastObservation=now;
                if(!_running)
                {
                    // Do not reinterpret an overloaded test or a pending restore as
                    // a new nominal camera rate and erase its completed results.
                    if(_timelineFps.HasValue||_source?.Fps<=0||quiet)DiscoverRate(ingress,now,_timelineFps);
                    else{_sourceAt=-1;_rateChange=0;}
                }
                if(_running)
                {
                    if(_trialOpened==0||_reconnecting||_source is not {Valid:true})return;
                    // Start accounting as soon as possible; retain this early window
                    // if recovery happens during warm-up. A clean warm-up is discarded.
                    if(_window<0)StartWindow(now,ingress,skipped,age);
                    _peak=Math.Max(_peak,age);
                    if(_warmupDone&&_active==_desired&&actualMode.Length>0)_modeMismatch|=actualMode!=_desired.Readback;
                    if(!_warmupDone)
                    {
                        long probeElapsed=now-_trialOpened;
                        bool output=_active==_desired&&_decoded>_probeDecoded&&_delivered>_probeDelivered;
                        var decision=VideoCompatibilityCache.PictureProbe(probeElapsed,output&&actualMode.Length>0,output&&actualMode.Length>0&&actualMode!=_desired.Readback,
                            _probeIngress>=0&&ingress-_probeIngress>=3&&now-_lastIngressAt<2500);
                        if(decision==VideoCompatibilityCache.ProbeDecision.NoPictures||decision==VideoCompatibilityCache.ProbeDecision.ReadbackMismatch)
                        {
                            string why=decision==VideoCompatibilityCache.ProbeDecision.NoPictures?"compat-probe / no pictures":"compat-probe / readback mismatch";
                            // This is a compatibility trial, not a performance measurement.
                            Next(new(_desired,false,0,0,0,0,0,0,0,0,0,why),now);return;
                        }
                        if(decision!=VideoCompatibilityCache.ProbeDecision.Ready)
                        {_stage="probe";_progress=Math.Clamp(probeElapsed/6000d*.15,0,.15);return;}
                        _warmupDone=true;StartWindow(now,ingress,skipped,age);
                    }
                    if(MeasuringMetrics){if(lagKnown)_trialSamples.Queue.Add(age);_trialSamples.SampleMemory(now);}
                    double seconds=(now-_window)/1000d;_stage=_active==_desired?(_confirmed?"confirm":"measure"):"recovery";
                    _progress=.15+.85*Math.Clamp(seconds/_trialSeconds,0,1);
                    if(seconds>=_trialSeconds)
                    {
                        var result=Measure(now);
                        // Close calls get the same full measurement as the finalists.
                        // A clearly fast or clearly overloaded candidate can finish screening early.
                        double expected=_cap>0?Math.Min(_source.Fps,_cap):_source.Fps;
                        double cutoff=expected*_trialPolicy.FpsPercent/100d;
                        bool nearFps=Math.Abs(Math.Min(result.Preview,result.Delivery)-cutoff)<=expected*.015;
                        bool nearLag=result.QueuePeak>0&&Math.Abs(result.QueuePeak-_trialPolicy.MaxLagMs)<=_trialPolicy.MaxLagMs*.10;
                        bool nearGap=Math.Abs(result.Gap-Math.Max(_trialPolicy.MaxGapMs,_trialPolicy.GapFrames*1000d/Math.Max(1,expected)))<=_trialPolicy.MaxGapMs*.10;
                        bool nearOther=_trialPolicy.MinQr>0&&Math.Abs(result.Qr-_trialPolicy.MinQr)<=.5||_trialPolicy.MaxCpu<100&&Math.Abs(result.Cpu-_trialPolicy.MaxCpu)<=2;
                        if(_trialSeconds<10&&(nearFps||nearLag||nearGap||nearOther))
                        {_trialSeconds=10;_progress=.15+.85*Math.Clamp(seconds/10,0,1);}
                        else Next(result,now);
                    }
                    return;
                }
                if(_active is not { } c||c!=_desired||_opened==0||_source is not {Valid:true} source)return;
                // Initial software escalation is bounded and session-local. A
                // user-assigned CPU plan is never silently tuned; only an assigned
                // GPU may fall back when it demonstrably cannot keep up.
                bool bootstrap=_applied is null&&NextBootstrap(c) is not null;
                if(!bootstrap&&(_applied?.Primary!=c||c.Cpu is not null||_onReserve))return;
                if(_healthAt<0){_healthAt=now;_healthInput=ingress;_healthSkipped=skipped;_healthDecoded=_decoded;_healthDelivery=_delivered;_healthPeak=age;return;}
                _healthPeak=Math.Max(_healthPeak,age);if(now-_healthAt<5000)return;
                double elapsed=(now-_healthAt)/1000d,rate=(ingress-_healthInput)/elapsed;
                bool mediaStable=_timelineFps is double media&&Math.Abs(media-source.Fps)<=Math.Max(.6,source.Fps*.05);
                double target=mediaStable?source.Fps:rate;
                bool delayed=_healthPeak>=250||mediaStable&&rate<source.Fps*.95;
                bool overloaded=delayed&&(mediaStable||skipped>_healthSkipped&&Math.Abs(rate-source.Fps)<=Math.Max(.6,source.Fps*.05))&&
                    ((_decoded-_healthDecoded)/elapsed<target*.95||(_delivered-_healthDelivery)/elapsed<(_cap>0?Math.Min(target,_cap):target)*.95);
                _bad=overloaded?_bad+1:0;_healthAt=-1;
                if(_bad>=2)Failed(c,"overload");
            }
        }
        internal bool NoOutput(Configuration? config,out bool advanced)
        {
            lock(_gate)
            {
                advanced=false;
                long now=Environment.TickCount64;
                // A stream with no recent ingress is a transport problem, not
                // evidence against the current decoder. Only bounded trials
                // with arriving AUs may advance on a picture timeout.
                if(_lastIngressAt<0||now-_lastIngressAt>2500)return false;
                if(!_running)
                {
                    // Let a requested restore reach a random-access picture even
                    // if the abandoned GPU no longer produces output. Bounded wait.
                    if(config==_desired)
                    {
                        if(config is {Cpu:null}&&_applied is not null&&Failed(config,"no-output"))
                        {advanced=true;return true;}
                        return false;
                    }
                    if(now-_requested<15000)return true;
                    // A stalled, obsolete context may be disposed once; the next
                    // transport-provided key can initialize the requested path.
                    advanced=config is not null;return advanced;
                }
                if(config is not null&&_desired!=config)
                {
                    if(now-_requested<15000)return true;
                    Next(Measure(now,"no-key"),now);advanced=true;return true;
                }
                // A transport-level picture deadline may fire while a new decoder
                // is waiting for its key. Give that trial its own full deadline.
                if(_trialOpened==0&&now-_requested<15000)return true;
                if(_trialOpened!=0&&now-_trialOpened<12000)return true;
                Next(Measure(now,_trialOpened==0?"no-key":"no-output"),now);advanced=true;return true;
            }
        }
        internal void Discontinuity(Configuration? config)
        {
            lock(_gate)if(_running&&_trialOpened!=0&&config is not null&&config==_desired&&_active==config)
            {
                // Queue recovery is evidence of overload, not an untested decoder.
                // Keep the same trial and its counters across the next keyframe.
                _recoveries++;_stage="recovery";
            }
        }
        internal void TransportLost(bool reconnect)
        {
            lock(_gate)
            {
                // Reconnect the camera, not the interrupted benchmark.
                if(_running)Cancel("interrupted");
                _lastIngress=-1;_lastIngressAt=-1;_sourceAt=-1;_healthAt=-1;_bad=0;_active=null;_opened=0;
            }
        }
    }
    internal static void Verify()
    {
        VideoCompatibilityCache.Verify();VideoTrialSamples.Verify();Session.VerifyEvidence();Session.VerifyInterrupted();Session.VerifyStartupSelection();
        AdaptiveVideoDecoder.VerifyConfiguredKeys();AvCodecThreadTuning.Verify();VideoHardwareRegistry.Verify();
        if(VideoDecoderManager.ValidId("auto")||VideoDecoderManager.ValidId("hardware")||VideoDecoderManager.ValidId("libde265"))throw new InvalidDataException("Retired decoder ID accepted");
        var cpu=Default;var other=cpu with {Cpu=new AvCodecThreadTuning.Plan(1,2,1)};var gpu=new Configuration("ffmpeg-d3d11va-0-1234",null,"ffmpeg");
        var qsv=new Configuration("ffmpeg-qsv-0-8086-1234",null,"ffmpeg");
        var intel=new VideoDecoderCandidate(qsv.Id,"Intel / QSV",0,0,true,0x8086);
        if(!gpu.Valid||!(gpu with {Readback="staging"}).Valid||CanTest(gpu with {Readback="staging"})||CanTest(gpu with {Readback="pooled"})||(gpu with {Readback="native"}).Valid||(gpu with {Readback="pooled"}).Valid||
            !qsv.Valid||!(qsv with {Readback="pooled"}).Valid||(qsv with {Readback="staging"}).Valid||(qsv with {Cpu=cpu.Cpu}).Valid||(gpu with {Cpu=cpu.Cpu}).Valid||
            (gpu with {Id="ffmpeg-vaapi-0-test"}).Valid||(cpu with {Readback="pooled"}).Valid||
            Configurations([new VideoDecoderCandidate("ffmpeg-vaapi-0-test","Unimplemented",0,0,true)]).Any(c=>c.Id!="libavcodec")||
            !Configurations([intel]).Where(c=>c.Id==qsv.Id).SequenceEqual(new[]{qsv})||CanTest(qsv with {Readback="pooled"}))
            throw new InvalidDataException("Registered configuration validation");
        AvCodecVideoDecoder.VerifyQsvSurface();CudaDriverInspection.Verify();WindowsVulkanDeviceMap.Verify();
        Result R(Configuration c,bool pass,double cpuLoad,double qr=10)=>new(c,pass,24,24,24,24,qr,cpuLoad,0,0,45,pass?"":"slow",FastQr:true,MeasurementRevision:CurrentMeasurementRevision);
        var inventory=new[]{new VideoDecoderCandidate(cpu.Id,"CPU",0,-1,false),new VideoDecoderCandidate(gpu.Id,"GPU",0,0,true),intel};
        var qsv9=qsv with {Id="ffmpeg-qsv9-0-8086-1234"};
        var cuda=qsv with {Id="ffmpeg-cuda-1-10DE-1234"};var cuvid=cuda with {Id="ffmpeg-cuvid-1-10DE-1234"};
        var d3d12=qsv with {Id="ffmpeg-d3d12va-1-10DE-1234"};var dxva2=qsv with {Id="ffmpeg-dxva2-0-8086-1234"};
        var added=new[]{new VideoDecoderCandidate(qsv9.Id,"Intel / QSV9",0,0,true,0x8086),
            new VideoDecoderCandidate(cuda.Id,"NVIDIA / NVDEC",0,1,true,0x10DE),new VideoDecoderCandidate(cuvid.Id,"NVIDIA / CUVID",0,1,true,0x10DE),
            new VideoDecoderCandidate(d3d12.Id,"NVIDIA / D3D12VA",0,1,true),new VideoDecoderCandidate(dxva2.Id,"Intel / DXVA2",0,0,true)};
        var extended=inventory.Concat(added).ToArray();
        foreach(var config in new[]{qsv9,cuda,cuvid,d3d12,dxva2})
            if(!config.Valid||(config with {Readback="staging"}).Valid||!Configurations(extended).Contains(config)||
                Configurations(extended).Contains(config with {Readback="pooled"}))throw new InvalidDataException("New GPU configuration");
        var pooled=d3d12 with {Readback="pooled"};
        if(Best(new[]{R(d3d12,true,20),R(pooled,true,10)},true)!=pooled||
            Best(new[]{R(d3d12,true,20),R(pooled,false,10)},true)!=d3d12)
            throw new InvalidDataException("Measured pooled readback selection");
        var quick=R(pooled,true,20) with {Metrics=new VideoTrialMetrics(8,42,null,null,null,20,20,0,0),Gap=75};
        var standard=R(d3d12,true,20) with {Metrics=new VideoTrialMetrics(12,50,null,null,null,20,20,0,0),Gap=60};
        if(Best(new[]{standard,quick},true)!=pooled||Best(new[]{standard with {Metrics=null},quick},true)!=d3d12)
            throw new InvalidDataException("Comparable P95 readback ranking");
        var nvBest=Recommend(new[]{R(cuda,true,5),R(cuvid,true,6),R(qsv9,true,10)},extended);
        if(nvBest.Primary!=cuda||nvBest.Reserve is not null)throw new InvalidDataException("GPU-only selection");
        var directBest=Recommend(new[]{R(d3d12,true,5),R(cuda,true,6),R(dxva2,true,10)},extended);
        if(directBest.Primary!=d3d12||directBest.Reserve is not null)throw new InvalidDataException("DirectX single GPU selection");
        var qsvBest=Recommend(new[]{R(qsv,true,5),R(gpu,true,10),R(cpu,true,20)},inventory);
        if(qsvBest.Primary!=qsv||qsvBest.Reserve!=cpu)throw new InvalidDataException("QSV measured selection / independent reserve");
        var best=Recommend(new[]{R(cpu,true,20),R(gpu,true,10),R(other,false,1)},inventory);
        if(best.Primary!=gpu||best.Reserve!=cpu||Recommend(new[]{R(cpu,true,20)},inventory).Reserve is not null||
            Recommend(new[]{R(cpu,true,20),R(gpu,true,10,1)},inventory).Primary!=gpu||Recommend(new[]{R(cpu,false,1)},inventory).Primary is not null||Order(gpu,cpu,false)!=(cpu,gpu))
            throw new InvalidDataException("Live decoder category policy");
        // Completed CPU results remain selectable after a partial GPU run.
        var partial=R(gpu,false,14) with {Reason="partial",Preview=2,Seconds=4};
        var slow=R(gpu,false,14) with {Seconds=10,Preview=18,Delivery=18};
        var fatal=slow with {Reason="libavcodec / receive / -1"};
        if(!NeedsMeasurement(R(cpu,true,20) with {FastQr=false})||NeedsMeasurement(R(cpu,true,20))||
            Best(new[]{R(cpu,true,10,1),R(other,true,20,10)},false)!=other||
            Best(new[]{R(cpu,true,10,1) with {FastQr=false},R(other,true,20,10)},false)!=cpu)
            throw new InvalidDataException("Comparable Fast QR benchmark results");
        var draft=RecommendAvailable(new[]{R(cpu,true,42),R(other,true,45),partial},inventory);
        if(draft.Primary!=cpu||draft.Reserve is not null||partial.Working||!slow.Working||fatal.Working||!NeedsMeasurement(partial)||!NeedsMeasurement(null)||
            NeedsMeasurement(R(gpu,false,14))||NeedsMeasurement(R(cpu,true,42)))
            throw new InvalidDataException("Partial live decoder result policy");
        var manual=new Report(new string('A',64),new Source("H265",1920,1080,8,24,0),cpu,gpu,[R(cpu,true,20),slow],DateTimeOffset.UtcNow);
        if(!manual.Valid||Propose(manual.Results,inventory,manual)!=(cpu,gpu)|| (manual with {Reserve=other,Results=[R(cpu,true,20),R(other,true,30)]}).Valid)
            throw new InvalidDataException("Manual category assignment");
        var configs=Configurations(inventory);
        if(!configs.Contains(gpu)||configs.Contains(gpu with {Readback="staging"})||!configs.Contains(cpu)||!configs.Contains(qsv)||configs.Distinct().Count()!=configs.Length)
            throw new InvalidDataException("Live decoder inventory coverage");
        if(Assessment(24,24,24,24,24,24,0,0,60,0,false)!=""||
            Assessment(24,24,24,14,14,14,0,0,120,0,false)!="slow"||
            Assessment(24,24,24,20,20,20,0,0,120,1,false)!="recovery"||
            Assessment(24,24,24,20,20,20,3,350,120,2,false)!="queue")
            throw new InvalidDataException("Live decoder result classification");
        var src=new Source("H265",3840,2160,8,24,0);
        var relaxed=new Policy(FpsPercent:80,MaxLagMs:400,MaxLost:2);
        var degraded=R(cpu,false,10) with {Input=24,Decode=24,Delivery=22,Preview=22,QueuePeak=300,Skipped=1,Seconds=10,Reason="queue"};
        if(!relaxed.Valid||new Policy().ScreeningSeconds(24)!=5||new Policy(Quick:false).ScreeningSeconds(24)!=10||new Policy().ScreeningSeconds(5)!=10||
            !Regrade([degraded],src,relaxed)[0].Passed||Regrade([degraded],src,new Policy())[0].Passed||
            Regrade([degraded with {Reason="readback"}],src,relaxed)[0].Passed||BestWorking([degraded],false)!=cpu)
            throw new InvalidDataException("Configurable calibration criteria / screening / provisional selection");
        if(!src.Matches(src with {Fps=24.1})||src.Matches(src with {Fps=30})||src.Matches(src with {Bits=10})||src.Matches(src with {Cap=12}))throw new InvalidDataException("Live decoder source identity");
        var historical=manual with {Results=manual.Results.Select(r=>r with {MeasurementRevision=5}).ToArray()};
        string newKey=new string('B',64);
        if(!historical.Valid||!ReadableReport(historical)||ReadableRows(historical).Length!=manual.Results.Length||
            !CanRestore(historical,newKey,0,inventory,historical.Source)||CanRestore(historical,newKey,12,inventory,historical.Source)||
            CanRestore(historical,newKey,0,inventory,historical.Source with {Fps=30})||CanRestore(historical,historical.Key,0,inventory,null)||
            CanRestore(historical,newKey,0,[],null)||Regrade(historical.Results,historical.Source,new Policy()).Any(r=>r.MeasurementRevision!=5))
            throw new InvalidDataException("Historical decoder measurements / explicit recovery");
        var jpeg=src with {Codec="MJPEG"};
        if(!jpeg.Valid||(jpeg with {Bits=10}).Valid||jpeg.Matches(src)||DefaultFor(jpeg)!=Default||!Configurations(extended,jpeg).SequenceEqual(new[]{Default})||(Default with {JpegParallel=2}).Valid)throw new InvalidDataException("Passive MJPEG decoder plan");
    }
}
[JsonSerializable(typeof(LiveVideoSetup.Store))]
[JsonSerializable(typeof(LiveVideoSetup.Policy))]
internal partial class LiveVideoSetupJson:JsonSerializerContext { }
