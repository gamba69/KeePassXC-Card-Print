using KeePassXCCardPrint.Archive;
using KeePassXCCardPrint.Models;

namespace KeePassXCCardPrint.Services;

// An editor-only job. It is never handed to the print/export pipeline or the
// metadata store and never borrows a user's vault, credentials or identity.
internal static class ArchiveTemplateSample
{
    internal const string UserName = "demo@example.invalid";
    internal const string Url = "https://example.invalid";
    internal const string ExtraUrl = "https://portal.example.invalid/login";

    internal static KpcPrintPlan Build(CardAppearance appearance,int density,CancellationToken token=default,IReadOnlyDictionary<string,FieldRule>? mapping=null)
    {
        token.ThrowIfCancellationRequested();
        var record=new VaultRecord
        {
            Uuid=Guid.NewGuid(),Title="Demo account",Group="DEMO / Accounts",IconId=10,
            UserName=UserName,Url=Url,Notes="Synthetic template preview only"
        };
        // Three independent examples guarantee multiple physical cards even
        // when a low-density duplex plan fits one record on each side.
        var records=new[]{record,
            new VaultRecord{Uuid=Guid.NewGuid(),Title="Demo service",Group="DEMO / Accounts",IconId=10,UserName=UserName,Url=Url},
            new VaultRecord{Uuid=Guid.NewGuid(),Title="Demo backup",Group="DEMO / Accounts",IconId=10,UserName=UserName,Url=Url}};
        var fields=records.ToDictionary(r=>r.Uuid,r=>DemoArchiveFactory.Fields(r,new Dictionary<string,string>(),[ExtraUrl]));
        using var source=DemoArchiveFactory.Create(Guid.NewGuid(),records,fields);
        using var identity=KpcSourceIdentity.New(source);
        // Use full selection intentionally so every open-caption switch can be
        // demonstrated even when the real job excludes a particular field.
        var selection=new KpcSelection(KpcSelectionMode.Full);
        var headings=records.Select(r=>
        {
            var (entry,path)=identity.Find(source,r.Uuid,token);
            return ArchiveTemplateStyle.HeaderRecord(source,entry,path,selection,false,identity.RecordId(source,r.Uuid));
        }).ToArray();
        var profile=ArchiveTemplateStyle.Profile(appearance,appearance.ArchiveQrSizeMm,QrDensityProfiles.Normalize(density),headings);
        var options=new KpcPrintOptions(appearance.DuplexEnabled,appearance.ArchiveOneRecord,false,false,appearance.ArchiveQrSizeMm,KpcSelectionMode.Full,KpcSelectionFlags.None,[]);
        return KpcPrintPlan.Build(source,identity,records.Select(r=>new KpcPrintRequest(r.Uuid,selection)).ToArray(),options,profile,null,token,appearance,mapping);
    }
}
