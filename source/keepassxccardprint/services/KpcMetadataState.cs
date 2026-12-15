using System.Formats.Cbor;
using System.IO.Compression;
using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using KeePassXCCardPrint.Archive;

namespace KeePassXCCardPrint.Services;

// KPC-META/1 compact snapshot. These are logical objects, not the wire format.
// No secret, payload, ciphertext, raw secret hash or key belongs here.
internal enum KpcPrintEvidence { Unknown, Pdf, Submitted, Confirmed, Rejected, Partial }
internal sealed record KpcOrdinaryState(bool Tracked, int TotalParts, int[] PrintedParts,
    long? LastUtcSeconds, ulong? Count, byte[]? Verification, KpcPrintEvidence Evidence);
internal sealed record KpcStateRecord(Guid EntryUuid, Guid? RecordId, KpcOrdinaryState? Ordinary);
internal sealed record KpcStateProfile(int Density, int Capacity, double QrSideMm,
    int MemoryKib, int Iterations, int Parallelism, string Salt);
internal sealed record KpcStateRevision(Guid Id, Guid EntryUuid, bool Anonymized, int Mode, int Flags,
    string[] Fields, int RawLength, int CompressedLength, KpcStateProfile Profile, string Nonce,
    long? UtcSeconds, byte[]? Verification);
internal sealed record KpcStateFace(Guid RevisionId, int Index, KpcPrintEvidence Evidence);
internal sealed record KpcStateCard(Guid Id, KpcStateFace? A, KpcStateFace? B);
internal sealed record KpcMetadataState(Guid DatabaseId, Guid RootUuid, Guid LastCommit,
    bool Migrated, KpcStateRecord[] Records, KpcStateRevision[] Revisions, KpcStateCard[] Cards)
{
    internal static KpcMetadataState Create(Guid root) => new(Guid.NewGuid(), root, Guid.NewGuid(), false, [], [], []);
}

internal static class KpcMetadataCodec
{
    internal const string Key = "KeePassXCCardPrint/v1/state";
    internal const int MaxEncoded = 1024 * 1024;
    internal const int MaxRaw = 16 * 1024 * 1024;
    internal const int MaxRecords = 50_000;
    internal const int MaxRevisions = 50_000;
    internal const int MaxCards = 100_000;
    private const int MaxNames = 50_000;
    private const int MaxNameBytes = 4096;
    private const int MaxFieldsPerRevision = 4096;
    private const int MaxItems = 2_000_000;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    // The caller line is a compile-time integer, never a path or metadata value.
    // It lets the regression report identify the exact rejected invariant.
    internal static void Require(bool valid, [System.Runtime.CompilerServices.CallerLineNumber] int check = 0,
        [System.Runtime.CompilerServices.CallerMemberName] string member = "")
    {
        if (valid) return;
        var code = $"codec.{member}.{check}";
        var ex = new InvalidDataException("Invalid or unsupported KPC metadata state (" + code + ").");
        ex.Data["KpcMetadataInvariant"] = code;
        throw ex;
    }

    // Full and empty sets have constant-size representations. Sparse sets use
    // sorted integer indexes; dense partial sets use a packed bitmap.
    private static int IntSize(int n) => n < 24 ? 1 : n <= 255 ? 2 : n <= 65535 ? 3 : 5;
    private static bool UseBitmap(int total, int[] parts)
        => IntSize((total + 7) / 8) + (total + 7) / 8 < IntSize(parts.Length) + parts.Sum(IntSize);
    private static void WriteParts(CborWriter w, KpcOrdinaryState o)
    {
        if (o.PrintedParts.Length == o.TotalParts) { w.WriteNull(); return; }
        if (o.PrintedParts.Length == 0) { w.WriteByteString(ReadOnlySpan<byte>.Empty); return; }
        if (UseBitmap(o.TotalParts, o.PrintedParts))
        {
            byte[] bits = new byte[(o.TotalParts + 7) / 8];
            foreach (int part in o.PrintedParts) bits[(part - 1) / 8] |= (byte)(1 << ((part - 1) % 8));
            w.WriteByteString(bits); return;
        }
        w.WriteStartArray(o.PrintedParts.Length);
        foreach (int part in o.PrintedParts) w.WriteInt32(part);
        w.WriteEndArray();
    }
    private static int[] ReadParts(R r, int total)
    {
        Require(total is >= 1 and <= 65535);
        if (r.Null()) { r.ChargeParts(total); return Enumerable.Range(1, total).ToArray(); }
        if (r.C.PeekState() == CborReaderState.ByteString)
        {
            byte[] bits = r.Bytes((total + 7) / 8);
            if (bits.Length == 0) return [];
            Require(bits.Length == (total + 7) / 8);
            if (total % 8 != 0) Require((bits[^1] >> (total % 8)) == 0);
            int count = bits.Sum(b => System.Numerics.BitOperations.PopCount((uint)b));
            r.ChargeParts(count);
            return Enumerable.Range(1, total).Where(p => (bits[(p - 1) / 8] & (1 << ((p - 1) % 8))) != 0).ToArray();
        }
        return r.List(total, () => r.I(), r.ChargeParts);
    }

