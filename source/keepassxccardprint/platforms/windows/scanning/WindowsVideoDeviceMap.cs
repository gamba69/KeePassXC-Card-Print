using System.Runtime.InteropServices;

namespace KeePassXCCardPrint.Services;

internal static partial class WindowsVideoDeviceMap
{
    [LibraryImport("KpcVideoBridge.dll",EntryPoint="KpcVideoMapDevice")]
    private static partial int Map(int adapter,int api,out int device,out int nativeCode);
    internal static int Resolve(int adapter,bool cuda)
    {
        string label=cuda?"CUDA":"D3D9Ex";
        try
        {
            int hr=Map(adapter,cuda?10:9,out int device,out int nativeCode);
            if(hr==0&&device>=0)return device;
            throw new NetworkCameraException(NetworkCameraState.VideoInitializationFailed,$"{label} adapter mapping / DXGI {adapter} / HRESULT 0x{hr:X8} / native {nativeCode}");
        }
        catch(Exception ex) when(ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {throw new NetworkCameraException(NetworkCameraState.VideoInitializationFailed,$"{label} adapter mapping / bridge unavailable / 0x{ex.HResult:X8}");}
    }
}
