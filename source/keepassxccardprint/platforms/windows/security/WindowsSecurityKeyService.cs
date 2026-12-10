using System.Security.Cryptography;
using Yubico.YubiKey;
using Yubico.YubiKey.Otp;

namespace KeePassXCCardPrint.Platforms.Windows.Security;

// In-memory HMAC challenge-response only; never writes secret material to files.
internal sealed class WindowsSecurityKeyService : ISecurityKeyService
{
    private static readonly object DeviceGate = new();

    public IReadOnlyList<string> AvailableSerials()
    {
        try { return YubiKeyDevice.FindAll().Select(k => k.SerialNumber?.ToString() ?? "без номера").ToList(); }
        catch { return []; }
    }

    internal static byte[] BuildChallengePayload(ReadOnlySpan<byte> challenge, bool shortChallenge)
    {
        if (challenge.Length is < 1 or > 64) throw new ArgumentOutOfRangeException(nameof(challenge));
        if (shortChallenge) return challenge.ToArray();
        // KeePassXC USB challenge framing: pad to 64 bytes with the padding length.
        // Keep the explicit LT64 option for previously configured short challenges.
        var payload = new byte[64];
        challenge.CopyTo(payload);
        payload.AsSpan(challenge.Length).Fill((byte)(64 - challenge.Length));
        return payload;
    }

    public byte[] ComputeChallengeResponse(byte[] challenge, int slot, bool shortChallenge, string? serial)
    {
        if (slot is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(slot));
        var payload = BuildChallengePayload(challenge, shortChallenge);
        try
        {
            lock (DeviceGate)
            {
                var devices = YubiKeyDevice.FindAll().ToArray();
                var device = devices.FirstOrDefault(d => string.IsNullOrWhiteSpace(serial) ||
                                                       d.SerialNumber?.ToString() == serial);
                if (device is null) throw new InvalidOperationException("YubiKey не обнаружен. Проверьте подключение USB.");
                using var otp = new OtpSession(device);
                var result = otp.CalculateChallengeResponse(slot == 1 ? Slot.ShortPress : Slot.LongPress)
                    .UseChallenge(payload)
                    .UseYubiOtp(false)
                    .GetDataBytes();
                if (result.Length != 20) throw new InvalidOperationException("YubiKey вернул ответ неожиданной длины.");
                return result.ToArray();
            }
        }
        finally { CryptographicOperations.ZeroMemory(payload); }
    }
}


