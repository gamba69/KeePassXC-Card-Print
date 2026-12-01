using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;

namespace KeePassXCCardPrint.Testing;

// Temporary stage-0 interoperability probe. NOT a production database repair API.
// Only invoked for newly generated password-only synthetic fixtures after round-trip.
internal static class FixtureKdbxHeader
{
    private static readonly byte[] LegacyId = Convert.FromHexString("9E298B196DB44830BDA557F0F7CA20C7");
    private static readonly byte[] StandardId = Convert.FromHexString("9E298B1956DB4773B23DFC3EC6F0A1E6");
    private static readonly byte[] EndMarker = [13, 10, 13, 10];
    private static void Check(bool ok, string detail) => TechnologyTests.Require(ok, "KDBX interoperability: " + detail);

    internal static void Normalize(string path, string fixturePassword)
    {
        Check(new FileInfo(path).Length is >= 128 and <= 16 * 1024 * 1024, "fixture size");
        var file = File.ReadAllBytes(path);
        Check(file.AsSpan(0, 12).SequenceEqual(Convert.FromHexString("03D9A29A67FB4BB501000400")), "KDBX 4.1 signature");
        int pos = 12, endLengthOffset = -1, endLength = -1, uuidOffset = -1;
        byte[]? master = null, salt = null;
        uint parallel = 0, version = 0;
        ulong memory = 0, iterations = 0;
        var seen = new HashSet<byte>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            Check(pos <= file.Length - 5 && pos < 65536, "outer header boundary");
            byte id = file[pos++]; int sizeOffset = pos;
            int length = ReadLength(file, ref pos, file.Length);
            int end = pos + length;
            Check(seen.Add(id), "duplicate header field");
            if (id == 4) { Check(length == 32, "master seed length"); master = file.AsSpan(pos, length).ToArray(); }
            if (id == 11)
            {
                Check(length >= 3 && BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(pos, 2)) == 0x0100, "variant dictionary version");
                int cursor = pos + 2;
                while (true)
                {
                    Check(cursor < end, "variant terminator");
                    byte type = file[cursor++];
                    if (type == 0) { Check(cursor == end, "variant trailing data"); break; }
                    int keyLength = ReadLength(file, ref cursor, end);
                    Check(keyLength is > 0 and <= 16, "variant name size");
                    string key = Encoding.ASCII.GetString(file, cursor, keyLength); cursor += keyLength;
                    int valueLength = ReadLength(file, ref cursor, end);
                    Check(keys.Add(key), "duplicate KDF parameter");
                    var value = file.AsSpan(cursor, valueLength);
                    switch (key)
                    {
                        case "$UUID":
                            Check(type == 0x42 && valueLength == 16 && (value.SequenceEqual(LegacyId) || value.SequenceEqual(StandardId)), "unexpected KDF identifier"); uuidOffset = cursor; break;
                        case "S": Check(type == 0x42 && valueLength == 32, "KDF salt"); salt = value.ToArray(); break;
                        case "P": Check(type == 4 && valueLength == 4, "KDF parallelism type"); parallel = BinaryPrimitives.ReadUInt32LittleEndian(value); break;
                        case "V": Check(type == 4 && valueLength == 4, "KDF version type"); version = BinaryPrimitives.ReadUInt32LittleEndian(value); break;
                        case "M": Check(type == 5 && valueLength == 8, "KDF memory type"); memory = BinaryPrimitives.ReadUInt64LittleEndian(value); break;
                        case "I": Check(type == 5 && valueLength == 8, "KDF iteration type"); iterations = BinaryPrimitives.ReadUInt64LittleEndian(value); break;
                        default: throw new InvalidDataException("Unexpected synthetic KDF parameter.");
                    }
                    cursor += valueLength;
                }
            }
            if (id == 0)
            {
                Check(length == 0 || (length == 4 && file.AsSpan(pos, length).SequenceEqual(EndMarker)), "outer end marker");
                endLengthOffset = sizeOffset; endLength = length; pos = end; break;
            }
            pos = end;
        }
        Check(master is not null && salt is not null && uuidOffset >= 0 && keys.Count == 6, "missing mandatory parameters");
        // Strict limits for the exact pinned writer's synthetic profile, not arbitrary vaults.
        Check(version == 19 && memory == 64UL * 1024 * 1024 && iterations == 2 && parallel == 2, "unexpected synthetic KDF profile");
        Check(pos <= file.Length - 64, "header authenticators");
        Check(CryptographicOperations.FixedTimeEquals(SHA256.HashData(file.AsSpan(0, pos)), file.AsSpan(pos, 32)), "original header SHA-256");
        var passwordBytes = Encoding.UTF8.GetBytes(fixturePassword);
        var component = SHA256.HashData(passwordBytes);
        var composite = SHA256.HashData(component);
        var transformed = new byte[32]; var material = new byte[65]; var keyed = new byte[72];
        byte[]? baseKey = null, headerKey = null;
        try
        {
            var generator = new Argon2BytesGenerator();
            generator.Init(new Argon2Parameters.Builder(Argon2Parameters.Argon2id).WithVersion(Argon2Parameters.Version13)
                .WithSalt(salt!).WithMemoryAsKB((int)(memory / 1024)).WithIterations((int)iterations).WithParallelism((int)parallel).Build());
            generator.GenerateBytes(composite, transformed);
            master!.CopyTo(material, 0); transformed.CopyTo(material, 32); material[64] = 1;
            baseKey = SHA512.HashData(material); baseKey.CopyTo(keyed, 8); keyed.AsSpan(0, 8).Fill(255);
            headerKey = SHA512.HashData(keyed);
            Check(CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(headerKey, file.AsSpan(0, pos)), file.AsSpan(pos + 32, 32)), "original header HMAC");
            // Verify the unchanged encrypted stream independently, including terminal block.
            int block = pos + 64; ulong index = 0;
            while (true)
            {
                Check(block <= file.Length - 36, "block header");
                int len = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(block + 32, 4));
                Check(len >= 0 && len <= file.Length - block - 36, "block length");
                BinaryPrimitives.WriteUInt64LittleEndian(keyed, index);
                var blockKey = SHA512.HashData(keyed);
                try
                {
                    using var mac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, blockKey);
                    mac.AppendData(keyed.AsSpan(0, 8)); mac.AppendData(file.AsSpan(block + 32, 4 + len));
                    Check(CryptographicOperations.FixedTimeEquals(mac.GetHashAndReset(), file.AsSpan(block, 32)), "encrypted block HMAC");
                }
                finally { CryptographicOperations.ZeroMemory(blockKey); }
                block += 36 + len; index++;
                if (len == 0) { Check(block == file.Length, "trailing data"); break; }
            }
            int delta = 4 - endLength;
            var header = new byte[pos + delta]; file.AsSpan(0, pos).CopyTo(header);
            StandardId.CopyTo(header, uuidOffset);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(endLengthOffset, 4), 4);
            EndMarker.CopyTo(header, endLengthOffset + 4);
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    output.Write(header); output.Write(SHA256.HashData(header)); output.Write(HMACSHA256.HashData(headerKey, header));
                    output.Write(file.AsSpan(pos + 64)); output.Flush(true);
                }
                File.Move(temporary, path, true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes); CryptographicOperations.ZeroMemory(component);
            CryptographicOperations.ZeroMemory(composite); CryptographicOperations.ZeroMemory(transformed);
            CryptographicOperations.ZeroMemory(material); CryptographicOperations.ZeroMemory(keyed);
            if (baseKey is not null) CryptographicOperations.ZeroMemory(baseKey);
            if (headerKey is not null) CryptographicOperations.ZeroMemory(headerKey);
        }
    }

    private static int ReadLength(byte[] bytes, ref int cursor, int limit)
    {
        Check(cursor <= limit - 4, "length prefix");
        int length = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(cursor, 4)); cursor += 4;
        Check(length >= 0 && length <= limit - cursor, "field length"); return length;
    }
}
