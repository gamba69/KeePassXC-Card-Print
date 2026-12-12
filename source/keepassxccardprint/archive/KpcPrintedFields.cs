using KeePassXCCardPrint.Models;
using KeePassXCCardPrint.Rendering;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.Archive;

// Resolve from the actual ordinary layout, not from labels or formatted values.
// The legacy print projection is lossy/case insensitive. If a derived name cannot
// be mapped unambiguously, refuse this selection instead of guessing a secret.
internal static class KpcPrintedFields
{
    internal static string[] Resolve(ArchiveRecord original, VaultRecord printed,
        IEnumerable<CardPart> parts, IReadOnlyDictionary<string,FieldRule> map)
    {
        var result=new HashSet<string>(StringComparer.Ordinal);
        var raw=original.Fields;
        var material=parts.ToArray();
        KpcLimits.Require(material.Length>0,KpcError.Selection);
        void Add(string name)
        {
            var found=raw.Where(f=>f.Name.Equals(name,StringComparison.OrdinalIgnoreCase)).ToArray();
            KpcLimits.Require(found.Length==1,KpcError.Selection);
            result.Add(found[0].Name);
        }
        if(raw.Any(f=>f.Name=="Title"))result.Add("Title");
        foreach(var field in material.SelectMany(p=>p.Lines).Where(l=>l.Kind is CardLineKind.Value or CardLineKind.Recovery or CardLineKind.Qr or CardLineKind.Meta or CardLineKind.Title)
                    .Select(l=>l.Field).Where(f=>!string.IsNullOrEmpty(f)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if(field.Equals("GROUP",StringComparison.OrdinalIgnoreCase))continue; // group path is always preserved
            if(field.Equals("URL",StringComparison.OrdinalIgnoreCase))
            {
                var url=UrlSourceSelector.ResolveDetailed(printed,map.TryGetValue("URL",out var rule)?rule.UrlSource:"fallback");
                if(url.Source=="main") { Add("URL");continue; }
                if(url.Source=="extra")
                {
                    var candidates=raw.Where(f=>UrlSourceSelector.IsAdditionalUrlAttribute(f.Name) && UrlSourceSelector.NormalizePrintableUrl(f.Value)==url.Url).ToArray();
                    // Several originals may normalize to a single printable address.
                    KpcLimits.Require(candidates.Length==1,KpcError.Selection);result.Add(candidates[0].Name);continue;
                }
                throw new KpcException(KpcError.Selection);
            }
            if(field.Equals(PasskeyExport.FieldName,StringComparison.OrdinalIgnoreCase))
            {
                // Native .passkey is composed from original credential attributes.
                foreach(var name in new[]{"KPEX_PASSKEY_CREDENTIAL_ID","KPEX_PASSKEY_PRIVATE_KEY_PEM","KPEX_PASSKEY_RELYING_PARTY","KPEX_PASSKEY_USER_HANDLE"})Add(name);
                var user=new[]{"KPEX_PASSKEY_USERNAME","KPXC_PASSKEY_USERNAME","UserName"}.FirstOrDefault(n=>raw.Any(f=>f.Name.Equals(n,StringComparison.OrdinalIgnoreCase)&&!string.IsNullOrWhiteSpace(f.Value)));
                if(user is not null)Add(user);
                if(!string.IsNullOrWhiteSpace(printed.Url))Add("URL");
                continue;
            }
            var matching=raw.Where(f=>f.Name.Equals(field,StringComparison.OrdinalIgnoreCase)).ToArray();
            if(matching.Length>1)throw new KpcException(KpcError.Selection);
            // For generated TOTP fields, inspect the parser's projection of each
            // individual original. Reject overwritten/ambiguous source fields.
            if(field.StartsWith("TOTP",StringComparison.OrdinalIgnoreCase)||field.StartsWith("HOTP",StringComparison.OrdinalIgnoreCase))
            {
                var origins=raw.Where(f=>OtpFieldParser.Normalize(new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase){{f.Name,f.Value}}).ContainsKey(field)).ToArray();
                KpcLimits.Require(origins.Length==1,KpcError.Selection);
                result.Add(origins[0].Name);
                // KeePass/KeeOtp separate secret/settings are one logical OTP source.
                if(origins[0].Name.Equals("TOTP Seed",StringComparison.OrdinalIgnoreCase)||origins[0].Name.Equals("TOTP Settings",StringComparison.OrdinalIgnoreCase))
                    foreach(var f in raw.Where(f=>f.Name.Equals("TOTP Seed",StringComparison.OrdinalIgnoreCase)||f.Name.Equals("TOTP Settings",StringComparison.OrdinalIgnoreCase)))Add(f.Name);
                if(origins[0].Name.StartsWith("TimeOtp-",StringComparison.OrdinalIgnoreCase))
                    foreach(var f in raw.Where(f=>f.Name.StartsWith("TimeOtp-",StringComparison.OrdinalIgnoreCase)))Add(f.Name);
                continue;
            }
            Add(field);
        }
        KpcLimits.Require(result.Count>0,KpcError.Selection);
        return result.OrderBy(s=>s,StringComparer.Ordinal).ToArray();
    }
}
