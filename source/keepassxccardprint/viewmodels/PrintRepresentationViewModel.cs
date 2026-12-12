using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.ViewModels;

public sealed partial class ShellViewModel
{
    public bool IsOrdinaryPrintMode => PrintRepresentation.CanPrint(_settings.PrintRepresentationMode);
    public bool IsArchivePrintMode => !PrintRepresentation.ShowsStandard(_settings.PrintRepresentationMode);
    public bool IsAllPrintMode => ShowOrdinaryPrintPreview && ShowArchivePrintSettings;
    public bool ShowOrdinaryPrintPreview => PrintRepresentation.ShowsStandard(_settings.PrintRepresentationMode);
    public bool ShowArchivePrintSettings => PrintRepresentation.IncludesArchive(_settings.PrintRepresentationMode);

    public string PrintModeOrdinaryLabel => PrintModeText("PrintModeOrdinary");
    public string PrintModeArchiveLabel => PrintModeText("PrintModeArchive");
    public string PrintModeAllLabel => PrintModeText("PrintModeAll");
    public string ArchivePrintSettingsLabel => PrintModeText("ArchivePrintSettings");
    public string ArchivePrintUnavailableLabel => PrintModeText("ArchivePrintUnavailable");
    public string ArchivePrintPreviewLabel => PrintModeText("ArchivePrintPreview");
    public string ArchivePrintEncryptionLabel => PrintModeText("ArchivePrintEncryption");
    public string ArchivePrintAnonymizationLabel => PrintModeText("ArchivePrintAnonymization");
    public string ArchivePrintRedundancyLabel => PrintModeText("ArchivePrintRedundancy");
    public string ArchivePrintGroupLabel => PrintModeText("ArchivePrintGroup");
    public string ArchivePrintProtectionLabel => PrintModeText("ArchivePrintProtection");
    public string ArchivePrintManifestLabel => PrintModeText("ArchivePrintManifest");
    public string ArchivePrintCalculationLabel => PrintModeText("ArchivePrintCalculation");
    private string PrintModeText(string key) => Localizer.Text(_settings.Language,key);

    public void SetPrintRepresentationMode(string mode)
    {
        mode=PrintRepresentation.Normalize(mode);
        if(_settings.PrintRepresentationMode==mode)return;
        _settings.PrintRepresentationMode=mode;
        // Preserve the ordinary layout, selection, zoom and template. No archive
        // generator is invoked by a UI-mode change in this release.
        foreach(var name in new[]{nameof(IsOrdinaryPrintMode),nameof(IsArchivePrintMode),
                    nameof(IsAllPrintMode),nameof(ShowOrdinaryPrintPreview),nameof(ShowArchivePrintSettings),
                    nameof(PreviewScene),nameof(PreviewPreviousScene)}) Changed(name);
        NotifyCardPreview();
        PreferencesChanged?.Invoke(this,EventArgs.Empty);
    }

    private void RelocalizePrintRepresentation()
    {
        foreach(var name in new[]{nameof(PrintModeOrdinaryLabel),nameof(PrintModeArchiveLabel),
                    nameof(PrintModeAllLabel),nameof(ArchivePrintSettingsLabel),nameof(ArchivePrintUnavailableLabel),
                    nameof(ArchivePrintPreviewLabel),nameof(ArchivePrintEncryptionLabel),nameof(ArchivePrintAnonymizationLabel),
                    nameof(ArchivePrintRedundancyLabel),nameof(ArchivePrintGroupLabel),nameof(ArchivePrintProtectionLabel),
                    nameof(ArchivePrintManifestLabel),nameof(ArchivePrintCalculationLabel),nameof(PreviewCardCount)}) Changed(name);
    }

    private string FormatPrintRepresentationCount()
    {
        const string unknown="—";
        string cards=PrintModeText("PrintCountCards"), sheets=PrintModeText("PrintCountSheets");
        if(IsArchivePrintMode)return $"{cards}: {unknown} · {sheets}: {unknown}";
        if(TemplatePreviewForced && IsOrdinaryPrintMode)return "";
        // A physical duplex sheet has exactly one front and one reverse page.
        // Keep navigation position, but count the physical sheets only once.
        int sheetCount=_previewSheets.Count(s=>!s.Reverse);
        string cardValue=TemplatePreviewForced || _cardParts.Count==0 ? unknown :
            _previewShowSheet ? $"{_cardParts.Count}" : $"{_cardIndex+1}/{_cardParts.Count}";
        string sheetValue=TemplatePreviewForced || sheetCount==0 ? unknown :
            _previewShowSheet ? $"{_previewSheets[_previewSheetIndex].SheetNumber}/{sheetCount}" : $"{sheetCount}";
        if(IsOrdinaryPrintMode)return $"{cards}: {cardValue} · {sheets}: {sheetValue}";
        // Never present the ordinary count as the total of an incomplete job.
        string position=_previewShowSheet && sheetValue!=unknown ? $" ({sheets}: {sheetValue})" : "";
        return $"{PrintModeOrdinaryLabel}: {cardValue}{position} · {PrintModeArchiveLabel}: {unknown} · {PrintModeText("PrintCountTotal")}: {unknown} · {sheets}: {unknown}";
    }
}
