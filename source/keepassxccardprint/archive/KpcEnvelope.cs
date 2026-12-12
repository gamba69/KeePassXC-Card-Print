using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;

namespace KeePassXCCardPrint.Archive;

internal readonly record struct KpcKdfProfile(int MemoryKib, int Iterations, int Parallelism)
{
    internal static KpcKdfProfile Default => new(64 * 1024, 3, 4);
    internal void Validate()
    {
        // Bound before any Argon allocation. One in-flight derivation per process.
        KpcLimits.Require(Parallelism is >= 1 and <= 16 && Iterations is >= 1 and <= 10 &&
            MemoryKib >= 8 * Parallelism && MemoryKib <= 256 * 1024, KpcError.Limit);
    }
}
internal readonly record struct KpcEnvelopeHeader(Guid RevisionId, int RawLength, int CompressedLength,
    bool Encrypted, KpcKdfProfile Kdf, ReadOnlyMemory<byte> Salt)
{
    internal int HeaderLength => Encrypted ? 70 : 32;
}

// A context may be reused across a print job; the master secret never leaves this
// object. Callers serialize job operations and dispose on cancellation/close.
internal sealed class KpcEncryptionContext : IDisposable
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly SemaphoreSlim KdfGate = new(1, 1);
    private readonly object _gate = new();
    private readonly byte[] _salt;
    private readonly KpcKdfProfile _profile;
    private readonly bool _canEncrypt;
    private byte[]? _master;
    private readonly HashSet<Guid> _usedRevisions = [];
    private KpcEncryptionContext(string password, byte[] salt, KpcKdfProfile profile, bool canEncrypt, CancellationToken token)
    {
        profile.Validate(); KpcLimits.Require(salt.Length == 16);
        _salt = salt.ToArray(); _profile = profile; _canEncrypt = canEncrypt;
        KpcLimits.Require(password.Length is > 0 and <= KpcLimits.MaxPasswordBytes, KpcError.Limit);
        byte[]? pass = null; byte[]? key = null;
        try
        {
            pass = Utf8.GetBytes(password);
            KpcLimits.Require(pass.Length <= KpcLimits.MaxPasswordBytes, KpcError.Limit);
            token.ThrowIfCancellationRequested();
            KdfGate.Wait(token);
            try
            {
                var p = new Argon2Parameters.Builder(Argon2Parameters.Argon2id).WithVersion(Argon2Parameters.Version13)
                    .WithSalt(_salt).WithMemoryAsKB(profile.MemoryKib).WithIterations(profile.Iterations)
                    .WithParallelism(profile.Parallelism).Build();
                var generator = new Argon2BytesGenerator(); generator.Init(p);
                key = new byte[32]; generator.GenerateBytes(pass, key);
                token.ThrowIfCancellationRequested();
            }
            finally { KdfGate.Release(); }
            _master = key; key = null;
        }
        catch (EncoderFallbackException) { throw new KpcException(KpcError.Invalid); }
        finally
        {
            if (pass is not null) CryptographicOperations.ZeroMemory(pass);
            if (key is not null) CryptographicOperations.ZeroMemory(key);
        }
    }
    internal static KpcEncryptionContext New(string password, CancellationToken token = default) =>
        new(password, RandomNumberGenerator.GetBytes(16), KpcKdfProfile.Default, true, token);
    internal static KpcEncryptionContext ForEnvelope(ReadOnlyMemory<byte> envelope, string password, CancellationToken token = default)
    {
        var h = KpcEnvelope.Inspect(envelope);
        KpcLimits.Require(h.Encrypted);
        return new(password, h.Salt.ToArray(), h.Kdf, false, token);
    }
    internal void FillKdf(Span<byte> header)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_master is null, this);
            KpcLimits.Require(_canEncrypt);
            _salt.CopyTo(header[32..48]);
            BinaryPrimitives.WriteUInt32BigEndian(header[48..52], (uint)_profile.MemoryKib);
            BinaryPrimitives.WriteUInt32BigEndian(header[52..56], (uint)_profile.Iterations);
            header[56] = (byte)_profile.Parallelism; header[57] = 0x13;
        }
    }
    internal byte[] Derive(KpcEnvelopeHeader header, bool encrypt)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_master is null, this);
            KpcLimits.Require(header.Encrypted && header.Kdf == _profile && header.Salt.Span.SequenceEqual(_salt), KpcError.Authentication);
            if (encrypt)
            {
                KpcLimits.Require(_canEncrypt && _usedRevisions.Count < KpcLimits.MaxCollection, KpcError.Limit);
                KpcLimits.Require(_usedRevisions.Add(header.RevisionId), KpcError.Identity);
            }
            // RFC 5869 Extract (32 zero bytes), Expand with domain and network-order revision.
            Span<byte> info = stackalloc byte[32];
            "KPC-1/record-key"u8.CopyTo(info);
            header.RevisionId.TryWriteBytes(info[16..], bigEndian: true, out _);
            return HKDF.DeriveKey(HashAlgorithmName.SHA256, _master!, 32, new byte[32], info.ToArray());
        }
    }
    public void Dispose()
    {
        lock (_gate)
        {
            if (_master is not null) CryptographicOperations.ZeroMemory(_master);
            _master = null; _usedRevisions.Clear();
        }
    }
}

