using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;

namespace KeePassXCCardPrint.Services;

// The installed component is selected by a validated release asset, not by
// exact equality with the application release. No automatic upgrades.
internal static class NetworkFfmpegManager
{
    internal const string LegacyVersion="9.0.2-982-g836df4e858-gpl-shared";
    internal static string Version=>FfmpegBuild.Recommended.Version;
    internal static string ArchiveSha256=>FfmpegBuild.Recommended.Sha256;
    internal static string ArchiveUrl=>FfmpegBuild.Recommended.Url;
    internal static long ArchiveBytes=>FfmpegBuild.Recommended.Bytes;
    private static string Root=>Path.Combine(SettingsLocation.AppDataRoot,"components","ffmpeg");
    private static string Installed=>Path.Combine(Root,"current");
    private static string Previous=>Path.Combine(Root,"previous");
    private static string Switching=>Path.Combine(Root,"switch-old");
    internal static string RuntimeDirectory=>Installed;
    internal static string Exe=>Path.Combine(Installed,"ffmpeg.exe");
    private static readonly SemaphoreSlim Gate=new(1,1);
    private static int _ready;
    private static FfmpegBuild[] _catalog=[];
    internal static FfmpegBuild[] Catalog=>Volatile.Read(ref _catalog);
    internal static FfmpegBuild? AvailableMonthly=>FfmpegBuild.LatestMonthly(Catalog);
    private static string? ReadSmall(string path,int max=8192,bool preserveWhitespace=false)
    {
        try
        {
            var f=new FileInfo(path);if(!f.Exists||f.Length>max)return null;
            string text=File.ReadAllText(path);return preserveWhitespace?text:text.Trim();
        }
        catch(IOException){return null;}catch(UnauthorizedAccessException){return null;}
    }
    private static FfmpegBuild? ReadBuild(string directory)
    {
        var data=ReadSmall(Path.Combine(directory,"BUILD.txt"));return data is null?null:FfmpegBuild.Parse(data.Split('\n').Select(s=>s.TrimEnd('\r')).ToArray());
    }
    private static string? ReadVersion(string directory)
    {
        if(!File.Exists(Path.Combine(directory,"ffmpeg.exe"))||!FfmpegRuntime.HasLibraries(directory))return null;
        var marker=ReadSmall(Path.Combine(directory,"VERSION.txt"),128);var build=ReadBuild(directory);
        return marker==LegacyVersion&&build is null||build is not null&&marker==build.Version?marker:null;
    }
    internal static string? InstalledVersion=>ReadVersion(Installed);
    internal static FfmpegBuild? InstalledBuild=>ReadBuild(Installed);
    internal static string? PreviousVersion=>ReadVersion(Previous);
    // All binaries were checked before first use in this process. The lease
    // serializes directory switches against active decoders and retained frames.
    internal static bool IsReady=>Volatile.Read(ref _ready)!=0&&InstalledVersion is not null;
    internal static string LastReport=>ReadSmall(Path.Combine(Root,"last-check.txt"),2_000_000,preserveWhitespace:true)??ReadSmall(Path.Combine(Installed,"CHECK.txt"),2_000_000,preserveWhitespace:true)??"";
    internal static bool UpdateAvailable=>AvailableMonthly is { } latest&&IsReady&&
        (InstalledBuild is not { } active||latest.Date>active.Date);
    internal static async Task RefreshCatalogAsync(CancellationToken ct)
    {var builds=await FfmpegBuild.Fetch(ct).ConfigureAwait(false);Volatile.Write(ref _catalog,builds);}
    internal static bool TakeMonthlyNotice()
    {
        if(!UpdateAvailable||AvailableMonthly is not { } latest)return false;
        try
        {
            if(ReadSmall(Path.Combine(Root,"NOTIFIED.txt"))==latest.Identity)return false;
            Directory.CreateDirectory(Root);File.WriteAllText(Path.Combine(Root,"NOTIFIED.txt"),latest.Identity);return true;
        }
        catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
    }
    private static readonly object RuntimeGate=new();
    private static int _runtimeUsers;
    internal sealed class Lease:IDisposable
    {
        private readonly bool _runtime;
        private int _disposed;
        internal Lease(bool runtime=false)=>_runtime=runtime;
        public void Dispose()
        {
            if(Interlocked.Exchange(ref _disposed,1)!=0)return;
            if(!_runtime){Gate.Release();return;}
            lock(RuntimeGate){if(--_runtimeUsers==0)Gate.Release();}
        }
    }
    internal static Lease Acquire()
    {
        if(FfmpegRuntime.ProcessRuntimeLoaded)throw new IOException("Restart Card Print before changing the loaded FFmpeg component.");
        if(!Gate.Wait(0))throw new IOException("FFmpeg is busy.");
        return new Lease();
    }
    internal static Lease AcquireRuntime()
    {
        lock(RuntimeGate)
        {
            bool first=_runtimeUsers==0;
            if(first&&!Gate.Wait(0))throw new IOException("FFmpeg is busy.");
            try
            {
                if(!IsReady)throw new NetworkCameraException(NetworkCameraState.DecoderMissing);
                var lease=new Lease(true);_runtimeUsers++;return lease;
            }
            catch{if(first)Gate.Release();throw;}
        }
    }
    // Recovery of a rename interrupted by process/OS shutdown. The old working
    // directory is retained until the new current directory has been committed.
    private static void RecoverSwitch()
    {
        if(!Directory.Exists(Switching))return;
        if(!Directory.Exists(Installed)){Directory.Move(Switching,Installed);return;}
        if(Directory.Exists(Previous))Directory.Delete(Previous,true);
        Directory.Move(Switching,Previous);
    }
    private static void Activate(string candidate)
    {
        RecoverSwitch();
        if(Directory.Exists(Installed))Directory.Move(Installed,Switching);
        try{Directory.Move(candidate,Installed);}
        catch{if(Directory.Exists(Switching)&&!Directory.Exists(Installed))Directory.Move(Switching,Installed);throw;}
        // If retirement fails, the installed directory is already valid; retain
        // switch-old and complete retirement at the next start/operation.
        try{RecoverSwitch();}catch(IOException){}catch(UnauthorizedAccessException){}
        Volatile.Write(ref _ready,1);
    }
    private const string ManifestRevision="kpc-ffmpeg-validation-1";
    private static string[] HashPayload(string directory,CancellationToken ct)
    {
        var files=Directory.EnumerateFiles(directory).Where(f=>Path.GetExtension(f).Equals(".dll",StringComparison.OrdinalIgnoreCase)||Path.GetFileName(f).Equals("ffmpeg.exe",StringComparison.OrdinalIgnoreCase)).OrderBy(f=>Path.GetFileName(f),StringComparer.OrdinalIgnoreCase).ToArray();
        if(files.Length is <4 or >128)throw new InvalidDataException("FFmpeg payload count.");
        var lines=new List<string>{ManifestRevision};
        foreach(string f in files)
        {
            ct.ThrowIfCancellationRequested();var info=new FileInfo(f);
            if(info.Length is <=0 or >268_435_456||(info.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("FFmpeg payload file.");
            using var stream=File.OpenRead(f);lines.Add(Path.GetFileName(f)+" "+Convert.ToHexString(SHA256.HashData(stream)));
        }
        return lines.ToArray();
    }
    private static void WriteValidation(string directory,CancellationToken ct)
    {
        var lines=HashPayload(directory,ct);string name=Path.Combine(directory,"VALIDATED.txt"),tmp=name+".tmp";
        try
        {
            File.WriteAllLines(tmp,lines);File.Move(tmp,name,true);
            File.WriteAllText(Path.Combine(directory,"VALIDATED-APP.txt"),AppBuildInfo.Version);
        }
        finally{try{File.Delete(tmp);}catch{}}
    }
    private static bool CheckValidation(string directory,CancellationToken ct)
    {
        var saved=ReadSmall(Path.Combine(directory,"VALIDATED.txt"),32768);
        return saved is not null&&saved.Split('\n').Select(x=>x.TrimEnd('\r')).SequenceEqual(HashPayload(directory,ct));
    }
    internal static async Task<bool> CheckInstalledAsync(CancellationToken ct)
    {
        using var lease=Acquire();Volatile.Write(ref _ready,0);
        try
        {
            RecoverSwitch();var version=InstalledVersion;if(version is null)return false;
            // Never execute changed binaries with an existing manifest. Repair by
            // downloading a verified archive; only the old pinned installation
            // (which did not have a manifest) is admitted through a fresh probe.
            if(File.Exists(Path.Combine(Installed,"VALIDATED.txt")))
            {
                if(!await Task.Run(()=>CheckValidation(Installed,ct),ct).ConfigureAwait(false))return false;
                if(ReadSmall(Path.Combine(Installed,"VALIDATED-APP.txt"),128)!=AppBuildInfo.Version)
                {
                    // A matching payload hash proves integrity, not compatibility
                    // with changed native bindings in a new application release.
                    await ValidateRuntime(Installed,ct,false,ReadBuild(Installed)).ConfigureAwait(false);
                    await FfmpegRuntimeProbe.ValidateCoreAsync(Installed,ct).ConfigureAwait(false);
                    await Task.Run(()=>WriteValidation(Installed,ct),ct).ConfigureAwait(false);
                }
            }
            else
            {
                if(version!=LegacyVersion)return false;
                await ValidateRuntime(Installed,ct,false,null).ConfigureAwait(false);
                string report=await FfmpegRuntimeProbe.ValidateCoreAsync(Installed,ct).ConfigureAwait(false);
                File.WriteAllText(Path.Combine(Installed,"CHECK.txt"),report);await Task.Run(()=>WriteValidation(Installed,ct),ct).ConfigureAwait(false);
            }
            Volatile.Write(ref _ready,1);return true;
        }
        catch(OperationCanceledException){throw;}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception)
        {return false;}
    }
    internal static async Task<bool> InstallAsync(FfmpegBuild build,IProgress<double>? progress,CancellationToken ct,Func<string,Task<bool>>? confirmWarnings=null)
    {
        if(!build.IsValid)throw new InvalidDataException("Unsupported FFmpeg build.");
        using var lease=Acquire();Directory.CreateDirectory(Root);RecoverSwitch();
        string temp=Path.Combine(Root,"stage-"+Guid.NewGuid().ToString("N"));
        string archive=Path.Combine(temp,"runtime.zip"),stage=Path.Combine(temp,"payload");
        Directory.CreateDirectory(stage);
        try
        {
            using var handler=new HttpClientHandler{AllowAutoRedirect=true,MaxAutomaticRedirections=5,UseCookies=false,AutomaticDecompression=DecompressionMethods.None};
            using var http=new HttpClient(handler){Timeout=TimeSpan.FromMinutes(10)};
            using var downloadTimeout=CancellationTokenSource.CreateLinkedTokenSource(ct);downloadTimeout.CancelAfter(TimeSpan.FromMinutes(10));ct=downloadTimeout.Token;
            using var request=new HttpRequestMessage(HttpMethod.Get,build.Url);
            request.Headers.UserAgent.ParseAdd("KeePassXCCardPrint/"+AppBuildInfo.Version);
            using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if(response.RequestMessage?.RequestUri?.Scheme!="https"||response.Content.Headers.ContentLength is long length && length!=build.Bytes)throw new IOException("Unexpected FFmpeg archive length or transport.");
            await using(var input=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using(var output=new FileStream(archive,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true))
            using(var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                byte[] buffer=new byte[65536];long total=0;int n;
                while((n=await input.ReadAsync(buffer,ct).ConfigureAwait(false))>0)
                {
                    total+=n;if(total>build.Bytes)throw new IOException("FFmpeg archive exceeds expected length.");
                    sha.AppendData(buffer,0,n);await output.WriteAsync(buffer.AsMemory(0,n),ct).ConfigureAwait(false);
                    progress?.Report(total/(double)build.Bytes*.85);
                }
                if(total!=build.Bytes||!string.Equals(Convert.ToHexString(sha.GetHashAndReset()),build.Sha256,StringComparison.OrdinalIgnoreCase))throw new IOException("FFmpeg archive SHA-256 mismatch.");
            }
            // The download deadline must not abort lengthy GPU comparisons.
            downloadTimeout.CancelAfter(Timeout.InfiniteTimeSpan);
            await Task.Run(()=>Extract(archive,stage,ct),ct).ConfigureAwait(false);progress?.Report(.90);
            if(!FfmpegRuntime.HasLibraries(stage))throw new InvalidDataException("Required FFmpeg DLL majors are missing.");
            await ValidateRuntime(stage,ct,false,build).ConfigureAwait(false);
            string after=await FfmpegRuntimeProbe.ValidateCoreAsync(stage,ct).ConfigureAwait(false);progress?.Report(.91);
            string beforeVersion=InstalledVersion??"";string before="";
            if(confirmWarnings is not null&&IsReady)
            {
                // Measure the actual installed runtime on this machine, not an old report.
                // Never load unverified installed binaries, nor block an otherwise valid update
                // merely because the baseline cannot be measured.
                try
                {
                    if(!await Task.Run(()=>CheckValidation(Installed,ct),ct).ConfigureAwait(false))throw new InvalidDataException("Installed payload integrity check failed.");
                    before=await FfmpegRuntimeProbe.ValidateCoreAsync(Installed,ct).ConfigureAwait(false);
                    before+="\n"+(await FfmpegRuntimeProbe.ValidateHardwareAsync(Installed,ct).ConfigureAwait(false)).Report;
                }
                catch(OperationCanceledException){throw;}
                catch(Exception ex){before+="\nINFO: Baseline not fully verified / "+ex.Message;}
            }
            progress?.Report(.94);
            var hardware=await FfmpegRuntimeProbe.ValidateHardwareAsync(stage,ct).ConfigureAwait(false);
            after+="\n"+hardware.Report;
            string report=FfmpegComparison.Pack(beforeVersion,build.Version,before,after);
            File.WriteAllText(Path.Combine(Root,"last-check.txt"),report);progress?.Report(.98);
            // Every manually requested install presents the comparison before activation.
            if(confirmWarnings is not null&&!await confirmWarnings(report).ConfigureAwait(false))return false;
            File.WriteAllText(Path.Combine(stage,"VERSION.txt"),build.Version);
            File.WriteAllText(Path.Combine(stage,"BUILD.txt"),build.Serialize());
            File.WriteAllText(Path.Combine(stage,"CHECK.txt"),report);
            File.WriteAllText(Path.Combine(stage,"SOURCE.txt"),$"Unmodified upstream LGPL shared FFmpeg runtime.\nArchive: {build.Url}\nSHA-256: {build.Sha256}\nUpstream build and source information: {FfmpegBuild.Repository}/releases/tag/{build.Tag}\nBuild recipes: {FfmpegBuild.Repository}/tree/{build.Tag}\nFFmpeg source: https://github.com/FFmpeg/FFmpeg\n");
            await Task.Run(()=>WriteValidation(stage,ct),ct).ConfigureAwait(false);ct.ThrowIfCancellationRequested();
            Activate(stage);progress?.Report(1);return true;
        }
        catch(OperationCanceledException){throw;}
        catch(Exception ex)
        {
            try{File.WriteAllText(Path.Combine(Root,"last-check.txt"),"FAIL: "+ex.Message);}catch(IOException){}catch(UnauthorizedAccessException){}
            throw;
        }
        finally{try{Directory.Delete(temp,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
    // Compatibility with callers that request the recommended first installation.
    internal static async Task InstallAsync(IProgress<double>? progress,CancellationToken ct)
    {await InstallAsync(FfmpegBuild.Recommended,progress,ct).ConfigureAwait(false);}
    internal static async Task RollbackAsync(CancellationToken ct)
    {
        using var lease=Acquire();RecoverSwitch();
        if(PreviousVersion is null)throw new IOException("No previous FFmpeg runtime.");
        if(File.Exists(Path.Combine(Previous,"VALIDATED.txt")))
        {if(!await Task.Run(()=>CheckValidation(Previous,ct),ct).ConfigureAwait(false))throw new InvalidDataException("Previous runtime integrity check failed.");}
        else if(PreviousVersion!=LegacyVersion)throw new InvalidDataException("Previous runtime has no validation manifest.");
        await ValidateRuntime(Previous,ct,false,ReadBuild(Previous)).ConfigureAwait(false);
        var report=await FfmpegRuntimeProbe.ValidateCoreAsync(Previous,ct).ConfigureAwait(false);
        File.WriteAllText(Path.Combine(Previous,"CHECK.txt"),report);await Task.Run(()=>WriteValidation(Previous,ct),ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();Activate(Previous);
    }
    private static void Extract(string archive,string stage,CancellationToken ct)
    {
        using var zip=ZipFile.OpenRead(archive);
        var binaries=zip.Entries.Where(e=>e.Name.Equals("ffmpeg.exe",StringComparison.OrdinalIgnoreCase)).ToArray();
        if(binaries.Length!=1)throw new IOException("Unexpected FFmpeg archive layout.");
        string prefix=binaries[0].FullName[..^binaries[0].Name.Length];
        var files=zip.Entries.Where(e=>e.FullName.StartsWith(prefix,StringComparison.Ordinal)&&e.FullName==prefix+e.Name&&(e.Name.Equals("ffmpeg.exe",StringComparison.OrdinalIgnoreCase)||e.Name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase))).ToArray();
        if(files.Length<5||files.Length>128||files.Sum(e=>e.Length)>768L*1024*1024)throw new IOException("Unexpected FFmpeg runtime payload.");
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var file in files)
        {
            ct.ThrowIfCancellationRequested();
            if(!names.Add(file.Name)||file.Name.Any(c=>!(char.IsAsciiLetterOrDigit(c)||c is '.' or '-' or '_'))||file.Length<=0||file.Length>256L*1024*1024)throw new IOException("Invalid runtime filename or length.");
            file.ExtractToFile(Path.Combine(stage,file.Name));
        }
        string notices=Path.Combine(stage,"notices");Directory.CreateDirectory(notices);
        int i=0;
        foreach(var entry in zip.Entries.Where(e=>e.Length>0&&e.Length<=2*1024*1024&&
            (e.Name.StartsWith("license",StringComparison.OrdinalIgnoreCase)||e.Name.StartsWith("copying",StringComparison.OrdinalIgnoreCase)||e.Name.StartsWith("copyright",StringComparison.OrdinalIgnoreCase)||e.Name.StartsWith("readme",StringComparison.OrdinalIgnoreCase)||e.FullName.Contains("/licenses/",StringComparison.OrdinalIgnoreCase))))
        {
            ct.ThrowIfCancellationRequested();if(++i>512)throw new IOException("Too many notices.");
            entry.ExtractToFile(Path.Combine(notices,$"{i:D3}.txt"));
        }
        if(i==0)throw new IOException("Missing FFmpeg licensing notices.");
    }
    // Probe the actual installed, pinned binary (including installations made before SRT support).
    // No download, no network and no camera credentials are needed for this capability check.
    internal static async Task RequireSrtAsync(CancellationToken ct)
    {
        try{await ValidateRuntime(Installed,ct,true).ConfigureAwait(false);}
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch{throw new NetworkCameraException(NetworkCameraState.DecoderMissing,"The installed FFmpeg does not provide the required libsrt options.");}
    }
    private static async Task ValidateRuntime(string stage,CancellationToken ct,bool srtOnly=false,FfmpegBuild? build=null)
    {
        async Task<string> Run(params string[] args)
        {
            var start=new ProcessStartInfo(Path.Combine(stage,"ffmpeg.exe")){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=stage,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(var arg in args)start.ArgumentList.Add(arg);
            using var process=Process.Start(start)??throw new IOException("FFmpeg failed to start.");
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var kill=timeout.Token.Register(()=>{try{if(!process.HasExited)process.Kill(true);}catch{}});
            var output=process.StandardOutput.ReadToEndAsync(timeout.Token);var error=process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            var text=(await output.ConfigureAwait(false))+(await error.ConfigureAwait(false));
            if(process.ExitCode!=0)throw new IOException("FFmpeg runtime validation failed.");return text;
        }
        if(srtOnly)
        {
            var srt=await Run("-hide_banner","-h","protocol=srt").ConfigureAwait(false);
            foreach(var option in new[]{"passphrase","enforced_encryption","mode","caller","latency","connect_timeout","timeout","transtype"})
                if(!srt.Contains(option,StringComparison.Ordinal))throw new IOException("FFmpeg SRT options unavailable.");
            return;
        }
        var version=await Run("-hide_banner","-version").ConfigureAwait(false);
        if(build is null?!version.Contains("836df4e858",StringComparison.Ordinal):!build.MatchesVersionOutput(version))throw new InvalidDataException("Unexpected FFmpeg version or build configuration.");
        var rtsp=await Run("-hide_banner","-h","demuxer=rtsp").ConfigureAwait(false);
        if(!rtsp.Contains("tls_verify",StringComparison.Ordinal)||!rtsp.Contains("verifyhost",StringComparison.Ordinal))throw new IOException("FFmpeg TLS options unavailable.");
        var requiredSrt=await Run("-hide_banner","-h","protocol=srt").ConfigureAwait(false);
        foreach(var option in new[]{"passphrase","enforced_encryption","mode","caller","latency","connect_timeout","timeout","transtype"})
            if(!requiredSrt.Contains(option,StringComparison.Ordinal))throw new IOException("FFmpeg SRT options unavailable.");
    }
    internal static void Remove()
    {
        using var lease=Acquire();Volatile.Write(ref _ready,0);if(Directory.Exists(Root))Directory.Delete(Root,true);
    }
}