    internal static string Encode(KpcMetadataState state, CancellationToken ct = default)
    {
        byte[] raw = EncodeRaw(state, ct);
        // Fixed prefix is uncompressed CBOR length, not a secret-derived digest.
        int maxCompressed = (MaxEncoded / 4) * 3 - 4;
        byte[] compressed = new byte[Math.Min(BrotliEncoder.GetMaxCompressedLength(raw.Length), maxCompressed) + 4];
        BinaryPrimitives.WriteInt32BigEndian(compressed, raw.Length);
        ct.ThrowIfCancellationRequested();
        // Metadata profile is independent of the archive QR Brotli profile.
        Require(BrotliEncoder.TryCompress(raw, compressed.AsSpan(4), out int written, quality: 6, window: 22));
        string value = Convert.ToBase64String(compressed.AsSpan(0, written + 4));
        Require(value.Length <= MaxEncoded);
        return value;
    }

    internal static KpcMetadataState Decode(string value, Guid expectedRoot, CancellationToken ct = default)
    {
        Require(value.Length is > 0 and <= MaxEncoded && value.Length % 4 == 0);
        byte[] encoded;
        try { encoded = Convert.FromBase64String(value); }
        catch (FormatException) { throw new InvalidDataException("Invalid KPC metadata Base64."); }
        Require(encoded.Length > 4 && Convert.ToBase64String(encoded) == value);
        int size = BinaryPrimitives.ReadInt32BigEndian(encoded);
        Require(size is > 0 and <= MaxRaw);
        ct.ThrowIfCancellationRequested();
        var raw = new byte[size];
        using var decoder = new BrotliDecoder();
        var status = decoder.Decompress(encoded.AsSpan(4), raw, out int consumed, out int written);
        Require(status == OperationStatus.Done && consumed == encoded.Length - 4 && written == size);
        try
        {
            var state = DecodeRaw(raw, ct);
            Require(state.RootUuid == expectedRoot);
            // Enforce the single canonical logical representation, including table
            // order, minimal part encoding, no unused entries, no trailing CBOR.
            Require(raw.AsSpan().SequenceEqual(EncodeRaw(state, ct)));
            return state;
        }
        catch (Exception e) when (e is CborContentException or InvalidOperationException or ArgumentException or OverflowException or IndexOutOfRangeException)
        { throw new InvalidDataException("Invalid KPC metadata CBOR."); }
    }

