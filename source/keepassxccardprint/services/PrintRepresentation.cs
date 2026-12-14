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

    // Database and selection prerequisites are independent of the saved print mode.
    // A deliberately selected template sample is not a print job.
    internal static PrintPreviewPrerequisite ResolvePreviewPrerequisite(
        bool hasVault, int selectedCount, bool busy, bool templatePreviewForced)
    {
        if (templatePreviewForced) return PrintPreviewPrerequisite.None;
        if (busy && (!hasVault || selectedCount <= 0)) return PrintPreviewPrerequisite.VaultBusy;
        if (!hasVault) return PrintPreviewPrerequisite.NoVault;
        if (selectedCount <= 0) return PrintPreviewPrerequisite.NoSelection;
        return PrintPreviewPrerequisite.None;
    }

    internal static bool ShowsArchivePreparation(string? mode, PrintPreviewPrerequisite prerequisite, bool ready) =>
        prerequisite == PrintPreviewPrerequisite.None && IncludesArchive(mode) && !ready;

    // Resolve the live prerequisites before considering a previous attempt's status.
    internal static ArchivePreparationState ResolveArchivePreparationState(
        bool building, bool busy, bool hasVault, bool hasArchive, int selectedCount,
        bool exporting, bool ready, string statusCode)
    {
        if (building) return ArchivePreparationState.Building;
        if (busy) return ArchivePreparationState.VaultBusy;
        if (!hasVault) return ArchivePreparationState.NoVault;
        if (selectedCount <= 0) return ArchivePreparationState.NoSelection;
        if (!hasArchive) return ArchivePreparationState.Unavailable;
        if (ready) return ArchivePreparationState.Ready;
        if (exporting) return ArchivePreparationState.Exporting;
        return statusCode switch
        {
            "failed" => ArchivePreparationState.Failed,
            "cancelled" => ArchivePreparationState.Cancelled,
            _ => ArchivePreparationState.Prepare
        };
    }
}

internal enum PrintPreviewPrerequisite
{
    None, NoVault, NoSelection, VaultBusy
}

internal enum ArchivePreparationState
{
    NoVault, VaultBusy, Unavailable, NoSelection, Prepare, Building,
    Ready, Failed, Cancelled, Exporting
}
