using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KeePassXCCardPrint.Services;

// A selection is an exact working configuration, not a vendor preference.
// No frames, endpoints, credentials or QR payloads enter the calibration store.
internal static class LiveVideoSetup
{
    internal sealed record Configuration(string Id,AvCodecThreadTuning.Plan? Cpu,string Readback)
    {
        internal bool Valid=>Id=="libavcodec"?Cpu is {Valid:true}&&Readback=="native":
            Cpu is null&&VideoHardwareRegistry.Find(Id) is {Implemented:true} entry&&entry.SupportsReadback(Readback);
    }
    internal sealed record Source(string Codec,int Width,int Height,int Bits,double Fps,int Cap)
    {
        internal bool Valid=>Codec is "H264" or "H265" or "Main10"&&Width>0&&Height>0&&Bits is 8 or 10&&double.IsFinite(Fps)&&Fps is >=1 and <=120&&Cap is >=0 and <=30;
        internal bool SameShape(Source other)=>Codec==other.Codec&&Width==other.Width&&Height==other.Height&&Bits==other.Bits&&Cap==other.Cap;
        internal bool Matches(Source other)=>SameShape(other)&&Math.Abs(Fps-other.Fps)<=Math.Max(.6,Math.Min(Fps,other.Fps)*.05);
    }
    internal sealed record Result(Configuration Config,bool Passed,double Input,double Decode,double Delivery,double Preview,double Qr,double Cpu,long Skipped,long QueuePeak,double Gap,string Reason,double Seconds=0,int Recoveries=0)
    {
        internal bool Valid=>Config is {Valid:true}&&new[]{Input,Decode,Delivery,Preview,Qr,Cpu,Gap}.All(x=>double.IsFinite(x)&&x>=0)&&Skipped>=0&&QueuePeak>=0&&double.IsFinite(Seconds)&&Seconds>=0&&Recoveries>=0;
    }
    internal sealed record Report(string Key,Source Source,Configuration Primary,Configuration? Reserve,Result[] Results,DateTimeOffset Date)
    {
        internal bool Valid=>Key is {Length:64}&&Source is {Valid:true}&&Primary is {Valid:true}&&
            (Reserve is null||Reserve.Valid&&Reserve!=Primary)&&Results is {Length:>0 and <=128}&&Results.All(x=>x is {Valid:true})&&
            Results.Any(r=>r.Config==Primary&&r.Passed)&&(Reserve is null||Results.Any(r=>r.Config==Reserve&&r.Passed));
    }
    internal sealed record Store(Report[] Reports);
    internal sealed record Snapshot(Source? Source,Configuration? Active,Configuration? Primary,Configuration? Reserve,Result[] Results,
        bool Running,int Completed,int Total,double Progress,string Stage,Configuration? Testing,string Error,Result? Before,bool OnReserve);
    internal static readonly AsyncLocal<Session?> Current=new();
    internal static Configuration Default=>new("libavcodec",AvCodecThreadTuning.Baseline(Environment.ProcessorCount),"native");
    // Enumerate every implemented live path, with only its own registered readbacks.
    internal static Configuration[] Configurations(VideoDecoderCandidate[] inventory)=>new[]{Default}
        .Concat(AvCodecThreadTuning.CalibrationPlans(Environment.ProcessorCount).Select(p=>new Configuration("libavcodec",p,"native")))
        .Concat(inventory.Where(c=>c.Hardware&&c.IsAvCodec).SelectMany(c=>c.Interface!.Readbacks().Select(mode=>new Configuration(c.Id,null,mode))))
        .Distinct().ToArray();
    internal static bool CanTest(Configuration c)=>c.Valid&&(c.Cpu is not null||VideoHardwareRegistry.Find(c.Id)?.CanTest(c.Readback)==true);
    private static readonly object FileGate=new();
    // Unapplied results survive camera stop/start, but never silently become a
    // saved pair. Bound the process-local cache and match the full source key.
    private sealed record Draft(string Key,Source Source,Result[] Results,Result? Before);
    private static readonly object DraftGate=new();
    private static readonly List<Draft> Drafts=[];
    private static Draft? FindDraft(string key,Source source)
    {lock(DraftGate)return Drafts.LastOrDefault(d=>d.Key==key&&d.Source.Matches(source));}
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
        lock(FileGate){if(File.Exists(PathName))File.Delete(PathName);}
        lock(DraftGate)Drafts.Clear();
        RemoveRetiredArtifacts();
    }
    private static string PathName=>Path.Combine(SettingsLocation.AppDataRoot,"video-live-setup.json");
    internal static string Key(string profile,int cap)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        "live-setup-v1\n"+profile+"\n"+cap+"\n"+VideoDecoderManager.HardwareFingerprint())));
    private static Report[] Read()
    {
        try
        {
            var f=new FileInfo(PathName);if(!f.Exists||f.Length>4_000_000)return [];
            using var stream=f.OpenRead();return (JsonSerializer.Deserialize(stream,LiveVideoSetupJson.Default.Store)?.Reports??[])
                .Where(r=>r is {Valid:true}).Take(128).ToArray();
        }
        catch{return [];}
    }
    internal static Report[] Saved(string key){lock(FileGate)return Read().Where(r=>r.Key==key).OrderByDescending(r=>r.Date).ToArray();}
    private static void Write(Report[] reports)
    {
        Directory.CreateDirectory(SettingsLocation.AppDataRoot);string tmp=PathName+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {JsonSerializer.Serialize(stream,new Store(reports.Take(128).ToArray()),LiveVideoSetupJson.Default.Store);stream.Flush(true);}
            File.Move(tmp,PathName,true);
        }
        finally{try{File.Delete(tmp);}catch{}}
    }
    internal static Report Save(string key,Source source,Result[] rows,Configuration primary,Configuration? reserve)
    {
        var r=new Report(key,source,primary,reserve,rows,DateTimeOffset.UtcNow);
        if(!r.Valid)throw new InvalidOperationException("Only verified distinct configurations may be assigned");
        lock(FileGate){Write(new[]{r}.Concat(Read().Where(x=>x.Key!=key||!x.Source.Matches(source))).ToArray());}
        ForgetDraft(key,source);return r;
    }
    internal static void Reset(string key,Source? source)
    {lock(FileGate)Write(Read().Where(r=>r.Key!=key||source is not null&&!r.Source.Matches(source)).ToArray());ForgetDraft(key,source);}
    internal static (Configuration? Primary,Configuration? Reserve) Recommend(IEnumerable<Result> results,VideoDecoderCandidate[] inventory)
    {
        // QR throughput is a guard against a configuration that makes preview smooth
        // by starving recognition. When no QR work is observed, do not invent a score.
        var passing=results.Where(r=>r.Passed).ToArray();if(passing.Length==0)return (null,null);
        double qr=passing.Max(r=>r.Qr);var eligible=passing.Where(r=>qr<.5||r.Qr>=qr*.85).ToArray();
        var primary=eligible.OrderBy(r=>r.Cpu).ThenBy(r=>r.Gap).ThenBy(r=>r.QueuePeak).ThenByDescending(r=>r.Preview).First();
        return (primary.Config,Backup(passing,primary.Config,inventory));
    }
    // An interrupted cycle is not a failed measurement of every completed path.
    // Only actual passing results may be proposed, and the user still commits the pair.
    internal static (Configuration? Primary,Configuration? Reserve) RecommendAvailable(IEnumerable<Result> results,VideoDecoderCandidate[] inventory)
        =>Recommend(results.Where(r=>r.Config.Valid&&CanTest(r.Config)&&inventory.Any(c=>c.Id==r.Config.Id)),inventory);
    internal static bool NeedsMeasurement(Result? r)=>r is null||r.Reason is "partial" or "interrupted" or "no-key"||
        r.Reason.StartsWith("previous-partial",StringComparison.Ordinal)||r.Reason.StartsWith("previous-interrupted",StringComparison.Ordinal)||r.Reason.StartsWith("previous-no-key",StringComparison.Ordinal);
    private static Configuration? Backup(IEnumerable<Result> results,Configuration primary,VideoDecoderCandidate[] inventory)
    {
        var passing=results.Where(r=>r.Passed).ToArray();if(passing.Length==0)return null;
        double qr=passing.Max(r=>r.Qr);int Device(Configuration c)=>inventory.FirstOrDefault(x=>x.Id==c.Id)?.Adapter??-1;
        // Prefer a separately proven physical path, then temporal stability, then CPU.
        return passing.Where(r=>r.Config!=primary&&(qr<.5||r.Qr>=qr*.85))
            .OrderBy(r=>Device(r.Config)==Device(primary)?1:0).ThenBy(r=>r.Gap).ThenBy(r=>r.QueuePeak).ThenBy(r=>r.Cpu).FirstOrDefault()?.Config;
    }
    private static string Assessment(double input,double nominal,double expected,double decode,double delivery,double preview,long lost,long peak,double gap,int recoveries,bool modeMismatch)
        =>modeMismatch?"readback":input<1||Math.Abs(input-nominal)>Math.Max(.6,nominal*.05)?"cadence":
            lost!=0||peak>250?"queue":recoveries>0?"recovery":decode<input*.95||delivery<expected*.95||preview<expected*.95?"slow":
            gap>Math.Max(250,4000/Math.Max(1,expected))?"gap":"";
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
        private int _recoveries,_transportRetries;
        private bool _warmupDone,_reconnecting;
        private long _healthAt=-1,_healthInput,_healthSkipped,_healthDecoded,_healthDelivery,_healthPeak;
        private int _bad,_rateChange;
        private bool _modeMismatch;
        private double _progress;
        private string _stage="",_error="";
        private Result? _before;
        internal Session(string profile,int cap,VideoPreviewTarget viewport)
        {
            RemoveRetiredArtifacts();_key=Key(profile,cap);_cap=cap;_viewport=viewport;_inventory=VideoDecoderManager.Candidates();
            _saved=Saved(_key);_desired=Default;_requested=Environment.TickCount64;
        }
        // The connection-check path uses the same decoder state machine, but
        // never imports or writes a calibration and never runs an optimization.
        internal Session()
        {
            _key="";_cap=0;_viewport=new VideoPreviewTarget();_inventory=[new("libavcodec","CPU / FFmpeg",0,-1,false)];
            _saved=[];_desired=Default;_requested=Environment.TickCount64;
        }
        internal string StoreKey=>_key;
        internal VideoDecoderCandidate? Candidate(Configuration c)=>_inventory.FirstOrDefault(x=>x.Id==c.Id);
        internal string Label(Configuration c)=>Candidate(c)?.Label??c.Id;
        internal bool Available(Configuration c)=>c.Valid&&Candidate(c) is not null;
        internal Snapshot ReadState()
        {
            lock(_gate)
            {
                var rows=SelectionRows();
                var proposed=(_applied?.Primary,_applied?.Reserve);
                if(!_running&&_draft)
                    proposed=_stage=="done"&&_confirmPair&&_confirmedPrimary is not null
                        ?(_confirmedPrimary,_confirmedBackup):RecommendAvailable(rows,_inventory);
                return new(_source,_active,proposed.Item1,proposed.Item2,rows,_running,_index,_total,_progress,_stage,_running?_desired:null,_error,_before,_onReserve);
            }
        }
        private void Request(Configuration c,long now)
        {
            _desired=c;_revision++;_requested=now;_opened=_trialOpened=0;_window=-1;_progress=0;_stage="key";
            _modeMismatch=_warmupDone=_reconnecting=false;_recoveries=0;_lastOutput=-1;_healthAt=-1;_bad=0;
        }
        private Result[] SelectionRows()=>_draft?_rows.ToArray():_applied?.Results??[];
        private void RestoreDraft()
        {
            if(_key.Length==0||_draft||_source is not {Valid:true} source||FindDraft(_key,source) is not { } draft)return;
            _rows.Clear();_rows.AddRange(draft.Results);_before=draft.Before;_draft=true;
            _confirmPair=false;_confirmedPrimary=_confirmedBackup=null;
        }
        private Configuration[] Plans()=>new[]{_active??_desired}.Concat(Configurations(_inventory)).Where(c=>Available(c)&&CanTest(c)).Distinct().Take(128).ToArray();
        internal bool Begin(Configuration? only=null,bool remaining=false)
        {
            lock(_gate)
            {
                if(_key.Length==0||_running||_source is not {Valid:true}||_active is null||only is not null&&remaining)return false;
                var existing=SelectionRows();var plans=Plans();
                if(only is not null)plans=plans.Where(c=>c==only).ToArray();
                else if(remaining)plans=plans.Where(c=>NeedsMeasurement(existing.FirstOrDefault(r=>r.Config==c))).ToArray();
                if(plans.Length==0)return false;
                // Preserve the pre-test restore target if the previous switch has not yet completed.
                _restore=_active==_desired?_active:_desired;
                _order=plans;_rows.Clear();
                if(only is not null||remaining)_rows.AddRange(existing);
                else{_before=null;ForgetDraft(_key,_source);}
                _draft=true;_confirmPair=only is null;_error="";_running=true;_confirmed=false;_confirming=_confirmedPrimary=_confirmedBackup=null;
                _index=0;_transportRetries=0;_total=_order.Length+(_confirmPair?2:0);
                Request(_order[0],Environment.TickCount64);return true;
            }
        }
        private Configuration RestoreTarget(bool interrupted)
        {
            var restore=_restore??_applied?.Primary??Default;
            // Do not leave an unassigned camera on a failed experimental path.
            // Saved pairs are never changed implicitly; this is session-local recovery.
            if(interrupted&&_applied is null&&_rows.Any(r=>r.Config==restore&&!r.Passed))
                return RecommendAvailable(_rows,_inventory).Primary??Default;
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
                _running=false;_error=reason;_confirming=null;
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
                if(_key.Length==0||_running||_source is not {Valid:true} source||!Available(primary)||!CanTest(primary)||reserve is not null&&(!Available(reserve)||!CanTest(reserve)))return false;
                var rows=SelectionRows();
                if(!rows.Any(r=>r.Config==primary&&r.Passed)||reserve is not null&&(reserve==primary||!rows.Any(r=>r.Config==reserve&&r.Passed)))return false;
                _applied=Save(_key,source,rows,primary,reserve);_saved=Saved(_key);_onReserve=false;_error="";_rows.Clear();_draft=false;
                Request(primary,Environment.TickCount64);return true;
            }
        }
        internal void ResetSelection()
        {
            lock(_gate)
            {
                if(_key.Length==0||_running)return;Reset(_key,_source);_saved=Saved(_key);_applied=null;_rows.Clear();_draft=false;_before=null;_onReserve=false;_error="";
                Request(Default,Environment.TickCount64);
            }
        }
        // Called on a complete random-access AU, before the old decoder is released.
        internal (Configuration Config,long Revision) AtKey(string codec,(int Width,int Height,int Bits) shape)
        {
            lock(_gate)
            {
                if(shape.Width>0&&shape.Height>0&&shape.Bits is 8 or 10)
                {
                    var next=new Source(codec,shape.Width,shape.Height,shape.Bits,0,_cap);
                    if(_source is null||!_source.SameShape(next))
                    {
                        bool changed=_source is not null;
                        if(_running)Cancel("source-changed");
                        _source=next;_sourceAt=-1;_rateChange=0;_applied=null;_rows.Clear();_draft=false;_before=null;_onReserve=false;
                        // Start a uniquely matching saved primary immediately; its rate
                        // is checked against the arriving stream before optimization.
                        var matching=_saved.Where(r=>r.Source.SameShape(next)&&Available(r.Primary)&&(r.Reserve is null||Available(r.Reserve))).ToArray();
                        if(matching.Length==1){_applied=matching[0];Request(_applied.Primary,Environment.TickCount64);}
                        else if(changed)Request(Default,Environment.TickCount64);
                    }
                }
                return (_desired,_revision);
            }
        }
        internal void Opened(Configuration c)
        {
            lock(_gate)
            {
                _active=c;_opened=Environment.TickCount64;
                if(_running&&c==_desired)
                {
                    if(_trialOpened==0)
                    {
                        _trialOpened=_opened;_stage="warmup";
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
        internal void Decoded(int count){lock(_gate)_decoded+=Math.Max(0,count);}
        internal void Delivered()
        {
            lock(_gate)
            {
                _delivered++;long now=Environment.TickCount64;
                if(_running&&_active==_desired&&_window>=0&&_lastOutput>=0)_gap=Math.Max(_gap,now-_lastOutput);
                if(!_running||_active==_desired)_lastOutput=now;
            }
        }
        private static double ProcessCpu(){using var p=Process.GetCurrentProcess();return p.TotalProcessorTime.TotalSeconds;}
        private void Record(Result row)
        {
            // A failed confirmation/retry without any sample must not erase an
            // earlier measured rate. Mark it as previous evidence, not a pass.
            var previous=_rows.FirstOrDefault(r=>r.Config==row.Config);
            if(!row.Passed&&row.Seconds==0&&previous is {Seconds:>0})
                row=previous with {Passed=false,Reason="previous-"+row.Reason};
            _rows.RemoveAll(r=>r.Config==row.Config);_rows.Add(row);
            if(_draft&&_source is {Valid:true} source)
                RememberDraft(new(_key,source,_rows.ToArray(),_before));
        }
        private void StartWindow(long now,long ingress,long skipped,long age)
        {
            _window=now;_startInput=ingress;_startSkipped=skipped;_startDecoded=_decoded;_startDelivery=_delivered;
            _startPreview=_viewport.Displayed;_startQr=_viewport.Scanned;_cpuStart=ProcessCpu();_peak=age;_gap=0;_lastOutput=-1;
        }
        private Result Measure(long now,string? failure=null)
        {
            if(_window<0||now<=_window)
                return new(_desired,false,0,0,0,0,0,0,0,0,0,failure??"no-output",0,_recoveries);
            double seconds=(now-_window)/1000d;
            double input=Math.Max(0,_lastIngress-_startInput)/seconds,decode=(_decoded-_startDecoded)/seconds,delivery=(_delivered-_startDelivery)/seconds;
            double preview=(_viewport.Displayed-_startPreview)/seconds,qr=(_viewport.Scanned-_startQr)/seconds;
            double cpu=Math.Clamp((ProcessCpu()-_cpuStart)/seconds/Math.Max(1,Environment.ProcessorCount)*100,0,100);
            long lost=Math.Max(0,_lastSkipped-_startSkipped);double expected=_cap>0?Math.Min(input,_cap):input;
            double gap=_lastOutput>=0?Math.Max(_gap,now-_lastOutput):_gap;
            string reason=failure??Assessment(input,_source?.Fps??0,expected,decode,delivery,preview,lost,_peak,gap,_recoveries,_modeMismatch);
            return new(_desired,reason.Length==0,input,decode,delivery,preview,qr,cpu,lost,_peak,gap,reason,seconds,_recoveries);
        }
        private void Next(Result row,long now)
        {
            if(_index==0&&!_confirmed&&_before is null)_before=row;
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
            _total=_index;
            _running=false;_confirming=null;Request(RestoreTarget(true),now);_sourceAt=-1;_stage="done";_progress=1;
            if(RecommendAvailable(_rows,_inventory).Primary is null)_error="no-pass";
        }
        internal bool Failed(Configuration config,string reason)
        {
            lock(_gate)
            {
                long now=Environment.TickCount64;
                if(_running&&_desired==config){Next(Measure(now,reason),now);return true;}
                if(_running||config!=_desired)return true;
                if(_applied is { } selected&&config==selected.Primary&&!_onReserve&&selected.Reserve is { } backup&&Available(backup))
                {_onReserve=true;Request(backup,now);_error="reserve";return true;}
                _error=reason;return false;
            }
        }
        private void DiscoverRate(long ingress,long now)
        {
            if(_source is null)return;
            if(_sourceAt<0||ingress<_sourceIngress){_sourceAt=now;_sourceIngress=ingress;return;}
            if(now-_sourceAt<3000)return;
            double fps=(ingress-_sourceIngress)*1000d/(now-_sourceAt);_sourceAt=now;_sourceIngress=ingress;
            if(fps is <1 or >120)return;
            // Round near integer broadcast rates; allow the normal 29.97/30 tolerance.
            double nominal=Math.Round(fps,1);
            if(_source.Fps<=0)
            {
                _source=_source with {Fps=nominal};RestoreDraft();
                var previous=_applied;
                _applied=_saved.FirstOrDefault(r=>r.Source.Matches(_source)&&Available(r.Primary)&&(r.Reserve is null||Available(r.Reserve)));
                if(_applied is not null)
                {
                    // Do not return from a reserve that was selected during bootstrap.
                    if(previous!=_applied){_onReserve=false;Request(_applied.Primary,now);}
                }
                else if(previous is not null){_onReserve=false;Request(Default,now);}

            }
            else if(Math.Abs(fps-_source.Fps)>Math.Max(.6,_source.Fps*.05))
            {
                if(++_rateChange>=3)
                {
                    if(_running)Cancel("source-changed");
                    _source=_source with {Fps=nominal};_rateChange=0;_rows.Clear();_draft=false;_before=null;_onReserve=false;RestoreDraft();
                    _applied=_saved.FirstOrDefault(r=>r.Source.Matches(_source)&&Available(r.Primary)&&(r.Reserve is null||Available(r.Reserve)));
                    Request(_applied?.Primary??Default,now);
                }
            }
            else _rateChange=0;
        }
        internal void Observe(long ingress,long skipped,long age,string actualMode)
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
                bool quiet=age<=100&&(_lastIngress<0||skipped==_lastSkipped)&&_active==_desired;
                if(ingress!=_lastIngress)_lastIngressAt=now;
                _lastIngress=ingress;_lastSkipped=skipped;_lastObservation=now;
                if(!_running)
                {
                    // Do not reinterpret an overloaded test or a pending restore as
                    // a new nominal camera rate and erase its completed results.
                    if(_source?.Fps<=0||quiet)DiscoverRate(ingress,now);
                    else{_sourceAt=-1;_rateChange=0;}
                }
                if(_running)
                {
                    if(_trialOpened==0||_reconnecting||_source is not {Valid:true})return;
                    // Start accounting as soon as possible; retain this early window
                    // if recovery happens during warm-up. A clean warm-up is discarded.
                    if(_window<0)StartWindow(now,ingress,skipped,age);
                    _peak=Math.Max(_peak,age);
                    if(_active==_desired&&actualMode.Length>0)_modeMismatch|=actualMode!=_desired.Readback;
                    if(!_warmupDone&&now-_trialOpened<2000){_stage="warmup";_progress=Math.Clamp((now-_trialOpened)/2000d*.15,0,.15);return;}
                    if(!_warmupDone){_warmupDone=true;if(_recoveries==0)StartWindow(now,ingress,skipped,age);}
                    double seconds=(now-_window)/1000d;_stage=_active==_desired?(_confirmed?"confirm":"measure"):"recovery";
                    _progress=.15+.85*Math.Clamp(seconds/10,0,1);
                    if(seconds>=10)Next(Measure(now),now);
                    return;
                }
                if(_active is not { } c||c!=_desired||_opened==0||_source is not {Valid:true} source)return;
                // Only a confirmed pair can switch at runtime; no return loop, no
                // synthetic scores, no switching simply because a socket reconnected.
                if(_applied?.Primary!=c||_onReserve||_applied.Reserve is null)return;
                if(_healthAt<0){_healthAt=now;_healthInput=ingress;_healthSkipped=skipped;_healthDecoded=_decoded;_healthDelivery=_delivered;_healthPeak=age;return;}
                _healthPeak=Math.Max(_healthPeak,age);if(now-_healthAt<5000)return;
                double elapsed=(now-_healthAt)/1000d,rate=(ingress-_healthInput)/elapsed;
                bool overloaded=Math.Abs(rate-source.Fps)<=Math.Max(.6,source.Fps*.05)&&_healthPeak>=250&&skipped>_healthSkipped&&
                    ((_decoded-_healthDecoded)/elapsed<rate*.95||(_delivered-_healthDelivery)/elapsed<(_cap>0?Math.Min(rate,_cap):rate)*.95);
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
                    if(config==_desired)return false;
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
                if(_running)
                {
                    if(reconnect&&_transportRetries++==0)
                    {
                        long now=Environment.TickCount64;
                        if(_window>=0&&now>_window)Record(Measure(now,"partial"));
                        Request(_desired,now);_reconnecting=true;_stage="reconnect";
                    }
                    else Cancel("interrupted");
                }
                _lastIngress=-1;_lastIngressAt=-1;_sourceAt=-1;_healthAt=-1;_bad=0;_active=null;_opened=0;
            }
        }
    }
    internal static void Verify()
    {
        AdaptiveVideoDecoder.VerifyConfiguredKeys();AvCodecThreadTuning.Verify();VideoHardwareRegistry.Verify();
        if(VideoDecoderManager.ValidId("auto")||VideoDecoderManager.ValidId("hardware")||VideoDecoderManager.ValidId("libde265"))throw new InvalidDataException("Retired decoder ID accepted");
        var cpu=Default;var other=cpu with {Cpu=new AvCodecThreadTuning.Plan(1,2,1)};var gpu=new Configuration("ffmpeg-d3d11va-0-1234",null,"staging");
        if(!gpu.Valid||!(gpu with {Readback="ffmpeg"}).Valid||(gpu with {Readback="native"}).Valid||
            (gpu with {Id="ffmpeg-qsv-0-test"}).Valid||(gpu with {Cpu=cpu.Cpu}).Valid||
            Configurations([new VideoDecoderCandidate("ffmpeg-qsv-0-test","Unimplemented",0,0,true)]).Any(c=>c.Id!="libavcodec"))
            throw new InvalidDataException("Registered configuration validation");
        Result R(Configuration c,bool pass,double cpuLoad,double qr=10)=>new(c,pass,24,24,24,24,qr,cpuLoad,0,0,45,pass?"":"slow");
        var inventory=new[]{new VideoDecoderCandidate(cpu.Id,"CPU",0,-1,false),new VideoDecoderCandidate(gpu.Id,"GPU",0,0,true)};
        var best=Recommend(new[]{R(cpu,true,20),R(gpu,true,10),R(other,false,1)},inventory);
        if(best.Primary!=gpu||best.Reserve!=cpu||Recommend(new[]{R(cpu,true,20)},inventory).Reserve is not null||
            Recommend(new[]{R(cpu,true,20),R(gpu,true,10,1)},inventory).Primary!=cpu||Recommend(new[]{R(cpu,false,1)},inventory).Primary is not null)
            throw new InvalidDataException("Live decoder pair policy");
        // Completed CPU results must remain selectable after a partial GPU run.
        var partial=R(gpu,false,14) with {Reason="partial",Preview=2,Seconds=4};
        var draft=RecommendAvailable(new[]{R(cpu,true,42),R(other,true,45),partial},inventory);
        if(draft.Primary!=cpu||draft.Reserve!=other||!NeedsMeasurement(partial)||!NeedsMeasurement(null)||
            NeedsMeasurement(R(gpu,false,14))||NeedsMeasurement(R(cpu,true,42)))
            throw new InvalidDataException("Partial live decoder result policy");
        var configs=Configurations(inventory);
        if(!configs.Contains(gpu)||!configs.Contains(gpu with {Readback="ffmpeg"})||!configs.Contains(cpu)||configs.Distinct().Count()!=configs.Length)
            throw new InvalidDataException("Live decoder inventory coverage");
        if(Assessment(24,24,24,24,24,24,0,0,60,0,false)!=""||
            Assessment(24,24,24,14,14,14,0,0,120,0,false)!="slow"||
            Assessment(24,24,24,20,20,20,0,0,120,1,false)!="recovery"||
            Assessment(24,24,24,20,20,20,3,350,120,2,false)!="queue")
            throw new InvalidDataException("Live decoder result classification");
        var src=new Source("H265",3840,2160,8,24,0);
        if(!src.Matches(src with {Fps=24.1})||src.Matches(src with {Fps=30})||src.Matches(src with {Bits=10})||src.Matches(src with {Cap=12}))throw new InvalidDataException("Live decoder source identity");
    }
}
[JsonSerializable(typeof(LiveVideoSetup.Store))]
internal partial class LiveVideoSetupJson:JsonSerializerContext { }