internal static class KpcEnvelope
{
    internal const int PlainOverhead = 64, EncryptedOverhead = 118;
    internal static KpcEnvelopeHeader Inspect(ReadOnlyMemory<byte> data)
    {
        KpcLimits.Require(data.Length is >= PlainOverhead and <= KpcLimits.MaxEnvelope, KpcError.Limit);
        var b = data.Span;
        KpcLimits.Require(b[..4].SequenceEqual("KPRE"u8));
        KpcLimits.Require(b[4] == 1 && b[5] == 0 && b[6] == 1 && b[7] <= 1, KpcError.Unsupported);
        bool enc = b[7] == 1;
        int overhead = enc ? EncryptedOverhead : PlainOverhead;
        KpcLimits.Require(b.Length >= overhead);
        uint raw = BinaryPrimitives.ReadUInt32BigEndian(b[24..28]), compressed = BinaryPrimitives.ReadUInt32BigEndian(b[28..32]);
        KpcLimits.Require(raw is > 0 and <= KpcLimits.MaxRaw && compressed > 0 && compressed <= KpcLimits.MaxEnvelope - overhead, KpcError.Limit);
        KpcLimits.Require(b.Length == overhead + (int)compressed);
        Span<byte> hash = stackalloc byte[32]; SHA256.HashData(b[..^32], hash);
        KpcLimits.Require(CryptographicOperations.FixedTimeEquals(hash, b[^32..]), KpcError.Integrity);
        var revision = new Guid(b[8..24], bigEndian: true); KpcLimits.Id(revision);
        KpcKdfProfile kdf = default;
        if (enc)
        {
            KpcLimits.Require(b[57] == 0x13, KpcError.Unsupported);
            uint memory = BinaryPrimitives.ReadUInt32BigEndian(b[48..52]), iterations = BinaryPrimitives.ReadUInt32BigEndian(b[52..56]);
            KpcLimits.Require(memory <= int.MaxValue && iterations <= int.MaxValue, KpcError.Limit);
            kdf = new((int)memory, (int)iterations, b[56]); kdf.Validate();
        }
        return new(revision, (int)raw, (int)compressed, enc, kdf, enc ? data.Slice(32,16) : ReadOnlyMemory<byte>.Empty);
    }
    internal static byte[] Seal(ReadOnlySpan<byte> raw, Guid revision, KpcEncryptionContext? context, CancellationToken token = default)
    {
        KpcLimits.Id(revision); KpcLimits.Require(raw.Length is > 0 and <= KpcLimits.MaxRaw, KpcError.Limit);
        token.ThrowIfCancellationRequested();
        int overhead = context is null ? PlainOverhead : EncryptedOverhead;
        // Cap scratch at the maximum representable container, not at an input-controlled size.
        var compressed = new byte[Math.Min(BrotliEncoder.GetMaxCompressedLength(raw.Length), KpcLimits.MaxEnvelope - overhead)];
        byte[]? output = null, key = null; bool success = false;
        try
        {
            KpcLimits.Require(BrotliEncoder.TryCompress(raw, compressed, out int n, quality: 6, window: 22), KpcError.Limit);
            token.ThrowIfCancellationRequested();
            output = new byte[n + overhead]; var b = output.AsSpan();
            "KPRE"u8.CopyTo(b); b[4] = 1; b[6] = 1; b[7] = (byte)(context is null ? 0 : 1);
            revision.TryWriteBytes(b[8..24], bigEndian: true, out _);
            BinaryPrimitives.WriteUInt32BigEndian(b[24..28], (uint)raw.Length);
            BinaryPrimitives.WriteUInt32BigEndian(b[28..32], (uint)n);
            if (context is null) compressed.AsSpan(0,n).CopyTo(b[32..]);
            else
            {
                context.FillKdf(b); RandomNumberGenerator.Fill(b[58..70]);
                var h = new KpcEnvelopeHeader(revision, raw.Length, n, true, KpcKdfProfile.Default, output.AsMemory(32,16));
                key = context.Derive(h, encrypt: true);
                using var aes = new AesGcm(key,16);
                aes.Encrypt(b[58..70], compressed.AsSpan(0,n), b.Slice(70,n), b.Slice(70+n,16), b[..70]);
            }
            SHA256.HashData(b[..^32], b[^32..]); token.ThrowIfCancellationRequested(); success = true; return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(compressed);
            if (key is not null) CryptographicOperations.ZeroMemory(key);
            if (!success && output is not null) CryptographicOperations.ZeroMemory(output);
        }
    }
    internal static byte[] Open(ReadOnlyMemory<byte> data, KpcEncryptionContext? context, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested(); var h = Inspect(data); var b = data.Span;
        byte[]? key = null, compressed = null, raw = null;
        try
        {
            ReadOnlySpan<byte> input = b.Slice(h.HeaderLength, h.CompressedLength);
            if (h.Encrypted)
            {
                if (context is null) throw new KpcException(KpcError.Authentication);
                key = context.Derive(h, encrypt: false); compressed = new byte[h.CompressedLength];
                try
                {
                    using var aes = new AesGcm(key,16);
                    aes.Decrypt(b[58..70], input, b.Slice(70+h.CompressedLength,16), compressed, b[..70]);
                }
                catch (CryptographicException) { throw new KpcException(KpcError.Authentication); }
                input = compressed;
            }
            token.ThrowIfCancellationRequested();
            // One extra byte distinguishes exact output from a truncated oversized stream.
            raw = new byte[h.RawLength + 1]; using var decoder = new BrotliDecoder();
            var status = decoder.Decompress(input, raw, out int used, out int written);
            KpcLimits.Require(status == OperationStatus.Done && used == input.Length && written == h.RawLength);
            token.ThrowIfCancellationRequested(); return raw.AsSpan(0,written).ToArray();
        }
        finally
        {
            if (key is not null) CryptographicOperations.ZeroMemory(key);
            if (compressed is not null) CryptographicOperations.ZeroMemory(compressed);
            if (raw is not null) CryptographicOperations.ZeroMemory(raw);
        }
    }
}
