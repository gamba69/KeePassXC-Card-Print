using System.Runtime.InteropServices;

namespace KeePassXCCardPrint.Services;

// This is a driver export inspection, not a codec/profile or GPU throughput test.
// Use the same System32 driver location as the native DXGI-to-CUDA mapper.
// Never download a CUDA runtime, modify PATH or load an app-local driver DLL.
internal static unsafe partial class CudaDriverInspection
{
    private const uint SearchSystem32=0x00000800;
    private static readonly string[] RequiredAsync=["cuMemAllocAsync","cuMemFreeAsync"];
    internal sealed record Result(string Report,string? Incompatibility);

    [LibraryImport("kernel32.dll",EntryPoint="LoadLibraryExW",StringMarshalling=StringMarshalling.Utf16,SetLastError=true)]
    private static partial nint Load(string path,nint reserved,uint flags);

    private static string[] MissingAsync(Func<string,bool> hasExport)=>RequiredAsync.Where(name=>!hasExport(name)).ToArray();
    private static bool Has(nint module,string name)=>NativeLibrary.TryGetExport(module,name,out _);
    private static string Version(nint cuda)
    {
        if(!NativeLibrary.TryGetExport(cuda,"cuDriverGetVersion",out nint export))return "unavailable (cuDriverGetVersion missing)";
        int version=0;int rc=((delegate* unmanaged[Stdcall]<int*,int>)export)(&version);
        return rc==0&&version>0?$"{version/1000}.{version%1000/10} ({version})":$"unknown (CUDA result {rc})";
    }
    internal static Result Read()
    {
        if(!OperatingSystem.IsWindows())return new("CUDA driver inspection: Windows only",null);
        nint cuda=Load("nvcuda.dll",0,SearchSystem32);int cudaError=cuda==0?Marshal.GetLastPInvokeError():0;
        nint cuvid=0;
        try
        {
            cuvid=Load("nvcuvid.dll",0,SearchSystem32);int cuvidError=cuvid==0?Marshal.GetLastPInvokeError():0;
            string decode=cuvid==0?$"nvcuvid.dll not loaded (Win32 {cuvidError})":
                $"nvcuvid.dll loaded; cuvidCreateDecoder: {(Has(cuvid,"cuvidCreateDecoder")?"present":"missing")}; cuvidGetDecoderCaps: {(Has(cuvid,"cuvidGetDecoderCaps")?"present":"missing")}";
            if(cuda==0)return new($"CUDA driver inspection: nvcuda.dll not loaded (Win32 {cudaError}); {decode}",null);
            string version=Version(cuda);
            string[] missing=MissingAsync(name=>Has(cuda,name));
            string exports=missing.Length==0?"required async allocation exports present":"missing required exports: "+string.Join(", ",missing);
            string report=$"CUDA driver inspection: nvcuda.dll loaded; Driver API {version}; {exports}; {decode}";
            // These two exports are required by the pinned FFmpeg CUDA loader.
            // A missing export is a hard incompatibility with this build, not EPERM.
            // When both exist, FFmpeg must still attempt its full loader and device creation.
            return new(report,missing.Length==0?null:$"nvcuda.dll {exports}; Driver API {version}");
        }
        finally
        {
            if(cuvid!=0)NativeLibrary.Free(cuvid);
            if(cuda!=0)NativeLibrary.Free(cuda);
        }
    }
    internal static bool CanRetryPrimary(string detail)=>detail.Contains("cuCtxCreate",StringComparison.Ordinal)&&
        detail.Contains("failed",StringComparison.OrdinalIgnoreCase)&&!detail.Contains("Cannot load",StringComparison.OrdinalIgnoreCase)&&
        !detail.Contains("Could not dynamically load CUDA",StringComparison.OrdinalIgnoreCase);
    internal static void Verify()
    {
        if(MissingAsync(_=>true).Length!=0||!MissingAsync(name=>name!="cuMemAllocAsync").SequenceEqual(new[]{"cuMemAllocAsync"})||
            !MissingAsync(_=>false).SequenceEqual(RequiredAsync)||
            !CanRetryPrimary("device creation / cuCtxCreate failed -> CUDA_ERROR_UNKNOWN")||
            CanRetryPrimary("Cannot load cuCtxCreate / Could not dynamically load CUDA")||
            CanRetryPrimary("cuInit failed")||CanRetryPrimary("CUDA driver incompatible / cuMemAllocAsync missing"))
            throw new InvalidDataException("CUDA loader compatibility / context retry policy");
    }
}
