namespace KeePassXCCardPrint.Services;

// Read only validated Annex-B NAL headers; no arbitrary payload is retained.
internal static class VideoAccessUnitInfo
{
    internal static int TemporalMask(string codec,byte[] data)
    {
        if(!codec.Equals("H265",StringComparison.OrdinalIgnoreCase))return 0;
        int mask=0;
        try
        {
            foreach(var nal in AnnexBUnits.Split(data))
            {
                var s=nal.Span;if(s.Length<2||(s[0]&128)!=0||(s[1]&7)==0||((s[0]&1)<<5|(s[1]>>3))!=0)return 0;
                int type=(s[0]>>1)&63;
                if(type<=31)mask|=1<<((s[1]&7)-1);
            }
        }
        catch(NetworkCameraException){return 0;}
        return mask;
    }
    internal static void Verify()
    {
        if(TemporalMask("H265",[0,0,0,1,2,1,128])!=1||TemporalMask("H265",[0,0,0,1,2,3,128])!=4||TemporalMask("H264",[0,0,0,1,2,3,128])!=0||TemporalMask("H265",[0,0,0,1,2,0,128])!=0)
            throw new InvalidDataException("Temporal NAL header classification");
    }
}
