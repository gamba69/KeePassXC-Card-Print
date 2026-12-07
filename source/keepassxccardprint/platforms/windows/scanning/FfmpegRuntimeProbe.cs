using System.Diagnostics;
using System.Text;
using SkiaSharp;

namespace KeePassXCCardPrint.Services;

// Run native tests only in a short-lived child of the published application.
// A bad mandatory software/ABI test blocks activation; an optional GPU test
// (including a hung or crashing driver) is reported separately as a warning.
internal static class FfmpegRuntimeProbe
{
    private const string JpegFixture="/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAMCAgMCAgMDAwMEAwMEBQgFBQQEBQoHBwYIDAoMDAsKCwsNDhIQDQ4RDgsLEBYQERMUFRUVDA8XGBYUGBIUFRT/2wBDAQMEBAUEBQkFBQkUDQsNFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBT/wAARCAFwAoADASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwD8/wCiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooA/oAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKAP5/wCiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooA/oAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKAP5/wCiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooA/oAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKAP5/wCiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooA/oAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKAP5/wCiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooA/oAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKAP5/wCiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooA/oAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKAP5/wCiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooA/oAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKAP5/wCiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooA/oAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKAP5/wCiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooA/oAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKAP5/wCiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooA/oAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKAP5/wCiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooA/oAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKAP5/wCiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooA/oAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKAP5/wCiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooA/oAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKAP5/wCiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooA/oAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKAP5/wCiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooA/oAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKAP5/wCiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooA/oAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKAP5/wCiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooA/oAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKAP5/wCiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooA/oAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKAP5/wCiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooA/oAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKAP5/wCiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooA/oAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKAP5/wCiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooA/oAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKAP5/wCiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooA/oAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKAP5/wCiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooA/oAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKAP/2Q==";
    private static IEnumerable<(string Codec,string Label,string[] Units,int Profile)> Fixtures()
    {
        yield return ("H264","H.264",DecoderProbeFixtures.H264,0);
        yield return ("H265","HEVC Main",DecoderProbeFixtures.Main8,1);
        yield return ("H265","HEVC Main10",DecoderProbeFixtures.Main10,2);
        yield return ("MJPEG","MJPEG",Enumerable.Repeat(JpegFixture,12).ToArray(),0);
    }
    private static void Decode(VideoDecoderCandidate candidate,string mode,string codec,string[] units,int profile)
    {
        // Staging is implemented in the asynchronous color worker, never in
        // synchronous Decode. A synchronous transfer cannot prove staging works.
        bool staging=mode=="staging";
        using var signal=new AutoResetEvent(false);
        using var decoder=new DecoderBackend(candidate,candidate.Hardware?null:new AvCodecThreadTuning.Plan(1,2,1));
        decoder.PreferReadback(mode);int pictures=0;bool contrast=false;
        for(int i=0;i<units.Length;i++)
        {
            var bytes=Convert.FromBase64String(units[i]);
            var image=decoder.Decode(codec,bytes,(i+1)*400000L,true,profile,deferredColor:staging,colorReady:()=>{signal.Set();});
            if(staging&&decoder.DecodedPictures is >0)
            {
                long deadline=Environment.TickCount64+1800;
                while((image=decoder.TakeReadyColor()) is null&&Environment.TickCount64<deadline)signal.WaitOne(20);
                if(image is null)throw new InvalidDataException("D3D11 staging produced no completed picture");
            }
            if(image is null)continue;
            try
            {
                if(image.Width!=DecoderProbeFixtures.Width||image.Height!=DecoderProbeFixtures.Height)throw new InvalidDataException("Decoded dimensions");
                var a=image.GetPixel(image.Width/4,image.Height/2);var b=image.GetPixel(3*image.Width/4,image.Height/2);
                if(a.Alpha!=255||b.Alpha!=255)throw new InvalidDataException("Decoded BGRA alpha");
                if(codec=="MJPEG"&&(a.Red>64||b.Red<192))throw new InvalidDataException("JPEG color/range fixture");
                contrast|=Math.Abs((int)a.Red-b.Red)>40;pictures++;
            }
            finally{ScannerPixels.ClearAndDispose(image);}
        }
        if(pictures<2||!contrast)throw new InvalidDataException("Insufficient decoded or converted fixture pictures");
        if(decoder.LiveReadback!=mode)throw new InvalidDataException("Readback mode changed: "+decoder.LiveReadback);
    }
    internal static int Run(string[] args)
    {
        if(args.Length!=4||!OperatingSystem.IsWindows()||IntPtr.Size!=8)return 2;
        string directory=Path.GetFullPath(args[1]),output=Path.GetFullPath(args[2]),candidateId=args[3];
        var report=new StringBuilder();bool core=candidateId=="core";
        try
        {
            FfmpegRuntime.ValidationDirectory=directory;
            if(candidateId=="inventory")
            {
                var inspected=FfmpegRuntime.InspectInstalled(CancellationToken.None);
                File.WriteAllText(output,inspected.Report);return inspected.Status=="ok"?0:1;
            }
            if(core)
            {
                FfmpegRuntime.Validate(directory);
                var cpu=new VideoDecoderCandidate("libavcodec","CPU / FFmpeg",0,-1,false);
                foreach(var (codec,label,units,profile) in Fixtures())
                {
                    Decode(cpu,"native",codec,units,profile);report.AppendLine("PASS: CPU / "+label+" / BGRA");
                    report.AppendLine(FfmpegComparison.Line("cpu/"+label,"CPU / "+label,"pass"));
                }
                using var runtime=FfmpegRuntime.OpenInstalled();
                foreach(var entry in VideoHardwareRegistry.Interfaces.Where(e=>e.Implemented))
                foreach(string codec in new[]{"h264","hevc","mjpeg"})
                {
                    if(codec=="mjpeg"&&!LiveVideoSetup.JpegHardware(entry))continue;
                    var issue=runtime.CompatibilityIssue(codec,entry);
                    report.AppendLine(issue is null?"REGISTERED: "+entry.Key+" / "+codec:"WARN: "+entry.Key+" / "+codec+" / "+issue);
                    report.AppendLine(FfmpegComparison.Line("registration/"+entry.Key+"/"+codec,"Registration / "+entry.Label+" / "+codec,issue is null?"pass":"fail",issue??""));
                }
            }
            else
            {
                var candidate=VideoDecoderManager.Candidates().FirstOrDefault(c=>c.Id==candidateId&&c.Hardware&&c.IsAvCodec)??throw new InvalidDataException("Unknown GPU candidate.");
                foreach(var (codec,label,units,profile) in Fixtures())
                {
                    if(codec=="MJPEG"&&!LiveVideoSetup.JpegHardware(candidate.Interface))continue;
                    foreach(var mode in candidate.Interface!.Readbacks().Where(candidate.Interface!.CanTest))
                    {
                        string prefix=candidate.Label+" / "+label+" / "+mode;
                        string key="decode/"+candidate.Id+"/"+label+"/"+mode;
                        try{Decode(candidate,mode,codec,units,profile);report.AppendLine("PASS: "+prefix);report.AppendLine(FfmpegComparison.Line(key,prefix,"pass"));}
                        catch(NetworkCameraException ex){report.AppendLine("WARN: "+prefix+" / "+ex.Detail);report.AppendLine(FfmpegComparison.Line(key,prefix,"fail",ex.Detail));}
                        catch(Exception ex){string reason=ex.GetType().Name+" / "+ex.Message;report.AppendLine("WARN: "+prefix+" / "+reason);report.AppendLine(FfmpegComparison.Line(key,prefix,"fail",reason));}
                        // Save complete checks incrementally: a later driver
                        // crash must not discard previously established evidence.
                        File.WriteAllText(output,report.ToString());
                    }
                }
            }
            File.WriteAllText(output,report.ToString());return 0;
        }
        catch(Exception ex)
        {
            try{report.AppendLine((core?"FAIL: ":"WARN: ")+ex.GetType().Name+" / "+ex.Message);File.WriteAllText(output,report.ToString());}catch{}
            return 1;
        }
        finally{FfmpegRuntime.ValidationDirectory=null;}
    }
    private static async Task<(bool Passed,string Report)> Worker(string directory,string candidate,CancellationToken ct)
    {
        string output=Path.Combine(Path.GetTempPath(),"kpc-ffmpeg-"+Guid.NewGuid().ToString("N")+".txt");
        try
        {
            var start=new ProcessStartInfo(Environment.ProcessPath??throw new IOException("Application executable unavailable.")){UseShellExecute=false,CreateNoWindow=true};
            start.ArgumentList.Add("--verify-ffmpeg-runtime");start.ArgumentList.Add(directory);start.ArgumentList.Add(output);start.ArgumentList.Add(candidate);
            using var process=Process.Start(start)??throw new IOException("FFmpeg validation worker unavailable.");
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(candidate is "core" or "inventory"?60:45));
            string ReadReport()=>File.Exists(output)&&new FileInfo(output).Length<=512_000?File.ReadAllText(output):"No worker report";
            using var kill=timeout.Token.Register(()=>{try{if(!process.HasExited)process.Kill(true);}catch{}});
            try{await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);}
            catch(OperationCanceledException) when(!ct.IsCancellationRequested)
            {try{await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);}catch{}return (false,ReadReport()+"\nWorker timeout: "+candidate);}
            finally
            {
                // Do not let a canceled worker retain DLL handles while the
                // installer removes or renames the candidate directory.
                if(timeout.IsCancellationRequested)try{await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);}catch{}
            }
            string report=ReadReport();
            return (process.ExitCode==0,report+(process.ExitCode==0?"":"\nWorker exit 0x"+process.ExitCode.ToString("X8")));
        }
        finally{try{File.Delete(output);}catch{}}
    }
    internal static async Task<(string Status,string Report)> InspectInstalledAsync(CancellationToken ct)
    {
        using var lease=NetworkFfmpegManager.AcquireRuntime();
        var result=await Worker(NetworkFfmpegManager.RuntimeDirectory,"inventory",ct).ConfigureAwait(false);
        return (result.Passed?"ok":"error",result.Report);
    }
    internal static async Task<string> ValidateCoreAsync(string directory,CancellationToken ct)
    {
        var result=await Worker(directory,"core",ct).ConfigureAwait(false);
        var checks=FfmpegComparison.Checks(result.Report);
        if(!result.Passed||Fixtures().Any(f=>!checks.TryGetValue("cpu/"+f.Label,out var row)||row.State!="pass"))
            throw new InvalidDataException("Incomplete mandatory FFmpeg validation: "+result.Report);
        return result.Report;
    }
    internal static async Task<(bool Warnings,string Report)> ValidateHardwareAsync(string directory,CancellationToken ct)
    {
        var report=new StringBuilder();bool warnings=false;
        var candidates=VideoDecoderManager.Candidates().Where(c=>c.Hardware&&c.IsAvCodec).Take(32).ToArray();
        foreach(var c in candidates)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var result=await Worker(directory,c.Id,ct).ConfigureAwait(false);
                warnings|=!result.Passed||result.Report.Contains("WARN:",StringComparison.Ordinal);
                report.AppendLine(result.Passed?result.Report:"WARN: "+c.Label+" / "+result.Report);
                if(!result.Passed)Unknown(c,result.Report);
            }
            catch(OperationCanceledException){throw;}
            catch(Exception ex){warnings=true;report.AppendLine("WARN: "+c.Label+" / "+ex.Message);Unknown(c,ex.Message);}
        }
        // A worker crash or timeout leaves missing evidence, not a negative decode result.
        void Unknown(VideoDecoderCandidate c,string detail)
        {
            var completed=FfmpegComparison.Checks(detail);
            if(detail.Length>1000)detail=detail[..1000];
            foreach(var (codec,label,_,_) in Fixtures())
            {
                if(codec=="MJPEG"&&!LiveVideoSetup.JpegHardware(c.Interface))continue;
                foreach(var mode in c.Interface!.Readbacks().Where(c.Interface!.CanTest))
                {
                    string key="decode/"+c.Id+"/"+label+"/"+mode;
                    if(!completed.ContainsKey(key))report.AppendLine(FfmpegComparison.Line(key,c.Label+" / "+label+" / "+mode,"unknown",detail));
                }
            }
        }
        if(candidates.Length==0)report.AppendLine("INFO: no eligible hardware candidates.");
        return (warnings,report.ToString());
    }
}
