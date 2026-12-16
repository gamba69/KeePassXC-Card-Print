using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.ViewModels;

public sealed partial class ShellViewModel
{
    private readonly Dictionary<Guid, HashSet<KpcFreshness>> _freshnessRows = new();
    private string FreshnessText(KpcFreshness value) => value switch
    {
        KpcFreshness.Current => LArchive("Актуальна", "Актуальна", "Current"),
        KpcFreshness.Stale => LArchive("Устарела", "Застаріла", "Stale"),
        KpcFreshness.Deleted => LArchive("Удалена", "Видалена", "Deleted"),
        _ => LArchive("Не проверена", "Не перевірена", "Unverified")
    };
    internal string FreshnessFilterCaption(RecordQuickFilter value) => value switch
    {
        RecordQuickFilter.Fresh => LArchive("Актуальные", "Актуальні", "Current"),
        RecordQuickFilter.Stale => LArchive("Устаревшие", "Застарілі", "Stale"),
        _ => LArchive("Не проверенные", "Не перевірені", "Unverified")
    };
    private bool HasFreshness(Guid entry, KpcFreshness value) => !_isDemoMode &&
        _freshnessRows.TryGetValue(entry, out var values) && values.Contains(value);
}
