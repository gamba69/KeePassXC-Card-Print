using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using SkiaSharp;

namespace KeePassXCCardPrint.Services;

// The allocation belongs to Skia, not the decoder/runtime. Padded rows and a
// 64-byte tail allow native SIMD stores without a second RGB copy. The release
// delegate is idempotent even if InstallPixels fails after taking ownership.
internal sealed unsafe class VideoBitmapBuffer
{
    private nint _address;
    private readonly int _size;
    private int _cleared;
    private static readonly object PoolGate=new();
    private static readonly List<(nint Address,int Size)> Pool=new();
    private static long _poolBytes;
    private const long PoolLimit=64L*1024*1024;
    private const int PoolCount=2;
    private static readonly ConditionalWeakTable<SKBitmap,VideoBitmapBuffer> Owned=new();
    private static nint Rent(int size)
    {
        lock(PoolGate)
        {
            for(int i=0;i<Pool.Count;i++)if(Pool[i].Size==size)
            {var block=Pool[i];Pool.RemoveAt(i);_poolBytes-=block.Size;return block.Address;}
        }
        nint p=(nint)NativeMemory.AlignedAlloc((nuint)size,64);
        if(p==0)throw new OutOfMemoryException();
        NativeMemory.Clear((void*)p,(nuint)size);return p;
    }
    private static void Return(nint p,int size)
    {
        lock(PoolGate)
        {
            if(size<=PoolLimit)
            {
                // Retain recently used sizes, rather than pinning the first
                // preview resolution for the lifetime of the application.
                while(Pool.Count>0&&(Pool.Count>=PoolCount||_poolBytes+size>PoolLimit))
                {var old=Pool[0];Pool.RemoveAt(0);_poolBytes-=old.Size;NativeMemory.AlignedFree((void*)old.Address);}
                Pool.Add((p,size));_poolBytes+=size;return;
            }
        }
        NativeMemory.AlignedFree((void*)p);
    }
    private VideoBitmapBuffer(int size)
    {
        _size=size;_address=Rent(size);
    }
    private void Release()
    {
        nint p=Interlocked.Exchange(ref _address,0);if(p==0)return;
        if(Interlocked.Exchange(ref _cleared,1)==0)CryptographicOperations.ZeroMemory(new Span<byte>((void*)p,_size));
        Return(p,_size);
    }
    // Called only by the last managed pixel lease while Skia still owns the
    // allocation. Preserve immediate wiping, even if Skia releases it later.
    internal static bool TryClear(SKBitmap bitmap)
    {
        if(!Owned.TryGetValue(bitmap,out var buffer))return false;
        Owned.Remove(bitmap);
        nint p=buffer._address;
        if(p!=0&&Interlocked.Exchange(ref buffer._cleared,1)==0)
            CryptographicOperations.ZeroMemory(new Span<byte>((void*)p,buffer._size));
        return true;
    }
    internal static SKBitmap Create(int width,int height)
    {
        if(width<=0||height<=0||(long)width*height>32_000_000)throw new ArgumentOutOfRangeException(nameof(width));
        int stride=checked((width*4+63)&~63),size=checked(stride*height+64);
        var buffer=new VideoBitmapBuffer(size);SKBitmap? bitmap=null;
        try
        {
            bitmap=new SKBitmap();
            if(!bitmap.InstallPixels(new SKImageInfo(width,height,SKColorType.Bgra8888,SKAlphaType.Opaque),buffer._address,stride,(_,_)=>buffer.Release()))
                throw new InvalidOperationException("Video bitmap allocation");
            Owned.Add(bitmap,buffer);
            return bitmap;
        }
        catch{bitmap?.Dispose();buffer.Release();throw;}
    }
    internal static void Verify()
    {
        VideoPreviewTarget.Verify();DeferredVideoPicture.Verify();
        VideoPresentationClock.Verify();ScannerLiveSearch.Verify();
        var bitmap=Create(3,2);
        try
        {
            if(bitmap.RowBytes!=64||((nuint)bitmap.GetPixels()&63)!=0)throw new InvalidDataException("Video pixel alignment");
            byte* y=stackalloc byte[8]{16,126,235,0,0,16,255,0};
            ScannerVideoLuma.Attach(bitmap,(nint)y,4,false);
            var gray=new byte[6];
            if(!ScannerVideoLuma.TryCopy(bitmap,gray)||!gray.AsSpan().SequenceEqual(new byte[]{0,128,255,0,0,255}))throw new InvalidDataException("Video luma range / stride");
            ScannerVideoLuma.Clear(bitmap);
            ScannerVideoLuma.Attach(bitmap,(nint)y,4,true);
            if(!ScannerVideoLuma.TryCopy(bitmap,gray)||!gray.AsSpan().SequenceEqual(new byte[]{16,126,235,0,16,255}))throw new InvalidDataException("Video full-range luma");
            var borrowed=ScannerVideoLuma.Borrow(bitmap);
            if(borrowed is null||!ReferenceEquals(borrowed,ScannerVideoLuma.Borrow(bitmap))||!borrowed.AsSpan().SequenceEqual(gray))throw new InvalidDataException("Video immutable luma cache");
            ScannerVideoLuma.Clear(bitmap);
            ushort* ten=stackalloc ushort[8]{64,502,940,0,0,64,1023,0};
            ScannerVideoLuma.Attach(bitmap,(nint)ten,8,false,10);
            if(!ScannerVideoLuma.TryCopy(bitmap,gray)||!gray.AsSpan().SequenceEqual(new byte[]{0,128,255,0,0,255}))throw new InvalidDataException("Main10 limited range");
            if(!ScannerVideoLuma.TryGet(bitmap,out var view)||view.GrayAt(1,0)!=128||view.GrayAt(2,1)!=255)throw new InvalidDataException("Main10 direct quality sampling");
            ScannerVideoLuma.Clear(bitmap);
            ScannerVideoLuma.Attach(bitmap,(nint)(ten+4),-8,true,10);
            if(!ScannerVideoLuma.TryCopy(bitmap,gray)||!gray.AsSpan().SequenceEqual(new byte[]{0,16,255,16,125,234}))throw new InvalidDataException("Main10 full range and negative stride");
            var thumb=new byte[ScannerQualityMeter.SampleWidth*ScannerQualityMeter.SampleHeight];
            var quality=ScannerQualityMeter.Measure(bitmap,thumb,ReadOnlySpan<byte>.Empty);
            if(quality.Width!=3||quality.Height!=2||thumb[^1]!=234)throw new InvalidDataException("Original Y quality geometry");
            var carrier=ScannerVideoLuma.CreateCarrier(3,2,(nint)y,4,false,8);
            try
            {
                if(carrier.Width!=3||carrier.Height!=2||!ScannerVideoLuma.TryCopy(carrier,gray)||!gray.AsSpan().SequenceEqual(new byte[]{0,128,255,0,0,255}))throw new InvalidDataException("Luma carrier 8-bit");
            }
            finally{ScannerPixels.ClearAndDispose(carrier);}
            var carrier10=ScannerVideoLuma.CreateCarrier(3,2,(nint)(ten+4),-8,true,10);
            try
            {
                if(!ScannerVideoLuma.TryCopy(carrier10,gray)||!gray.AsSpan().SequenceEqual(new byte[]{0,16,255,16,125,234}))throw new InvalidDataException("Luma carrier Main10");
            }
            finally{ScannerPixels.ClearAndDispose(carrier10);}
            ushort* p010=stackalloc ushort[8];
            for(int i=0;i<8;i++)p010[i]=(ushort)(ten[i]<<6);
            ScannerVideoLuma.Clear(bitmap);
            ScannerVideoLuma.Attach(bitmap,(nint)p010,8,false,10,6);
            if(!ScannerVideoLuma.TryCopy(bitmap,gray)||!gray.AsSpan().SequenceEqual(new byte[]{0,128,255,0,0,255})||
                !ScannerVideoLuma.TryGet(bitmap,out var p010View)||p010View.GrayAt(1,0)!=128)throw new InvalidDataException("P010 limited range");
            var highCarrier=ScannerVideoLuma.CreateCarrier(3,2,(nint)(p010+4),-8,true,10,6);
            try
            {
                if(!ScannerVideoLuma.TryCopy(highCarrier,gray)||!gray.AsSpan().SequenceEqual(new byte[]{0,16,255,16,125,234}))throw new InvalidDataException("P010 full range and negative stride");
            }
            finally{ScannerPixels.ClearAndDispose(highCarrier);}
        }
        finally{ScannerPixels.ClearAndDispose(bitmap);}
        // Cached blocks must contain no previous pixels, including the padding.
        var first=Create(7,3);nint address=first.GetPixels();
        new Span<byte>((void*)address,first.RowBytes*first.Height).Fill(0xA5);
        ScannerPixels.ClearAndDispose(first);
        var next=Create(7,3);
        try
        {
            foreach(byte value in new ReadOnlySpan<byte>((void*)next.GetPixels(),next.RowBytes*next.Height+64))
                if(value!=0)throw new InvalidDataException("Video buffer wipe");
        }
        finally{ScannerPixels.ClearAndDispose(next);}
    }
}

