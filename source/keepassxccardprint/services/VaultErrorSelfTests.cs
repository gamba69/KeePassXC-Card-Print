using KeePassXC.Kdbx;

namespace KeePassXCCardPrint.Services;

/// <summary>Tests error-code mapping without accessing a user vault or device.</summary>
internal static class VaultErrorSelfTests
{
    internal static string Report { get; private set; } = "NOT RUN";

    internal static int Run()
    {
        int checks = 0;
        var log = new System.Text.StringBuilder();
        try
        {
            void Check(bool condition, string name)
            {
                log.AppendLine($"[{(condition ? "PASS" : "FAIL")}] vault/{++checks:D3}: {name}");
                if (!condition) throw new InvalidOperationException("VAULT_ERROR_TEST_FAILED: " + name);
            }

            var expected = new Dictionary<KdbxErrorCode, string>
            {
                [KdbxErrorCode.Authentication] = "INVALID_CREDENTIALS",
                [KdbxErrorCode.Credential] = "INVALID_CREDENTIALS",
                [KdbxErrorCode.Integrity] = "KDBX_INTEGRITY",
                [KdbxErrorCode.Format] = "KDBX_FORMAT",
                [KdbxErrorCode.Unsupported] = "KDBX_READER",
                [KdbxErrorCode.ResourceLimit] = "KDBX_LIMIT",
                [KdbxErrorCode.Conflict] = "KDBX_CONFLICT",
                [KdbxErrorCode.DataLossRisk] = "KDBX_READER"
            };
            foreach (var code in Enum.GetValues<KdbxErrorCode>())
            {
                var failure = KdbxOpenErrorClassifier.FromCode(code);
                Check(expected.TryGetValue(code, out var value) && failure.Code == value, "classification: " + code);
                Check(!string.IsNullOrWhiteSpace(failure.Message), "safe feedback: " + code);
            }
            var crypto = KdbxOpenErrorClassifier.CredentialsRejected();
            Check(crypto.Code == "INVALID_CREDENTIALS", "cryptographic exception classification");
            Check(crypto.Message.Contains("мастер-пароль", StringComparison.Ordinal), "actionable key feedback");
            Check(KdbxOpenErrorClassifier.FromCode((KdbxErrorCode)int.MaxValue).Code == "KDBX_READER", "unknown future error code");
            log.AppendLine($"[PASS] vault/summary: {checks} assertions");
            Report = log.ToString();
            return 0;
        }
        catch (Exception e)
        {
            if (!e.Message.StartsWith("VAULT_ERROR_TEST_FAILED:", StringComparison.Ordinal))
                log.AppendLine("[FAIL] vault/runtime: " + e.GetType().Name);
            Report = log.ToString();
            return 9;
        }
    }
}
