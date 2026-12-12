using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.ViewModels;

public sealed partial class ShellViewModel
{
    public bool IsOrdinaryPrintMode => PrintRepresentation.CanPrint(_settings.PrintRepresentationMode);
    public bool IsArchivePrintMode => _settings.PrintRepresentationMode==PrintRepresentation.Archive;
    public bool IsAllPrintMode => _settings.PrintRepresentationMode==PrintRepresentation.All;
    // Legacy binding name: the shared viewport now also draws archive cards.
    public bool ShowOrdinaryPrintPreview => IsOrdinaryPrintMode || HasCurrentArchiveJob;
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
        InvalidateArchiveJob();CloseCardPreview(resetTemplatePreview:false);
        _settings.PrintRepresentationMode=mode;
        foreach(var name in new[]{nameof(IsOrdinaryPrintMode),nameof(IsArchivePrintMode),
                    nameof(IsAllPrintMode),nameof(ShowOrdinaryPrintPreview),nameof(ShowArchivePrintSettings),
                    nameof(PreviewScene),nameof(PreviewPreviousScene)}) Changed(name);
        NotifyArchivePrint();NotifyCardPreview();ScheduleCardPreview();
        PreferencesChanged?.Invoke(this,EventArgs.Empty);
    }

    private void RelocalizePrintRepresentation()
    {
        foreach(var name in new[]{nameof(PrintModeOrdinaryLabel),nameof(PrintModeArchiveLabel),
                    nameof(PrintModeAllLabel),nameof(ArchivePrintSettingsLabel),nameof(ArchivePrintUnavailableLabel),
                    nameof(ArchivePrintPreviewLabel),nameof(ArchivePrintEncryptionLabel),nameof(ArchivePrintAnonymizationLabel),
                    nameof(ArchivePrintRedundancyLabel),nameof(ArchivePrintGroupLabel),nameof(ArchivePrintProtectionLabel),
                    nameof(ArchivePrintManifestLabel),nameof(ArchivePrintCalculationLabel),nameof(PreviewCardCount)}) Changed(name);
        NotifyArchivePrint();
    }

    private string FormatPrintRepresentationCount()
    {
        const string unknown="—";
        string cards=PrintModeText("PrintCountCards"), sheets=PrintModeText("PrintCountSheets");
        if(ShowArchivePrintSettings && !HasCurrentArchiveJob)return $"{cards}: {unknown} · {sheets}: {unknown}";
        if(TemplatePreviewForced && IsOrdinaryPrintMode)return "";
        // A physical duplex sheet has exactly one front and one reverse page.
        // Keep navigation position, but count the physical sheets only once.
        int sheetCount=_previewSheets.Count(s=>!s.Reverse);
        string cardValue=TemplatePreviewForced || _cardParts.Count==0 ? unknown :
            _previewShowSheet ? $"{_cardParts.Count}" : $"{_cardIndex+1}/{_cardParts.Count}";
        string sheetValue=TemplatePreviewForced || sheetCount==0 ? unknown :
            _previewShowSheet ? $"{_previewSheets[_previewSheetIndex].SheetNumber}/{sheetCount}" : $"{sheetCount}";
        if(IsOrdinaryPrintMode || IsArchivePrintMode)return $"{cards}: {cardValue} · {sheets}: {sheetValue}";
        int archive=_cardParts.Count(c=>c.IsArchive);
        return $"{PrintModeOrdinaryLabel}: {_cardParts.Count-archive} · {PrintModeArchiveLabel}: {archive} · {PrintModeText("PrintCountTotal")}: {_cardParts.Count} · {sheets}: {sheetValue}";
    }
}
