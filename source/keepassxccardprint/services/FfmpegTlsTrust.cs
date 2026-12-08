using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace KeePassXCCardPrint.Services;

// Enrollment only. No HTTP/RTSP messages, credentials, or media pass through
// this socket. Actual media TLS is negotiated and verified by libavformat.
internal static class FfmpegTlsTrust
{
    internal static string Fingerprint(byte[] der)=>Convert.ToHexString(SHA256.HashData(der));
    internal static async Task<byte[]> ReadPeer(Uri uri,int timeout,CancellationToken ct)
    {
        if(uri.Scheme is not ("https" or "rtsps")||uri.UserInfo.Length!=0)
            throw new NetworkCameraException(NetworkCameraState.Unsupported);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(TimeSpan.FromSeconds(timeout));
        byte[]? der=null;
        try
        {
            using var tcp=new TcpClient();
            await tcp.ConnectAsync(uri.IdnHost,uri.Port>0?uri.Port:uri.Scheme=="rtsps"?322:443,stop.Token).ConfigureAwait(false);
            using var tls=new SslStream(tcp.GetStream(),false,(_,certificate,_,_)=>
            {
                if(certificate is not null)der=certificate.GetRawCertData();
                return false; // deliberately reject: never send credentials or application data
            });
            try
            {
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost=uri.IdnHost,EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13
                },stop.Token).ConfigureAwait(false);
            }
            catch(AuthenticationException) when(der is {Length:>0 and <=65536}&&!stop.IsCancellationRequested){return der;}
            throw new NetworkCameraException(NetworkCameraState.Certificate,"Certificate enrollment: no peer certificate");
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(OperationCanceledException){throw new NetworkCameraException(NetworkCameraState.Timeout,"Certificate enrollment: timeout");}
        catch(NetworkCameraException){throw;}
        catch(Exception ex) when(ex is SocketException or IOException or AuthenticationException or CryptographicException)
        {throw new NetworkCameraException(NetworkCameraState.Certificate,"Certificate enrollment: "+NetworkCameraSource.SafeFailure(ex));}
    }
    internal static string SaveConfirmedPeer(byte[] der)
    {
        if(der.Length is <1 or >65536)throw new NetworkCameraException(NetworkCameraState.Certificate,"Invalid peer certificate size");
        using var cert=X509CertificateLoader.LoadCertificate(der);
        var now=DateTime.UtcNow;
        if(now<cert.NotBefore.ToUniversalTime()||now>cert.NotAfter.ToUniversalTime())
            throw new NetworkCameraException(NetworkCameraState.Certificate,"Peer certificate is not currently valid");
        // ca_file is trust-anchor validation, not arbitrary leaf pinning.
        // A leaf signed by a different CA needs the actual CA PEM instead.
        if(!cert.SubjectName.RawData.AsSpan().SequenceEqual(cert.IssuerName.RawData))
            throw new NetworkCameraException(NetworkCameraState.Certificate,"Peer is not self-issued; import its issuing CA PEM instead");
        string folder=Path.Combine(SettingsLocation.AppDataRoot,"scanner-tls-ca");Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,Fingerprint(der)+".pem"),temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllText(temp,PemEncoding.WriteString("CERTIFICATE",der));
            File.Move(temp,path,true);
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
        return path;
    }
}
