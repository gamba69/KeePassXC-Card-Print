using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace KeePassXCCardPrint.Services;

internal static unsafe class FfmpegDeviceTrace
{
    private static readonly object Gate=new();
    [ThreadStatic] private static StringBuilder? _capture;
    [ThreadStatic] private static nint _format;
    private const int Limit=768;
    internal static nint Run(FfmpegRuntime runtime,Func<nint> create)
    {
        lock(Gate)
        {
            var setLevel=(delegate* unmanaged[Cdecl]<int,void>)NativeLibrary.GetExport(runtime.Util,"av_log_set_level");
            var getLevel=(delegate* unmanaged[Cdecl]<int>)NativeLibrary.GetExport(runtime.Util,"av_log_get_level");
            var setCallback=(delegate* unmanaged[Cdecl]<nint,void>)NativeLibrary.GetExport(runtime.Util,"av_log_set_callback");
            var defaultCallback=NativeLibrary.GetExport(runtime.Util,"av_log_default_callback");
            _format=NativeLibrary.GetExport(runtime.Util,"av_log_format_line2");
            var text=new StringBuilder(Limit);_capture=text;int previous=getLevel();
            try
            {
                setCallback((nint)(delegate* unmanaged[Cdecl]<nint,int,nint,nint,void>)&Log);
                setLevel(16); // AV_LOG_ERROR: preserve failure causes, not successful initialization chatter.
                return create();
            }
            catch(NetworkCameraException ex) when(text.Length>0)
            {throw new NetworkCameraException(ex.State,ex.Detail+" / FFmpeg: "+text);}
            finally
            {
                setLevel(previous);setCallback(defaultCallback);_capture=null;_format=0;
            }
        }
    }
    [UnmanagedCallersOnly(CallConvs=new[]{typeof(CallConvCdecl)})]
    private static void Log(nint context,int level,nint format,nint args)
    {
        // A global FFmpeg callback can be called by unrelated camera/codec workers.
        // Never format or retain any text from those threads or after device creation.
        var text=_capture;if(text is null||_format==0||text.Length>=Limit||level>16)return;
        try
        {
            byte* line=stackalloc byte[512];line[0]=0;line[511]=0;int prefix=1;
            var print=(delegate* unmanaged[Cdecl]<nint,int,nint,nint,byte*,int,int*,int>)_format;
            print(context,level,format,args,line,512,&prefix);line[511]=0;
            string value=Marshal.PtrToStringUTF8((nint)line)??"";
            if(text.Length>0&&text.Length<Limit)text.Append(' ');
            foreach(char c in value){if(text.Length>=Limit)break;text.Append(char.IsControl(c)?' ':c);}
        }
        catch{ /* Never unwind managed exceptions through the FFmpeg callback. */ }
    }
    internal static void Silence(nint util)
    {
        lock(Gate)((delegate* unmanaged[Cdecl]<int,void>)NativeLibrary.GetExport(util,"av_log_set_level"))(-8);
    }
}
