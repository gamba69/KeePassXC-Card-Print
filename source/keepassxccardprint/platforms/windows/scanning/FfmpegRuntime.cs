using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace KeePassXCCardPrint.Services;

// The pinned shared build is also used by the existing executable transport.
// No global DLL search path changes, downloads, or codec selection here.
internal sealed unsafe partial class FfmpegRuntime : IDisposable
{
    internal const string CodecDll = "avcodec-63.dll";
    internal const string UtilDll = "avutil-61.dll";
    internal const string ScaleDll = "swscale-10.dll";
    internal const string FormatDll = "avformat-63.dll";
    private const uint SearchDllLoadDir = 0x00000100, SearchSystem32 = 0x00000800;
    private nint _util, _codec, _scale, _format;
    private NetworkFfmpegManager.Lease? _lease;
    private static readonly object InstalledGate=new();
    private static FfmpegRuntime? _installed;
    private bool _processOwned;
    internal static bool ProcessRuntimeLoaded=>Volatile.Read(ref _installed) is not null;
    internal nint Util => _util;
    internal nint Codec => _codec;
    internal nint Scale => _scale;
    internal nint Format => _format;
    private uint _utilVersion, _codecVersion, _scaleVersion;

    [LibraryImport("kernel32.dll", EntryPoint = "LoadLibraryExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial nint LoadLibrary(string path, nint reserved, uint flags);

    internal static bool HasLibraries(string directory) =>
        File.Exists(Path.Combine(directory, UtilDll)) && File.Exists(Path.Combine(directory, CodecDll)) && File.Exists(Path.Combine(directory, ScaleDll)) && File.Exists(Path.Combine(directory, FormatDll));

    private static nint Load(string directory, string name)
    {
        var path = Path.GetFullPath(Path.Combine(directory, name));
        if (!File.Exists(path)) throw new FileNotFoundException(name);
        var handle = LoadLibrary(path, 0, SearchDllLoadDir | SearchSystem32);
        if (handle == 0) throw new IOException($"{name}: Win32={Marshal.GetLastPInvokeError()}");
        return handle;
    }

    private static uint Version(nint library, string export) =>
        ((delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(library, export))();

    // Same public FFmpeg ABI major with at least the original supported API.
    // The installer probes actual field layout, native decode and color in a
    // child process before making any candidate visible to the application.
    internal static bool CompatibleVersion(uint version, int major) => (version >> 16)==(uint)major&&(version&0xffff)>=0x0167;
    internal static string? ValidationDirectory { get; set; } // set only by the headless probe worker
    internal static bool IsValidation=>ValidationDirectory is not null;
    internal static void Verify()
    {
        if (!CompatibleVersion(0x3F0167, 63) || !CompatibleVersion(0x3F1864, 63) || CompatibleVersion(0x3F0166, 63) || CompatibleVersion(0x3E0167, 63) || CompatibleVersion(0x400167,63) || sizeof(HardwareConfig) != 12)
            throw new InvalidDataException("FFmpeg ABI / hardware configuration layout");
        FfmpegBuild.Verify();
        string missing = Path.Combine(Path.GetTempPath(), "kpc-missing-ffmpeg-" + Guid.NewGuid().ToString("N"));
        if (HasLibraries(missing)) throw new InvalidDataException("FFmpeg missing DLL guard");
        try { Validate(missing); } catch (FileNotFoundException) { return; }
        throw new InvalidDataException("FFmpeg accepted missing DLLs");
    }
    private static string FormatVersion(uint v) => $"{v >> 16}.{(v >> 8) & 255}.{v & 255}";

    private FfmpegRuntime(string directory)
    {
        try
        {
            // Check all paths before loading anything; never search PATH for FFmpeg.
            if (!HasLibraries(directory)) throw new FileNotFoundException("FFmpeg shared libraries");
            if (!OperatingSystem.IsWindows() || IntPtr.Size != 8) throw new InvalidDataException("FFmpeg requires Windows x64");
            _util = Load(directory, UtilDll);
            _utilVersion = Version(_util, "avutil_version");
            if (!CompatibleVersion(_utilVersion, 61)) throw new InvalidDataException("avutil ABI");
            NativeLibrary.GetExport(_util,"av_version_info");
            _codec = Load(directory, CodecDll);
            _codecVersion = Version(_codec, "avcodec_version");
            if (!CompatibleVersion(_codecVersion, 63)) throw new InvalidDataException("avcodec ABI");
            _scale = Load(directory, ScaleDll);
            _scaleVersion = Version(_scale, "swscale_version");
            if (!CompatibleVersion(_scaleVersion, 10)) throw new InvalidDataException("swscale ABI");
            _format=Load(directory,FormatDll);
            if(!CompatibleVersion(Version(_format,"avformat_version"),63))throw new InvalidDataException("avformat ABI");
            foreach (var name in new[]{"avcodec_find_decoder_by_name", "avcodec_get_hw_config", "avcodec_alloc_context3", "avcodec_open2", "avcodec_send_packet", "avcodec_receive_frame", "avcodec_free_context", "av_packet_alloc", "av_packet_free", "av_new_packet"})
                NativeLibrary.GetExport(_codec, name);
            foreach (var name in new[]{"av_hwdevice_iterate_types", "av_hwdevice_get_type_name", "av_hwdevice_ctx_create", "av_hwframe_transfer_data", "av_buffer_unref", "av_get_pix_fmt_name", "av_frame_alloc", "av_frame_free", "av_strerror"})
                NativeLibrary.GetExport(_util, name);
            // Check the conversion entry points planned for the next stage.
            foreach (var name in new[]{"sws_alloc_context", "sws_scale_frame", "sws_freeContext"}) NativeLibrary.GetExport(_scale, name);
        }
        catch { Dispose(); throw; }
    }

    // Keep the installed DLLs and their dependencies loaded until process exit.
    // Native TLS/SRT and GPU libraries must not be repeatedly unloaded/reloaded.
    // The permanent manager lease also prevents replacing mapped binaries.
    // Validation in a separate process still uses independently owned modules.
    internal static FfmpegRuntime OpenInstalled()
    {
        if(ValidationDirectory is { } candidate)return new FfmpegRuntime(candidate);
        lock(InstalledGate)
        {
            if(_installed is { } existing)return existing;
            var lease=NetworkFfmpegManager.AcquireRuntime();
            try
            {
                var runtime=new FfmpegRuntime(NetworkFfmpegManager.RuntimeDirectory);
                runtime._lease=lease;runtime._processOwned=true;
                Volatile.Write(ref _installed,runtime);return runtime;
            }
            catch{lease.Dispose();throw;}
        }
    }

    private nint FindDecoder(string name)
    {
        var bytes = Encoding.ASCII.GetBytes(name + "\0");
        fixed (byte* p = bytes)
            return ((delegate* unmanaged[Cdecl]<byte*, nint>)NativeLibrary.GetExport(_codec, "avcodec_find_decoder_by_name"))(p);
    }

    // Registration only: no AVHWDeviceContext or picture is created here.
    // A positive result is never proof of profile or physical-device support.
    internal string? CompatibilityIssue(string codec,VideoHardwareInterface? entry)
    {
        string name=entry?.DecoderName(codec)??codec;
        nint decoder=FindDecoder(name);
        if(decoder==0)return "decoder not registered: "+name;
        if(entry is null)return null;
        var iterate=(delegate* unmanaged[Cdecl]<int,int>)NativeLibrary.GetExport(_util,"av_hwdevice_iterate_types");
        int type=0,target=0;
        for(int i=0;i<64;i++)
        {
            type=iterate(type);if(type==0)break;
            if(DeviceName(type)==entry.DeviceType){target=type;break;}
        }
        if(target==0)return "hardware device type not registered: "+entry.DeviceType;
        var config=(delegate* unmanaged[Cdecl]<nint,int,HardwareConfig*>)NativeLibrary.GetExport(_codec,"avcodec_get_hw_config");
        for(int i=0;i<64;i++)
        {
            var hw=config(decoder,i);if(hw==null)break;
            // Our context binding requires AV_CODEC_HW_CONFIG_METHOD_HW_DEVICE_CTX.
            if(hw->DeviceType==target&&(hw->Methods&1)!=0)return null;
        }
        return "decoder has no hardware device configuration: "+name+" / "+entry.DeviceType;
    }

    // Validate ABI/exports, software decoder registration and fixed decode fixtures.
    // Hardware availability must never make installation fail on a CPU-only PC.
    internal static void Validate(string directory,CancellationToken ct=default)
    {
        using var runtime = new FfmpegRuntime(directory);
        AvFormatNetworkCameraSource.VerifyRuntime(runtime);
        if (runtime.FindDecoder("h264") == 0 || runtime.FindDecoder("hevc") == 0 || runtime.FindDecoder("mjpeg")==0)
            throw new InvalidDataException("FFmpeg H.264 / HEVC / MJPEG decoder registration");
        FfmpegDecoderSmoke.Verify(runtime,ct);
    }

    private static string Name(nint p) => Marshal.PtrToStringUTF8(p) ?? "-";
    private string DeviceName(int type) => Name(((delegate* unmanaged[Cdecl]<int, nint>)NativeLibrary.GetExport(_util, "av_hwdevice_get_type_name"))(type));
    private string PixelName(int format) => Name(((delegate* unmanaged[Cdecl]<int, nint>)NativeLibrary.GetExport(_util, "av_get_pix_fmt_name"))(format));

    // AVCodecHWConfig in the pinned 63 ABI contains exactly these three C ints.
    [StructLayout(LayoutKind.Sequential)]
    private struct HardwareConfig { internal int PixelFormat, Methods, DeviceType; }

    internal string Error(int code)
    {
        byte* message = stackalloc byte[256];
        message[0] = 0;
        int result = ((delegate* unmanaged[Cdecl]<int, byte*, nuint, int>)NativeLibrary.GetExport(_util, "av_strerror"))(code, message, 256);
        return result == 0 ? $"{code} ({Name((nint)message)})" : code.ToString(CultureInfo.InvariantCulture);
    }

    private string TestDevice(int type, int ordinal)
    {
        // D3D11VA uses the DXGI adapter ordinal, not a vendor-specific GPU index.
        var device = Encoding.ASCII.GetBytes(ordinal.ToString(CultureInfo.InvariantCulture) + "\0");
        nint reference = 0;
        try
        {
            int result;
            fixed (byte* p = device)
                result = ((delegate* unmanaged[Cdecl]<nint*, int, byte*, nint, int, int>)NativeLibrary.GetExport(_util, "av_hwdevice_ctx_create"))(&reference, type, p, 0, 0);
            return result < 0 ? Error(result) : reference != 0 ? "OK (AVHWDeviceContext)" : "NULL (AVHWDeviceContext)";
        }
        finally
        {
            if (reference != 0)
                ((delegate* unmanaged[Cdecl]<nint*, void>)NativeLibrary.GetExport(_util, "av_buffer_unref"))(&reference);
        }
    }

    private string Inventory(string adapters, CancellationToken ct)
    {
        var report = new StringBuilder();
        report.AppendLine($"avcodec {FormatVersion(_codecVersion)} · avutil {FormatVersion(_utilVersion)} · swscale {FormatVersion(_scaleVersion)}");
        var iterate = (delegate* unmanaged[Cdecl]<int, int>)NativeLibrary.GetExport(_util, "av_hwdevice_iterate_types");
        var devices = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int type = 0;
        for (int i = 0; i < 64; i++)
        {
            ct.ThrowIfCancellationRequested();
            type = iterate(type);
            if (type == 0) break;
            devices[DeviceName(type)] = type;
        }
        report.AppendLine("AVHWDeviceType (runtime advertisement): " + string.Join(", ", devices.Keys));
        report.AppendLine("Card Print interface registry (not a decode test):");
        foreach(var entry in VideoHardwareRegistry.Interfaces)
        {
            ct.ThrowIfCancellationRequested();
            report.AppendLine($"  {entry.Label}: {(entry.Implemented?"implemented":"not implemented")} / AVHWDeviceType {entry.DeviceType}: {(devices.ContainsKey(entry.DeviceType)?"advertised":"not advertised")}");
        }
        var getConfig = (delegate* unmanaged[Cdecl]<nint, int, HardwareConfig*>)NativeLibrary.GetExport(_codec, "avcodec_get_hw_config");
        // Named decoder registration is separate from AVHWDeviceType (e.g. CUVID).
        foreach (var name in new[]{"h264", "hevc", "h264_qsv", "hevc_qsv", "h264_cuvid", "hevc_cuvid", "h264_amf", "hevc_amf", "mjpeg", "mjpeg_qsv", "mjpeg_cuvid"})
        {
            ct.ThrowIfCancellationRequested();
            var decoder = FindDecoder(name);
            if (decoder == 0) { report.AppendLine($"{name}: N/A"); continue; }
            var configurations = new List<string>();
            for (int i = 0; i < 64; i++)
            {
                var config = getConfig(decoder, i);
                if (config == null) break;
                configurations.Add($"{DeviceName(config->DeviceType)}/{PixelName(config->PixelFormat)} (0x{config->Methods:X})");
            }
            report.AppendLine($"{name}: registered (AVCodec) · " + (configurations.Count == 0 ? "AVCodecHWConfig: —" : string.Join(", ", configurations)));
        }
        report.AppendLine("DXGI / D3D11VA / D3D12VA / DXVA2 / QSV / CUDA (device creation and driver advertisement only):");
        if (string.IsNullOrWhiteSpace(adapters)) report.AppendLine("DXGI: N/A");
        foreach (var line in adapters.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            ct.ThrowIfCancellationRequested();
            if (!VideoHardwareRegistry.TryAdapter(line,out int ordinal,out string identity,out string driver,out string adapterLabel)) continue;
            report.AppendLine($"[{ordinal}] {adapterLabel} · {identity} · {driver}");
            if (devices.TryGetValue(VideoHardwareRegistry.D3D11.DeviceType, out int d3d11))
                report.AppendLine("  D3D11VA: " + TestDevice(d3d11, ordinal));
            else report.AppendLine("  D3D11VA: N/A");
            ct.ThrowIfCancellationRequested();
            foreach(var (codec,profile,label) in new[]{(264,0,"H.264"),(265,1,"HEVC Main"),(265,2,"HEVC Main10")})
                report.AppendLine("  D3D12 driver / "+label+": "+WindowsVideoAdapters.D3D12Capability(ordinal,codec,profile));
            Probe(VideoHardwareRegistry.D3D12,()=>new AvCodecD3D12(this,ordinal));
            ct.ThrowIfCancellationRequested();
            Probe(VideoHardwareRegistry.Dxva2,()=>new AvCodecDxva2(this,ordinal));
            ct.ThrowIfCancellationRequested();
            Probe(VideoHardwareRegistry.Vulkan,()=>new AvCodecVulkan(this,ordinal));
            ct.ThrowIfCancellationRequested();
            if(VideoHardwareRegistry.IsAmd(identity))Probe(VideoHardwareRegistry.Amf,()=>new AvCodecAmf(this,ordinal));
            ct.ThrowIfCancellationRequested();
            if(VideoHardwareRegistry.IsIntel(identity))
            {
                Probe(VideoHardwareRegistry.Qsv,()=>new AvCodecQsv(this,ordinal));
                ct.ThrowIfCancellationRequested();
                Probe(VideoHardwareRegistry.Qsv9,()=>new AvCodecQsv9(this,ordinal));
            }
            if(VideoHardwareRegistry.IsNvidia(identity))
            {
                // Report driver export compatibility without starting a camera.
                report.AppendLine("  "+CudaDriverInspection.Read().Report);
                // NVDEC and CUVID share the CUDA device, not the decoder registration.
                Probe(VideoHardwareRegistry.Cuda,()=>new AvCodecCuda(this,ordinal,false));
                report.AppendLine("  CUVID: shares CUDA device; named decoder registration above; live test required");
            }
            void Probe(VideoHardwareInterface entry,Func<AvCodecHardwareDevice> create)
            {
                if(!devices.ContainsKey(entry.DeviceType)){report.AppendLine("  "+entry.Label+": N/A (not advertised)");return;}
                try
                {
                    var context=create();context.ProbeDevice();
                    report.AppendLine("  "+entry.Label+": OK (device only; decoding not tested; mode "+context.DeviceCreationMode+")");
                }
                catch(NetworkCameraException ex){report.AppendLine("  "+entry.Label+": "+ex.Detail);}
                catch(EntryPointNotFoundException){report.AppendLine("  "+entry.Label+": required FFmpeg export missing");}
            }
            foreach (var (codec, profile, label) in new[]{(264, 0, "H.264"), (265, 1, "HEVC Main"), (265, 2, "HEVC Main10")})
            {
                ct.ThrowIfCancellationRequested();
                var cap = WindowsVideoAdapters.Capability(ordinal, codec, profile);
                report.AppendLine($"  D3D11 driver / {label}: " + (cap.Result == 0 ? $"advertised (1080p: {(cap.At1080 ? "yes" : "not confirmed")})" : cap.Result == 1 ? "not advertised" : $"unknown (HRESULT=0x{cap.Result:X8})"));
            }
        }
        return report.ToString().TrimEnd();
    }

    // The existing shared runtime lease prevents installation/removal during inspection.
    // No native pointers or GPU references escape this method.
    internal static (string Status, string Report) InspectInstalled(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            using var runtime = OpenInstalled();
            return ("ok", runtime.Inventory(WindowsVideoAdapters.AdapterInventory(), ct));
        }
        catch (OperationCanceledException) { throw; }
        catch (NetworkCameraException ex) when (ex.State == NetworkCameraState.DecoderMissing) { return ("missing", ""); }
        catch (IOException ex) when (ex.Message == "FFmpeg is busy.") { return ("busy", ""); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or EntryPointNotFoundException or DllNotFoundException or BadImageFormatException or UnauthorizedAccessException)
        { return ("error", ex.Message); }
    }

    public void Dispose()
    {
        if(_processOwned)return; // the OS releases the installed modules at process exit
        if (_format != 0) { NativeLibrary.Free(_format); _format = 0; }
        if (_scale != 0) { NativeLibrary.Free(_scale); _scale = 0; }
        if (_codec != 0) { NativeLibrary.Free(_codec); _codec = 0; }
        if (_util != 0) { NativeLibrary.Free(_util); _util = 0; }
        _lease?.Dispose(); _lease = null;
    }
}
