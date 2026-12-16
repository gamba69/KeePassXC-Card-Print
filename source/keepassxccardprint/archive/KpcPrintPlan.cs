using System.Security.Cryptography;
using System.Text;
using KeePassXCCardPrint.Models;
using KeePassXCCardPrint.Rendering;
using QRCoder;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.Archive;

// QR Code Model 2, Byte mode, ECC Q, one segment, versions 1..25.
internal readonly record struct KpcQrProfile(double SideMm, int MaxVersion, int FragmentCapacity, int Density, double MinModuleMm)
{
    private static readonly int[] Capacities = [11,20,32,46,60,74,86,108,130,151,177,203,241,258,292,322,364,394,442,482,509,565,611,661,715];
    internal const int DataOverhead = KpcPacketCodec.Overhead + KpcPacketCodec.DataHeaderSize;
    internal static KpcQrProfile Resolve(double width, double height, double preferredSide = 50, int density=3, double padding=2, double verticalReserve=28)
    {
        KpcLimits.Require(double.IsFinite(width) && double.IsFinite(height) && double.IsFinite(preferredSide) &&
            width is >= 35 and <= 205 && height is >= 45 and <= 292 && preferredSide is >= 30 and <= 50, KpcError.Invalid);
        KpcLimits.Require(double.IsFinite(padding) && padding>=2 && double.IsFinite(verticalReserve) && verticalReserve>=28,KpcError.Invalid);
        double side = Math.Min(preferredSide, Math.Min(width - 2*padding, height - verticalReserve));
        var chosen=QrDensityProfiles.Get(density);
        int version = chosen.MaxVersion;
        while (version > 0 && side / Modules(version) + 1e-10 < chosen.ModuleMm) version--;
        KpcLimits.Require(version > 0 && Capacities[version - 1] > DataOverhead, KpcError.Limit);
        return new(side, version, Math.Min(chosen.PacketBytes, Capacities[version - 1]) - DataOverhead, chosen.Number, chosen.ModuleMm);
    }
    internal static int Modules(int version) => checked(4 * version + 25); // includes 4-module quiet zone
    internal static int VersionForBytes(int length)
    {
        KpcLimits.Require(length > 0 && length <= Capacities[^1], KpcError.Limit);
        for (int i = 0; i < Capacities.Length; i++) if (length <= Capacities[i]) return i + 1;
        throw new KpcException(KpcError.Limit);
    }
}

internal readonly record struct KpcFragmentRange(int Offset, int Length, int Index, int Count);
internal static class KpcFragments
{
    internal static int Count(int length, int capacity)
    {
        KpcLimits.Require(length > 0 && length <= KpcLimits.MaxEnvelope && capacity is > 0 and <= 596, KpcError.Limit);
        int n = 1 + (length - 1) / capacity;
        KpcLimits.Require(n <= ushort.MaxValue, KpcError.Limit);
        return n;
    }
    internal static KpcFragmentRange At(int length, int capacity, int index)
    {
        int n = Count(length, capacity);
        KpcLimits.Require(index >= 0 && index < n);
        int q = length / n, r = length % n;
        return new(checked(index * q + Math.Min(index, r)), q + (index < r ? 1 : 0), index, n);
    }
}

// QR modules are secret data too (even when the packet itself is encrypted).
// Serialize drawing against zeroization; disposed matrices never render as blanks.
internal sealed class KpcPrintedSide : IDisposable
{
    private readonly object _gate = new();
    private byte[]? _modules;
    internal Guid CardId { get; }
    internal KpcSide Side { get; }
    internal KpcDataHeader Header { get; }
    internal int Version { get; }
    internal int ModuleCount => KpcQrProfile.Modules(Version);
    internal double QrSideMm { get; }
    internal double MinModuleMm { get; }
    internal QrCalibrationSpec? Calibration { get; }
    internal string Label { get; private set; }
    internal string[] Captions { get; private set; } = [];
    internal DateTime? ModificationDate { get; private set; }
    internal VaultRecord? HeaderRecord { get; private set; }
    internal bool Anonymized { get; }
    internal string VisualId => ShortId(CardId);
    internal static string ShortId(Guid id) => id.ToString("N")[..8].ToUpperInvariant().Insert(4,"-");

