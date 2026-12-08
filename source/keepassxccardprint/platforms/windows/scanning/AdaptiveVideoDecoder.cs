using SkiaSharp;

namespace KeePassXCCardPrint.Services;

// Session-local fallback, only at random-access AUs. Transport/TLS never changes.
internal sealed class AdaptiveVideoDecoder : IDisposable
{
    private readonly Action<string>? _streamCodec;
    private DecoderBackend? _backend;
    private int _profile,_missingOutputs;
    private bool _waitingForKey=true;
    private long _firstMissing;
    private string? _codec;
    private string _failure="";
    internal AdaptiveVideoDecoder(Action<string>? streamCodec=null){_streamCodec=streamCodec;}
    internal string Format { get; private set; }="";
    internal string LastFailure=>_failure;
    internal int? DecodedPictures {get;private set;}
    internal (int Workers,double NativeMs,double ColorMs)? CpuTiming=>_backend?.CpuTiming;
    internal long? OutputTime=>_backend?.OutputTime;
    internal int OutputBytes=>_backend?.OutputBytes??0;
    private readonly LiveVideoSetup.Session _setup=LiveVideoSetup.Current.Value??new LiveVideoSetup.Session();
    private LiveVideoSetup.Configuration? _liveConfig;
    private long _liveRevision=-1;
    private string? _liveCodec;
    internal SKBitmap? TakeReadyColor()
    {
        try
        {
            return _backend?.TakeReadyColor();
        }
        catch(NetworkCameraException ex) when(_liveConfig is not null)
        {
            if(!_setup.Failed(_liveConfig,ex.Detail))throw;
            ResetBackend();return null;
        }
    }
    // Only transport-admitted output is a delivered picture. During a pending
    // keyframe switch the old decoder may keep preview alive, but cannot score.
    internal void Published(SKBitmap bitmap)
    {if(_liveConfig is { } c&&_backend is { } backend)_setup.Published(c,_liveRevision,backend.OutputMetricToken,bitmap);}
    internal string ColorReport=>_backend?.ColorReport??"";
    internal void ObserveLive(long ingress,long skipped,long queueAge,int fpsCap)
        =>_setup.Observe(ingress,skipped,queueAge,_backend?.LiveReadback??"");
    internal static (bool Key,int Profile) Inspect(byte[] unit,bool hevc)
    {
        bool key=false;int profile=0;
        foreach(var nal in AnnexBUnits.Split(unit))
        {
            int type=VideoNalUnits.NalType(nal,hevc);key|=VideoNalUnits.RandomAccess(type,hevc);
            if(hevc&&type==33&&nal.Length>=4){int p=nal.Span[3]&31;if(p is 1 or 2)profile=p;}
        }
        return (key,profile);
    }
    private void ResetBackend()
    {
        try{_backend?.Dispose();}
        finally{_backend=null;_setup.Closed(_liveConfig);_liveConfig=null;_liveRevision=-1;_waitingForKey=true;_missingOutputs=0;_firstMissing=0;}
    }
    // A verified complete random-access suffix is the only allowed resumption point.
    internal bool TryRecoverHardwareAtRandomAccess()
    {
        // Preserve the working hardware device across a recoverable AU epoch
        // change, as before live optimization. A requested configuration change
        // will still reopen at the next complete random-access picture.
        _setup.Discontinuity(_liveConfig);
        if(_backend?.TryRecoverHardwareAtRandomAccess()!=true)
        {
            ResetBackend();return true;
        }
        _waitingForKey=true;_missingOutputs=0;_firstMissing=0;
        return true;
    }
    internal void RecoverAtRandomAccess()=>TryRecoverHardwareAtRandomAccess();
    internal SKBitmap? Decode(string codec,byte[] unit,long time,bool emit,bool pressure=false,bool deferredColor=false,Action? colorReady=null,(int Width,int Height,int Bits) demuxShape=default)
    {
        DecodedPictures=null;
        return DecodeConfigured(codec,unit,time,emit,pressure,deferredColor,colorReady,demuxShape);
    }
    internal bool RecoverLiveTestTimeout(long ingress,long skipped,long queueAge,int fpsCap)
    {
        // Query fresh ingress even when a slow decode delayed the periodic
        // observation. A picture timeout is not necessarily a transport outage.
        ObserveLive(ingress,skipped,queueAge,fpsCap);
        if(!_setup.NoOutput(_liveConfig,out bool advanced))return false;
        // Extending a deadline during key wait/warm-up is not a decoder reset.
        // Dispose only when the optimizer actually advances to another trial.
        if(advanced)ResetBackend();
        return true;
    }
    private static bool CompleteParameters(HashSet<int> types,bool hevc)=>hevc?
        types.Contains(32)&&types.Contains(33)&&types.Contains(34):types.Contains(7)&&types.Contains(8);
    // A new decoder may try a random-access AU supplied by the transport even
    // when it lacks one parameter-set type. FFmpeg determines actual validity.
    // Replacing a healthy context is different: require all parameter sets.
    private static bool CanConfigureAtKey(bool key,bool complete,bool hasBackend)=>key&&(complete||!hasBackend);
    internal static void VerifyConfiguredKeys()
    {
        // These fixtures exercise the admission policy, not valid picture decoding.
        bool Allowed(byte[] unit,bool hevc,bool active)
        {
            var (key,_)=Inspect(unit,hevc);
            var types=AnnexBUnits.Split(unit).Select(n=>VideoNalUnits.NalType(n,hevc)).ToHashSet();
            return CanConfigureAtKey(key,CompleteParameters(types,hevc),active);
        }
        byte[] hevcKey=[0,0,1,0x42,1,0x80,0x01,0,0,1,0x44,1,0x80,0,0,1,0x26,1,0x80];
        byte[] completeHevc=[0,0,1,0x40,1,0x80,..hevcKey];
        byte[] hevcDelta=[0,0,1,0x02,1,0x80];
        byte[] avcKey=[0,0,1,0x65,0x80];
        byte[] completeAvc=[0,0,1,0x67,0x80,0,0,1,0x68,0x80,..avcKey];
        if(!Allowed(hevcKey,true,false)||Allowed(hevcKey,true,true)||!Allowed(completeHevc,true,true)||
            Allowed(hevcDelta,true,false)||!Allowed(avcKey,false,false)||Allowed(avcKey,false,true)||!Allowed(completeAvc,false,true))
            throw new InvalidDataException("Live decoder random-access admission");
    }
    // The transport still owns its original queue, governor, wake callback and
    // decoder worker. Only configuration selection changes; no replay or extra
    // camera connection is introduced by optimization.
    private SKBitmap? DecodeConfigured(string codec,byte[] unit,long time,bool emit,bool pressure,bool deferredColor,Action? colorReady,(int Width,int Height,int Bits) demuxShape)
    {
        var setup=_setup;bool hevc=codec.Equals("H265",StringComparison.OrdinalIgnoreCase),jpeg=codec=="MJPEG";
        var (key,profile)=jpeg?(true,0):Inspect(unit,hevc);
        if(key)
        {
            bool complete=jpeg||CompleteParameters(AnnexBUnits.Split(unit).Select(n=>VideoNalUnits.NalType(n,hevc)).ToHashSet(),hevc);
            // Do not block initial HEVC connection or recovery forever merely
            // because the current AU does not repeat every parameter-set type.
            if(CanConfigureAtKey(key,complete,_backend is not null))
            {
                var shape=jpeg?demuxShape:VideoStreamFormat.Inspect(unit,hevc);
                // A key without a fresh SPS must not downgrade an already
                // known Main10 source to 8-bit after a recovery.
                string observed=jpeg?"MJPEG":hevc?(shape.Bits==10||shape.Bits==0&&(profile==2||profile==0&&_liveCodec=="Main10")?"Main10":"H265"):"H264";
                if(_liveCodec!=observed){_liveCodec=observed;_streamCodec?.Invoke(observed);}
                var (wanted,revision)=setup.AtKey(observed,shape);
                if(_backend is null||_liveConfig!=wanted||_liveRevision!=revision||_codec!=codec)
                {
                    ResetBackend();_liveConfig=wanted;_liveRevision=revision;_codec=codec;_profile=observed=="Main10"?2:hevc?1:0;
                    try
                    {
                        var candidate=setup.Candidate(wanted)??throw new NetworkCameraException(NetworkCameraState.VideoInitializationFailed,"Selected decoder unavailable");
                        _backend=new DecoderBackend(candidate,wanted.Cpu);_backend.PreferReadback(wanted.Readback);
                        _waitingForKey=false;setup.Opened(wanted);
                    }
                    catch(NetworkCameraException ex)
                    {
                        _failure=ex.Detail;bool recovered=setup.Failed(wanted,ex.Detail);ResetBackend();if(!recovered)throw;return null;
                    }
                }
            }
            // A successfully flushed GPU retains its codec context and can
            // consume the next random-access AU without a new configuration.
            if(_backend is not null&&_codec==codec)_waitingForKey=false;
        }
        if(_backend is null||_liveConfig is null||_waitingForKey)return null;
        if(_codec!=codec)throw new NetworkCameraException(NetworkCameraState.Unsupported,"Video codec changed without complete random access");
        try
        {
            bool asynchronous=deferredColor||_liveConfig.Cpu is null&&colorReady is not null;
            var image=_backend.Decode(codec,unit,time,emit,_profile,pressure,asynchronous,colorReady);
            DecodedPictures=_backend.DecodedPictures;setup.Decoded(_liveConfig,_liveRevision,DecodedPictures??(image is null?0:1));
            if(image is not null){_missingOutputs=0;_firstMissing=0;}
            else if(DecodedPictures is >0){_missingOutputs=0;_firstMissing=0;}
            else if(emit)
            {
                long now=Environment.TickCount64;if(_missingOutputs++==0)_firstMissing=now;
                if(now-_firstMissing>=2500)throw new NetworkCameraException(NetworkCameraState.VideoDecodeFailed,"No picture output");
            }
            Format=_backend.Format;_failure="";return image;
        }
        catch(NetworkCameraException ex) when(ex.State is NetworkCameraState.VideoInitializationFailed or NetworkCameraState.VideoDecodeFailed or NetworkCameraState.SystemCodecMissing)
        {
            _failure=ex.Detail;bool recovered=setup.Failed(_liveConfig,ex.Detail);ResetBackend();if(!recovered)throw;return null;
        }
    }
    public void Dispose()=>ResetBackend();
}
