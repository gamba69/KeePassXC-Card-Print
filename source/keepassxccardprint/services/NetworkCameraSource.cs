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
                        double? kbps = !rtsp && !srt && !profile.WebRtc && payloadBytes>0 && interval is double dt ? payloadBytes*8.0/dt : null;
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
    {var bitmap=DecodeJpeg(bytes);try{return (bitmap.Width,bitmap.Height);}finally{ScannerPixels.ClearAndDispose(bitmap);}}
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
                using var jpeg=new JpegLiveDecoder();
                long last=-1,lastOffer=-1,pictureDeadline=Environment.TickCount64+p.TimeoutSeconds*1000L;
                bool PublishJpeg()
                {
                    while(jpeg.TakeReady() is { } picture)
                    {
                        long now=Environment.TickCount64;
                        if(!LiveVideoTiming.PreviewFresh(picture.At,now)){jpeg.Drop(picture);continue;}
                        if(!LiveVideoTiming.OutputDue(p,last,now)||!jpeg.Delivered(picture)){ScannerPixels.ClearAndDispose(picture.Bitmap);continue;}
                        last=now;pictureDeadline=now+p.TimeoutSeconds*1000L;
                        if(emit(picture.Bitmap,picture.Bytes,"MJPEG / "+picture.Format,picture.ReceiveMs,picture.DecodeMs))return true;
                    }
                    return false;
                }
                await IndependentVideoPipeline.Run<JpegPacket>(async token=>
                {
                    using var perFrame=Deadline(p,token);var readTimer=Stopwatch.StartNew();
                    var bytes=await reader.ReadMultipart(boundary,perFrame.Token).ConfigureAwait(false);
                    return new JpegPacket(bytes,Environment.TickCount64,readTimer.Elapsed.TotalMilliseconds);
                },packet=>
                {
                    long now=Environment.TickCount64;
                    jpeg.QueueAge=Math.Max(0,now-packet.At);
                    if(PublishJpeg())return true;
                    if(!LiveVideoTiming.PreviewFresh(packet.At,now)){jpeg.DiscardInput();return false;}
                    if(!LiveVideoTiming.OutputDue(p,lastOffer,now))return false;
                    lastOffer=now;jpeg.Offer(packet.Bytes,packet.At,packet.ReceiveMs);
                    return PublishJpeg();
                },ct,(received,dropped)=>
                {
                    // A healthy HTTP reader may continue receiving compressed
                    // pictures while a decoder stops producing output.
                    long now=Environment.TickCount64;
                    if(now>=pictureDeadline)
                    {
                        if(!jpeg.RecoverTimeout(received,dropped,jpeg.QueueAge))throw new NetworkCameraException(NetworkCameraState.Timeout,"MJPEG: no delivered picture");
                        pictureDeadline=now+p.TimeoutSeconds*1000L;
                    }
                    else jpeg.Observe(received,dropped,jpeg.QueueAge);
                    diagnostic?.Invoke(FormattableString.Invariant($"MJPEG PIPE received {received} skipped {dropped}"));
                },PublishJpeg,()=>jpeg.HasPending).ConfigureAwait(false);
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
}
