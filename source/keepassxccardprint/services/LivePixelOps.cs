using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace KeePassXCCardPrint.Services;

// Exact integer transforms; no reduction of resolution or color precision.
internal static class LivePixelOps
{
    internal static unsafe void ExpandBgr(ReadOnlySpan<byte> source,Span<byte> destination,int bits,bool vector=true)
    {
        if(bits is not (24 or 32)||destination.Length%4!=0||source.Length!=destination.Length/4*(bits/8))throw new ArgumentException("BGR row size");
        int width=destination.Length/4,x=0;
        fixed(byte* src=source,dst=destination)
        {
            var alpha=Vector128.Create(0xff000000u).AsByte();
            if(vector&&bits==24&&Ssse3.IsSupported)
            {
                var shuffle=Vector128.Create((byte)0,1,2,128,3,4,5,128,6,7,8,128,9,10,11,128);
                // 16-byte load for 12 useful bytes. Leave a scalar tail to avoid reading past the row.
                for(;x<=width-6;x+=4)
                    Sse2.Store(dst+x*4,Sse2.Or(Ssse3.Shuffle(Sse2.LoadVector128(src+x*3),shuffle),alpha));
            }
            else if(vector&&bits==32&&Sse2.IsSupported)
                for(;x<=width-4;x+=4)Sse2.Store(dst+x*4,Sse2.Or(Sse2.LoadVector128(src+x*4),alpha));
            for(;x<width;x++)
            {
                int i=x*(bits/8),j=x*4;dst[j]=src[i];dst[j+1]=src[i+1];dst[j+2]=src[i+2];dst[j+3]=255;
            }
        }
    }
    internal static unsafe void BgraLuma(ReadOnlySpan<byte> source,Span<byte> destination,bool vector=true)
    {
        if(source.Length!=checked(destination.Length*4))throw new ArgumentException("BGRA row size");
        int width=destination.Length,x=0;
        fixed(byte* src=source,dst=destination)
        {
            if(vector&&Sse41.IsSupported)
            {
                var mask=Vector128.Create(255u);var b=Vector128.Create(29);var g=Vector128.Create(150);var r=Vector128.Create(77);
                for(;x<=width-4;x+=4)
                {
                    var pixels=Sse2.LoadVector128(src+x*4).AsUInt32();
                    var blue=Sse2.And(pixels,mask).AsInt32();
                    var green=Sse2.And(Sse2.ShiftRightLogical(pixels,8),mask).AsInt32();
                    var red=Sse2.And(Sse2.ShiftRightLogical(pixels,16),mask).AsInt32();
                    var sum=Sse2.Add(Sse2.Add(Sse41.MultiplyLow(blue,b),Sse41.MultiplyLow(green,g)),Sse41.MultiplyLow(red,r));
                    var gray=Sse2.ShiftRightLogical(sum.AsUInt32(),8);
                    dst[x]=(byte)gray.GetElement(0);dst[x+1]=(byte)gray.GetElement(1);dst[x+2]=(byte)gray.GetElement(2);dst[x+3]=(byte)gray.GetElement(3);
                }
            }
            for(;x<width;x++)dst[x]=(byte)((src[x*4+2]*77+src[x*4+1]*150+src[x*4]*29)>>8);
        }
    }
    internal static void Verify()
    {
        var random=new Random(192);
        foreach(int width in new[]{1,3,4,5,6,7,15,16,17,257,3840})foreach(int bits in new[]{24,32})
        {
            var input=new byte[width*(bits/8)];random.NextBytes(input);
            var scalar=new byte[width*4];var simd=new byte[width*4];
            ExpandBgr(input,scalar,bits,false);ExpandBgr(input,simd,bits);
            if(!scalar.AsSpan().SequenceEqual(simd))throw new InvalidDataException("BGR SIMD mismatch");
            var a=new byte[width];var b=new byte[width];BgraLuma(scalar,a,false);BgraLuma(simd,b);
            if(!a.AsSpan().SequenceEqual(b))throw new InvalidDataException("Luma SIMD mismatch");
        }
    }
}
