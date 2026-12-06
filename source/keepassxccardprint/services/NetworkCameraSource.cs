using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using SkiaSharp;

namespace KeePassXCCardPrint.Services;

internal enum NetworkCameraState { Connecting, Receiving, Retrying, Stopped, Authentication, Certificate, DecoderMissing, SystemCodecMissing, VideoInitializationFailed, VideoDecodeFailed, Unsupported, Timeout, Error }
internal sealed record NetworkCameraSample(int Bytes, double ReceiveMs, double? IntervalMs, double? Fps, double? Kbps, int Reconnects, string Format, bool Tls, int Width, int Height, double? DecodeMs=null);
internal sealed class NetworkCameraException(NetworkCameraState state,string detail="") : IOException { internal NetworkCameraState State { get; } = state; internal string Detail { get; } = detail; internal string? RejectedHttpsLeafPin { get; init; } }

internal static class NetworkCameraSource
{
    internal const int MaxFrameBytes = 24 * 1024 * 1024;
    private const long MaxPixels = 32_000_000;
    private static string Decoder => NetworkFfmpegManager.Exe;
    internal static bool HasDecoder => NetworkFfmpegManager.IsReady;
    private static readonly AsyncLocal<VideoStreamJournal.Session?> Capture=new();
    internal static bool CollectDiagnostics=>Capture.Value?.Collecting==true;

