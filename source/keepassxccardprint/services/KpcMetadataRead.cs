using KeePassXC.Kdbx;

namespace KeePassXCCardPrint.Services;

// A read-only projection; unknown, legacy and malformed states are never empty.
internal sealed record KpcMetadataRead(string? Encoded, KpcMetadataState? State, bool Unavailable)
{
    internal static KpcMetadataRead Absent { get; } = new(null, null, false);
    internal static KpcMetadataRead Capture(Guid root, IEnumerable<CustomDataItem> items)
    {
        try
        {
            string? value = KpcMetadataStateCandidate.ReadValue(root, items);
            return value is null ? Absent : new(value, KpcMetadataCodec.Decode(value, root), false);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or InvalidOperationException)
        { return new(null, null, true); }
    }
}
