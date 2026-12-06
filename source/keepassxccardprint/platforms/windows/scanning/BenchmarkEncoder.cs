using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace KeePassXCCardPrint.Services;

// Native AOT compatible, pinned to FFmpeg 836df4e858 (avcodec 63.1.103,
// avutil 61.1.103). The same leased DLLs are used for encoding and decoding.
// No subprocess, shell, installed system encoder or GPU encoder participates.
internal static unsafe class BenchmarkEncoder
{
    // Public C layouts from libavcodec/avcodec.h, libavcodec/packet.h and
    // libavutil/frame.h at the pinned commit, Windows x64 (LLP64).
    [StructLayout(LayoutKind.Explicit,Size=140)]
    private struct ContextPrefix
    {
        [FieldOffset(32)]internal nint Private;
        [FieldOffset(84)]internal int TimeNum;
        [FieldOffset(88)]internal int TimeDen;
        [FieldOffset(100)]internal int RateNum;
        [FieldOffset(104)]internal int RateDen;
        [FieldOffset(112)]internal int Width;
        [FieldOffset(116)]internal int Height;
        [FieldOffset(128)]internal int AspectNum;
        [FieldOffset(132)]internal int AspectDen;
        [FieldOffset(136)]internal int Format;
    }
    [StructLayout(LayoutKind.Explicit,Size=284)]
    private struct FramePrefix
    {
        [FieldOffset(0)]internal nint Y;
        [FieldOffset(8)]internal nint U;
        [FieldOffset(16)]internal nint V;
        [FieldOffset(64)]internal int YStride;
        [FieldOffset(68)]internal int UStride;
        [FieldOffset(72)]internal int VStride;
        [FieldOffset(104)]internal int Width;
        [FieldOffset(108)]internal int Height;
        [FieldOffset(116)]internal int Format;
        [FieldOffset(124)]internal int AspectNum;
        [FieldOffset(128)]internal int AspectDen;
        [FieldOffset(136)]internal long Pts;
        [FieldOffset(152)]internal int TimeNum;
        [FieldOffset(156)]internal int TimeDen;
        [FieldOffset(280)]internal int ColorRange;
    }
    [StructLayout(LayoutKind.Explicit,Size=36)]
    private struct PacketPrefix
    {
        [FieldOffset(24)]internal nint Data;
        [FieldOffset(32)]internal int Size;
    }
    private const int Again=-11,Eof=-541478725;
    private static nint Export(nint library,string name)=>NativeLibrary.GetExport(library,name);
    private static nint Named(nint library,string export,string name)
    {
        byte[] bytes=Encoding.ASCII.GetBytes(name+"\0");
        fixed(byte* p=bytes)return ((delegate* unmanaged[Cdecl]<byte*,nint>)Export(library,export))(p);
    }
    private static int PixelFormat(FfmpegRuntime rt,string name)
    {
        byte[] bytes=Encoding.ASCII.GetBytes(name+"\0");
        fixed(byte* p=bytes)return ((delegate* unmanaged[Cdecl]<byte*,int>)Export(rt.Util,"av_get_pix_fmt"))(p);
    }
    private static void Check(FfmpegRuntime rt,int rc,string stage)
    {
        if(rc>=0)return;
        byte* error=stackalloc byte[256];error[0]=0;
        ((delegate* unmanaged[Cdecl]<int,byte*,nuint,int>)Export(rt.Util,"av_strerror"))(rc,error,256);
        throw new InvalidDataException($"{stage}: {rc} ({Marshal.PtrToStringUTF8((nint)error)})");
    }
    private static void Option(FfmpegRuntime rt,nint obj,string name,string value)
    {
        byte[] n=Encoding.ASCII.GetBytes(name+"\0"),v=Encoding.ASCII.GetBytes(value+"\0");
        fixed(byte* pn=n,pv=v)Check(rt,((delegate* unmanaged[Cdecl]<nint,byte*,byte*,int,int>)Export(rt.Util,"av_opt_set"))(obj,pn,pv,0),"Encoder option "+name);
    }
    internal static void Validate(FfmpegRuntime rt,CancellationToken ct=default)
    {
        // Actually open and encode with all three profiles before committing the
        // downloaded runtime. In particular, mere x265 registration is not Main10 support.
        foreach(string codec in DecoderBenchmark.Codecs)
        {
            ct.ThrowIfCancellationRequested();using var output=new MemoryStream();
            Encode(rt,new BenchmarkSize(320,240,1),codec,2,output,2*1024*1024,ct);
            byte[][] units=DecoderBenchmark.Split(output.ToArray(),codec!="H264",2);
            if(BenchmarkStreamFormat.Inspect(units[0],codec!="H264")!=(320,240,codec=="Main10"?10:8))
                throw new InvalidDataException("Encoder validation SPS: "+codec);
        }
    }
    internal static void Encode(FfmpegRuntime rt,BenchmarkSize size,string codec,int frames,Stream output,long limit,CancellationToken ct,Action<double>? progress=null)
    {
        if(!DecoderBenchmark.Codecs.Contains(codec)||size.Width<320||size.Height<240||size.Width%2!=0||size.Height%2!=0||
            (long)size.Width*size.Height>8_294_400||frames is <1 or >300||limit<=0)throw new ArgumentException("Benchmark encoder geometry");
        bool avc=codec=="H264",ten=codec=="Main10";string name=avc?"libx264":"libx265";
        nint encoder=Named(rt.Codec,"avcodec_find_encoder_by_name",name);
        if(encoder==0)throw new InvalidDataException("Missing encoder: "+name);
        int fmt=PixelFormat(rt,ten?"yuv420p10le":"yuv420p");
        if(fmt<0)throw new InvalidDataException("Missing encoder pixel format: "+codec);
        var alloc=(delegate* unmanaged[Cdecl]<nint,nint>)Export(rt.Codec,"avcodec_alloc_context3");
        var free=(delegate* unmanaged[Cdecl]<nint*,void>)Export(rt.Codec,"avcodec_free_context");
        var freeFrame=(delegate* unmanaged[Cdecl]<nint*,void>)Export(rt.Util,"av_frame_free");
        var freePacket=(delegate* unmanaged[Cdecl]<nint*,void>)Export(rt.Codec,"av_packet_free");
        var send=(delegate* unmanaged[Cdecl]<nint,nint,int>)Export(rt.Codec,"avcodec_send_frame");
        var receive=(delegate* unmanaged[Cdecl]<nint,nint,int>)Export(rt.Codec,"avcodec_receive_packet");
        var unref=(delegate* unmanaged[Cdecl]<nint,void>)Export(rt.Codec,"av_packet_unref");
        var writable=(delegate* unmanaged[Cdecl]<nint,int>)Export(rt.Util,"av_frame_make_writable");
        nint context=0,frame=0,packet=0;
        try
        {
            context=alloc(encoder);if(context==0)throw new OutOfMemoryException("Encoder context");
            var c=(ContextPrefix*)context;
            if(c->Private==0||c->Width!=0||c->Height!=0||c->Format!=-1)throw new InvalidDataException("Encoder context ABI");
            c->Width=size.Width;c->Height=size.Height;c->Format=fmt;
            c->TimeNum=1;c->TimeDen=DecoderBenchmark.SourceFps;c->RateNum=DecoderBenchmark.SourceFps;c->RateDen=1;c->AspectNum=c->AspectDen=1;
            string rate=(size.Rate*1_000_000).ToString(CultureInfo.InvariantCulture);
            Option(rt,context,"b",rate);Option(rt,context,"maxrate",rate);Option(rt,context,"bufsize",rate);
            Option(rt,context,"g","30");Option(rt,context,"bf","0");Option(rt,context,"threads","4");
            Option(rt,context,"color_range","1");Option(rt,context,"colorspace","1");
            Option(rt,c->Private,"preset","fast");Option(rt,c->Private,"profile",avc?"high":ten?"main10":"main");
            const string common="aud=1:repeat-headers=1:keyint=30:min-keyint=30:scenecut=0:ref=4";
            Option(rt,c->Private,avc?"x264-params":"x265-params",avc?common:common+":open-gop=0:pools=4:frame-threads=2:log-level=error");
            Check(rt,((delegate* unmanaged[Cdecl]<nint,nint,nint,int>)Export(rt.Codec,"avcodec_open2"))(context,encoder,0),"Open "+codec);
            if(c->Width!=size.Width||c->Height!=size.Height||c->Format!=fmt)throw new InvalidDataException("Encoder negotiated unexpected format: "+codec);
            frame=((delegate* unmanaged[Cdecl]<nint>)Export(rt.Util,"av_frame_alloc"))();
            packet=((delegate* unmanaged[Cdecl]<nint>)Export(rt.Codec,"av_packet_alloc"))();
            if(frame==0||packet==0)throw new OutOfMemoryException("Encoder frame/packet");
            var f=(FramePrefix*)frame;f->Width=size.Width;f->Height=size.Height;f->Format=fmt;f->ColorRange=1;
            f->AspectNum=f->AspectDen=1;f->TimeNum=1;f->TimeDen=DecoderBenchmark.SourceFps;
            Check(rt,((delegate* unmanaged[Cdecl]<nint,int,int>)Export(rt.Util,"av_frame_get_buffer"))(frame,32),"Encoder frame buffer");
            var scene=new Scene(size.Width,size.Height,ten);
            long bytes=0;int packets=0;
            // Local helper takes handles by value: no address of captured variables.
            int Drain(nint ctx,nint pkt)
            {
                while(true)
                {
                    ct.ThrowIfCancellationRequested();int rc=receive(ctx,pkt);
                    if(rc==Again||rc==Eof)return rc;
                    Check(rt,rc,"Receive "+codec+" packet");
                    try
                    {
                        var p=(PacketPrefix*)pkt;
                        if(p->Data==0||p->Size<=0||p->Size>NetworkCameraSource.MaxFrameBytes||p->Size>limit-bytes||++packets>frames)
                            throw new InvalidDataException("Encoded packet count or size limit: "+codec);
                        output.Write(new ReadOnlySpan<byte>((void*)p->Data,p->Size));bytes+=p->Size;
                        progress?.Invoke((double)packets/frames);
                    }
                    finally{unref(pkt);}
                }
            }
            for(int i=0;i<frames;i++)
            {
                ct.ThrowIfCancellationRequested();Check(rt,writable(frame),"Writable encoder frame");
                scene.Write(f,i);f->Pts=i;
                int rc=send(context,frame);
                if(rc==Again){_=Drain(context,packet);rc=send(context,frame);}
                Check(rt,rc,"Send "+codec+" frame");_=Drain(context,packet);
            }
            ct.ThrowIfCancellationRequested();Check(rt,send(context,0),"Flush "+codec);
            if(Drain(context,packet)!=Eof||packets!=frames||bytes==0)throw new InvalidDataException("Incomplete encoded stream: "+codec);
        }
        finally
        {
            if(packet!=0)freePacket(&packet);
            if(frame!=0)freeFrame(&frame);
            if(context!=0)free(&context);
        }
    }
    // Raw string literals preserve source line endings. A Windows checkout may
    // therefore contain CRLF even though the same source was tested with LF.
    private static string[] ParseMarker(string marker)
    {
        string[] rows=marker.Replace("\r\n","\n",StringComparison.Ordinal).Split('\n');
        if(rows.Length!=33||rows.Any(r=>r.Length!=33||r.Any(c=>c!='0'&&c!='1')))
            throw new InvalidDataException("Benchmark marker geometry");
        return rows;
    }
    internal static void VerifyMarker()
    {
        string lf=DecoderBenchmark.Marker.Replace("\r\n","\n",StringComparison.Ordinal);
        var expected=ParseMarker(lf);
        if(!expected.SequenceEqual(ParseMarker(lf.Replace("\n","\r\n",StringComparison.Ordinal))))
            throw new InvalidDataException("Benchmark marker line endings");
        try{_=ParseMarker(lf.Replace('0','x'));}catch(InvalidDataException){return;}
        throw new InvalidDataException("Benchmark accepted invalid marker pixels");
    }
    // Deterministic limited-range YUV420 scene. Build one detailed image per
    // plane and translate it with each frame; add a moving checker tile and the
    // same genuine fixed QR marker used by the existing validation code.
    private sealed class Scene
    {
        private readonly int _w,_h,_b;
        private readonly byte[] _y,_u,_v,_qr;
        internal Scene(int width,int height,bool ten)
        {
            _w=width;_h=height;_b=ten?2:1;
            _y=new byte[checked(width*height*_b)];_u=new byte[checked(width/2*(height/2)*_b)];_v=new byte[_u.Length];
            _qr=new byte[198*198*_b];
            for(int y=0;y<height;y++)for(int x=0;x<width;x++)
            {
                uint hash=unchecked((uint)(x*73856093)^(uint)(y*19349663));hash^=hash>>13;hash=unchecked(hash*1274126177u);
                int v=24+((x*3/16+y*5/16+(x/48^y/48)*13+(x^y)%17+(int)(hash%37))%204);
                Put(_y,(y*width+x)*_b,v);
            }
            for(int y=0;y<height/2;y++)for(int x=0;x<width/2;x++)
            {
                int at=(y*(width/2)+x)*_b;
                Put(_u,at,64+((x/8+y/11)%128));Put(_v,at,64+((x/13+y/5)%128));
            }
            string[] rows=ParseMarker(DecoderBenchmark.Marker);
            for(int y=0;y<198;y++)for(int x=0;x<198;x++)Put(_qr,(y*198+x)*_b,rows[y/6][x/6]=='1'?16:235);
        }
        private void Put(byte[] dst,int at,int value)
        {if(_b==1)dst[at]=(byte)value;else{int v=value<<2;dst[at]=(byte)v;dst[at+1]=(byte)(v>>8);}}
        private void Fill(Span<byte> dst,int value)
        {if(_b==1)dst.Fill((byte)value);else MemoryMarshal.Cast<byte,ushort>(dst).Fill((ushort)(value<<2));}
        private void Plane(byte[] src,nint dest,int stride,int w,int h,int shiftX,int shiftY)
        {
            int row=w*_b;if(dest==0||stride<row)throw new InvalidDataException("Encoder plane pitch");
            shiftX%=w;shiftY%=h;int offset=shiftX*_b;
            for(int y=0;y<h;y++)
            {
                var from=src.AsSpan(((y+shiftY)%h)*row,row);var to=new Span<byte>((void*)(dest+(nint)y*stride),row);
                from[offset..].CopyTo(to);from[..offset].CopyTo(to[(row-offset)..]);
            }
        }
        internal void Write(FramePrefix* f,int index)
        {
            Plane(_y,f->Y,f->YStride,_w,_h,index*4,index*2);
            // Independently moving fine texture over a substantial area, like a handheld camera
            // viewing printed material; not just a globally translated static background.
            int blockW=(_w/3)&~1,blockH=(_h/3)&~1;
            int bx=(index*19)%(_w-blockW),by=(index*11)%(_h-blockH);
            for(int y=0;y<blockH;y++)
            {
                int row=blockW*_b;int srcY=(y*2+index*3)%_h;int srcX=(index*7+y/16)%(_w-blockW);
                _y.AsSpan((srcY*_w+srcX)*_b,row).CopyTo(new Span<byte>((void*)(f->Y+(nint)(by+y)*f->YStride+bx*_b),row));
            }
            Plane(_u,f->U,f->UStride,_w/2,_h/2,index*2,index);
            Plane(_v,f->V,f->VStride,_w/2,_h/2,index*2,index);
            int x0=(index*12)%(_w-96),y0=(index*6)%(_h-96);
            for(int y=0;y<96;y++)for(int x=0;x<96;x+=4)
                Fill(new Span<byte>((void*)(f->Y+(nint)(y0+y)*f->YStride+(x0+x)*_b),4*_b),((x/4+y/4)&1)==0?32:212);
            for(int y=0;y<198;y++)_qr.AsSpan(y*198*_b,198*_b).CopyTo(new Span<byte>((void*)(f->Y+(nint)(32+y)*f->YStride+32*_b),198*_b));
            for(int y=16;y<115;y++)
            {
                Fill(new Span<byte>((void*)(f->U+(nint)y*f->UStride+16*_b),99*_b),128);
                Fill(new Span<byte>((void*)(f->V+(nint)y*f->VStride+16*_b),99*_b),128);
            }
        }
    }
}
