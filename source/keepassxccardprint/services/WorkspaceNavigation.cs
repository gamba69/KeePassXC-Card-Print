namespace KeePassXCCardPrint.Services;

// Only local UI navigation state. IDs are stable, never translated strings.
internal static class WorkspaceNavigation
{
    internal const int HistoryTab = 2, ScannerTab = 3, SettingsTab = 4, AboutTab = 5;
    internal static string TemplateMode(string? mode) => mode == "archive" ? "archive" : "standard";
    internal static int HistorySection(int index) => Math.Clamp(index, 0, 2);
    internal static void Normalize(UiSettings data)
    {
        if (data.MainTabsLayoutVersion == 0)
        {
            // The old main tabs were Source, Template, Scanner, Settings, About.
            int previous = Math.Clamp(data.ActiveTab, 0, 4);
            data.ActiveTab = previous >= HistoryTab ? previous + 1 : previous;
        }
        data.MainTabsLayoutVersion = 1;
        data.ActiveTab = Math.Clamp(data.ActiveTab, 0, AboutTab);
        data.TemplateRepresentationMode = TemplateMode(data.TemplateRepresentationMode);
        data.StandardTemplateSection = NormalizeSection(data.StandardTemplateSection, false);
        data.ArchiveTemplateSection = NormalizeSection(data.ArchiveTemplateSection, true);
        data.HistorySectionIndex = HistorySection(data.HistorySectionIndex);
    }
    internal static string NormalizeSection(string? id, bool archive)
    {
        var sections = archive ? TemplateEditorLayout.ArchiveSections : TemplateEditorLayout.Sections;
        return sections.Any(s => s.Id == id) ? id! : sections[0].Id;
    }
}
