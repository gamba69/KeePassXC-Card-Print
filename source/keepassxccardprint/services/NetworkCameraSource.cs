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
internal sealed record NetworkCameraSample(int Bytes, double ReceiveMs, double? IntervalMs, double? Fps, double? Kbps, int Reconnects, string Format, bool Tls, int Width, int Height, double? DecodeMs=null,VideoFrameTiming? Timing=null);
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
                bool Emit(SKBitmap bitmap, int payloadBytes, string format, double elapsed, double? decodeMs, VideoFrameTiming timing)
                {
                    bool handedOff = false;
                    try
                    {
                        ct.ThrowIfCancellationRequested();
                        int w=bitmap.Width,h=bitmap.Height;
                        long now = watch.ElapsedMilliseconds;
                        double? interval = received ? Math.Max(1,now-previous) : null;
                        double? fps = interval is double ms ? 1000/ms : null;
                        double? kbps = !rtsp && !srt && payloadBytes>0 && interval is double dt ? payloadBytes*8.0/dt : null;
                        previous = now;
                        if(!received){Diagnostic("");State(NetworkCameraState.Receiving,reconnects);journal?.FirstFrame(w,h,now);}
                        received = true;
                        // Native SRT requires matching encryption, but libavformat does not
                        // expose receive KM state. Keep the existing real-secret gate fail-closed.
                        var sample=new NetworkCameraSample(payloadBytes,elapsed,interval,fps,kbps,reconnects,format,tls,w,h,decodeMs,timing);
                        journal?.Frame(sample);
                        // The callback owns the bitmap from entry, including exceptional exits.
                        // Disposing it here after a callback error can destroy a queued frame.
                        handedOff = true;
                        frame(bitmap,sample);
                        return once;
                    }
                    finally { if (!handedOff) ScannerPixels.ClearAndDispose(bitmap); }
                }
                await AvFormatNetworkCameraSource.Run(profile,uri,Emit,ct,streamCodec,Diagnostic).ConfigureAwait(false);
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
}