// All access is covered by the existing ScannerPixels lease (or the sole
// owner of a standalone bitmap). No native pointer survives conversion. Raw Y
// is immutable; the exact-size normalized QR array is built only on demand.
internal static unsafe class ScannerVideoLuma
{
    private const long CacheLimit=32L*1024*1024;
    private static readonly object CacheGate=new();
    private static readonly List<byte[]> Cache=[];
    private static long _cacheBytes;
    private static readonly byte[] Limited=Enumerable.Range(0,256).Select(x=>(byte)Math.Clamp(((x-16)*255+109)/219,0,255)).ToArray();
    private static readonly byte[] Limited10=Enumerable.Range(0,1024).Select(x=>(byte)Math.Clamp(((x-64)*255+438)/876,0,255)).ToArray();
    private static readonly byte[] Full10=Enumerable.Range(0,1024).Select(x=>(byte)((x*255+511)/1023)).ToArray();
    private static byte[] Rent(int size)
    {
        lock(CacheGate)
        {
            for(int i=0;i<Cache.Count;i++)if(Cache[i].Length==size)
            {var data=Cache[i];Cache.RemoveAt(i);_cacheBytes-=size;return data;}
        }
        return GC.AllocateUninitializedArray<byte>(size);
    }
    private static void Return(byte[] data,bool alreadyCleared=false)
    {
        if(!alreadyCleared)CryptographicOperations.ZeroMemory(data);
        lock(CacheGate)
        {
            if(data.Length<=CacheLimit)
            {
                // All retained arrays are already wiped. Reclaim older sizes
                // when the camera resolution or analysis format changes.
                while(Cache.Count>0&&(Cache.Count>=4||_cacheBytes+data.Length>CacheLimit))
                {var old=Cache[0];Cache.RemoveAt(0);_cacheBytes-=old.Length;}
                Cache.Add(data);_cacheBytes+=data.Length;
            }
        }
    }
    internal readonly struct View(byte[] data,int width,int bits,bool full,int shift)
    {
        internal int GrayAt(int x,int y)=>GrayAt(y*width+x);
        internal byte GrayAt(int index)
        {
            if(bits==8)return full?data[index]:Limited[data[index]];
            int i=index*2;
            int value=Math.Min(1023,(data[i]|(data[i+1]<<8))>>shift);
            return full?Full10[value]:Limited10[value];
        }
    }
    private sealed class Entry(byte[] bytes,int width,int height,int bits,bool full,bool bitmapOwns=false,int shift=0):IDisposable
    {
        private readonly object _gate=new();
        internal bool BitmapOwns=>bitmapOwns;
        private byte[]? _raw=bytes,_normalized;
        private bool _rawCleared;
        // Called only on the final pixel lease. Keep immediate wiping even if
        // Skia defers its release callback; do not wipe the same plane twice.
        internal bool WipeOwnedPixels()
        {
            lock(_gate)
            {
                if(!BitmapOwns||_raw is not { } raw)return false;
                if(!_rawCleared){CryptographicOperations.ZeroMemory(raw);_rawCleared=true;}
                return true;
            }
        }
        internal View? Read()
        {
            lock(_gate)return _raw is { } raw?new View(raw,width,bits,full,shift):null;
        }
        internal byte[]? Normalize()
        {
            lock(_gate)
            {
                if(_raw is not { } raw)return null;
                if(bits==8&&full)return raw;
                if(_normalized is not null)return _normalized;
                var data=Rent(checked(width*height));
                try
                {
                    // Select packing and range once, outside the megapixel loop.
                    if(bits==8)
                    {
                        for(int i=0;i<data.Length;i++)data[i]=Limited[raw[i]];
                    }
                    else
                    {
                        var lut=full?Full10:Limited10;
                        for(int i=0,j=0;i<data.Length;i++,j+=2)
                            data[i]=lut[Math.Min(1023,(raw[j]|(raw[j+1]<<8))>>shift)];
                    }
                    _normalized=data;return data;
                }
                catch{Return(data);throw;}
            }
        }
        public void Dispose()
        {
            lock(_gate)
            {
                if(_raw is { } raw){_raw=null;Return(raw,_rawCleared);}
                if(_normalized is { } normalized){_normalized=null;Return(normalized);}
            }
            GC.SuppressFinalize(this);
        }
        ~Entry(){Dispose();}
    }
    private static readonly ConditionalWeakTable<SKBitmap,Entry> Planes=new();
    // Full geometry carrier, without allocating a 4-byte-per-pixel bitmap.
    // The Skia release delegate owns the pinned array. Removing the table
    // entry alone must never recycle the buffer while Skia still references it.
    internal static SKBitmap CreateCarrier(int w,int h,nint source,int stride,bool full,int bits,int shift=0)
    {
        if(w<=0||h<=0||(long)w*h>32_000_000||source==0||!ValidPacking(bits,shift)||Math.Abs((long)stride)<(long)w*(bits==8?1:2))throw new ArgumentException("Invalid video luma plane");
        var bytes=Rent(checked(w*h));
        var entry=new Entry(bytes,w,h,8,full||bits==10,true);
        GCHandle pin=default;int released=0;SKBitmap? bitmap=null;
        void Release()
        {
            if(Interlocked.Exchange(ref released,1)!=0)return;
            if(pin.IsAllocated)pin.Free();entry.Dispose();
        }
        try
        {
            for(int y=0;y<h;y++)
            {
                byte* row=(byte*)source+(long)y*stride;
                var dest=bytes.AsSpan(y*w,w);
                if(bits==8)new ReadOnlySpan<byte>(row,w).CopyTo(dest);
                else
                {
                    var lut=full?Full10:Limited10;
                    for(int x=0;x<w;x++)dest[x]=lut[Math.Min(1023,(row[x*2]|(row[x*2+1]<<8))>>shift)];
                }
            }
            pin=GCHandle.Alloc(bytes,GCHandleType.Pinned);bitmap=new SKBitmap();
            if(!bitmap.InstallPixels(new SKImageInfo(w,h,SKColorType.Gray8,SKAlphaType.Opaque),pin.AddrOfPinnedObject(),w,(_,_)=>Release()))throw new InvalidOperationException("Video luma carrier allocation");
            Planes.Add(bitmap,entry);return bitmap;
        }
        catch{bitmap?.Dispose();Release();throw;}
    }
    private static bool ValidPacking(int bits,int shift)=>bits==8&&shift==0||bits==10&&shift is 0 or 6;
    internal static void Attach(SKBitmap bitmap,nint source,int stride,bool full,int bits=8,int shift=0)
    {
        int w=bitmap.Width,h=bitmap.Height;
        if(!ValidPacking(bits,shift)||source==0||w<=0||h<=0||(long)w*h>32_000_000)return;
        int row=checked(w*(bits==8?1:2));
        if(Math.Abs((long)stride)<row)return;
        var bytes=Rent(checked(row*h));var entry=new Entry(bytes,w,h,bits,full,shift:shift);
        try
        {
            for(int y=0;y<h;y++)new ReadOnlySpan<byte>((byte*)source+(long)y*stride,row).CopyTo(bytes.AsSpan(y*row,row));
            Planes.Add(bitmap,entry);
        }
        catch{entry.Dispose();throw;}
    }
    internal static bool TryGet(SKBitmap bitmap,out View view)
    {
        if(Planes.TryGetValue(bitmap,out var entry)&&entry.Read() is { } source){view=source;return true;}
        view=default;return false;
    }
    // Read-only borrowed array: scanner transformations allocate their own
    // destination arrays, and the caller owns a pixel lease until scan completion.
    internal static byte[]? Borrow(SKBitmap bitmap)=>Planes.TryGetValue(bitmap,out var entry)?entry.Normalize():null;
    internal static bool TryCopy(SKBitmap bitmap,byte[] target)
    {
        if(Borrow(bitmap) is not { } source||target.Length!=source.Length)return false;
        source.AsSpan().CopyTo(target);return true;
    }
    internal static void Clear(SKBitmap bitmap)
    {
        if(Planes.TryGetValue(bitmap,out var entry)&&Planes.Remove(bitmap)&&!entry.BitmapOwns)entry.Dispose();
    }
    internal static bool ClearForDisposal(SKBitmap bitmap)
    {
        if(!Planes.TryGetValue(bitmap,out var entry)||!Planes.Remove(bitmap))return false;
        if(entry.BitmapOwns)return entry.WipeOwnedPixels();
        entry.Dispose();return false;
    }
}
