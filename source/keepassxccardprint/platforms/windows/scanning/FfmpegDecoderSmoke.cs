using System.Runtime.InteropServices;
using System.Text;

namespace KeePassXCCardPrint.Services;

// Fixed, tiny compatibility fixtures. No encoder, performance score or cache.
internal static unsafe class FfmpegDecoderSmoke
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Packet { internal nint Buffer;internal long Pts,Dts;internal nint Data;internal int Size; }
    internal static void Verify(FfmpegRuntime runtime,CancellationToken ct)
    {
        Check(runtime,"h264",DecoderProbeFixtures.H264,0,ct);
        Check(runtime,"hevc",DecoderProbeFixtures.Main8,0,ct);
        Check(runtime,"hevc",DecoderProbeFixtures.Main10,62,ct);
    }
    private static void Check(FfmpegRuntime runtime,string codec,string[] units,int format,CancellationToken ct)
    {
        nint c=runtime.Codec,u=runtime.Util;
        nint C(string name)=>NativeLibrary.GetExport(c,name);
        nint U(string name)=>NativeLibrary.GetExport(u,name);
        var find=(delegate* unmanaged[Cdecl]<byte*,nint>)C("avcodec_find_decoder_by_name");
        var alloc=(delegate* unmanaged[Cdecl]<nint,nint>)C("avcodec_alloc_context3");
        var open=(delegate* unmanaged[Cdecl]<nint,nint,nint,int>)C("avcodec_open2");
        var free=(delegate* unmanaged[Cdecl]<nint*,void>)C("avcodec_free_context");
        var packetAlloc=(delegate* unmanaged[Cdecl]<nint>)C("av_packet_alloc");
        var packetFree=(delegate* unmanaged[Cdecl]<nint*,void>)C("av_packet_free");
        var packetNew=(delegate* unmanaged[Cdecl]<nint,int,int>)C("av_new_packet");
        var packetUnref=(delegate* unmanaged[Cdecl]<nint,void>)C("av_packet_unref");
        var frameAlloc=(delegate* unmanaged[Cdecl]<nint>)U("av_frame_alloc");
        var frameFree=(delegate* unmanaged[Cdecl]<nint*,void>)U("av_frame_free");
        var frameUnref=(delegate* unmanaged[Cdecl]<nint,void>)U("av_frame_unref");
        var send=(delegate* unmanaged[Cdecl]<nint,nint,int>)C("avcodec_send_packet");
        var receive=(delegate* unmanaged[Cdecl]<nint,nint,int>)C("avcodec_receive_frame");
        nint decoder;fixed(byte* name=Encoding.ASCII.GetBytes(codec+"\0"))decoder=find(name);
        if(decoder==0)throw new InvalidDataException("Missing decoder: "+codec);
        nint ctx=alloc(decoder),packet=0,frame=0;
        try
        {
            if(ctx==0||open(ctx,decoder,0)<0)throw new InvalidDataException("Decoder open: "+codec);
            packet=packetAlloc();frame=frameAlloc();
            if(packet==0||frame==0)throw new OutOfMemoryException();
            int pictures=0;
            for(int i=0;i<=units.Length;i++)
            {
                ct.ThrowIfCancellationRequested();
                if(i<units.Length)
                {
                    byte[] bytes=Convert.FromBase64String(units[i]);
                    if(packetNew(packet,bytes.Length)<0)throw new InvalidDataException("Smoke packet allocation");
                    var p=(Packet*)packet;p->Pts=p->Dts=i;
                    Marshal.Copy(bytes,0,p->Data,bytes.Length);
                }
                int hr=send(ctx,i<units.Length?packet:0);
                if(i<units.Length)packetUnref(packet);
                if(hr<0)throw new InvalidDataException($"Decoder send: {codec} ({hr})");
                while(true)
                {
                    ct.ThrowIfCancellationRequested();hr=receive(ctx,frame);
                    if(hr is -11 or -541478725)break;
                    if(hr<0)throw new InvalidDataException($"Decoder receive: {codec} ({hr})");
                    if(Marshal.ReadInt32(frame,104)!=DecoderProbeFixtures.Width||Marshal.ReadInt32(frame,108)!=DecoderProbeFixtures.Height||Marshal.ReadInt32(frame,116)!=format||Marshal.ReadIntPtr(frame)==0)
                        throw new InvalidDataException("Unexpected decoded fixture: "+codec);
                    pictures++;frameUnref(frame);
                }
            }
            if(pictures<2)throw new InvalidDataException("No decoded fixture pictures: "+codec);
        }
        finally{if(frame!=0)frameFree(&frame);if(packet!=0)packetFree(&packet);if(ctx!=0)free(&ctx);}
    }
}
