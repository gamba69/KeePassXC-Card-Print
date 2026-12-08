using System.Diagnostics;
using SkiaSharp;

namespace KeePassXCCardPrint.Services;

internal sealed unsafe partial class AvCodecVideoDecoder
{
    internal (int Width,int Height,int Bits) DirectShape {get;private set;}
    private nint _directDownload;
    private bool _directReuseDisabled;
    private delegate* unmanaged[Cdecl]<nint,nint,int> _directRefFrame;
    private int _directPixelFormat=int.MinValue;
    // Caller owns AVPacket and AVCodecParameters. Keep at most one native output
    // frame on the owner thread; only the most recent picture is materialized.
    internal SKBitmap? DecodeNativePacket(string codec,nint packet,nint parameters,bool emit,CancellationToken ct)
    {
        if(!_directPackets||packet==0||parameters==0)throw Init("native packet mode");
        ct.ThrowIfCancellationRequested();LastPictures=0;OutputTime=null;OutputBytes=0;
        OutputMetricToken=_metricSession?.MetricToken(_metricRevision);
        long start=Stopwatch.GetTimestamp();
        CameraNativeActivity.Current.Value?.SetDecoder("open codec from AVCodecParameters");
        Open(codec,false,parameters);ct.ThrowIfCancellationRequested();
        SKBitmap? result=null;
        try
        {
            CameraNativeActivity.Current.Value?.SetDecoder("avcodec_send_packet");
            int rc=_send(_context,packet);
            if(rc==-11)
            {
                DrainNative(emit,ct);ct.ThrowIfCancellationRequested();
                CameraNativeActivity.Current.Value?.SetDecoder("avcodec_send_packet retry");rc=_send(_context,packet);
            }
            if(rc<0)throw NativeError(NetworkCameraState.VideoDecodeFailed,"send packet",rc);
            DrainNative(emit,ct);ct.ThrowIfCancellationRequested();
            // Decode timing must not double-count GPU transfer and color conversion.
            LastNativeMs=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            _metricSession?.RecordDecode(OutputMetricToken,LastNativeMs);
            if(!emit||LastPictures==0)return null;
            nint cpu=_selected;
            var selected=(FramePrefix*)_selected;
            if(_hardware is not null)
            {
                // One reusable software destination on the codec owner only.
                // A short-lived software ref carries fresh properties; retaining
                // the backing allocation never retains the selected GPU surface.
                if(_directDownload==0)
                {
                    _directDownload=_allocFrame();if(_directDownload==0)throw Fail("readback allocation");
                    _directRefFrame=(delegate* unmanaged[Cdecl]<nint,nint,int>)Export(_util,"av_frame_ref");
                }
                var download=(FramePrefix*)_directDownload;
                if(download->Data0!=0&&(download->Width!=selected->Width||download->Height!=selected->Height))_unrefFrame(_directDownload);
                bool reused=download->Data0!=0;
                long read=Stopwatch.GetTimestamp();
                CameraNativeActivity.Current.Value?.SetDecoder("av_hwframe_transfer_data");
                try{_hardware.TransferPixels(_directDownload,_selected);}
                catch(NetworkCameraException) when(reused)
                {
                    // Not all hardware backends accept a caller-provided software
                    // allocation. Disable reuse locally and retry an empty frame.
                    _directReuseDisabled=true;_unrefFrame(_directDownload);
                    _hardware.TransferPixels(_directDownload,_selected);
                }
                if(download->Width!=selected->Width||download->Height!=selected->Height||download->HardwareFrames!=0||download->Data0==0)throw Fail("readback geometry");
                int reference=_directRefFrame(_frame,_directDownload);
                if(reference<0)throw Fail("readback reference",reference);
                _hardware.CopyProperties(_frame,_selected);cpu=_frame;
                _metricSession?.RecordReadback(OutputMetricToken,Stopwatch.GetElapsedTime(read).TotalMilliseconds);
            }
            ct.ThrowIfCancellationRequested();
            var pixels=(FramePrefix*)cpu;
            int bits=DirectBits(pixels);
            DirectShape=(pixels->Width,pixels->Height,bits);
            CameraNativeActivity.Current.Value?.SetDecoder("sws_scale_frame");
            long color=Stopwatch.GetTimestamp();result=CreateDirectPicture(cpu);
            Volatile.Write(ref _lastColorMs,Stopwatch.GetElapsedTime(color).TotalMilliseconds);
            if(_hardware is not null&&_directPixelFormat!=pixels->Format)
            {
                _directPixelFormat=pixels->Format;
                Format=$"libavcodec {_hardwareInterface!.Label} adapter {_adapter} {_openedCodec} / {_hardware.PixelName(pixels->Format)}";
            }
            ct.ThrowIfCancellationRequested();var output=result;result=null;return output;
        }
        finally
        {
            try{if(result is not null)ScannerPixels.ClearAndDispose(result);}
            finally
            {
                // Release the software view before reusing its backing pixels.
                _unrefFrame(_frame);
                if(_directReuseDisabled&&_directDownload!=0)_unrefFrame(_directDownload);
                _unrefFrame(_selected);
            }
        }
    }
    private void DrainNative(bool emit,CancellationToken ct)
    {
        for(int i=0;i<64;i++)
        {
            ct.ThrowIfCancellationRequested();CameraNativeActivity.Current.Value?.SetDecoder("avcodec_receive_frame");
            int rc=_receive(_context,_frame);if(rc==-11||rc==-541478725)return;
            if(rc<0)throw NativeError(NetworkCameraState.VideoDecodeFailed,"receive frame",rc);
            try
            {
                var frame=(FramePrefix*)_frame;
                if(frame->Width<=0||frame->Height<=0||(long)frame->Width*frame->Height>32_000_000||frame->Format<0)throw Fail("dimensions");
                _hardware?.RequireSurface(frame->Format);
                if(!HasDecodedSurface(frame,SurfaceInData3))throw Fail("decoded surface layout");
                LastPictures++;OutputTime=FrameTime(_frame);
                if(_hardware is null)
                {
                    int bits=DirectBits(frame);
                    DirectShape=(frame->Width,frame->Height,bits);
                }
                if(emit){_unrefFrame(_selected);_moveFrame(_selected,_frame);}
            }
            finally{_unrefFrame(_frame);}
        }
        throw Fail("picture queue limit");
    }
    internal static void VerifyNativeFixture(VideoDecoderCandidate candidate,string codec,string[] units,int profile)
    {
        using var runtime=FfmpegRuntime.OpenInstalled();
        if(!candidate.Hardware&&codec=="H264")VerifyOwnedColorSnapshot(runtime);
        nint library=runtime.Codec;
        var find=(delegate* unmanaged[Cdecl]<byte*,nint>)Export(library,"avcodec_find_decoder_by_name");
        var alloc=(delegate* unmanaged[Cdecl]<nint,nint>)Export(library,"avcodec_alloc_context3");
        var free=(delegate* unmanaged[Cdecl]<nint*,void>)Export(library,"avcodec_free_context");
        var parametersAlloc=(delegate* unmanaged[Cdecl]<nint>)Export(library,"avcodec_parameters_alloc");
        var parametersFree=(delegate* unmanaged[Cdecl]<nint*,void>)Export(library,"avcodec_parameters_free");
        var parametersFrom=(delegate* unmanaged[Cdecl]<nint,nint,int>)Export(library,"avcodec_parameters_from_context");
        var packetAlloc=(delegate* unmanaged[Cdecl]<nint>)Export(library,"av_packet_alloc");
        var packetNew=(delegate* unmanaged[Cdecl]<nint,int,int>)Export(library,"av_new_packet");
        var packetFree=(delegate* unmanaged[Cdecl]<nint*,void>)Export(library,"av_packet_free");
        var packetUnref=(delegate* unmanaged[Cdecl]<nint,void>)Export(library,"av_packet_unref");
        nint codecHandle;
        byte[] name=System.Text.Encoding.ASCII.GetBytes((codec=="H264"?"h264":codec=="H265"?"hevc":"mjpeg")+"\0");
        fixed(byte* n=name)codecHandle=find(n);
        if(codecHandle==0)throw new InvalidDataException("Fixture decoder unavailable");
        nint ctx=0,parameters=0,packet=0;
        try
        {
            ctx=alloc(codecHandle);parameters=parametersAlloc();packet=packetAlloc();
            if(ctx==0||parameters==0||packet==0||parametersFrom(parameters,ctx)<0)throw new InvalidDataException("Fixture packet parameters");
            using var decoder=new AvCodecVideoDecoder(candidate.Adapter,candidate.Hardware?null:new AvCodecThreadTuning.Plan(1,2,1),candidate.Interface,directPackets:true);
            int pictures=0;bool contrast=false;
            for(int i=0;i<units.Length;i++)
            {
                byte[] data=Convert.FromBase64String(units[i]);
                if(packetNew(packet,data.Length)<0)throw new InvalidDataException("Fixture packet allocation");
                var native=(PacketPrefix*)packet;native->Pts=native->Dts=i;
                try
                {
                    data.AsSpan().CopyTo(new Span<byte>((void*)native->Data,data.Length));
                    var image=decoder.DecodeNativePacket(codec,packet,parameters,true,CancellationToken.None);
                    if(image is null)continue;
                    try
                    {
                        if(image.Width!=DecoderProbeFixtures.Width||image.Height!=DecoderProbeFixtures.Height)throw new InvalidDataException("Direct packet dimensions");
                        var a=image.GetPixel(image.Width/4,image.Height/2);var z=image.GetPixel(3*image.Width/4,image.Height/2);
                        if(a.Alpha!=255||z.Alpha!=255)throw new InvalidDataException("Direct packet alpha");
                        if(codec=="MJPEG"&&(a.Red>64||z.Red<192))throw new InvalidDataException("Direct JPEG color/range");
                        if(profile==2&&decoder.DirectShape.Bits!=10)throw new InvalidDataException("Direct Main10 depth");
                        contrast|=Math.Abs((int)a.Red-z.Red)>40;pictures++;
                    }
                    finally{ScannerPixels.ClearAndDispose(image);}
                }
                finally{packetUnref(packet);}
            }
            if(pictures<2||!contrast)throw new InvalidDataException("Insufficient direct fixture pictures");
        }
        finally{if(packet!=0)packetFree(&packet);if(parameters!=0)parametersFree(&parameters);if(ctx!=0)free(&ctx);}
    }
}