    internal static async Task Run(NetworkCameraProfile profile, Action<SKBitmap,NetworkCameraSample> frame, Action<NetworkCameraState,int> status, CancellationToken ct, bool once = false, Action<string>? diagnostic=null,Action<string>? streamCodec=null,VideoStreamJournal.Session? journal=null)
    {
        if (!profile.Validate(out var uri)) throw new NetworkCameraException(NetworkCameraState.Unsupported);
        bool rtsp = uri.Scheme is "rtsp" or "rtsps";
        bool tls = uri.Scheme is "https" or "rtsps";
        bool srt=uri.Scheme=="srt";
        int reconnects = 0;
        if (ct.IsCancellationRequested) return;
        Capture.Value=journal;
        void Diagnostic(string message){if(journal?.Collecting==true)journal.Diagnostic(message);}
        void State(NetworkCameraState value,int retry){journal?.State(value,retry);status(value,retry);}
        Diagnostic("");State(NetworkCameraState.Connecting,reconnects);
        // Retrying covers both the backoff and subsequent connection attempts.
        while (!ct.IsCancellationRequested)
        {
            journal?.Attempt(reconnects);
            long previous = 0;
            bool received = false;
            var watch = Stopwatch.StartNew();
            try
            {
                bool Emit(SKBitmap bitmap, int payloadBytes, string format, double elapsed, double? decodeMs)
                {
                    bool handedOff = false;
                    try
                    {
                        ct.ThrowIfCancellationRequested();
                        int w=bitmap.Width,h=bitmap.Height;
                        long now = watch.ElapsedMilliseconds;
                        double? interval = received ? Math.Max(1,now-previous) : null;
                        double? fps = interval is double ms ? 1000/ms : null;
                        double? kbps = !rtsp && !srt && interval is double dt ? payloadBytes*8.0/dt : null;
                        previous = now;
                        if(!received){Diagnostic("");State(NetworkCameraState.Receiving,reconnects);journal?.FirstFrame(w,h,now);}
                        received = true;
                        // Native SRT verifies receive KM state on every read.
                        var sample=new NetworkCameraSample(payloadBytes,elapsed,interval,fps,kbps,reconnects,format,tls || (srt && profile.SrtEncrypted),w,h,decodeMs);
                        journal?.Frame(sample);frame(bitmap,sample);
                        handedOff = true;
                        return once;
                    }
                    finally { if (!handedOff) ScannerPixels.ClearAndDispose(bitmap); }
                }
                if (profile.WebRtc) await WebRtcNetworkCameraSource.Run(profile,uri,Emit,ct,streamCodec,Diagnostic).ConfigureAwait(false);
                else if (rtsp) await SharpNetworkCameraSource.Run(profile,uri,Emit,ct,streamCodec,Diagnostic).ConfigureAwait(false);
                else if (srt) await SrtNetworkCameraSource.Run(profile,uri,Emit,ct,streamCodec,Diagnostic).ConfigureAwait(false);
                else await ReadHttp(profile,uri,Emit,ct,Diagnostic).ConfigureAwait(false);
                if (once && received) return;
                throw new NetworkCameraException(NetworkCameraState.Error);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                var state = ex switch
                {
                    NetworkCameraException failure => failure.State,
                    OperationCanceledException => NetworkCameraState.Timeout,
                    HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } => NetworkCameraState.Certificate,
                    _ => NetworkCameraState.Error
                };
                if (ct.IsCancellationRequested) return;
                LiveVideoSetup.Current.Value?.TransportLost(!once&&ShouldReconnect(profile.Reconnect,state));
                string detail=ex is NetworkCameraException error?error.Detail:SafeFailure(ex);
                journal?.Failure(state,detail);diagnostic?.Invoke(detail);
                // Publish only the final outcome, never an intermediate error followed by Retrying.
                if (once || !ShouldReconnect(profile.Reconnect,state))
                {
                    State(state,reconnects);
                    if (once) throw ex is NetworkCameraException known?known:new NetworkCameraException(state,detail);
                    return;
                }
            }
            if (ct.IsCancellationRequested) return;
            State(NetworkCameraState.Retrying,++reconnects);
            try { await Task.Delay(Math.Min(5000,1000+reconnects*500),ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    internal static bool ShouldReconnect(bool enabled,NetworkCameraState state)=>
        enabled&&state is not (NetworkCameraState.Authentication or NetworkCameraState.Certificate or NetworkCameraState.DecoderMissing or NetworkCameraState.SystemCodecMissing or NetworkCameraState.VideoInitializationFailed or NetworkCameraState.VideoDecodeFailed or NetworkCameraState.Unsupported);

    internal static SKBitmap DecodeJpeg(byte[] bytes)
    {
        if(bytes.Length is <4 or >MaxFrameBytes||bytes[0]!=0xff||bytes[1]!=0xd8||bytes[^2]!=0xff||bytes[^1]!=0xd9)throw new NetworkCameraException(NetworkCameraState.Unsupported);
        using var data=SKData.CreateCopy(bytes);
        using var codec=SKCodec.Create(data)??throw new NetworkCameraException(NetworkCameraState.Unsupported);
        if(codec.Info.Width<1||codec.Info.Height<1||(long)codec.Info.Width*codec.Info.Height>MaxPixels)throw new NetworkCameraException(NetworkCameraState.Unsupported);
        return SKBitmap.Decode(codec,new SKImageInfo(codec.Info.Width,codec.Info.Height,SKColorType.Bgra8888,SKAlphaType.Opaque))??throw new NetworkCameraException(NetworkCameraState.Unsupported);
    }
    internal static (int Width,int Height) CheckImage(byte[] bytes)
    {using var bitmap=DecodeJpeg(bytes);return (bitmap.Width,bitmap.Height);}
    private static bool EmitJpeg(byte[] bytes,string format,double elapsed,Func<SKBitmap,int,string,double,double?,bool> emit)
    {
        int size=bytes.Length;SKBitmap bitmap;var timer=Stopwatch.StartNew();
        try{bitmap=DecodeJpeg(bytes);}finally{CryptographicOperations.ZeroMemory(bytes);}
        return emit(bitmap,size,format,elapsed,timer.Elapsed.TotalMilliseconds);
    }
    internal static bool CertificateMatches(X509Certificate2? cert, string pin, SslPolicyErrors errors)
    {
        if (cert is null) return false;
        if (pin.Length == 0) return errors == SslPolicyErrors.None;
        // Pin replaces PKI/name validation only for this configured endpoint, not globally.
        // Still reject an expired or not-yet-valid leaf.
        var now = DateTime.UtcNow;
        return now >= cert.NotBefore.ToUniversalTime() && now <= cert.NotAfter.ToUniversalTime() &&
            string.Equals(cert.GetCertHashString(HashAlgorithmName.SHA256),pin,StringComparison.OrdinalIgnoreCase);
    }
    // Report exception types/codes, never raw messages that might contain URL credentials or tokens.
    internal static string SafeFailure(Exception ex)
    {
        var parts=new List<string>();
        for(Exception? current=ex;current is not null&&parts.Count<4;current=current.InnerException)
            parts.Add(current.GetType().Name+" (0x"+current.HResult.ToString("X8")+")"+(current is System.Net.Sockets.SocketException socket?" / "+socket.SocketErrorCode:""));
        return string.Join(" → ",parts);
    }
    // A certificate-only HTTPS probe. Capture the exact leaf presented to HttpClient,
    // then deliberately abort TLS. No HTTP headers, credentials or trust changes.
    internal static async Task<string> ReadPeerPin(Uri uri, int timeout, CancellationToken ct)
    {
        if (uri.Scheme != "https" || uri.UserInfo.Length != 0) throw new NetworkCameraException(NetworkCameraState.Unsupported);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(timeout));
        string? fingerprint=null;
        using var handler=new HttpClientHandler { AllowAutoRedirect=false,UseProxy=false,UseCookies=false,
            SslProtocols=System.Security.Authentication.SslProtocols.Tls12|System.Security.Authentication.SslProtocols.Tls13 };
        handler.ServerCertificateCustomValidationCallback=(_,cert,_,_)=>
        {
            if(cert is not null)fingerprint=cert.GetCertHashString(HashAlgorithmName.SHA256);
            return false; // Intentional: even a matching certificate is not accepted by this probe.
        };
        using var client=new HttpClient(handler){Timeout=Timeout.InfiniteTimeSpan};
        using var request=new HttpRequestMessage(HttpMethod.Head,uri);
        try
        {
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,deadline.Token).ConfigureAwait(false);
            throw new NetworkCameraException(NetworkCameraState.Certificate,"HTTPS/TLS: unexpected successful probe");
        }
        catch(HttpRequestException) when(fingerprint is not null && !ct.IsCancellationRequested){return fingerprint!;}
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(OperationCanceledException){throw new NetworkCameraException(NetworkCameraState.Timeout,"HTTPS certificate probe: timeout");}
        catch(NetworkCameraException){throw;}
        catch(HttpRequestException ex)
        {
            var state=ex.HttpRequestError==HttpRequestError.SecureConnectionError?NetworkCameraState.Certificate:NetworkCameraState.Error;
            throw new NetworkCameraException(state,"HTTPS certificate probe: "+ex.HttpRequestError+" · "+SafeFailure(ex));
        }
        catch(Exception ex){throw new NetworkCameraException(NetworkCameraState.Error,"HTTPS certificate probe: "+SafeFailure(ex));}
    }
    private static CancellationTokenSource Deadline(NetworkCameraProfile p,CancellationToken ct)
    { var c=CancellationTokenSource.CreateLinkedTokenSource(ct);c.CancelAfter(TimeSpan.FromSeconds(p.TimeoutSeconds));return c; }

    private sealed record JpegPacket(byte[] Bytes,long At,double ReceiveMs):IDisposable
    {public void Dispose()=>CryptographicOperations.ZeroMemory(Bytes);}
    private static async Task ReadHttp(NetworkCameraProfile p,Uri uri,Func<SKBitmap,int,string,double,double?,bool> emit,CancellationToken ct,Action<string>? diagnostic=null)
    {
        using var handler=new HttpClientHandler { AllowAutoRedirect=false,UseProxy=false,UseCookies=false,AutomaticDecompression=DecompressionMethods.None,
            SslProtocols=System.Security.Authentication.SslProtocols.Tls12|System.Security.Authentication.SslProtocols.Tls13 };
        if (p.User.Length>0)
        {var credential=new NetworkCredential(p.User,p.Password);var cache=new CredentialCache();cache.Add(uri,"Basic",credential);cache.Add(uri,"Digest",credential);handler.Credentials=cache;}
        if (uri.Scheme=="https" && p.Pin.Length>0)
            handler.ServerCertificateCustomValidationCallback=(_,cert,_,errors)=>CertificateMatches(cert,p.Pin,errors);
        using var client=new HttpClient(handler) { Timeout=Timeout.InfiniteTimeSpan };
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var timer=Stopwatch.StartNew();
            using var deadline=Deadline(p,ct);
            using var request=new HttpRequestMessage(HttpMethod.Get,uri);
            request.Headers.CacheControl=new CacheControlHeaderValue{NoCache=true,NoStore=true};
            request.Headers.Accept.ParseAdd("image/jpeg, multipart/x-mixed-replace");
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,deadline.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) throw new NetworkCameraException(NetworkCameraState.Authentication);
            if (!response.IsSuccessStatusCode) throw new NetworkCameraException(NetworkCameraState.Error);
            using var input=await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            var media=response.Content.Headers.ContentType?.MediaType;
            if (string.Equals(media,"multipart/x-mixed-replace",StringComparison.OrdinalIgnoreCase))
            {
                // MJPEG streams are not finite HTTP bodies. Each image has its own deadline.
                string? boundary=response.Content.Headers.ContentType?.Parameters.FirstOrDefault(x=>string.Equals(x.Name,"boundary",StringComparison.OrdinalIgnoreCase))?.Value?.Trim('"');
                if (string.IsNullOrWhiteSpace(boundary)||boundary.Length>100||boundary.Any(c=>c<33||c>126)) throw new NetworkCameraException(NetworkCameraState.Unsupported);
                using var reader=new NetworkCameraReader(input);
                long last=long.MinValue;
                await IndependentVideoPipeline.Run<JpegPacket>(async token=>
                {
                    using var perFrame=Deadline(p,token);var readTimer=Stopwatch.StartNew();
                    var bytes=await reader.ReadMultipart(boundary,perFrame.Token).ConfigureAwait(false);
                    return new JpegPacket(bytes,Environment.TickCount64,readTimer.Elapsed.TotalMilliseconds);
                },packet=>
                {
                    long now=Environment.TickCount64;
                    if(!LiveVideoTiming.PreviewFresh(packet.At,now)||p.Fps!=0&&last!=long.MinValue&&now-last<1000d/p.Fps)return false;
                    last=now;var decodeTimer=Stopwatch.StartNew();
                    var bitmap=DecodeJpeg(packet.Bytes);
                    return emit(bitmap,packet.Bytes.Length,"MJPEG",packet.ReceiveMs,decodeTimer.Elapsed.TotalMilliseconds);
                },ct,(received,dropped)=>diagnostic?.Invoke(FormattableString.Invariant($"MJPEG PIPE received {received} skipped {dropped}"))).ConfigureAwait(false);
                return;
            }
            if (media is not null && !string.Equals(media,"image/jpeg",StringComparison.OrdinalIgnoreCase) && !string.Equals(media,"image/jpg",StringComparison.OrdinalIgnoreCase) && !string.Equals(media,"application/octet-stream",StringComparison.OrdinalIgnoreCase))
                throw new NetworkCameraException(NetworkCameraState.Unsupported);
            if(response.Content.Headers.ContentLength is > MaxFrameBytes)throw new NetworkCameraException(NetworkCameraState.Unsupported);
            using var body=new NetworkCameraReader(input);
            var snapshot=await body.ReadBody(deadline.Token).ConfigureAwait(false);
            if(EmitJpeg(snapshot,"JPEG",timer.Elapsed.TotalMilliseconds,emit))return;
            await Task.Delay(Math.Max(1,1000/p.OutputFps(10)-(int)timer.ElapsedMilliseconds),ct).ConfigureAwait(false);
        }
    }

    // Keep protocol options separate from the endpoint; no URL query can override them.
    internal static string[] SrtInputOptions(NetworkCameraProfile p)
    {
        var culture=System.Globalization.CultureInfo.InvariantCulture;
        var options=new List<string>{"-protocol_whitelist","srt,udp,pipe","-mode","caller","-transtype","live",
            "-rcvbuf","16777216","-recv_buffer_size","16777216",
            "-latency",(p.SrtLatencyMs*1000L).ToString(culture),
            "-connect_timeout",(p.TimeoutSeconds*1000L).ToString(culture),
            "-timeout",(p.TimeoutSeconds*1_000_000L).ToString(culture),"-enforced_encryption","1"};
        // FFmpeg CLI arguments can be inspected locally; never expose them in app diagnostics.
        if(p.SrtEncrypted)options.AddRange(["-passphrase",p.SrtPassphrase]);
        options.AddRange(["-f","mpegts"]);
        return options.ToArray();
    }
    internal static string[] FfmpegLatencyOptions(bool lowLatency)=>lowLatency?
        ["-probesize","4194304","-analyzeduration","2000000"]:[];
    // Auto starts conservatively at 10 FPS and backs off the RGB pipe when media time
    // advances slower than wall time. Never alter input or reference decode policy.
    // Registers: last selected wall time, media interval, feedback wall/media anchors.
    internal static string FfmpegOutputFilter(NetworkCameraProfile p)=>p.Fps==0?
        @"select=if(isnan(prev_selected_t)\,st(0\,time(0))*0+st(1\,1/10)*0+st(2\,time(0))*0+st(3\,t)*0+1\,if(gte(time(0)-ld(2)\,1)\,st(1\,clip(if(lt(t-ld(3)\,0.92*(time(0)-ld(2)))\,ld(1)*1.25\,if(gte(t-ld(3)\,0.99*(time(0)-ld(2)))\,ld(1)*0.90\,ld(1)))\,1/30\,0.5))*0+st(2\,time(0))*0+st(3\,t)*0\,0)+if(gte(t-prev_selected_t\,ld(1)-0.002)*gte(time(0)-ld(0)\,0.5*ld(1))\,st(0\,time(0))*0+1\,0))":
        $"select=isnan(prev_selected_t)+gte(t-prev_selected_t\\,1/{p.Fps})";
    internal static bool MayRetryFfmpegStartup(Exception ex,bool delivered,bool cancelled)=>!delivered&&!cancelled&&
        (ex is OperationCanceledException||ex is NetworkCameraException {State:NetworkCameraState.Timeout or NetworkCameraState.Error});
    private static async Task ReadFfmpegWithFallback(NetworkCameraProfile p,Uri uri,Func<SKBitmap,int,string,double,double?,bool> emit,CancellationToken ct,Action<string>? diagnostic)
    {
        bool delivered=false;
        bool Forward(SKBitmap image,int bytes,string format,double elapsed,double? decodeMs)
        {delivered=true;return emit(image,bytes,format,elapsed,decodeMs);}
        // Standard probing actually succeeded on the reported live HEVC stream;
        // forced low-delay flags repeatedly consumed the full connection timeout.
        try{await ReadFfmpeg(p,uri,Forward,ct,false,diagnostic).ConfigureAwait(false);}
        catch(Exception ex) when(MayRetryFfmpegStartup(ex,delivered,ct.IsCancellationRequested))
        {
            diagnostic?.Invoke("FFmpeg: standard startup failed; retry with bounded probing");
            await ReadFfmpeg(p,uri,Forward,ct,true,diagnostic).ConfigureAwait(false);
        }
    }
    private static async Task ReadFfmpeg(NetworkCameraProfile p,Uri uri,Func<SKBitmap,int,string,double,double?,bool> emit,CancellationToken ct,bool lowLatency,Action<string>? diagnostic)
    {
        using var lease=NetworkFfmpegManager.AcquireRuntime();
        if(p.Srt)await NetworkFfmpegManager.RequireSrtAsync(ct).ConfigureAwait(false);
        // No shell, no PATH resolution, no external files as output. Video only.
        var start=new ProcessStartInfo(Decoder){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Path.GetDirectoryName(Decoder)!};
        // Avoid inherited proxy/debug/FFmpeg report settings.
        foreach(var key in start.Environment.Keys.Where(k=>k.Contains("proxy",StringComparison.OrdinalIgnoreCase)||k.Equals("FFREPORT",StringComparison.OrdinalIgnoreCase)||k.Equals("SSLKEYLOGFILE",StringComparison.OrdinalIgnoreCase)).ToArray())start.Environment.Remove(key);
        void Add(params string[] args){foreach(var arg in args)start.ArgumentList.Add(arg);}
        Add("-hide_banner","-loglevel","error","-nostdin","-nostats","-max_pixels",MaxPixels.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add(FfmpegLatencyOptions(lowLatency));
        Add("-progress","pipe:2","-stats_period","1");
        diagnostic?.Invoke(lowLatency?"FFmpeg STAGE bounded probing":"FFmpeg STAGE standard probing");
        if(p.Srt)Add(SrtInputOptions(p));
        else
        {
            Add("-rtsp_transport",p.RtspUdp?"udp":"tcp","-allowed_media_types","video","-timeout",(p.TimeoutSeconds*1_000_000L).ToString(System.Globalization.CultureInfo.InvariantCulture));
            Add("-protocol_whitelist",p.RtspUdp?"rtsp,rtsps,tcp,tls,rtp,udp,pipe":"rtsp,rtsps,tcp,tls,rtp,pipe","-f","rtsp");
            if(p.RtspUdp)Add("-rtsp_flags","filter_src");
            if(uri.Scheme=="rtsps")
            {
                Add("-tls_verify","1","-verifyhost",uri.IdnHost);
                if(p.CaFile.Length>0)Add("-ca_file",p.CaFile);
            }
        }
        // FFmpeg accepts RTSP Basic/Digest credentials in the input URI; visible to local process inspectors.
        var address=new UriBuilder(uri);
        if(p.User.Length>0){address.UserName=Uri.EscapeDataString(p.User);address.Password=Uri.EscapeDataString(p.Password);}
        Add("-thread_type","frame+slice","-threads",SoftwareHevcDecoder.WorkerBudget(Environment.ProcessorCount).ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add("-i",p.Srt?uri.GetLeftPart(UriPartial.Authority):address.Uri.AbsoluteUri,"-map","0:v:0","-an","-sn","-dn","-vf",FfmpegOutputFilter(p),"-fps_mode","passthrough","-c:v","bmp","-threads","1","-pix_fmt","bgr24","-flush_packets","1","-f","image2pipe","pipe:1");
        using var process=Process.Start(start)??throw new NetworkCameraException(NetworkCameraState.DecoderMissing);
        void Kill(){try{if(!process.HasExited)process.Kill(entireProcessTree:true);}catch{}}
        using var registration=ct.Register(Kill);
        // Never store or expose FFmpeg's raw stderr (may contain URLs/credentials).
        var clock=new FfmpegMediaClock();int deliveredPicture=0,lagRecovery=0;
        var error=DrainErrors(process.StandardError,diagnostic,mediaUs=>
        {
            if(Volatile.Read(ref deliveredPicture)==0||ct.IsCancellationRequested)return;
            var sample=clock.Observe(Environment.TickCount64,mediaUs);
            diagnostic?.Invoke(FormattableString.Invariant($"FFmpeg CLOCK media lag {sample.LagMs:F0} ms / rate {sample.Rate:F3}"));
            if(sample.Recover&&p.Reconnect&&Interlocked.Exchange(ref lagRecovery,1)==0)
            {
                diagnostic?.Invoke("FFmpeg RECOVERY sustained media lag");Kill();
            }
        });
        try
        {
            using var reader=new NetworkCameraReader(process.StandardOutput.BaseStream);
            await IndependentVideoPipeline.Run<NetworkCameraReader.BgrPacket>(async token=>
            {
                using var deadline=Deadline(p,token);
                using var interrupt=deadline.Token.Register(Kill);
                return await reader.ReadBgrPacket(deadline.Token).ConfigureAwait(false);
            },packet=>
            {
                if(!LiveVideoTiming.PreviewFresh(packet.At,Environment.TickCount64))return false;
                var convert=Stopwatch.StartNew();var bitmap=packet.Convert();
                Volatile.Write(ref deliveredPicture,1);
                return emit(bitmap,packet.Bytes,"FFmpeg / BGR24",packet.ReceiveMs,convert.Elapsed.TotalMilliseconds);
            },ct,(received,dropped)=>diagnostic?.Invoke(FormattableString.Invariant($"FFmpeg PIPE received {received} skipped {dropped}"))).ConfigureAwait(false);
        }
        catch(EndOfStreamException)
        {
            Kill(); var failure=await error.ConfigureAwait(false);
            if(Volatile.Read(ref lagRecovery)!=0&&failure.State is not (NetworkCameraState.Authentication or NetworkCameraState.Certificate))
                throw new NetworkCameraException(NetworkCameraState.Error,"FFmpeg: sustained media lag; reconnect to live edge");
            throw new NetworkCameraException(failure.State,failure.Detail);
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested)
        {
            Kill();
            var failure=await error.ConfigureAwait(false);
            if(failure.State is NetworkCameraState.Authentication or NetworkCameraState.Certificate)
                throw new NetworkCameraException(failure.State,failure.Detail);
            throw new NetworkCameraException(NetworkCameraState.Timeout,"FFmpeg: no decoded picture before timeout · "+failure.Detail);
        }
        finally
        {
            Kill();
            try{await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);}catch{}
            try{await error.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);}catch{}
        }
    }
    private static async Task<(NetworkCameraState State,string Detail)> DrainErrors(StreamReader reader,Action<string>? diagnostic,Action<double>? mediaTime=null)
    {
        var state=NetworkCameraState.Error;string detail="FFmpeg: input ended";
        char[] chunk=new char[4096],line=new char[4096];int used=0;bool truncated=false;
        var progress=new Dictionary<string,string>(StringComparer.Ordinal);
        void Line(string value)
        {
            int eq=value.IndexOf('=');
            if(eq>0)
            {
                string key=value[..eq],raw=value[(eq+1)..].Trim().TrimEnd('x');
                if(key is "frame" or "fps" or "speed" or "out_time_us" or "total_size" or "drop_frames" or "dup_frames")
                {
                    if(double.TryParse(raw,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out double n)&&double.IsFinite(n))
                        progress[key]=n.ToString("G",System.Globalization.CultureInfo.InvariantCulture);
                    return;
                }
                if(key=="progress")
                {
                    if(progress.Count>0)diagnostic?.Invoke("FFmpeg PROGRESS "+string.Join(" / ",progress.Select(x=>x.Key+" "+x.Value)));
                    if(progress.TryGetValue("out_time_us",out var media)&&double.TryParse(media,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out double us))mediaTime?.Invoke(us);
                    progress.Clear();return;
                }
            }
            // Only fixed classifications are emitted. No raw stderr or URLs leave this method.
            if(value.Contains("certificate",StringComparison.OrdinalIgnoreCase)||value.Contains("TLS",StringComparison.OrdinalIgnoreCase))state=NetworkCameraState.Certificate;
            else if(value.Contains("Incorrect passphrase",StringComparison.OrdinalIgnoreCase)||value.Contains("password required or unexpected",StringComparison.OrdinalIgnoreCase)||value.Contains("BADSECRET",StringComparison.OrdinalIgnoreCase)||value.Contains("401 Unauthorized",StringComparison.OrdinalIgnoreCase)||value.Contains("403 Forbidden",StringComparison.OrdinalIgnoreCase))state=NetworkCameraState.Authentication;
            else if(value.Contains("timed out",StringComparison.OrdinalIgnoreCase)&&state==NetworkCameraState.Error){state=NetworkCameraState.Timeout;detail="FFmpeg: input timed out";}
            else if(state==NetworkCameraState.Error)
            {
                if(value.Contains("buffer",StringComparison.OrdinalIgnoreCase)&&value.Contains("full",StringComparison.OrdinalIgnoreCase))detail="FFmpeg: receive buffer full";
                else if(value.Contains("connection",StringComparison.OrdinalIgnoreCase)&&value.Contains("lost",StringComparison.OrdinalIgnoreCase))detail="FFmpeg: connection lost";
                else if(value.Contains("corrupt",StringComparison.OrdinalIgnoreCase))detail="FFmpeg: damaged stream";
            }
        }
        try
        {
            int n;while((n=await reader.ReadAsync(chunk).ConfigureAwait(false))>0)
                for(int i=0;i<n;i++)
                {
                    char c=chunk[i];
                    if(c=='\n'||c=='\r')
                    {if(used>0&&!truncated)Line(new string(line,0,used));used=0;truncated=false;}
                    else if(used<line.Length)line[used++]=c;else truncated=true;
                }
            if(used>0&&!truncated)Line(new string(line,0,used));
        }
        catch{}finally{Array.Clear(chunk);Array.Clear(line);}
        return (state,state is NetworkCameraState.Certificate or NetworkCameraState.Authentication?"FFmpeg: transport security rejected":detail);
    }
}
