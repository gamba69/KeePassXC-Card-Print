namespace KeePassXCCardPrint.Services;

// Receiver-side monotonic time, not camera exposure time or end-to-end latency.
internal static class LiveVideoTiming
{
    internal const int PreviewIntervalMs=33, PreviewMaxAgeMs=500, ScanIntervalMs=200, ScanMaxAgeMs=300, CompressedMaxAgeMs=750;
    internal static bool ScanFresh(long received,long now)=>now-received is >=0 and <=ScanMaxAgeMs;
    internal static bool ScanReady(int count,long started,long now,bool sparse)=>count>=3||now-started>=ScanIntervalMs||sparse;
    internal static bool PreviewFresh(long received,long now)=>now-received is >=0 and <=PreviewMaxAgeMs;
    internal static bool CompressedFresh(long received,long now)=>now-received is >=0 and <=CompressedMaxAgeMs;
    // Auto never imposes a second throttle on an already CPU-bound decoder.
    // Manual cadence is measured from the start of the last emitted decode.
    internal static bool OutputDue(NetworkCameraProfile profile,long last,long now)
        // Millisecond clocks quantize fractional frame intervals down or up.
        // Use the lower integer boundary (30 FPS: 33 ms, 25 FPS: exactly 40 ms).
        // Do not subtract a millisecond from intervals that are already integral.
        =>profile.Fps==0||last<0||now-last>0&&now-last>=1000/profile.Fps;
    internal static bool CanDiscard(string codec,byte[] accessUnit)
    {
        bool hevc=codec.Equals("H265",StringComparison.OrdinalIgnoreCase);
        if(!hevc&&!codec.Equals("H264",StringComparison.OrdinalIgnoreCase))return false;
        bool picture=false;
        IReadOnlyList<ReadOnlyMemory<byte>> nals;
        try{nals=AnnexBUnits.Split(accessUnit);}catch(NetworkCameraException){return false;}
        foreach(var nal in nals)
        {
            var bytes=nal.Span;
            if(bytes.Length<(hevc?2:1)||(bytes[0]&128)!=0)return false;
            if(hevc)
            {
                int type=(bytes[0]>>1)&63;
                // Base layer only. TRAIL_N/TSA_N/STSA_N are non-reference VCL.
                if(((bytes[0]&1)<<5|(bytes[1]>>3))!=0||(bytes[1]&7)==0)return false;
                if(type==35||type==38)continue; // AUD/filler, not parameter sets or SEI
                if(type is not (0 or 2 or 4))return false;
            }
            else
            {
                int type=bytes[0]&31;
                if(type is 9 or 12)continue;
                if(type!=1||(bytes[0]&0x60)!=0)return false;
            }
            picture=true;
        }
        return picture;
    }
}
