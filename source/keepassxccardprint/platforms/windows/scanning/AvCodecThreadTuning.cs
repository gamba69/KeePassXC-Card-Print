using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KeePassXCCardPrint.Services;

// Calibration is explicitly requested. A session owns the switch transaction;
// the transport owner consumes requests only at its next random-access AU.
internal static class AvCodecThreadTuning
{
    internal readonly record struct Plan(int Workers,int Mode,int ColorWorkers)
    {
        internal bool Valid=>Workers is >=1 and <=8&&Mode is >=1 and <=3&&ColorWorkers is >=1 and <=3;
        public override string ToString()=>$"{(Mode==1?"Frame":Mode==2?"Slice":"Frame + Slice")} · {Workers} / {ColorWorkers}";
    }
    internal readonly record struct Sample(int Width,int Height,int Format,double InputFps,double MediaFps,
        double DecodedFps,double DeliveredFps,double PreviewFps,double MatchRatio,double P95,int Pressure,double Cpu=-1,double QrFps=0)
    {
        // Source identity is independent of whether this machine keeps up.
        internal bool SourceKnown=>Width>0&&Height>0&&Format>=0&&double.IsFinite(MediaFps)&&MediaFps is >=5 and <=120;
        internal bool Comparable=>SourceKnown&&InputFps>=5&&InputFps/MediaFps is >=.95 and <=1.05;
        internal bool DecoderHealthy=>Comparable&&DecodedFps>=InputFps*.97&&MatchRatio>=.95&&Pressure==0;
        internal bool Healthy=>DecoderHealthy&&DeliveredFps>=InputFps*.95&&PreviewFps>=InputFps*.95;
        internal bool SameSource(Sample other)=>Width==other.Width&&Height==other.Height&&Format==other.Format&&
            Math.Abs(MediaFps-other.MediaFps)<=Math.Max(.35,Math.Min(MediaFps,other.MediaFps)*.03);
    }
    internal sealed record Trial(Plan Plan,Sample? Sample,bool Passed,string? Reason=null,DateTimeOffset? Date=null)
    {
        // A failed execution is not a measured rejection. A failed confirmation
        // may retain its earlier sample for reference, but has no current rating.
        internal bool HasAssessment=>Sample.HasValue&&Reason is not ("key" or "timeout" or "interrupted" or "decoder failure");
    }
    internal sealed record Entry(string Key,string Codec,Sample Source,Plan? Selected,Trial[] Trials,DateTimeOffset Date,bool Suppress,bool? SelectedValidated=null);
    internal sealed record Store(Entry[] Entries);
    internal sealed record Status(string Codec,Sample? Source,Plan Active,Plan? Saved,bool Running,bool Complete,bool Confirming,
        Plan? Recommended,Trial[] Trials,Plan? Testing,int Total,bool Suppressed,bool Optimized,string Error,
        bool Pending=false,bool Reserve=false,string Reason="",Plan[]? Plans=null,int Percent=0,int Tested=0,bool Manual=false);
    private static readonly object FileGate=new();
    private static string PathName=>Path.Combine(SettingsLocation.AppDataRoot,"video-decoder-calibration.json");
    internal static readonly AsyncLocal<Session?> Current=new();
    internal static Plan Baseline(int logical)=>new(Math.Clamp(logical-2,1,8),3,Math.Clamp(logical/4,1,3));
    internal static Plan[] CalibrationPlans(int logical)=>Candidates(logical);
    private static Plan[] Candidates(int logical)
    {
        var b=Baseline(logical);int fewer=Math.Max(1,b.Workers*2/3);
        return new[]{b,b with {Mode=2},b with {Workers=fewer},b with {Workers=fewer,Mode=1},b with {Workers=fewer,Mode=2},
            b with {Workers=fewer,Mode=2,ColorWorkers=Math.Max(1,b.ColorWorkers-1)}}.Distinct().ToArray();
    }
    private static string Fingerprint(string profile)
    {
        string cpu=Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER")??"";
        if(OperatingSystem.IsWindows())try{cpu+="|"+(Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0","ProcessorNameString",null) as string??"");}catch{}
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profile+"|"+cpu+"|"+Environment.ProcessorCount+"|"+System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture+"|"+NetworkFfmpegManager.Version)));
    }
    private static Entry[] Read()
    {
        try
        {
            var f=new FileInfo(PathName);if(!f.Exists||f.Length>2_000_000)return [];
            using var stream=f.OpenRead();
            return (JsonSerializer.Deserialize(stream,AvCodecTuningJson.Default.Store)?.Entries??[])
                .Where(x=>x is not null&&x.Key?.Length==64&&(x.Codec is "H264" or "H265")&&x.Source.SourceKnown&&
                    (x.Selected is null||x.Selected.Value.Valid)&&x.Trials is not null&&x.Trials.Length<=12&&x.Trials.All(t=>t is not null&&t.Plan.Valid)).Take(256).ToArray();
        }
        catch{return [];}
    }
    private static bool Matches(Entry e,string key,string codec,Sample source)=>e.Key==key&&e.Codec==codec&&e.Source.SameSource(source);
    private static Entry? Lookup(string key,string codec,Sample source)
    {lock(FileGate)return Read().Where(e=>Matches(e,key,codec,source))
        .OrderByDescending(e=>e.Selected.HasValue).ThenByDescending(e=>e.Date).FirstOrDefault();}
    // Offline management uses the identical profile/CPU/runtime fingerprint.
    // Neither an address nor a camera frame is exposed in the saved entries.
    internal static Entry[] SavedFor(string profile)
    {
        string key=Fingerprint(profile);
        lock(FileGate)return Read().Where(e=>e.Key==key).OrderByDescending(e=>e.Date).ToArray();
    }
    internal static bool MatchesBenchmark(string codec,Sample source,string requested,int width,int height,int fps)
    {
        // Pinned AVPixelFormat values: YUV420P=0, YUV420P10LE=62.
        int format=requested=="Main10"?62:0;
        return codec==(requested=="H264"?"H264":"H265")&&source.Format==format&&source.Width==width&&source.Height==height&&
            Math.Abs(source.MediaFps-fps)<=Math.Max(.35,fps*.03);
    }
    private static void Persist(string key,string codec,Sample source,Entry? entry)
    {
        lock(FileGate)
        {
            var list=Read().Where(e=>!Matches(e,key,codec,source)).ToList();if(entry is not null)list.Insert(0,entry);
            Directory.CreateDirectory(SettingsLocation.AppDataRoot);
            string tmp=PathName+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {JsonSerializer.Serialize(stream,new Store(list.Take(256).ToArray()),AvCodecTuningJson.Default.Store);stream.Flush(true);}
                File.Move(tmp,PathName,true);
            }
            finally{try{File.Delete(tmp);}catch{}}
        }
    }
    internal static Trial[] Ranked(IEnumerable<Trial> trials)=>trials.OrderBy(t=>t.Passed&&t.HasAssessment?0:1)
        .ThenBy(t=>t.HasAssessment?0:1).ThenBy(t=>t.Passed?0:-(t.Sample?.PreviewFps??0))
        .ThenBy(t=>t.Sample?.P95??double.MaxValue).ThenBy(t=>t.Sample is {Cpu:>=0} m?m.Cpu:double.MaxValue)
        .ThenBy(t=>t.Plan.Workers+t.Plan.ColorWorkers).ThenBy(t=>t.Plan.Mode).ThenBy(t=>t.Plan.Workers).ToArray();
    private static Trial? Best(IEnumerable<Trial> trials)=>Ranked(trials).FirstOrDefault(t=>t.Passed&&t.HasAssessment);
    internal sealed class Session
    {
        private readonly object _gate=new();
        private readonly string _key;
        private readonly bool _test;
        private readonly Func<long> _now;
        private readonly Func<string,Sample,Entry?> _lookup;
        private const int BadWindowsRequired=3,StableWindowsRequired=3,SourceWindowsRequired=3;
        private const long ReserveCooldownMs=30_000;
        private readonly Plan _baseline=Baseline(Environment.ProcessorCount);
        private readonly Plan[] _candidates=Candidates(Environment.ProcessorCount);
        private string _codec="",_error="";
        private Plan _active,_desired,_previous;
        private long _revision,_openedRevision,_stageAt;
        private bool _opened,_planned,_recovered,_running,_complete,_confirming,_prompted;
        private int _index,_badWindows,_stableWindows,_sourceWindows,_stageReopens;
        private bool _hasAttempt;
        private Plan[] _order=[];
        private bool _single;
        private readonly HashSet<Plan> _confirmed=[];
        private readonly List<Entry> _pendingReports=[];
        private long _reserveAt;
        private bool _retryUsed;
        private string _reason="discovery";
        private Sample? _source,_reference,_candidateSource;
        private Entry? _saved;
        private Plan? _recommended;
        private readonly List<Trial> _trials=[];
        internal Session(string profile):this(profile,false){}
        internal Session(string profile,bool test,Func<long>? now=null,Func<string,Sample,Entry?>? lookup=null)
        {
            _test=test;_key=test?"test":Fingerprint(profile);_active=_desired=_previous=_baseline;
            _now=now??(()=>Environment.TickCount64);
            _lookup=lookup??((codec,source)=>_test?null:Lookup(_key,codec,source));
        }
        internal static Session ForSaved(string profile,Entry entry)
        {
            var session=new Session(profile);
            if(entry.Key!=session._key)throw new InvalidOperationException("Calibration profile changed");
            session._codec=entry.Codec;session._source=entry.Source;session._saved=entry;
            session._active=session._desired=session._previous=entry.Selected??session._baseline;
            return session;
        }
        private bool Pending=>_opened&&_openedRevision!=_revision;
        private bool Optimized=>_opened&&!_running&&!_recovered&&!Pending&&_saved?.Selected==_active&&_source is not null;
        private bool Manual=>Optimized&&!(_saved?.SelectedValidated??(_saved?.Trials.Any(t=>t.Plan==_active&&t.Passed)==true));
        private Plan[] OrderedPlans()=>Ranked(ReportRows()).Select(t=>t.Plan).Where(p=>_candidates.Contains(p)).Concat(_candidates).Distinct().ToArray();
        private Plan[] DisplayPlans()=>_running?Ranked(ReportRows()).Select(t=>t.Plan).Where(p=>p!=_desired&&(!_order.Contains(p)||Array.IndexOf(_order,p)<_index))
            .Concat(_confirming?new[]{_desired}:_order.Skip(_index)).Concat(_candidates).Distinct().ToArray():OrderedPlans();
        // Keep disk I/O on the dialog thread; the transport owner only queues immutable numeric reports.
        private void QueueReport()
        {
            if(_source is not { } source)return;
            bool? validated=_saved?.Selected is { } selected?_saved.SelectedValidated??_saved.Trials.Any(t=>t.Plan==selected&&t.Passed):null;
            var entry=new Entry(_key,_codec,source,_saved?.Selected,_trials.ToArray(),DateTimeOffset.UtcNow,_saved?.Suppress==true,validated);
            _saved=entry;
            _pendingReports.RemoveAll(e=>Matches(e,_key,_codec,source));_pendingReports.Add(entry);
        }
        internal void FlushReports()
        {
            while(true)
            {
                Entry entry;
                lock(_gate){if(_pendingReports.Count==0)return;entry=_pendingReports[0];}
                if(!_test)Persist(entry.Key,entry.Codec,entry.Source,entry);
                lock(_gate)_pendingReports.RemoveAll(e=>ReferenceEquals(e,entry));
            }
        }
        private Entry? FindReport(string codec,Sample source)=>_pendingReports.LastOrDefault(e=>Matches(e,_key,codec,source))??_lookup(codec,source);
        private void ResetHealth(){_badWindows=_stableWindows=0;}
        private Trial[] ReportRows()=>_hasAttempt?_trials.ToArray():_saved?.Trials??[];
        private void ResetSourceCandidate(){_candidateSource=null;_sourceWindows=0;}
        private void ResetReserve(){_recovered=false;_retryUsed=false;_reserveAt=0;ResetHealth();}
        private void EnterReserve(string reason)
        {
            _recovered=true;_reserveAt=_now();_error="recovery";_reason=reason;
            _running=_complete=_confirming=false;_recommended=null;ResetHealth();Request(_baseline);
        }
        internal bool NeedsDiscovery {get{lock(_gate)return _source is null;}}
        internal bool Running {get{lock(_gate)return _running;}}
        internal string Diagnostic()
        {
            lock(_gate)
            {
                bool optimized=Optimized;
                var rows=ReportRows();
                return FormattableString.Invariant($" / optimized {(optimized?1:0)} / reserve {(_recovered?1:0)} / switch pending {(Pending?1:0)} / bad windows {_badWindows} / stable windows {_stableWindows} / return used {(_retryUsed?1:0)} / reason {_reason} / trials {rows.Length}")+
                    string.Concat(rows.Select(t=>FormattableString.Invariant($" / trial {t.Plan.Workers}/{t.Plan.Mode}/{t.Plan.ColorWorkers} pass {(t.Passed?1:0)} preview fps {t.Sample?.PreviewFps??0:F1} P95 {t.Sample?.P95??0:F1} CPU {t.Sample?.Cpu??-1:F1} QR {t.Sample?.QrFps??0:F1} reason {t.Reason??"pass"}")));
            }
        }
        internal Status Snapshot()
        {
            lock(_gate)return new(_codec,_source,_active,_saved?.Selected,_running,_complete,_confirming,_running&&!_confirming?Best(ReportRows())?.Plan:_recommended??Best(ReportRows())?.Plan,
                ReportRows(),_running?_desired:null,_running?_order.Length:_candidates.Length,_saved?.Suppress==true,
                Optimized,_error,Pending,_recovered,_reason,DisplayPlans(),_running&&!Pending?(int)Math.Clamp((_now()-_stageAt)/100,0,99):0,
                _running?Math.Min(_index,_order.Length):0,Manual);
        }
        private bool PromptAvailable=>!_prompted&&_source is not null&&_saved?.Selected is null&&_saved?.Suppress!=true&&!_running&&!_complete&&!_recovered&&!Pending;
        internal bool CanPrompt {get{lock(_gate)return PromptAvailable;}}
        internal bool TakePrompt()
        {
            lock(_gate){if(!PromptAvailable)return false;_prompted=true;return true;}
        }
        private void Request(Plan p,bool restart=false)
        {
            _desired=p;if(restart||p!=_active||_openedRevision!=_revision)_revision++;
            _stageAt=_now();_stageReopens=0;
        }
        // Called only from the transport decoder owner at a verified key AU.
        internal bool SwitchAtKey(string codec)
        {
            lock(_gate)
            {if(!_opened||_codec!=codec||_openedRevision==_revision)return false;_planned=true;return true;}
        }
        internal (Plan Plan,bool Learn) Open(string codec,int logical)
        {
            lock(_gate)
            {
                if(_codec!=codec)
                {
                    bool interrupted=_running||_complete||_hasAttempt;
                    _codec=codec;_source=null;_saved=null;_opened=false;_running=_complete=_confirming=false;
                    _desired=_baseline;_prompted=interrupted;_recommended=null;_trials.Clear();_hasAttempt=false;
                    if(interrupted){_error="source";_reason="source";}
                    else if(!_hasAttempt){_trials.Clear();_error="";_reason="discovery";}
                    ResetReserve();ResetSourceCandidate();
                }
                if(_opened&&!_planned)
                {
                    // A transport reconnect or a queue reset is not evidence that
                    // the selected decoder plan failed. Explicit Reject/RecoverFailure
                    // are the only immediate decoder-failure paths.
                    if(_running)
                    {
                        // A queue reset can coincide with the requested keyframe switch.
                        // If it interrupted the actual measurement, retry that stage once.
                        if(!Pending&&++_stageReopens>1)FailStage("interrupted");
                    }
                    else if(!_complete&&!_recovered){_desired=_saved?.Selected??_baseline;if(!_hasAttempt)_reason="reopen";}
                    // Completed results belong to the source, not the decoder instance.
                    // Keep the report and selected trial alive until Save/Cancel/source change.
                    ResetHealth();ResetSourceCandidate();
                }
                _opened=true;_planned=false;_active=_desired;_openedRevision=_revision;_stageAt=_now();
                if(!_recovered&&!_running&&!_complete&&_saved?.Selected==_active){if(!_hasAttempt)_error="";if(_reason=="saved")_reason="applied";}
                return (_active,true);
            }
        }
        internal void Observe(string codec,int logical,Plan plan,Sample sample)
        {
            lock(_gate)
            {
                if(codec!=_codec||plan!=_active||_openedRevision!=_revision)return;
                if(!sample.SourceKnown){ResetHealth();ResetSourceCandidate();return;}
                if(_source is null||!sample.SameSource(_source.Value))
                {
                    // One anomalous cadence window must not invalidate a saved
                    // plan, or cause a new prompt / overwrite another stream.
                    if(_source is not null)
                    {
                        if(_candidateSource is { } c&&sample.SameSource(c))_sourceWindows++;
                        else {_candidateSource=sample;_sourceWindows=1;}
                        ResetHealth();
                        if(_sourceWindows<SourceWindowsRequired)return;
                    }
                    bool invalidated=_running||_complete||_error=="source";
                    if(_running||_complete){_previous=_baseline;Abort("source");}
                    _source=sample;_saved=FindReport(codec,sample);_complete=false;_recommended=Best(_saved?.Trials??[])?.Plan;
                    _trials.Clear();_hasAttempt=false;
                    ResetReserve();ResetSourceCandidate();_prompted=invalidated;
                    if(invalidated){_error="source";_reason="source";}
                    else if(!_hasAttempt){_error="";_reason=_saved?.Selected is not null?"saved":"default";}
                    Request(_saved?.Selected??_baseline);return;
                }
                ResetSourceCandidate();
                if(!_running)
                {
                    if(_recovered)
                    {
                        if(_active==_baseline&&sample.DecoderHealthy)_stableWindows++;else _stableWindows=0;
                        if(!_retryUsed&&_saved?.Selected is { } selected&&selected!=_baseline&&
                            _stableWindows>=StableWindowsRequired&&_now()-_reserveAt>=ReserveCooldownMs)
                        {
                            _retryUsed=true;_recovered=false;_error="";_reason="return";ResetHealth();Request(selected);
                        }
                        return;
                    }
                    if(_saved?.Selected!=_active||_active==_baseline)return;
                    // Only local pressure or a comparable, sustained throughput
                    // deficit is evidence of overload. A network stall, frozen UI,
                    // isolated late frame or unmatched PTS alone is not.
                    bool bad=sample.Pressure>0||sample.Comparable&&sample.DecodedFps<sample.InputFps*.95;
                    if(bad)_badWindows++;else _badWindows=0;
                    if(_badWindows>=BadWindowsRequired)EnterReserve("overload");
                    return;
                }
                string? failure=!sample.Comparable?"cadence":sample.Pressure>0?"pressure":
                    sample.DecodedFps<sample.InputFps*.97?"decode":sample.MatchRatio<.95?"matched":
                    sample.DeliveredFps<sample.InputFps*.95?"delivered":sample.PreviewFps<sample.InputFps*.95?"preview":
                    _reference is { } reference&&reference.QrFps>=.1&&sample.QrFps<reference.QrFps*.8?"qr":null;
                bool passed=failure is null;
                if(_confirming)
                {
                    RecordTrial(new(plan,sample,passed,failure,DateTimeOffset.UtcNow));
                    if(passed)_confirmed.Add(plan);
                    ConfirmNext();return;
                }
                RecordTrial(new(plan,sample,passed,failure,DateTimeOffset.UtcNow));
                // A slow baseline is precisely why alternative plans are useful.
                // It must not abort the whole calibration or become eligible to save.
                if(!_single&&_reference is null&&sample.Comparable)_reference=sample;
                Advance();
            }
        }
        private void Advance()
        {
            if(++_index<_order.Length)Request(_order[_index],true);
            else if(_single)Finish(Best(_trials)?.Plan);
            else ConfirmNext();
        }
        private void ConfirmNext()
        {
            var winner=Best(_trials);if(winner is null){Abort("no-pass");return;}
            if(_confirmed.Contains(winner.Plan)){Finish(winner.Plan);return;}
            _confirming=true;Request(winner.Plan,true);
        }
        private void RestorePrevious()
        {
            ResetHealth();_recovered=_saved?.Selected is { } selected&&selected!=_previous;
            if(_recovered)_reserveAt=_now();Request(_previous);
        }
        private void Finish(Plan? recommendation)
        {
            _running=_confirming=false;_complete=true;_recommended=recommendation;_error="";_reason="finished";RestorePrevious();
        }
        private void Abort(string error)
        {_running=_complete=_confirming=false;_recommended=Best(_trials)?.Plan;_error=error;_reason=error;RestorePrevious();}
        private void RecordTrial(Trial trial)
        {_trials.RemoveAll(t=>t.Plan==trial.Plan);_trials.Add(trial);QueueReport();}
        internal bool Begin(Plan? only=null,string? expectedCodec=null,Sample? expectedSource=null)
        {
            lock(_gate)
            {
                if(_source is not { } source||!_opened||_running||only is { } p&&!_candidates.Contains(p)||expectedCodec is not null&&(expectedCodec!=_codec||expectedSource is not { } expected||!source.SameSource(expected)))return false;
                var existing=ReportRows();_single=only.HasValue;_order=only is { } one?[one]:OrderedPlans();
                _previous=Pending?_desired:_active;_running=true;_complete=_confirming=false;_recovered=false;_recommended=null;
                _reference=_single?existing.FirstOrDefault(t=>t.Plan==_baseline&&t.Plan!=only)?.Sample:null;
                _error="";_reason="trial";_index=0;_hasAttempt=true;_prompted=true;_trials.Clear();_confirmed.Clear();
                if(_single)_trials.AddRange(existing.Where(t=>t.Plan!=only));
                QueueReport();ResetHealth();Request(_order[0],true);return true;
            }
        }
        internal void Tick()
        {
            lock(_gate)
            {
                if(!_running||_now()-_stageAt<25_000)return;
                if(_openedRevision!=_revision){RecordFailure(_desired,"key");Abort("key");return;}
                FailStage("timeout");
            }
        }
        private void RecordFailure(Plan plan,string reason)
        {
            // Keep measured values if a confirmation of this plan was interrupted.
            var sample=_trials.FirstOrDefault(t=>t.Plan==plan)?.Sample;
            RecordTrial(new(plan,sample,false,reason,DateTimeOffset.UtcNow));
        }
        private void FailStage(string reason)
        {
            RecordFailure(_desired,reason);
            if(_confirming)ConfirmNext();else Advance();
        }
        internal void Cancel(){lock(_gate){if(_running)Abort("cancel");else _complete=false;}}
        internal void Reject(string codec,int logical,Plan plan)
        {
            lock(_gate)
            {
                if(codec!=_codec)return;
                if(_running&&plan!=_baseline)
                {
                    RecordFailure(plan,"decoder failure");
                    // OpenContext may fall back to baseline within the same AU.
                    // Never score that temporary baseline as the failed candidate.
                    _active=_baseline;_openedRevision=_revision;
                    if(_confirming)ConfirmNext();else Advance();return;
                }
                if(_running)RecordFailure(plan,"decoder failure");
                EnterReserve("decoder failure");
                _active=_desired=_baseline;_openedRevision=_revision;
            }
        }
        // AdaptiveVideoDecoder calls this before its normal fallback chain.
        // Baseline failures retain the existing recovery/transport policy.
        internal bool RecoverFailure(string codec)
        {
            lock(_gate)
            {
                if(codec!=_codec||_active==_baseline)return false;
                Reject(codec,Environment.ProcessorCount,_active);_planned=true;return true;
            }
        }
        internal bool Save(Plan plan,string? expectedCodec=null,Sample? expectedSource=null)
        {
            lock(_gate)
            {
                if(_running||_source is not { } s||!_candidates.Contains(plan)||expectedCodec is not null&&(expectedCodec!=_codec||expectedSource is not { } expected||!s.SameSource(expected)))return false;
                FlushReports();var rows=ReportRows();var entry=new Entry(_key,_codec,s,plan,rows,DateTimeOffset.UtcNow,false,rows.Any(t=>t.Plan==plan&&t.Passed));
                if(!_test)Persist(_key,_codec,s,entry);_saved=entry;_hasAttempt=false;_complete=false;_previous=plan;ResetReserve();_error="";_reason="saved";Request(plan);return true;
            }
        }
        internal void Suppress()
        {
            lock(_gate)if(_source is { } s&&_saved?.Selected is null)
            {FlushReports();var entry=new Entry(_key,_codec,s,null,ReportRows(),DateTimeOffset.UtcNow,true);if(!_test)Persist(_key,_codec,s,entry);_saved=entry;}
        }
        internal void Reset()
        {
            lock(_gate)if(_source is { } s)
            {FlushReports();if(!_test)Persist(_key,_codec,s,null);_saved=null;_hasAttempt=false;_trials.Clear();_running=_complete=_confirming=false;_recommended=null;ResetReserve();_previous=_baseline;_error="";_reason="reset";_prompted=true;Request(_baseline);}
        }
    }

    // Windowed throughput and actual packet submission -> corresponding decoded
    // picture delay. Both timestamps are from the same high-resolution clock.
    // PTS is only a correlation key; it is not a wall-clock timestamp.
    internal sealed class Measurement
    {
        private long _first=-1,_start=-1,_delivered,_displayed,_scans;
        private double _cpu;
        private static double CpuMs(){try{using var p=Process.GetCurrentProcess();return p.TotalProcessorTime.TotalMilliseconds;}catch{return -1;}}
        private readonly List<long> _pts=new(1024);
        // Median of positive, sorted PTS deltas tolerates decode reordering,
        // occasional missing AUs and jitter in wall-clock arrival. A small
        // number of repeated/missing timestamps must not alter stream identity.
        internal static double NominalFps(IEnumerable<long> timestamps)
        {
            var ordered=timestamps.Where(t=>t!=long.MinValue).Distinct().Order().ToArray();
            if(ordered.Length<8)return 0;
            var deltas=new List<double>(ordered.Length-1);
            for(int i=1;i<ordered.Length;i++)
            {double delta=(double)ordered[i]-ordered[i-1];if(delta>0)deltas.Add(delta);}
            deltas.Sort();if(deltas.Count<7)return 0;
            double median=deltas[deltas.Count/2];
            if(median<10_000_000d/120.5||median>10_000_000d/4.95)return 0;
            // A cadence estimate is only trusted when at least 60% of deltas
            // agree. Avoid guessing a source identity on arbitrary timestamps.
            if(deltas.Count(d=>Math.Abs(d-median)<=median*.12)<deltas.Count*.6)return 0;
            double fps=10_000_000d/median;
            double[] standard=[5,10,12,15,20,24,25,30,48,50,60,90,100,120];
            double nearest=standard.MinBy(f=>Math.Abs(f-fps));
            return Math.Abs(nearest-fps)<=nearest*.015?nearest:fps;
        }
        private int _input,_output,_matched,_pressure,_width,_height,_format;
        private bool _changed;
        private readonly double[] _delays=new double[512];
        internal Sample? Latest {get;private set;}
        internal void Input(long now,long pts,long delivered,long displayed,bool pressure,long scans=0)
        {
            if(_first<0)_first=now;
            if(_start<0)
            {
                if(Stopwatch.GetElapsedTime(_first,now).TotalSeconds<2)return;
                _start=now;_delivered=delivered;_displayed=displayed;_scans=scans;_cpu=CpuMs();
            }
            _input++;if(pressure)_pressure++;
            if(_pts.Count<2048)_pts.Add(pts);
        }
        internal void Output(long now,long submitted,int width,int height,int format)
        {
            if(_start<0)return;
            _output++;
            if(_width==0){_width=width;_height=height;_format=format;}
            else if(_width!=width||_height!=height||_format!=format)_changed=true;
            if(submitted<=0||submitted>now)return;
            _delays[_matched%_delays.Length]=Stopwatch.GetElapsedTime(submitted,now).TotalMilliseconds;_matched++;
        }
        internal Sample? Finish(long now,long delivered,long displayed,long scans=0,bool discovery=false)
        {
            if(_start<0)return null;
            double seconds=Stopwatch.GetElapsedTime(_start,now).TotalSeconds;
            if(seconds<(discovery?2:8))return null;
            int count=Math.Min(_matched,_delays.Length);
            var values=_delays.AsSpan(0,count).ToArray();Array.Sort(values);
            double p95=count==0?0:values[Math.Max(0,(int)Math.Ceiling(count*.95)-1)];
            double mediaFps=NominalFps(_pts);
            double cpu=CpuMs();
            var sample=new Sample(_changed?0:_width,_height,_format,_input/seconds,mediaFps,
                _output/seconds,Math.Max(0,delivered-_delivered)/seconds,Math.Max(0,displayed-_displayed)/seconds,
                (double)_matched/Math.Max(1,_output),p95,_pressure,_cpu>=0&&cpu>=_cpu?(cpu-_cpu)/(seconds*10*Environment.ProcessorCount):-1,Math.Max(0,scans-_scans)/seconds);
            Latest=sample;
            _start=-1;_pts.Clear();_input=_output=_matched=_pressure=_width=_height=_format=0;_changed=false;
            return sample;
        }
    }

    internal static void Verify()
    {
        var b=Baseline(8);if(b!=new Plan(6,3,2)||Baseline(1).Workers!=1||!b.Valid)throw new InvalidDataException("AV thread budget");
        var good=new Sample(3840,2160,0,30,30,30,30,30,1,180,0);
        var slice=b with {Mode=2};
        if(Best(new[]{new Trial(b,good,true),new Trial(slice,good with {P95=40},false)})?.Plan!=b)throw new InvalidDataException("AV reject trial");
        if(Best(new[]{new Trial(b,good,true),new Trial(slice,good with {P95=40},true)})?.Plan!=slice)throw new InvalidDataException("AV select trial");
        if(good.SameSource(good with {Width=1920})||good.SameSource(good with {MediaFps=60}))throw new InvalidDataException("AV stream key");
        var unmeasured=new Trial(slice,null,false,"timeout");
        var failedConfirmation=new Trial(slice,good,false,"interrupted");
        var measuredFailure=new Trial(b,good,false,"preview");
        if(unmeasured.HasAssessment||failedConfirmation.HasAssessment||!measuredFailure.HasAssessment||
            Ranked([unmeasured,failedConfirmation,measuredFailure])[0]!=measuredFailure||
            Best([new Trial(slice,null,true),new Trial(slice,good,true,"timeout")]) is not null)
            throw new InvalidDataException("AV execution failures are not measured ratings");
        var saved=new Store([new Entry(new string('A',64),"H265",good,slice,[new Trial(slice,good,true,Date:DateTimeOffset.UnixEpoch)],DateTimeOffset.UnixEpoch,false)]);
        var encoded=JsonSerializer.SerializeToUtf8Bytes(saved,AvCodecTuningJson.Default.Store);
        var decoded=JsonSerializer.Deserialize(encoded,AvCodecTuningJson.Default.Store);
        if(decoded?.Entries.Length!=1||decoded.Entries[0].Selected!=slice||!decoded.Entries[0].Source.SameSource(good)||decoded.Entries[0].Trials[0].Date!=DateTimeOffset.UnixEpoch)throw new InvalidDataException("AV calibration persistence");
        var session=new Session("test",true);int logical=Environment.ProcessorCount;var baseline=Baseline(logical);
        if(session.Open("H265",logical).Plan!=baseline)throw new InvalidDataException("AV startup baseline");
        session.Observe("H265",logical,baseline,good);
        if(session.Snapshot().Plans?.Length!=Candidates(logical).Length||session.Snapshot().Trials.Length!=0||!session.TakePrompt()||session.TakePrompt()||!session.Begin()||!session.SwitchAtKey("H265"))throw new InvalidDataException("AV calibration prompt and switch");
        for(int i=0;i<Candidates(logical).Length;i++)
        {
            var plan=session.Open("H265",logical).Plan;
            session.Observe("H265",logical,plan,good with {P95=180-i});
            if(!session.SwitchAtKey("H265"))throw new InvalidDataException("AV calibration next key");
        }
        var winner=session.Open("H265",logical).Plan;session.Observe("H265",logical,winner,good with {P95=170});
        var completed=session.Snapshot();
        if(!completed.Complete||completed.Trials.Length==0)throw new InvalidDataException("AV calibration confirmation");
        session.Open("H265",logical); // Ordinary backend recreation while the user reads the results.
        if(!session.Snapshot().Complete||session.Snapshot().Trials.Length!=completed.Trials.Length||!session.Save(winner))throw new InvalidDataException("AV calibration results survive reopen and save");
        session.SwitchAtKey("H265");session.Open("H265",logical);
        if(!session.Snapshot().Optimized)throw new InvalidDataException("AV saved plan applied");
        var beforeSingle=session.Snapshot().Trials;
        if(!session.Begin(baseline)||session.Snapshot().Trials.Any(t=>t.Plan==baseline)||session.Snapshot().Trials.Length!=beforeSingle.Length-1)throw new InvalidDataException("AV single trial clears only one row");
        session.SwitchAtKey("H265");session.Open("H265",logical);session.Observe("H265",logical,baseline,good);
        if(session.Snapshot().Running||session.Snapshot().Trials.Length!=beforeSingle.Length||session.Snapshot().Saved!=winner)throw new InvalidDataException("AV single trial keeps other results and selection");
        session.FlushReports();
        var ranked=session.Snapshot().Plans!;
        if(!session.Begin()||session.Snapshot().Trials.Length!=0||!session.Snapshot().Plans!.SequenceEqual(ranked)||session.Snapshot().Saved!=winner){throw new InvalidDataException("AV full calibration preserves order and working choice");}
        session.Cancel();session.SwitchAtKey("H265");session.Open("H265",logical);if(session.Snapshot().Running||session.Snapshot().Manual||session.Snapshot().Saved!=winner)throw new InvalidDataException("AV calibration cancel preserves validated working choice");
        // A failed baseline must not erase the report or stop testing better plans.
        var failedSession=new Session("test",true);
        failedSession.Open("H265",logical);failedSession.Observe("H265",logical,baseline,good);
        if(!failedSession.Begin()||!failedSession.SwitchAtKey("H265"))throw new InvalidDataException("AV failed calibration setup");
        for(int i=0;i<Candidates(logical).Length;i++)
        {
            var testPlan=failedSession.Open("H265",logical).Plan;
            failedSession.Observe("H265",logical,testPlan,good with {PreviewFps=20});
            if(i+1<Candidates(logical).Length&&!failedSession.SwitchAtKey("H265"))throw new InvalidDataException("AV continue after failed baseline");
        }
        var failedReport=failedSession.Snapshot();
        if(failedReport.Running||failedReport.Complete||failedReport.Error!="no-pass"||failedReport.Trials.Length!=Candidates(logical).Length||failedReport.Trials.Any(t=>t.Passed||t.Reason!="preview"))throw new InvalidDataException("AV failed report retained");
        if(!failedSession.Save(baseline))throw new InvalidDataException("AV explicit manual selection");
        failedSession.Open("H265",logical);
        if(!failedSession.Snapshot().Manual||failedSession.Snapshot().Trials.Length!=failedReport.Trials.Length)throw new InvalidDataException("AV failed report survives reopen");
        var interrupted=new Session("test",true);interrupted.Open("H265",logical);interrupted.Observe("H265",logical,baseline,good);
        interrupted.Begin();interrupted.SwitchAtKey("H265");interrupted.Open("H265",logical);
        interrupted.Open("H265",logical); // retry current trial once
        if(!interrupted.Snapshot().Running||interrupted.Snapshot().Trials.Length!=0)throw new InvalidDataException("AV retry trial after reopen");
        interrupted.Open("H265",logical); // second interruption records failure and advances
        if(interrupted.Snapshot().Trials.Single() is not {Reason:"interrupted",HasAssessment:false,Sample:null})throw new InvalidDataException("AV interrupted trial retained");
        interrupted.Cancel();if(interrupted.Snapshot().Trials.Length!=1||interrupted.Snapshot().Error!="cancel")throw new InvalidDataException("AV cancel retains report");
        long clock=0;
        var stable=new Session("test",true,()=>clock,(codec,source)=>new Entry("test",codec,good,slice,[],DateTimeOffset.UnixEpoch,false));
        stable.Open("H265",logical);stable.Observe("H265",logical,baseline,good with {InputFps=22,MediaFps=29.97});
        if(!stable.SwitchAtKey("H265")||stable.Open("H265",logical).Plan!=slice||!stable.Snapshot().Optimized)throw new InvalidDataException("AV saved discovery under load");
        if(stable.Open("H265",logical).Plan!=slice||!stable.Snapshot().Optimized)throw new InvalidDataException("AV transport reopen retains optimal plan");
        var bad=good with {DecodedFps=20,Pressure=4};
        stable.Observe("H265",logical,slice,bad);stable.Observe("H265",logical,slice,bad);
        stable.Observe("H265",logical,slice,good);
        stable.Observe("H265",logical,slice,good with {MediaFps=25});
        if(!stable.Snapshot().Optimized||stable.SwitchAtKey("H265"))throw new InvalidDataException("AV reject transient source and pressure");
        for(int i=0;i<3;i++)stable.Observe("H265",logical,slice,bad);
        if(!stable.Snapshot().Reserve||!stable.SwitchAtKey("H265")||stable.Open("H265",logical).Plan!=baseline)throw new InvalidDataException("AV sustained pressure reserve");
        for(int i=0;i<4;i++){clock+=8000;stable.Observe("H265",logical,baseline,good);}
        if(!stable.SwitchAtKey("H265")||stable.Open("H265",logical).Plan!=slice||!stable.Snapshot().Optimized)throw new InvalidDataException("AV controlled return");
        if(!stable.RecoverFailure("H265")||stable.Open("H265",logical).Plan!=baseline)throw new InvalidDataException("AV immediate failure reserve");
        for(int i=0;i<6;i++){clock+=8000;stable.Observe("H265",logical,baseline,good);}
        if(stable.SwitchAtKey("H265")||!stable.Snapshot().Reserve||stable.Snapshot().Saved!=slice)throw new InvalidDataException("AV bounded retry retains saved plan");
        var cadence=Enumerable.Range(0,60).Where(i=>i!=7&&i!=21).Select(i=>(long)(i*10_000_000d/29.97)).Reverse();
        if(Measurement.NominalFps(cadence)!=30||Measurement.NominalFps(Enumerable.Repeat(0L,60))!=0)throw new InvalidDataException("AV nominal cadence");
        var m=new Measurement();long t=Stopwatch.Frequency;
        m.Input(t,0,0,0,false);m.Input(3*t,0,0,0,false);
        for(int i=0;i<240;i++)
        {
            long stamp=3*t+(long)((i+1)*t/30d);
            m.Output(stamp,stamp-t/10,3840,2160,0);
            if(i<239)m.Input(stamp,(i+1)*10_000_000L/30,0,0,false);
        }
        var result=m.Finish(11*t,240,240);
        if(result is not {Healthy:true}||Math.Abs(result.Value.P95-100)>1)throw new InvalidDataException("AV latency measurement");
    }
}

[JsonSerializable(typeof(AvCodecThreadTuning.Store))]
internal partial class AvCodecTuningJson : JsonSerializerContext { }
