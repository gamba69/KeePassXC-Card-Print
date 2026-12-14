using System.Text.Json;
using KeePassXCCardPrint.Archive;
using KeePassXCCardPrint.Models;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.Rendering;

internal static class ArchiveTemplateSelfTests
{
    internal static void Run(Action<bool,string> check)
    {
        var a=new CardAppearance{WidthMm=62,HeightMm=86};
        var restored=JsonSerializer.Deserialize("{\"width_mm\":62,\"height_mm\":86,\"archive_width_mm\":54,\"archive_height_mm\":85.6,\"archive_title_size_pt\":12,\"archive_scope\":\"selected\",\"archive_field_names\":\"Title;UserName;URL;UserName;username\"}",CardAppearanceJsonContext.Default.CardAppearance)!;
        check(restored.WidthMm==62 && restored.HeightMm==86 && restored.TitleSizePt==a.TitleSizePt && ArchiveTemplateStyle.ScopeIndex(restored)==2,"legacy archive duplicates ignored; common geometry wins");
        check(ArchiveTemplateStyle.FieldNames(restored).SequenceEqual(new[]{"Title","UserName","URL","username"}),"archive field selection round trip and exact case-sensitive names");
        var record=new VaultRecord{Uuid=Guid.NewGuid(),Title="Demo account",Group="DEMO / Accounts",IconId=10,UserName="demo@example.invalid",Password="SYNTHETIC_archive_template_fixture",Url="https://example.invalid"};
        var fields=DemoArchiveFactory.Fields(record,new Dictionary<string,string>{{"OTP","otpauth://totp/demo?secret=JBSWY3DPEHPK3PXP"}},[]);
        using var source=DemoArchiveFactory.Create(Guid.NewGuid(),[record],new Dictionary<Guid,ArchiveField[]>{{record.Uuid,fields}});
        using var identity=KpcSourceIdentity.New(source);
        var (entry,path)=identity.Find(source,record.Uuid,CancellationToken.None);
        var selection=new KpcSelection(KpcSelectionMode.Full);
        var id=identity.RecordId(source,record.Uuid);
        var heading=ArchiveTemplateStyle.HeaderRecord(source,entry,path,selection,false,id);
        var anon=ArchiveTemplateStyle.HeaderRecord(source,entry,path,selection,true,id);
        check(heading.Title==record.Title && heading.Group==record.Group && heading.IconId==record.IconId && heading.Password=="" && heading.AdditionalFields.Count==0,"shared header receives only safe presentation fields");
        check(anon.Title==KpcPrintedSide.ShortId(id) && anon.Group=="" && anon.CustomIconPng is null && CardHeaderLayout.Measure(a,anon,"DATA",true).IconSize==0,"anonymization removes source heading and icon");
        var profile=ArchiveTemplateStyle.Profile(a,50,3,[heading]);
        check(profile.SideMm<=a.WidthMm-2*ArchiveTemplateStyle.Padding(a) && profile.SideMm<=a.HeightMm-ArchiveTemplateStyle.HeaderMm(a,heading,false)-ArchiveTemplateStyle.FooterMm(a)-ArchiveTemplateStyle.CaptionBlockMm(a)+1e-8,"profile fits common header and footer");
        a.HeaderHeightMm=30;
        check(ArchiveTemplateStyle.Profile(a,50,3,[heading]).SideMm<profile.SideMm,"shared header height affects archive QR capacity");
        a.HeaderHeightMm=0;a.ArchiveShowUserName=a.ArchiveShowUrl=a.ArchiveShowModified=true;
        var captions=ArchiveTemplateStyle.Captions(a,false,entry,path,selection);
        check(captions.Contains(record.UserName) && captions.Contains(record.Url) && !captions.Contains(record.Password),"optional open captions omit secrets");
        check(ArchiveTemplateStyle.Captions(a,true,entry,path,selection).Length==0,"anonymization suppresses all optional labels");
        check(!ArchiveTemplateStyle.Captions(a,false,entry,path,new(KpcSelectionMode.SelectedFields,KpcSelectionFlags.None,["Title"])).Contains(record.UserName),"partial scope does not leak excluded fields");
        // The real archive core consumes the synthetic typed graph, not a fabricated QR packet.
        var options=new KpcPrintOptions(true,true,false,false,50,KpcSelectionMode.Full,KpcSelectionFlags.None,[]);
        profile=ArchiveTemplateStyle.Profile(a,50,3,[heading]);
        using var plan=KpcPrintPlan.Build(source,identity,[new(record.Uuid,selection)],options,profile,null,appearance:a);
        using var scene=CardSkiaRenderer.Record(plan.Cards[0],a,false);
        check(Math.Abs(scene.Width-a.WidthMm*7.5)<.01 && Math.Abs(scene.Height-a.HeightMm*7.5)<.01 && plan.Cards[0].ArchiveFront!.HeaderRecord!.Title==record.Title,"real DEMO archive uses shared physical geometry and renderer");
    }
}
