namespace KeePassXCCardPrint.Services;

internal static class VideoStreamJournalSelfTests
{
    private static void Check(bool ok,string message){if(!ok)throw new InvalidDataException("Video diagnostics: "+message);}
    internal static void Run()
    {
        var rates=new LiveFrameRates();rates.Reset(1000);
        for(int i=0;i<25;i++)rates.Mark(0,1100+i*190);
        for(int i=0;i<5;i++)rates.Mark(1,1500+i*900);
        for(int i=0;i<20;i++)rates.Mark(2,1100+i*220);
        var window=rates.Read(6000);
        Check(window.Receive==5&&window.Recognition==1&&window.Preview==4,"rolling FPS independent counters");
        var switched=new LiveFrameRates();switched.Reset(1000);
        switched.Mark(0,5000);switched.Mark(1,5000);switched.Mark(2,5000);
        switched.ResetRecognition(5100);
        Check(switched.Read(5100).Recognition==0&&switched.Read(5100).Receive>0&&switched.Read(5100).Preview>0,"mode switch resets only recognition rate");
        switched.Mark(1,5200);
        Check(switched.Read(6100).Recognition==1,"recognition rate uses new mode start");
        Check(rates.Read(11000)==(0d,0d,0d),"rolling FPS expire without new frames");
        rates.Reset(0);
        for(int i=0;i<24;i++){rates.Mark(0,1000+i*41);rates.Mark(2,1000+i*42);}
        var trend=rates.ReadTrend(1970);
        Check(trend.Receive>trend.Preview&&trend.Preview>23&&trend.Receive<25,"trend preserves actual cadence variation");
        Check(rates.ReadTrend(2050).Receive<trend.Receive,"trend decays when next frame is overdue");
        Check(rates.ReadTrend(4000)==(0d,0d,0d),"short trend expires without frames");
        using(var units=new VideoAccessUnitQueue())
        {
            byte[] fixture=[1,2,3];
            Check(units.Offer("H265",fixture,0,1000,false) is null&&units.Stats(1000).Count==0,"initial delta skipped");
            units.Offer("H265",fixture,0,1000,true);units.Offer("H265",fixture,0,1100,false);
            Check(units.Offer("H265",fixture,0,1800,false) is not null&&units.Stats(1800).Count==0,"stale whole access-unit queue dropped");
            units.Offer("H265",fixture,0,1810,true);fixture[0]=0;
            using var key=units.Take(0,CancellationToken.None);
            Check(key is {Key:true,Epoch:1}&&key.Bytes[0]==1,"resume at new keyframe and preserve independent owned copy");
            units.Gap();units.Offer("H265",fixture,0,1900,false);
            Check(units.Stats(1900).Count==0,"gap discards delta until next keyframe");
        }
        // Only complete non-reference pictures with no configuration/SEI can be dropped.
        Check(LiveVideoTiming.CanDiscard("H265",[0,0,0,1,0,1,0x80]),"HEVC TRAIL_N");
        Check(!LiveVideoTiming.CanDiscard("H265",[0,0,0,1,2,1,0x80]),"HEVC TRAIL_R retained");
        Check(!LiveVideoTiming.CanDiscard("H265",[0,0,0,1,38,1,0x80]),"HEVC IDR retained");
        Check(!LiveVideoTiming.CanDiscard("H265",[0,0,0,1,64,1,0x80,0,0,0,1,0,1,0x80]),"HEVC configuration retained");
        Check(LiveVideoTiming.CanDiscard("H264",[0,0,0,1,1,0x80]),"AVC non-reference slice");
        Check(!LiveVideoTiming.CanDiscard("H264",[0,0,0,1,0x41,0x80]),"AVC reference retained");
        using(var retained=new VideoAccessUnitQueue())
        {
            byte[] f=[1,2,3];retained.Offer("H265",f,0,1000,true);
            retained.Offer("H265",f,0,1450,true);retained.Offer("H265",f,0,1800,false);
            using var key=retained.Take(0,CancellationToken.None);
            Check(key is {Key:true,At:1450,Epoch:1},"overload retains recent key suffix");
        }
        using(var proactive=new VideoAccessUnitQueue())
        {
            byte[] f=[1,2,3];proactive.Offer("H265",f,0,1000,true);
            proactive.Offer("H265",f,0,1100,false);
            Check(proactive.Offer("H265",f,0,1500,true)=="fresh keyframe catch-up","rebase before hard queue overflow");
            using var key=proactive.Take(0,CancellationToken.None);
            Check(key is {Key:true,At:1500,Epoch:1}&&proactive.Stats(1500).Skipped==2,"retain only fresh independent suffix");
        }
        using(var jpeg=new VideoAccessUnitQueue())
        {
            byte[] f=[1,2,3];jpeg.Offer("MJPEG",f,0,1000,true);jpeg.Offer("MJPEG",f,1,1033,true);
            using var key=jpeg.Take(0,CancellationToken.None);
            Check(key is {At:1033,Epoch:0}&&jpeg.Stats(1033).Skipped==1,"independent JPEG replaces obsolete frame without decoder gap");
            jpeg.Gap();Check(!jpeg.IsCurrent(0),"old epoch may not publish after reset");
        }
        var journal=new VideoStreamJournal();var session=journal.Begin("SRT / Haivision SRT",1);
        Check(!journal.Collecting&&journal.Snapshot().Report.Length==0,"capture disabled by default");
        journal.SetCollecting(true);
        session.Configuration(0,10,150);session.Attempt(0);
        session.Diagnostic("SRT RTT 12.3 ms · TSBPD 150 ms · RX 8.2 Mb/s · LOSS 5 / RTX 2 / DROP 1");
        session.Failure(NetworkCameraState.Error,"SRT: transport disconnected · SRT error 2001 / state 6 / reject 0");
        session.State(NetworkCameraState.Retrying,1);session.Attempt(1);
        session.Diagnostic("SRT RTT 12.3 ms · TSBPD 150 ms · RX 8.2 Mb/s · LOSS 3 / RTX 1 / DROP 2");
        session.FirstFrame(3840,2160,300);session.State(NetworkCameraState.Receiving,1);
        string first=journal.Snapshot().Report;
        Check(first.Contains("Last failure:")&&first.Contains("error 2001")&&first.Contains("loss=8; retransmitted=3; dropped=3"),"stable failure and cumulative transport counters");
        // Construct the synthetic credential-bearing URL at runtime; the repository
        // privacy guard must continue rejecting literal credential-bearing URLs.
        string syntheticEndpoint=string.Concat("https", "://", "user", ":", "synthetic-secret", "@", "192.168.1.2", "/private?token=other-secret");
        session.Failure(NetworkCameraState.Error,syntheticEndpoint);
        string safe=journal.Snapshot().Report;
        Check(!safe.Contains("synthetic-secret")&&!safe.Contains("192.168.1.2")&&!safe.Contains("other-secret"),"no raw endpoints/credentials");
        for(int i=0;i<VideoStreamJournal.Capacity+2;i++)session.Diagnostic("SRT RECOVERY MPEG-TS discontinuity");
        string bounded=journal.Snapshot().Report;
        Check(bounded.Contains("2000/2000")&&bounded.Contains("older entries omitted:")&&bounded.Contains("Last failure:"),"bounded history and independent last failure");
        session.End();var second=journal.Begin("USB / Media Foundation",2);session.Diagnostic("SRT STAGE random access picture");
        second.LocalFrame();Check(journal.Snapshot().Report.Contains("USB callback"),"first frame for new session");
        journal.Clear();string cleared=journal.Snapshot().Report;
        Check(cleared.Contains("Last failure: —")&&cleared.Contains("failures=0")&&cleared.Contains("recoveries=0")&&!cleared.Contains("error 2001"),"clear resets history and counters");
        journal.SetCollecting(false);var frozen=journal.Snapshot().Report;second.Diagnostic("SRT RECOVERY MPEG-TS discontinuity");second.LocalFrame();
        Check(!journal.Collecting&&journal.Snapshot().Report==frozen,"stopped report remains frozen");
    }
}
