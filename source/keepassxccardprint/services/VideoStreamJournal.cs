using System.Globalization;
using System.Text;

namespace KeePassXCCardPrint.Services;

// Application-memory only; a session never retains camera profiles, URLs,
// images, QR results or library output. UI reads immutable text snapshots.
internal sealed class VideoStreamJournal
{
    internal const int Capacity=2000;
    private readonly object _gate=new();
    private readonly Queue<string> _events=new();
    private Session? _current;
    private bool _collecting;
    private string? _frozenReport;
    internal bool Collecting=>Volatile.Read(ref _collecting);
    internal void SetCollecting(bool enabled)
    {
        lock(_gate)
        {
            if(_collecting==enabled)return;
            if(enabled){_frozenReport=null;Volatile.Write(ref _collecting,true);Clear();Add(_current,"START","Diagnostic capture started");}
            else{Add(_current,"STOP","Diagnostic capture stopped");_frozenReport=Snapshot().Report;Volatile.Write(ref _collecting,false);_version++;}
        }
    }
    private long _nextId,_omitted,_version;
    private long _frames,_preview,_quality,_recognition,_attempts,_failures,_retries,_recoveries;
    private string _lastFailure="—",_lastState="Idle",_source="—",_configuration="—";
    private string _frameMetrics="—",_qualityMetrics="—",_previewMetrics="—",_scanMetrics="—",_transport="—",_pipeline="—",_progress="—";
    private long _lastFrameReport,_lastPreviewReport,_lastQualityReport,_lastRecognitionReport;
    private long _fpsAt,_fpsFrames;
    private long _lastPresented=-1;private readonly VideoIntervalWindow _displayIntervals=new();
    private readonly LiveFrameRates _rates=new();
    private (double Receive,double Recognition,double Preview) _stoppedRates;
    internal (double Receive,double Recognition,double Preview) Rates
    {get{lock(_gate)return _current is null?(0d,0d,0d):_rates.Read(Environment.TickCount64);}}
    internal (double Receive,double Recognition,double Preview) TrendRates
    {get{lock(_gate)return _current is null?(0d,0d,0d):_rates.ReadTrend(Environment.TickCount64);}}
    internal void ResetRecognitionRates()
    {
        lock(_gate){_rates.ResetRecognition(Environment.TickCount64);_scanMetrics="—";_lastRecognitionReport=0;}
    }
    private long _srtLost,_srtRetransmitted,_srtDropped,_lastLost,_lastRetransmitted,_lastDropped;
    private static string Stamp()=>DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.fff 'UTC'",CultureInfo.InvariantCulture);
    private void Add(Session? session,string category,string message)
    {
        if(!_collecting)return;
        string prefix=session is null?"":FormattableString.Invariant($" [#{session.Id} +{Environment.TickCount64-session.Started} ms]");
        if(_events.Count==Capacity){_events.Dequeue();_omitted++;}
        _events.Enqueue(Stamp()+prefix+" ["+category+"] "+message);_version++;
    }
    private bool Active(Session session)=>ReferenceEquals(_current,session);
    internal Session Begin(string source,int generation)
    {
        lock(_gate)
        {
            if(_current is { } previous)Add(previous,"STOP","Source replaced");
            var session=new Session(this,++_nextId,generation);_current=session;
            // Only names from the scanner's fixed transport/engine enumeration.
            _source=source;_lastState="Starting";_configuration="—";ResetMeasurements();_lastLost=_lastRetransmitted=_lastDropped=0;
            Add(session,"START",source);return session;
        }
    }
    private void ResetMeasurements(bool resetRates=true)
    {
        _frameMetrics=_qualityMetrics=_previewMetrics=_scanMetrics=_transport=_pipeline=_progress="—";
        _lastFrameReport=_lastPreviewReport=_lastQualityReport=_lastRecognitionReport=0;
        _lastPresented=-1;_displayIntervals.Clear();
        _fpsAt=Environment.TickCount64;_fpsFrames=0;if(resetRates)_rates.Reset(_fpsAt);_stoppedRates=default;
    }
    internal void Clear()
    {
        lock(_gate)
        {
            _events.Clear();_omitted=_frames=_preview=_quality=_recognition=_attempts=_failures=_retries=_recoveries=0;
            _lastFailure="—";_srtLost=_srtRetransmitted=_srtDropped=0;ResetMeasurements(false);_frozenReport=null;_version++;Add(_current,"CLEAR","Diagnostic counters cleared");
        }
    }
    internal long Version {get{lock(_gate)return _version;}}
    internal (long Version,string Report) Snapshot()
    {
        lock(_gate)
        {
            if(!_collecting)return (_version,_frozenReport??"");
            var text=new StringBuilder();
            text.AppendLine($"KeePassXC Card Print {AppBuildInfo.Version} — Video stream diagnostics (UTC)");
            text.AppendLine("Source: "+_source).AppendLine("Configuration: "+_configuration).AppendLine("State: "+_lastState);
            text.AppendLine("Last failure: "+_lastFailure);
            text.AppendLine(FormattableString.Invariant($"Totals since Clear: attempts={_attempts}; retries={_retries}; failures={_failures}; recoveries={_recoveries}; received frames={_frames}; quality samples={_quality}; displayed={_preview}; QR scans={_recognition}"));
            text.AppendLine(FormattableString.Invariant($"Observed native SRT packet totals: loss={_srtLost}; retransmitted={_srtRetransmitted}; dropped={_srtDropped} (sampled; may omit final packets before failure)"));
            text.AppendLine().AppendLine("LATEST MEASUREMENTS (not glass-to-glass latency)");
            var rates=_current is null?_stoppedRates:_rates.Read(Environment.TickCount64);
            text.AppendLine(FormattableString.Invariant($"FPS (5 s): receive {rates.Receive:F2}; recognition {rates.Recognition:F2}; preview {rates.Preview:F2}"));
            text.AppendLine("Frames: "+_frameMetrics).AppendLine("Quality: "+_qualityMetrics).AppendLine("Preview: "+_previewMetrics).AppendLine("Recognition: "+_scanMetrics);
            text.AppendLine("Transport: "+_transport).AppendLine("Pipeline: "+_pipeline).AppendLine("FFmpeg: "+_progress);
            text.AppendLine().AppendLine(FormattableString.Invariant($"EVENT HISTORY ({_events.Count}/{Capacity}; older entries omitted: {_omitted})"));
            foreach(string entry in _events)text.AppendLine(entry);
            return (_version,text.ToString());
        }
    }
    // Only fixed vocabulary produced by our own transport classifiers is allowed.
    // In particular, never keep arbitrary exception detail or decoder labels,
    // even if they happen to start with a known prefix. Numeric tokens are
    // admitted only in structured messages with a controlled origin.
    private static readonly HashSet<string> Words=new(StringComparer.OrdinalIgnoreCase)
    {
        "SRT","RTT","ms","TSBPD","RX","Mb/s","LOSS","RTX","DROP","RCV","BUF","MiB","FREE","APP","Q","messages","bytes",
        "PIPE","queue","age","depth","units","pictures","demux","decode","discontinuities","RECOVERY","overflow","discarded","batches","transport","gap","stale","picture","timeout","wait","for","keyframe","MPEG-TS","discontinuity",
        "STAGE","decoder","probe","connect","connected","random","access","FFmpeg","low","latency","standard","probing","PROGRESS","frame","fps","speed","out_time_us","total_size","drop_frames","dup_frames",
        "CLOCK","bounded","fresh","catch-up","media","lag","sustained","reconnect","live","edge","pressure","suppressed","emit","reference","PTS","P95","max","keys","interval","safe","TID","mask",
        "input","ended","timed","out","receive","buffer","full","connection","lost","damaged","stream","security","rejected","error","state","reject","disconnected","no","data","active","but","decoded","after","recovery","malformed","or","discontinuous","limit","encryption/passphrase","mismatch","native","socket","configuration","failed","initialization","DLL","unavailable","transport","authentication","certificate","unsupported","low-latency","startup","retry","with","normal","RTSP","WebRTC","compressed-frame","ICE/DTLS","ICE","local","candidates","sent","remote","received","secure","session","closed","expected","Annex","B","unit","H264","H265","HEVC","Main10","system","codec","not","found","output","policy","matches","No","invalid","uncompressed","BGR","header","JPEG","BGR24","BGRA","LL","SharpRTSP","MJPEG","Media","Foundation","D3D11","NVIDIA","Intel","AMD","libde265","libavcodec","NVDEC","QSV","AMF","CPU","GPU","hardware","software","auto","H.264","H.265","HEVC","Picture","output","rate","frames","discontinuity","received","stopped","waiting","random","access","H264","H265","open","tuned","UDP","workers","queued","completed","delivered","pending","ready","deferred","preview","converted","originals","thread","mode","tuning","calibrated","matched","optimized","trials","trial","pass","QR","paced","hold","native","color","ingress","AU","skipped","disposable","overload","GOP","rate","conversion","key","8-bit","10-bit","12-bit","16-bit",
        "reserve","switch","bad","windows","stable","return","used","reason","discovery","saved","default","reopen","applied","interrupted","source","cancel","baseline","failure","reset","nominal","no-pass","cadence",
        "D3D11VA","adapter","device","creates","inputs","surfaces","calls","per","readbacks","readback","prepare","render","in","flight","drain","dropped","pool","reused","allocated","transient","flushes","flush","staging","submitted","busy","fallback","map","copy","submit","total","cap","limited","off","NV12","P010","P010LE","x","callback-to-display","s","performance","resolution","bitness","observed","adequate","insufficient","unstable","limited","decode-only","unmeasured","native","ffmpeg","staging","target","delivered","surface","peak","window","overload"
    };
    private static bool Numeric(string token)
    {
        if(token.StartsWith("0x",StringComparison.OrdinalIgnoreCase)&&token.Length==10)
            return uint.TryParse(token.AsSpan(2),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out _);
        // Slash is used in the controlled counters only, never allow dots in IPs.
        var parts=token.Split('/');if(parts.Length>3)return false;
        return parts.All(p=>p.Length is >0 and <=20&&double.TryParse(p,NumberStyles.Float,CultureInfo.InvariantCulture,out double v)&&double.IsFinite(v));
    }
    private static string SafeDetail(string detail,bool numeric)
    {
        if(string.IsNullOrWhiteSpace(detail))return "(no detail)";
        var tokens=detail.Length>4096?detail[..4096]:detail;
        var safe=new List<string>();
        foreach(string raw in tokens.Split([' ','\r','\n','\t','·'],StringSplitOptions.RemoveEmptyEntries))
        {
            string token=raw.Trim('(',')',':',',',';','[',']');
            if(token is "/" or "→"||Words.Contains(token)||numeric&&Numeric(token))safe.Add(token);
            else if(safe.Count==0||safe[^1]!="[redacted]")safe.Add("[redacted]");
        }
        return string.Join(' ',safe);
    }
    internal sealed class Session
    {
        private readonly VideoStreamJournal _owner;
        internal readonly long Id,Started=Environment.TickCount64;
        private bool _firstLocal;
        internal int Generation {get;}
        internal bool Collecting=>_owner.Collecting;
        internal Session(VideoStreamJournal owner,long id,int generation){_owner=owner;Id=id;Generation=generation;}
        internal void Configuration(int fps,int timeout,int? latency,long? packetTimeoutMs=null,long? pictureTimeoutMs=null)
        {lock(_owner._gate)if(_owner.Active(this)){_owner._configuration=FormattableString.Invariant($"output FPS={(fps==0?"auto":fps.ToString(CultureInfo.InvariantCulture))}; connect timeout={timeout} s; packet timeout={packetTimeoutMs?.ToString(CultureInfo.InvariantCulture)??"n/a"} ms; picture timeout={pictureTimeoutMs?.ToString(CultureInfo.InvariantCulture)??"n/a"} ms; SRT latency={latency?.ToString(CultureInfo.InvariantCulture)??"n/a"} ms");_owner.Add(this,"CONFIG",_owner._configuration);}}
        internal void End(){lock(_owner._gate)if(_owner.Active(this)){_owner._stoppedRates=_owner._rates.Read(Environment.TickCount64);_owner._lastState="Stopped";_owner.Add(this,"STOP","Camera stopped");_owner._current=null;}}
        internal void Attempt(int retry){lock(_owner._gate)if(_owner.Active(this)){_owner._attempts++;_owner.ResetMeasurements();_owner._lastLost=_owner._lastRetransmitted=_owner._lastDropped=0;_owner.Add(this,"ATTEMPT",FormattableString.Invariant($"reconnect index {retry}"));}}
        internal void State(NetworkCameraState state,int retry)
        {lock(_owner._gate)if(_owner.Active(this)){_owner._lastState=state.ToString();if(state==NetworkCameraState.Retrying)_owner._retries++;_owner.Add(this,"STATE",FormattableString.Invariant($"{state}; reconnect index {retry}"));}}
        internal void Failure(NetworkCameraState state,string detail)
        {
            lock(_owner._gate)if(_owner.Active(this)&&_owner._collecting)
            {
                // SRT/FFmpeg messages are generated by the native bridge and fixed
                // classifiers; other error strings may include remote input.
                bool numeric=detail.StartsWith("SRT:",StringComparison.Ordinal)||detail.StartsWith("FFmpeg:",StringComparison.Ordinal);
                string safe=state+" · "+SafeDetail(detail,numeric);_owner._failures++;
                _owner._lastFailure=Stamp()+" · "+safe;_owner.Add(this,"FAILURE",safe);
            }
        }
        internal void Diagnostic(string detail)
        {
            if(!Collecting||string.IsNullOrEmpty(detail))return;
            lock(_owner._gate)if(_owner.Active(this)&&_owner._collecting)
            {
                string safe=SafeDetail(detail,true);
                if(detail.StartsWith("SRT RTT ",StringComparison.Ordinal)||detail.StartsWith(" · APP Q ",StringComparison.Ordinal))
                {
                    _owner._transport=safe;
                    var tokens=detail.Split([' ','·','/'],StringSplitOptions.RemoveEmptyEntries);
                    void Count(string name,ref long previous,ref long total)
                    {
                        int at=Array.IndexOf(tokens,name);
                        if(at>=0&&at+1<tokens.Length&&long.TryParse(tokens[at+1],NumberStyles.None,CultureInfo.InvariantCulture,out long value)&&value>=0)
                        {total+=value>=previous?value-previous:value;previous=value;}
                    }
                    Count("LOSS",ref _owner._lastLost,ref _owner._srtLost);
                    Count("RTX",ref _owner._lastRetransmitted,ref _owner._srtRetransmitted);
                    Count("DROP",ref _owner._lastDropped,ref _owner._srtDropped);
                    _owner.Add(this,"TRANSPORT",safe);
                }
                else if(detail.StartsWith("SRT PIPE ",StringComparison.Ordinal)||detail.StartsWith("FFmpeg PIPE ",StringComparison.Ordinal)||detail.StartsWith("MJPEG PIPE ",StringComparison.Ordinal)||detail.StartsWith("RTSP PIPE ",StringComparison.Ordinal)||detail.StartsWith("AVFORMAT PIPE ",StringComparison.Ordinal))
                {_owner._pipeline=safe;_owner.Add(this,"PIPELINE",safe);}
                else if(detail.StartsWith("FFmpeg CLOCK ",StringComparison.Ordinal))
                {_owner.Add(this,"CLOCK",safe);}
                else if(detail.StartsWith("FFmpeg PROGRESS ",StringComparison.Ordinal))
                {_owner._progress=safe;_owner.Add(this,"PROGRESS",safe);}
                else if(detail.StartsWith("SRT RECOVERY ",StringComparison.Ordinal)||detail.StartsWith("FFmpeg RECOVERY ",StringComparison.Ordinal)||detail.StartsWith("RTSP RECOVERY ",StringComparison.Ordinal)||detail.StartsWith("AVFORMAT RECOVERY ",StringComparison.Ordinal))
                {_owner._recoveries++;_owner.Add(this,"RECOVERY",safe);}
                else _owner.Add(this,"STAGE",SafeDetail(detail,false));
            }
        }
        internal void FirstFrame(int width,int height,long elapsed)
        {lock(_owner._gate)if(_owner.Active(this)&&_owner._collecting)_owner.Add(this,"FIRST FRAME",FormattableString.Invariant($"{width} x {height}; {elapsed} ms from attempt"));}
        internal void Frame(NetworkCameraSample s)
        {
            lock(_owner._gate)if(_owner.Active(this))
            {
                long now=Environment.TickCount64;_owner._rates.Mark(0,now);if(!_owner._collecting)return;_owner._frames++;_owner._fpsFrames++;
                if(now-_owner._lastFrameReport<1000)return;
                double fps=_owner._fpsFrames*1000d/Math.Max(1000,now-_owner._fpsAt);
                _owner._frameMetrics=FormattableString.Invariant($"{s.Width} x {s.Height}; {SafeDetail(s.Format,false)}; received {fps:F2} fps; frame bytes {s.Bytes}; ready wait {s.ReceiveMs:F1} ms; decode {s.DecodeMs?.ToString("F1",CultureInfo.InvariantCulture)??"n/a"} ms; JPEG {s.Kbps?.ToString("F1",CultureInfo.InvariantCulture)??"n/a"} kb/s");
                _owner._fpsAt=now;_owner._fpsFrames=0;_owner._lastFrameReport=now;_owner.Add(this,"FRAME",_owner._frameMetrics);
            }
        }
        internal void LocalFrame()
        {
            lock(_owner._gate)if(_owner.Active(this))
            {
                long now=Environment.TickCount64;_owner._rates.Mark(0,now);if(!_owner._collecting)return;_owner._frames++;_owner._fpsFrames++;
                if(!_firstLocal){_firstLocal=true;_owner._lastState="Receiving";_owner.Add(this,"FIRST FRAME","USB callback");}
                if(now-_owner._lastFrameReport<1000)return;
                double fps=_owner._fpsFrames*1000d/Math.Max(1,now-_owner._fpsAt);
                _owner._frameMetrics=FormattableString.Invariant($"USB callbacks {fps:F2} fps");_owner._lastFrameReport=now;_owner._fpsAt=now;_owner._fpsFrames=0;_owner.Add(this,"FRAME",_owner._frameMetrics);
            }
        }
        internal void Quality(int w,int h,double ms)
        {lock(_owner._gate)if(_owner.Active(this)&&_owner._collecting){_owner._quality++;long now=Environment.TickCount64;if(now-_owner._lastQualityReport<1000)return;_owner._lastQualityReport=now;_owner._qualityMetrics=FormattableString.Invariant($"{w} x {h}; sample {ms:F1} ms");_owner.Add(this,"QUALITY",_owner._qualityMetrics);}}
        internal void Preview(double delay)
        {lock(_owner._gate)if(_owner.Active(this)){long now=Environment.TickCount64;_owner._rates.Mark(2,now);if(!_owner._collecting)return;_owner._preview++;long presented=System.Diagnostics.Stopwatch.GetTimestamp();if(_owner._lastPresented>=0)_owner._displayIntervals.Add(System.Diagnostics.Stopwatch.GetElapsedTime(_owner._lastPresented,presented).TotalMilliseconds);_owner._lastPresented=presented;if(now-_owner._lastPreviewReport<1000)return;_owner._lastPreviewReport=now;var (p95,max)=_owner._displayIntervals.Snapshot();_owner._previewMetrics=FormattableString.Invariant($"local callback-to-display {delay:F2} ms; display interval P95 {p95:F1} ms / max {max:F1} ms");_owner.Add(this,"PREVIEW",_owner._previewMetrics);}}
        internal void Recognition(double ms,int burst)
        {lock(_owner._gate)if(_owner.Active(this)){long now=Environment.TickCount64;_owner._rates.Mark(1,now);if(!_owner._collecting)return;_owner._recognition++;if(now-_owner._lastRecognitionReport<1000)return;_owner._lastRecognitionReport=now;_owner._scanMetrics=FormattableString.Invariant($"scan {ms:F1} ms; burst {burst} frames");_owner.Add(this,"SCAN",_owner._scanMetrics);}}
    }
}
