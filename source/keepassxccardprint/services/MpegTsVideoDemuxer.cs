using System.Security.Cryptography;

namespace KeePassXCCardPrint.Services;

// Bounded ISO/IEC 13818-1 TS input for live camera streams (188-byte packets,
// first advertised program, first AVC/HEVC video PID). No audio or files.
// A discontinuity invalidates the GOP; reconnect instead of passing corrupt
// reference pictures to an arbitrary native decoder.
internal sealed class MpegTsVideoDemuxer : IDisposable
{
    private const int PacketSize=188, Limit=NetworkCameraSource.MaxFrameBytes;
    private readonly byte[] _packet=new byte[PacketSize];
    private readonly Psi _pat=new(),_pmt=new();
    private readonly MemoryStream _pes=new();
    private readonly Dictionary<int,int> _continuity=new();
    private int _used,_program=-1,_pmtPid=-1,_videoPid=-1;
    private bool _started,_pesStarted;
    private readonly VideoTimestampUnwrapper _ptsClock=new(33);
    private string _codec="";
    private AccessUnits? _units;
    internal delegate bool Picture(string codec,byte[] unit,long? time);
    private static NetworkCameraException Bad()=>new(NetworkCameraState.Error,"SRT: malformed or discontinuous MPEG-TS");
    private static NetworkCameraException TooLarge()=>new(NetworkCameraState.Unsupported,"SRT: MPEG-TS buffer limit");
    private static int U16(ReadOnlySpan<byte> p,int i)=>(p[i]<<8)|p[i+1];
    private static void Clear(MemoryStream stream)
    {
        CryptographicOperations.ZeroMemory(stream.GetBuffer().AsSpan(0,(int)stream.Length));
        stream.SetLength(0);stream.Position=0;
    }
    internal bool Push(ReadOnlySpan<byte> data,Picture picture,Action? discontinuity=null)
    {
        while(!data.IsEmpty)
        {
            // Start at a TS boundary. Ignore leading partial packet only.
            if(!_started&&_used==0)
            {
                int sync=-1;
                for(int i=0;i<data.Length;i++)
                {
                    if(data[i]!=0x47||i+PacketSize<data.Length&&data[i+PacketSize]!=0x47||
                        i+2*PacketSize<data.Length&&data[i+2*PacketSize]!=0x47)continue;
                    sync=i;break;
                }
                if(sync<0)return false;data=data[sync..];
            }
            int n=Math.Min(PacketSize-_used,data.Length);
            data[..n].CopyTo(_packet.AsSpan(_used));_used+=n;data=data[n..];
            if(_used!=PacketSize)continue;
            _used=0;_started=true;
            try{if(Packet(_packet,picture))return true;}
            catch(NetworkCameraException ex) when(discontinuity is not null&&ex.State==NetworkCameraState.Error&&ex.Detail=="SRT: malformed or discontinuous MPEG-TS")
            {
                bool aligned=_packet[0]==0x47;Reset();_started=aligned;discontinuity();
            }
        }
        return false;
    }
    private bool Packet(ReadOnlySpan<byte> p,Picture picture)
    {
        if(p[0]!=0x47)throw Bad();
        int pid=((p[1]&31)<<8)|p[2];
        if(pid!=0&&pid!=_pmtPid&&pid!=_videoPid)return false;
        if((p[1]&0x80)!=0||(p[3]&0xc0)!=0)throw Bad();
        bool start=(p[1]&0x40)!=0;
        int control=(p[3]>>4)&3,cc=p[3]&15,at=4;
        if(control==0)throw Bad();
        if((control&2)!=0)
        {
            int length=p[4];if(length>183||5+length>PacketSize)throw Bad();
            if(length>0&&(p[5]&0x80)!=0)
            {
                if(_videoPid>=0)throw Bad();
                _continuity.Remove(pid);if(pid==0)_pat.Reset();else _pmt.Reset();
            }
            at=5+length;
        }
        if((control&1)==0)return false;
        if(at>=PacketSize)throw Bad();
        if(_continuity.TryGetValue(pid,out int last))
        {
            if(cc==last)return false; // duplicate payload packet
            if(cc!=((last+1)&15))throw Bad();
        }
        _continuity[pid]=cc;
        var payload=p[at..];
        if(pid==0){_pat.Feed(payload,start,Pat);return false;}
        if(pid==_pmtPid){_pmt.Feed(payload,start,Pmt);return false;}
        if(start)
        {
            if(_pesStarted&&FinishPes(picture))return true;
            _pesStarted=true;
        }
        if(!_pesStarted)return false; // joined a stream midway through a PES
        if(_pes.Length+payload.Length>Limit)throw TooLarge();
        _pes.Write(payload);
        if(_pes.Length>=6)
        {
            var bytes=_pes.GetBuffer();int size=U16(bytes,4);
            if(size!=0&&_pes.Length>=6+size)return FinishPes(picture);
        }
        return false;
    }
    // PSI can cross TS packets; pointer_field may finish a previous section.
    private sealed class Psi
    {
        private readonly byte[] _bytes=new byte[1024];private int _count,_size;
        internal delegate void Section(ReadOnlySpan<byte> section);
        internal void Reset(){_count=_size=0;Array.Clear(_bytes);}
        internal void Feed(ReadOnlySpan<byte> data,bool start,Section section)
        {
            if(start)
            {
                if(data.IsEmpty||data[0]>data.Length-1)throw Bad();
                int pointer=data[0];data=data[1..];
                if(_count!=0)
                {
                    Append(data[..pointer],section,false);
                    if(_count!=0)throw Bad();
                }
                data=data[pointer..];Reset();
            }
            else if(_count==0)return;
            Append(data,section,true);
        }
        private void Append(ReadOnlySpan<byte> data,Section section,bool more)
        {
            while(!data.IsEmpty)
            {
                if(_count==0&&(!more||data[0]==0xff))return;
                int target=_size==0?3:_size;
                int n=Math.Min(target-_count,data.Length);data[..n].CopyTo(_bytes.AsSpan(_count));_count+=n;data=data[n..];
                if(_count==3&&_size==0)
                {
                    _size=3+((_bytes[1]&15)<<8)+_bytes[2];
                    if(_size<12||_size>_bytes.Length)throw Bad();
                }
                if(_size!=0&&_count==_size)
                {
                    var span=_bytes.AsSpan(0,_size);
                    if(Crc(span)!=0)throw Bad();section(span);Reset();
                    if(!more)return;
                }
            }
        }
    }
    internal static uint Crc(ReadOnlySpan<byte> bytes)
    {
        uint crc=0xffffffff;
        foreach(byte b in bytes){crc^=(uint)b<<24;for(int i=0;i<8;i++)crc=(crc&0x80000000)!=0?(crc<<1)^0x04c11db7:crc<<1;}
        return crc;
    }
    private void Pat(ReadOnlySpan<byte> p)
    {
        if(p[0]!=0||(p[1]&0x80)==0||(p.Length-12)%4!=0)throw Bad();
        if((p[5]&1)==0)return;
        for(int i=8;i<p.Length-4;i+=4)
        {
            int program=U16(p,i);if(program==0)continue;
            int pid=U16(p,i+2)&0x1fff;if(pid==0||pid==0x1fff)throw Bad();
            if(_program>=0&&_program!=program)continue;
            if(_pmtPid>=0&&_pmtPid!=pid)throw Bad();
            _program=program;_pmtPid=pid;return;
        }
    }
    private void Pmt(ReadOnlySpan<byte> p)
    {
        if(p.Length<16||p[0]!=2||(p[1]&0x80)==0||U16(p,3)!=_program)throw Bad();
        if((p[5]&1)==0)return;
        int end=p.Length-4,at=12+(U16(p,10)&0xfff);
        if(at>end)throw Bad();
        while(at<end)
        {
            if(at+5>end)throw Bad();
            int type=p[at],pid=U16(p,at+1)&0x1fff,info=U16(p,at+3)&0xfff;
            at+=5+info;if(at>end)throw Bad();
            if(type is not (0x1b or 0x24))continue;
            if(pid==0||pid==_pmtPid||pid==0x1fff)throw Bad();
            string codec=type==0x24?"H265":"H264";
            if(_videoPid>=0&&(_videoPid!=pid||_codec!=codec))throw Bad();
            if(_videoPid<0){_videoPid=pid;_codec=codec;_units=new AccessUnits(codec);}
            return;
        }
        // Other programs or codecs are outside this camera profile's scope.
        throw new NetworkCameraException(NetworkCameraState.Unsupported,"SRT: no H.264/HEVC video in the selected MPEG-TS program");
    }
    private bool FinishPes(Picture picture)
    {
        _pesStarted=false;
        try
        {
            var p=_pes.GetBuffer().AsSpan(0,(int)_pes.Length);
            if(p.Length<9||p[0]!=0||p[1]!=0||p[2]!=1||(p[3]&0xf0)!=0xe0||(p[6]&0xf0)!=0x80)throw Bad();
            int length=U16(p,4);if(length!=0){if(length+6>p.Length)throw Bad();p=p[..(length+6)];}
            int header=9+p[8];if(header>p.Length)throw Bad();
            long? time=null;
            if((p[7]&0x80)!=0)
            {
                if(p[8]<5||(p[9]&1)==0||(p[11]&1)==0||(p[13]&1)==0)throw Bad();
                long pts=((long)(p[9]&14)<<29)|((long)p[10]<<22)|((long)(p[11]&254)<<14)|((long)p[12]<<7)|((long)p[13]>>1);
                time=_ptsClock.ToTicks(pts);
            }
            return _units!.Push(p[header..],time,(data,t)=>picture(_codec,data,t));
        }
        finally{Clear(_pes);}
    }
    // NAL boundaries are independent of PES boundaries. Group slices into
    // access units using AUD/first-slice and cache parameter sets for keyframes.
    private sealed class AccessUnits(string codec) : IDisposable
    {
        private readonly bool _hevc=codec=="H265";
        private readonly MemoryStream _nal=new();
        private readonly List<byte[]> _au=[],_headers=[];
        private int _zeros,_size,_headerBytes;
        private bool _inNal,_hasVcl;
        private long? _nalTime,_auTime;
        internal delegate bool Emit(byte[] data,long? time);
        internal bool Push(ReadOnlySpan<byte> data,long? time,Emit emit)
        {
            // Copy runs instead of invoking MemoryStream.WriteByte for every
            // compressed byte. Keep deferred zeros across PES boundaries.
            int at=0;
            while(at<data.Length)
            {
                if(data[at]==0)
                {
                    int end=at+1;while(end<data.Length&&data[end]==0)end++;
                    if((long)_zeros+end-at>Limit)throw TooLarge();
                    _zeros+=end-at;at=end;continue;
                }
                if(data[at]==1&&_zeros>=2)
                {
                    if(_inNal&&_nal.Length>0&&FinishNal(emit))return true;
                    _inNal=true;_nalTime=time;_zeros=0;at++;continue;
                }
                int nextZero=data[at..].IndexOf((byte)0);
                int count=nextZero<0?data.Length-at:nextZero;
                if(_inNal)
                {
                    if(_nal.Length+_zeros+count>Limit)throw TooLarge();
                    // Zeros may belong to the previous PES. SetLength zero-fills
                    // the extension, then seek before writing the current run.
                    if(_zeros>0){_nal.SetLength(_nal.Length+_zeros);_nal.Position=_nal.Length;}
                    _nal.Write(data.Slice(at,count));
                }
                _zeros=0;at+=count;
            }
            return false;
        }
        private bool FinishNal(Emit emit)
        {
            byte[] n=_nal.ToArray();Clear(_nal);
            bool retained=false;
            try
            {
                int type=SharpNetworkCameraSource.NalType(n,_hevc);if(type<0)throw Bad();
                bool vcl=_hevc?type<=31:type is >=1 and <=5;
                if(vcl&&n.Length<(_hevc?3:2))throw Bad();
                bool first=vcl&&(_hevc?(n[2]&0x80)!=0:(type is 1 or 2 or 5)&&(n[1]&0x80)!=0);
                bool prefix=_hevc?(type is 32 or 33 or 34 or 35 or 39):(type is 6 or 7 or 8 or 9 or 14 or 15 or 16 or 17 or 18);
                if(_hasVcl&&(first||prefix)&&Flush(emit))return true;
                if(SharpNetworkCameraSource.Parameter(type,_hevc))
                {
                    if(n.Length>256*1024)throw TooLarge();
                    if(!_headers.Any(h=>h.AsSpan().SequenceEqual(n)))
                    {
                        while(_headers.Count>=32||_headerBytes+n.Length>1024*1024)
                        {var old=_headers[0];_headers.RemoveAt(0);_headerBytes-=old.Length;CryptographicOperations.ZeroMemory(old);}
                        _headers.Add(n.ToArray());_headerBytes+=n.Length;
                    }
                }
                if(vcl&&!_hasVcl){_hasVcl=true;_auTime=_nalTime;}
                if(_size+n.Length+4>Limit||_au.Count>=4096)throw TooLarge();
                _au.Add(n);_size+=n.Length+4;retained=true;return false;
            }
            finally{if(!retained)CryptographicOperations.ZeroMemory(n);}
        }
        private bool Flush(Emit emit)
        {
            try
            {
                if(!_hasVcl)return false;
                byte[] unit=SharpNetworkCameraSource.Assemble(codec,_au.Select(n=>(ReadOnlyMemory<byte>)n).ToArray(),_headers.ToArray());
                try{return emit(unit,_auTime);}finally{CryptographicOperations.ZeroMemory(unit);}
            }
            finally
            {
                foreach(var n in _au)CryptographicOperations.ZeroMemory(n);
                _au.Clear();_size=0;_hasVcl=false;_auTime=null;
            }
        }
        public void Dispose(){Clear(_nal);_nal.Dispose();foreach(var n in _au.Concat(_headers))CryptographicOperations.ZeroMemory(n);_au.Clear();_headers.Clear();}
    }
    internal void Reset()
    {
        Clear(_pes);_units?.Dispose();_units=null;_pat.Reset();_pmt.Reset();_continuity.Clear();
        _used=0;_program=_pmtPid=_videoPid=-1;_started=_pesStarted=false;_ptsClock.Reset();_codec="";
        CryptographicOperations.ZeroMemory(_packet);
    }
    public void Dispose(){Reset();_pes.Dispose();}
}
