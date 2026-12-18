using System.Collections.ObjectModel;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.ViewModels;

public sealed partial class ShellViewModel
{
    public ObservableCollection<TemplateEditorSection> TemplateEditorSections { get; } = new();
    public ObservableCollection<TemplateEditorGroup> TemplateEditorGroups { get; } = new();
    private TemplateEditorSection? _selectedTemplateEditorSection;
    private bool _rebuildingTemplateSections;
    public bool TemplateArchiveMode => _settings.TemplateRepresentationMode == "archive";
    public bool TemplateStandardMode => !TemplateArchiveMode;
    public string ArchiveTemplateSectionLabel => _selectedTemplateEditorSection?.Label ?? "";
    public void SetTemplateRepresentationMode(string mode) => SetTemplateRepresentationModeCore(mode,false);

    private void SetTemplateRepresentationModeCore(string mode,bool preferActual)
    {
        mode = WorkspaceNavigation.TemplateMode(mode);
        if (_settings.TemplateRepresentationMode == mode) return;
        _settings.TemplateRepresentationMode = mode;
        ClearTemplatePreviewSelection();
        Changed(nameof(TemplateArchiveMode)); Changed(nameof(TemplateStandardMode));
        RebuildTemplateSections();
        _autoTemplateSample=IsDemoMode && !preferActual && !HasTemplateActualData;
        RelocalizeTemplatePreview(preferActual ? "actual" : DefaultTemplatePreviewMode());
        // With no demo source, changing the editor representation uses actual output.
        if(!preferActual && !IsDemoMode && TemplateEditorActive)
        {
            if(TemplateArchiveMode && !ShowArchivePrintSettings) { SetPrintRepresentationMode(PrintRepresentation.Archive); return; }
            if(TemplateStandardMode && IsArchivePrintMode) { SetPrintRepresentationMode(PrintRepresentation.Standard); return; }
        }
        ScheduleTemplatePreview();
        PreferencesChanged?.Invoke(this, EventArgs.Empty);
    }
    public TemplateEditorSection? SelectedTemplateEditorSection
    {
        get => _selectedTemplateEditorSection;
        set
        {
            if (_rebuildingTemplateSections || value is null || ReferenceEquals(value, _selectedTemplateEditorSection) ||
                !TemplateEditorSections.Contains(value)) return;
            _selectedTemplateEditorSection = value;
            if (TemplateArchiveMode) _settings.ArchiveTemplateSection = value.Id;
            else _settings.StandardTemplateSection = value.Id;
            NotifyTemplateSection();
            PreferencesChanged?.Invoke(this, EventArgs.Empty);
        }
    }
    private void NotifyTemplateSection()
    {
        Changed(nameof(SelectedTemplateEditorSection));
        Changed(nameof(ArchiveTemplateSectionLabel));NotifyArchiveTemplate();
        Changed(nameof(TemplateMappingVisible));
        Changed(nameof(TemplateAppearanceRow));
        Changed(nameof(TemplateAppearanceRowSpan));
        Changed(nameof(TemplateAppearanceVisible));
        Changed(nameof(TemplateAppearanceMaxHeight));
        RebuildTemplateEditorGroups();
        HighlightTemplateGroup("");
    }
    public bool TemplateMappingVisible => TemplateStandardMode && _selectedTemplateEditorSection?.Id == "mapping";
    private bool _mappingRestrictionsExpanded;
    private double _templateViewportHeight = 300;
    public bool MappingRestrictionsExpanded
    {
        get => _mappingRestrictionsExpanded;
        set
        {
            if (_mappingRestrictionsExpanded == value) return;
            _mappingRestrictionsExpanded = value;
            Changed();
            Changed(nameof(TemplateAppearanceVisible));
        }
    }
    public string MappingRestrictionsCaption => TemplateEditorLayout.L(_settings.Language,
        "Общие ограничения печати", "Загальні обмеження друку", "Global print restrictions");
    public int TemplateAppearanceRow => TemplateMappingVisible ? 2 : 0;
    public int TemplateAppearanceRowSpan => TemplateMappingVisible ? 1 : 3;
    public bool TemplateAppearanceVisible => !TemplateMappingVisible || MappingRestrictionsExpanded;
    public double TemplateAppearanceMaxHeight => TemplateMappingVisible
        ? AdaptiveViewport.RestrictionsHeight(_templateViewportHeight) : double.PositiveInfinity;
    internal void SetTemplateViewportHeight(double height)
    {
        if (height <= 0 || Math.Abs(_templateViewportHeight-height)<.5) return;
        _templateViewportHeight = height;
        Changed(nameof(TemplateAppearanceMaxHeight));
    }
    public bool TemplateEditorActive => ActiveTab == 1;

    private void RelocalizeTemplateEditor()
    {
        Changed(nameof(MappingRestrictionsCaption));
        RebuildTemplateSections();
        RelocalizeTemplatePreview();
    }

