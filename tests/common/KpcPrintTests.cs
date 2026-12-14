using System.Security.Cryptography;
using System.Text;
using KeePassXC.Kdbx;
using KeePassXCCardPrint.Archive;
using KeePassXCCardPrint.Models;
using KeePassXCCardPrint.Rendering;
using KeePassXCCardPrint.Services;
using QRCoder;
using SkiaSharp;

namespace KeePassXCCardPrint.Testing;

// Runs in both the managed and Native AOT regression hosts, without a printer,
// camera, user's vault, credentials, or any external network access.
internal static class KpcPrintTests
{
    private const string FixtureCredential="SYNTHETIC_archive_print_fixture";
    private static void Check(bool value,string label)=>TechnologyTests.Require(value,"KPC print: "+label);
    private static void Reject(Action action)
    {
        try{action();}catch(KpcException){return;}
        throw new InvalidDataException("KPC print: invalid input accepted");
    }
    private static CardAppearance Appearance(bool duplex=false)=>new(){WidthMm=54,HeightMm=85.6,DuplexEnabled=duplex};
    internal static string Run(string folder,CancellationToken token)
    {
        var report=new List<string>();
        void Case(string name,Action action)
        {
            token.ThrowIfCancellationRequested();
            try{action();}catch(Exception ex) when(ex is not OperationCanceledException)
            {throw new InvalidDataException("KPC print/"+name+": "+(ex is KpcException e?e.Code.ToString():ex is InvalidDataException?ex.Message:ex.GetType().Name));}
            report.Add("[PASS] kpc-print/"+name);
        }
        Case("portable font resources",()=>
        {
            foreach(var name in PortableFonts.ReleaseFiles)
                Check(File.Exists(Path.Combine(AppContext.BaseDirectory,"fonts",name)),
                    "missing test host portable font: "+name);
        });
        Case("five profiles and physical bounds",Profiles);
        Case("all 25 Q byte capacity boundaries",CapacityBoundaries);
        Case("10000 balanced fragment plans",()=>Fragments(token));
        Case("application QR sizing and legacy compatibility",ApplicationProfiles);
        Case("one-sided and duplex pairing",()=>Pairing(token));
        Case("card identity, exact packet, encrypted record round trip",()=>EndToEnd(token));
        Case("sheet mirroring, margins, first slot, ordinary ledger isolation",()=>Sheets(token));
        Case("calibration validation and isolation",()=>CalibrationValidation(token));
        Case("30 text/binary M/Q/H raster round trips",()=>CalibrationRaster(token));
        Case("30 calibration PDF matrices at normal and maximum resolution",()=>CalibrationPdfMatrices(token));
        Case("five-profile vector PDF scanner round trips",()=>CalibrationPdf(token));
        Case("resource refusal, cancellation, disposed and leased matrices",()=>Limits(token));
        Case("printed-field provenance and exact case",PrintedFields);
        return string.Join("\n",report);
    }
    private static void Profiles()
    {
        int[] versions=[15,18,20,24,25], caps=[184,286,374,516,596];
        for(int i=1;i<=5;i++)
        {
            var p=KpcQrProfile.Resolve(54,85.6,50,i);
            Check(p.Density==i&&p.MaxVersion==versions[i-1]&&p.FragmentCapacity==caps[i-1]&&p.SideMm==50,"profile table");
            Check(p.SideMm/KpcQrProfile.Modules(p.MaxVersion)+1e-10>=p.MinModuleMm,"physical module floor");
            for(int side=30;side<=50;side++)
            {
                var chosen=QrDensityProfiles.Get(i);
                int v=Enumerable.Range(1,chosen.MaxVersion).LastOrDefault(x=>side/(double)(4*x+25)+1e-10>=chosen.ModuleMm);
                if(v<9){Reject(()=>KpcQrProfile.Resolve(54,85.6,side,i));continue;}
                var q=KpcQrProfile.Resolve(54,85.6,side,i);
                Check(q.MaxVersion==v&&q.FragmentCapacity<=caps[i-1]&&q.SideMm==side,"smaller symbol never increases capacity");
            }
        }
        Check(QrDensityProfiles.Normalize(0)==3&&QrDensityProfiles.Normalize(-4,0)==0&&QrDensityProfiles.Normalize(6)==3,"invalid persisted profile fallback");
        Reject(()=>KpcQrProfile.Resolve(double.NaN,85.6));Reject(()=>KpcQrProfile.Resolve(35,45));
        Reject(()=>KpcQrProfile.Resolve(54,85.6,double.PositiveInfinity));
    }
    private static void CapacityBoundaries()
    {
        int[] cap=[11,20,32,46,60,74,86,108,130,151,177,203,241,258,292,322,364,394,442,482,509,565,611,661,715];
        var random=new Random(783);
        using var gen=new QRCodeGenerator();
        for(int v=1;v<=cap.Length;v++)
        {
            byte[] bytes=new byte[cap[v-1]];random.NextBytes(bytes);
            using var qr=gen.CreateQrCode(bytes,QRCodeGenerator.ECCLevel.Q);
            Check(qr.ModuleMatrix.Count==4*v+25&&KpcQrProfile.VersionForBytes(bytes.Length)==v,"Q capacity at last byte");
            if(v<cap.Length)
            {
                byte[] extra=new byte[bytes.Length+1];random.NextBytes(extra);
                using var next=gen.CreateQrCode(extra,QRCodeGenerator.ECCLevel.Q);
                Check(next.ModuleMatrix.Count==4*(v+1)+25&&KpcQrProfile.VersionForBytes(extra.Length)==v+1,"Q capacity plus one byte");
            }
        }
        Reject(()=>KpcQrProfile.VersionForBytes(0));Reject(()=>KpcQrProfile.VersionForBytes(716));
    }
    private static void Fragments(CancellationToken token)
    {
        var random=new Random(126);int[] capacities=[184,286,374,516,596];
        foreach(int capacity in capacities)
        foreach(int length in new[]{1,capacity-1,capacity,capacity+1,2*capacity,2*capacity+1,65535*capacity})
            Verify(length,capacity,length<10000);
        for(int i=0;i<10000;i++)
        {
            token.ThrowIfCancellationRequested();int cap=random.Next(1,597);int len=random.Next(1,Math.Min(cap*100,10000)+1);
            Verify(len,cap,true);
        }
        Reject(()=>KpcFragments.Count(0,516));Reject(()=>KpcFragments.Count(1,0));Reject(()=>KpcFragments.Count(65536,1));Reject(()=>KpcFragments.Count(1,597));
        Reject(()=>KpcFragments.At(20,5,-1));Reject(()=>KpcFragments.At(20,5,4));
        static void Verify(int length,int cap,bool all)
        {
            int n=KpcFragments.Count(length,cap);
            Check((long)(n-1)*cap<length&&(long)n*cap>=length,"minimal number of fragments");
            int max=(length+n-1)/n,min=length/n;
            int offset=0;
            if(all)for(int j=0;j<n;j++)
            {
                var r=KpcFragments.At(length,cap,j);
                Check(r.Index==j&&r.Count==n&&r.Offset==offset&&r.Length>0&&r.Length<=cap&&r.Length>=min&&r.Length<=max,"balanced contiguous range");
                offset+=r.Length;
            }
            else {var last=KpcFragments.At(length,cap,n-1);offset=last.Offset+last.Length;}
            Check(offset==length,"exact coverage");
        }
    }
    private static void ApplicationProfiles()
    {
        var rule=new FieldRule{QrMinModuleMm=.35,QrEcc="Q",QrSizeMm=0};
        const string payload="synthetic application QR test payload";
        using var qr=QRCodeGenerator.GenerateQrCode(payload,QRCodeGenerator.ECCLevel.Q);
        int count=qr.ModuleMatrix.Count;
        Check(Math.Abs(QrPrintPolicy.RequiredSide(payload,rule,100,100)-count*.35)<.001,"legacy floor unchanged");
        double prev=double.MaxValue;
        for(int i=1;i<=5;i++)
        {
            double actual=QrPrintPolicy.RequiredSide(payload,rule,100,100,i);
            Check(Math.Abs(actual-count*QrDensityProfiles.Get(i).ModuleMm)<.001&&actual<=prev,"application physical module");prev=actual;
        }
        rule.QrMinModuleMm=.5;
        Check(Math.Abs(QrPrintPolicy.RequiredSide(payload,rule,100,100,5)-count*.5)<.001,"mapping stricter floor");
        try{_=QrPrintPolicy.RequiredSide(payload,rule,1,1,3);throw new InvalidDataException("oversize application QR accepted");}
        catch(InvalidOperationException){}
        Check(rule.QrMinModuleMm==.5&&rule.QrEcc=="Q","profile never mutates mapping");
    }
    private static KpcRevision Revision(int size,int seed)
    {
        byte[] raw=new byte[size];new Random(seed).NextBytes(raw);var id=Guid.NewGuid();
        try{return new KpcRevision(Guid.NewGuid(),id,KpcEnvelope.Seal(raw,id,null));}
        finally{CryptographicOperations.ZeroMemory(raw);}
    }
    private static void Pairing(CancellationToken token)
    {
        var profile=KpcQrProfile.Resolve(54,85.6,50,4);
        using var first=Revision(100,1);using var second=Revision(100,2);
        foreach(bool duplex in new[]{false,true})foreach(bool one in new[]{false,true})
        {
            using var builder=new KpcPrintPlan.Builder(duplex,one,profile);
            builder.Add(first,"first",token);builder.Add(second,"second",token);using var plan=builder.Finish();
            Check(plan.SideCount==2&&plan.Cards.Count==(duplex&&!one?1:2),"one side or paired cards");
            Check(plan.Cards.Select(c=>c.ArchiveFront!.CardId).Distinct().Count()==plan.Cards.Count,"unique physical IDs");
            foreach(var card in plan.Cards)
            {
                Check(card.ArchiveFront!.Side==KpcSide.A,"front A");
                if(card.ArchiveBack is {} back)Check(back.Side==KpcSide.B&&back.CardId==card.ArchiveFront.CardId,"back B same card ID");
            }
        }
    }
    private static ScannerPayload Scan(SKBitmap bitmap,string scenario="raster card")
    {
        var hits=ScannerDecoder.Decode(bitmap,ScannerSensitivity.Maximum,false,0,out var diagnostics);
        try
        {
            Check(hits.Count==1,$"{scenario}: expected 1 QR, got {hits.Count}; image {bitmap.Width}x{bitmap.Height}; "+
                $"attempts={diagnostics.Attempts}; finder points={diagnostics.FinderPoints}; located={diagnostics.Located}; "+
                $"pass={diagnostics.Pass}; successful pass={diagnostics.SuccessfulPass}; module px={diagnostics.ModulePixels:F2}; "+
                $"elapsed={diagnostics.Milliseconds}ms; kinds={string.Join(",",hits.Select(h=>h.Payload.Kind))}");
            return hits[0].Payload.Copy();
        }
        finally{foreach(var hit in hits)hit.Dispose();}
    }
    private static ScannerPayload ScanCard(PhysicalCard card,CardAppearance a,bool back=false)
    {
        byte[] png=CardSkiaRenderer.Render(card,a,back,600);
        try{using var bitmap=SKBitmap.Decode(png)??throw new InvalidDataException("PNG decode");return Scan(bitmap);}
        finally{CryptographicOperations.ZeroMemory(png);}
    }
    private static void EndToEnd(CancellationToken token)
    {
        using var db=KdbxDatabase.Create(FixtureCredential);
        var entry=new Entry{Title="Synthetic hidden title",UserName="fixture-user",Password=FixtureCredential};
        entry.Strings["Extra"]=new EntryString{Value="e\u0301中",Protected=true};
        var data=new byte[1100];new Random(17).NextBytes(data);entry.Binaries.Add(new EntryBinary{Name="synthetic.bin",Data=data,IsProtected=true});
        db.RootGroup.AddEntry(entry);
        using var source=KdbxArchiveCapture.Capture(db);using var identity=KpcSourceIdentity.New(source);
        using var context=KpcEncryptionContext.New(FixtureCredential,token);
        var options=new KpcPrintOptions(true,true,true,true,50,KpcSelectionMode.Full,KpcSelectionFlags.Attachments,[]);
        var request=new KpcPrintRequest(entry.Uuid,new(KpcSelectionMode.Full,KpcSelectionFlags.Attachments));
        var (original,path)=identity.Find(source,entry.Uuid,token);
        var heading=ArchiveTemplateStyle.HeaderRecord(source,original,path,request.Selection,true,identity.RecordId(source,entry.Uuid));
        var profile=ArchiveTemplateStyle.Profile(Appearance(true),50,4,[heading],true);
        using var plan=KpcPrintPlan.Build(source,identity,[request],options,profile,context,token,Appearance(true));
        var fragments=new List<(KpcDataHeader Header,byte[] Bytes)>();
        foreach(var card in plan.Cards)foreach(bool back in new[]{false,true})
        {
            token.ThrowIfCancellationRequested();var side=back?card.ArchiveBack:card.ArchiveFront;if(side is null)continue;
            Check(!side.Label.Contains("Synthetic hidden title",StringComparison.Ordinal),"anonymized caption");
            using var p=ScanCard(card,Appearance(true),back);Check(p.Kind==ScannerKind.Binary,"binary DATA preserved");
            using var packet=KpcPacketCodec.Decode(p.Bytes);var header=KpcPacketCodec.ReadData(packet.Payload.Span);
            Check(packet.CardId==side.CardId&&packet.Side==side.Side&&header==side.Header,"actual QR header matches print plan");
            fragments.Add((header,packet.Payload.Span[KpcPacketCodec.DataHeaderSize..].ToArray()));
        }
        Check(fragments.Count==plan.SideCount&&fragments.Count>=2,"multi-fragment encrypted record");
        var ordered=fragments.OrderBy(f=>f.Header.Index).ToArray();var h=ordered[0].Header;var envelope=new byte[h.TotalLength];int offset=0;
        try
        {
            foreach(var f in ordered)
            {
                Check(f.Header.RecordId==h.RecordId&&f.Header.RevisionId==h.RevisionId&&f.Header.Count==h.Count&&f.Header.Offset==offset,"consistent fragment set");
                f.Bytes.CopyTo(envelope,offset);offset+=f.Bytes.Length;
            }
            Check(offset==envelope.Length,"reassembled exact envelope length");
            // Use the actual vector print-document path and independent PDFium rasterization.
            var sheets=PrintDocumentPipeline.Plan(plan.Cards,Appearance(true),PaperGeometry.Resolve("Custom",false,70,100));
            using var pdf=new ScannerPdf(PrintDocumentPipeline.ExportVectorPdf(sheets,Appearance(true),token));
            Check(pdf.Count==sheets.Count,"archive PDF page count");
            for(int page=0;page<sheets.Count;page++)
            {
                token.ThrowIfCancellationRequested();var sheet=sheets[page];var card=sheet.Slots.Single().Card;
                var side=sheet.Reverse?card.ArchiveBack:card.ArchiveFront;if(side is null)continue;
                using var bitmap=pdf.Render(page,true);using var scan=Scan(bitmap,$"archive PDF page {page+1}, V{side.Version}, side {side.Side}");
                using var packet=KpcPacketCodec.Decode(scan.Bytes);var header=KpcPacketCodec.ReadData(packet.Payload.Span);
                Check(packet.CardId==side.CardId&&packet.Side==side.Side&&header==side.Header&&
                    packet.Payload.Span[KpcPacketCodec.DataHeaderSize..].SequenceEqual(ordered[header.Index].Bytes),"archive PDF actual bytes and physical side identity");
            }
            using var doc=KpcArchiveCore.Open(envelope,h.RecordId,h.RevisionId,context,token);
            Check(doc.Entry.Uuid==entry.Uuid&&doc.Entry.Fields.Any(f=>f.Name=="Extra"&&f.Value=="e\u0301中"&&f.IsProtected)&&doc.Entry.Attachments.Single().Data.Span.SequenceEqual(data),"reconstructed original data");
        }
        finally{CryptographicOperations.ZeroMemory(envelope);foreach(var f in fragments)CryptographicOperations.ZeroMemory(f.Bytes);}
    }
    private static void Sheets(CancellationToken token)
    {
        using var builder=new KpcPrintPlan.Builder(true,true,KpcQrProfile.Resolve(54,85.6));using var revision=Revision(900,3);
        builder.Add(revision,"fixture",token);using var plan=builder.Finish();var appearance=Appearance(true);
        var paper=PaperGeometry.Resolve("A4");
        foreach(bool shortEdge in new[]{false,true})
        {
            var sheets=PrintDocumentPipeline.Plan(plan.Cards,appearance,paper,shortEdge,firstSheetSlot:1);
            Check(sheets.Count%2==0,"paired sheet pages");
            for(int i=0;i<sheets.Count;i+=2)foreach(var f in sheets[i].Slots)
            {
                var b=sheets[i+1].Slots.Single(x=>x.CardIndex==f.CardIndex);
                Check(ReferenceEquals(f.Card,b.Card)&&Math.Abs(b.Xmm-(shortEdge?f.Xmm:paper.WidthMm-f.Xmm-54))<.001&&Math.Abs(b.Ymm-(shortEdge?paper.HeightMm-f.Ymm-85.6:f.Ymm))<.001,"back mirrored without scaling");
                Check(f.Xmm>=5&&f.Ymm>=5&&f.Xmm+54<=paper.WidthMm-5+.001&&f.Ymm+85.6<=paper.HeightMm-5+.001,"physical paper margin");
            }
            var ledger=new PrintTrackingLedger(Guid.NewGuid(),inMemory:true);ledger.Confirm(sheets);
            Check(plan.Cards.All(c=>!ledger.IsTracked(c.Front.Record.Uuid)),"archive does not change ordinary status");
        }
    }
    private static void CalibrationValidation(CancellationToken token)
    {
        foreach(bool binary in new[]{false,true})for(int i=1;i<=5;i++)foreach(string ecc in new[]{"M","Q","H"})
        {
            var test=new QrCalibrationSpec(i,binary,ecc);var bytes=test.CreatePayload();
            Check(QrCalibrationSpec.Parse(bytes)==test&&!KpcPacketCodec.HasMagic(bytes),"reserved test namespace and strict payload");
            using var p=binary?ScannerPayload.Parse("",bytes.ToArray()):ScannerPayload.Parse(Encoding.ASCII.GetString(bytes));
            Check(p.Kind==ScannerKind.Calibration&&p.Calibration==test&&p.Allowed(false)&&p.Allowed(true),"test result independent of application filter");
            using var copy=p.Copy();Check(copy.Calibration==test,"result copy retains metadata");
            for(int j=7;j<bytes.Length;j++)
            {
                token.ThrowIfCancellationRequested();bytes[j]^=1;
                Check(QrCalibrationSpec.Parse(bytes) is null,"modified test bytes rejected");bytes[j]^=1;
            }
            Check(QrCalibrationSpec.Parse(bytes.AsSpan(0,bytes.Length-1)) is null,"truncated test rejected");
            bytes[^1]^=1;using var corrupt=binary?ScannerPayload.Parse("",bytes):ScannerPayload.Parse(Encoding.ASCII.GetString(bytes));
            Check(corrupt.Kind==ScannerKind.Invalid&&!corrupt.Allowed(true),"malformed reserved QR never becomes actionable");
        }
        using var text=ScannerPayload.Parse("ordinary text");Check(text.Kind==ScannerKind.Text,"ordinary QR still works");
    }
    private static void CalibrationRaster(CancellationToken token)
    {
        using var plan=QrCalibrationSpec.BuildSheet(true,true,true,"en");Check(plan.Cards.Count==30&&plan.SideCount==30,"extended calibration count");
        foreach(var card in plan.Cards)
        {
            token.ThrowIfCancellationRequested();using var p=ScanCard(card,Appearance());
            Check(p.Kind==ScannerKind.Calibration&&p.Calibration==card.ArchiveFront!.Calibration,"rendered test symbol exact recognition");
        }
        var sheets=PrintDocumentPipeline.Plan(plan.Cards,Appearance(),PaperGeometry.Resolve("A4"));
        var ledger=new PrintTrackingLedger(Guid.NewGuid(),inMemory:true);ledger.Confirm(sheets);ledger.AppendHistory("synthetic","test","test",sheets);
        Check(ledger.History.Count==0&&plan.Cards.All(c=>!ledger.IsTracked(c.Front.Record.Uuid)),"calibration never enters print history");
    }
    private static void CalibrationPdfMatrices(CancellationToken token)
    {
        using var plan=QrCalibrationSpec.BuildSheet(true,true,true,"en");var appearance=Appearance();
        var sheets=PrintDocumentPipeline.Plan(plan.Cards,appearance,PaperGeometry.Resolve("Custom",false,70,100));
        using var pdf=new ScannerPdf(PrintDocumentPipeline.ExportVectorPdf(sheets,appearance,token));
        Check(pdf.Count==30,"all 30 calibration profiles in vector PDF");
        using var generator=new QRCodeGenerator();
        for(int i=0;i<pdf.Count;i++)
        {
            token.ThrowIfCancellationRequested();var sheet=sheets[i];var slot=sheet.Slots.Single();
            var spec=slot.Card.ArchiveFront!.Calibration!;
            var payload=spec.CreatePayload();
            try
            {
                // Reference matrix comes directly from the QR encoder, not the
                // packed print-side matrix or the new path construction.
                using var expected=spec.Binary?generator.CreateQrCode(payload,QrPrintPolicy.Correction(spec.Ecc)):
                    generator.CreateQrCode(Encoding.ASCII.GetString(payload),QrPrintPolicy.Correction(spec.Ecc));
                foreach(bool maximum in new[]{false,true})
                {
                    token.ThrowIfCancellationRequested();using var bitmap=pdf.Render(i,maximum);
                    int n=expected.ModuleMatrix.Count;
                    Check(n==4*spec.Version+25,"calibration matrix dimensions");
                    double x=slot.Xmm+(appearance.WidthMm-50)/2,y=slot.Ymm+(appearance.HeightMm-50)/2;
                    double sx=bitmap.Width/sheet.Paper.WidthMm,sy=bitmap.Height/sheet.Paper.HeightMm;
                    // Use module centers, not fractional coverage at edges. Every
                    // data module and all four quiet-zone bands must match exactly.
                    int mismatches=0;
                    for(int row=0;row<n;row++)for(int col=0;col<n;col++)
                    {
                        int px=(int)((x+(col+.5)*50/n)*sx),py=(int)((y+(row+.5)*50/n)*sy);
                        var color=bitmap.GetPixel(px,py);
                        bool black=color.Red<128&&color.Green<128&&color.Blue<128;
                        if(black!=expected.ModuleMatrix[row][col])mismatches++;
                    }
                    Check(mismatches==0,$"PDF matrix {spec.Technical}, maximum={maximum}, mismatched modules={mismatches}");
                    Check(bitmap.Width<=5500&&bitmap.Height<=5500,"PDF raster bound");
                    Check(Math.Abs(bitmap.Width/(sheet.Paper.WidthMm/25.4)-(maximum?600:300))<1,"PDF physical sampling DPI");
                }
            }
            finally{CryptographicOperations.ZeroMemory(payload);}
        }
    }
    private static void CalibrationPdf(CancellationToken token)
    {
        foreach(bool binary in new[]{true,false})
        {
            using var plan=QrCalibrationSpec.BuildSheet(!binary,binary,false,"en");var appearance=Appearance();
            var sheets=PrintDocumentPipeline.Plan(plan.Cards,appearance,PaperGeometry.Resolve("Custom",false,70,100));
            using var pdf=new ScannerPdf(PrintDocumentPipeline.ExportVectorPdf(sheets,appearance,token));
            Check(pdf.Count==5,"one page per test density");
            for(int i=0;i<pdf.Count;i++)
            {
                token.ThrowIfCancellationRequested();var spec=plan.Cards[i].ArchiveFront!.Calibration!;
                using var bitmap=pdf.Render(i,true);using var result=Scan(bitmap,$"calibration PDF page {i+1}, {spec.Technical}");
                Check(result.Kind==ScannerKind.Calibration&&result.Calibration==spec,$"PDF rendered QR exact recognition: {spec.Technical}");
                var expected=spec.CreatePayload();
                try{Check(result.Bytes.AsSpan().SequenceEqual(expected),$"PDF exact bytes: {spec.Technical}");}
                finally{CryptographicOperations.ZeroMemory(expected);}
            }
        }
    }
    private static void Limits(CancellationToken token)
    {
        using var revision=Revision(100,5);using var builder=new KpcPrintPlan.Builder(false,true,KpcQrProfile.Resolve(54,85.6));
        using var cancel=new CancellationTokenSource();cancel.Cancel();
        try{builder.Add(revision,"fixture",cancel.Token);throw new InvalidDataException("cancel ignored");}catch(OperationCanceledException){}
        using var other=new KpcPrintPlan.Builder(false,true,KpcQrProfile.Resolve(54,85.6));other.Add(revision,"fixture",token);Reject(()=>other.Add(revision,"fixture",token));
        var plan=other.Finish();var side=plan.Cards[0].ArchiveFront!;var lease=plan.Borrow();plan.Dispose();
        int runs=0;side.Runs((_,_,_)=>runs++);Check(runs>0,"active lease keeps matrix alive");lease.Dispose();
        try{side.Runs((_,_,_)=>{});throw new InvalidDataException("disposed matrix rendered");}catch(ObjectDisposedException){}
        try{using var unused=plan.Borrow();throw new InvalidDataException("closed job borrowed");}catch(ObjectDisposedException){}
    }
    private static void PrintedFields()
    {
        using var db=KdbxDatabase.Create(FixtureCredential);var entry=new Entry{Title="fixture",UserName="account"};
        entry.Strings["Extra"]=new EntryString{Value="upper",Protected=true};entry.Strings["extra"]=new EntryString{Value="lower"};
        db.RootGroup.AddEntry(entry);using var source=KdbxArchiveCapture.Capture(db);using var identity=KpcSourceIdentity.New(source);
        var original=identity.Find(source,entry.Uuid,CancellationToken.None).Entry;
        var record=new VaultRecord{Uuid=entry.Uuid,Title="fixture",UserName="account"};
        var map=new Dictionary<string,FieldRule>(StringComparer.OrdinalIgnoreCase);
        var good=new CardPart(record,[new(CardLineKind.Value,"account",2,Field:"USERNAME")],1,1);
        Check(KpcPrintedFields.Resolve(original,record,[good],map).SequenceEqual(new[]{"Title","UserName"}),"actual printed source names");
        var ambiguous=new CardPart(record,[new(CardLineKind.Value,"upper",2,Field:"Extra")],1,1);
        Reject(()=>KpcPrintedFields.Resolve(original,record,[ambiguous],map));
        Reject(()=>KpcPrintedFields.Resolve(original,record,[],map));
    }
}
