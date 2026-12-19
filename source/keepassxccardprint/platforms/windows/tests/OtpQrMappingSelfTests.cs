using KeePassXCCardPrint.Models;
using KeePassXCCardPrint.Services;
using QRCoder;

namespace KeePassXCCardPrint.Rendering;

/// <summary>Offline synthetic OTP regression tests. No credentials or QR payloads are logged.</summary>
internal static class OtpQrMappingSelfTests
{
    internal static void Run(Action<bool,string> check)
    {
        const string field = "TOTP Secret";
        var record = new VaultRecord
        {
            Uuid = Guid.Parse("44444444-3333-2222-1111-000000000000"),
            Title = "Synthetic OTP", Group = "Tests", UserName = "TEST_ACCOUNT",
            AdditionalFields = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase)
            {
                [field] = "JBSWY3DPEHPK3PXP",
                ["TOTP Account"] = "TEST_ACCOUNT"
            }
        };
        var appearance = new CardAppearance
        {
            WidthMm = 86, HeightMm = 90, PaddingMm = 3,
            TotpQrEnabled = true, TotpQrPosition = "right",
            TotpQrHeightMm = 26, TotpQrMinHeightMm = 14,
            ShowDate = false, EntryIconMode = "none"
        };
        var rule = new FieldRule
        {
            Label = "TOTP", Role = "totp", Section = "auth", Order = 30,
            QrMode = "text", QrEcc = "Q", QrPosition = "right",
            QrMinModuleMm = .35, QrSizeMm = 26
        };
        var mapping = new Dictionary<string,FieldRule>(StringComparer.OrdinalIgnoreCase)
        {
            [field] = rule
        };
        static CardLine[] Lines(VaultRecord record, CardAppearance a,
            Dictionary<string,FieldRule> mapping) =>
            CardLayoutEngine.Build([record],a,mapping)
                .SelectMany(c => new[]{c.Front,c.Continuation})
                .Where(p=>p is not null).SelectMany(p=>p!.Lines).ToArray();

        var old = Lines(record,appearance,mapping).Single(l=>l.Kind==CardLineKind.Qr);
        check(!old.QrStrict && old.QrUri is not null &&
            old.QrUri.StartsWith("otpauth://",StringComparison.Ordinal),
            "legacy OTP QR and otpauth payload remain unchanged");

        rule.QrOtpOverride = true;
        rule.QrMode = "both";
        rule.QrEcc = "Q";
        rule.QrPosition = "right";
        var mapped = Lines(record,appearance,mapping).Single(l=>l.Kind==CardLineKind.Qr);
        check(mapped.QrStrict && mapped.QrEcc=="Q" && mapped.QrInline &&
            mapped.QrPosition=="right" && mapped.QrUri==old.QrUri && mapped.FontPt>=26,
            "mapped OTP uses error correction and the original right-side text layout");
        using(var encoded=QRCodeGenerator.GenerateQrCode(mapped.QrUri!,QrPrintPolicy.Correction("Q")))
            check(mapped.FontPt+.001 >= encoded.ModuleMatrix.Count*.35f,
                "mapped OTP QR meets the configured minimum module size");

        rule.QrPosition = "left";
        var left = Lines(record,appearance,mapping).Single(l=>l.Kind==CardLineKind.Qr);
        check(left.QrInline && left.QrPosition=="left" && left.QrStrict,
            "mapped OTP preserves left-side text layout");

