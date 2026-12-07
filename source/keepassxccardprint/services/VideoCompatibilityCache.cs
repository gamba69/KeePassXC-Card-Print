using System.Text.Json;
using System.Text.Json.Serialization;

namespace KeePassXCCardPrint.Services;

// Compatibility evidence is not a benchmark and cannot select a decoder.
// Device-local, bounded, no camera URLs, credentials, pictures or QR data.
internal static class VideoCompatibilityCache
{
    // Bump when interface semantics, required driver exports or probe policy change.
    private const string Revision="compat-v6";
    private const int Limit=512;
    private static readonly TimeSpan Lifetime=TimeSpan.FromDays(7),RetryLifetime=TimeSpan.FromMinutes(5);
    private static readonly object Gate=new();
    private static string FileName=>Path.Combine(SettingsLocation.AppDataRoot,"video-compatibility.json");
    internal sealed record Entry(string Hardware,string Profile,LiveVideoSetup.Source? Source,LiveVideoSetup.Configuration? Config,string State,string Reason,DateTimeOffset At);
    internal sealed record Store(Entry[] Entries);
    private static bool Fresh(Entry e,DateTimeOffset now)=>e.At<=now&&now-e.At<=((e.State is "retry" or "cuda-unknown")?RetryLifetime:Lifetime);
    private static bool Valid(Entry? e)=>e is not null&&e.Hardware is {Length:>0 and <=128}&&e.Profile is {Length:0 or 64}&&e.Reason is {Length:<=1024}&&
        (e.Profile.Length==0?e.Source is null&&e.Config is null&&(e.State is "cuda-ok" or "cuda-blocked" or "cuda-unknown"):
            e.Source is {Valid:true}&&e.Config is {Valid:true}&&(e.State is "ready" or "retry"));
    private static bool Same(Entry a,Entry b)=>a.Hardware==b.Hardware&&a.Profile==b.Profile&&a.Config==b.Config&&
        (a.Source is null?b.Source is null:b.Source is not null&&a.Source.Matches(b.Source));
    private static Entry[] Read()
    {
        try
        {
            var f=new FileInfo(FileName);if(!f.Exists||f.Length>1_000_000)return [];
            using var stream=f.OpenRead();var now=DateTimeOffset.UtcNow;
            return (JsonSerializer.Deserialize(stream,VideoCompatibilityJson.Default.Store)?.Entries??[])
                .Where(e=>Valid(e)&&Fresh(e,now)).OrderByDescending(e=>e.At).Take(Limit).ToArray();
        }
        catch{return [];}
    }
    private static void Write(IEnumerable<Entry> entries)
    {
        // Compatibility is optional. Storage errors must not stop camera capture.
        string tmp=FileName+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            Directory.CreateDirectory(SettingsLocation.AppDataRoot);
            using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {JsonSerializer.Serialize(stream,new Store(entries.OrderByDescending(e=>e.At).Take(Limit).ToArray()),VideoCompatibilityJson.Default.Store);stream.Flush(true);}
            File.Move(tmp,FileName,true);
        }
        catch(IOException){}catch(UnauthorizedAccessException){}
        finally{try{File.Delete(tmp);}catch{}}
    }
    internal static void ResetAll(){lock(Gate){try{File.Delete(FileName);}catch(IOException){}catch(UnauthorizedAccessException){}}}
    internal static void ResetProfile(string key,LiveVideoSetup.Source? source)
    {lock(Gate)Write(Read().Where(e=>e.Profile!=key||source is not null&&e.Source is not null&&!e.Source.Matches(source)));}
    internal static Batch Open(string key,LiveVideoSetup.Source source)
    {
        string hardware=Revision+"/"+VideoDecoderManager.HardwareFingerprint();
        lock(Gate)return new(hardware,key,source,Read().Where(e=>e.Hardware==hardware).ToArray());
    }
    internal static bool IsPreflight(string reason)=>reason.StartsWith("compat-cache / ",StringComparison.Ordinal)||
        reason.StartsWith("compat-preflight / ",StringComparison.Ordinal)||reason.StartsWith("compat-probe / ",StringComparison.Ordinal);
    private static bool IsCuda(LiveVideoSetup.Configuration c)=>VideoHardwareRegistry.Find(c.Id)?.DeviceType=="cuda";
    internal enum ProbeDecision { Waiting,Ready,NoPictures,ReadbackMismatch }
    internal static ProbeDecision PictureProbe(long elapsed,bool output,bool mismatch,bool freshInput)
    {
        if(output&&mismatch)return ProbeDecision.ReadbackMismatch;
        if(output&&elapsed>=2000)return ProbeDecision.Ready;
        // Never blame a decoder for absence of ingress. The existing transport /
        // keyframe deadlines still handle silence, reconnect and slow keyframes.
        return !output&&freshInput&&elapsed>=6000?ProbeDecision.NoPictures:ProbeDecision.Waiting;
    }
    internal sealed class Batch(string hardware,string profile,LiveVideoSetup.Source source,Entry[] initial)
    {
        private readonly List<Entry> _entries=[..initial];
        private readonly List<Entry> _pending=[];
        private void Put(Entry entry)
        {
            _entries.RemoveAll(e=>Same(e,entry));_entries.Add(entry);
            _pending.RemoveAll(e=>Same(e,entry));_pending.Add(entry);
        }
        internal int Priority(LiveVideoSetup.Configuration c)
        {
            var e=_entries.LastOrDefault(e=>e.Profile==profile&&e.Config==c&&e.Source is not null&&e.Source.Matches(source)&&Fresh(e,DateTimeOffset.UtcNow));
            return e?.State switch{"ready"=>0,"retry"=>2,_=>1};
        }
        internal Dictionary<LiveVideoSetup.Configuration,string> Preflight(LiveVideoSetup.Configuration[] plans,bool force)
        {
            var blocked=new Dictionary<LiveVideoSetup.Configuration,string>();
            if(plans.Any(IsCuda))
            {
                var now=DateTimeOffset.UtcNow;
                var cached=force?null:_entries.LastOrDefault(e=>e.Profile.Length==0&&e.State!="cuda-unknown"&&Fresh(e,now));
                string? issue=cached?.State=="cuda-blocked"?cached.Reason:null;
                if(cached is null)
                {
                    Put(new(hardware,"",null,null,"cuda-unknown","",now));
                    try
                    {
                        var probe=CudaDriverInspection.Read();issue=probe.Incompatibility;
                        // Only a confirmed missing export is a durable exclusion.
                        // Failed DLL loading can be temporary: do not cache as blocked.
                        if(issue is not null||probe.Report.Contains("required async allocation exports present",StringComparison.Ordinal))
                            Put(new(hardware,"",null,null,issue is null?"cuda-ok":"cuda-blocked",issue??"",now));
                    }
                    catch(Exception e) when(e is IOException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or UnauthorizedAccessException){}
                }
                if(issue is not null)
                    foreach(var c in plans.Where(IsCuda))blocked[c]=(cached is null?"compat-preflight / ":"compat-cache / ")+"CUDA driver incompatible / "+issue;
            }
            // Check registration once per decoder interface for this codec. Never
            // turn a runtime access/lease error into a permanent incompatibility.
            if(source.Codec=="MJPEG"&&!NetworkFfmpegManager.IsReady)
            {
                foreach(var c in plans.Where(c=>c.Id!="skia-jpeg"&&!blocked.ContainsKey(c)))blocked[c]="compat-preflight / FFmpeg runtime unavailable";
                return blocked;
            }
            try
            {
                using var runtime=FfmpegRuntime.OpenInstalled();
                string codec=source.Codec switch{"H264"=>"h264","MJPEG"=>"mjpeg",_=>"hevc"};
                var issues=new Dictionary<string,string?>();
                foreach(var c in plans.Where(c=>c.Id!="skia-jpeg"&&!blocked.ContainsKey(c)))
                {
                    var entry=VideoHardwareRegistry.Find(c.Id);string id=entry?.Key??"cpu";
                    if(!issues.TryGetValue(id,out var issue))issues[id]=issue=runtime.CompatibilityIssue(codec,entry);
                    if(issue is not null)blocked[c]="compat-preflight / "+issue;
                }
            }
            catch(Exception e) when(e is NetworkCameraException or IOException or InvalidDataException or EntryPointNotFoundException or DllNotFoundException or BadImageFormatException or UnauthorizedAccessException){}
            return blocked;
        }
        internal void Remember(LiveVideoSetup.Result row)
        {
            // Transport interruption, cancellation and keyframe starvation are not
            // decoder compatibility results. Temporary failures only affect order.
            if(LiveVideoSetup.NeedsMeasurement(row)||row.Reason=="cadence")return;
            string state=row.Working?"ready":"retry";
            Put(new(hardware,profile,source,row.Config,state,"",DateTimeOffset.UtcNow));
        }
        internal void Flush()
        {
            if(_pending.Count==0)return;
            lock(Gate)
            {
                var latest=Read().ToList();
                foreach(var e in _pending){latest.RemoveAll(old=>Same(old,e));latest.Add(e);}
                Write(latest);_pending.Clear();
            }
        }
    }
    internal static void Verify()
    {
        if(PictureProbe(1999,true,false,true)!=ProbeDecision.Waiting||PictureProbe(2000,true,false,true)!=ProbeDecision.Ready||
            PictureProbe(1000,true,true,true)!=ProbeDecision.ReadbackMismatch||PictureProbe(6000,false,false,true)!=ProbeDecision.NoPictures||
            PictureProbe(9000,false,false,false)!=ProbeDecision.Waiting)
            throw new InvalidDataException("Live decoder compatibility picture gate");
        var now=DateTimeOffset.UtcNow;var src=new LiveVideoSetup.Source("H265",1920,1080,8,24,0);var cpu=LiveVideoSetup.Default;
        var ready=new Entry("compat-v1/test",new string('A',64),src,cpu,"ready","",now);
        if(!Valid(ready)||!Fresh(ready,now)||Fresh(ready with {At=now.AddDays(-8)},now)||
            Fresh(ready with {State="retry",At=now.AddMinutes(-6)},now)||Same(ready,ready with {Source=src with {Bits=10}})||
            Same(ready,ready with {Hardware="other"})||!Same(ready,ready with {State="retry"}))
            throw new InvalidDataException("Live decoder compatibility cache identity/expiry");
        var batch=new Batch(ready.Hardware,ready.Profile,src,[ready]);
        var different=cpu with {Cpu=new AvCodecThreadTuning.Plan(1,cpu.Cpu!.Value.Mode==1?2:1,1)};
        if(batch.Priority(cpu)!=0||batch.Priority(different)!=1)
            throw new InvalidDataException("Live decoder compatibility cache ordering");
        if(!IsPreflight("compat-cache / CUDA driver incompatible")||!IsPreflight("compat-probe / no pictures")||IsPreflight("slow"))
            throw new InvalidDataException("Live decoder compatibility diagnostic classification");
    }
}
[JsonSerializable(typeof(VideoCompatibilityCache.Store))]
internal partial class VideoCompatibilityJson:JsonSerializerContext { }
