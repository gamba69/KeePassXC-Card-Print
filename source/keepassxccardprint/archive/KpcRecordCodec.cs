using System.Formats.Cbor;
using System.Security.Cryptography;
using System.Text;
using KeePassXCCardPrint.Models;

namespace KeePassXCCardPrint.Archive;

// Explicit schema; no reflection, object serializers, floating point or indefinite items.
internal static class KpcRecordCodec
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static void Check(bool condition) => KpcLimits.Require(condition);
    private sealed class W(CancellationToken token)
    {
        internal readonly CborWriter C = new(CborConformanceMode.Canonical);
        private long _bytes;
        private int _items;
        internal void Charge(int bytes)
        {
            token.ThrowIfCancellationRequested();
            _bytes += bytes; _items++;
            KpcLimits.Require(_bytes <= KpcLimits.MaxRaw && _items <= KpcLimits.MaxItems, KpcError.Limit);
        }
        internal void Arr(int n) { Charge(5); C.WriteStartArray(n); }
        internal void End() => C.WriteEndArray();
        internal void I(int v) { Charge(5); C.WriteInt32(v); }
        internal void L(long v) { Charge(9); C.WriteInt64(v); }
        internal void U(ulong v) { Charge(9); C.WriteUInt64(v); }
        internal void B(bool v) { Charge(1); C.WriteBoolean(v); }
        internal void Null() { Charge(1); C.WriteNull(); }
        internal void S(string v) { Charge(checked(5 + Utf8.GetByteCount(v))); C.WriteTextString(v); }
        internal void SN(string? v) { if (v is null) Null(); else S(v); }
        internal void BN(bool? v) { if (v is null) Null(); else B(v.Value); }
        internal void Bytes(ReadOnlyMemory<byte> v) { Charge(checked(5 + v.Length)); C.WriteByteString(v.Span); }
        internal void G(Guid v) { Charge(17); C.WriteByteString(v.ToByteArray(bigEndian: true)); }
        internal void GN(Guid? v) { if (v is null) Null(); else G(v.Value); }
        internal void D(DateTime v) => L(v.Kind == DateTimeKind.Local ? v.ToUniversalTime().Ticks : v.Ticks);
        internal void DN(DateTime? v) { if (v is null) Null(); else D(v.Value); }
        internal void List<T>(IReadOnlyList<T> list, Action<W,T> write)
        {
            KpcLimits.Require(list.Count <= KpcLimits.MaxCollection, KpcError.Limit);
            Arr(list.Count); foreach (var value in list) write(this, value); End();
        }
    }
    private sealed class R(ReadOnlyMemory<byte> bytes, List<byte[]> buffers, CancellationToken token)
    {
        internal readonly CborReader C = new(bytes, CborConformanceMode.Canonical);
        private int _items;
        private void Item() { token.ThrowIfCancellationRequested(); KpcLimits.Require(++_items <= KpcLimits.MaxItems, KpcError.Limit); }
        internal void Arr(int n) { Item(); Check(C.ReadStartArray() == n); }
        internal void End() => C.ReadEndArray();
        internal int I() { Item(); return C.ReadInt32(); }
        internal long L() { Item(); return C.ReadInt64(); }
        internal ulong U() { Item(); return C.ReadUInt64(); }
        internal bool B() { Item(); return C.ReadBoolean(); }
        internal bool IsNull() { if (C.PeekState() != CborReaderState.Null) return false; Item(); C.ReadNull(); return true; }
        internal string S() { Item(); return C.ReadTextString(); }
        internal string? SN() => IsNull() ? null : S();
        internal bool? BN() => IsNull() ? null : B();
        internal ReadOnlyMemory<byte> Bytes() { Item(); var b = C.ReadByteString(); buffers.Add(b); return b; }
        internal Guid G() { Item(); var b = C.ReadByteString(); Check(b.Length == 16); return new Guid(b, bigEndian: true); }
        internal Guid? GN() => IsNull() ? null : G();
        internal DateTime D() => new(L(), DateTimeKind.Utc);
        internal DateTime? DN() => IsNull() ? null : D();
        internal IReadOnlyList<T> List<T>(Func<R,T> read, int max = KpcLimits.MaxCollection)
        {
            Item(); var n = C.ReadStartArray();
            KpcLimits.Require(n is >= 0 && n.Value <= max && n.Value <= C.BytesRemaining && n.Value <= KpcLimits.MaxItems - _items, KpcError.Limit);
            var a = new T[n!.Value]; for (int i = 0; i < a.Length; i++) a[i] = read(this); End(); return Array.AsReadOnly(a);
        }
    }

    internal static byte[] Encode(KpcRecordDocument doc, CancellationToken token = default)
    {
        Validate(doc);
        var w = new W(token);
        try
        {
            w.Charge(1); w.C.WriteStartMap(14);
            var e = doc.Entry;
            w.I(0); w.I(1); w.I(1); w.G(doc.DatabaseId); w.I(2); w.G(e.Uuid); w.I(3); w.G(doc.RecordId);
            w.I(4); w.List(doc.Groups, WriteGroup); w.I(5); w.List(e.Fields, WriteField);
            w.I(6); WriteTimes(w, e.Times); w.I(7); w.S(e.Tags); w.I(8); WriteAutoType(w, e.AutoType);
            w.I(9); w.List(doc.Icons, WriteIcon); w.I(10); w.List(e.Attachments, WriteAttachment);
            w.I(11); w.List(e.History, WriteHistory); w.I(12); WriteProperties(w, e);
            w.I(13); w.Arr(2); w.I((int)doc.Mode); w.I((int)doc.Flags); w.End();
            w.C.WriteEndMap(); return w.C.Encode();
        }
        catch (ArgumentException) { throw new KpcException(KpcError.Invalid); }
        catch (OverflowException) { throw new KpcException(KpcError.Limit); }
        finally { w.C.Reset(); }
    }
    internal static KpcRecordDocument Decode(ReadOnlyMemory<byte> data, CancellationToken token = default)
    {
        KpcLimits.Require(data.Length is > 0 and <= KpcLimits.MaxRaw, KpcError.Limit);
        var buffers = new List<byte[]>();
        bool success = false;
        try
        {
            var r = new R(data, buffers, token); Check(r.C.ReadStartMap() == 14);
            void Key(int k) => Check(r.I() == k);
            Key(0); KpcLimits.Require(r.I() == 1, KpcError.Unsupported);
            Key(1); var database = r.G(); Key(2); var entry = r.G(); Key(3); var record = r.G();
            Key(4); var groups = r.List(ReadGroup, KpcLimits.MaxGroups); Key(5); var fields = r.List(ReadField);
            Key(6); var times = ReadTimes(r); Key(7); var tags = r.S(); Key(8); var auto = ReadAutoType(r);
            Key(9); var icons = r.List(ReadIcon); Key(10); var attachments = r.List(ReadAttachment);
            Key(11); var history = r.List(ReadHistory); Key(12); var props = ReadProperties(r);
            Key(13); r.Arr(2); var mode = (KpcSelectionMode)r.I(); var flags = (KpcSelectionFlags)r.I(); r.End();
            r.C.ReadEndMap(); Check(r.C.BytesRemaining == 0);
            var doc = new KpcRecordDocument(buffers) { DatabaseId = database, RecordId = record, Groups = groups,
                Entry = MakeRecord(entry, fields, times, tags, auto, attachments, history, props), Icons = icons, Mode = mode, Flags = flags };
            Validate(doc); success = true; return doc;
        }
        catch (Exception ex) when (ex is CborContentException or InvalidOperationException or ArgumentException or OverflowException)
        { throw new KpcException(KpcError.Invalid); }
        finally { if (!success) foreach (var b in buffers) CryptographicOperations.ZeroMemory(b); }
    }

    private sealed record Properties(Guid? Parent, int Icon, Guid CustomIcon, IReadOnlyList<ArchiveCustomData> Custom,
        string Foreground, string Background, string Override, bool? Quality, Guid? Previous);
    private static void WriteProperties(W w, ArchiveRecord e)
    {
        w.Arr(9); w.GN(e.ParentGroupUuid); w.I(e.IconId); w.G(e.CustomIconUuid); w.List(e.CustomData, WriteCustomData);
        w.S(e.ForegroundColor); w.S(e.BackgroundColor); w.S(e.OverrideUrl); w.BN(e.QualityCheck); w.GN(e.PreviousParentGroup); w.End();
    }
    private static Properties ReadProperties(R r)
    {
        r.Arr(9); var result = new Properties(r.GN(), r.I(), r.G(), r.List(ReadCustomData), r.S(), r.S(), r.S(), r.BN(), r.GN()); r.End(); return result;
    }
    private static ArchiveRecord MakeRecord(Guid id, IReadOnlyList<ArchiveField> fields, ArchiveTimes times, string tags,
        ArchiveAutoType auto, IReadOnlyList<ArchiveAttachment> attachments, IReadOnlyList<ArchiveRecord> history, Properties p) => new()
    {
        Uuid = id, ParentGroupUuid = p.Parent, IconId = p.Icon, CustomIconUuid = p.CustomIcon, CustomData = p.Custom,
        Times = times, Tags = tags, AutoType = auto, Attachments = attachments, History = history, Fields = fields,
        ForegroundColor = p.Foreground, BackgroundColor = p.Background, OverrideUrl = p.Override, QualityCheck = p.Quality, PreviousParentGroup = p.Previous
    };
    private static void WriteHistory(W w, ArchiveRecord e)
    {
        w.Arr(7); w.G(e.Uuid); w.List(e.Fields, WriteField); WriteTimes(w, e.Times); w.S(e.Tags);
        WriteAutoType(w, e.AutoType); w.List(e.Attachments, WriteAttachment); WriteProperties(w, e); w.End();
    }
    private static ArchiveRecord ReadHistory(R r)
    {
        r.Arr(7); var result = MakeRecord(r.G(), r.List(ReadField), ReadTimes(r), r.S(), ReadAutoType(r), r.List(ReadAttachment), [], ReadProperties(r));
        r.End(); return result;
    }

    internal static void Validate(KpcRecordDocument doc)
    {
        ObjectDisposedException.ThrowIf(doc.IsDisposed, doc);
        KpcLimits.Id(doc.DatabaseId); KpcLimits.Id(doc.RecordId); KpcLimits.Id(doc.Entry.Uuid);
        Check(doc.Mode is KpcSelectionMode.Full or KpcSelectionMode.PrintedFields or KpcSelectionMode.SelectedFields);
        Check((doc.Flags & ~(KpcSelectionFlags.Attachments | KpcSelectionFlags.History | KpcSelectionFlags.CustomIcons)) == 0);
        KpcLimits.Require(doc.Groups.Count is > 0 and <= KpcLimits.MaxGroups, KpcError.Limit);
        var ids = new HashSet<Guid> { doc.Entry.Uuid }; var usedIcons = new HashSet<Guid>();
        var full = doc.Mode == KpcSelectionMode.Full;
        KpcLimits.Require(doc.Entry.Fields.Count <= KpcLimits.MaxCollection && doc.Icons.Count <= KpcLimits.MaxCollection, KpcError.Limit);
        var fields = new HashSet<string>(doc.Entry.Fields.Select(f => f.Name), StringComparer.Ordinal);
        void Icon(Guid id) { if (id != Guid.Empty) { Check(doc.Flags.HasFlag(KpcSelectionFlags.CustomIcons)); usedIcons.Add(id); } }
        Guid? parent = null;
        foreach (var g in doc.Groups)
        {
            Check(g.Uuid != Guid.Empty && ids.Add(g.Uuid) && g.ParentGroupUuid == parent && g.Children.Count == 0);
            Check(full || (g.CustomData.Count == 0 && g.Notes == "" && g.DefaultAutoTypeSequence is null && g.Tags is null));
            parent = g.Uuid; Icon(g.CustomIconUuid);
        }
        void Entry(ArchiveRecord e, bool historical)
        {
            Check(e.Uuid == doc.Entry.Uuid && e.ParentGroupUuid == parent);
            KpcLimits.Require(e.Fields.Count <= KpcLimits.MaxCollection && e.History.Count <= KpcLimits.MaxCollection && e.Attachments.Count <= KpcLimits.MaxCollection, KpcError.Limit);
            var unique = new HashSet<string>(StringComparer.Ordinal);
            foreach (var f in e.Fields) Check(f.SourceType == ArchiveFieldType.String && unique.Add(f.Name) && (full || fields.Contains(f.Name)));
            Check(doc.Flags.HasFlag(KpcSelectionFlags.Attachments) || e.Attachments.Count == 0);
            Check(!historical || e.History.Count == 0);
            Check(doc.Flags.HasFlag(KpcSelectionFlags.History) || e.History.Count == 0);
            Check(full || (e.CustomData.Count == 0 && e.OverrideUrl == "" && e.Tags == "" && !e.AutoType.Enabled &&
                e.AutoType.DataTransferObfuscation == 0 && e.AutoType.DefaultSequence == "" && e.AutoType.Associations.Count == 0));
            Icon(e.CustomIconUuid); foreach (var h in e.History) Entry(h, true);
        }
        Entry(doc.Entry, false);
        Check(doc.Icons.Count == usedIcons.Count && doc.Icons.Select(i => i.Uuid).ToHashSet().SetEquals(usedIcons));
    }

    private static void WriteField(W w, ArchiveField value)
    {
        w.Arr(3);
        w.S(value.Name);
        w.S(value.Value);
        w.B(value.IsProtected);
        w.End();
    }
    private static ArchiveField ReadField(R r)
    {
        r.Arr(3);
        var value = new ArchiveField
        {
            Name = r.S(),
            Value = r.S(),
            IsProtected = r.B(),
        };
        r.End(); return value;
    }

    private static void WriteTimes(W w, ArchiveTimes value)
    {
        w.Arr(7);
        w.D(value.CreationTime);
        w.D(value.LastModificationTime);
        w.D(value.LastAccessTime);
        w.D(value.ExpiryTime);
        w.D(value.LocationChanged);
        w.B(value.Expires);
        w.U(value.UsageCount64);
        w.End();
    }
    private static ArchiveTimes ReadTimes(R r)
    {
        r.Arr(7);
        var value = new ArchiveTimes
        {
            CreationTime = r.D(),
            LastModificationTime = r.D(),
            LastAccessTime = r.D(),
            ExpiryTime = r.D(),
            LocationChanged = r.D(),
            Expires = r.B(),
            UsageCount64 = r.U(),
        };
        r.End(); return value;
    }

    private static void WriteCustomData(W w, ArchiveCustomData value)
    {
        w.Arr(3);
        w.S(value.Key);
        w.S(value.Value);
        w.DN(value.LastModificationTime);
        w.End();
    }
    private static ArchiveCustomData ReadCustomData(R r)
    {
        r.Arr(3);
        var value = new ArchiveCustomData
        {
            Key = r.S(),
            Value = r.S(),
            LastModificationTime = r.DN(),
        };
        r.End(); return value;
    }

    private static void WriteIcon(W w, ArchiveIcon value)
    {
        w.Arr(4);
        w.G(value.Uuid);
        w.S(value.Name);
        w.DN(value.LastModificationTime);
        w.Bytes(value.Data);
        w.End();
    }
    private static ArchiveIcon ReadIcon(R r)
    {
        r.Arr(4);
        var value = new ArchiveIcon
        {
            Uuid = r.G(),
            Name = r.S(),
            LastModificationTime = r.DN(),
            Data = r.Bytes(),
        };
        r.End(); return value;
    }

    private static void WriteAttachment(W w, ArchiveAttachment value)
    {
        w.Arr(3);
        w.S(value.Name);
        w.B(value.IsProtected);
        w.Bytes(value.Data);
        w.End();
    }
    private static ArchiveAttachment ReadAttachment(R r)
    {
        r.Arr(3);
        var value = new ArchiveAttachment
        {
            Name = r.S(),
            IsProtected = r.B(),
            Data = r.Bytes(),
        };
        r.End(); return value;
    }

    private static void WriteAutoTypeAssociation(W w, ArchiveAutoTypeAssociation value)
    {
        w.Arr(2);
        w.S(value.Window);
        w.S(value.Sequence);
        w.End();
    }
    private static ArchiveAutoTypeAssociation ReadAutoTypeAssociation(R r)
    {
        r.Arr(2);
        var value = new ArchiveAutoTypeAssociation
        {
            Window = r.S(),
            Sequence = r.S(),
        };
        r.End(); return value;
    }

    private static void WriteAutoType(W w, ArchiveAutoType value)
    {
        w.Arr(4);
        w.B(value.Enabled);
        w.I(value.DataTransferObfuscation);
        w.S(value.DefaultSequence);
        w.List(value.Associations, WriteAutoTypeAssociation);
        w.End();
    }
    private static ArchiveAutoType ReadAutoType(R r)
    {
        r.Arr(4);
        var value = new ArchiveAutoType
        {
            Enabled = r.B(),
            DataTransferObfuscation = r.I(),
            DefaultSequence = r.S(),
            Associations = r.List(ReadAutoTypeAssociation),
        };
        r.End(); return value;
    }

    private static void WriteGroup(W w, ArchiveGroup value)
    {
        w.Arr(15);
        w.G(value.Uuid);
        w.GN(value.ParentGroupUuid);
        w.I(value.IconId);
        w.G(value.CustomIconUuid);
        WriteTimes(w, value.Times);
        w.List(value.CustomData, WriteCustomData);
        w.S(value.Name);
        w.S(value.Notes);
        w.B(value.IsExpanded);
        w.BN(value.EnableAutoType);
        w.BN(value.EnableSearching);
        w.SN(value.DefaultAutoTypeSequence);
        w.GN(value.LastTopVisibleEntry);
        w.GN(value.PreviousParentGroup);
        w.SN(value.Tags);
        w.End();
    }
    private static ArchiveGroup ReadGroup(R r)
    {
        r.Arr(15);
        var value = new ArchiveGroup
        {
            Uuid = r.G(),
            ParentGroupUuid = r.GN(),
            IconId = r.I(),
            CustomIconUuid = r.G(),
            Times = ReadTimes(r),
            CustomData = r.List(ReadCustomData),
            Name = r.S(),
            Notes = r.S(),
            IsExpanded = r.B(),
            EnableAutoType = r.BN(),
            EnableSearching = r.BN(),
            DefaultAutoTypeSequence = r.SN(),
            LastTopVisibleEntry = r.GN(),
            PreviousParentGroup = r.GN(),
            Tags = r.SN(),
            Children = [],
        };
        r.End(); return value;
    }
}
