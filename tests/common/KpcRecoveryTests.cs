using System.Security.Cryptography;
using KeePassXC.Kdbx;
using KeePassXCCardPrint.Archive;
using KeePassXCCardPrint.Models;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.Testing;

internal static class KpcRecoveryTests
{
    private const string Password="SYNTHETIC_archive_recovery_fixture";
    private static void Check(bool ok,string label)=>TechnologyTests.Require(ok,"KPC recovery: "+label);
    private static void Reject(Action action)
    {
        try{action();}catch(KpcException){return;}catch(KdbxArchiveWriteException){return;}
        throw new InvalidDataException("KPC recovery: expected refusal");
    }
    private static byte[][] Pack(KpcRevision revision,int capacity)
    {
        int count=KpcFragments.Count(revision.Bytes.Length,capacity);
        return Enumerable.Range(0,count).Select(i=>
        {
            var f=KpcFragments.At(revision.Bytes.Length,capacity,i);
            return KpcPacketCodec.Data(Guid.NewGuid(),KpcSide.A,new(revision.RecordId,revision.RevisionId,revision.Bytes.Length,f.Offset,i,count),revision.Bytes.Span.Slice(f.Offset,f.Length));
        }).ToArray();
    }
    internal static void Run(string folder,CancellationToken token)
    {
        using var db=KdbxDatabase.Create(Password);
        var group=new Group{Name="Synthetic accounts"};db.RootGroup.AddGroup(group);
        var first=new Entry{Title="Synthetic first",Password=Password};
        var second=new Entry{Title="Synthetic second",UserName="fixture-user"};
        byte[] data=new byte[900];new Random(71).NextBytes(data);first.Binaries.Add(new EntryBinary{Name="fixture.bin",Data=data,IsProtected=true});
        group.AddEntry(first);group.AddEntry(second);
        using var source=KdbxArchiveCapture.Capture(db);using var identity=KpcSourceIdentity.New(source);
        using var key=KpcEncryptionContext.New(Password,token);
        using var a=KpcArchiveCore.Create(source,identity,first.Uuid,new(KpcSelectionMode.Full,KpcSelectionFlags.Attachments),key,token);
        using var b=KpcArchiveCore.Create(source,identity,second.Uuid,new(),null,token);
        using var alternate=KpcArchiveCore.Create(source,identity,second.Uuid,new(),null,token);
        var pa=Pack(a,184);var pb=Pack(b,184);var pc=Pack(alternate,184);
        string destination=Path.Combine(folder,"recovery-"+Guid.NewGuid().ToString("N")+".kdbx");
        try
        {
            using var session=new KpcRecoverySession();
            using(var parsed=ScannerPayload.Parse("",pa[0].ToArray()))Check(parsed.Kind==ScannerKind.Archive&&parsed.Allowed(false),"KPC independent of all-codes setting");
            var corrupt=pa[0].ToArray();corrupt[^1]^=1;
            Check(session.Add(corrupt)==RecoveryAdmission.Invalid,"invalid packet rejected");
            using(var parsed=ScannerPayload.Parse("",corrupt))Check(parsed.Kind==ScannerKind.ArchiveInvalid,"damaged KPC not generic binary");
            Check(session.Add(pa[^1])==RecoveryAdmission.Added&&session.Add(pa[^1])==RecoveryAdmission.Duplicate,"out-of-order duplicate");
            var ra=session.Revisions.Single();Check(!ra.Complete,"incomplete record remains incomplete");
            Reject(()=>session.Recover(ra,Password,token));
            foreach(var packet in pb.Reverse().Concat(pa.Take(pa.Length-1).Reverse()).Concat(pc.Reverse()))Check(session.Add(packet)==RecoveryAdmission.Added,"independent revision fragment accepted");
            Check(session.Revisions.All(r=>r.Complete),"all fragment ranges assembled");
            Reject(()=>session.Recover(ra,"SYNTHETIC_wrong_recovery_password",token));Check(ra.Document is null,"wrong password never publishes record");
            session.Recover(ra,Password,token);
            var rb=session.Revisions.Single(r=>r.Header.RevisionId==b.RevisionId);var rc=session.Revisions.Single(r=>r.Header.RevisionId==alternate.RevisionId);
            session.Recover(rb,"",token);session.Recover(rc,"",token);
            Check(ra.Document!.Entry.Uuid==first.Uuid&&ra.Document.Entry.Attachments.Single().Data.Span.SequenceEqual(data),"authenticated exact original entry");
            Reject(()=>session.Write([rb,rc],destination,Password,token));Check(!File.Exists(destination),"ambiguous revision choice rejected");
            var original=ra.Document!.Entry.Fields;
            var working=original.Select(f=>new ArchiveField{Name=f.Name,Value=f.Name=="Title"?"Edited synthetic title":f.Value,IsProtected=f.IsProtected}).ToList();
            working.Add(new ArchiveField{Name="Synthetic added",Value="fixture value",IsProtected=true});
            session.Edit(ra,working);
            Check(ra.EditedFields is not null&&ra.Document.Entry.Fields.Single(f=>f.Name=="Title").Value=="Synthetic first","edit retains original authenticated document");
            var raw=ra.Assemble(token);
            try{Check(raw.AsSpan().SequenceEqual(a.Bytes.Span),"working edits never change archive envelope");}
            finally{CryptographicOperations.ZeroMemory(raw);}
            Reject(()=>session.Edit(ra,working.Where(f=>f.Name!="Title").ToArray()));
            session.Edit(ra,null);Check(ra.EditedFields is null,"reset restores original fields");session.Edit(ra,working);
            session.Write([ra,rb],destination,Password,token);
            using(var restored=KdbxDatabase.OpenWithPassword(destination,Password,ct:token))
            {
                var entries=restored.RootGroup.Groups.Single().Entries;
                Check(entries.Count==2&&entries.Any(e=>e.Uuid==first.Uuid&&e.Title=="Edited synthetic title"&&e.Strings["Synthetic added"].Value=="fixture value"&&e.Strings["Synthetic added"].Protected&&e.Binaries.Single().Data.AsSpan().SequenceEqual(data))&&entries.Any(e=>e.Uuid==second.Uuid&&e.UserName=="fixture-user"),"new KDBX contains both entries and original hierarchy");
            }
            Reject(()=>session.Write([ra,rb],destination,Password,token));
            // Capture a renamed shared group as a later edition of the same source.
            // Neither source may be silently selected by document ordering.
            group.Name="Synthetic renamed accounts";
            using var updated=KdbxArchiveCapture.Capture(db);
            using var bound=KpcSourceIdentity.BindConfirmed(updated,identity.DatabaseId,identity.RootUuid,identity.ExportConfirmedMapping());
            using var later=KpcArchiveCore.Create(updated,bound,second.Uuid,new(),null,token);
            var newer=Pack(later,184);
            string resolved=destination+".resolved.kdbx";
            try
            {
                foreach(var bytes in newer)Check(session.Add(bytes)==RecoveryAdmission.Added,"later group edition admitted");
                var latest=session.Revisions.Single(r=>r.Header.RevisionId==later.RevisionId);session.Recover(latest,"",token);
                var conflicts=session.Conflicts([ra,latest],token);
                Check(conflicts.Any(c=>!c.Icon&&c.Id==group.Uuid),"shared group conflict detected");
                Reject(()=>session.Write([ra,latest],resolved,Password,token));Check(!File.Exists(resolved),"unresolved group conflict cannot write");
                var choices=conflicts.ToDictionary(c=>(c.Icon,c.Id),c=>latest.Document!.RecordId);
                session.Write([ra,latest],resolved,Password,token,choices);
                using var merged=KdbxDatabase.OpenWithPassword(resolved,Password,ct:token);
                Check(merged.RootGroup.Groups.Single().Name=="Synthetic renamed accounts"&&merged.RootGroup.Groups.Single().Entries.Count==2,"explicit group choice preserves both entries");
            }
            finally{foreach(var bytes in newer)CryptographicOperations.ZeroMemory(bytes);if(File.Exists(resolved))File.Delete(resolved);}
            // A physical collision must poison a previously unseen revision too.
            using(var isolated=new KpcRecoverySession())
            using(var packetA=KpcPacketCodec.Decode(pa[0]))
            using(var packetB=KpcPacketCodec.Decode(pb[0]))
            {
                Check(isolated.Add(pa[0])==RecoveryAdmission.Added,"first physical side admitted");
                var forged=KpcPacketCodec.Data(packetA.CardId,packetA.Side,KpcPacketCodec.ReadData(packetB.Payload.Span),packetB.Payload.Span[KpcPacketCodec.DataHeaderSize..]);
                try{Check(isolated.Add(forged)==RecoveryAdmission.Conflict&&isolated.Add(pb[0])==RecoveryAdmission.Conflict,"previously unseen conflicting revision stays blocked");}
                finally{CryptographicOperations.ZeroMemory(forged);}
            }
            using(var otherIdentity=KpcSourceIdentity.New(source))
            using(var other=KpcArchiveCore.Create(source,otherIdentity,second.Uuid,new(),null,token))
            {
                var otherPackets=Pack(other,184);
                try
                {
                    foreach(var bytes in otherPackets)Check(session.Add(bytes)==RecoveryAdmission.Added,"independent source may share session");
                    var foreign=session.Revisions.Single(r=>r.Header.RevisionId==other.RevisionId);session.Recover(foreign,"",token);
                    Reject(()=>session.Conflicts([ra,foreign],token));
                }
                finally{foreach(var bytes in otherPackets)CryptographicOperations.ZeroMemory(bytes);}
            }
            using var packet0=KpcPacketCodec.Decode(pa[0]);var h=KpcPacketCodec.ReadData(packet0.Payload.Span);
            var altered=packet0.Payload.Span[KpcPacketCodec.DataHeaderSize..].ToArray();altered[0]^=1;
            var conflict=KpcPacketCodec.Data(packet0.CardId,packet0.Side,h,altered);
            try{Check(session.Add(conflict)==RecoveryAdmission.Conflict&&ra.Conflict&&ra.Document is null&&ra.EditedFields is null,"conflicting duplicate revokes recovered entry and edits");}
            finally{CryptographicOperations.ZeroMemory(conflict);CryptographicOperations.ZeroMemory(altered);}
            Reject(()=>session.Write([ra],destination+".kdbx",Password,token));
        }
        finally
        {
            foreach(var p in pa.Concat(pb).Concat(pc))CryptographicOperations.ZeroMemory(p);
            CryptographicOperations.ZeroMemory(data);if(File.Exists(destination))File.Delete(destination);
        }
    }
}
