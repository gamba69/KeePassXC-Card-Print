using KeePassXCCardPrint.Archive;

namespace KeePassXCCardPrint.Services;

// Only settings that the operator explicitly changes are overridden. Untouched
// values follow the template. The saved snapshot contains no recovery key.
internal sealed class ArchivePrintOverrides
{
    private bool? _duplex,_one;
    private KpcSelectionMode? _mode;
    private KpcSelectionFlags? _flags;
    private string[]? _fields;
    internal bool Encrypted {get;private set;}
    internal bool Anonymized {get;private set;}

    internal ArchivePrintOverrides(ArchivePrintPreferences? saved=null)
    {
        if(saved is null)return;
        saved.Normalize();
        _duplex=saved.Duplex;_one=saved.OneRecordPerCard;
        _mode=saved.Mode is int mode?(KpcSelectionMode)mode:null;
        _flags=saved.Flags is int flags?(KpcSelectionFlags)flags:null;
        _fields=saved.Fields?.ToArray();
        Encrypted=saved.Encrypted;Anonymized=saved.Anonymized;
    }
    internal ArchivePrintPreferences Snapshot()=>new()
    {
        Duplex=_duplex,OneRecordPerCard=_one,
        Mode=_mode is { } mode?(int)mode:null,Flags=_flags is { } flags?(int)flags:null,
        Fields=_fields?.ToArray(),Encrypted=Encrypted,Anonymized=Anonymized
    };
    internal KpcPrintOptions Resolve(CardAppearance a)=>new(_duplex??a.DuplexEnabled,_one??a.ArchiveOneRecord,
        Anonymized,Encrypted,a.ArchiveQrSizeMm,_mode??(KpcSelectionMode)ArchiveTemplateStyle.ScopeIndex(a),
        _flags??((a.ArchiveAttachments?KpcSelectionFlags.Attachments:KpcSelectionFlags.None)|
        (a.ArchiveHistory?KpcSelectionFlags.History:KpcSelectionFlags.None)|
        (a.ArchiveCustomIcons?KpcSelectionFlags.CustomIcons:KpcSelectionFlags.None)),
        _fields??ArchiveTemplateStyle.FieldNames(a));
    internal void Apply(CardAppearance a,KpcPrintOptions value)
    {
        var previous=Resolve(a);
        if(value.Duplex!=previous.Duplex)_duplex=value.Duplex;
        if(value.OneRecordPerCard!=previous.OneRecordPerCard)_one=value.OneRecordPerCard;
        if(value.Mode!=previous.Mode)_mode=value.Mode;
        if(value.Flags!=previous.Flags)_flags=value.Flags;
        if(ArchiveRevisionCache.Fields(value.Fields)!=ArchiveRevisionCache.Fields(previous.Fields))
            _fields=value.Fields.ToArray();
        Encrypted=value.Encrypted;Anonymized=value.Encrypted&&value.Anonymize;
    }
    internal static string Key(KpcPrintOptions o)=>
        $"{o.Duplex}/{o.OneRecordPerCard}/{o.Encrypted}/{o.Anonymize}/{(int)o.Mode}/{(int)o.Flags}/"+ArchiveRevisionCache.Fields(o.Fields);
}
