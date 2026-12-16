using System.Security.Cryptography;
using KeePassXCCardPrint.Models;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.Archive;

internal sealed class KpcRevision(Guid recordId, Guid revisionId, byte[] bytes, byte[]? verification = null) : IDisposable
{
    private byte[]? _bytes = bytes;
    internal Guid RecordId { get; } = recordId;
    internal Guid RevisionId { get; } = revisionId;
    internal byte[]? Verification { get; } = verification;
    internal ReadOnlyMemory<byte> Bytes => _bytes ?? throw new ObjectDisposedException(nameof(KpcRevision));
    public void Dispose()
    { if (_bytes is not null) CryptographicOperations.ZeroMemory(_bytes); _bytes = null; }
}

internal static class KpcArchiveCore
{
    internal static KpcRevision Create(ArchiveDatabase source, KpcSourceIdentity identity, Guid entry,
        KpcSelection selection, KpcEncryptionContext? context = null, CancellationToken token = default,
        KpcVerificationKey? verification = null)
    {
        using var doc = KpcRecordSelection.Select(source, identity, entry, selection, token);
        var raw = KpcRecordCodec.Encode(doc, token);
        try
        {
            var revision = Guid.NewGuid();
            byte[]? tag = null;
            try { tag = verification?.Archive(identity.DatabaseId, entry, revision, raw); }
            catch (CryptographicException) { } // verification unavailable, not a printing failure
            return new(doc.RecordId, revision, KpcEnvelope.Seal(raw, revision, context, token), tag);
        }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }
    internal static KpcRecordDocument Open(ReadOnlyMemory<byte> envelope, Guid recordId, Guid revisionId,
        KpcEncryptionContext? context = null, CancellationToken token = default)
    {
        KpcLimits.Id(recordId); KpcLimits.Id(revisionId);
        KpcLimits.Require(KpcEnvelope.Inspect(envelope).RevisionId == revisionId, KpcError.Identity);
        var raw = KpcEnvelope.Open(envelope, context, token);
        try
        {
            var doc = KpcRecordCodec.Decode(raw, token);
            if (doc.RecordId == recordId) return doc;
            doc.Dispose(); throw new KpcException(KpcError.Identity);
        }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }
}
