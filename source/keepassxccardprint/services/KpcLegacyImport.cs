using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace KeePassXCCardPrint.Services;

internal static class KpcLegacyImport
{
    internal static string PathFor(Guid root, string? directory = null)
    {
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToString("D")))).ToLowerInvariant();
        return Path.Combine(directory ?? SettingsLocation.DirectoryPath, "print-tracking", name + ".json");
    }
    internal static PrintTrackingData? Read(Guid root, string? directory = null)
    {
        var path = PathFor(root, directory);
        if (!File.Exists(path)) return null;
        KpcMetadataCodec.Require((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0);
        var data = JsonSerializer.Deserialize(ConfigurationFile.ReadAllBytes(path, 2_000_000), PrintTrackingJsonContext.Default.PrintTrackingData)
            ?? throw new InvalidDataException("Missing legacy tracking data.");
        KpcMetadataCodec.Require(data.Version == 1 && data.Entries is not null && data.Entries.Count <= KpcMetadataCodec.MaxRecords);
        return data;
    }
    // Existing compact facts are authoritative. Copy only previously untracked
    // current UUIDs, and never infer a count, date, HMAC or physical evidence.
    internal static KpcMetadataState Import(KpcMetadataState state, PrintTrackingData data, IReadOnlySet<Guid> entries, bool ownershipConfirmed)
    {
        KpcMetadataCodec.Require(ownershipConfirmed && !state.Migrated && data.Version == 1 &&
            data.Entries.Count <= KpcMetadataCodec.MaxRecords &&
            data.Entries.All(e => e is not null && e.EntryId != Guid.Empty) &&
            data.Entries.Select(e => e.EntryId).Distinct().Count() == data.Entries.Count);
        var known = state.Records.Where(r => r.Ordinary is not null).Select(r => r.EntryUuid).ToHashSet();
        var selected = data.Entries.Where(r => entries.Contains(r.EntryId) && !known.Contains(r.EntryId)).ToList();
        KpcMetadataCodec.Require(data.Entries.Any(r => entries.Contains(r.EntryId)));
        return KpcMetadataMutations.ImportLegacy(state, Guid.NewGuid(), new PrintTrackingData { Entries = selected }, entries, true);
    }
}
