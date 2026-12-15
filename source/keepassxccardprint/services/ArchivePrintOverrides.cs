using KeePassXCCardPrint.Archive;

namespace KeePassXCCardPrint.Services;

// Only settings that the operator explicitly changes are overridden. Template
// defaults continue to flow to the active plan. Nothing here is persisted.
internal sealed class ArchivePrintOverrides
{
    private bool? _duplex,_one;
    private KpcSelectionMode? _mode;
    private KpcSelectionFlags? _flags;
    private string[]? _fields;
    internal bool Encrypted {get;private set;}
    internal bool Anonymized {get;private set;}
    internal KpcPrintOptions Resolve(CardAppearance a)=>new(_duplex??a.DuplexEnabled,_one??a.ArchiveOneRecord,
        Anonymized,Encrypted,a.ArchiveQrSizeMm,_mode??(KpcSelectionMode)ArchiveTemplateStyle.ScopeIndex(a),
        _flags??((a.ArchiveAttachments?KpcSelectionFlags.Attachments:KpcSelectionFlags.None)|
        (a.ArchiveHistory?KpcSelectionFlags.History:KpcSelectionFlags.None)|
        (a.ArchiveCustomIcons?KpcSelectionFlags.CustomIcons:KpcSelectionFlags.None)),
        _fields??ArchiveTemplateStyle.FieldNames(a));
    internal void Apply(CardAppearance a,KpcPrintOptions value)
    {
        var previous=Resolve(a);
        var defaults=new ArchivePrintOverrides().Resolve(a);
        if(value.Duplex!=previous.Duplex)_duplex=value.Duplex==defaults.Duplex?null:value.Duplex;
        if(value.OneRecordPerCard!=previous.OneRecordPerCard)_one=value.OneRecordPerCard==defaults.OneRecordPerCard?null:value.OneRecordPerCard;
        if(value.Mode!=previous.Mode)_mode=value.Mode==defaults.Mode?null:value.Mode;
        if(value.Flags!=previous.Flags)_flags=value.Flags==defaults.Flags?null:value.Flags;
        if(ArchiveRevisionCache.Fields(value.Fields)!=ArchiveRevisionCache.Fields(previous.Fields))
            _fields=ArchiveRevisionCache.Fields(value.Fields)==ArchiveRevisionCache.Fields(defaults.Fields)?null:value.Fields.ToArray();
        Encrypted=value.Encrypted;Anonymized=value.Encrypted&&value.Anonymize;
    }
    internal static string Key(KpcPrintOptions o)=>
        $"{o.Duplex}/{o.OneRecordPerCard}/{o.Encrypted}/{o.Anonymize}/{(int)o.Mode}/{(int)o.Flags}/"+ArchiveRevisionCache.Fields(o.Fields);
}