    internal static byte[] EncodeRaw(KpcMetadataState s, CancellationToken ct = default)
    {
        Validate(s, ct);
        // Only stable ordering is used. References are snapshot-local dense indexes.
        var records = s.Records.OrderBy(x => x.EntryUuid).ToArray();
        var revisions = s.Revisions.OrderBy(x => x.Id).ToArray();
        var cards = s.Cards.OrderBy(x => x.Id).ToArray();
        var recordIds = records.Select((x, i) => (x.EntryUuid, i)).ToDictionary(x => x.EntryUuid, x => x.i);
        var revisionIds = revisions.Select((x, i) => (x.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var names = revisions.SelectMany(x => x.Fields).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        Require(names.Length <= MaxNames);
        var nameIds = names.Select((x, i) => (x, i)).ToDictionary(x => x.x, x => x.i, StringComparer.Ordinal);
        // Profile ordering follows the first occurrence in the sorted revision table.
        var profiles = revisions.Select(x => x.Profile).Distinct().ToArray();
        var profileIds = profiles.Select((x, i) => (x, i)).ToDictionary(x => x.x, x => x.i);
        var w = new CborWriter(CborConformanceMode.Canonical);
        void I(int v) => w.WriteInt32(v);
        void G(Guid v) => w.WriteByteString(v.ToByteArray(bigEndian: true));
        void Time(long? v) { if (v is long n) w.WriteInt64(n); else w.WriteNull(); }
        void Verify(byte[]? v) { if (v is null) w.WriteNull(); else w.WriteByteString(v); }
        void Bound() { ct.ThrowIfCancellationRequested(); Require(w.BytesWritten <= MaxRaw); }
        void Face(KpcStateFace f)
        {
            w.WriteStartArray(3); I(revisionIds[f.RevisionId]); I(f.Index); I((int)f.Evidence); w.WriteEndArray();
        }
        w.WriteStartArray(10); I(1); G(s.DatabaseId); G(s.RootUuid); G(s.LastCommit); w.WriteBoolean(s.Migrated);
        w.WriteStartArray(names.Length);
        foreach (string n in names) { w.WriteTextString(n); Bound(); }
        w.WriteEndArray();
        w.WriteStartArray(profiles.Length);
        foreach (var p in profiles)
        {
            w.WriteStartArray(4); I(p.Density); I(p.Capacity);
            // Preserve exact IEEE-754 bits, without a variable-precision CBOR float.
            w.WriteUInt64(BitConverter.DoubleToUInt64Bits(p.QrSideMm));
            if (p.Salt.Length == 0) w.WriteNull();
            else
            {
                w.WriteStartArray(4); I(p.MemoryKib); I(p.Iterations); I(p.Parallelism);
                w.WriteByteString(Convert.FromHexString(p.Salt)); w.WriteEndArray();
            }
            w.WriteEndArray(); Bound();
        }
        w.WriteEndArray();
        w.WriteStartArray(records.Length);
        foreach (var r in records)
        {
            w.WriteStartArray(r.RecordId.HasValue && r.Ordinary is not null ? 3 : 2); G(r.EntryUuid);
            if (r.RecordId is Guid recordId) G(recordId);
            if (r.Ordinary is { } o)
            {
                w.WriteStartArray(6); I((o.Tracked ? 1 : 0) | ((int)o.Evidence << 1)); I(o.TotalParts); WriteParts(w, o);
                Time(o.LastUtcSeconds); if (o.Count is ulong count) w.WriteUInt64(count); else w.WriteNull(); Verify(o.Verification);
                w.WriteEndArray();
            }
            w.WriteEndArray(); Bound();
        }
        w.WriteEndArray();
        w.WriteStartArray(revisions.Length);
        foreach (var r in revisions)
        {
            w.WriteStartArray(10); G(r.Id); I(recordIds[r.EntryUuid]); I((r.Anonymized ? 1 : 0) | (r.Mode << 1) | (r.Flags << 3));
            w.WriteStartArray(r.Fields.Length); foreach (string n in r.Fields) I(nameIds[n]); w.WriteEndArray();
            I(r.RawLength); I(r.CompressedLength); I(profileIds[r.Profile]);
            if (r.Nonce.Length == 0) w.WriteNull(); else w.WriteByteString(Convert.FromHexString(r.Nonce));
            Time(r.UtcSeconds); Verify(r.Verification); w.WriteEndArray(); Bound();
        }
        w.WriteEndArray();
        w.WriteStartArray(cards.Length);
        foreach (var c in cards)
        {
            w.WriteStartArray(c.B is null ? 2 : 3); G(c.Id); if (c.A is { } a) Face(a); else w.WriteNull(); if (c.B is { } b) Face(b);
            w.WriteEndArray(); Bound();
        }
        w.WriteEndArray(); w.WriteEndArray(); Bound();
        return w.Encode();
    }

    private sealed class R(byte[] raw, CancellationToken token)
    {
        internal readonly CborReader C = new(raw, CborConformanceMode.Canonical);
        private int _items;
        private long _expanded;
        internal void ChargeParts(int n) { _expanded += 4L * n; Require(_expanded <= MaxRaw); }
        internal void Item() { token.ThrowIfCancellationRequested(); Require(++_items <= MaxItems); }
        internal int I() { Item(); return C.ReadInt32(); }
        internal ulong U() { Item(); return C.ReadUInt64(); }
        internal long? Time() { if (Null()) return null; Item(); return C.ReadInt64(); }
        internal bool B() { Item(); return C.ReadBoolean(); }
        internal bool Null() { if (C.PeekState() != CborReaderState.Null) return false; Item(); C.ReadNull(); return true; }
        internal byte[] Bytes(int max) { Item(); byte[] b = C.ReadByteString(); Require(b.Length <= max); return b; }
        internal byte[]? Verify() => Null() ? null : Bytes(32);
        internal Guid G() { var b = Bytes(16); Require(b.Length == 16); return new Guid(b, bigEndian: true); }
        internal string S() { Item(); string s = C.ReadTextString(); Require(Utf8.GetByteCount(s) <= MaxNameBytes); return s; }
        internal int Start(int max) { Item(); int? n = C.ReadStartArray(); Require(n.HasValue && n.Value >= 0 && n.Value <= max && n.Value <= C.BytesRemaining); return n!.Value; }
        internal void Arr(int n) => Require(Start(n) == n);
        internal void End() => C.ReadEndArray();
        internal T[] List<T>(int max, Func<T> read, Action<int>? charge = null)
        {
            int n = Start(max); charge?.Invoke(n); var a = new T[n]; for (int i = 0; i < n; i++) a[i] = read(); End(); return a;
        }
        internal T Ref<T>(T[] a) { int i = I(); Require(i >= 0 && i < a.Length); return a[i]; }
        internal string NameRef(string[] a) { string name = Ref(a); _expanded += Utf8.GetByteCount(name) + 5L; Require(_expanded <= MaxRaw); return name; }
    }

    private static KpcMetadataState DecodeRaw(byte[] raw, CancellationToken ct)
    {
        var r = new R(raw, ct); r.Arr(10); Require(r.I() == 1);
        Guid db = r.G(), root = r.G(), commit = r.G(); bool migrated = r.B();
        string[] names = r.List(MaxNames, r.S);
        var profiles = r.List(MaxRevisions, () =>
        {
            r.Arr(4); int density = r.I(), cap = r.I(); double mm = BitConverter.UInt64BitsToDouble(r.U());
            int memory = 0, iterations = 0, lanes = 0; string salt = "";
            if (!r.Null()) { r.Arr(4); memory = r.I(); iterations = r.I(); lanes = r.I(); salt = Convert.ToHexString(r.Bytes(16)); r.End(); }
            r.End(); return new KpcStateProfile(density, cap, mm, memory, iterations, lanes, salt);
        });
        var records = r.List(MaxRecords, () =>
        {
            int n = r.Start(3); Require(n is 2 or 3); Guid entry = r.G(); Guid? id = null; KpcOrdinaryState? ordinary = null;
            if (r.C.PeekState() == CborReaderState.ByteString) id = r.G();
            else Require(n == 2);
            if (n == 3 || id is null)
            {
                r.Arr(6); int flags = r.I(); Require(flags >= 0 && flags <= 11); int total = r.I(); var parts = ReadParts(r, total);
                long? utc = r.Time(); ulong? count = r.Null() ? null : r.U();
                ordinary = new((flags & 1) != 0, total, parts, utc, count, r.Verify(), (KpcPrintEvidence)(flags >> 1)); r.End();
            }
            r.End(); return new KpcStateRecord(entry, id, ordinary);
        });
        var revisions = r.List(MaxRevisions, () =>
        {
            r.Arr(10); Guid id = r.G(), entry = r.Ref(records).EntryUuid; int flags = r.I(); Require(flags is >= 0 and <= 63);
            var fields = r.List(MaxFieldsPerRevision, () => r.NameRef(names));
            int rawLength = r.I(), compressedLength = r.I(); var profile = r.Ref(profiles);
            string nonce = r.Null() ? "" : Convert.ToHexString(r.Bytes(12)); long? utc = r.Time(); var verification = r.Verify(); r.End();
            return new KpcStateRevision(id, entry, (flags & 1) != 0, (flags >> 1) & 3, flags >> 3, fields, rawLength, compressedLength, profile, nonce, utc, verification);
        });
        KpcStateFace Face() { r.Arr(3); var f = new KpcStateFace(r.Ref(revisions).Id, r.I(), (KpcPrintEvidence)r.I()); r.End(); return f; }
        var cards = r.List(MaxCards, () =>
        {
            int n = r.Start(3); Require(n is 2 or 3); Guid id = r.G(); var a = r.Null() ? null : Face(); var b = n == 3 ? Face() : null; r.End(); return new KpcStateCard(id, a, b);
        });
        r.End(); Require(r.C.BytesRemaining == 0);
        return new(db, root, commit, migrated, records, revisions, cards);
    }

    private static void Validate(KpcMetadataState s, CancellationToken ct)
    {
        Require(s.DatabaseId != Guid.Empty && s.RootUuid != Guid.Empty && s.LastCommit != Guid.Empty);
        Require(s.Records.Length <= MaxRecords && s.Revisions.Length <= MaxRevisions && s.Cards.Length <= MaxCards);
        var entries = new HashSet<Guid>(); var recordIds = new HashSet<Guid>(); var archivedEntries = new HashSet<Guid>();
        long budget = 0;
        void Charge(long n) { ct.ThrowIfCancellationRequested(); budget += n; Require(budget <= MaxRaw); }
        static bool TimeValid(long? n) => n is null || n is >= -62135596800L and <= 253402300799L;
        static bool VerificationValid(byte[]? b) => b is null || b.Length == 32;
        static bool EvidenceValid(KpcPrintEvidence e) => (int)e is >= 0 and <= 5;
        foreach (var r in s.Records)
        {
            Charge(r.RecordId.HasValue ? 36 : 19); Require(r.EntryUuid != Guid.Empty && entries.Add(r.EntryUuid) && (r.RecordId.HasValue || r.Ordinary is not null));
            if (r.RecordId is Guid id) Require(id != Guid.Empty && recordIds.Add(id) && archivedEntries.Add(r.EntryUuid));
            if (r.Ordinary is not { } o) continue;
            Require(o.TotalParts is >= 1 and <= 65535 && o.PrintedParts.Length <= o.TotalParts && TimeValid(o.LastUtcSeconds) && VerificationValid(o.Verification) && EvidenceValid(o.Evidence));
            int previous = 0;
            foreach (int p in o.PrintedParts) { Require(p > previous && p <= o.TotalParts); previous = p; }
            // Bound expanded part arrays as well as on-wire size (all-parts is tiny).
            Charge(64L + o.PrintedParts.Length * 4L);
        }
        var revisions = new Dictionary<Guid, (KpcStateRevision Revision, int Count)>();
        long expected = 0;
        foreach (var r in s.Revisions)
        {
            Charge(120); Require(r.Id != Guid.Empty && archivedEntries.Contains(r.EntryUuid) && r.Mode is >= 0 and <= 2 && r.Flags is >= 0 and <= 7 && r.Fields.Length <= MaxFieldsPerRevision);
            Require((r.Mode == 0 ? r.Fields.Length == 0 : r.Fields.Length > 0) && r.Fields.Distinct(StringComparer.Ordinal).Count() == r.Fields.Length);
            foreach (string name in r.Fields) { int len = Utf8.GetByteCount(name); Require(len <= MaxNameBytes); Charge(len + 5L); }
            var p = r.Profile; bool encrypted = p.Salt.Length != 0;
            Require(!r.Anonymized || encrypted); Require(TimeValid(r.UtcSeconds) && VerificationValid(r.Verification));
            Require(p.Density is >= 1 and <= 5 && p.Capacity is > 0 and <= 596 && double.IsFinite(p.QrSideMm) && p.QrSideMm is > 0 and <= 50);
            Require(p.Capacity <= QrDensityProfiles.Get(p.Density).PacketBytes - 108);
            if (encrypted)
            {
                Require(p.Salt.Length == 32 && r.Nonce.Length == 24 && IsUpperHex(p.Salt) && IsUpperHex(r.Nonce));
                Require(p.MemoryKib >= 8L * p.Parallelism && p.MemoryKib <= 256 * 1024 && p.Iterations is >= 1 and <= 10 && p.Parallelism is >= 1 and <= 16);
            }
            else Require(p.MemoryKib == 0 && p.Iterations == 0 && p.Parallelism == 0 && r.Nonce.Length == 0);
            Require(r.RawLength is > 0 and <= KpcLimits.MaxRaw && r.CompressedLength > 0 && r.CompressedLength <= KpcLimits.MaxEnvelope - (encrypted ? 118 : 64));
            int total = r.CompressedLength + (encrypted ? 118 : 64);
            int count = KpcFragments.Count(total, p.Capacity); expected += count;
            Require(expected <= 2L * s.Cards.Length && revisions.TryAdd(r.Id, (r, count)));
        }
        var cardIds = new HashSet<Guid>(); var faces = new HashSet<(Guid, int)>();
        void Face(KpcStateFace f)
        {
            Require(revisions.ContainsKey(f.RevisionId) && EvidenceValid(f.Evidence));
            var (rev, count) = revisions[f.RevisionId];
            Require(f.Index >= 0 && f.Index < count && faces.Add((f.RevisionId, f.Index)));
            var p = rev.Profile;
            int total = rev.CompressedLength + (p.Salt.Length != 0 ? 118 : 64);
            int length = KpcFragments.At(total, p.Capacity, f.Index).Length;
            int version = KpcQrProfile.VersionForBytes(108 + length);
            Require(p.QrSideMm / KpcQrProfile.Modules(version) + 1e-10 >= QrDensityProfiles.Get(p.Density).ModuleMm);
        }
        foreach (var c in s.Cards)
        {
            Charge(40); Require(c.Id != Guid.Empty && cardIds.Add(c.Id) && (c.A is not null || c.B is not null)); if (c.A is { } a) Face(a); if (c.B is { } b) Face(b);
        }
        Require(faces.Count == expected);
    }
    private static bool IsUpperHex(string v) => v.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');
}
