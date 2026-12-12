using System.Text;
using QRCoder;
using SkiaSharp;

namespace KeePassXCCardPrint.Services;

internal static class ScannerSelfTests
{
    internal static string Report { get; private set; } = "";
    internal static int Run()
    {
        try
        {
            // Workspace states determine the single camera action independently of the UI theme.
            var workspaceCases=new (bool Camera,bool Network,bool Ended,NetworkCameraState State,bool Frozen,bool Pdf,bool Image,bool Text,ScannerWorkspaceState Expected,ScannerCameraCommand Command)[]
            {
                (false,false,false,NetworkCameraState.Stopped,false,false,false,false,ScannerWorkspaceState.Idle,ScannerCameraCommand.Start),
                (true,false,false,NetworkCameraState.Stopped,false,false,true,false,ScannerWorkspaceState.LocalLive,ScannerCameraCommand.Stop),
                (true,true,false,NetworkCameraState.Connecting,false,false,false,false,ScannerWorkspaceState.NetworkConnecting,ScannerCameraCommand.Cancel),
                (true,true,false,NetworkCameraState.Retrying,false,false,false,false,ScannerWorkspaceState.NetworkConnecting,ScannerCameraCommand.Cancel),
                (true,true,false,NetworkCameraState.Receiving,false,false,true,false,ScannerWorkspaceState.NetworkLive,ScannerCameraCommand.Stop),
                (true,true,true,NetworkCameraState.Authentication,false,false,false,false,ScannerWorkspaceState.NetworkFailed,ScannerCameraCommand.Retry),
                (true,true,true,NetworkCameraState.VideoDecodeFailed,true,false,true,false,ScannerWorkspaceState.NetworkFailed,ScannerCameraCommand.Retry),
                (true,true,false,NetworkCameraState.Receiving,true,false,true,false,ScannerWorkspaceState.Frozen,ScannerCameraCommand.Stop),
                (false,false,false,NetworkCameraState.Stopped,false,false,true,false,ScannerWorkspaceState.Image,ScannerCameraCommand.Start),
                (false,false,false,NetworkCameraState.Stopped,false,true,true,false,ScannerWorkspaceState.Pdf,ScannerCameraCommand.Start),
                (false,false,false,NetworkCameraState.Stopped,false,false,false,true,ScannerWorkspaceState.Text,ScannerCameraCommand.Start)
            };
            foreach(var c in workspaceCases)
            {
                var state=ScannerWorkspace.Resolve(c.Camera,c.Network,c.Ended,c.State,c.Frozen,c.Pdf,c.Image,c.Text);
                Require(state==c.Expected&&ScannerWorkspace.CameraCommand(state)==c.Command,"Scanner workspace action: "+c.Expected);
            }
            Require(ScannerWorkspace.InputActions(ScannerInputKind.Camera)==(true,false,false),"Camera-only input actions");
            Require(ScannerWorkspace.InputActions(ScannerInputKind.File)==(false,true,false),"File-only input actions");
            Require(ScannerWorkspace.InputActions(ScannerInputKind.Clipboard)==(false,false,true),"Clipboard-only input actions");
            // Transient failures stay in the retry lifecycle; permanent failures end it.
            foreach(var state in new[]{NetworkCameraState.Timeout,NetworkCameraState.Error})
                Require(NetworkCameraSource.ShouldReconnect(true,state)&&!NetworkCameraSource.ShouldReconnect(false,state),"Network retry policy: "+state);
            foreach(var state in new[]{NetworkCameraState.Authentication,NetworkCameraState.Certificate,NetworkCameraState.DecoderMissing,NetworkCameraState.SystemCodecMissing,NetworkCameraState.VideoInitializationFailed,NetworkCameraState.VideoDecodeFailed,NetworkCameraState.Unsupported})
                Require(!NetworkCameraSource.ShouldReconnect(true,state),"Terminal network failure: "+state);
            var sameNameCameras=new List<NetworkCameraProfile>{
                new(){Id="00000000000000000000000000000001",Name="Same",Address="https://127.0.0.1/demo"},
                new(){Id="00000000000000000000000000000002",Name="Same",Address="https://127.0.0.1/demo"}};
            var sameNameJson=System.Text.Json.JsonSerializer.Serialize(sameNameCameras,NetworkCameraJson.Default.ListNetworkCameraProfile);
            var roundTrip=System.Text.Json.JsonSerializer.Deserialize(sameNameJson,NetworkCameraJson.Default.ListNetworkCameraProfile)!;
            Require(roundTrip.Count==2&&roundTrip.All(p=>p.Validate(out _))&&roundTrip[0].Id!=roundTrip[1].Id,"Duplicate camera names and URLs retain distinct IDs");
            Require(roundTrip[0].DisplayName(roundTrip)!=roundTrip[1].DisplayName(roundTrip)&&roundTrip.All(p=>p.Name=="Same"),"Disambiguated display labels do not rename profiles");
            // RFC 6238, Appendix B: public test vectors, never a user's secret.
            string prefix = "otpauth:" + "//totp/Test?";
            using var totp = ScannerPayload.Parse(prefix + "secret=" + "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ" + "&digits=8");
            Require(totp.Kind == ScannerKind.Totp && totp.Code(59) == "94287082" && totp.Code(1111111109) == "07081804", "RFC 6238 SHA-1");
            using(var store=new ScannerResultStore())
            {
                using var copiedTotpPayload=totp.Copy();
                var saved=store.Remember(copiedTotpPayload,null,null)!;
                Require(ReferenceEquals(saved,store.Remember(copiedTotpPayload,null,null))&&store.Items.Count==1,"QR result deduplication");
                copiedTotpPayload.Dispose();
                Require(saved.Payload.Code(59)=="94287082","QR result survives source disposal");
                var bytes=saved.Payload.Bytes;var secret=saved.Payload.Secret;
                store.Remove(saved);
                Require(store.Items.Count==0&&bytes.All(b=>b==0)&&secret.All(b=>b==0),"QR removal clears owned buffers");
                for(int i=0;i<ScannerResultStore.MaxResults;i++)
                {
                    using var item=ScannerPayload.Parse("result "+i);
                    Require(store.Remember(item,null,null) is not null,"QR result capacity");
                }
                using var overflow=ScannerPayload.Parse("overflow");
                Require(store.Remember(overflow,null,null) is null,"QR result capacity does not evict existing items");
                store.Clear();Require(store.Items.Count==0,"QR list clear");
            }
            var presence=new ScannerRecognitionPresence();
            presence.Observe(["a"],true);presence.Suppress("a");
            for(int i=0;i<5;i++)presence.Observe([],false);
            Require(presence.IsSuppressed("a"),"Unconfirmed misses do not rearm QR");
            presence.Observe([],true);presence.Observe([],true);
            Require(presence.IsSuppressed("a"),"Transient misses do not rearm QR");
            presence.Observe(["a"],true);presence.Observe([],true);presence.Observe([],true);presence.Observe([],true);
            Require(!presence.IsSuppressed("a"),"Confirmed removal rearms QR");
            ScannerProtocolSelfTests.Run();
            using var invalid = ScannerPayload.Parse(prefix + "secret=" + "!!!");
            Require(invalid.Kind == ScannerKind.Invalid && !invalid.Allowed(true), "Invalid OTP must not become text");
            using var web = ScannerPayload.Parse("https://example.invalid/");
            Require(web.Kind == ScannerKind.Url && !web.Allowed(false) && web.Allowed(true), "Recognition filter");
            using var text = ScannerPayload.Parse("scanner self-test");
            Require(text.Kind == ScannerKind.Text && !text.Allowed(false), "Text classification");
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode("scanner self-test", QRCodeGenerator.ECCLevel.M);
            using var png = new PngByteQRCode(data);
            using var image = SKBitmap.Decode(png.GetGraphic(8)) ?? throw new InvalidOperationException();
            var hits = ScannerDecoder.Decode(image);
            try { Require(hits.Count == 1 && hits[0].Payload.Text == "scanner self-test", "QR round trip"); }
            finally { foreach (var hit in hits) hit.Dispose(); }
            // Inversion and faint print must exercise recovery, not just normal QR decoding.
            using var inverted = new SKBitmap(image.Width,image.Height);
            using var faint = new SKBitmap(image.Width,image.Height);
            for (int y=0;y<image.Height;y++) for (int x=0;x<image.Width;x++)
            {
                byte gray = (byte)(255-image.GetPixel(x,y).Red);
                inverted.SetPixel(x,y,new SKColor(gray,gray,gray));
                byte low = (byte)(160+image.GetPixel(x,y).Red*24/255);
                faint.SetPixel(x,y,new SKColor(low,low,low));
            }
            AssertRead(inverted,"scanner self-test","inverted QR");
            AssertRead(faint,"scanner self-test","low contrast QR");
            string denseText = string.Concat(Enumerable.Range(0,600).Select(i => (char)('a'+(i*17+i/26)%26)));
            using var denseData = generator.CreateQrCode(denseText,QRCodeGenerator.ECCLevel.M);
            using var densePng = new PngByteQRCode(denseData);
            using var dense = SKBitmap.Decode(densePng.GetGraphic(3)) ?? throw new InvalidOperationException();
            AssertRead(dense,denseText,"dense QR at 3 pixels/module");
            using var multi = new SKBitmap(image.Width+dense.Width+48,Math.Max(image.Height,dense.Height)+48);
            using (var canvas = new SKCanvas(multi))
            {
                canvas.Clear(SKColors.White);
                var sampling = new SKSamplingOptions(SKFilterMode.Nearest,SKMipmapMode.None);
                canvas.DrawBitmap(image,new SKRect(8,8,8+image.Width,8+image.Height),sampling);
                canvas.DrawBitmap(dense,new SKRect(image.Width+24,8,image.Width+24+dense.Width,8+dense.Height),sampling);
            }
            hits = ScannerDecoder.Decode(multi,ScannerSensitivity.Maximum,false,0,out var multiDiagnostics);
            try
            {
                Require(hits.Count == 2 && hits.Any(h=>h.Payload.Text==denseText) && hits.Any(h=>h.Payload.Text=="scanner self-test"),"multiple QR and deduplication");
                Require(multiDiagnostics.Complete && multiDiagnostics.Decoded==2 && multiDiagnostics.Located && multiDiagnostics.Attempts>0,"recognition diagnostics");
                Require(hits.All(h=>h.Quality is null||h.Quality.Decoded),"decoded hit quality never comes from an unrecognized candidate");
                if(multiDiagnostics.Qr is {Decoded:true})Require(hits.Any(h=>h.Quality is {Decoded:true}),"retain decoded QR measurements on individual hits");
            }
            finally { foreach(var hit in hits) hit.Dispose(); }
            hits=ScannerDecoder.Decode(multi,ScannerSensitivity.Fast,true,0,out var fastDiagnostics);
            try
            {
                Require(fastDiagnostics.Complete&&fastDiagnostics.Attempts==1,"fast uses one pass");
                Require(hits.Count==2&&hits.Any(h=>h.Payload.Text==denseText)&&hits.Any(h=>h.Payload.Text=="scanner self-test"),"fast retains multiple QR detection");
            }
            finally { foreach(var hit in hits)hit.Dispose(); }
            hits=ScannerDecoder.Decode(image,ScannerSensitivity.Adaptive,true,0,out var adaptiveDiagnostics);
            try {Require(hits.Count==1&&adaptiveDiagnostics.Attempts==1,"adaptive live success stops after first pass");}
            finally { foreach(var hit in hits)hit.Dispose(); }
            using var blank = new SKBitmap(320,240); blank.Erase(SKColors.White);
            hits=ScannerDecoder.Decode(blank,ScannerSensitivity.Fast,true,0,out var fastMiss);
            try {Require(hits.Count==0&&fastMiss.Attempts==1&&fastMiss.Complete,"fast miss does not escalate");}
            finally { foreach(var hit in hits)hit.Dispose(); }
            hits = ScannerDecoder.Decode(blank,ScannerSensitivity.Adaptive,false,0,out var emptyDiagnostics);
            try { Require(hits.Count==0 && !emptyDiagnostics.Located && emptyDiagnostics.Complete,"blank input diagnostics"); }
            finally { foreach(var hit in hits) hit.Dispose(); }
            // Quality diagnostics: no real camera needed, no saved images.
            var thumb = new byte[ScannerQualityMeter.SampleWidth*ScannerQualityMeter.SampleHeight];
            var nextThumb = new byte[thumb.Length];
            using var dark = new SKBitmap(320,240); dark.Erase(SKColors.Black);
            var darkQuality = ScannerQualityMeter.Measure(dark,thumb,[]);
            Require(darkQuality.Light==0 && darkQuality.Dark==1 && darkQuality.Detail==0 && darkQuality.Motion is null,"dark uniform frame");
            var stable = ScannerQualityMeter.Measure(dark,nextThumb,thumb);
            Require(stable.Motion==0,"unchanged frame");
            var clearQuality=ScannerQualityMeter.Measure(image,thumb,[]);
            var faintQuality=ScannerQualityMeter.Measure(faint,nextThumb,[]);
            Require(clearQuality.Detail>faintQuality.Detail && clearQuality.Score>faintQuality.Score,"quality ordering");
            var moved=ScannerQualityMeter.Measure(inverted,nextThumb,thumb);
            Require(moved.Motion>0,"inter-frame change");
            Array.Clear(thumb); Array.Clear(nextThumb);
            // Numerical telemetry and bounded rolling percentiles (nearest-rank).
            var window=new ScannerMetricWindow();
            for(int i=1;i<=100;i++)window.Add(i,i);
            Require(window.Percentile(.05)==5 && window.Percentile(.95)==95,"rolling percentiles");
            VideoLatencyClock.Verify();
            var median=new VideoDelayMedian();
            Require(median.Add(0,50,1,null,1,1)==(50d,1),"delay median first sample");
            median.Add(100,400,2,null,1,1);median.Add(200,49,1,null,1,1);
            Require(median.Add(300,51,2,null,1,1)==(51d,2),"delay median retains representative component");
            Require(median.Add(1400,80,1,null,1,1)==(80d,1),"delay median expires by time");
            Require(median.Add(1450,null,0,null,1,1)==((double?)null,0),"missing delay clears median");
            Require(median.Add(1500,120,2,null,1,1)==(120d,2),"no old delay after missing sample");
            Require(median.Add(1550,30,1,null,1,2)==(30d,1),"delay median resets on epoch change");
            window.Add(101,null);Require(window.Count==100,"unknown is not zero");
            window.Trim(30_101);Require(window.Count==0 && window.Percentile(.95) is null,"rolling expiry");
            foreach(int fps in new[]{30,60,120,240})
            {
                window.Clear();
                for(int i=0;i<fps*30;i++)window.Add(i*1000L/fps,i+1);
                Require(window.Count==fps*30&&window.Points()[0].Time==0,"full 30-second high-rate telemetry");
                Require(window.Percentile(.95)==(int)Math.Ceiling(fps*30*.95),"percentiles use raw samples");
                var plot=ScannerMetricWindow.PlotPoints(window.Points(),30_000,180);
                Require(plot.Length<=181&&plot.All(p=>!p.GapBefore),"dense graph is reduced without false gaps");
            }
            window.Clear();window.Add(1_000,2);window.Add(1_010,4);window.Add(10_000,6);
            var broken=ScannerMetricWindow.PlotPoints(window.Points(),10_000,100);
            Require(broken.Length==2&&broken[0].Value==3&&broken[1].GapBefore&&broken[1].Value==6,"missing time is not averaged into samples");
            Require(window.Recent(14_000)&&!window.Recent(14_001),"stale live reading expires");
            var hoverPoints=window.Points();
            Require(ScannerMetricWindow.PickSample(hoverPoints,10_000,1_010,100)?.Value==4,"hover uses the original sample, not the plot average");
            Require(ScannerMetricWindow.PickSample(hoverPoints,10_000,5_000,100) is null,"hover over a missing interval is unknown");
            Require(ScannerMetricWindow.PickSample(hoverPoints,10_000,0,100) is null,"hover before the first sample is unknown");
            Require(ScannerMetricWindow.PickSample(hoverPoints,12_000,12_000,100) is null,"hover after the last sample is unknown");
            Require(ScannerMetricWindow.PickSample([],10_000,10_000,100) is null,"empty hover history is unknown");
            Require(ScannerMetricWindow.PickSample(hoverPoints,10_000,1_008,100)?.Value==4,"hover selects the nearest timestamp");
            window.Add(11_000,9);
            Require(ScannerMetricWindow.PickSample(hoverPoints,10_000,10_000,100)?.Value==6,"hover snapshot is independent of new measurements");
            window.Clear();for(int i=0;i<ScannerMetricWindow.MaxSamples+1;i++)window.Add(i,1);
            Require(window.Count==ScannerMetricWindow.MaxSamples,"telemetry emergency memory bound");
            long ticks=System.Diagnostics.Stopwatch.Frequency/1000;
            Require(Math.Abs(ScannerPreviewTiming.Milliseconds(100,100+ticks)-1)<.01,"high-resolution preview timing");
            // Manual crop must exclude the other QR and report original-image geometry.
            var roi=new ScannerSearchRegion(0,0,(float)(image.Width+16)/multi.Width,1);
            hits=ScannerDecoder.Decode(multi,ScannerSensitivity.Maximum,false,0,out var roiDiagnostics,selection:roi);
            try
            {
                Require(hits.Count==1&&hits[0].Payload.Text=="scanner self-test","manual search area excludes other QR");
                Require(roiDiagnostics.SelectedArea is not null,"selected area quality");
                Require(roiDiagnostics.Qr is { ModulePixels:>6 and <10, Contrast:>100 },"module estimate in original pixels");
            }
            finally { foreach(var hit in hits)hit.Dispose(); }
            // Record the empirical boundary, rather than asserting that every blurred QR must decode.
            var sweep=new List<string>();
            for(int ppm=1;ppm<=5;ppm++)
            {
                using var clean=SKBitmap.Decode(densePng.GetGraphic(ppm))??throw new InvalidOperationException();
                using var blurred=new SKBitmap(clean.Width,clean.Height);
                for(int y=0;y<clean.Height;y++)for(int x=0;x<clean.Width;x++)
                {
                    int sum=0;
                    for(int dy=-1;dy<=1;dy++)for(int dx=-1;dx<=1;dx++)
                        sum+=clean.GetPixel(Math.Clamp(x+dx,0,clean.Width-1),Math.Clamp(y+dy,0,clean.Height-1)).Red*(dx==0?2:1)*(dy==0?2:1);
                    byte c=(byte)(sum/16);blurred.SetPixel(x,y,new SKColor(c,c,c));
                }
                bool Read(SKBitmap candidate)
                {
                    var found=ScannerDecoder.Decode(candidate,ScannerSensitivity.Adaptive,false,0,out _);
                    try {Require(found.All(h=>h.Payload.Text==denseText),"density sweep payload integrity");return found.Count>0;}
                    finally{foreach(var hit in found)hit.Dispose();}
                }
                bool raw=Read(clean),soft=Read(blurred);
                if(ppm>=4)Require(raw,"clean density sweep >=4 px/module");
                sweep.Add($"{ppm}px: clean={(raw?1:0)}, blur={(soft?1:0)}");
            }
            // Network source contract: profile policy, split JPEG/MJPEG and concatenated PNGs.
            var profile=new NetworkCameraProfile{Name="Synthetic",Address="rtsp://127.0.0.1:8554/demo"};
            Require(profile.Engine=="avformat"&&profile.UsesFfmpeg,"legacy RTSP uses libavformat");
            var srt=new NetworkCameraProfile{Name="SRT",Address="srt://127.0.0.1:9000",Engine="srt"};
            Require(srt.Validate(out _)&&!srt.SrtEncrypted&&srt.UsesFfmpeg&&srt.UsesNativeVideoDecoder,"legacy SRT uses libavformat");
            Require(srt.TimeoutSeconds==10&&srt.LossTimeoutSeconds==3&&srt.PacketTimeoutMs==3000&&srt.PictureTimeoutMs==5000&&srt.InitialPacketTimeoutMs==10000&&srt.InitialPictureTimeoutMs==10000,"separate camera deadlines");
            srt.SrtLatencyMs=4000;Require(srt.PacketTimeoutMs==9000&&srt.PictureTimeoutMs==11000,"SRT latency-aware deadlines");srt.SrtLatencyMs=500;
            srt.LossTimeoutSeconds=2;Require(!srt.Validate(out _),"invalid stream loss timeout rejected");srt.LossTimeoutSeconds=3;
            srt.SrtPassphrase="synthetic-password";Require(srt.Validate(out _)&&srt.SrtEncrypted,"SRT encrypted caller");
            srt.Engine="ffmpeg";Require(!srt.Validate(out _),"Retired CLI rejected");
            srt.Engine="avformat";Require(srt.Validate(out _)&&srt.UsesFfmpeg&&srt.UsesNativeVideoDecoder,"AVFormat encrypted SRT caller");
            srt.SrtPassphrase="";Require(srt.Validate(out _)&&srt.UsesFfmpeg&&!srt.SrtEncrypted,"AVFormat plaintext SRT caller");
            srt.SrtPassphrase="synthetic-password";srt.Engine="srt";
            Require(LiveVideoTiming.PreviewFresh(1000,1500)&&!LiveVideoTiming.PreviewFresh(1000,1501)&&!LiveVideoTiming.PreviewFresh(1000,999),"Preview monotonic freshness boundary");
            Require(LiveVideoTiming.ScanFresh(1000,1300)&&!LiveVideoTiming.ScanFresh(1000,1301),"Recognition candidate freshness boundary");
            Require(!LiveVideoTiming.ScanReady(1,1000,1100,false)&&LiveVideoTiming.ScanReady(3,1000,1100,false)&&LiveVideoTiming.ScanReady(2,1000,1200,false)&&LiveVideoTiming.ScanReady(1,1000,1000,true),"Recognition burst and sparse input");
            Require(LiveVideoTiming.CompressedFresh(1000,1750)&&!LiveVideoTiming.CompressedFresh(1000,1751),"Compressed queue freshness boundary");
            Require(srt.Fps==0&&srt.OutputFps(5)==5&&srt.Validate(out _),"automatic FPS default");
            Require(LiveVideoTiming.OutputDue(srt,1000,1000)&&LiveVideoTiming.OutputDue(srt,1000,1001),"auto output has no artificial delay");
            srt.Fps=30;Require(srt.Validate(out _)&&!LiveVideoTiming.OutputDue(srt,1000,1032)&&LiveVideoTiming.OutputDue(srt,1000,1033)&&LiveVideoTiming.OutputDue(srt,1000,1034),"explicit output cap (quantized 30 FPS)");
            srt.Fps=25;Require(!LiveVideoTiming.OutputDue(srt,1000,1039)&&LiveVideoTiming.OutputDue(srt,1000,1040),"exact 25 FPS boundary");
            srt.Fps=5;Require(!LiveVideoTiming.OutputDue(srt,1000,1199)&&LiveVideoTiming.OutputDue(srt,1000,1200),"exact 5 FPS boundary");
            for(int fps=1;fps<=30;fps++)
            {
                srt.Fps=fps;long interval=1000/fps;
                Require(srt.Validate(out _)&&LiveVideoTiming.OutputDue(srt,-1,1000)&&!LiveVideoTiming.OutputDue(srt,1000,999)&&!LiveVideoTiming.OutputDue(srt,1000,1000)&&
                    !LiveVideoTiming.OutputDue(srt,1000,1000+interval-1)&&LiveVideoTiming.OutputDue(srt,1000,1000+interval)&&LiveVideoTiming.OutputDue(srt,1000,1001+interval),"manual FPS boundary");
            }
            srt.Fps=31;Require(!srt.Validate(out _),"FPS upper bound");srt.Fps=0;
            VerifySynthetic("VideoStreamJournal",VideoStreamJournalSelfTests.Run);
            srt.SrtPassphrase="short";Require(!srt.Validate(out _),"SRT rejects short password");
            foreach(string engineId in new[]{"srt"})
            {
                srt.Engine=engineId;
                foreach(int count in new[]{0,9,10,64,65,80,81})
                {
                    srt.SrtPassphrase=new string('x',count);
                    bool expected=count==0||count is >=10 and <=80;
                    Require(srt.Validate(out _)==expected,"SRT passphrase boundary: "+engineId+" / "+count);
                }
                srt.SrtPassphrase=new string('я',40);Require(srt.Validate(out _),"SRT 80 UTF-8 bytes");
                srt.SrtPassphrase=new string('я',41);Require(!srt.Validate(out _),"SRT rejects 82 UTF-8 bytes");
                srt.SrtPassphrase="0123456789\u0000";Require(!srt.Validate(out _),"SRT rejects embedded NUL");
                srt.SrtPassphrase="0123456789\ud800";Require(!srt.Validate(out _),"SRT rejects invalid Unicode");
            }
            Require(NetworkCameraProfile.CheckSrtPassphrase("12345678",out int srtBytes)==NetworkCameraProfile.SrtPassphraseIssue.TooShort&&srtBytes==8,"SRT exact length diagnostic");
            Require(NetworkCameraProfile.CheckSrtPassphrase(new string('x',81),out srtBytes)==NetworkCameraProfile.SrtPassphraseIssue.TooLong&&srtBytes==81,"SRT exact maximum diagnostic");
            Require(NetworkCameraProfile.ValidSrtEndpoint(new Uri("srt://127.0.0.1:9000")),"SRT valid endpoint");
            foreach(string address in new[]{"srt://127.0.0.1","srt://127.0.0.1:0","srt://127.0.0.1:9000?mode=listener","srt://user@127.0.0.1:9000","srt://127.0.0.1:9000/path","srt://127.0.0.1:9000#fragment"})
                Require(!NetworkCameraProfile.ValidSrtEndpoint(new Uri(address)),"SRT rejects invalid endpoint");
            srt.SrtPassphrase="";
            srt.Address="srt://127.0.0.1:9000?enforced_encryption=0";Require(!srt.Validate(out _),"SRT rejects URL option override");
            srt.Address="srt://127.0.0.1";Require(!srt.Validate(out _),"SRT explicit port");
            srt.Address="srt://127.0.0.1:9000";srt.SrtLatencyMs=0;Require(!srt.Validate(out _),"SRT latency limits");
            srt.SrtLatencyMs=500;srt.Engine="sharp";Require(!srt.Validate(out _),"SRT rejects RTSP engine");
            srt.Engine="srt";srt.Address="rtsp://127.0.0.1:9000";srt.AllowPlaintext=true;Require(!srt.Validate(out _),"RTSP rejects SRT engine");
            VerifySynthetic("Camera shutdown",CameraShutdown.Verify);
            VerifySynthetic("Pixel operations",LivePixelOps.Verify);
            VerifySynthetic("Video timestamps",VideoTimestampUnwrapper.Verify);
            VerifySynthetic("Video governor",NativeVideoGovernor.Verify);
            VerifySynthetic("Access unit info",VideoAccessUnitInfo.Verify);
            VerifySynthetic("FFmpeg frame ABI",AvCodecVideoDecoder.VerifyLayout);
            VerifySynthetic("FFmpeg input ABI",AvFormatNetworkCameraSource.VerifyLayout);
            using(var ownedQueue=new VideoAccessUnitQueue())
            {
                byte[] owned=[0,0,1,0x65,0x11];
                ownedQueue.Offer("H264",owned,0,0,true,takeOwnership:true);
                using(var unit=ownedQueue.Take(0,CancellationToken.None))Require(unit is not null&&ReferenceEquals(unit.Bytes,owned),"AVFormat transfers compressed packet ownership");
                Require(owned.All(b=>b==0),"AVFormat clears owned packet on disposal");
                ownedQueue.Gap();byte[] dropped=[0,0,1,0x41,0x11];
                ownedQueue.Offer("H264",dropped,0,0,false,takeOwnership:true);
                Require(dropped.All(b=>b==0),"AVFormat clears rejected packet");
            }
            VerifySynthetic("FFmpeg comparison",FfmpegComparison.Verify);
            VerifySynthetic("FFmpeg runtime",FfmpegRuntime.Verify);
            VerifySynthetic("FFmpeg device ABI",AvCodecD3D11.Verify);
            VerifySynthetic("GPU readback",AvCodecVideoDecoder.VerifyGpuPipeline);
            VerifySynthetic("D3D11 staging",AvCodecVideoDecoder.VerifyStaging);
            VerifySynthetic("Live video setup",LiveVideoSetup.Verify);
            VerifySynthetic("Video SPS",VideoStreamFormat.Verify);
            VerifySynthetic("Video bitmap and luma",VideoBitmapBuffer.Verify);
            using(var wakeQueue=new VideoAccessUnitQueue())
            {
                wakeQueue.Offer("H264",new byte[]{0,0,0,1,0x65,0x80},0,Environment.TickCount64,true);
                wakeQueue.WakeConsumer();
                Require(wakeQueue.Take(0,CancellationToken.None) is null,"color wake does not consume compressed AU");
                using var wokenUnit=wakeQueue.Take(0,CancellationToken.None);
                Require(wokenUnit is not null&&wakeQueue.IsCurrent(wokenUnit.Epoch),"color wake preserves queued AU and epoch");
                wakeQueue.WakeConsumer();
                Require(wakeQueue.Take(0,CancellationToken.None) is null,"color wake latched before wait");
            }
            Require(!profile.Validate(out _),"plaintext camera requires opt-in");
            profile.AllowPlaintext=true;Require(profile.Validate(out _),"explicit plaintext camera");
            profile.RtspUdp=true;Require(profile.Validate(out _),"plaintext RTSP UDP");
            profile.Address="rtsps://127.0.0.1:322/demo";Require(!profile.Validate(out _),"RTSPS rejects UDP");
            profile.RtspUdp=false;Require(profile.Validate(out _),"RTSPS TCP");
            profile.Pin=new string('A',64);Require(profile.Validate(out _)&&profile.UsesFfmpeg,"legacy RTSPS fingerprint retained for enrollment");
            var avformatProfile=new NetworkCameraProfile{Name="AVFormat",Address="rtsp://127.0.0.1/demo",Engine="avformat",AllowPlaintext=true};
            Require(avformatProfile.Validate(out _)&&avformatProfile.UsesNativeVideoDecoder,"AVFormat RTSP");
            avformatProfile.Address="https://127.0.0.1/demo";avformatProfile.Pin=new string('A',64);avformatProfile.AllowPlaintext=false;
            Require(avformatProfile.Validate(out _)&&avformatProfile.UsesFfmpeg,"AVFormat HTTPS legacy fingerprint retained");
            avformatProfile.Pin="";Require(avformatProfile.Validate(out _),"AVFormat HTTPS system trust");
            avformatProfile.Address="rtsps://127.0.0.1:322/demo";Require(avformatProfile.Validate(out _)&&avformatProfile.UsesFfmpeg,"AVFormat RTSPS system trust");
            avformatProfile.Address="https://127.0.0.1/demo";avformatProfile.WebRtc=true;Require(!avformatProfile.Validate(out _),"AVFormat cannot replace WebRTC signaling");
            avformatProfile.Engine="sharp";Require(!avformatProfile.Validate(out _)&&!avformatProfile.UsesFfmpeg,"Retired WebRTC profile never opens as HTTPS");
            profile.Engine="ffmpeg";Require(!profile.Validate(out _),"FFmpeg cannot silently discard RTSPS pin");
            profile.Pin="";profile.AllowPlaintext=false;Require(!profile.Validate(out _),"FFmpeg unverified transport requires explicit consent");
            profile.AllowPlaintext=true;Require(!profile.Validate(out _),"Retired CLI rejected even with consent");profile.Engine="sharp";
            var annex=VideoNalUnits.Assemble("H264",[new byte[]{0x65,0x11}],[new byte[]{0x67,0x22}]);
            Require(annex.SequenceEqual(new byte[]{0,0,0,1,0x67,0x22,0,0,0,1,0x65,0x11}),"Annex B keyframe with SDP parameter sets");
            var alreadyPrefixed=VideoNalUnits.Assemble("H264",[new byte[]{0,0,0,1,0x65,0x11}],[new byte[]{0,0,1,0x67,0x22}]);
            Require(alreadyPrefixed.SequenceEqual(annex),"Annex B segment is not prefixed twice");
            var inBand=VideoNalUnits.Assemble("H265",[new byte[]{0,0,0,1,0x42,1,0x21},new byte[]{0,0,1,0x26,1,0x22}],[new byte[]{0x40,1,0x11},new byte[]{0x42,1,0x99},new byte[]{0x44,1,0x33}]);
            var nals=AnnexBUnits.Split(inBand);
            Require(nals.Count==4&&nals.Select(n=>VideoNalUnits.NalType(n,true)).SequenceEqual(new[]{32,33,34,19})&&nals[1].Span[2]==0x21,"HEVC in-band parameter precedence and canonical order");
            Require(AdaptiveVideoDecoder.Inspect(inBand,true).Key,"prefixed HEVC keyframe detection");
            Require(VideoDecoderManager.Candidates().All(c=>c.IsAvCodec),"FFmpeg-only inventory");
            Require(VideoDecoderManager.ValidId("libavcodec")&&!VideoDecoderManager.ValidId("auto")&&!VideoDecoderManager.ValidId("mf-gpu-0-1234"),"only current decoder IDs accepted");
            Require(ScannerDashboard.TableColumns(479)==1&&ScannerDashboard.TableColumns(480)==2&&ScannerDashboard.TableColumns(720)==3,"responsive measurement columns");
            Require(ScannerDashboard.CardLayout(0)==(1,8)&&ScannerDashboard.CardLayout(196)==(1,8)&&ScannerDashboard.CardLayout(197)==(2,8)&&
                ScannerDashboard.CardLayout(398)==(2,8)&&ScannerDashboard.CardLayout(399)==(4,8)&&ScannerDashboard.CardLayout(802)==(4,8)&&
                ScannerDashboard.CardLayout(803)==(8,8)&&ScannerDashboard.CardLayout(840)==(8,8)&&ScannerDashboard.CardLayout(1000)==(8,8),"compact responsive card rows in DIPs");
            ScannerDashboard.VerifyStableLayout();
            foreach(int width in new[]{220,400,480,720,1000})foreach(int count in Enumerable.Range(0,39))
            {
                var compact=ScannerDashboard.MeasurementLayout(width,count,false);
                var all=ScannerDashboard.MeasurementLayout(width,count,true);
                Require(compact==all&&all.Count==count&&all.Columns==Math.Min(ScannerDashboard.TableColumns(width),Math.Max(1,count)),"stable measurement grid without discarded metrics");
            }
            var screenLimit=DialogScreenPolicy.ClientLimit(new Avalonia.PixelRect(-1920,0,1920,1040),1.25,new Avalonia.Size(16,40));
            Require(screenLimit.Width==1504&&screenLimit.Height==776,"dialog bounds in target-monitor DIPs");
            Require(!NetworkCameraProfile.ConsentScopeChanged("rtsp://127.0.0.1/demo","sharp","rtsp://127.0.0.1/demo","ffmpeg"),"same plaintext endpoint retains consent");
            Require(NetworkCameraProfile.ConsentScopeChanged("rtsps://127.0.0.1/demo","sharp","rtsps://127.0.0.1/demo","ffmpeg"),"changed TLS trust requires consent");
            Require(NetworkCameraProfile.ConsentScopeChanged("rtsp://127.0.0.1/demo","sharp","rtsp://127.0.0.2/demo","sharp"),"changed endpoint requires consent");
            var delta=VideoNalUnits.Assemble("H264",[new byte[]{0x41,0x22}],[new byte[]{0x67}]);
            Require(delta.SequenceEqual(new byte[]{0,0,0,1,0x41,0x22}),"Annex B predictive frame without repeated parameter sets");
            // Construct synthetic user-info at runtime so the repository privacy guard
            // does not mistake a deliberately invalid test URL for leaked credentials.
            var credentialUri=new UriBuilder("https://127.0.0.1/demo")
                { UserName="TEST_user", Password="TEST_password" }.Uri;
            Require(!string.IsNullOrEmpty(credentialUri.UserInfo),"synthetic URL contains user-info");
            profile.Address=credentialUri.AbsoluteUri;Require(!profile.Validate(out _),"embedded credentials rejected");
            profile.Address="https://127.0.0.1/demo";profile.Pin="00";Require(!profile.Validate(out _),"malformed pin rejected");
            using(var rsa=System.Security.Cryptography.RSA.Create(2048))
            {
                var request=new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=Synthetic",rsa,System.Security.Cryptography.HashAlgorithmName.SHA256,System.Security.Cryptography.RSASignaturePadding.Pkcs1);
                var san=new System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder();san.AddIpAddress(System.Net.IPAddress.Loopback);request.CertificateExtensions.Add(san.Build());
                using var cert=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddDays(1));
                var fingerprint=cert.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256);
                Require(NetworkCameraSource.CertificateMatches(cert,fingerprint,System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors),"explicit exact HTTPS pin");
                Require(!NetworkCameraSource.CertificateMatches(cert,new string('0',64),System.Net.Security.SslPolicyErrors.None),"changed pin fails even if PKI succeeds");
                Require(!NetworkCameraSource.CertificateMatches(cert,"",System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors),"untrusted certificate rejected by default");
            }
            using(var sk=SKImage.FromBitmap(image))
            using(var jpg=sk.Encode(SKEncodedImageFormat.Jpeg,95))
            {
                if(NetworkFfmpegManager.IsReady)
                {
                    using var decoder=new AdaptiveVideoDecoder();
                    using var picture=decoder.Decode("MJPEG",jpg.ToArray(),0,true,demuxShape:(image.Width,image.Height,8));
                    Require(picture is not null&&picture.Width==image.Width&&picture.Height==image.Height,"Shared native MJPEG decoder");
                }
            }
            using(var lease=new ScannerPixels(new SKBitmap(2,2)))
            {
                lease.Bitmap.Erase(SKColors.Red);using var retained=lease.Share();lease.Dispose();
                Require(retained.Bitmap.GetPixel(0,0)==SKColors.Red,"shared frame lease survives producer release");
            }
            // FFmpeg is optional in the build environment; validate fixed CPU decode fixtures.
            if(NetworkFfmpegManager.IsReady)
                FfmpegRuntime.Validate(NetworkFfmpegManager.RuntimeDirectory);
            // Exercise the actual packaged native PDF library and decoder on synthetic data.
            using var output = new MemoryStream();
            using (var pdf = SKDocument.CreatePdf(output) ?? throw new InvalidOperationException())
            {
                var page = pdf.BeginPage(288,288); page.Clear(SKColors.White);
                page.DrawBitmap(image, new SKRect(30,30,258,258), new SKSamplingOptions(SKFilterMode.Nearest, SKMipmapMode.None)); pdf.EndPage(); pdf.Close();
            }
            using var input = new ScannerPdf(output.ToArray());
            Require(input.Count == 1, "PDF page count");
            using var pageImage = input.Render(0);
            hits = ScannerDecoder.Decode(pageImage);
            try { Require(hits.Count == 1 && hits[0].Payload.Text == "scanner self-test", "PDF QR round trip"); }
            finally { foreach (var hit in hits) hit.Dispose(); }
            Report = "PASS: TOTP, recognition filter, QR round trip, inversion, faint and dense QR, multiple QR, diagnostics, camera quality metrics, PDF QR round trip, rolling statistics, ROI, geometry, network profile policy, TLS pinning, engine selection, RTP access-unit assembly, image framing, FFmpeg-only decoder inventory. Density sweep: " + string.Join("; ",sweep);
            return 0;
        }
        catch (Exception e) { Report = "FAIL: " + e.GetType().Name + ": " + (e is InvalidOperationException ? e.Message : "scanner test error"); return 1; }
    }
    // Only named synthetic checks expose their assertion text. Do not unmask
    // arbitrary exceptions from real camera, filesystem or external runtime IO.
    private static void VerifySynthetic(string name,Action verify)
    {
        try{verify();}
        catch(Exception ex) when(ex is InvalidDataException or InvalidOperationException)
        {throw new InvalidOperationException(name+": "+ex.Message);}
        catch(Exception ex){throw new InvalidOperationException(name+": "+ex.GetType().Name);}
    }
    private static void AssertRead(SKBitmap bitmap,string expected,string name)
    {
        var hits = ScannerDecoder.Decode(bitmap,ScannerSensitivity.Maximum,false,0,out var diagnostics);
        try { Require(hits.Count==1 && hits[0].Payload.Text==expected && diagnostics.Located && diagnostics.Complete,name); }
        finally { foreach(var hit in hits) hit.Dispose(); }
    }
    private static void Require(bool condition, string name)
    { if (!condition) throw new InvalidOperationException(name); }
}
