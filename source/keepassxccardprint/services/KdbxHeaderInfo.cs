using KeePassXC.Kdbx;

namespace KeePassXCCardPrint.Services;

/// <summary>Display names for the settings of the successfully opened database.</summary>
internal sealed record KdbxHeaderInfo(string Cipher, string Kdf)
{
    internal static KdbxHeaderInfo FromSettings(KdbxSettings settings) => new(
        settings.Cipher switch
        {
            CipherAlgorithm.Aes256Cbc => "AES-256",
            CipherAlgorithm.Aes128Cbc => "AES-128",
            CipherAlgorithm.ChaCha20 => "ChaCha20",
            CipherAlgorithm.Twofish256Cbc => "Twofish-256",
            _ => "?"
        },
        settings.Kdf switch
        {
            AesKdf => "AES-KDF",
            Argon2Kdf { Type: Argon2Type.D } => "Argon2d",
            Argon2Kdf { Type: Argon2Type.Id } => "Argon2id",
            _ => "?"
        });
}
