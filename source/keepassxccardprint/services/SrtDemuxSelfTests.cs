using System.Buffers.Binary;

namespace KeePassXCCardPrint.Services;

internal static class SrtDemuxSelfTests
{
    private static void Check(bool condition,string message){if(!condition)throw new InvalidDataException("SRT: "+message);}
    private static byte[] Psi(byte[] data)
    {
        byte[] section=new byte[data.Length+4];data.CopyTo(section,0);
        BinaryPrimitives.WriteUInt32BigEndian(section.AsSpan(data.Length),MpegTsVideoDemuxer.Crc(data));
        Check(MpegTsVideoDemuxer.Crc(section)==0,"PSI CRC fixture");return [0,..section];
    }
    private static byte[] Packet(int pid,int cc,bool start,byte[] payload)
    {
        Check(payload.Length is >0 and <=182,"TS fixture length");
        byte[] packet=new byte[188];Array.Fill(packet,(byte)0xff);
        packet[0]=0x47;packet[1]=(byte)((pid>>8)|(start?0x40:0));packet[2]=(byte)pid;packet[3]=(byte)(0x30|cc);
        int padding=183-payload.Length;packet[4]=(byte)padding;packet[5]=0;payload.CopyTo(packet,5+padding);return packet;
    }
    private static byte[] Pes(byte[] es)
    {
        byte[] data=[0,0,1,0xe0,0,0,0x80,0x80,5,0x21,0,1,0,1,..es];
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(4),(ushort)(data.Length-6));return data;
    }
    internal static void Run()
    {
        // Known PAT and PMT, both codecs, multiple slices per access unit,
        // split PES/TS input and a duplicate packet. No FFmpeg or camera.
        foreach(bool hevc in new[]{false,true})
        {
            var pat=Psi([0,0xb0,13,0,1,0xc1,0,0,0,1,0xe1,0]);
            var pmt=Psi([2,0xb0,18,0,1,0xc1,0,0,0xe1,1,0xf0,0,hevc?(byte)0x24:(byte)0x1b,0xe1,1,0xf0,0]);
            byte[] first=hevc?[0,0,0,1,0x40,1,0x80,0,0,1,0x42,1,0x81,0,0,1,0x44,1,0x80,0,0,1,0x26,1,0x80,0,0,1,0x26,1,0x40]:
                [0,0,0,1,0x67,0x42,0x11,0,0,1,0x68,0x80,0,0,1,0x65,0x80,0,0,1,0x65,0x40];
            byte[] second=hevc?[0,0,1,0x02,1,0x80,0,0,1,0x02,1,0x40,0,0,1,0x02,1,0x80,0,0,1,0x02,1,0x80]:
                [0,0,1,0x41,0x80,0,0,1,0x41,0x40,0,0,1,0x41,0x80,0,0,1,0x41,0x80];
            var pes=Pes(first);var a=Packet(257,0,true,pes[..11]);var b=Packet(257,1,false,pes[11..]);
            byte[] stream=[..Packet(0,0,true,pat),..Packet(256,0,true,pmt[..8]),..Packet(256,1,false,pmt[8..]),..a,..a,..b,..Packet(257,2,true,Pes(second))];
            using var demux=new MpegTsVideoDemuxer();var pictures=new List<int[]>();
            for(int i=0;i<stream.Length;i+=73)
                demux.Push(stream.AsSpan(i,Math.Min(73,stream.Length-i)),(codec,unit,time)=>
                {
                    Check(codec==(hevc?"H265":"H264")&&time==0,"codec/PTS");
                    pictures.Add(AnnexBUnits.Split(unit).Select(n=>SharpNetworkCameraSource.NalType(n,hevc)).ToArray());return false;
                });
            int key=hevc?19:5,delta=hevc?1:1;
            Check(pictures.Count==2&&pictures[0].Count(x=>x==key)==2&&pictures[1].Count(x=>x==delta)==2,"multi-slice access units");
            Check(pictures[0].Contains(hevc?33:7)&&pictures[0].Contains(hevc?34:8),"parameter sets");
            try{demux.Push(Packet(257,5,true,Pes(second)),(_,_,_)=>false);throw new InvalidOperationException("SRT: continuity gap accepted");}
            catch(NetworkCameraException ex){Check(ex.State==NetworkCameraState.Error,"continuity gap");}
            using var recovery=new MpegTsVideoDemuxer();int resets=0,decoded=0;
            recovery.Push(stream,(_,_,_)=>false,()=>resets++);
            recovery.Push(Packet(257,5,true,Pes(second)),(_,_,_)=>false,()=>resets++);
            Check(resets==1,"recoverable continuity gap");
            recovery.Push(stream,(_,_,_)=>{decoded++;return false;},()=>resets++);
            Check(resets==1&&decoded==2,"new PAT/PMT and pictures after gap without closing demux");
        }
        using var bad=new MpegTsVideoDemuxer();var damaged=Psi([0,0xb0,13,0,1,0xc1,0,0,0,1,0xe1,0]);damaged[^1]^=1;
        try{bad.Push(Packet(0,0,true,damaged),(_,_,_)=>false);throw new InvalidOperationException("SRT: damaged PSI accepted");}
        catch(NetworkCameraException ex){Check(ex.State==NetworkCameraState.Error,"PSI CRC rejection");}
    }
}
