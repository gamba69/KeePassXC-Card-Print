namespace KeePassXCCardPrint.Services;

internal sealed class VaultOpenException : Exception
{
    public string Code { get; }
    public VaultOpenException(string code, string safeMessage) : base(safeMessage) => Code = code;
}
