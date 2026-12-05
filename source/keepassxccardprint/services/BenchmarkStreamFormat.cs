namespace KeePassXCCardPrint.Services;

// Read only the geometry/bit depth needed to select exact-size measurements.
// Unknown or malformed parameter sets leave the ordinary compatibility plan intact.
internal static class BenchmarkStreamFormat
{
    internal static (int Width,int Height,int Bits) Inspect(byte[] unit,bool hevc)
    {
        try
        {
            foreach(var nal in AnnexBUnits.Split(unit))
            {
                if(SharpNetworkCameraSource.NalType(nal,hevc)!=(hevc?33:7))continue;
                return Parse(nal.Span,hevc);
            }
        }
        catch(Exception ex) when(ex is InvalidDataException or OverflowException or NetworkCameraException){}
        return default;
    }
    private sealed class Bits
    {
        private readonly byte[] _data;
        private int _at;
        internal Bits(ReadOnlySpan<byte> nal,int header)
        {
            if(nal.Length<=header||nal.Length>65536)throw new InvalidDataException("SPS size");
            var data=new List<byte>();int zeros=0;
            foreach(byte b in nal[header..])
            {
                if(zeros>=2&&b==3){zeros=0;continue;}
                data.Add(b);zeros=b==0?zeros+1:0;
            }
            _data=data.ToArray();
        }
        internal int Read(int n)
        {
            if(n is <0 or >31||_at+n>_data.Length*8)throw new InvalidDataException("SPS bits");
            int v=0;for(int i=0;i<n;i++){v=(v<<1)|((_data[_at>>3]>>(7-(_at&7)))&1);_at++;}return v;
        }
        internal void Skip(int n){while(n>0){int k=Math.Min(31,n);Read(k);n-=k;}}
        internal int Ue()
        {
            int zeros=0;while(Read(1)==0)if(++zeros>24)throw new InvalidDataException("SPS value");
            return ((1<<zeros)-1)+Read(zeros);
        }
        internal int Se(){int n=Ue();return (n&1)==0?-n/2:(n+1)/2;}
    }
    private static (int Width,int Height,int Depth) Parse(ReadOnlySpan<byte> nal,bool hevc)
    {
        var b=new Bits(nal,hevc?2:1);int w,h,chroma=1,depth=8,interlace=1;
        int left=0,right=0,top=0,bottom=0;
        if(hevc)
        {
            b.Skip(4);int sub=b.Read(3);if(sub>6)throw new InvalidDataException("SPS sublayers");b.Skip(1);b.Skip(96);
            var profile=new bool[sub];var level=new bool[sub];for(int i=0;i<sub;i++){profile[i]=b.Read(1)!=0;level[i]=b.Read(1)!=0;}
            if(sub>0)b.Skip(2*(8-sub));for(int i=0;i<sub;i++){if(profile[i])b.Skip(88);if(level[i])b.Skip(8);}
            b.Ue();chroma=b.Ue();if(chroma>3)throw new InvalidDataException("SPS chroma");if(chroma==3&&b.Read(1)!=0)chroma=0;
            w=b.Ue();h=b.Ue();if(b.Read(1)!=0){left=b.Ue();right=b.Ue();top=b.Ue();bottom=b.Ue();}depth=8+b.Ue();if(b.Ue()+8!=depth)return default;
        }
        else
        {
            int profile=b.Read(8);b.Skip(16);b.Ue();
            if(profile is 100 or 110 or 122 or 244 or 44 or 83 or 86 or 118 or 128 or 138 or 139 or 134 or 135 or 144)
            {
                chroma=b.Ue();if(chroma>3)throw new InvalidDataException("SPS chroma");bool separate=chroma==3&&b.Read(1)!=0;
                depth=8+b.Ue();if(b.Ue()+8!=depth)return default;b.Skip(1);
                if(b.Read(1)!=0)for(int i=0;i<(chroma==3?12:8);i++)if(b.Read(1)!=0)
                {int last=8,next=8;for(int j=0;j<(i<6?16:64);j++){if(next!=0)next=(last+b.Se()+256)%256;last=next==0?last:next;}}
                if(separate)chroma=0;
            }
            b.Ue();int poc=b.Ue();if(poc==0)b.Ue();else if(poc==1){b.Skip(1);b.Se();b.Se();int cycle=b.Ue();if(cycle>256)throw new InvalidDataException("SPS POC");for(int i=0;i<cycle;i++)b.Se();}else if(poc!=2)return default;
            b.Ue();b.Skip(1);w=checked((b.Ue()+1)*16);h=checked((b.Ue()+1)*16);
            if(b.Read(1)==0){b.Skip(1);interlace=2;h=checked(h*2);}b.Skip(1);
            if(b.Read(1)!=0){left=b.Ue();right=b.Ue();top=b.Ue();bottom=b.Ue();}
        }
        // Only ordinary progressive 4:2:0 profiles are equivalent to our fixtures.
        if(chroma!=1||interlace!=1||depth is not (8 or 10)||!hevc&&depth!=8)return default;
        w=checked(w-2*(left+right));h=checked(h-2*(top+bottom));
        return w>0&&h>0&&(long)w*h<=32_000_000?(w,h,depth):default;
    }
    internal static void Verify()
    {
        if(Parse(Convert.FromHexString("6764001FACB602802DD80880000003008000001E078C1970"),false)!=(1280,720,8)||
           Parse(Convert.FromHexString("42010102200000030090000003000003005DA00280802D136592A4932BC05A020000030002000003003C10"),true)!=(1280,720,10))throw new InvalidDataException("Benchmark SPS geometry");
    }
}
