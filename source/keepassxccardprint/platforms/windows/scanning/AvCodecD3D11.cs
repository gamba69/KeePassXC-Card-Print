using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace KeePassXCCardPrint.Services;

// FFmpeg 836df4e858, avcodec 63.1.103, Windows x64. Public AVCodecContext
// fields only. The pinned ABI is checked by FfmpegRuntime before any access.
// Offsets follow avcodec.h with FF_API_INTRA_DC_PRECISION=1 and AVChannelLayout=24 bytes.
// Revalidate against the C headers whenever the pinned FFmpeg build changes.
// Shared strict device binding. QSV derives its device from the selected
// Intel D3D11/D3D9 device; other APIs create their own hardware contexts.
internal unsafe class AvCodecHardwareDevice : IAvCodecHardwareContext
{
    [StructLayout(LayoutKind.Explicit)]
    private struct ContextFields
    {
        [FieldOffset(48)] public nint Opaque;
        [FieldOffset(192)] public nint GetFormat;
        [FieldOffset(552)] public nint HardwareFrames;
        [FieldOffset(560)] public nint HardwareDevice;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Config { public int PixelFormat,Methods,DeviceType; }
    private readonly int _adapter,_type,_format,_childType;
    private readonly string _label;
    private readonly FfmpegRuntime _runtime;
    private readonly bool _legacyQsv,_cuda,_dxva2,_amf,_vulkan;
    private readonly nint _defaultGetFormat;
    private readonly delegate* unmanaged[Cdecl]<nint,int,Config*> _getConfig;
    private readonly delegate* unmanaged[Cdecl]<nint*,int,byte*,nint,int,int> _create;
    private readonly delegate* unmanaged[Cdecl]<nint*,int,nint,int,int> _derive;
    private readonly delegate* unmanaged[Cdecl]<nint*,void> _unref;
    private readonly delegate* unmanaged[Cdecl]<nint,nint,int,int> _transfer;
    private readonly delegate* unmanaged[Cdecl]<nint,nint,int> _copyProps;
    private readonly delegate* unmanaged[Cdecl]<int,nint> _pixelName;
    public int? Stage {get;private set;}
    private static nint Export(nint library,string name)=>NativeLibrary.GetExport(library,name);
    protected AvCodecHardwareDevice(FfmpegRuntime runtime,int adapter,bool qsv,bool legacyQsv=false,bool cuda=false,bool cuvid=false,bool d3d12=false,bool dxva2=false,bool amf=false,bool vulkan=false)
    {
        _runtime=runtime;_legacyQsv=legacyQsv;_cuda=cuda;_dxva2=dxva2;_amf=amf;_vulkan=vulkan;
        _label=amf?"AMF":vulkan?"Vulkan Video":cuda?(cuvid?"CUVID":"CUDA / NVDEC"):qsv?(legacyQsv?"QSV / DXVA2":"QSV / D3D11"):d3d12?"D3D12VA":dxva2?"DXVA2":"D3D11VA";
        if(adapter is <0 or >=32)throw Init("invalid adapter");
        _adapter=adapter;
        var findType=(delegate* unmanaged[Cdecl]<byte*,int>)Export(runtime.Util,"av_hwdevice_find_type_by_name");
        var findFormat=(delegate* unmanaged[Cdecl]<byte*,int>)Export(runtime.Util,"av_get_pix_fmt");
        ReadOnlySpan<byte> type=amf?"amf\0"u8:vulkan?"vulkan\0"u8:cuda?"cuda\0"u8:qsv?"qsv\0"u8:d3d12?"d3d12va\0"u8:dxva2?"dxva2\0"u8:"d3d11va\0"u8;
        ReadOnlySpan<byte> format=amf?"amf\0"u8:vulkan?"vulkan\0"u8:cuda?"cuda\0"u8:qsv?"qsv\0"u8:d3d12?"d3d12\0"u8:dxva2?"dxva2_vld\0"u8:"d3d11\0"u8;
        fixed(byte* name=type)_type=findType(name);
        fixed(byte* name=format)_format=findFormat(name);
        if(_type<=0||_format<0)throw Init("hardware interface unavailable in FFmpeg");
        if(qsv||amf)
        {
            ReadOnlySpan<byte> child=legacyQsv?"dxva2\0"u8:"d3d11va\0"u8;
            fixed(byte* name=child)_childType=findType(name);
            if(_childType<=0)throw Init("child device type unavailable in FFmpeg");
            _derive=(delegate* unmanaged[Cdecl]<nint*,int,nint,int,int>)Export(runtime.Util,"av_hwdevice_ctx_create_derived");
        }
        _defaultGetFormat=Export(runtime.Codec,"avcodec_default_get_format");
        _getConfig=(delegate* unmanaged[Cdecl]<nint,int,Config*>)Export(runtime.Codec,"avcodec_get_hw_config");
        _create=(delegate* unmanaged[Cdecl]<nint*,int,byte*,nint,int,int>)Export(runtime.Util,"av_hwdevice_ctx_create");
        _unref=(delegate* unmanaged[Cdecl]<nint*,void>)Export(runtime.Util,"av_buffer_unref");
        _transfer=(delegate* unmanaged[Cdecl]<nint,nint,int,int>)Export(runtime.Util,"av_hwframe_transfer_data");
        _copyProps=(delegate* unmanaged[Cdecl]<nint,nint,int>)Export(runtime.Util,"av_frame_copy_props");
        _pixelName=(delegate* unmanaged[Cdecl]<int,nint>)Export(runtime.Util,"av_get_pix_fmt_name");
    }
    private string Code(int rc)=>rc<0?_runtime.Error(rc):rc.ToString(CultureInfo.InvariantCulture);
    private NetworkCameraException Init(string stage,int rc=0)=>new(NetworkCameraState.VideoInitializationFailed,$"libavcodec {_label} / {stage} / {Code(rc)}");
    private NetworkCameraException Fail(string stage,int rc=0)=>new(NetworkCameraState.VideoDecodeFailed,$"libavcodec {_label} / {stage} / {Code(rc)}");
    internal string DeviceCreationMode {get;private set;}="default";
    private nint CreateDevice()
    {
        DeviceCreationMode="default";
        if(!_cuda)return FfmpegDeviceTrace.Run(_runtime,()=>CreateDeviceCore(false));
        var driver=CudaDriverInspection.Read();
        if(driver.Incompatibility is { } incompatible)
            throw new NetworkCameraException(NetworkCameraState.VideoInitializationFailed,$"libavcodec {_label} / CUDA driver incompatible / {incompatible}");
        try{return FfmpegDeviceTrace.Run(_runtime,()=>CreateDeviceCore(false));}
        catch(NetworkCameraException first) when(CudaDriverInspection.CanRetryPrimary(first.Detail))
        {
            // Only retry an actual context-creation failure, never a missing DLL,
            // missing symbol, incompatible adapter, or failed CUDA initialization.
            try
            {
                nint device=FfmpegDeviceTrace.Run(_runtime,()=>CreateDeviceCore(true));
                DeviceCreationMode="primary_ctx";return device;
            }
            catch(NetworkCameraException second)
            {throw new NetworkCameraException(second.State,first.Detail+" / primary_ctx retry: "+second.Detail);}
        }
    }
    private nint CreateDeviceCore(bool primary)
    {
        nint child=0,device=0;
        try
        {
            // D3D12VA uses the DXGI ordinal; reject a missing adapter before
            // FFmpeg can fall back to the default device after enumeration fails.
            if(!WindowsVideoAdapters.AdapterInventory().Split('\n',StringSplitOptions.RemoveEmptyEntries).Any(line=>
                VideoHardwareRegistry.TryAdapter(line,out int index,out _,out _,out _)&&index==_adapter))throw Init("adapter unavailable");
            int deviceOrdinal=_vulkan?WindowsVulkanDeviceMap.Resolve(_adapter):_cuda||_legacyQsv||_dxva2?WindowsVideoDeviceMap.Resolve(_adapter,_cuda):_adapter;
            var ordinal=Encoding.ASCII.GetBytes(deviceOrdinal.ToString(CultureInfo.InvariantCulture)+"\0");
            if(_childType!=0)
            {
                // Derive QSV/AMF only from the selected vendor device.
                if(!WindowsVideoAdapters.AdapterInventory().Split('\n',StringSplitOptions.RemoveEmptyEntries).Any(line=>
                    VideoHardwareRegistry.TryAdapter(line,out int index,out string identity,out _,out _)&&index==_adapter&&(_amf?VideoHardwareRegistry.IsAmd(identity):VideoHardwareRegistry.IsIntel(identity))))
                    throw Init(_amf?"AMD adapter unavailable":"Intel adapter unavailable");
                int rc;fixed(byte* p=ordinal)rc=_create(&child,_childType,p,0,0);
                if(rc<0||child==0)throw Init(_legacyQsv?"DXVA2 child creation":"D3D11 child creation",rc);
                // FFmpeg derives the hardware QSV session on this exact child.
                // The resulting AVBufferRef retains the child device.
                rc=_derive(&device,_type,child,0);
                if(rc<0||device==0)throw Init(_amf?"AMF derivation":"QSV derivation",rc);
            }
            else
            {
                int rc;
                if(primary)
                {
                    nint opts=0;
                    var set=(delegate* unmanaged[Cdecl]<nint*,byte*,byte*,int,int>)Export(_runtime.Util,"av_dict_set");
                    var free=(delegate* unmanaged[Cdecl]<nint*,void>)Export(_runtime.Util,"av_dict_free");
                    try
                    {
                        fixed(byte* key="primary_ctx\0"u8)fixed(byte* value="1\0"u8)rc=set(&opts,key,value,0);
                        if(rc<0)throw Init("primary_ctx option",rc);
                        fixed(byte* p=ordinal)rc=_create(&device,_type,p,opts,0);
                    }
                    finally{free(&opts);}
                }
                else fixed(byte* p=ordinal)rc=_create(&device,_type,p,0,0);
                if(rc<0||device==0)
                {
                    string stage=primary?"primary_ctx device creation":"device creation";
                    if(_label=="D3D12VA")stage+=" / "+WindowsVideoAdapters.D3D12Capability(_adapter,264,0)+" / "+WindowsVideoAdapters.D3D12Capability(_adapter,265,1)+" / "+WindowsVideoAdapters.D3D12Capability(_adapter,265,2);
                    throw Init(stage,rc);
                }
            }
            if(_vulkan)WindowsVulkanDeviceMap.VerifyCreated(_adapter,device,_type);
            nint result=device;device=0;return result;
        }
        finally{if(device!=0)_unref(&device);if(child!=0)_unref(&child);}
    }
    internal void ProbeDevice()
    {
        nint device=CreateDevice();_unref(&device);
    }
    public void Bind(nint context,nint decoder)
    {
        Stage=2;
        bool supported=false;
        for(int i=0;i<64;i++)
        {
            var config=_getConfig(decoder,i);if(config==null)break;
            if(config->DeviceType==_type&&config->PixelFormat==_format&&(config->Methods&1)!=0){supported=true;break;}
        }
        if(!supported)throw Init("codec has no matching hardware device configuration");
        var ctx=(ContextFields*)context;
        // Fail closed if the known public fields do not match a fresh allocated context.
        if(ctx->GetFormat!=_defaultGetFormat||ctx->Opaque!=0||ctx->HardwareDevice!=0||ctx->HardwareFrames!=0)
            throw Init("AVCodecContext layout mismatch");
        nint device=0;
        try
        {
            device=CreateDevice();
            // Ownership of this AVBufferRef is transferred to AVCodecContext.
            // avcodec_free_context releases it, including when avcodec_open2 fails.
            ctx->Opaque=(nint)(_format+1);
            ctx->GetFormat=(nint)(delegate* unmanaged[Cdecl]<nint,int*,int>)&GetHardwareFormat;
            ctx->HardwareDevice=device;device=0;
            Stage=null;
        }
        finally{if(device!=0)_unref(&device);}
    }
    [UnmanagedCallersOnly(CallConvs=new[]{typeof(CallConvCdecl)})]
    private static int GetHardwareFormat(nint context,int* formats)
    {
        if(context==0)return -1;
        int wanted=(int)((ContextFields*)context)->Opaque-1;
        return Choose(wanted,formats);
    }
    // Reject CPU fallback, including a second negotiation after hardware setup fails.
    private static int Choose(int wanted,int* formats)
    {
        if(wanted<0||formats==null)return -1;
        for(int i=0;i<64&&formats[i]!=-1;i++)if(formats[i]==wanted)return wanted;
        return -1;
    }
    public void RequireSurface(int format)
    {
        if(format==_format)return;
        Stage=11;throw Fail("hardware surface not confirmed",format);
    }
    public void TransferPixels(nint destination,nint source)
    {
        int rc=_transfer(destination,source,0);if(rc<0)throw Fail("GPU readback",rc);
    }
    public void CopyProperties(nint destination,nint source)
    {
        int rc=_copyProps(destination,source);if(rc<0)throw Fail("frame properties",rc);
    }
    public string PixelName(int format)=>Marshal.PtrToStringUTF8(_pixelName(format))??"unknown";
    internal static void Verify()
    {
        if(IntPtr.Size!=8)return;
        if(Marshal.OffsetOf<ContextFields>(nameof(ContextFields.Opaque)).ToInt32()!=48||
            Marshal.OffsetOf<ContextFields>(nameof(ContextFields.GetFormat)).ToInt32()!=192||
            Marshal.OffsetOf<ContextFields>(nameof(ContextFields.HardwareFrames)).ToInt32()!=552||
            Marshal.OffsetOf<ContextFields>(nameof(ContextFields.HardwareDevice)).ToInt32()!=560||sizeof(Config)!=12)
            throw new InvalidDataException("FFmpeg hardware public context layout");
        int* offered=stackalloc int[4]{0,23,71,-1};
        if(Choose(71,offered)!=71||Choose(72,offered)!=-1||Choose(-1,offered)!=-1||Choose(71,null)!=-1)
            throw new InvalidDataException("FFmpeg hardware format negotiation");
    }
}

internal sealed class AvCodecD3D11(FfmpegRuntime runtime,int adapter):AvCodecHardwareDevice(runtime,adapter,false) { }
internal sealed class AvCodecQsv(FfmpegRuntime runtime,int adapter):AvCodecHardwareDevice(runtime,adapter,true) { }
internal sealed class AvCodecQsv9(FfmpegRuntime runtime,int adapter):AvCodecHardwareDevice(runtime,adapter,true,legacyQsv:true) { }
internal sealed class AvCodecCuda(FfmpegRuntime runtime,int adapter,bool cuvid):AvCodecHardwareDevice(runtime,adapter,false,cuda:true,cuvid:cuvid) { }
internal sealed class AvCodecD3D12(FfmpegRuntime runtime,int adapter):AvCodecHardwareDevice(runtime,adapter,false,d3d12:true) { }
internal sealed class AvCodecDxva2(FfmpegRuntime runtime,int adapter):AvCodecHardwareDevice(runtime,adapter,false,dxva2:true) { }
internal sealed class AvCodecAmf(FfmpegRuntime runtime,int adapter):AvCodecHardwareDevice(runtime,adapter,false,amf:true) { }
internal sealed class AvCodecVulkan(FfmpegRuntime runtime,int adapter):AvCodecHardwareDevice(runtime,adapter,false,vulkan:true) { }
