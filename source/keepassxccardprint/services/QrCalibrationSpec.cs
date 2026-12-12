using System.Text;
using KeePassXCCardPrint.Archive;
using KeePassXCCardPrint.Models;
using KeePassXCCardPrint.Rendering;

namespace KeePassXCCardPrint.Services;

// Non-secret, deterministic calibration payload. Reserved namespace outside KPC-1.
// Every byte is verified; merely claiming a test prefix is not a successful test.
internal sealed record QrCalibrationSpec(int Density,bool Binary,string Ecc)
{
    private static readonly int[,] Capacities={{412,292,220},{560,394,310},{666,482,382},{911,661,511},{997,715,535}};
    internal int Version => QrDensityProfiles.Get(Density).MaxVersion;
    internal int Length => Capacities[Density-1,Ecc switch{"M"=>0,"Q"=>1,"H"=>2,_=>throw new ArgumentException("ECC")}];
    internal byte[] CreatePayload()
    {
        if(Density is <1 or >5 || Ecc is not ("M" or "Q" or "H"))throw new ArgumentException("Calibration profile");
        var bytes=new byte[Length];
        Encoding.ASCII.GetBytes($"KPCQRT{(Binary?'\0':':')}{Density}{Ecc}").CopyTo(bytes,0);
        uint state=0x6d2b79f5u+(uint)Density+(uint)Ecc[0]*17u+(Binary?113u:0u);
        for(int i=9;i<bytes.Length;i++)
        {
            state^=state<<13;state^=state>>17;state^=state<<5;
            bytes[i]=Binary?(byte)state:(byte)('a'+state%26);
        }
        return bytes;
    }
    internal static bool HasPrefix(ReadOnlySpan<byte> bytes)=>bytes.StartsWith("KPCQRT:"u8)||bytes.StartsWith("KPCQRT\0"u8);
    internal static QrCalibrationSpec? Parse(ReadOnlySpan<byte> bytes)
    {
        if(bytes.Length<9||bytes.Length>997||!HasPrefix(bytes)||bytes[7] is <49 or >53||bytes[8] is not (77 or 81 or 72))return null;
        var spec=new QrCalibrationSpec(bytes[7]-48,bytes[6]==0,((char)bytes[8]).ToString());
        return bytes.SequenceEqual(spec.CreatePayload())?spec:null;
    }
    internal string Caption(string language)=>QrDensityProfiles.Get(Density).Label(language)+" · "+(Binary?"Binary":"Text")+" · "+Ecc;
    internal string Technical => $"V{Version}-{Ecc} · {Length} B · 50 × 50 mm · {QrDensityProfiles.Get(Density).ModuleMm:0.000} mm/module · {(Binary?"binary":"text")}";
    // Same PhysicalCard, DrawSheet, PDF, raster and printer pipeline as archival DATA.
    internal static KpcPrintPlan BuildSheet(bool text,bool binary,bool extended,string language)
    {
        if(!text&&!binary)throw new ArgumentException("Empty calibration set");
        var cards=new List<PhysicalCard>();var sides=new List<KpcPrintedSide>();
        try
        {
            for(int density=1;density<=5;density++)foreach(string ecc in extended?new[]{"M","Q","H"}:new[]{"Q"})
            foreach(bool isBinary in new[]{false,true})
            {
                if(isBinary?!binary:!text)continue;
                var spec=new QrCalibrationSpec(density,isBinary,ecc);
                var side=new KpcPrintedSide(spec,spec.Caption(language));sides.Add(side);
                var part=new CardPart(new VaultRecord{Uuid=side.CardId},[],1,1);
                cards.Add(new PhysicalCard(part,null){ArchiveFront=side});
            }
            return new KpcPrintPlan(cards,sides.ToArray(),false,KpcQrProfile.Resolve(54,85.6));
        }
        catch {foreach(var side in sides)side.Dispose();throw;}
    }
}
