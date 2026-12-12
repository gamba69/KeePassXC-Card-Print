using System.Buffers.Binary;
using System.Security.Cryptography;
using KeePassXC.Kdbx;
using KeePassXCCardPrint.Archive;
using KeePassXCCardPrint.Models;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.Testing;

internal static class KpcCoreTests
{
    private const string VectorPassword = "SYNTHETIC_kpc_vector";
    private const string FixturePassword = "SYNTHETIC_kpc_fixture";
    private const string RecoveryPassword = "SYNTHETIC_kpc_recovered";
    private static Guid Id(int n) => Guid.Parse("00112233-4455-4677-8899-aabbccddee" + n.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
    private static void Check(bool ok, string label) => TechnologyTests.Require(ok, "KPC-1: " + label);
    private static void Reject(Action action, KpcError? code = null)
    {
        try { action(); }
        catch (KpcException ex) { Check(code is null || ex.Code == code, "expected rejection category"); return; }
        throw new InvalidDataException("KPC-1: invalid input accepted");
    }
    private static byte[] Changed(byte[] bytes, int i, bool rehash = false)
    {
        var b = bytes.ToArray(); b[i] ^= 1;
        if (rehash) Rehash(b); return b;
    }
    private static void Rehash(byte[] b) => SHA256.HashData(b.AsSpan(0,b.Length-32), b.AsSpan(b.Length-32));
    internal static string Run(string folder, CancellationToken token)
    {
        var report = new List<string>();
        void Case(string label, Action action)
        {
            token.ThrowIfCancellationRequested();
            try { action(); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Writer codes and issue labels are structural and contain no field values,
                // paths or credentials. Do not discard them or expose raw library messages.
                string detail = ex switch
                {
                    KdbxArchiveWriteException write => write.Code + (write.Issues.Count == 0 ? "" : " [" + string.Join(", ", write.Issues) + "]"),
                    KpcException kpc => kpc.Message,
                    _ => ex.GetType().Name
                };
                throw new InvalidDataException("KPC-1/" + label + ": " + detail);
            }
            report.Add("[PASS] kpc1/" + label);
        }
        Case("independent deterministic CBOR vector", VectorsCbor);
        Case("independent Brotli/Argon2id/HKDF/GCM vectors", () => VectorsEnvelope(token));
        Case("independent packet bytes and UUID endianness", VectorsPacket);
        Case("CBOR truncations, nonminimal integers, duplicate and unknown keys", MalformedCbor);
        Case("envelope truncations, SHA mutations and resource bounds", MalformedEnvelope);
        Case("authenticated header, ciphertext and tag tampering", () => Authentication(token));
        Case("all packet byte mutations, truncated and oversized packets", MalformedPacket);
        Case("DATA boundary conditions and randomized fragments", () => DataBoundaries(token));
        Case("service packet framing and row/stripe validation", ServicePackets);
        Case("seeded hostile input decoder fuzz (3000 trials)", () => Fuzz(token));
        Case("exact field selection, history, optional binaries and ownership", () => Selection(token));
        Case("identity binding, clone isolation and revisions", () => Identities(token));
        Case("encrypted job reuse, independent open, cancellation and disposal", () => Job(token));
        var work = Path.Combine(folder, "kpc-core-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(work);
        try
        {
            Case("KDBX to protected envelope to new independently opened KDBX", () => RoundTrip(work, token));
            Case("entry custom-data timestamp preserved and incompatible export refused", () => IncompatibleExport(work, 0, token));
            Case("group custom-data timestamp preserved and incompatible export refused", () => IncompatibleExport(work, 1, token));
            Case("history custom-data timestamp preserved and incompatible export refused", () => IncompatibleExport(work, 2, token));
            Case("subsecond entry timestamp preserved and incompatible export refused", () => IncompatibleExport(work, 3, token));
        }
        finally { Directory.Delete(work, recursive: true); }
        return string.Join("\n", report);
    }
    private static void VectorsCbor()
    {
        using var doc = KpcRecordCodec.Decode(Raw);
        Check(doc.DatabaseId == Id(1) && doc.Entry.Uuid == Id(2) && doc.RecordId == Id(3) && doc.Groups.Single().Uuid == Id(4), "wire UUIDs");
        Check(doc.Entry.Fields[0].Value == "e\u0301\0中" && doc.Entry.Fields[0].IsProtected && doc.Entry.Fields[1].Value == "" && !doc.Entry.Fields[1].IsProtected, "Unicode, NUL, case and empty field");
        Check(KpcRecordCodec.Encode(doc).AsSpan().SequenceEqual(Raw), "canonical bytes equal independent vector");
    }
    private static void VectorsEnvelope(CancellationToken token)
    {
        var h = KpcEnvelope.Inspect(Plain);
        Check(!h.Encrypted && h.RevisionId == Id(5) && h.RawLength == Raw.Length, "plain envelope header");
        Check(KpcEnvelope.Open(Plain, null, token).AsSpan().SequenceEqual(Raw), "independent Brotli stream");
        using var context = KpcEncryptionContext.ForEnvelope(Encrypted, VectorPassword, token);
        Check(KpcEnvelope.Open(Encrypted, context, token).AsSpan().SequenceEqual(Raw), "independent Argon2id/HKDF/GCM decryption");
        using var doc = KpcArchiveCore.Open(Encrypted, Id(3), Id(5), context, token);
        Check(doc.RecordId == Id(3), "cross-layer identity");
        Reject(() => KpcArchiveCore.Open(Encrypted, Id(2), Id(5), context, token).Dispose(), KpcError.Identity);
        Reject(() => KpcArchiveCore.Open(Encrypted, Id(3), Id(4), context, token).Dispose(), KpcError.Identity);
    }
    private static void VectorsPacket()
    {
        using var packet = KpcPacketCodec.Decode(Packet);
        Check(packet.Type == KpcPacketType.Data && packet.CardId == Id(6) && packet.Side == KpcSide.B, "packet identity and side");
        var h = KpcPacketCodec.ReadData(packet.Payload.Span);
        Check(h.RecordId == Id(3) && h.RevisionId == Id(5) && h.TotalLength == Encrypted.Length && h.Count == 1 && h.Index == 0, "DATA header");
        Check(packet.Payload.Span[44..].SequenceEqual(Encrypted), "exact binary payload");
        Check(KpcPacketCodec.Data(Id(6), KpcSide.B, h, Encrypted).AsSpan().SequenceEqual(Packet), "production writer equals independent packet");
        var borrowed = packet.Payload; packet.Dispose(); Check(borrowed.Span.IndexOfAnyExcept((byte)0) < 0, "packet buffer cleared");
    }
    private static void MalformedCbor()
    {
        for (int i = 0; i < Raw.Length; i++) { int n = i; Reject(() => KpcRecordCodec.Decode(Raw.AsMemory(0,n)).Dispose()); }
        Reject(() => KpcRecordCodec.Decode(Raw.Append((byte)0).ToArray()).Dispose());
        // Non-minimal encoding of version 1; duplicate/wrong map keys; unsupported schema.
        Reject(() => KpcRecordCodec.Decode(new byte[] { Raw[0], Raw[1], 0x18, 1 }.Concat(Raw.Skip(3)).ToArray()).Dispose());
        Reject(() => KpcRecordCodec.Decode(Changed(Raw,3)).Dispose());
        Reject(() => KpcRecordCodec.Decode(Changed(Raw,2)).Dispose(), KpcError.Unsupported);
        // Claim a huge group array with too little input. Reject before allocating it.
        var groups = Raw.Take(58).Concat(new byte[] { 0x9a, 0x7f, 0xff, 0xff, 0xff }).ToArray();
        Reject(() => KpcRecordCodec.Decode(groups).Dispose());
        Reject(() => KpcRecordCodec.Decode(new byte[] { 0xbf, 0xff }).Dispose());
    }
    private static void MalformedEnvelope()
    {
        foreach (var bytes in new[] { Plain, Encrypted })
        {
            for (int i = 0; i < bytes.Length; i++) { int n = i; Reject(() => KpcEnvelope.Inspect(bytes.AsMemory(0,n))); }
            for (int i = 0; i < bytes.Length; i++) { int n = i; Reject(() => KpcEnvelope.Inspect(Changed(bytes,n))); }
            Reject(() => KpcEnvelope.Inspect(bytes.Append((byte)0).ToArray()));
        }
        var huge = Plain.ToArray(); BinaryPrimitives.WriteUInt32BigEndian(huge.AsSpan(24,4), uint.MaxValue); Rehash(huge);
        Reject(() => KpcEnvelope.Inspect(huge), KpcError.Limit);
        var cost = Encrypted.ToArray(); BinaryPrimitives.WriteUInt32BigEndian(cost.AsSpan(48,4), uint.MaxValue); Rehash(cost);
        Reject(() => KpcEnvelope.Inspect(cost), KpcError.Limit);
        var wrongLength = Changed(Plain,27,true); Reject(() => KpcEnvelope.Open(wrongLength,null));
        // Trailing compressed bytes with valid outer length and digest are forbidden.
        var trailing = new byte[Plain.Length + 1]; Plain.AsSpan(0,Plain.Length-32).CopyTo(trailing);
        BinaryPrimitives.WriteUInt32BigEndian(trailing.AsSpan(28,4), (uint)(Plain.Length - 64 + 1)); Rehash(trailing);
        Reject(() => KpcEnvelope.Open(trailing,null));
    }
    private static void Authentication(CancellationToken token)
    {
        using var valid = KpcEncryptionContext.ForEnvelope(Encrypted,VectorPassword,token);
        using var wrong = KpcEncryptionContext.ForEnvelope(Encrypted, "SYNTHETIC_kpc_wrong", token);
        Reject(() => KpcEnvelope.Open(Encrypted,null), KpcError.Authentication);
        Reject(() => KpcEnvelope.Open(Encrypted,wrong), KpcError.Authentication);
        // Recompute outer SHA so these cases actually reach context and AEAD validation.
        foreach (int i in new[] { 8, 27, 32, 55, 58, 69, 70, 80, Encrypted.Length-33 })
            Reject(() => KpcEnvelope.Open(Changed(Encrypted,i,true),valid), KpcError.Authentication);
        Reject(() => KpcEnvelope.Seal(Raw,Id(5),valid)); // imported context cannot encrypt
    }
    private static void MalformedPacket()
    {
        for (int i = 0; i < Packet.Length; i++) { int n = i; Reject(() => KpcPacketCodec.Decode(Packet.AsSpan(0,n)).Dispose()); Reject(() => KpcPacketCodec.Decode(Changed(Packet,n)).Dispose()); }
        Reject(() => KpcPacketCodec.Decode(new byte[KpcLimits.MaxPacket+1]).Dispose(), KpcError.Limit);
        Reject(() => KpcPacketCodec.Decode(Changed(Packet,8,true)).Dispose(), KpcError.Unsupported);
        Reject(() => KpcPacketCodec.Decode(Changed(Packet,9,true)).Dispose(), KpcError.Unsupported);
        Reject(() => KpcPacketCodec.Decode(Changed(Packet,11,true)).Dispose(), KpcError.Unsupported);
        Reject(() => KpcPacketCodec.Decode(Changed(Packet,29,true)).Dispose());
        Reject(() => KpcPacketCodec.Decode(Changed(Packet,75,true)).Dispose());
    }
    private static void DataBoundaries(CancellationToken token)
    {
        var random = new Random(120500); var bytes = new byte[596]; random.NextBytes(bytes);
        for (int i = 0; i < 1000; i++)
        {
            token.ThrowIfCancellationRequested(); int n = random.Next(1,597);
            var h = new KpcDataHeader(Id(3),Id(5),n+70,70,1,2);
            var wire = KpcPacketCodec.Data(Id(6),KpcSide.A,h,bytes.AsSpan(0,n));
            using var p = KpcPacketCodec.Decode(wire);
            Check(KpcPacketCodec.ReadData(p.Payload.Span) == h && p.Payload.Span[44..].SequenceEqual(bytes.AsSpan(0,n)), "random DATA range");
        }
        var good = new KpcDataHeader(Id(3),Id(5),100,0,0,1);
        foreach (var bad in new[] { good with { Offset = -1 }, good with { Index = 1 }, good with { Count = 0 }, good with { TotalLength = 99 }, good with { RecordId = Guid.Empty }, good with { Count = 65536 }, good with { TotalLength = int.MaxValue }, good with { Count = 2 } })
            Reject(() => KpcPacketCodec.Data(Id(6),KpcSide.A,bad,new byte[100]));
        Reject(() => KpcPacketCodec.Data(Id(6),(KpcSide)2,good,new byte[100]));
    }
    private static void ServicePackets()
    {
        byte[] Base(int length) { var p = new byte[length]; Id(1).TryWriteBytes(p.AsSpan(0,16),true,out _); Id(2).TryWriteBytes(p.AsSpan(16,16),true,out _); return p; }
        void Accept(KpcPacketType type, byte[] payload) { using var p = KpcPacketCodec.Decode(KpcPacketCodec.Encode(type,Id(6),KpcSide.A,payload)); Check(p.Payload.Span.SequenceEqual(payload), "service packet round-trip"); }
        var parity = Base(79); parity[64]=1; parity[65]=1; parity[66]=3; parity[67]=3; parity[69]=4; parity[73]=4; parity[74]=1;
        Accept(KpcPacketType.Parity,parity);
        foreach(int at in new[] {64,65,66,67,71,73})
        { var bad = parity.ToArray(); bad[at] = 255; Reject(() => KpcPacketCodec.Encode(KpcPacketType.Parity,Id(6),KpcSide.A,bad)); }
        var descriptor = Base(89); descriptor[67]=4; descriptor[71]=1; descriptor[79]=4; descriptor[80]=1; descriptor[81]=1; descriptor[84]=4;
        Accept(KpcPacketType.Descriptor,descriptor); descriptor[82]=1; Accept(KpcPacketType.DescriptorParity,descriptor);
        Reject(() => KpcPacketCodec.Encode(KpcPacketType.Descriptor,Id(6),KpcSide.A,descriptor));
        var manifest = Base(64); manifest[51]=4; manifest[59]=1; Accept(KpcPacketType.Manifest,manifest);
        manifest[55]=1; Reject(() => KpcPacketCodec.Encode(KpcPacketType.Manifest,Id(6),KpcSide.A,manifest));
    }
    private static void Fuzz(CancellationToken token)
    {
        var random = new Random(120501);
        for (int i=0;i<1000;i++)
        {
            token.ThrowIfCancellationRequested(); var b = new byte[random.Next(1,512)]; random.NextBytes(b);
            try { using var d=KpcRecordCodec.Decode(b); _=KpcRecordCodec.Encode(d); } catch(KpcException) { }
            try { _=KpcEnvelope.Inspect(b); } catch(KpcException) { }
            if (b.Length>=64) { "KPCARCH\0"u8.CopyTo(b); b[8]=1; b[9]=0; b[11]=0; Rehash(b); }
            try { using var p=KpcPacketCodec.Decode(b); } catch(KpcException) { }
        }
    }
    private static KdbxDatabase Fixture()
    {
        var db = KdbxDatabase.Create(FixturePassword);
        var stamp = new DateTime(2024,2,3,4,5,6,DateTimeKind.Utc);
        Times T() => new() { CreationTime=stamp, LastModificationTime=stamp, LastAccessTime=stamp, ExpiryTime=stamp, LocationChanged=stamp, UsageCount64=ulong.MaxValue-1 };
        db.RootGroup.Times=T(); var group = new Group { Name="A/B", Times=T(), Notes="group note" }; db.RootGroup.AddGroup(group);
        var entry=new Entry { Title="Fixture", UserName="fixture-user", Password=FixturePassword, Times=T() };
        entry.Strings["Extra"]=new EntryString { Value="e\u0301中", Protected=true }; entry.Strings["extra"]=new EntryString {Value="",Protected=false};
        entry.Strings["otp"]=new EntryString { Value="otpauth://totp/Fixture?secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", Protected=true };
        entry.Strings["KPEX_PASSKEY_CREDENTIAL_ID"]=new EntryString { Value="AQID", Protected=true }; entry.Strings.Remove("Notes");
        entry.Binaries.Add(new EntryBinary {Name="file.bin",Data=[0,255,1],IsProtected=true});
        // KDBX 4.1 supports timestamps on database metadata custom data, not
        // custom data attached to an entry/group/history. The successful fixture
        // must be representable; incompatible values are exercised separately.
        entry.CustomData.Add(new CustomDataItem { Key="fixture",Value="data" });
        entry.AutoType=new AutoType { Enabled=true,DefaultSequence="{USERNAME}{TAB}{PASSWORD}",Associations=[new AutoTypeAssociation {Window="Fixture",Sequence="{USERNAME}"}] };
        var icon = new CustomIcon { Uuid=Id(7), Name="Fixture icon", Data=[1,2,3],LastModificationTime=stamp }; db.Metadata.CustomIcons.Add(icon); entry.CustomIconUuid=icon.Uuid;
        var old=new Entry { Uuid=entry.Uuid,Title="Old",Times=T() }; old.Binaries.Add(new EntryBinary {Name="old.bin",Data=[9],IsProtected=false}); entry.History.Add(old);
        group.AddEntry(entry); group.AddEntry(new Entry {Title="Unrelated",Times=T()});
        return db;
    }
    private static ArchiveRecord EntryOf(ArchiveDatabase source) => source.Root.Children.OfType<ArchiveGroup>().Single().Children.OfType<ArchiveRecord>().First();
    private static readonly KpcSelection All = new(KpcSelectionMode.Full,KpcSelectionFlags.Attachments|KpcSelectionFlags.History|KpcSelectionFlags.CustomIcons);
    private static void Selection(CancellationToken token)
    {
        using var db=Fixture(); using var source=KdbxArchiveCapture.Capture(db); using var id=KpcSourceIdentity.New(source); var entry=EntryOf(source);
        using var selected=KpcRecordSelection.Select(source,id,entry.Uuid,new(),token);
        Check(selected.Entry.Fields.Count==entry.Fields.Count && selected.Entry.Attachments.Count==0 && selected.Entry.History.Count==0 && selected.Icons.Count==0 && selected.Entry.CustomIconUuid==Guid.Empty, "defaults exclude binary options");
        using var full=KpcRecordSelection.Select(source,id,entry.Uuid,All,token);
        var raw=KpcRecordCodec.Encode(full,token); using var decoded=KpcRecordCodec.Decode(raw,token);
        Check(KpcRecordCodec.Encode(decoded,token).AsSpan().SequenceEqual(raw), "full canonical round-trip");
        Check(decoded.Entry.Fields.Any(f=>f.Name=="Extra"&&f.IsProtected) && decoded.Entry.Fields.Any(f=>f.Name=="extra"&&f.Value=="") && !decoded.Entry.Fields.Any(f=>f.Name=="Notes"), "case, protection, absent field");
        Check(decoded.Groups.Count==2 && decoded.Groups.All(g=>g.Children.Count==0) && decoded.Entry.Times.UsageCount64==ulong.MaxValue-1 && decoded.Entry.History.Single().Attachments.Single().Data.Span.SequenceEqual(new byte[]{9}), "hierarchy, unsigned times and historical binary");
        var borrowed=decoded.Entry.Attachments.Single().Data; decoded.Dispose(); Check(borrowed.Span.IndexOfAnyExcept((byte)0)<0 && entry.Attachments[0].Data.Span[1]==255, "decoded owner clears only own data");
        foreach(var mode in new[]{KpcSelectionMode.PrintedFields,KpcSelectionMode.SelectedFields})
        {
            using var partial=KpcRecordSelection.Select(source,id,entry.Uuid,new(mode,KpcSelectionFlags.History,["Extra"]),token);
            Check(partial.Entry.Fields.Count==1 && partial.Entry.Fields[0].Name=="Extra" && partial.Entry.History.Single().Fields.Count==0 && partial.Entry.CustomData.Count==0 && !partial.Entry.AutoType.Enabled && partial.Groups[1].Notes=="", "exact partial selection and no hidden field leakage");
            using var reread=KpcRecordCodec.Decode(KpcRecordCodec.Encode(partial,token),token); Check(reread.Mode==mode,"mode round-trip");
        }
        Reject(()=>KpcRecordSelection.Select(source,id,entry.Uuid,new(KpcSelectionMode.SelectedFields,0,["EXTRA"]),token).Dispose(),KpcError.Selection);
        Reject(()=>KpcRecordSelection.Select(source,id,entry.Uuid,new(KpcSelectionMode.SelectedFields,0,["Extra","Extra"]),token).Dispose(),KpcError.Selection);
    }
    private static void Identities(CancellationToken token)
    {
        using var db=Fixture(); using var source=KdbxArchiveCapture.Capture(db); using var clone=KdbxArchiveCapture.Capture(db);
        using var id=KpcSourceIdentity.New(source); using var other=KpcSourceIdentity.New(clone); var entry=EntryOf(source);
        using var a=KpcArchiveCore.Create(source,id,entry.Uuid,new(),null,token); using var b=KpcArchiveCore.Create(source,id,entry.Uuid,new(),null,token);
        Check(a.RecordId==b.RecordId&&a.RevisionId!=b.RevisionId&&id.DatabaseId!=other.DatabaseId,"record stable, revision fresh, clone isolated");
        Reject(()=>KpcArchiveCore.Create(clone,id,entry.Uuid,new(),null,token).Dispose(),KpcError.Identity);
        using var confirmed=KpcSourceIdentity.BindConfirmed(clone,id.DatabaseId,id.RootUuid,id.ExportConfirmedMapping());
        using var c=KpcArchiveCore.Create(clone,confirmed,entry.Uuid,new(),null,token); Check(c.RecordId==a.RecordId,"explicit confirmed mapping");
        Reject(()=>KpcSourceIdentity.BindConfirmed(clone,id.DatabaseId,Guid.NewGuid(),id.ExportConfirmedMapping()).Dispose(),KpcError.Identity);
    }
    private static void Job(CancellationToken token)
    {
        using var context=KpcEncryptionContext.New(FixturePassword,token);
        var a=KpcEnvelope.Seal(Raw,Id(5),context,token); var b=KpcEnvelope.Seal(Raw,Id(6),context,token);
        Check(KpcEnvelope.Inspect(a).Salt.Span.SequenceEqual(KpcEnvelope.Inspect(b).Salt.Span) && !a.AsSpan(58,12).SequenceEqual(b.AsSpan(58,12)), "job salt reused, nonce fresh");
        Reject(()=>KpcEnvelope.Seal(Raw,Id(5),context,token),KpcError.Identity);
        using var read=KpcEncryptionContext.ForEnvelope(a,FixturePassword,token);
        Check(KpcEnvelope.Open(b,read,token).AsSpan().SequenceEqual(Raw),"one derivation opens multiple job revisions");
        using var canceled=new CancellationTokenSource(); canceled.Cancel();
        try { _=KpcEnvelope.Open(a,read,canceled.Token); throw new InvalidDataException("Cancellation ignored"); } catch(OperationCanceledException) { }
        context.Dispose(); try { _=KpcEnvelope.Seal(Raw,Id(4),context,token); throw new InvalidDataException("Disposed context used"); } catch(ObjectDisposedException) { }
    }
    private static void RoundTrip(string work,CancellationToken token)
    {
        using var db=Fixture(); using var source=KdbxArchiveCapture.Capture(db); using var id=KpcSourceIdentity.New(source); var entry=EntryOf(source);
        using var context=KpcEncryptionContext.New(FixturePassword,token); using var revision=KpcArchiveCore.Create(source,id,entry.Uuid,All,context,token);
        using var read=KpcEncryptionContext.ForEnvelope(revision.Bytes,FixturePassword,token); using var doc=KpcArchiveCore.Open(revision.Bytes,revision.RecordId,revision.RevisionId,read,token);
        var target=Path.Combine(work,"recovered.kdbx"); KpcRecoveryProjection.WriteSingle(doc,target,RecoveryPassword,token);
        using var reopened=KdbxDatabase.OpenWithPassword(target,RecoveryPassword,ct:token); using var recovered=KdbxArchiveCapture.Capture(reopened);
        var restored=EntryOf(recovered); Check(recovered.Root.Children.OfType<ArchiveGroup>().Single().Children.Count==1 && restored.Uuid==entry.Uuid && restored.Fields.Count==entry.Fields.Count && restored.History.Count==1,"selected record only, hierarchy, UUID and history");
        using var confirmed=KpcSourceIdentity.BindConfirmed(recovered,id.DatabaseId,id.RootUuid,id.ExportConfirmedMapping());
        using var restoredDoc=KpcRecordSelection.Select(recovered,confirmed,entry.Uuid,All,token);
        Check(KpcRecordCodec.Encode(restoredDoc,token).AsSpan().SequenceEqual(KpcRecordCodec.Encode(doc,token)),"reopened archive has identical represented record bytes");
        Check(restored.CustomData.Single().Key == "fixture" && restored.CustomData.Single().Value == "data" && restored.CustomData.Single().LastModificationTime is null,
            "valid entry custom data survives recovery without an invented timestamp");
        Check(recovered.Metadata.CustomIcons.Single().LastModificationTime == source.Metadata.CustomIcons.Single().LastModificationTime,
            "supported custom icon timestamp survives recovery");
    }

    private static void IncompatibleExport(string work, int kind, CancellationToken token)
    {
        using var db = Fixture();
        var group = db.RootGroup.Groups.Single();
        var entry = group.Entries.First();
        var stamp = new DateTime(2024, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        var dated = new CustomDataItem { Key = "synthetic-dated", Value = "data", LastModificationTime = stamp };
        switch (kind)
        {
            case 0: entry.CustomData.Add(dated); break;
            case 1: group.CustomData.Add(dated); break;
            case 2: entry.History.Single().CustomData.Add(dated); break;
            case 3: entry.Times.LastModificationTime = stamp.AddTicks(1); break;
            default: throw new ArgumentOutOfRangeException(nameof(kind));
        }
        using var source = KdbxArchiveCapture.Capture(db);
        using var identity = KpcSourceIdentity.New(source);
        using var revision = KpcArchiveCore.Create(source, identity, entry.Uuid, All, null, token);
        using var doc = KpcArchiveCore.Open(revision.Bytes, revision.RecordId, revision.RevisionId, null, token);
        DateTime? preserved = kind switch
        {
            0 => doc.Entry.CustomData.Single(c => c.Key == dated.Key).LastModificationTime,
            1 => doc.Groups[^1].CustomData.Single(c => c.Key == dated.Key).LastModificationTime,
            2 => doc.Entry.History.Single().CustomData.Single(c => c.Key == dated.Key).LastModificationTime,
            3 => doc.Entry.Times.LastModificationTime,
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        Check(preserved == (kind == 3 ? stamp.AddTicks(1) : stamp), "archive retains unsupported timestamp exactly");
        string target = Path.Combine(work, "incompatible-" + kind + ".kdbx");
        string[] before = Directory.GetFileSystemEntries(work).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        bool refused = false;
        try { KpcRecoveryProjection.WriteSingle(doc, target, RecoveryPassword, token); }
        catch (KdbxArchiveWriteException ex)
        {
            Check(ex.Code == "IncompatibleFormat" && ex.Issues.Contains(kind == 3 ? "Time.PrecisionRequiresV3" : "Xml.CustomDataTimeUnsupported"),
                "specific compatibility refusal, not unrelated failure");
            refused = true;
        }
        Check(refused && !File.Exists(target), "incompatible recovery did not create output");
        Check(before.SequenceEqual(Directory.GetFileSystemEntries(work).OrderBy(x => x, StringComparer.Ordinal)),
            "incompatible recovery left no staging artifacts");
    }
    private static readonly byte[] Raw = Convert.FromHexString(
        "AE0001015000112233445546778899AABBCCDDEE01025000112233445546778899AABBCCDDEE02035000112233445546" +
        "778899AABBCCDDEE0304818F5000112233445546778899AABBCCDDEE04F6005000000000000000000000000000000000" +
        "870000000000F4008064526F6F7460F5F6F6F6F6F6F6058283655469746C656765CC8100E4B8ADF583657469746C6560" +
        "F406870000000000F40007600884F500608009800A800B800C895000112233445546778899AABBCCDDEE040050000000" +
        "0000000000000000000000000080606060F6F60D820000");
    private static readonly byte[] Plain = Convert.FromHexString(
        "4B5052450100010000112233445546778899AABBCCDDEE05000000D7000000981BD600008CD4484D73BBFFBBF9CFAE21" +
        "1468A0BD78FB5838A68E4D894F90404F30C0BB5476EB7F45416C01268957092590671268383738004F35F02CA2C9C605" +
        "7FA771E7A188DE8E48C7397BFA00421A6449566CB559F7F192F79DA4503455EB76554614302ED144D10323494A8711F6" +
        "73087F9ADBE2900CF8EE61AB5D2D904343EB3C3A7864A82DD7F2ADD08ADB62C0A6751CE767EA0100C553044AB07CD7A0" +
        "123651557824BDE21A76E3BF64D7DCE17F7628B1FAF4A03F");
    private static readonly byte[] Encrypted = Convert.FromHexString(
        "4B5052450100010100112233445546778899AABBCCDDEE05000000D700000098000102030405060708090A0B0C0D0E0F" +
        "00000020000000030413000102030405060708090A0BF2F93E5FF9392AA707EAC680737B021350E224B1904CCFF36FE7" +
        "D79F23F1B14BD442C417623DDB853DA2E59F61203BBD4D1DFC6240F200D79479DDD96ACF2CA9FAEBC72AF999A533E23B" +
        "84B63C1387F3E858D180B41FFD320C8DDFCA0C9142286AB9EC75903980F6870173B01703CD1E7B788FF161E4C2B16521" +
        "4B44AECA98BA98D1490B6DB015A74B8F8EB472E202B9E2FB18836A251CF9F5B33B57647F96BBD6154AC4B13966AFFE27" +
        "D04C819373C4D72FF075517E02E5124247E4B93357CEE27DC9094321861B");
    private static readonly byte[] Packet = Convert.FromHexString(
        "4B504341524348000100010000112233445546778899AABBCCDDEE060100013A00112233445546778899AABBCCDDEE03" +
        "00112233445546778899AABBCCDDEE050000010E00000000000000014B5052450100010100112233445546778899AABB" +
        "CCDDEE05000000D700000098000102030405060708090A0B0C0D0E0F0000002000000003041300010203040506070809" +
        "0A0BF2F93E5FF9392AA707EAC680737B021350E224B1904CCFF36FE7D79F23F1B14BD442C417623DDB853DA2E59F6120" +
        "3BBD4D1DFC6240F200D79479DDD96ACF2CA9FAEBC72AF999A533E23B84B63C1387F3E858D180B41FFD320C8DDFCA0C91" +
        "42286AB9EC75903980F6870173B01703CD1E7B788FF161E4C2B165214B44AECA98BA98D1490B6DB015A74B8F8EB472E2" +
        "02B9E2FB18836A251CF9F5B33B57647F96BBD6154AC4B13966AFFE27D04C819373C4D72FF075517E02E5124247E4B933" +
        "57CEE27DC9094321861BA1C978BACFBB178155488F8230CC510E0505D26702E25CD19838E372113D2311");
}
