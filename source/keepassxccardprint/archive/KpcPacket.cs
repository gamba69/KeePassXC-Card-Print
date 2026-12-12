using System.Buffers.Binary;
using System.Security.Cryptography;

namespace KeePassXCCardPrint.Archive;

internal enum KpcPacketType : byte { Data = 1, Parity = 2, Descriptor = 3, DescriptorParity = 4, Manifest = 5 }
internal enum KpcSide : byte { A = 0, B = 1 }
internal readonly record struct KpcDataHeader(Guid RecordId, Guid RevisionId, int TotalLength, int Offset, int Index, int Count);
internal sealed class KpcPacket : IDisposable
{
    private byte[]? _payload;
    internal KpcPacket(KpcPacketType type, Guid cardId, KpcSide side, byte[] payload)
    { Type = type; CardId = cardId; Side = side; _payload = payload; }
    internal KpcPacketType Type { get; }
    internal Guid CardId { get; }
    internal KpcSide Side { get; }
    internal ReadOnlyMemory<byte> Payload => _payload ?? throw new ObjectDisposedException(nameof(KpcPacket));
    public void Dispose()
    { if (_payload is not null) CryptographicOperations.ZeroMemory(_payload); _payload = null; }
}

// Wire framing is deliberately independent of QR rendering and scanner UI.
// Service packet headers are structurally checked; descriptor CBOR and the actual
// Reed-Solomon semantics will be specified/implemented with the redundancy engine.
internal static class KpcPacketCodec
{
    internal const int Overhead = 64, DataHeaderSize = 44;
    internal static bool HasMagic(ReadOnlySpan<byte> data) => data.StartsWith("KPCARCH\0"u8);
    private static void Check(bool value) => KpcLimits.Require(value);
    private static int U16(ReadOnlySpan<byte> p) => BinaryPrimitives.ReadUInt16BigEndian(p);
    private static uint U32(ReadOnlySpan<byte> p) => BinaryPrimitives.ReadUInt32BigEndian(p);
    private static Guid Id(ReadOnlySpan<byte> b) { var g = new Guid(b[..16], bigEndian: true); KpcLimits.Id(g); return g; }
    private static void Range(uint total, uint offset, int length, int max)
    {
        KpcLimits.Require(total > 0 && total <= max, KpcError.Limit);
        Check(length > 0 && offset < total && (uint)length <= total - offset);
    }
    private static void Fragment(uint total, uint offset, int length, int index, int count, int max)
    {
        Range(total, offset, length, max);
        Check(count > 0 && index < count && (uint)count <= total);
        Check((index == 0) == (offset == 0));
        Check((index == count - 1) == (offset + (uint)length == total));
        // Every other fragment must have at least one byte.
        Check(offset >= (uint)index && total - offset - (uint)length >= (uint)(count - index - 1));
    }
    internal static KpcDataHeader ReadData(ReadOnlySpan<byte> p)
    {
        Check(p.Length > DataHeaderSize);
        var record = Id(p); var revision = Id(p[16..]);
        uint length = U32(p[32..]); uint offset = U32(p[36..]);
        int index = U16(p[40..]), count = U16(p[42..]);
        Fragment(length, offset, p.Length - DataHeaderSize, index, count, KpcLimits.MaxEnvelope);
        Check(length >= KpcEnvelope.PlainOverhead + 1);
        return new(record, revision, (int)length, (int)offset, index, count);
    }
    internal static byte[] Data(Guid card, KpcSide side, KpcDataHeader h, ReadOnlySpan<byte> fragment)
    {
        KpcLimits.Require(fragment.Length is > 0 and <= KpcLimits.MaxPacket - Overhead - DataHeaderSize, KpcError.Limit);
        Check(h.TotalLength > 0 && h.Offset >= 0 && h.Index is >= 0 and <= ushort.MaxValue && h.Count is > 0 and <= ushort.MaxValue);
        var payload = new byte[DataHeaderSize + fragment.Length];
        try
        {
            h.RecordId.TryWriteBytes(payload.AsSpan(0,16), bigEndian: true, out _);
            h.RevisionId.TryWriteBytes(payload.AsSpan(16,16), bigEndian: true, out _);
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(32,4), (uint)h.TotalLength);
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(36,4), (uint)h.Offset);
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(40,2), (ushort)h.Index);
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(42,2), (ushort)h.Count);
            fragment.CopyTo(payload.AsSpan(DataHeaderSize)); return Encode(KpcPacketType.Data, card, side, payload);
        }
        finally { CryptographicOperations.ZeroMemory(payload); }
    }
    private static void Validate(KpcPacketType type, ReadOnlySpan<byte> p)
    {
        switch (type)
        {
            case KpcPacketType.Data: _ = ReadData(p); break;
            case KpcPacketType.Parity:
                Check(p.Length > 75); _ = Id(p); _ = Id(p[16..]);
                KpcLimits.Require(p[64] == 1, KpcError.Unsupported);
                Check(p[65] <= 1 && p[66] is > 0 and < 255 && p[67] >= p[66] && p[67] < 255);
                int width = U16(p[68..]), offset = U16(p[70..]), len = U16(p[72..]);
                Check(len == p.Length - 75 && p[74] <= 255 - p[66]);
                Range((uint)width, (uint)offset, len, KpcLimits.MaxPacket - Overhead); break;
            case KpcPacketType.Descriptor:
            case KpcPacketType.DescriptorParity:
                Check(p.Length > 85); _ = Id(p); _ = Id(p[16..]);
                KpcLimits.Require(p[80] == 1, KpcError.Unsupported);
                uint total = U32(p[64..]), stripeOffset = U32(p[72..]), stripeLen = U32(p[76..]);
                int stripe = U16(p[68..]), stripes = U16(p[70..]), k = p[81], row = p[82], w = U16(p[83..]);
                Check(k > 0 && row < 255 && w == p.Length - 85 && w > 0 && stripeLen <= int.MaxValue);
                Check((type == KpcPacketType.Descriptor) == (row < k));
                Check(stripeLen > (uint)((k - 1) * w) && stripeLen <= (uint)(k * w));
                Fragment(total, stripeOffset, (int)stripeLen, stripe, stripes, KpcLimits.MaxRaw); break;
            case KpcPacketType.Manifest:
                Check(p.Length > 60); _ = Id(p);
                Fragment(U32(p[48..]), U32(p[52..]), p.Length - 60, U16(p[56..]), U16(p[58..]), KpcLimits.MaxRaw); break;
            default: throw new KpcException(KpcError.Unsupported);
        }
    }
    internal static byte[] Encode(KpcPacketType type, Guid card, KpcSide side, ReadOnlySpan<byte> payload)
    {
        KpcLimits.Id(card); Check(side is KpcSide.A or KpcSide.B);
        KpcLimits.Require(payload.Length <= KpcLimits.MaxPacket - Overhead, KpcError.Limit);
        Validate(type, payload);
        var packet = new byte[payload.Length + Overhead]; var b = packet.AsSpan();
        "KPCARCH\0"u8.CopyTo(b); b[8] = 1; b[10] = (byte)type;
        card.TryWriteBytes(b[12..28], bigEndian: true, out _); b[28] = (byte)side;
        BinaryPrimitives.WriteUInt16BigEndian(b[30..32], (ushort)payload.Length);
        payload.CopyTo(b[32..]); SHA256.HashData(b[..^32], b[^32..]); return packet;
    }
    internal static KpcPacket Decode(ReadOnlySpan<byte> data)
    {
        KpcLimits.Require(data.Length is >= Overhead and <= KpcLimits.MaxPacket, KpcError.Limit);
        Check(HasMagic(data));
        KpcLimits.Require(data[8] == 1 && data[9] == 0 && data[11] == 0, KpcError.Unsupported);
        Check(data[29] == 0 && data[28] <= 1 && data.Length == Overhead + U16(data[30..]));
        Span<byte> hash = stackalloc byte[32]; SHA256.HashData(data[..^32], hash);
        KpcLimits.Require(CryptographicOperations.FixedTimeEquals(hash, data[^32..]), KpcError.Integrity);
        var card = Id(data[12..]); var type = (KpcPacketType)data[10]; var payload = data[32..^32];
        Validate(type, payload); return new(type, card, (KpcSide)data[28], payload.ToArray());
    }
}
