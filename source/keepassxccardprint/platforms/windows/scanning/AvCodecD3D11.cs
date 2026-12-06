using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace KeePassXCCardPrint.Services;

// FFmpeg 836df4e858, avcodec 63.1.103, Windows x64. Public AVCodecContext
// fields only. The pinned ABI is checked by FfmpegRuntime before any access.
// Offsets follow avcodec.h with FF_API_INTRA_DC_PRECISION=1 and AVChannelLayout=24 bytes.
// Revalidate against the C headers whenever the pinned FFmpeg build changes.
internal sealed unsafe class AvCodecD3D11 : IAvCodecHardwareContext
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
    private readonly int _adapter,_type,_format;
    private readonly nint _defaultGetFormat;
    private readonly delegate* unmanaged[Cdecl]<nint,int,Config*> _getConfig;
    private readonly delegate* unmanaged[Cdecl]<nint*,int,byte*,nint,int,int> _create;
    private readonly delegate* unmanaged[Cdecl]<nint*,void> _unref;
    private readonly delegate* unmanaged[Cdecl]<nint,nint,int,int> _transfer;
    private readonly delegate* unmanaged[Cdecl]<nint,nint,int> _copyProps;
    private readonly delegate* unmanaged[Cdecl]<int,nint> _pixelName;
    public int? Stage {get;private set;}
    private static nint Export(nint library,string name)=>NativeLibrary.GetExport(library,name);
    internal AvCodecD3D11(FfmpegRuntime runtime,int adapter)
    {
        if(adapter is <0 or >=32)throw Init("invalid adapter");
        _adapter=adapter;
        var findType=(delegate* unmanaged[Cdecl]<byte*,int>)Export(runtime.Util,"av_hwdevice_find_type_by_name");
        var findFormat=(delegate* unmanaged[Cdecl]<byte*,int>)Export(runtime.Util,"av_get_pix_fmt");
        fixed(byte* name="d3d11va\0"u8)_type=findType(name);
        fixed(byte* name="d3d11\0"u8)_format=findFormat(name);
        if(_type<=0||_format<0)throw Init("D3D11VA unavailable in FFmpeg");
        _defaultGetFormat=Export(runtime.Codec,"avcodec_default_get_format");
        _getConfig=(delegate* unmanaged[Cdecl]<nint,int,Config*>)Export(runtime.Codec,"avcodec_get_hw_config");
        _create=(delegate* unmanaged[Cdecl]<nint*,int,byte*,nint,int,int>)Export(runtime.Util,"av_hwdevice_ctx_create");
        _unref=(delegate* unmanaged[Cdecl]<nint*,void>)Export(runtime.Util,"av_buffer_unref");
        _transfer=(delegate* unmanaged[Cdecl]<nint,nint,int,int>)Export(runtime.Util,"av_hwframe_transfer_data");
        _copyProps=(delegate* unmanaged[Cdecl]<nint,nint,int>)Export(runtime.Util,"av_frame_copy_props");
        _pixelName=(delegate* unmanaged[Cdecl]<int,nint>)Export(runtime.Util,"av_get_pix_fmt_name");
    }
    private static NetworkCameraException Init(string stage,int rc=0)=>new(NetworkCameraState.VideoInitializationFailed,$"libavcodec D3D11VA / {stage} / {rc}");
    private static NetworkCameraException Fail(string stage,int rc=0)=>new(NetworkCameraState.VideoDecodeFailed,$"libavcodec D3D11VA / {stage} / {rc}");
    public void Bind(nint context,nint decoder)
    {
        Stage=2;
        bool supported=false;
        for(int i=0;i<64;i++)
        {
            var config=_getConfig(decoder,i);if(config==null)break;
            if(config->DeviceType==_type&&config->PixelFormat==_format&&(config->Methods&1)!=0){supported=true;break;}
        }
        if(!supported)throw Init("codec has no D3D11VA device configuration");
        var ctx=(ContextFields*)context;
        // Fail closed if the known public fields do not match a fresh allocated context.
        if(ctx->GetFormat!=_defaultGetFormat||ctx->Opaque!=0||ctx->HardwareDevice!=0||ctx->HardwareFrames!=0)
            throw Init("AVCodecContext layout mismatch");
        nint device=0;
        try
        {
            var ordinal=Encoding.ASCII.GetBytes(_adapter.ToString(CultureInfo.InvariantCulture)+"\0");
            int rc;fixed(byte* p=ordinal)rc=_create(&device,_type,p,0,0);
            if(rc<0||device==0)throw Init("device creation",rc);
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
            throw new InvalidDataException("FFmpeg D3D11VA public context layout");
        int* offered=stackalloc int[4]{0,23,71,-1};
        if(Choose(71,offered)!=71||Choose(72,offered)!=-1||Choose(-1,offered)!=-1||Choose(71,null)!=-1)
            throw new InvalidDataException("FFmpeg hardware format negotiation");
    }
}
