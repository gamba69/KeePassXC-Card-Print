using QRCoder;

namespace KeePassXCCardPrint.Testing;

internal sealed record QrFixture(int Bytes, QRCodeGenerator.ECCLevel Ecc)
{
    public override string ToString() => $"{Bytes} B / {Ecc}";
    internal byte[] Payload()
    {
        var data=TechnologyTests.Payload(Bytes); data[8]=(byte)Ecc; return data;
    }
    internal static QrFixture[] All => TechnologyTests.Sizes.Select(n=>new QrFixture(n,QRCodeGenerator.ECCLevel.Q))
        .Concat(new[]{412,666,997}.Select(n=>new QrFixture(n,QRCodeGenerator.ECCLevel.M)))
        .Concat(new[]{220,382,535}.Select(n=>new QrFixture(n,QRCodeGenerator.ECCLevel.H))).ToArray();
}
