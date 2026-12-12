namespace KeePassXCCardPrint.Services;

// UI preference only. No archive job or credentials are persisted here.
internal static class PrintRepresentation
{
    internal const string Standard = "standard";
    internal const string Archive = "archive";
    internal const string All = "all";

    internal static string Normalize(string? value) => value switch
    {
        Archive => Archive,
        All => All,
        _ => Standard
    };

    internal static bool ShowsStandard(string? value) => Normalize(value) != Archive;
    internal static bool IncludesArchive(string? value) => Normalize(value) != Standard;

    // Stage 1 deliberately rejects incomplete mixed/archival print jobs.
    internal static bool CanPrint(string? value) => Normalize(value) == Standard;
}
