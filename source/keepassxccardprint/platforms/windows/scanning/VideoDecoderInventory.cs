using System.Globalization;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace KeePassXCCardPrint.Services;

internal sealed record VideoDecoderCandidate(string Id,string Label,int Policy,int Adapter,bool Hardware,int Vendor=0)
{
    internal VideoHardwareInterface? Interface=>VideoHardwareRegistry.Find(Id);
    internal bool IsD3D11AvCodec=>Interface==VideoHardwareRegistry.D3D11;
    internal bool IsAvCodec=>Id=="libavcodec"&&!Hardware&&Adapter==-1||Hardware&&Adapter>=0&&Interface is {Implemented:true};
}

// The bridge is used only for adapter inventory and D3D11 capability inspection.
internal static partial class WindowsVideoAdapters
{
    [LibraryImport("KpcVideoBridge.dll",EntryPoint="KpcVideoAdapters")]
    private static unsafe partial int ReadAdapters(char* text,uint capacity);
    [LibraryImport("KpcVideoBridge.dll",EntryPoint="KpcVideoCapability")]
    private static partial int ReadCapability(int adapter,int codec,uint profile,out uint at1080);
    internal static (int Result,bool At1080) Capability(int adapter,int codec,int profile)
    {
        try{int hr=ReadCapability(adapter,codec,(uint)profile,out uint at1080);return (hr,at1080!=0);}
        catch(Exception e) when(e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException){return (e.HResult,false);}
    }
    internal static unsafe string AdapterInventory()
    {
        try{var buffer=new char[8192];int hr;fixed(char* p=buffer)hr=ReadAdapters(p,(uint)buffer.Length);
            int end=Array.IndexOf(buffer,'\0');return hr<0?"":new string(buffer,0,end<0?buffer.Length:end);}
        catch(Exception e) when(e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException){return "";}
    }
}

// Inventory and hardware identity only. LiveVideoSetup owns all selection.
internal static class VideoDecoderManager
{
    internal static bool ValidId(string value)=>value=="libavcodec"||VideoHardwareRegistry.Find(value) is {Implemented:true};
    internal static VideoDecoderCandidate[] Candidates()=>VideoHardwareRegistry.Candidates(WindowsVideoAdapters.AdapterInventory());
    // Keep the current live-setup identity unchanged across this source cleanup.
    internal static string HardwareFingerprint()
    {
        var drivers=new List<string>();
        if(OperatingSystem.IsWindows())try
        {
            using var display=Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if(display is not null)foreach(string name in display.GetSubKeyNames().Order(StringComparer.Ordinal))
            {
                using var adapter=display.OpenSubKey(name);
                if(adapter?.GetValue("DriverVersion") is string version)drivers.Add(name+"/"+version+"/"+(adapter.GetValue("DriverDate") as string??""));
            }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException){}
        string runtime=string.Join("\n","live-v1",Environment.OSVersion.VersionString,NetworkFfmpegManager.InstalledVersion??"ffmpeg-missing",WindowsVideoAdapters.AdapterInventory());
        string data=runtime+"\n"+Environment.ProcessorCount+"\n"+Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER")+"\n"+string.Join("\n",drivers);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(data)));
    }
}

internal sealed class DecoderBackend : IDisposable
{
    private readonly AvCodecVideoDecoder _avcodec;
    private readonly VideoDecoderCandidate _candidate;
    internal DecoderBackend(VideoDecoderCandidate candidate,AvCodecThreadTuning.Plan? fixedCpuPlan=null)
    {
        if(!candidate.IsAvCodec)throw new NetworkCameraException(NetworkCameraState.Unsupported,"Unknown decoder backend");
        _candidate=candidate;_avcodec=new(candidate.Adapter,fixedCpuPlan,candidate.Interface);
    }
    internal string Format=>_avcodec.Format;
    internal int? DecodedPictures=>_avcodec.LastPictures;
    internal (int Workers,double NativeMs,double ColorMs)? CpuTiming=>!_candidate.Hardware?(_avcodec.Workers,_avcodec.LastNativeMs,_avcodec.LastColorMs):null;
    internal long? OutputTime=>_avcodec.OutputTime;
    internal int OutputBytes=>_avcodec.OutputBytes;
    internal SKBitmap? TakeReadyColor()=>_avcodec.TakeReadyColor();
    internal string ColorReport=>_avcodec.ColorReport;
    internal string LiveReadback=>_candidate.Hardware?_avcodec.GpuReadbackMode:"native";
    internal void PreferReadback(string? mode)=>_avcodec.PreferReadback(mode);
    // Retain the established D3D11 context recovery. QSV is reopened after a
    // discontinuity until session/pool retention across a flush is validated.
    internal bool TryRecoverHardwareAtRandomAccess()=>_candidate.IsD3D11AvCodec&&_avcodec.TryRecoverGpuAtRandomAccess();
    internal SKBitmap? Decode(string codec,byte[] unit,long time,bool emit,int profile,bool pressure=false,bool deferredColor=false,Action? colorReady=null)
        =>_avcodec.Decode(codec,unit,time,emit,deferredColor,colorReady,pressure);
    public void Dispose()=>_avcodec.Dispose();
}