    private void RebuildTemplateSections()
    {
        var sections = TemplateArchiveMode ? TemplateEditorLayout.ArchiveSections : TemplateEditorLayout.Sections;
        var id = WorkspaceNavigation.NormalizeSection(TemplateArchiveMode ? _settings.ArchiveTemplateSection : _settings.StandardTemplateSection, TemplateArchiveMode);
        _rebuildingTemplateSections = true;
        try
        {
            TemplateEditorSections.Clear();
            foreach (var section in sections)
                TemplateEditorSections.Add(new(section.Id, TemplateEditorLayout.L(_settings.Language, section.Ru, section.Uk, section.En)));
            _selectedTemplateEditorSection = TemplateEditorSections.First(s => s.Id == id);
        }
        finally { _rebuildingTemplateSections = false; }
        NotifyTemplateSection();
    }

    private void RebuildTemplateEditorGroups()
    {
        TemplateEditorGroups.Clear();
        var fields = AppearanceFields.ToDictionary(f => f.Key, StringComparer.Ordinal);
        foreach (var group in TemplateEditorLayout.GroupsForSection(_selectedTemplateEditorSection?.Id, TemplateArchiveMode))
        {
            var members = group.Keys.Select(key => fields[key]).ToArray();
            TemplateEditorGroups.Add(new(group.Id, TemplateEditorLayout.L(_settings.Language, group.Ru, group.Uk, group.En), members)
            {
                PaletteActionLabel = TemplateEditorLayout.L(_settings.Language,"Цветовая схема…","Колірна схема…","Color scheme…"),
                Help = group.Id == "legacy-fields" ? TemplateEditorLayout.L(_settings.Language,
                    "Общий запрет действует на все записи. Если поле разрешено здесь, его печать, порядок и формат определяются правилом маппинга выше.",
                    "Загальна заборона діє на всі записи. Якщо поле дозволене тут, його друк, порядок і формат визначає правило мапінгу вище.",
                    "A global restriction applies to all entries. If allowed here, printing, order and formatting are controlled by the mapping rule above.") : ""
            });
        }
        if (TemplateArchiveMode && _selectedTemplateEditorSection is { } section)
        {
            // Use the same card and heading presenter even on deferred pages.
            // A help-only group has no editable fields and does not own JSON keys.
            bool available = TemplateEditorGroups.Count != 0;
            TemplateEditorGroups.Add(new(available ? "archive-info" : section.Id,
                available ? TemplateEditorLayout.L(_settings.Language, "Информация", "Інформація", "Information") : section.Label,
                Array.Empty<AppearanceField>())
            {
                Help = available ? ArchiveTemplateSectionHelp(section.Id) : ArchivePrintUnavailableLabel + "\n\n" + ArchiveTemplateHint
            });
        }
        RefreshTemplateEditorVisibility();
    }

    private void RefreshTemplateEditorVisibility()
    {
        foreach (var field in AppearanceFields)
        {
            // A switch to individual icon coloring may freeze a formerly linked tint.
            if (field.Key == "entry_icon_tint_color" && field.TextValue != _appearance.EntryIconTintColor)
                field.Reload();
            field.EditorVisible = TemplateEditorLayout.Visible(field.Key, _appearance);
            field.RefreshColorPresentation();
        }
        foreach (var group in TemplateEditorGroups) group.RefreshVisibility();
    }

    public void NavigateTemplateEditor(string sectionId,bool? archiveCard=null)
    {
        // A shared header/footer/background section alone cannot identify the
        // card type, especially when both types share a physical sheet.
        bool actual=!TemplatePreviewForced;
        if(archiveCard.HasValue)
            SetTemplateRepresentationModeCore(archiveCard.Value?"archive":"standard",actual);
        else if (TemplateArchiveMode && sectionId!="general" && !TemplateEditorLayout.ArchiveSections.Any(s => s.Id == sectionId) &&
            TemplateEditorLayout.Sections.Any(s => s.Id == sectionId)) SetTemplateRepresentationModeCore("standard",actual);
        else if (TemplateStandardMode && sectionId.StartsWith("archive-",StringComparison.Ordinal)) SetTemplateRepresentationModeCore("archive",actual);
        if (TemplateArchiveMode && sectionId == "general") sectionId = "archive-general";
        var section = TemplateEditorSections.FirstOrDefault(s => s.Id == sectionId);
        if (section is null) return;
        // Ctrl on actual output is navigation, not an instruction to replace
        // it with a sample. It must also preserve the current job and mode.
        if(actual) SelectTemplatePreviewMode("actual");
        ActiveTab = 1;
        if(actual) ScheduleTemplatePreview();
        SelectedTemplateEditorSection = section;
    }

    private void OnTemplateEditorTabChanged()
    {
        Changed(nameof(TemplateEditorActive));
        _templateHoverRegion=null;
        ClearTemplatePreviewSelection();
        NotifyTemplateHighlight();
        if (!TemplateEditorActive) ResetTemplatePreview();
        else
        {
            // Opening the ordinary editor must not show an archive job or
            // discard it merely to obtain a conventional card example.
            if(TemplateStandardMode && IsArchivePrintMode && _templatePreviewMode?.Id=="actual")
                SelectTemplatePreviewMode("front");
            ScheduleTemplatePreview();
        }
    }
}
