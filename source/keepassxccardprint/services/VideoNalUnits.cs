using System.Security.Cryptography;

namespace KeePassXCCardPrint.Services;

// Codec access-unit helpers, independent of network transport.
internal static class VideoNalUnits
{
    internal static ReadOnlyMemory<byte> StripStartCode(ReadOnlyMemory<byte> segment)
    {
        var span=segment.Span;int at=0;
        while(at<span.Length&&span[at]==0)at++;
        return at>=2&&at<span.Length&&span[at]==1?segment[(at+1)..]:segment;
    }
    internal static int NalType(ReadOnlyMemory<byte> segment,bool hevc)
    {
        var n=StripStartCode(segment).Span;
        if(n.Length<(hevc?2:1)||(n[0]&128)!=0||hevc&&(n[1]&7)==0)return -1;
        return hevc?(n[0]>>1)&63:n[0]&31;
    }
    internal static bool Parameter(int type,bool hevc)=>hevc?type is >=32 and <=34:type is 7 or 8;
    internal static bool RandomAccess(int type,bool hevc)=>hevc?type is >=16 and <=21:type==5;
    internal static void UpdateHeaders(string codec,ReadOnlyMemory<byte>[] segments,ref byte[][] headers)
    {
        bool hevc=codec.Equals("H265",StringComparison.OrdinalIgnoreCase);
        var incoming=segments.Where(n=>Parameter(NalType(n,hevc),hevc)&&n.Length<=65540).Select(StripStartCode).ToArray();
        if(incoming.Length==0)return;
        var types=incoming.Select(n=>NalType(n,hevc)).ToHashSet();
        var keep=new List<byte[]>();
        foreach(var h in headers){if(types.Contains(NalType(h,hevc)))CryptographicOperations.ZeroMemory(h);else keep.Add(h);}
        foreach(var n in incoming.Take(32))if(!keep.Any(h=>h.AsSpan().SequenceEqual(n.Span)))keep.Add(n.ToArray());
        headers=keep.ToArray();
    }
    internal static byte[] Assemble(string codec,ReadOnlyMemory<byte>[] segments,byte[][] headers)
    {
        bool hevc=codec.Equals("H265",StringComparison.OrdinalIgnoreCase);
        var units=segments.Where(n=>!n.IsEmpty).Select(StripStartCode).ToArray();
        if(units.Any(n=>NalType(n,hevc)<0))throw new NetworkCameraException(NetworkCameraState.VideoDecodeFailed,"Invalid NAL header");
        bool key=units.Any(n=>RandomAccess(NalType(n,hevc),hevc));
        var present=units.Select(n=>NalType(n,hevc)).ToHashSet();
        ReadOnlyMemory<byte>[] prefix=key?headers.Select(h=>StripStartCode(h)).Where(h=>Parameter(NalType(h,hevc),hevc)&&!present.Contains(NalType(h,hevc))).ToArray():[];
        long size=units.Sum(n=>(long)n.Length+4)+prefix.Sum(n=>(long)n.Length+4);
        if(size<=0||size>NetworkCameraSource.MaxFrameBytes)throw new NetworkCameraException(NetworkCameraState.Unsupported);
        var data=new byte[(int)size];int at=0;
        void Add(ReadOnlySpan<byte> n){data[at+3]=1;at+=4;n.CopyTo(data.AsSpan(at));at+=n.Length;}
        int first=0;if(key&&units.Length>0&&NalType(units[0],hevc)==(hevc?35:9)){Add(units[0].Span);first=1;}
        if(key)foreach(var h in prefix.Concat(units.Where(n=>Parameter(NalType(n,hevc),hevc))).OrderBy(n=>NalType(n,hevc)))Add(h.Span);
        for(int i=first;i<units.Length;i++)if(!key||!Parameter(NalType(units[i],hevc),hevc))Add(units[i].Span);
        return data;
    }
}
