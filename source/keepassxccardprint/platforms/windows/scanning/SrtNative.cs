using System.Runtime.InteropServices;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace KeePassXCCardPrint.Services;

// Windows native transport with no optional decoder dependency. Calls are
// nonblocking; socket ownership stays on one worker until cancellation/close.
internal sealed partial class SrtNative : IDisposable
{
    private IntPtr _handle;
    private SrtNative(IntPtr handle){_handle=handle;}
    [LibraryImport("KpcSrtBridge.dll",EntryPoint="KpcSrtVersion")]
    internal static partial uint Version();
    [LibraryImport("KpcSrtBridge.dll",EntryPoint="KpcSrtOpen")]
    private static unsafe partial int Open(byte* ip,int length,uint scope,int port,byte* password,int passwordLength,int latency,int timeout,out IntPtr handle);
    [LibraryImport("KpcSrtBridge.dll",EntryPoint="KpcSrtConnected")]
    private static partial int Connected(IntPtr handle);
    [LibraryImport("KpcSrtBridge.dll",EntryPoint="KpcSrtRead")]
    private static unsafe partial int ReadNative(IntPtr handle,byte* buffer,int length);
    [LibraryImport("KpcSrtBridge.dll",EntryPoint="KpcSrtClose")]
    private static partial void Close(IntPtr handle);
    private static NetworkCameraException Failure(int code)=>code switch
    {
        -2=>new(NetworkCameraState.Authentication,"SRT: encryption/passphrase mismatch"),
        -3=>new(NetworkCameraState.Unsupported,"SRT: native socket configuration failed"),
        -4=>new(NetworkCameraState.Timeout,"SRT: connection timed out"),
        _=>new(NetworkCameraState.Error,"SRT: transport disconnected")
    };
    private static unsafe SrtNative Start(IPAddress address,int port,NetworkCameraProfile p)
    {
        byte[] ip=address.GetAddressBytes(),password=Encoding.UTF8.GetBytes(p.SrtPassphrase);
        try
        {
            uint scope=address.AddressFamily==AddressFamily.InterNetworkV6?(uint)address.ScopeId:0;
            fixed(byte* a=ip,b=password)
            {
                int code=Open(a,ip.Length,scope,port,b,password.Length,p.SrtLatencyMs,p.TimeoutSeconds*1000,out var handle);
                if(code<0||handle==IntPtr.Zero)throw Failure(code);
                return new SrtNative(handle);
            }
        }
        catch(Exception ex) when(ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {throw new NetworkCameraException(NetworkCameraState.VideoInitializationFailed,"SRT: native transport DLL unavailable");}
        finally{CryptographicOperations.ZeroMemory(password);}
    }
    internal static async Task<SrtNative> Connect(NetworkCameraProfile p,Uri uri,CancellationToken ct)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromSeconds(p.TimeoutSeconds));
        try
        {
            IPAddress[] addresses=IPAddress.TryParse(uri.DnsSafeHost,out var literal)?[literal!]:await Dns.GetHostAddressesAsync(uri.DnsSafeHost,deadline.Token).ConfigureAwait(false);
            NetworkCameraException? failure=null;
            foreach(var address in addresses.Where(a=>a.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6).Take(8))
            {
                deadline.Token.ThrowIfCancellationRequested();
                SrtNative? receiver=null;bool success=false;
                try
                {
                    receiver=Start(address,uri.Port,p);
                    while(true)
                    {
                        deadline.Token.ThrowIfCancellationRequested();
                        int state=Connected(receiver._handle);
                        if(state<0)throw Failure(state);
                        if(state>0){success=true;return receiver;}
                        await Task.Delay(10,deadline.Token).ConfigureAwait(false);
                    }
                }
                catch(NetworkCameraException ex) when(ex.State is NetworkCameraState.Error or NetworkCameraState.Timeout){failure=ex;}
                finally{if(!success)receiver?.Dispose();}
            }
            throw failure??Failure(-1);
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Failure(-4);}
        catch(SocketException){throw Failure(-1);}
    }
    internal unsafe int Read(byte[] buffer)
    {
        fixed(byte* p=buffer){int n=ReadNative(_handle,p,buffer.Length);if(n<0)throw Failure(n);return n;}
    }
    public void Dispose(){if(_handle!=IntPtr.Zero){Close(_handle);_handle=IntPtr.Zero;}}
}