    internal KpcPrintedSide(Guid cardId, KpcSide side, KpcDataHeader header, ReadOnlySpan<byte> fragment,
        KpcQrProfile profile, string label, string[]? captions=null, VaultRecord? headerRecord=null, bool anonymized=false, DateTime? modificationDate=null)
    {
        CardId = cardId; Side = side; Header = header; Label = label; QrSideMm = profile.SideMm; MinModuleMm=profile.MinModuleMm;
        Captions=anonymized?[]:captions??[];
        ModificationDate=anonymized?null:modificationDate;
        HeaderRecord=anonymized?null:headerRecord; Anonymized=anonymized;
        if(anonymized)Label=ShortId(header.RecordId);
        var bytes = KpcPacketCodec.Data(cardId, side, header, fragment);
        try
        {
            Version = KpcQrProfile.VersionForBytes(bytes.Length);
            KpcLimits.Require(Version <= profile.MaxVersion && fragment.Length <= profile.FragmentCapacity &&
                QrSideMm / ModuleCount + 1e-10 >= profile.MinModuleMm, KpcError.Limit);
            using var generator = new QRCodeGenerator();
            using var qr = generator.CreateQrCode(bytes, QRCodeGenerator.ECCLevel.Q);
            StoreMatrix(qr);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    internal KpcPrintedSide(QrCalibrationSpec calibration,string label)
    {
        Calibration=calibration; CardId=Guid.NewGuid(); Side=KpcSide.A;
        Version=calibration.Version; QrSideMm=50; MinModuleMm=QrDensityProfiles.Get(calibration.Density).ModuleMm;
        Label=label;
        using var generator=new QRCodeGenerator();
        var bytes=calibration.CreatePayload();
        try
        {
            using var qr=calibration.Binary?generator.CreateQrCode(bytes,QrPrintPolicy.Correction(calibration.Ecc)):
                generator.CreateQrCode(Encoding.ASCII.GetString(bytes),QrPrintPolicy.Correction(calibration.Ecc));
            StoreMatrix(qr);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    private void StoreMatrix(QRCodeData qr)
    {
        var rows=qr.ModuleMatrix;
        try
        {
            KpcLimits.Require(rows.Count==ModuleCount && rows.All(row=>row.Length==ModuleCount));
            var packed=new byte[(ModuleCount*ModuleCount+7)/8];
            for(int y=0;y<ModuleCount;y++)for(int x=0;x<ModuleCount;x++)
            {
                if(!rows[y][x])continue;
                KpcLimits.Require(x>=4&&y>=4&&x<ModuleCount-4&&y<ModuleCount-4);
                int bit=y*ModuleCount+x;packed[bit/8]|=(byte)(1<<(bit%8));
            }
            _modules=packed;
        }
        finally { foreach(var row in rows)row.SetAll(false); }
    }
    // One callback per horizontal run, avoiding thousands of tiny isolated XPS objects.
    internal void Runs(Action<int,int,int> draw)
    {
        lock (_gate)
        {
            var bytes = _modules ?? throw new ObjectDisposedException(nameof(KpcPrintedSide));
            bool Black(int x,int y) { int i=y*ModuleCount+x; return (bytes[i/8] & (1 << (i%8))) != 0; }
            for (int y = 4; y < ModuleCount-4; y++)
                for (int x = 4; x < ModuleCount-4;)
                {
                    if (!Black(x,y)) { x++; continue; }
                    int start = x++;
                    while (x < ModuleCount-4 && Black(x,y)) x++;
                    draw(start,y,x-start);
                }
        }
    }
    public void Dispose()
    {
        lock (_gate)
        {
            if (_modules is not null) CryptographicOperations.ZeroMemory(_modules);
            _modules = null; Label = ""; Captions=[]; HeaderRecord=null; ModificationDate=null;
        }
    }
}

internal sealed record KpcPrintRequest(Guid EntryId, KpcSelection Selection);
internal sealed record KpcPrintOptions(bool Duplex, bool OneRecordPerCard, bool Anonymize, bool Encrypted,
    double QrSizeMm, KpcSelectionMode Mode, KpcSelectionFlags Flags, IReadOnlyCollection<string> Fields);

// The immutable job owns only rendering matrices and nonsecret identifiers/labels;
// envelopes, packet bytes and derived keys are disposed immediately after use.
// Physical cards retain a single identity throughout preview, PDF and print.
internal sealed class KpcPrintPlan : IDisposable
{
    internal const int MaxSides = 8192;
    private readonly List<PhysicalCard> _cards;
    private readonly KpcPrintedSide[] _sides;
    private readonly object _gate = new();
    private int _leases;
    private bool _closing;
    internal IReadOnlyList<PhysicalCard> Cards => _cards.AsReadOnly();
    internal int SideCount => _sides.Length;
    internal bool Duplex { get; }
    internal KpcQrProfile Profile { get; }
    // Non-secret recipe only, captured before the envelope is disposed. No packet,
    // plaintext, ciphertext, authentication tag, raw hash or recovery key is retained here.
    internal IReadOnlyList<(VaultMetaRevision Revision,VaultMetaPassport Passport)> Recipes { get; private set; }=[];
    internal IReadOnlyDictionary<Guid, byte[]> Verification { get; private set; } = new Dictionary<Guid, byte[]>();
    internal KpcPrintPlan(List<PhysicalCard> cards, KpcPrintedSide[] sides, bool duplex, KpcQrProfile profile)
    { _cards = cards; _sides = sides; Duplex = duplex; Profile = profile; }
    internal IDisposable Borrow()
    {
        lock (_gate) { ObjectDisposedException.ThrowIf(_closing,this); _leases++; return new Lease(this); }
    }
    private sealed class Lease(KpcPrintPlan owner) : IDisposable
    {
        private KpcPrintPlan? _owner=owner;
        public void Dispose() => Interlocked.Exchange(ref _owner,null)?.Release();
    }
    private void Release() { lock (_gate) { _leases--; if (_closing && _leases==0) Clear(); } }
    private void Clear() { foreach(var side in _sides)side.Dispose(); _cards.Clear(); Recipes=[]; Verification = new Dictionary<Guid, byte[]>(); }
    public void Dispose() { lock (_gate) { if(_closing)return;_closing=true;if(_leases==0)Clear(); } }

    internal static KpcPrintPlan Build(ArchiveDatabase source, KpcSourceIdentity identity,
        IReadOnlyList<KpcPrintRequest> requests, KpcPrintOptions options, KpcQrProfile profile,
        KpcEncryptionContext? encryption, CancellationToken token=default, CardAppearance? appearance=null,
        IReadOnlyDictionary<string,FieldRule>? mapping=null,
        ArchiveRevisionCache? revisions=null, KpcVerificationKey? verification=null)
    {
        KpcLimits.Require(options.Encrypted == (encryption is not null) && (!options.Anonymize || options.Encrypted), KpcError.Selection);
        KpcLimits.Require(requests.Count is > 0 and <= MaxSides && requests.Select(r=>r.EntryId).Distinct().Count()==requests.Count,KpcError.Selection);
        using var builder = new Builder(options.Duplex,options.OneRecordPerCard,profile);
        var recipes=new List<(VaultMetaRevision,VaultMetaPassport)>();
        var tags = new Dictionary<Guid, byte[]>();
        foreach (var request in requests)
        {
            token.ThrowIfCancellationRequested();
            KpcRevision Create()=>KpcArchiveCore.Create(source,identity,request.EntryId,request.Selection,encryption,token,verification);
            using var revision = revisions is null ? Create() : revisions.Get(ArchiveRevisionCache.Key(request,profile.FragmentCapacity,identity.RecordId(source,request.EntryId)),Create);
            var (entry,path) = identity.Find(source,request.EntryId,token);
            var heading=ArchiveTemplateStyle.HeaderRecord(source,entry,path,request.Selection,options.Anonymize,revision.RecordId);
            builder.Add(revision,heading.Title,token,ArchiveTemplateStyle.Captions(appearance,options.Anonymize,entry,path,request.Selection,mapping),
                heading,options.Anonymize,ArchiveTemplateStyle.ModificationDate(appearance,options.Anonymize,entry));
            var envelope=KpcEnvelope.Inspect(revision.Bytes);
            var metadata=new VaultMetaRevision(1,identity.DatabaseId,revision.RevisionId,request.EntryId,revision.RecordId,envelope.Encrypted,options.Anonymize);
            var passport=new VaultMetaPassport(1,identity.DatabaseId,revision.RevisionId,(int)request.Selection.Mode,(int)request.Selection.Flags,
                request.Selection.FieldNames?.OrderBy(n=>n,StringComparer.Ordinal).ToArray()??[],1,1,6,22,envelope.RawLength,envelope.CompressedLength,
                envelope.Kdf.MemoryKib,envelope.Kdf.Iterations,envelope.Kdf.Parallelism,Convert.ToHexString(envelope.Salt.Span),
                envelope.Encrypted?Convert.ToHexString(revision.Bytes.Span.Slice(58,12)):"",profile.Density,profile.FragmentCapacity,profile.SideMm);
            recipes.Add((metadata,passport));
            if (revision.Verification is { } tag) tags.Add(revision.RevisionId, tag.ToArray());
        }
        var plan=builder.Finish();plan.Recipes=recipes.AsReadOnly();plan.Verification=tags;return plan;
    }
    internal static string CleanLabel(string value)
    {
        var builder=new System.Text.StringBuilder();
        foreach(var rune in value.EnumerateRunes())
        {
            if(builder.Length>=512)break;
            var category=System.Text.Rune.GetUnicodeCategory(rune);
            builder.Append(category is System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format
                or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator ? " " : rune.ToString());
        }
        return builder.ToString();
    }
    internal sealed class Builder(bool duplex,bool oneRecord,KpcQrProfile profile) : IDisposable
    {
        private readonly List<PhysicalCard> _cards=[];
        private readonly List<KpcPrintedSide> _sides=[];
        private readonly HashSet<Guid> _revisions=[];
        private readonly HashSet<string> _shortIds=new(StringComparer.Ordinal);
        private KpcPrintedSide? _pending;
        private bool _finished;
        internal void Add(KpcRevision revision,string title,CancellationToken token=default,string[]? captions=null,VaultRecord? heading=null,bool anonymized=false,DateTime? modificationDate=null)
        {
            KpcLimits.Require(!_finished && _revisions.Add(revision.RevisionId),KpcError.Identity);
            int length=revision.Bytes.Length;
            KpcLimits.Require(KpcEnvelope.Inspect(revision.Bytes).RevisionId==revision.RevisionId,KpcError.Identity);
            int count=KpcFragments.Count(length,profile.FragmentCapacity);
            KpcLimits.Require(count<=MaxSides-_sides.Count,KpcError.Limit);
            if(_pending is not null && oneRecord && _pending.Header.RecordId!=revision.RecordId)Flush();
            for(int i=0;i<count;i++)
            {
                token.ThrowIfCancellationRequested();
                var range=KpcFragments.At(length,profile.FragmentCapacity,i);
                Guid card; KpcSide face;
                if(_pending is null)
                {
                    do { card=Guid.NewGuid(); } while(!_shortIds.Add(KpcPrintedSide.ShortId(card)));
                    face=KpcSide.A;
                }
                else { card=_pending.CardId;face=KpcSide.B; }
                var header=new KpcDataHeader(revision.RecordId,revision.RevisionId,length,range.Offset,i,count);
                var side=new KpcPrintedSide(card,face,header,revision.Bytes.Span.Slice(range.Offset,range.Length),profile,title,captions,heading,anonymized,modificationDate);
                _sides.Add(side);
                if(_pending is null) { _pending=side;if(!duplex)Flush(); }
                else { _cards.Add(ToCard(_pending,side));_pending=null; }
            }
        }
        private void Flush() { if(_pending is { } front) { _cards.Add(ToCard(front,null));_pending=null; } }
        private static PhysicalCard ToCard(KpcPrintedSide front,KpcPrintedSide? back)
        {
            static CardPart Part(KpcPrintedSide s)=>new(new VaultRecord{Uuid=s.Header.RecordId},[],s.Header.Index+1,s.Header.Count);
            return new PhysicalCard(Part(front),back is null?null:Part(back)){ArchiveFront=front,ArchiveBack=back};
        }
        internal KpcPrintPlan Finish()
        {
            KpcLimits.Require(!_finished && _sides.Count>0);Flush();_finished=true;
            return new KpcPrintPlan(_cards,_sides.ToArray(),duplex,profile);
        }
        public void Dispose(){if(!_finished){foreach(var side in _sides)side.Dispose();_cards.Clear();}_finished=true;}
    }
}