        // The layout and actual paint must agree even when the field-level
        // position conflicts with the template. Test the caption, secret,
        // compact metadata and the full QR square (including quiet zone).
        byte[] DrawInline(string expectedPosition, bool grouped)
        {
            var cards=CardLayoutEngine.Build([record],appearance,mapping);
            var card=cards.Single(c=>c.Front.Lines.Any(l=>l.Kind==CardLineKind.Qr) ||
                c.Continuation?.Lines.Any(l=>l.Kind==CardLineKind.Qr)==true);
            bool back=!card.Front.Lines.Any(l=>l.Kind==CardLineKind.Qr);
            var part=back?card.Continuation!:card.Front;
            var qr=part.Lines.Single(l=>l.Kind==CardLineKind.Qr);
            string context=$"{expectedPosition}/{appearance.TotpQrPosition}/{rule.GroupMode}";
            check(qr.QrInline && qr.QrStrict && qr.QrPosition==expectedPosition &&
                (qr.QrGroupedRows is not null)==grouped &&
                !string.IsNullOrEmpty(qr.Label) && !string.IsNullOrEmpty(qr.QrMetadata),
                "mapped inline OTP test includes all text and QR: "+context);

            using var scene=CardSkiaRenderer.Record(card,appearance,back);
            var regions=scene.HitRegions.Where(h=>h.Section=="qr" && h.Group=="totp").ToArray();
            check(regions.Length==3,"QR, caption and value/metadata hit regions: "+context);
            var square=regions[0].Bounds;
            float px=CardSkiaRenderer.PixelsPerMillimetre;
            float contentLeft=(float)appearance.PaddingMm*px;
            float contentRight=scene.Width-contentLeft;
            float expectedQrLeft=expectedPosition=="right"?contentRight-qr.FontPt*px:contentLeft;
            check(Math.Abs(square.Left-expectedQrLeft)<.01f &&
                Math.Abs(square.Width-qr.FontPt*px)<.01f &&
                Math.Abs(square.Height-square.Width)<.01f,"mapped QR square placement: "+context);
            foreach(var region in regions.Skip(1))
            {
                var bounds=region.Bounds;
                check(bounds.Left>=contentLeft-.01f && bounds.Right<=contentRight+.01f &&
                    (expectedPosition=="right"
                        ? bounds.Right<=square.Left-2*px+.01f && Math.Abs(bounds.Left-contentLeft)<.01f
                        : bounds.Left>=square.Right+2*px-.01f && Math.Abs(bounds.Right-contentRight)<.01f),
                    "OTP text stays in the opposite column with a 2 mm gap: "+context);
            }
            return CardSkiaRenderer.Render(card,appearance,back);
        }

        foreach(var groupMode in new[]{"on","off"})
        foreach(var position in new[]{"left","right"})
        {
            rule.GroupMode=groupMode;
            rule.GroupSize=4;
            rule.GroupSpaces=.2;
            rule.QrPosition=position;
            appearance.TotpQrPosition=position;
            var reference=DrawInline(position,groupMode=="on");
            try
            {
                foreach(var globalPosition in new[]{"left","center","right"}.Where(p=>p!=position))
                {
                    appearance.TotpQrPosition=globalPosition;
                    var actual=DrawInline(position,groupMode=="on");
                    try
                    {
                        check(reference.SequenceEqual(actual),
                            "mapped OTP rendered pixels do not depend on global QR position: "+
                            position+"/"+globalPosition+"/"+groupMode);
                    }
                    finally { Array.Clear(actual); }
                }
            }
            finally { Array.Clear(reference); }
        }

        rule.QrMode = "qr";
        var onlyQr = Lines(record,appearance,mapping);
        check(onlyQr.Count(l=>l.Kind==CardLineKind.Qr && l.Field==field)==1 &&
            !onlyQr.Any(l=>l.Kind==CardLineKind.Value && l.Field==field),
            "mapped OTP QR-only mode omits the printed secret");

        rule.QrMode = "text";
        var onlyText=Lines(record,appearance,mapping);
        check(!onlyText.Any(l=>l.Kind==CardLineKind.Qr && l.Field==field) &&
            onlyText.Any(l=>l.Kind==CardLineKind.Value && l.Field==field),
            "mapped OTP text-only mode overrides the legacy QR toggle");

        rule.QrMode = "both";
        rule.QrSizeMm = 100;
        bool rejected = false;
        try { _ = Lines(record,appearance,mapping); }
        catch (InvalidOperationException ex) when (
            ex.Message.StartsWith("QR не помещается:", StringComparison.Ordinal))
        { rejected=true; }
        // CardLayoutEngine.Build uses Parallel.For; worker failures are wrapped.
        // Accept only the intended physical-size rejection, not unrelated errors.
        catch (AggregateException ex) when (
            ex.Flatten().InnerExceptions is { Count: > 0 } errors &&
            errors.All(error => error is InvalidOperationException &&
                error.Message.StartsWith("QR не помещается:", StringComparison.Ordinal)))
        { rejected=true; }
        check(rejected,"oversized OTP QR is rejected instead of being shrunk");
    }
}
