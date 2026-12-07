using SkiaSharp;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace KeePassXCCardPrint.Services;

// Bounded, incremental image framing. Never assumes a TCP read is a whole frame.
internal sealed class NetworkCameraReader(Stream stream) : IDisposable
{
    private readonly byte[] _buffer = new byte[32*1024];
    private int _position,_length;
    private const int Limit = NetworkCameraSource.MaxFrameBytes;
    private async ValueTask<int> Byte(CancellationToken ct)
    {
        if(_position==_length){_length=await stream.ReadAsync(_buffer,ct).ConfigureAwait(false);_position=0;if(_length==0)return -1;}
        return _buffer[_position++];
    }
    private async ValueTask<int> Required(CancellationToken ct)
    {int b=await Byte(ct).ConfigureAwait(false);return b>=0?b:throw new EndOfStreamException();}
    private static void Check(long n){if(n>Limit||n<0)throw new NetworkCameraException(NetworkCameraState.Unsupported);}
    private async Task Copy(MemoryStream output,int count,CancellationToken ct)
    {
        Check(output.Length+count);
        while(count>0)
        {
            if(_position==_length){_length=await stream.ReadAsync(_buffer,ct).ConfigureAwait(false);_position=0;if(_length==0)throw new EndOfStreamException();}
            int n=Math.Min(count,_length-_position);output.Write(_buffer,_position,n);_position+=n;count-=n;
        }
    }
    private static byte[] Take(MemoryStream s)=>s.ToArray();
    private static void Wipe(MemoryStream s){if(s.TryGetBuffer(out var b)&&b.Array is not null)CryptographicOperations.ZeroMemory(b.Array);}
    internal async Task<byte[]> ReadBody(CancellationToken ct)
    {
        using var output=new MemoryStream();
        try
        {
            while(true)
            {
                if(_position==_length){_length=await stream.ReadAsync(_buffer,ct).ConfigureAwait(false);_position=0;if(_length==0)break;}
                Check(output.Length+_length-_position);output.Write(_buffer,_position,_length-_position);_position=_length;
            }
            return Take(output);
        }
        finally{Wipe(output);}
    }
    private async Task<string> Line(CancellationToken ct)
    {
        using var output=new MemoryStream();
        while(true)
        {
            int b=await Required(ct).ConfigureAwait(false);
            if(b==10)break;if(output.Length>=8192)throw new NetworkCameraException(NetworkCameraState.Unsupported);output.WriteByte((byte)b);
        }
        return Encoding.ASCII.GetString(output.ToArray()).TrimEnd('\r');
    }
    internal async Task<byte[]> ReadMultipart(string boundary,CancellationToken ct)
    {
        // Some cameras incorrectly include the two leading dashes in the header value.
        string marker="--"+boundary;int lines=0;
        while(true)
        {
            var line=await Line(ct).ConfigureAwait(false);
            if(line==marker||boundary.StartsWith("--",StringComparison.Ordinal)&&line==boundary)break;
            if(line==marker+"--"||boundary.StartsWith("--",StringComparison.Ordinal)&&line==boundary+"--")throw new EndOfStreamException();
            if(++lines>32)throw new NetworkCameraException(NetworkCameraState.Unsupported);
        }
        int? count=null;lines=0;
        while(true)
        {
            var line=await Line(ct).ConfigureAwait(false);if(line.Length==0)break;
            if(++lines>32)throw new NetworkCameraException(NetworkCameraState.Unsupported);
            int colon=line.IndexOf(':');if(colon<1)continue;
            if(line[..colon].Equals("Content-Length",StringComparison.OrdinalIgnoreCase))
            {
                if(count.HasValue||!int.TryParse(line[(colon+1)..].Trim(),out int n)||n<4||n>Limit)throw new NetworkCameraException(NetworkCameraState.Unsupported);
                count=n;
            }
        }
        if(count is not int length)return await ReadJpeg(ct).ConfigureAwait(false);
        // Content-Length is validated above. Fill the owned packet directly,
        // instead of allocating and copying an intermediate MemoryStream.
        var packet=GC.AllocateUninitializedArray<byte>(length);
        try{await ReadExactly(packet,ct).ConfigureAwait(false);return packet;}
        catch{CryptographicOperations.ZeroMemory(packet);throw;}
    }
    // JPEG syntax, not a naive search for FF D9: APP/EXIF segments can contain embedded JPEG thumbnails.
    internal async Task<byte[]> ReadJpeg(CancellationToken ct)
    {
        using var output=new MemoryStream();
        async ValueTask<int> Next(){Check(output.Length+1);int b=await Required(ct).ConfigureAwait(false);output.WriteByte((byte)b);return b;}
        try
        {
            if(await Next()!=0xff||await Next()!=0xd8)throw new NetworkCameraException(NetworkCameraState.Unsupported);
            bool entropy=false;
            while(true)
            {
                // Bulk-copy entropy data up to the next marker prefix. Marker
                // stuffing, restart markers and multi-scan JPEG remain parsed below.
                if(entropy)
                {
                    ct.ThrowIfCancellationRequested();
                    if(_position==_length)
                    {
                        _length=await stream.ReadAsync(_buffer,ct).ConfigureAwait(false);_position=0;
                        if(_length==0)throw new EndOfStreamException();
                    }
                    int markerAt=Array.IndexOf(_buffer,(byte)0xff,_position,_length-_position);
                    int end=markerAt<0?_length:markerAt;
                    int count=end-_position;
                    Check(output.Length+count);output.Write(_buffer,_position,count);_position=end;
                    if(markerAt<0)continue;
                }
                int b=await Next();
                if(b!=0xff)throw new NetworkCameraException(NetworkCameraState.Unsupported);
                int marker;do{marker=await Next();}while(marker==0xff);
                if(entropy&&(marker==0||marker is >=0xd0 and <=0xd7))continue;
                if(marker==0xd9)return Take(output);
                if(marker==0xd8||marker==0)throw new NetworkCameraException(NetworkCameraState.Unsupported);
                if(marker==1||marker is >=0xd0 and <=0xd7){entropy=false;continue;}
                int high=await Next();int low=await Next();int size=(high<<8)|low;
                if(size<2)throw new NetworkCameraException(NetworkCameraState.Unsupported);
                await Copy(output,size-2,ct).ConfigureAwait(false);entropy=marker==0xda;
            }
        }
        finally{Wipe(output);}
    }
    // FFmpeg BMP image2pipe: uncompressed BGR24/BGRA plus dimensions per frame.
    // Unlike headerless rawvideo this also survives source resolution changes.
    private async Task ReadExactly(Memory<byte> output,CancellationToken ct)
    {
        int at=0;
        while(at<output.Length)
        {
            if(_position==_length&&output.Length-at>=_buffer.Length)
            {
                int direct=await stream.ReadAsync(output[at..],ct).ConfigureAwait(false);
                if(direct==0)throw new EndOfStreamException();at+=direct;continue;
            }
            if(_position==_length){_length=await stream.ReadAsync(_buffer,ct).ConfigureAwait(false);_position=0;if(_length==0)throw new EndOfStreamException();}
            int n=Math.Min(output.Length-at,_length-_position);_buffer.AsMemory(_position,n).CopyTo(output[at..]);_position+=n;at+=n;
        }
    }
    internal async Task<SKBitmap> ReadBgra(CancellationToken ct)
    {
        using var packet=await ReadBgrPacket(ct).ConfigureAwait(false);
        return packet.Convert();
    }
    // Read a complete, validated BMP packet without expanding BGR24 to BGRA on
    // the pipe reader. Packet storage is bounded and cleared on every exit.
    internal sealed class BgrPacket(byte[] data,int width,int height,int stride,int bits,bool bottomUp,long at,double receiveMs):IDisposable
    {
        private byte[]? _data=data;
        internal int Bytes=>checked(stride*height);
        internal long At=>at;
        internal double ReceiveMs=>receiveMs;
        internal SKBitmap Convert()
        {
            var bytes=_data??throw new ObjectDisposedException(nameof(BgrPacket));
            var bitmap=new SKBitmap(new SKImageInfo(width,height,SKColorType.Bgra8888,SKAlphaType.Opaque));
            try
            {
                if(bitmap.GetPixels()==IntPtr.Zero)throw new NetworkCameraException(NetworkCameraState.Unsupported);
                for(int y=0;y<height;y++)CopyRow(bitmap,bytes,y*stride,bits,bottomUp?height-1-y:y);
                return bitmap;
            }
            catch{ScannerPixels.ClearAndDispose(bitmap);throw;}
        }
        public void Dispose()
        {var bytes=Interlocked.Exchange(ref _data,null);if(bytes is not null)System.Buffers.ArrayPool<byte>.Shared.Return(bytes,clearArray:true);}
    }
    internal async Task<BgrPacket> ReadBgrPacket(CancellationToken ct)
    {
        long started=System.Diagnostics.Stopwatch.GetTimestamp();
        var header=new byte[54];await ReadExactly(header,ct).ConfigureAwait(false);
        int w=BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(18)),signedHeight=BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(22));
        long h=Math.Abs((long)signedHeight),pixels=(long)w*h;
        int bits=BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(28));
        long stride=((long)w*(bits/8)+3)&~3L;
        if(header[0]!='B'||header[1]!='M'||BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(10))!=54||BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(14))!=40||
            BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(26))!=1||bits is not (24 or 32)||BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(30))!=0||
            w<1||h<1||pixels>32_000_000||BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(2))!=54+stride*h)
            throw new NetworkCameraException(NetworkCameraState.Unsupported,"Invalid uncompressed BGR frame header");
        int length=checked((int)(stride*h));var bytes=System.Buffers.ArrayPool<byte>.Shared.Rent(length);
        try
        {
            await ReadExactly(bytes.AsMemory(0,length),ct).ConfigureAwait(false);
            return new BgrPacket(bytes,w,(int)h,(int)stride,bits,signedHeight>0,Environment.TickCount64,System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
        catch{System.Buffers.ArrayPool<byte>.Shared.Return(bytes,clearArray:true);throw;}
    }
    private static unsafe void CopyRow(SKBitmap bitmap,byte[] row,int offset,int bits,int y)
    {
        var dest=new Span<byte>((byte*)bitmap.GetPixels()+y*bitmap.RowBytes,checked(bitmap.Width*4));
        LivePixelOps.ExpandBgr(row.AsSpan(offset,checked(bitmap.Width*(bits/8))),dest,bits);
    }
    public void Dispose()=>CryptographicOperations.ZeroMemory(_buffer);
}
