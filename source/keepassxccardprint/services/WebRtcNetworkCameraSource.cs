using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using SkiaSharp;

namespace KeePassXCCardPrint.Services;

// Receive-only WebRTC; WHEP or Guardian Eye JSON ICE signaling. No browser or media decoder package.
internal static class WebRtcNetworkCameraSource
{
    // Accept an exact leaf pin, or a pinned CA only after verifying the full
    // signature chain and hostname against that explicit local trust anchor.
    // No system trust-store changes, network certificate downloads or fallback.
    internal const int MaxCaFileBytes=8192;
    private static bool IsPinnedCa(X509Certificate2 certificate,string pin)
    {
        var now=DateTime.UtcNow;
        return pin.Length==64&&string.Equals(certificate.GetCertHashString(HashAlgorithmName.SHA256),pin,StringComparison.OrdinalIgnoreCase)&&
            certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(e=>e.CertificateAuthority)&&
            now>=certificate.NotBefore.ToUniversalTime()&&now<=certificate.NotAfter.ToUniversalTime();
    }
    // Import a public certificate only, not a private key or a certificate store.
    // The fingerprint obtained independently from the camera is mandatory.
    internal static string ImportCa(byte[] bytes,string pin)
    {
        if(bytes.Length is <1 or >MaxCaFileBytes)throw new CryptographicException("Invalid CA certificate size");
        using var cert=X509CertificateLoader.LoadCertificate(bytes);
        if(!IsPinnedCa(cert,pin))throw new CryptographicException("CA fingerprint, validity or constraints mismatch");
        return Convert.ToBase64String(cert.RawData);
    }
    internal static bool ValidStoredCa(string data,string pin)
    {
        if(data.Length>MaxCaFileBytes*2)return false;
        try{using var cert=X509CertificateLoader.LoadCertificate(Convert.FromBase64String(data));return IsPinnedCa(cert,pin);}
        catch(CryptographicException){return false;}
        catch(FormatException){return false;}
    }
    internal static bool CertificateMatches(X509Certificate2 leaf,X509Chain? peerChain,string pin,SslPolicyErrors errors,string storedCa="")
    {
        if(NetworkCameraSource.CertificateMatches(leaf,pin,errors))return true;
        if(pin.Length==0||(errors & (SslPolicyErrors.RemoteCertificateNameMismatch|SslPolicyErrors.RemoteCertificateNotAvailable))!=0)return false;
        try
        {
            using var imported=storedCa.Length==0?null:X509CertificateLoader.LoadCertificate(Convert.FromBase64String(storedCa));
            if(imported is not null&&!IsPinnedCa(imported,pin))return false;
            var candidates=peerChain is null?new List<X509Certificate2>():peerChain.ChainElements.Cast<X509ChainElement>().Select(e=>e.Certificate)
                .Concat(peerChain.ChainPolicy.ExtraStore.Cast<X509Certificate2>()).ToList();
            if(imported is not null)candidates.Add(imported);
            foreach(var anchor in candidates)
            {
                if(!IsPinnedCa(anchor,pin))continue;
                using var verified=new X509Chain();
                var policy=verified.ChainPolicy;
                policy.TrustMode=X509ChainTrustMode.CustomRootTrust;
                policy.CustomTrustStore.Add(anchor);
                foreach(var item in candidates)policy.ExtraStore.Add(item);
                policy.DisableCertificateDownloads=true;
                policy.RevocationMode=X509RevocationMode.NoCheck;
                policy.VerificationFlags=X509VerificationFlags.NoFlag;
                policy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
                if(verified.Build(leaf)&&verified.ChainElements.Count>0&&string.Equals(
                    verified.ChainElements[verified.ChainElements.Count-1].Certificate.GetCertHashString(HashAlgorithmName.SHA256),pin,StringComparison.OrdinalIgnoreCase))return true;
            }
        }
        catch(CryptographicException){return false;}
        catch(FormatException){return false;}
        return false;
    }
    private sealed record Unit(byte[] Bytes, string Codec, uint Timestamp,long ReceivedAt);
    internal static Task Run(NetworkCameraProfile p, Uri uri, Func<SKBitmap,int,string,double,double?,bool> emit,
        CancellationToken ct, Action<string>? streamCodec,Action<string>? diagnostic=null) => Task.Factory.StartNew(() =>
    {
        try { Read(p,uri,emit,ct,streamCodec,diagnostic); }
        catch(OfferRejectedException ex) when(p.WebRtcCodec=="auto"&&!ct.IsCancellationRequested)
        {
            // A server may reject an offer containing an unsupported codec rather than
            // negotiate a subset. Retry with a new peer and H.264 only, never change TLS.
            var compatible=p.WithDecoder(p.Decoder,p.DecoderFallback);
            compatible.WebRtcCodec="h264";
            try { Read(compatible,uri,emit,ct,streamCodec,diagnostic); }
            catch(OfferRejectedException retry)
            {throw new NetworkCameraException(NetworkCameraState.Unsupported,ex.Message+"\nH.264 retry: "+retry.Message);}
        }
        catch(OfferRejectedException ex)
        {throw new NetworkCameraException(NetworkCameraState.Unsupported,ex.Message);}
    },ct,TaskCreationOptions.LongRunning,TaskScheduler.Default);
    // Read owns the peer, decoder and blocking queue for the entire session. A dedicated
    // worker keeps synchronous waits out of the shared pool used by ICE/DTLS/HTTP callbacks.
    private sealed class OfferRejectedException(string detail):IOException(detail);
    private static void Read(NetworkCameraProfile p, Uri uri, Func<SKBitmap,int,string,double,double?,bool> emit,
        CancellationToken ct, Action<string>? streamCodec,Action<string>? diagnostic)
    {
        using var queue = new SrtAccessUnitQueue();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var gate = new object();
        bool ending = false;
        int malformed = 0;byte[][] headers=[];string? headerCodec=null;
        var cookies=new CookieContainer();
        string wirePost="(not observed)";
        using var handler = new SocketsHttpHandler { AllowAutoRedirect=false, UseProxy=false, UseCookies=true, CookieContainer=cookies,
            SslOptions=new SslClientAuthenticationOptions { EnabledSslProtocols=System.Security.Authentication.SslProtocols.Tls12|System.Security.Authentication.SslProtocols.Tls13 },
            PlaintextStreamFilter=(context,_)=>ValueTask.FromResult<Stream>(new HttpHeaderProbe(context.PlaintextStream,detail=>Volatile.Write(ref wirePost,detail))) };
        string tlsFailure="HTTPS/TLS: certificate validation callback not reached";
        string? rejectedHttpsLeafPin=null;
        handler.SslOptions.RemoteCertificateValidationCallback=(_,remoteCertificate,chain,errors)=>
        {
            using var converted=remoteCertificate is not null and not X509Certificate2?X509CertificateLoader.LoadCertificate(remoteCertificate.GetRawCertData()):null;
            var cert=remoteCertificate as X509Certificate2??converted;
            rejectedHttpsLeafPin=null;
            if(cert is null){tlsFailure="HTTPS/TLS: no peer certificate";return false;}
            if(CertificateMatches(cert,chain,p.Pin,errors,p.WebRtcCaCertificate)){tlsFailure="HTTPS/TLS: peer certificate accepted; handshake failed later";return true;}
            var now=DateTime.UtcNow;
            // Only a currently valid, actually observed leaf can be offered for explicit TOFU.
            // Never offer acceptance for a failed DTLS handshake or an expired certificate.
            if(now>=cert.NotBefore.ToUniversalTime()&&now<=cert.NotAfter.ToUniversalTime()&&
                (errors&SslPolicyErrors.RemoteCertificateNotAvailable)==0)
                rejectedHttpsLeafPin=cert.GetCertHashString(HashAlgorithmName.SHA256);
            tlsFailure=p.Pin.Length==0?"HTTPS/TLS: "+errors:now<cert.NotBefore.ToUniversalTime()?"HTTPS/TLS: certificate not yet valid":now>cert.NotAfter.ToUniversalTime()?"HTTPS/TLS: certificate expired":"HTTPS/TLS: SHA-256 mismatch or pinned CA chain not verified";
            tlsFailure+="\nExpected SHA-256: "+(p.Pin.Length==0?"(system trust)":p.Pin.ToUpperInvariant())+
                "\nReceived leaf SHA-256: "+cert.GetCertHashString(HashAlgorithmName.SHA256)+
                "\nChain SHA-256: "+(chain is null?"(unavailable)":string.Join(" / ",chain.ChainElements.Cast<X509ChainElement>().Select(e=>e.Certificate.GetCertHashString(HashAlgorithmName.SHA256))));
            return false;
        };
        using var client = new HttpClient(handler){Timeout=TimeSpan.FromSeconds(p.TimeoutSeconds)};
        if(p.User.Length>0) client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Basic",Convert.ToBase64String(Encoding.UTF8.GetBytes(p.User+":"+p.Password)));
        client.DefaultRequestHeaders.CacheControl=new CacheControlHeaderValue{NoStore=true,NoCache=true};
        using var pc = new RTCPeerConnection(new RTCConfiguration { iceServers=[], X_UseRtpFeedbackProfile=true });
        Uri? session=null;
        string? csrf=null;
        // Gather independently of SDP serialization: candidates may arrive after createOffer.
        var gatheredCandidates=new ConcurrentDictionary<string,byte>(StringComparer.Ordinal);
        try
        {
            var formats=new List<VideoFormat>();
            if(p.WebRtcCodec!="h264") formats.Add(new VideoFormat(VideoCodecsEnum.H265, 125, 90000));
            if(p.WebRtcCodec!="h265") formats.Add(new VideoFormat(VideoCodecsEnum.H264, 126, 90000){Parameters="profile-level-id=42e01f;level-asymmetry-allowed=1;packetization-mode=1"});
            pc.addTrack(new MediaStreamTrack(formats,MediaStreamStatusEnum.RecvOnly));
            pc.onicecandidate+=candidate=>
            {
                if(candidate is null)return;
                var line=CandidateLine(candidate.ToString());
                if(line is not null&&gatheredCandidates.Count<128)gatheredCandidates.TryAdd(line,0);
            };
            pc.OnVideoFrameReceived+=(_,timestamp,bytes,format)=>
            {
                // SIPSorcery only installs SRTP keys after verifying the remote DTLS fingerprint.
                if(!pc.IsDtlsNegotiationComplete || pc.connectionState!=RTCPeerConnectionState.connected || bytes.Length==0 || bytes.Length>NetworkCameraSource.MaxFrameBytes)return;
                string codec=format.Codec.ToString();
                if(codec is not ("H264" or "H265"))return;
                byte[]? copy=null,assembled=null;
                try
                {
                    lock(gate)
                    {
                        if(ending||stop.IsCancellationRequested)return;
                        copy=bytes.ToArray();
                        if(!HasStartCode(copy))throw new NetworkCameraException(NetworkCameraState.VideoDecodeFailed,"WebRTC: expected Annex B access unit");
                        if(headerCodec!=codec){foreach(var h in headers)CryptographicOperations.ZeroMemory(h);headers=[];headerCodec=codec;queue.Gap();}
                        var segments=AnnexBUnits.Split(copy).ToArray();
                        SharpNetworkCameraSource.UpdateHeaders(codec,segments,ref headers);
                        assembled=SharpNetworkCameraSource.Assemble(codec,segments,headers);
                        bool key=AdaptiveVideoDecoder.Inspect(assembled,codec=="H265").Key;
                        var recovery=queue.Offer(codec,assembled,timestamp,Environment.TickCount64,key);
                        if(recovery is not null)diagnostic?.Invoke("WebRTC RECOVERY "+recovery);
                    }
                }
                catch{Interlocked.Exchange(ref malformed,1);try{stop.Cancel();}catch(ObjectDisposedException){}}
                finally
                {
                    if(copy is not null)CryptographicOperations.ZeroMemory(copy);
                    if(assembled is not null)CryptographicOperations.ZeroMemory(assembled);
                }
            };
            // The decoder worker stays on this thread, just as for SharpRTSP.
            if(LiveVideoSetup.Current.Value is null&&((p.Decoder is "auto" or "hardware" or "software")||p.DecoderFallback))VideoDecoderManager.ProbeAll(false,ct);
            using(var setup=CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
            {
                setup.CancelAfter(TimeSpan.FromSeconds(p.TimeoutSeconds));
                var token=setup.Token;
                // If a viewer URL was entered, derive the observed same-origin session endpoint.
                // WHEP endpoints are otherwise used verbatim. HTML is data only; no JS executes.
                Uri endpoint=uri;
                bool viewerMode=p.WebRtcSignalingMode=="guardian-eye";
                if(viewerMode)
                {
                    using var page=Send(client,HttpMethod.Get,uri,null,null,null,token);
                    RequireSuccess(page,"GET viewer",false);
                    endpoint=new Uri(uri,"session");
                    csrf=FindCsrf(page,ReadText(page,token,512*1024),cookies.GetCookies(endpoint));
                    if(csrf is null)
                        throw new NetworkCameraException(NetworkCameraState.Unsupported,"WebRTC: GET viewer succeeded; X-GE-CSRF token not found in response headers, HTML or scoped cookies. Session POST not sent.");
                }
                // Retain the original library-generated SDP, rather than serializing
                // the parsed localDescription again. Buffer candidates until gathering ends.
                var offer=pc.createOffer();
                while(pc.iceGatheringState!=RTCIceGatheringState.complete)
                    Task.Delay(50,token).GetAwaiter().GetResult();
                foreach(var line in Lines(offer.sdp).Where(l=>l.StartsWith("a=candidate:",StringComparison.Ordinal)))
                    gatheredCandidates.TryAdd(line,0);
                var candidates=gatheredCandidates.Keys.OrderBy(l=>l,StringComparer.Ordinal).ToArray();
                if(candidates.Length==0)throw new NetworkCameraException(NetworkCameraState.Error,"WebRTC: no local ICE candidates");
                // The observed viewer sends an initial offer without candidates. A direct
                // WHEP endpoint may not implement optional Trickle ICE, so send a full offer there.
                string sdp=PrepareOffer(offer.sdp,candidates,viewerMode);
                if(viewerMode)sdp=NormalizeViewerOffer(sdp);
                pc.setLocalDescription(new RTCSessionDescriptionInit{type=RTCSdpType.offer,sdp=sdp}).WaitAsync(token).GetAwaiter().GetResult();
                using var answer=Send(client,HttpMethod.Post,endpoint,sdp,"application/sdp",csrf,token,uri);
                if(answer.StatusCode==HttpStatusCode.UnsupportedMediaType)
                {
                    string detail=DescribeOfferRejection(answer,sdp,p.WebRtcCodec,Volatile.Read(ref wirePost),token);
                    // Compare bodies with the same authenticated HTTP client, endpoint,
                    // and native DTLS/ICE identity. Bounded diagnostic POSTs only after
                    // the H.264-only failure. Never negotiate or consume test sessions.
                    if(viewerMode&&p.WebRtcCodec=="h264"&&!token.IsCancellationRequested)
                    {
                        var browser=BrowserProbeOffer(sdp);
                        detail+="\n"+ProbeBrowserOffer(client,uri,endpoint,csrf,browser,"Firefox-shape",token);
                        if(!token.IsCancellationRequested)
                            detail+="\n"+ProbeBrowserOffer(client,uri,endpoint,csrf,RestrictProbePayloads(browser,true),"Firefox H.264 + RTX",token);
                        if(!token.IsCancellationRequested)
                            detail+="\n"+ProbeBrowserOffer(client,uri,endpoint,csrf,RestrictProbePayloads(browser,false),"Firefox H.264 only",token);
                    }
                    throw new OfferRejectedException(detail+"\nNative SDP (identifiers redacted):\n"+DescribeNativeOffer(sdp));
                }
                RequireSuccess(answer,"POST session",csrf is not null);
                if(answer.StatusCode!=HttpStatusCode.Created||answer.Headers.Location is not {} location)
                    throw new NetworkCameraException(NetworkCameraState.Unsupported,"WebRTC: expected 201 and Location");
                session=new Uri(endpoint,location);
                if(!SameOrigin(uri,session)){session=null;throw new NetworkCameraException(NetworkCameraState.Certificate,"WebRTC: cross-origin session rejected");}
                if(viewerMode&&!ValidViewerSession(session))
                {session=null;throw new NetworkCameraException(NetworkCameraState.Unsupported,"WebRTC: invalid viewer session Location");}
                if(!string.Equals(answer.Content.Headers.ContentType?.MediaType,"application/sdp",StringComparison.OrdinalIgnoreCase))
                    throw new NetworkCameraException(NetworkCameraState.Unsupported,"WebRTC: expected SDP answer");
                string remote=ReadText(answer,token,128*1024);
                var remoteLines=Lines(remote);
                var remoteMedia=remoteLines.Where(l=>l.StartsWith("m=",StringComparison.Ordinal)).ToArray();
                if(remoteMedia.Length!=1||!remoteMedia[0].StartsWith("m=video ",StringComparison.Ordinal)||!remoteMedia[0].Contains(" UDP/TLS/RTP/SAVPF ",StringComparison.Ordinal)||
                    !remoteLines.Any(l=>l.StartsWith("a=fingerprint:sha-256 ",StringComparison.OrdinalIgnoreCase))||!remoteLines.Contains("a=rtcp-mux"))
                    throw new NetworkCameraException(NetworkCameraState.Certificate,"WebRTC: expected encrypted receive-only video");
                var result=pc.setRemoteDescription(new RTCSessionDescriptionInit{type=RTCSdpType.answer,sdp=remote});
                if(result!=SetDescriptionResultEnum.OK)
                    throw new NetworkCameraException(NetworkCameraState.Unsupported,"WebRTC: SDP negotiation rejected ("+result+")");
                // The direct viewer uses its own JSON trickle route, not WHEP PATCH
                // on Location. Direct WHEP endpoints still receive a complete SDP.
                int sent=0,received=0;
                try
                {
                    if(viewerMode)
                        ExchangeViewerIce(client,uri,session,csrf!,pc,sdp,candidates,token,ref sent,ref received);
                    while(pc.connectionState!=RTCPeerConnectionState.connected||!pc.IsDtlsNegotiationComplete)
                    {
                        if(pc.connectionState is RTCPeerConnectionState.failed or RTCPeerConnectionState.closed)
                            throw new NetworkCameraException(NetworkCameraState.Error,"WebRTC: ICE/DTLS connection failed · local candidates sent: "+sent+" · remote candidates received: "+received);
                        Task.Delay(50,token).GetAwaiter().GetResult();
                    }
                }
                catch(OperationCanceledException) when(!ct.IsCancellationRequested&&!stop.IsCancellationRequested)
                {throw new NetworkCameraException(NetworkCameraState.Timeout,"WebRTC: ICE/DTLS timed out · ICE state: "+pc.iceConnectionState+" · local candidates sent: "+sent+" · remote candidates received: "+received);}
            }
            using var decoder=new AdaptiveVideoDecoder(p.Decoder,p.DecoderFallback,streamCodec);
            var watch=Stopwatch.StartNew();long last=-1;uint? origin=null;long epoch=-1,nextStats=0;var governor=new NativeVideoGovernor();
            long deadline=p.TimeoutSeconds*1000L;
            while(true)
            {
                stop.Token.ThrowIfCancellationRequested();
                int remaining=(int)Math.Clamp(deadline-watch.ElapsedMilliseconds,0,60000);
                if(remaining==0)
                {
                    var timeoutStats=queue.Stats(Environment.TickCount64);
                    if(decoder.RecoverLiveTestTimeout(timeoutStats.Ingress,timeoutStats.Skipped,timeoutStats.Age,p.Fps)){deadline=watch.ElapsedMilliseconds+p.TimeoutSeconds*1000L;remaining=p.TimeoutSeconds*1000;}
                    else throw new NetworkCameraException(NetworkCameraState.Timeout,decoder.LastFailure);
                }
                if(watch.ElapsedMilliseconds>=nextStats)
                {
                    nextStats=watch.ElapsedMilliseconds+1000;var stats=queue.Stats(Environment.TickCount64);
                    decoder.ObserveLive(stats.Ingress,stats.Skipped,stats.Age,p.Fps);
                    if(NetworkCameraSource.CollectDiagnostics)diagnostic?.Invoke(FormattableString.Invariant($"WebRTC PIPE queue age {stats.Age} ms / depth {stats.Count} / AU {stats.Ingress} / skipped {stats.Skipped} / disposable {stats.Disposable}")+queue.Structure()+governor.Report()+decoder.ColorReport);
                }
                if(decoder.TakeReadyColor() is { } ready)
                {
                    if(!queue.IsCurrent(epoch)){ScannerPixels.ClearAndDispose(ready);continue;}
                    if(!pc.IsDtlsNegotiationComplete||pc.connectionState!=RTCPeerConnectionState.connected)
                    {ScannerPixels.ClearAndDispose(ready);throw new NetworkCameraException(NetworkCameraState.Certificate,"WebRTC: secure session closed");}
                    long presented=watch.ElapsedMilliseconds;
                    // An asynchronous fixed-FPS GPU pipeline may finish multiple queued pictures.
                    // Enforce the output cap at publication as well as at submission.
                    if(p.Fps>0&&last>=0&&presented-last<1000d/p.Fps){ScannerPixels.ClearAndDispose(ready);continue;}
                    double interval=last<0?presented:presented-last;last=presented;deadline=presented+p.TimeoutSeconds*1000L;
                    governor.Published(presented,decoder.OutputTime);
                    if(emit(ready,checked(ready.Width*ready.Height*4),"WebRTC / "+decoder.Format,interval,null))return;
                    continue;
                }
                using var unit=queue.Take(Math.Min(remaining,50),stop.Token);
                if(unit is null)continue;
                if(unit.Epoch!=epoch){if(epoch>=0)decoder.RecoverAtRandomAccess();epoch=unit.Epoch;}
                {
                    if(!pc.IsDtlsNegotiationComplete||pc.connectionState!=RTCPeerConnectionState.connected)throw new NetworkCameraException(NetworkCameraState.Certificate,"WebRTC: secure session closed");
                    var now=watch.ElapsedMilliseconds;
                    long age=Math.Max(0,Environment.TickCount64-unit.At);
                    bool due=governor.Due(p,now,age,unit.Key)&&LiveVideoTiming.CompressedFresh(unit.At,Environment.TickCount64);
                    uint timestamp=unchecked((uint)(unit.Time??0));origin??=timestamp;
                    long time=(long)unchecked((int)(timestamp-origin.Value))*10_000_000L/90_000;
                    var timer=Stopwatch.StartNew();
                    // The RTP depacketizer must supply Annex B access units; never reinterpret unknown bytes.
                    if(!HasStartCode(unit.Bytes))throw new NetworkCameraException(NetworkCameraState.VideoDecodeFailed,"WebRTC: expected Annex B access unit");
                    if(age>=250&&unit.Disposable){queue.MarkConsumerDiscard();continue;}
                    var image=decoder.Decode(unit.Codec,unit.Bytes,time,due,governor.Pressure,p.Fps==0,queue.WakeConsumer);
                    governor.Observe(timer.Elapsed.TotalMilliseconds,due?image is null?(bool?)null:true:false);
                    if(image is null)continue;
                    if(!queue.IsCurrent(unit.Epoch)){ScannerPixels.ClearAndDispose(image);continue;}
                    double decodeMs=timer.Elapsed.TotalMilliseconds;governor.Published(now,decoder.OutputTime??(unit.Time is long pts?(long)unchecked((int)(unchecked((uint)pts)-(origin??unchecked((uint)pts))))*10_000_000L/90_000:null));long complete=watch.ElapsedMilliseconds;
                    double elapsed=last<0?complete:complete-last;last=complete;deadline=complete+p.TimeoutSeconds*1000L;
                    if(emit(image,unit.Bytes.Length,"WebRTC / "+decoder.Format,elapsed,decodeMs))return;
                }
            }
        }
        catch(HttpRequestException ex) when(ex.HttpRequestError==HttpRequestError.SecureConnectionError)
        {throw new NetworkCameraException(NetworkCameraState.Certificate,tlsFailure+" · "+NetworkCameraSource.SafeFailure(ex)){RejectedHttpsLeafPin=rejectedHttpsLeafPin};}
        catch(OperationCanceledException) when(Volatile.Read(ref malformed)!=0&&!ct.IsCancellationRequested)
        {throw new NetworkCameraException(NetworkCameraState.VideoDecodeFailed,"WebRTC: malformed compressed frame");}
        finally
        {
            lock(gate){ending=true;queue.Complete();foreach(var h in headers)CryptographicOperations.ZeroMemory(h);headers=[];}
            try{pc.close();}catch{}
            if(session is not null)
            {
                try{using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(2));using var response=Send(client,HttpMethod.Delete,session,null,null,csrf,cleanup.Token,uri);}catch{}
            }
        }
    }
    private static bool HasStartCode(byte[] b)=>b.Length>=4&&b[0]==0&&b[1]==0&&(b[2]==1||b[2]==0&&b[3]==1);
    private static string[] Lines(string value)=>value.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
    private static bool SameOrigin(Uri a,Uri b)=>b.Scheme=="https"&&a.IdnHost.Equals(b.IdnHost,StringComparison.OrdinalIgnoreCase)&&a.Port==b.Port&&b.UserInfo.Length==0&&b.Fragment.Length==0;
    private static HttpResponseMessage Send(HttpClient client,HttpMethod method,Uri address,string? body,string? type,string? csrf,CancellationToken ct,Uri? viewer=null,EntityTagHeaderValue? etag=null)
    {
        using var req=new HttpRequestMessage(method,address)
        {
            Version=HttpVersion.Version11,
            VersionPolicy=HttpVersionPolicy.RequestVersionExact
        };
        req.Headers.Accept.ParseAdd("*/*");
        if(etag is not null)req.Headers.IfMatch.Add(etag);
        if(body is not null)
        {
            // SDP is raw UTF-8, without BOM, charset parameter or chunked framing.
            var bytes=Encoding.UTF8.GetBytes(body);
            req.Content=new ByteArrayContent(bytes);
            req.Content.Headers.ContentType=new MediaTypeHeaderValue(type!);
            req.Content.Headers.ContentLength=bytes.Length;
        }
        if(csrf is not null)req.Headers.Add("X-GE-CSRF",csrf);
        if(viewer is not null)
        {
            if(!SameOrigin(viewer,address))throw new NetworkCameraException(NetworkCameraState.Certificate,"WebRTC: cross-origin signaling rejected");
            req.Headers.Referrer=viewer;req.Headers.Add("Origin",viewer.GetLeftPart(UriPartial.Authority));
        }
        return client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct).GetAwaiter().GetResult();
    }
    // Contract observed in the camera's viewer.js: an authenticated JSON PATCH
    // per local UDP host RTP candidate, and cursor-based GET for remote candidates.
    // No browser, JavaScript execution, external ICE service or reflection-based JSON.
    internal static bool ValidViewerSession(Uri session)=>session.Query.Length==0&&
        Regex.IsMatch(session.AbsolutePath,@"^/ge/webrtc/session/[0-9a-f]{48}$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    private static bool IsUdpHostRtp(string line)
    {
        var f=line.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        return f.Length>=8&&f[0].StartsWith("a=candidate:",StringComparison.Ordinal)&&f[0].Length>12&&f[1]=="1"&&
            f[2].Equals("udp",StringComparison.OrdinalIgnoreCase)&&uint.TryParse(f[3],out _)&&
            int.TryParse(f[5],out int port)&&port is >0 and <=65535&&
            f[6].Equals("typ",StringComparison.OrdinalIgnoreCase)&&f[7].Equals("host",StringComparison.OrdinalIgnoreCase);
    }
    internal static string CreateViewerCandidateJson(int sequence,string mid,string line)
    {
        if(sequence<0||!IsUdpHostRtp(line)||CandidateLine(line)!=line)
            throw new NetworkCameraException(NetworkCameraState.Unsupported,"WebRTC: invalid local viewer ICE candidate");
        using var data=new MemoryStream();
        using(var writer=new Utf8JsonWriter(data))
        {
            writer.WriteStartObject();writer.WriteNumber("sequence",sequence);writer.WriteStartArray("candidates");
            writer.WriteStartObject();writer.WriteString("sdpMid",mid);writer.WriteNumber("sdpMLineIndex",0);
            writer.WriteString("candidate",line[2..]);writer.WriteEndObject();writer.WriteEndArray();writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(data.ToArray());
    }
    internal static (int Sequence,RTCIceCandidateInit Candidate)[] ReadViewerCandidates(string json,int after,string mid)
    {
        try
        {
            using var document=JsonDocument.Parse(json,new JsonDocumentOptions{MaxDepth=12});
            if(document.RootElement.ValueKind!=JsonValueKind.Object||
                !document.RootElement.TryGetProperty("candidates",out var items)||items.ValueKind!=JsonValueKind.Array||items.GetArrayLength()>128)
                throw new FormatException();
            var result=new List<(int,RTCIceCandidateInit)>();
            foreach(var item in items.EnumerateArray())
            {
                if(item.ValueKind!=JsonValueKind.Object||!item.TryGetProperty("sequence",out var seq)||!seq.TryGetInt32(out int number)||number<=after||
                    !item.TryGetProperty("sdpMid",out var m)||m.ValueKind!=JsonValueKind.String||m.GetString()!=mid||
                    !item.TryGetProperty("sdpMLineIndex",out var index)||!index.TryGetInt32(out int i)||i!=0||
                    !item.TryGetProperty("candidate",out var candidate)||candidate.ValueKind!=JsonValueKind.String)
                    throw new FormatException();
                var raw=candidate.GetString()!;
                if(!raw.StartsWith("candidate:",StringComparison.Ordinal)||CandidateLine(raw) is not {} line||!IsUdpHostRtp(line))
                    throw new FormatException();
                result.Add((number,new RTCIceCandidateInit{candidate=raw,sdpMid=mid,sdpMLineIndex=0}));after=number;
            }
            return result.ToArray();
        }
        catch(Exception ex) when(ex is JsonException or FormatException or InvalidOperationException)
        {throw new NetworkCameraException(NetworkCameraState.Unsupported,"WebRTC: invalid viewer ICE JSON response");}
    }
    private static void ExchangeViewerIce(HttpClient client,Uri viewer,Uri session,string csrf,RTCPeerConnection pc,
        string offer,string[] candidates,CancellationToken ct,ref int sent,ref int received)
    {
        var mid=Lines(offer).First(l=>l.StartsWith("a=mid:",StringComparison.Ordinal))[6..];
        var ice=new Uri(session.AbsoluteUri+"/ice",UriKind.Absolute);
        var local=candidates.Where(IsUdpHostRtp).Distinct(StringComparer.Ordinal).ToArray();
        if(local.Length is <1 or >16)throw new NetworkCameraException(NetworkCameraState.Unsupported,"WebRTC: expected 1–16 local UDP host RTP candidates");
        bool IceConnected()=>pc.iceConnectionState==RTCIceConnectionState.connected||pc.connectionState==RTCPeerConnectionState.connected;
        foreach(var candidate in local)
        {
            string body=CreateViewerCandidateJson(sent,mid,candidate);
            using var request=CancellationTokenSource.CreateLinkedTokenSource(ct);request.CancelAfter(TimeSpan.FromSeconds(8));
            using var response=Send(client,HttpMethod.Patch,ice,body,"application/json",csrf,request.Token,viewer);
            RequireSuccess(response,"PATCH viewer /ice JSON",true);sent++;
        }
        int after=-1;
        using var poll=CancellationTokenSource.CreateLinkedTokenSource(ct);
        // A successful host pair may arrive during a long poll. Stop optional
        // polling without stopping the live peer or swallowing explicit HTTP errors.
        void OnIce(RTCIceConnectionState state){if(state==RTCIceConnectionState.connected)try{poll.Cancel();}catch(ObjectDisposedException){}}
        pc.oniceconnectionstatechange+=OnIce;
        try
        {
            while(!IceConnected())
            {
                ct.ThrowIfCancellationRequested();
                if(pc.connectionState is RTCPeerConnectionState.failed or RTCPeerConnectionState.closed)
                    throw new NetworkCameraException(NetworkCameraState.Error,"WebRTC: viewer ICE failed · local candidates sent: "+sent+" · remote candidates received: "+received);
                var address=new Uri(ice.AbsoluteUri+"?after="+after.ToString(System.Globalization.CultureInfo.InvariantCulture));
                using var response=Send(client,HttpMethod.Get,address,null,null,null,poll.Token,viewer);
                RequireSuccess(response,"GET viewer /ice JSON",false);
                if(response.StatusCode==HttpStatusCode.OK)
                {
                    if(!string.Equals(response.Content.Headers.ContentType?.MediaType,"application/json",StringComparison.OrdinalIgnoreCase))
                        throw new NetworkCameraException(NetworkCameraState.Unsupported,"WebRTC: expected viewer ICE JSON");
                    foreach(var item in ReadViewerCandidates(ReadText(response,poll.Token,128*1024),after,mid))
                    {
                        if(received>=128)throw new NetworkCameraException(NetworkCameraState.Unsupported,"WebRTC: too many remote ICE candidates");
                        pc.addIceCandidate(item.Candidate);after=item.Sequence;received++;
                    }
                }
                else if(response.StatusCode!=HttpStatusCode.NoContent)
                    throw new NetworkCameraException(NetworkCameraState.Unsupported,"WebRTC: unexpected viewer ICE polling response");
                if(!IceConnected())Task.Delay(350,poll.Token).GetAwaiter().GetResult();
            }
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested&&IceConnected()){}
        catch(HttpRequestException ex) when(ex.HttpRequestError!=HttpRequestError.SecureConnectionError&&!ct.IsCancellationRequested&&IceConnected()){}
        finally{pc.oniceconnectionstatechange-=OnIce;}
    }
    // Normalize candidate framing without changing the candidate identity or credentials.
    private static string? CandidateLine(string value)
    {
        value=value.Trim();
        if(value.Length is <1 or >2048||value.Any(char.IsControl))return null;
        if(value.StartsWith("a=candidate:",StringComparison.Ordinal))return value;
        if(value.StartsWith("candidate:",StringComparison.Ordinal))return "a="+value;
        return "a=candidate:"+value;
    }
    private static string SdpText(IEnumerable<string> lines)=>string.Join("\r\n",lines)+"\r\n";
    internal static string PrepareOffer(string original,string[] candidates,bool trickle)
    {
        var lines=Lines(original).Where(l=>!l.StartsWith("a=candidate:",StringComparison.Ordinal)&&l!="a=end-of-candidates").ToList();
        int media=lines.FindIndex(l=>l.StartsWith("m=",StringComparison.Ordinal));
        if(media<0||lines.Count(l=>l.StartsWith("m=",StringComparison.Ordinal))!=1||!lines[media].StartsWith("m=video ",StringComparison.Ordinal)||
            !lines[media].Contains(" UDP/TLS/RTP/SAVPF ",StringComparison.Ordinal)||!lines.Contains("a=recvonly")||!lines.Contains("a=rtcp-mux")||
            !lines.Contains("a=setup:actpass")||!lines.Any(l=>l.StartsWith("a=fingerprint:sha-256 ",StringComparison.OrdinalIgnoreCase))||
            !lines.Any(l=>l.StartsWith("a=mid:",StringComparison.Ordinal)))
            throw new NetworkCameraException(NetworkCameraState.Unsupported,"WebRTC: invalid receive-only encrypted SDP offer");
        if(trickle)
        {
            // JSEP placeholder address/port until candidate exchange. Preserve the
            // generated media ID, ICE credentials, DTLS fingerprint and codec mapping.
            var fields=lines[media].Split(' ',StringSplitOptions.RemoveEmptyEntries);
            fields[1]="9";lines[media]=string.Join(" ",fields);
            for(int i=0;i<lines.Count;i++)if(lines[i].StartsWith("c=IN IP",StringComparison.Ordinal))lines[i]="c=IN IP4 0.0.0.0";
            if(!lines.Any(l=>l.StartsWith("a=ice-options:",StringComparison.Ordinal)&&l[14..].Split(' ',StringSplitOptions.RemoveEmptyEntries).Contains("trickle")))
                lines.Insert(media,"a=ice-options:trickle");
        }
        else
        {
            // Standard direct WHEP offers can carry the complete local candidate list.
            lines.AddRange(candidates);lines.Add("a=end-of-candidates");
        }
        return SdpText(lines);
    }
    // The camera accepted the browser-shaped control over this same HTTPS client.
    // Normalize the real offer, not its capabilities: keep the native peer's ICE,
    // DTLS and payload IDs. Do not copy browser-only codecs, RTX, FEC or extensions.
    internal static string NormalizeViewerOffer(string native)
    {
        var lines=Lines(native);
        string Required(string prefix)=>lines.FirstOrDefault(l=>l.StartsWith(prefix,StringComparison.Ordinal))??
            throw new NetworkCameraException(NetworkCameraState.Unsupported,"WebRTC: missing local SDP field "+prefix);
        var origin=Required("o=").Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(origin.Length!=6||!ulong.TryParse(origin[1],out _)||!ulong.TryParse(origin[2],out _))
            throw new NetworkCameraException(NetworkCameraState.Unsupported,"WebRTC: invalid local SDP origin");
        string media=Required("m=video "),mid=Required("a=mid:");
        var payloads=media.Split(' ',StringSplitOptions.RemoveEmptyEntries).Skip(3).ToHashSet(StringComparer.Ordinal);
        if(payloads.Count==0)throw new NetworkCameraException(NetworkCameraState.Unsupported,"WebRTC: empty local video format list");
        bool ForPayload(string line,string prefix)
        {
            if(!line.StartsWith(prefix,StringComparison.Ordinal))return false;
            int end=line.IndexOf(' ',prefix.Length);
            return end>prefix.Length&&payloads.Contains(line[prefix.Length..end]);
        }
        var maps=lines.Where(l=>ForPayload(l,"a=rtpmap:")).ToArray();
        if(maps.Length!=payloads.Count||maps.Any(l=>!l.EndsWith(" H264/90000",StringComparison.OrdinalIgnoreCase)&&!l.EndsWith(" H265/90000",StringComparison.OrdinalIgnoreCase)))
            throw new NetworkCameraException(NetworkCameraState.Unsupported,"WebRTC: unexpected local video payload mapping");
        var normalized=new List<string>{"v=0","o=- "+origin[1]+" "+origin[2]+" IN IP4 0.0.0.0","s=-","t=0 0",
            Required("a=fingerprint:sha-256 "),"a=group:BUNDLE "+mid[6..],"a=ice-options:trickle","a=msid-semantic:WMS *",
            media,"c=IN IP4 0.0.0.0","a=recvonly"};
        var extensions=lines.Where(l=>l.StartsWith("a=extmap:",StringComparison.Ordinal)).ToArray();
        normalized.AddRange(extensions);
        normalized.AddRange(lines.Where(l=>ForPayload(l,"a=fmtp:")));
        normalized.Add(Required("a=ice-pwd:"));normalized.Add(Required("a=ice-ufrag:"));normalized.Add(mid);
        // transport-cc without its negotiated RTP header extension is not useful.
        bool twcc=extensions.Any(l=>l.Contains("transport-wide-cc",StringComparison.Ordinal));
        normalized.AddRange(lines.Where(l=>ForPayload(l,"a=rtcp-fb:")&&(twcc||!l.EndsWith(" transport-cc",StringComparison.Ordinal))));
        normalized.Add("a=rtcp-mux");
        if(lines.Contains("a=rtcp-rsize"))normalized.Add("a=rtcp-rsize");
        normalized.AddRange(maps);
        normalized.Add("a=setup:actpass");
        normalized.AddRange(lines.Where(l=>l.StartsWith("a=ssrc:",StringComparison.Ordinal)));
        return SdpText(normalized);
    }

    // A server need not implement Trickle ICE. Use the same accepted SDP framing
    // and include the gathered local candidates in the initial offer instead.
    internal static string CompleteViewerOffer(string normalized,string[] candidates)
    {
        var lines=Lines(normalized).Where(l=>!l.StartsWith("a=ice-options:",StringComparison.Ordinal)&&
            !l.StartsWith("a=candidate:",StringComparison.Ordinal)&&l!="a=end-of-candidates").ToList();
        int media=lines.FindIndex(l=>l.StartsWith("m=video ",StringComparison.Ordinal));
        int connection=lines.FindIndex(l=>l.StartsWith("c=IN IP",StringComparison.Ordinal));
        if(media<0||connection<0||candidates.Length==0)
            throw new NetworkCameraException(NetworkCameraState.Unsupported,"WebRTC: incomplete local ICE offer");
        // Set the SDP default destination to a real RTP component candidate.
        // All gathered candidates, not just the default one, are advertised below.
        IPAddress? address=null;int port=0;uint priority=0;
        foreach(var candidate in candidates)
        {
            var fields=candidate.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            if(fields.Length<8||!fields[0].StartsWith("a=candidate:",StringComparison.Ordinal)||fields[1]!="1"||
                !fields[2].Equals("udp",StringComparison.OrdinalIgnoreCase)||!uint.TryParse(fields[3],out var value)||
                !IPAddress.TryParse(fields[4],out var ip)||!int.TryParse(fields[5],out var candidatePort)||candidatePort is <1 or >65535)continue;
            if(address is null||value>priority){address=ip;port=candidatePort;priority=value;}
        }
        if(address is null)throw new NetworkCameraException(NetworkCameraState.Unsupported,"WebRTC: no usable local UDP ICE candidate for complete offer");
        var mediaFields=lines[media].Split(' ',StringSplitOptions.RemoveEmptyEntries);
        mediaFields[1]=port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        lines[media]=string.Join(" ",mediaFields);
        lines[connection]="c=IN "+(address.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork?"IP4 ":"IP6 ")+address;
        lines.AddRange(candidates.Distinct(StringComparer.Ordinal));lines.Add("a=end-of-candidates");
        return SdpText(lines);
    }

    internal static string CreateIceFragment(string offer,string[] candidates)
    {
        var lines=Lines(offer);
        string Required(string prefix)=>lines.FirstOrDefault(l=>l.StartsWith(prefix,StringComparison.Ordinal))??
            throw new NetworkCameraException(NetworkCameraState.Unsupported,"WebRTC: missing "+prefix+" in local SDP");
        var fragment=new List<string>{Required("a=ice-ufrag:"),Required("a=ice-pwd:")};
        fragment.Add(Required("m=video "));fragment.Add(Required("a=mid:"));
        fragment.AddRange(candidates);fragment.Add("a=end-of-candidates");
        return SdpText(fragment);
    }

    internal static void SignalingSelfTest()
    {
        var legacyViewer=new NetworkCameraProfile{Name="Viewer",Address="https://example.invalid/ge/webrtc/",WebRtc=true};
        var legacyWhep=new NetworkCameraProfile{Name="WHEP",Address="https://example.invalid/whep",WebRtc=true};
        if(legacyViewer.WebRtcSignalingMode!="guardian-eye"||legacyWhep.WebRtcSignalingMode!="whep")
            throw new InvalidOperationException("WebRTC legacy signaling migration failed");
        legacyViewer.WebRtcSignaling="whep";
        legacyWhep.WebRtcSignaling="guardian-eye";
        if(legacyViewer.WebRtcSignalingMode!="whep"||!legacyViewer.Validate(out _)||legacyWhep.Validate(out _))
            throw new InvalidOperationException("WebRTC explicit signaling selection or endpoint validation failed");
        legacyWhep.Address="https://example.invalid/ge/webrtc/";
        if(!legacyWhep.Validate(out _))throw new InvalidOperationException("WebRTC explicit Guardian Eye profile rejected");
        var jsonProfiles=JsonSerializer.Serialize(new List<NetworkCameraProfile>{legacyViewer,legacyWhep},NetworkCameraJson.Default.ListNetworkCameraProfile);
        var restored=JsonSerializer.Deserialize(jsonProfiles,NetworkCameraJson.Default.ListNetworkCameraProfile);
        if(restored is not {Count:2}||restored[0].WebRtcSignaling!="whep"||restored[1].WebRtcSignaling!="guardian-eye")
            throw new InvalidOperationException("WebRTC signaling persistence failed");
        // Synthetic one-track SDP; no actual address, certificate or ICE credentials.
        string candidate="a=candidate:1 1 udp 2122260223 192.0.2.1 12345 typ host";
        string input=SdpText(new[]{"v=0","o=- 1 1 IN IP4 0.0.0.0","s=-","t=0 0","a=group:BUNDLE 0",
            "m=video 12345 UDP/TLS/RTP/SAVPF 126","c=IN IP4 192.0.2.1","a=mid:0","a=recvonly","a=rtcp-mux",
            "a=setup:actpass","a=fingerprint:sha-256 "+string.Join(":",Enumerable.Repeat("00",32)),"a=ice-ufrag:test","a=ice-pwd:"+new string('p',22),
            "a=rtpmap:126 H264/90000","a=rtcp-fb:126 transport-cc","a=fmtp:126 packetization-mode=1",candidate,"a=end-of-candidates"});
        var json=CreateViewerCandidateJson(0,"0",candidate);
        using(var doc=JsonDocument.Parse(json))
        {
            var entry=doc.RootElement.GetProperty("candidates")[0];
            if(doc.RootElement.GetProperty("sequence").GetInt32()!=0||entry.GetProperty("sdpMid").GetString()!="0"||
                entry.GetProperty("sdpMLineIndex").GetInt32()!=0||entry.GetProperty("candidate").GetString()!=candidate[2..])
                throw new InvalidOperationException("WebRTC viewer JSON PATCH self-test failed");
        }
        string polled="{\"candidates\":[{\"sequence\":0,\"sdpMid\":\"0\",\"sdpMLineIndex\":0,\"candidate\":\""+candidate[2..]+"\"}]}";
        var parsed=ReadViewerCandidates(polled,-1,"0");
        if(parsed.Length!=1||parsed[0].Sequence!=0||parsed[0].Candidate.candidate!=candidate[2..]||
            IsUdpHostRtp(candidate.Replace(" udp "," tcp ",StringComparison.Ordinal))||
            IsUdpHostRtp(candidate.Replace(" typ host"," typ relay",StringComparison.Ordinal))||
            !ValidViewerSession(new Uri("https://example.invalid/ge/webrtc/session/"+new string('a',48)))||
            ValidViewerSession(new Uri("https://example.invalid/ge/webrtc/session/"+new string('a',48)+"/ice")))
            throw new InvalidOperationException("WebRTC viewer ICE contract self-test failed");
        try{ReadViewerCandidates(polled,0,"0");throw new InvalidOperationException("WebRTC stale viewer ICE cursor accepted");}
        catch(NetworkCameraException ex) when(ex.State==NetworkCameraState.Unsupported){}
        var offer=PrepareOffer(input,[candidate],true);
        var fragment=CreateIceFragment(offer,[candidate]);
        var complete=PrepareOffer(input,[candidate],false);
        var control=BrowserProbeOffer(offer);
        var safe=DescribeNativeOffer(offer);
        var normalized=NormalizeViewerOffer(offer.Replace("a=mid:0", "a=ice-options:ice2,trickle\r\na=mid:0",StringComparison.Ordinal));
        var normalizedLines=Lines(normalized);
        var fullViewer=Lines(CompleteViewerOffer(normalized,[candidate,candidate]));
        if(!fullViewer.Contains("m=video 12345 UDP/TLS/RTP/SAVPF 126")||!fullViewer.Contains("c=IN IP4 192.0.2.1")||
            fullViewer.Count(l=>l==candidate)!=1||fullViewer[^1]!="a=end-of-candidates"||
            fullViewer.Any(l=>l.StartsWith("a=ice-options:",StringComparison.Ordinal))||
            !fullViewer.Contains("a=ice-ufrag:test")||!fullViewer.Contains("a=ice-pwd:"+new string('p',22))||
            !fullViewer.Contains("a=fingerprint:sha-256 "+string.Join(":",Enumerable.Repeat("00",32))))
            throw new InvalidOperationException("WebRTC complete viewer ICE offer self-test failed");
        var reduced=Lines(RestrictProbePayloads(control,false));
        var withRtx=Lines(RestrictProbePayloads(control,true));
        if(normalizedLines.Count(l=>l.StartsWith("a=ice-options:",StringComparison.Ordinal))!=1||
            !normalizedLines.Contains("a=ice-options:trickle")||!normalizedLines.Contains("a=msid-semantic:WMS *")||
            !normalizedLines.Contains("a=rtpmap:126 H264/90000")||normalizedLines.Count(l=>l.StartsWith("a=rtpmap:",StringComparison.Ordinal))!=1||
            !normalizedLines.Contains("a=fmtp:126 packetization-mode=1")||normalizedLines.Contains("a=rtcp-fb:126 transport-cc")||
            !normalizedLines.Contains("a=ice-ufrag:test")||!normalizedLines.Contains("a=ice-pwd:"+new string('p',22))||
            !normalizedLines.Contains("a=fingerprint:sha-256 "+string.Join(":",Enumerable.Repeat("00",32)))||
            !normalized.StartsWith("v=0\r\no=- 1 1 IN IP4 0.0.0.0\r\ns=-\r\n",StringComparison.Ordinal)||
            !fragment.StartsWith("a=ice-ufrag:test\r\na=ice-pwd:",StringComparison.Ordinal)||
            reduced.Count(l=>l.StartsWith("a=rtpmap:",StringComparison.Ordinal))!=1||
            withRtx.Count(l=>l.StartsWith("a=rtpmap:",StringComparison.Ordinal))!=2||!withRtx.Contains("a=fmtp:127 apt=126"))
            throw new InvalidOperationException("WebRTC live SDP normalization self-test failed");
        if(!Lines(control).Contains("a=rtpmap:126 H264/90000")||!Lines(control).Contains("a=rtpmap:120 VP8/90000")||
            !Lines(control).Contains("a=ice-ufrag:test")||!Lines(control).Contains("a=ice-pwd:"+new string('p',22))||
            !Lines(control).Contains("a=fingerprint:sha-256 "+string.Join(":",Enumerable.Repeat("00",32)))||
            Lines(control).Any(l=>l.StartsWith("a=candidate:",StringComparison.Ordinal))||!control.EndsWith("\r\n",StringComparison.Ordinal)||
            safe.Contains(new string('p',22),StringComparison.Ordinal)||safe.Contains("a=ice-ufrag:test",StringComparison.Ordinal)||
            !safe.Contains("a=rtpmap:126 H264/90000",StringComparison.Ordinal))
            throw new InvalidOperationException("WebRTC browser comparison self-test failed");
        if(Lines(offer).Any(l=>l.StartsWith("a=candidate:",StringComparison.Ordinal)||l=="a=end-of-candidates")||
            !offer.Contains("m=video 9 UDP/TLS/RTP/SAVPF 126\r\n",StringComparison.Ordinal)||!offer.Contains("a=ice-options:trickle\r\n",StringComparison.Ordinal)||
            !fragment.Contains("a=mid:0\r\n",StringComparison.Ordinal)||!fragment.Contains("a=ice-ufrag:test\r\n",StringComparison.Ordinal)||
            !fragment.Contains(candidate+"\r\n",StringComparison.Ordinal)||!fragment.EndsWith("a=end-of-candidates\r\n",StringComparison.Ordinal)||
            Lines(complete).Count(l=>l==candidate)!=1||CandidateLine(candidate[2..])!=candidate||!offer.EndsWith("\r\n",StringComparison.Ordinal))
            throw new InvalidOperationException("WebRTC signaling framing self-test failed");
    }

    // The previously accepted Firefox offer, with all session-specific values
    // regenerated or taken from the current native peer. Diagnostic only: the
    // listed browser codecs/extensions are NOT advertised in a real native session.
    internal static string BrowserProbeOffer(string native)
    {
        var lines=Lines(native);
        string Required(string prefix)=>lines.FirstOrDefault(l=>l.StartsWith(prefix,StringComparison.Ordinal))??
            throw new NetworkCameraException(NetworkCameraState.Unsupported,"WebRTC: missing local SDP identity for comparison");
        string fingerprint=Required("a=fingerprint:sha-256 ");
        string ufrag=Required("a=ice-ufrag:");
        string pwd=Required("a=ice-pwd:");
        string originId=DateTime.UtcNow.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string ssrc=RandomNumberGenerator.GetInt32(1,int.MaxValue).ToString(System.Globalization.CultureInfo.InvariantCulture);
        string cname=Guid.NewGuid().ToString("B");
        const string template="""
            v=0
            o=mozilla...THIS_IS_SDPARTA-99.0 $ORIGIN$ 0 IN IP4 0.0.0.0
            s=-
            t=0 0
            a=extmap-allow-mixed
            $FINGERPRINT$
            a=group:BUNDLE 0
            a=ice-options:trickle
            a=msid-semantic:WMS *
            m=video 9 UDP/TLS/RTP/SAVPF 126 127 120 124 123 122 119 121 125 97 98 105 106 103 104 99 100
            c=IN IP4 0.0.0.0
            a=recvonly
            a=extmap:3 urn:ietf:params:rtp-hdrext:sdes:mid
            a=extmap:4 http://www.webrtc.org/experiments/rtp-hdrext/abs-send-time
            a=extmap:5 urn:ietf:params:rtp-hdrext:toffset
            a=extmap:6/recvonly http://www.webrtc.org/experiments/rtp-hdrext/playout-delay
            a=extmap:7 http://www.ietf.org/id/draft-holmer-rmcat-transport-wide-cc-extensions-01
            a=extmap:8 urn:3gpp:video-orientation
            a=extmap:9/recvonly https://aomediacodec.github.io/av1-rtp-spec/#dependency-descriptor-rtp-header-extension
            a=fmtp:126 profile-level-id=42e01f;level-asymmetry-allowed=1;packetization-mode=1
            a=fmtp:97 profile-level-id=42e01f;level-asymmetry-allowed=1
            a=fmtp:105 profile-level-id=42001f;level-asymmetry-allowed=1;packetization-mode=1
            a=fmtp:103 profile-level-id=42001f;level-asymmetry-allowed=1
            a=fmtp:99 profile=0;level-idx=9;tier=0
            a=fmtp:127 apt=126
            a=fmtp:120 max-fs=12288;max-fr=60
            a=fmtp:124 apt=120
            a=fmtp:119 apt=122
            a=fmtp:121 max-fs=12288;max-fr=60
            a=fmtp:125 apt=121
            a=fmtp:98 apt=97
            a=fmtp:106 apt=105
            a=fmtp:104 apt=103
            a=fmtp:100 apt=99
            $PWD$
            $UFRAG$
            a=mid:0
            $FEEDBACK$
            a=rtcp-mux
            a=rtcp-rsize
            a=rtpmap:126 H264/90000
            a=rtpmap:127 rtx/90000
            a=rtpmap:120 VP8/90000
            a=rtpmap:124 rtx/90000
            a=rtpmap:123 ulpfec/90000
            a=rtpmap:122 red/90000
            a=rtpmap:119 rtx/90000
            a=rtpmap:121 VP9/90000
            a=rtpmap:125 rtx/90000
            a=rtpmap:97 H264/90000
            a=rtpmap:98 rtx/90000
            a=rtpmap:105 H264/90000
            a=rtpmap:106 rtx/90000
            a=rtpmap:103 H264/90000
            a=rtpmap:104 rtx/90000
            a=rtpmap:99 AV1/90000
            a=rtpmap:100 rtx/90000
            a=setup:actpass
            a=ssrc:$SSRC$ cname:$CNAME$
            """;
        var feedback=new List<string>();
        foreach(int id in new[]{126,97,105,103,120,123,122,121,99})
        {
            var types=id is 123 or 122?new[]{"nack","nack pli","transport-cc"}:new[]{"nack","nack pli","ccm fir","goog-remb","transport-cc"};
            foreach(var type in types)feedback.Add("a=rtcp-fb:"+id+" "+type);
        }
        string offer=template.Replace("$ORIGIN$",originId,StringComparison.Ordinal).Replace("$SSRC$",ssrc,StringComparison.Ordinal)
            .Replace("$CNAME$",cname,StringComparison.Ordinal).Replace("$FEEDBACK$",string.Join("\n",feedback),StringComparison.Ordinal)
            .Replace("$FINGERPRINT$",fingerprint,StringComparison.Ordinal).Replace("$UFRAG$",ufrag,StringComparison.Ordinal).Replace("$PWD$",pwd,StringComparison.Ordinal);
        return SdpText(Lines(offer));
    }
    // Diagnostics only. Do not set these offers on a peer or receive their media.
    internal static string RestrictProbePayloads(string browser,bool rtx)
    {
        var keep=rtx?new HashSet<string>(StringComparer.Ordinal){"126","127"}:new HashSet<string>(StringComparer.Ordinal){"126"};
        var result=new List<string>();
        foreach(var line in Lines(browser))
        {
            if(line.StartsWith("m=video ",StringComparison.Ordinal))
            {result.Add("m=video 9 UDP/TLS/RTP/SAVPF 126"+(rtx?" 127":""));continue;}
            if(line.StartsWith("a=rtpmap:",StringComparison.Ordinal)||line.StartsWith("a=fmtp:",StringComparison.Ordinal)||line.StartsWith("a=rtcp-fb:",StringComparison.Ordinal))
            {
                int start=line.IndexOf(':')+1,end=line.IndexOf(' ',start);
                if(end<0||!keep.Contains(line[start..end]))continue;
            }
            result.Add(line);
        }
        return SdpText(result);
    }
    private static string ProbeBrowserOffer(HttpClient client,Uri viewer,Uri endpoint,string? csrf,string probe,string name,CancellationToken ct)
    {
        string label=name+" control (diagnostic only): ";
        Uri? session=null;
        string result;
        try
        {
            using var response=Send(client,HttpMethod.Post,endpoint,probe,"application/sdp",csrf,ct,viewer);
            result=label+"HTTP "+(int)response.StatusCode+" · "+Encoding.UTF8.GetByteCount(probe)+" bytes";
            if(response.StatusCode==HttpStatusCode.Created)
            {
                if(response.Headers.Location is { } location&&Uri.TryCreate(endpoint,location,out var resolved)&&SameOrigin(viewer,resolved))
                {
                    session=resolved;
                    result+=" · control SDP accepted; live SDP rejected";
                }
                else result+=" · server accepted but no safe session Location for cleanup";
            }
            else if(response.StatusCode==HttpStatusCode.UnsupportedMediaType)
                result+=" · control SDP rejected";
        }
        catch(Exception ex) when(ex is IOException or HttpRequestException or OperationCanceledException or ArgumentException)
        {result=label+"not completed ("+ex.GetType().Name+")";}
        if(session is not null)
        {
            try
            {
                using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(2));
                using var response=Send(client,HttpMethod.Delete,session,null,null,csrf,cleanup.Token,viewer);
                result+=" · cleanup DELETE HTTP "+(int)response.StatusCode;
            }
            catch(Exception ex) when(ex is IOException or HttpRequestException or OperationCanceledException or ArgumentException)
            {result+=" · cleanup failed ("+ex.GetType().Name+")";}
        }
        return result;
    }
    internal static string DescribeNativeOffer(string sdp)
    {
        // Report line order and all negotiated codec fields, without addresses,
        // session IDs, ICE secrets, fingerprints, arbitrary extensions or payloads.
        var safe=new List<string>();
        foreach(var line in Lines(sdp).Take(100))
        {
            if(line.StartsWith("a=ice-ufrag:",StringComparison.Ordinal)||line.StartsWith("a=ice-pwd:",StringComparison.Ordinal))
            {int colon=line.IndexOf(':');safe.Add(line[..(colon+1)]+"[redacted; length="+(line.Length-colon-1)+"]");continue;}
            if(line.StartsWith("a=fingerprint:",StringComparison.Ordinal))
            {safe.Add("a=fingerprint:"+(line.StartsWith("a=fingerprint:sha-256 ",StringComparison.OrdinalIgnoreCase)?"sha-256 ":"")+"[redacted]");continue;}
            if(line is "v=0" or "s=-" or "t=0 0" or "c=IN IP4 0.0.0.0" or "c=IN IP6 ::" or "a=rtcp-mux" or "a=rtcp-rsize" or "a=recvonly" or "a=extmap-allow-mixed" or "a=setup:actpass" or "a=ice-options:trickle" or "a=msid-semantic:WMS *")
            {safe.Add(line);continue;}
            if(Regex.IsMatch(line,"""^(?:m=video [0-9]+ UDP/TLS/RTP/SAVPF(?: [0-9]+)+|a=mid:[0-9]+|a=group:BUNDLE(?: [0-9]+)+|a=rtpmap:[0-9]+ (?:H264|H265|VP8|VP9|AV1|rtx|red|ulpfec)/[0-9]+|a=rtcp-fb:[0-9*]+ (?:nack(?: pli)?|ccm fir|goog-remb|transport-cc)|a=fmtp:[0-9]+ (?:[ ]*(?:profile-level-id|level-asymmetry-allowed|packetization-mode|profile-id|tier-flag|level-id|profile|level-idx|tier|apt|max-fs|max-fr)=[0-9a-fA-F]+[ ]*;?)+)$""",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)))
            {safe.Add(line);continue;}
            // Retain a structural marker for unknown lines without reflecting values.
            var prefix=Regex.Match(line,"""^(?:[a-z]=|a=[a-zA-Z0-9-]{1,40}:)""",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
            if(line.StartsWith("a=",StringComparison.Ordinal))
                prefix=Regex.Match(line,"""^a=[a-zA-Z0-9-]{1,40}:""",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
            safe.Add((prefix.Success?prefix.Value:"SDP line ")+"[redacted]");
        }
        return string.Join("\n",safe);
    }

    private static string DescribeOfferRejection(HttpResponseMessage response,string sdp,string mode,string wire,CancellationToken ct)
    {
        // Do not include raw SDP, URLs, tokens or arbitrary response text in diagnostics.
        var lines=Lines(sdp);
        var codecs=new List<string>();
        if(lines.Any(l=>l.StartsWith("a=rtpmap:",StringComparison.Ordinal)&&l.Contains(" H264/",StringComparison.OrdinalIgnoreCase)))codecs.Add("H.264");
        if(lines.Any(l=>l.StartsWith("a=rtpmap:",StringComparison.Ordinal)&&l.Contains(" H265/",StringComparison.OrdinalIgnoreCase)))codecs.Add("H.265");
        string detail="WebRTC: POST session — HTTP 415 (Unsupported Media Type)"+
            " · request application/sdp, HTTP/1.1, "+Encoding.UTF8.GetByteCount(sdp)+" bytes"+
            " · offer: "+(codecs.Count==0?"no H.264/H.265 rtpmap":string.Join(" / ",codecs))+
            " · mode: "+mode+" · ICE candidates: "+lines.Count(l=>l.StartsWith("a=candidate:",StringComparison.Ordinal))+
            "\nHTTP wire: "+wire+"\nSDP: "+DescribeSdpShape(lines);
        var responseType=response.Content.Headers.ContentType?.MediaType;
        if(responseType is "text/plain" or "text/html" or "application/json" or "application/problem+json" or "application/sdp")detail+="\nResponse Content-Type: "+responseType;
        else detail+="\nResponse Content-Type: "+(responseType is null?"absent":"other");
        try
        {
            // Classify a bounded server error, without displaying its potentially sensitive contents.
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(1));
            var body=ReadText(response,deadline.Token,4096);
            var hints=new List<string>();
            foreach(var hint in new[]{("content-type","Content-Type"),("media type","media type"),("codec","codec"),("profile","profile"),("packetization","packetization"),("h264","H.264"),("h265","H.265"),("hevc","HEVC"),("sdp","SDP"),("candidate","ICE candidate"),("trickle","Trickle ICE")})
                if(body.Contains(hint.Item1,StringComparison.OrdinalIgnoreCase))hints.Add(hint.Item2);
            if(hints.Count>0)detail+=" · server response mentions: "+string.Join(", ",hints.Distinct());
            // Show exact short protocol errors only when the entire body contains
            // known safe words/punctuation. Never echo arbitrary server text.
            string plain=body.Trim();
            if(plain.Length<=240&&Regex.IsMatch(plain,"^[A-Za-z0-9 .,:;/()_-]+$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100))&&
                Regex.Split(plain.ToLowerInvariant(),"[^a-z0-9]+",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)).Where(w=>w.Length>0).All(w=>SafeErrorWords.Contains(w)))
                detail+="\nServer response: "+plain;
            else detail+="\nServer response body: "+Encoding.UTF8.GetByteCount(body)+" bytes (not displayed)";
        }
        catch(Exception ex) when(ex is IOException or OperationCanceledException or HttpRequestException){}
        return detail;
    }
    private static readonly HashSet<string> SafeErrorWords=new(StringComparer.Ordinal)
    {"400","401","403","404","415","422","unsupported","invalid","missing","expected","requires","required","not","supported","bad","request","media","type","content","application","sdp","offer","only","h264","h265","hevc","codec","video","no","track","must","be","a","an","the","is","was","header","format","error","for","session","parse","failed","packetization","mode","profile","level","unknown","charset","utf","8","encoding","body","empty","wrong","accept","use","trickle","ice","candidate","candidates","and","or","with","without","of","in","to"};
    private static string DescribeSdpShape(string[] lines)
    {
        bool Has(string key)=>lines.Any(l=>l.StartsWith(key,StringComparison.OrdinalIgnoreCase));
        var media=lines.FirstOrDefault(l=>l.StartsWith("m=video ",StringComparison.Ordinal))?.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        string transport=media is {Length:>=3}&&(media[2] is "UDP/TLS/RTP/SAVPF" or "UDP/TLS/RTP/SAVP")?media[2]:"other/absent";
        return transport+" · BUNDLE="+Has("a=group:BUNDLE")+" · recvonly="+Has("a=recvonly")+
            " · rtcp-mux="+Has("a=rtcp-mux")+" · mid="+Has("a=mid:")+" · trickle="+lines.Any(l=>l.StartsWith("a=ice-options:",StringComparison.OrdinalIgnoreCase)&&l.Contains("trickle",StringComparison.OrdinalIgnoreCase))+
            " · end-of-candidates="+Has("a=end-of-candidates")+" · setup:actpass="+Has("a=setup:actpass")+" · SHA-256 fingerprint="+Has("a=fingerprint:sha-256 ");
    }

    // Observe only HTTP framing on the already authenticated TLS stream. Never
    // log a request path, authorization, cookie, CSRF, SDP or body. Handles
    // split writes and multiple sequential HTTP/1.1 requests on a connection.
    private sealed class HttpHeaderProbe(Stream inner,Action<string> report):Stream
    {
        private readonly byte[] line=new byte[8192];
        private int used,headers;
        private long skip,length;
        private bool first=true,post,disabled,chunked,origin,referer,auth,csrf;
        private string type="absent";
        private void Observe(ReadOnlySpan<byte> bytes)
        {
            if(disabled)return;
            try
            {
                while(!bytes.IsEmpty)
                {
                    if(skip>0){int n=(int)Math.Min(skip,bytes.Length);skip-=n;bytes=bytes[n..];continue;}
                    byte b=bytes[0];bytes=bytes[1..];
                    if(b!=10){if(used==line.Length){disabled=true;return;}line[used++]=b;continue;}
                    var value=line.AsSpan(0,used);if(value.Length>0&&value[^1]==13)value=value[..^1];
                    if(first)
                    {
                        post=value.StartsWith("POST "u8);first=false;headers=0;length=0;chunked=false;origin=referer=auth=csrf=false;type="absent";
                    }
                    else if(value.IsEmpty)
                    {
                        if(post)report("Content-Type="+type+" · Content-Length="+length+" · chunked="+chunked+" · Origin="+origin+" · Referer="+referer+" · Authorization="+auth+" · CSRF="+csrf);
                        if(chunked){disabled=true;return;}
                        skip=length;first=true;
                    }
                    else
                    {
                        if(++headers>100){disabled=true;return;}
                        int colon=value.IndexOf((byte)':');
                        if(colon>0)
                        {
                            string name=Encoding.ASCII.GetString(value[..colon]).ToLowerInvariant();
                            var field=value[(colon+1)..];while(!field.IsEmpty&&(field[0]==32||field[0]==9))field=field[1..];
                            switch(name)
                            {
                                case "content-type":type=field.SequenceEqual("application/sdp"u8)?"application/sdp":field.StartsWith("application/sdp;"u8)?"application/sdp (parameters)":"other";break;
                                case "content-length":if(!long.TryParse(Encoding.ASCII.GetString(field),out length)||length<0){disabled=true;return;}break;
                                case "transfer-encoding":chunked=true;break;
                                case "origin":origin=true;break;
                                case "referer":referer=true;break;
                                case "authorization":auth=true;break;
                                case "x-ge-csrf":csrf=true;break;
                            }
                        }
                    }
                    CryptographicOperations.ZeroMemory(line.AsSpan(0,used));used=0;
                }
            }
            catch{disabled=true;}
            finally{if(disabled){CryptographicOperations.ZeroMemory(line);used=0;}}
        }
        public override bool CanRead=>inner.CanRead;public override bool CanSeek=>false;public override bool CanWrite=>inner.CanWrite;
        public override long Length=>throw new NotSupportedException();public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
        public override void Flush()=>inner.Flush();public override Task FlushAsync(CancellationToken ct)=>inner.FlushAsync(ct);
        public override int Read(byte[] b,int o,int n)=>inner.Read(b,o,n);public override int Read(Span<byte> b)=>inner.Read(b);
        public override Task<int> ReadAsync(byte[] b,int o,int n,CancellationToken ct)=>inner.ReadAsync(b,o,n,ct);
        public override ValueTask<int> ReadAsync(Memory<byte> b,CancellationToken ct=default)=>inner.ReadAsync(b,ct);
        public override void Write(byte[] b,int o,int n){Observe(b.AsSpan(o,n));inner.Write(b,o,n);}
        public override void Write(ReadOnlySpan<byte> b){Observe(b);inner.Write(b);}
        public override Task WriteAsync(byte[] b,int o,int n,CancellationToken ct){Observe(b.AsSpan(o,n));return inner.WriteAsync(b,o,n,ct);}
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> b,CancellationToken ct=default){Observe(b.Span);return inner.WriteAsync(b,ct);}
        public override long Seek(long o,SeekOrigin s)=>throw new NotSupportedException();public override void SetLength(long v)=>throw new NotSupportedException();
        protected override void Dispose(bool disposing){if(disposing){CryptographicOperations.ZeroMemory(line);inner.Dispose();}base.Dispose(disposing);}
        public override async ValueTask DisposeAsync(){CryptographicOperations.ZeroMemory(line);await inner.DisposeAsync().ConfigureAwait(false);GC.SuppressFinalize(this);}
    }
    private static void RequireSuccess(HttpResponseMessage response,string stage,bool csrfSent)
    {
        string detail="WebRTC: "+stage+" — HTTP "+(int)response.StatusCode;
        if(response.StatusCode==HttpStatusCode.Unauthorized)
            throw new NetworkCameraException(NetworkCameraState.Authentication,detail+" (credentials rejected)");
        if(response.StatusCode==HttpStatusCode.Forbidden)
            throw new NetworkCameraException(NetworkCameraState.Authentication,detail+(stage=="POST session"?(csrfSent?" (X-GE-CSRF sent; server denied session)":" (no X-GE-CSRF sent)"):" (viewer access denied)"));
        if(!response.IsSuccessStatusCode)throw new NetworkCameraException(NetworkCameraState.Error,detail);
    }
    private static string ReadText(HttpResponseMessage response,CancellationToken ct,int limit)
    {
        if(response.Content.Headers.ContentLength>limit)throw new NetworkCameraException(NetworkCameraState.Unsupported,"WebRTC: signaling body too large");
        using var stream=response.Content.ReadAsStreamAsync(ct).GetAwaiter().GetResult();using var data=new MemoryStream();var buf=new byte[4096];
        try{while(true){int n=stream.ReadAsync(buf.AsMemory(),ct).AsTask().GetAwaiter().GetResult();if(n==0)break;if(data.Length+n>limit)throw new NetworkCameraException(NetworkCameraState.Unsupported,"WebRTC: signaling body too large");data.Write(buf,0,n);}return Encoding.UTF8.GetString(data.GetBuffer(),0,(int)data.Length);}
        finally{CryptographicOperations.ZeroMemory(buf);if(data.TryGetBuffer(out var segment))CryptographicOperations.ZeroMemory(segment.AsSpan());}
    }
    private static readonly TimeSpan CsrfRegexTimeout=TimeSpan.FromMilliseconds(200);
    private static bool IsCsrfToken(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
    private static bool IsCsrfName(string name)
    {
        string normalized=new string(name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        return normalized is "csrf" or "csrftoken" or "gecsrf" or "gecsrftoken" or "xgecsrf" or "xgecsrftoken" or "xcsrftoken" or "datacsrf" or "datacsrftoken" or "datagecsrf" or "datagecsrftoken";
    }
    // Parse only explicitly named CSRF data. Never execute viewer scripts or log
    // the HTML, cookies, token, credentials, or untrusted response content.
    private static string? FindCsrf(HttpResponseMessage response,string html,CookieCollection cookies)
    {
        if(response.Headers.TryGetValues("X-GE-CSRF",out var values))
        {
            var distinct=values.Where(IsCsrfToken).Distinct(StringComparer.Ordinal).ToArray();
            if(distinct.Length==1)return distinct[0];
            if(distinct.Length>1)return null;
        }
        html=WebUtility.HtmlDecode(html);
        var found=new HashSet<string>(StringComparer.Ordinal);
        void Add(string? value){if(IsCsrfToken(value))found.Add(value!);}
        // Inline JSON or JavaScript values, including geCsrf, csrf_token and
        // data-ge-csrf attributes. Do not confuse unrelated SHA-256 values with CSRF.
        foreach(Match match in Regex.Matches(html,"""(?<![\w-])(?<name>[A-Za-z][A-Za-z0-9_-]{0,40})["']?\s*[:=]\s*["'](?<value>[A-Fa-f0-9]{64})["']""",RegexOptions.CultureInvariant,CsrfRegexTimeout))
            if(IsCsrfName(match.Groups["name"].Value))Add(match.Groups["value"].Value);
        // HTML meta/input attributes may appear in any order.
        foreach(Match tag in Regex.Matches(html,"""<(?:meta|input)\b[^>]{0,2048}>""",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,CsrfRegexTimeout))
        {
            var attrs=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(Match attr in Regex.Matches(tag.Value,"""(?<key>[A-Za-z][A-Za-z0-9_-]*)\s*=\s*(?:"(?<value>[^"]*)"|'(?<value>[^']*)'|(?<value>[^\s>]+))""",RegexOptions.CultureInvariant,CsrfRegexTimeout))
                attrs.TryAdd(attr.Groups["key"].Value,attr.Groups["value"].Value);
            if(new[]{"name","id","property","http-equiv"}.Any(key=>attrs.TryGetValue(key,out var name)&&IsCsrfName(name)))
            {
                if(attrs.TryGetValue("content",out var content))Add(content);
                if(attrs.TryGetValue("value",out var value))Add(value);
            }
        }
        if(found.Count==1)return found.First();
        if(found.Count>1)return null;
        // Use only cookies applicable to the HTTPS session endpoint, with an
        // explicit CSRF name. The same handler retains the actual session cookies.
        foreach(Cookie cookie in cookies)if(IsCsrfName(cookie.Name))Add(cookie.Value);
        return found.Count==1?found.First():null;
    }
}
