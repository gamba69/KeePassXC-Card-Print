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
        check(heading.Title==record.Title && heading.Group=="Accounts" && heading.IconId==record.IconId && heading.Password=="" && heading.AdditionalFields.Count==0,"shared header receives only safe presentation fields and omits the root");
        check(path[0].Uuid==source.RootUuid,"recovery source path still contains the root");
        check(ArchiveTemplateStyle.HeaderRecord(source,entry,[source.Root],selection,false,id).Group=="","root-level record has no visible group path");
        check(anon.Title==KpcPrintedSide.ShortId(id) && anon.Group=="" && anon.CustomIconPng is null && CardHeaderLayout.Measure(a,anon,"DATA",true).IconSize==0,"anonymization removes source heading and icon");
        var profile=ArchiveTemplateStyle.Profile(a,50,3,[heading]);
        check(profile.SideMm<=a.WidthMm-2*ArchiveTemplateStyle.Padding(a) && profile.SideMm<=a.HeightMm-ArchiveTemplateStyle.HeaderMm(a,heading,false)-ArchiveTemplateStyle.FooterMm(a)-ArchiveTemplateStyle.CaptionBlockMm(a)+1e-8,"profile fits common header and footer");
        a.HeaderHeightMm=30;
        check(ArchiveTemplateStyle.Profile(a,50,3,[heading]).SideMm<profile.SideMm,"shared header height affects archive QR capacity");
        a.HeaderHeightMm=0;a.ArchiveShowUserName=a.ArchiveShowUrl=a.ArchiveShowModified=true;
        var captions=ArchiveTemplateStyle.Captions(a,false,entry,path,selection);
        check(captions.Contains(record.UserName) && captions.Contains(CardLayoutEngine.DisplayUrl(record.Url,"smart")) && !captions.Contains(record.Password),"optional open captions omit secrets");
        check(ArchiveTemplateStyle.ModificationDate(a,false,entry)==entry.Times.LastModificationTime && ArchiveTemplateStyle.ModificationDate(a,true,entry) is null,"modification date frozen and anonymized");
        var full=new FieldRule{UrlSource="main",UrlMode="full"};
        check(ArchiveTemplateStyle.PrintableUrl(entry,selection,full)==record.Url,"explicit full URL mode preserved");
        var extra=new FieldRule{UrlSource="extra",UrlMode="smart"};
        check(ArchiveTemplateStyle.PrintableUrl(entry,selection,extra)=="","extra-only mode has no main fallback");
        check(ArchiveTemplateStyle.PrintableUrl(entry,new(KpcSelectionMode.SelectedFields,KpcSelectionFlags.None,["Title"]),full)=="","excluded URL is never visible");
        var alternateFields=fields.Concat(new ArchiveField[]
        {
            new(){Name="KP2A_URL",Value="https://protected.example.invalid/",IsProtected=true},
            new(){Name="KP2A_URL_1",Value="https://www.example.invalid/login",IsProtected=false}
        }).ToArray();
        using var alternateSource=DemoArchiveFactory.Create(Guid.NewGuid(),[record],new Dictionary<Guid,ArchiveField[]>{{record.Uuid,alternateFields}});
        using var alternateIdentity=KpcSourceIdentity.New(alternateSource);
        var (alternateEntry,_)=alternateIdentity.Find(alternateSource,record.Uuid,CancellationToken.None);
        var onlyExtra=new FieldRule{UrlSource="extra",UrlMode="full"};
        check(ArchiveTemplateStyle.PrintableUrl(alternateEntry,selection,onlyExtra)=="https://www.example.invalid/login","protected extra ignored in source selection");
        check(ArchiveTemplateStyle.PrintableUrl(alternateEntry,selection,extra)==CardLayoutEngine.DisplayUrl("https://www.example.invalid/login","smart"),"shared smart prefix rules");
        check(ArchiveTemplateStyle.PrintableUrl(alternateEntry,new(KpcSelectionMode.SelectedFields,KpcSelectionFlags.None,["KP2A_URL"]),onlyExtra)=="","protected selected extra is not displayed");
        check(ArchiveTemplateStyle.PrintableUrl(alternateEntry,new(KpcSelectionMode.SelectedFields,KpcSelectionFlags.None,["URL"]),onlyExtra)=="","excluded extra is not displayed");
        check(ArchiveTemplateStyle.Captions(a,true,entry,path,selection).Length==0,"anonymization suppresses all optional labels");
        check(!ArchiveTemplateStyle.Captions(a,false,entry,path,new(KpcSelectionMode.SelectedFields,KpcSelectionFlags.None,["Title"])).Contains(record.UserName),"partial scope does not leak excluded fields");
        // The real archive core consumes the synthetic typed graph, not a fabricated QR packet.
        var options=new KpcPrintOptions(true,true,false,false,50,KpcSelectionMode.Full,KpcSelectionFlags.None,[]);
        profile=ArchiveTemplateStyle.Profile(a,50,3,[heading]);
        using var plan=KpcPrintPlan.Build(source,identity,[new(record.Uuid,selection)],options,profile,null,appearance:a);
        using var scene=CardSkiaRenderer.Record(plan.Cards[0],a,false);
        check(Math.Abs(scene.Width-a.WidthMm*7.5)<.01 && Math.Abs(scene.Height-a.HeightMm*7.5)<.01 && plan.Cards[0].ArchiveFront!.HeaderRecord!.Title==record.Title,"real DEMO archive uses shared physical geometry and renderer");
        MultiRecordPresentation(check);
        LiveSamples(check);
        LivePlanCache(check);
        using var revisions=new ArchiveRevisionCache();
        using var cachedFirst=KpcPrintPlan.Build(source,identity,[new(record.Uuid,selection)],options,profile,null,appearance:a,revisions:revisions);
        using var cachedSecond=KpcPrintPlan.Build(source,identity,[new(record.Uuid,selection)],options,profile,null,appearance:a,revisions:revisions);
        check(cachedFirst.Cards[0].ArchiveFront!.Header.RevisionId==cachedSecond.Cards[0].ArchiveFront!.Header.RevisionId,"same binary inputs reuse sealed revision");
        var sampleAppearance=new CardAppearance{ArchiveShowUrl=true};
        using var mappedSample=ArchiveTemplateSample.Build(sampleAppearance,3,mapping:new Dictionary<string,FieldRule>{{"URL",onlyExtra}});
        check(mappedSample.Cards[0].ArchiveFront!.Captions.SequenceEqual([ArchiveTemplateSample.ExtraUrl]),"archive sample uses configured additional URL source and full format");
        SampleTransitions(check);
        SampleNavigation(check);
        var smallLabel=new CardAppearance{LabelSizePt=5.5};
        check(Math.Abs(ArchiveTemplateStyle.OpenCaptionSize(smallLabel)-5.5*CardLayoutEngine.DensityScale(smallLabel))<.001,"archive caption typography uses selected size rather than old six-point floor");
    }

    private static void MultiRecordPresentation(Action<bool,string> check)
    {
        var a=new CardAppearance{WidthMm=62,HeightMm=86,DuplexEnabled=true};
        // Deterministic incompressible synthetic text makes one entry span many
        // faces. The other two entries ensure fragment numbering restarts.
        var data=new byte[1536];new Random(731).NextBytes(data);
        var records=new[]{
            new VaultRecord{Uuid=Guid.NewGuid(),Title="Alpha",Group="DEMO / Accounts",IconId=10,Notes=Convert.ToBase64String(data)},
            new VaultRecord{Uuid=Guid.NewGuid(),Title="Beta",Group="DEMO / Services",IconId=11},
            new VaultRecord{Uuid=Guid.NewGuid(),Title="Gamma",Group="DEMO / Backup",IconId=12}};
        var fields=records.ToDictionary(r=>r.Uuid,r=>DemoArchiveFactory.Fields(r,new Dictionary<string,string>(),[]));
        using var source=DemoArchiveFactory.Create(Guid.NewGuid(),records,fields);
        using var identity=KpcSourceIdentity.New(source);
        var selection=new KpcSelection(KpcSelectionMode.Full);
        var headings=records.Select(r=>
        {
            var (entry,path)=identity.Find(source,r.Uuid,CancellationToken.None);
            return ArchiveTemplateStyle.HeaderRecord(source,entry,path,selection,false,identity.RecordId(source,r.Uuid));
        }).ToArray();
        var expected=headings.ToDictionary(r=>r.Uuid);
        var profile=ArchiveTemplateStyle.Profile(a,50,3,headings);
        var requests=records.Select(r=>new KpcPrintRequest(r.Uuid,selection)).ToArray();
        foreach(bool oneRecord in new[]{false,true})
        {
            var options=new KpcPrintOptions(true,oneRecord,false,false,50,KpcSelectionMode.Full,KpcSelectionFlags.None,[]);
            using var plan=KpcPrintPlan.Build(source,identity,requests,options,profile,null,appearance:a);
            var sides=plan.Cards.SelectMany(c=>new[]{c.ArchiveFront,c.ArchiveBack}).OfType<KpcPrintedSide>().ToArray();
            var byRecord=sides.GroupBy(s=>s.Header.RecordId).ToArray();
            check(byRecord.Length==records.Length && byRecord[0].Count()>1,"multi-record archive contains independent revisions and multiple fragments");
            foreach(var group in byRecord)
            {
                var heading=expected[group.Key];
                var ordered=group.OrderBy(s=>s.Header.Index).ToArray();
                for(int i=0;i<ordered.Length;i++)
                {
                    var side=ordered[i];var part=KpcArchiveDataRenderer.PresentationPart(side);
                    check(part.Record.Title==heading.Title && part.Record.Group==heading.Group && part.Record.IconId==heading.IconId &&
                        part.Record.Uuid==side.CardId && part.Number==i+1 && part.Total==ordered.Length,
                        "each DATA face has its own heading, physical ID and record-local fragment counter");
                }
            }
            foreach(var card in plan.Cards)
            {
                using var front=CardSkiaRenderer.Record(card,a,false);
                if(card.ArchiveBack is { } back)
                {
                    using var reverse=CardSkiaRenderer.Record(card,a,true);
                    check(back.CardId==card.ArchiveFront!.CardId && front.HitRegions.Count>0 && reverse.HitRegions.Count>0,
                        "duplex archive faces share only the physical card identity and both render");
                }
            }
        }
    }

    private static void LivePlanCache(Action<bool,string> check)
    {
        var appearance=new CardAppearance{ArchiveScope="full",ArchiveAttachments=false};
        var overrides=new ArchivePrintOverrides();
        appearance.ArchiveAttachments=true;
        check(overrides.Resolve(appearance).Flags.HasFlag(KpcSelectionFlags.Attachments),"unmodified settings follow template defaults");
        overrides.Apply(appearance,overrides.Resolve(appearance) with {Mode=KpcSelectionMode.SelectedFields,Fields=["Title"]});
        appearance.ArchiveScope="printed";
        check(overrides.Resolve(appearance).Mode==KpcSelectionMode.SelectedFields && overrides.Resolve(appearance).Fields.SequenceEqual(["Title"]),"session overrides survive template changes");
        using var cache=new ArchiveRevisionCache();
        var entry=Guid.NewGuid();var record=Guid.NewGuid();
        var request=new KpcPrintRequest(entry,new KpcSelection(KpcSelectionMode.Full));
        string key=ArchiveRevisionCache.Key(request,100,record);
        int created=0;
        KpcRevision Create(){created++;return new(record,Guid.NewGuid(),[1,2,3]);}
        using var first=cache.Get(key,Create);
        using var second=cache.Get(key,Create);
        check(created==1 && first.RevisionId==second.RevisionId,"cache returns independently owned revision copies");
        second.Dispose();
        check(first.Bytes.Span.SequenceEqual(new byte[]{1,2,3}),"disposing a copy does not zero another worker's revision");
        string changedCapacity=ArchiveRevisionCache.Key(request,101,record);
        using var changed=cache.Get(changedCapacity,Create);
        check(changed.RevisionId!=first.RevisionId,"changed fragment partition receives a new revision ID");
        cache.SetSelection([]);
        cache.SetSelection([entry]);
        using var after=cache.Get(key,Create);
        check(after.RevisionId!=first.RevisionId,"deselection removes cached revision");
    }

    private static void LiveSamples(Action<bool,string> check)
    {
        var a=new CardAppearance{WidthMm=62,HeightMm=86};
        double firstQr=0;
        for(int mask=0;mask<16;mask++)
        {
            a.ArchiveShowUserName=(mask&1)!=0;
            a.ArchiveShowUrl=(mask&2)!=0;
            a.ArchiveShowModified=(mask&4)!=0;
            a.ArchiveShowQrInfo=(mask&8)!=0;
            // The sample uses full synthetic selection even if the saved job
            // defaults specify just Title; real job selection is unchanged.
            a.ArchiveScope="selected";
            a.ArchiveFieldNames="Title";
            using var plan=ArchiveTemplateSample.Build(a,3);
            var side=plan.Cards[0].ArchiveFront!;
            int count=(a.ArchiveShowUserName?1:0)+(a.ArchiveShowUrl?1:0);
            check(side.Captions.Length==count && side.Captions.Contains(ArchiveTemplateSample.UserName)==a.ArchiveShowUserName &&
                side.Captions.Contains(CardLayoutEngine.DisplayUrl(ArchiveTemplateSample.Url,"smart"))==a.ArchiveShowUrl,"archive live sample optional fields "+mask);
            check(side.ModificationDate.HasValue==a.ArchiveShowModified,"archive live sample date "+mask);
            using var scene=CardSkiaRenderer.Record(plan.Cards[0],a,false);
            var strip=scene.HitRegions.Single(h=>h.Group=="archive-captions");
            var qr=scene.HitRegions.Single(h=>h.Group=="archive-geometry");
            var open=scene.HitRegions.SingleOrDefault(h=>h.Group=="archive-open-labels");
            var footer=scene.HitRegions.Single(h=>h.Group=="footer-layout");
            double expected=ArchiveTemplateStyle.RowMm(a)*(1+(a.ArchiveShowQrInfo?1:0))*7.5;
            check(Math.Abs(strip.Bounds.Height-expected)<.02 && strip.Bounds.Top>=qr.Bounds.Bottom && strip.Bounds.Bottom<=footer.Bounds.Top,"archive technical rows below QR "+mask);
            check(count==0?open is null:open is not null && open.Bounds.Bottom<=qr.Bounds.Top && Math.Abs(open.Bounds.Height-count*ArchiveTemplateStyle.RowMm(a)*7.5)<.02,"separate open data above QR "+mask);
            check(side.QrSideMm/side.ModuleCount+1e-10>=side.MinModuleMm,"archive live sample QR module limit "+mask);
            if(mask==0)firstQr=side.QrSideMm;
            check(side.QrSideMm<=firstQr+1e-8,"archive live sample available QR area "+mask);
            check(a.ArchiveScope=="selected" && a.ArchiveFieldNames=="Title","archive live sample leaves job defaults unchanged "+mask);
        }
    }

    private static void SampleNavigation(Action<bool,string> check)
    {
        foreach(bool duplex in new[]{false,true})
        {
            var a=new CardAppearance{WidthMm=62,HeightMm=86,DuplexEnabled=duplex,ArchiveOneRecord=true};
            using var session=ArchiveTemplateSampleSession.Build(a,3,new Dictionary<string,FieldRule>(),
                PaperGeometry.Resolve("A6"),false,0,CancellationToken.None);
            check(session.CardCount>=2 && session.Duplex==duplex,"archive sample multiple cards and actual duplex setting");
            var first=session.Resolve(new(0,false,false));
            check(!session.CanStep(first,-1) && session.CanStep(first,+1),"archive sample first navigation boundary");
            var next=session.Step(first,+1);
            check(duplex?next.Card==0&&next.Back:next.Card==1&&!next.Back,"archive sample advances exactly like ordinary preview");
            check(session.Step(next,-1)==first,"archive sample reverse navigation");
            var last=session.Resolve(new(int.MaxValue,true,false));
            check(last.Card==session.CardCount-1 && last.Back==duplex && !session.CanStep(last,+1),"archive sample clamps cursor and last boundary");
            var page=session.Resolve(first with { Sheet=true });
            check(page.Sheet && session.SheetNumber(page)==1 && session.PageCount==session.SheetCount*(duplex?2:1),"archive sample real sheet geometry");
            var nextPage=session.Step(page,+1);
            check(nextPage.Page==1 && nextPage.Back==duplex,"archive sample next sheet or reverse page");
            check(session.Resolve(page with { Sheet=false })==first,"archive sample sheet/card round trip preserves physical card");
            using var front=session.Render(first,CancellationToken.None);
            using var sheet=session.Render(page,CancellationToken.None);
            check(front.HitRegions.Count>0 && front.HitRegions.All(h=>h.ArchiveCard),"all archive hit regions carry card kind including common header/footer/background");
            check(sheet.HitRegions.Any(h=>h.Group=="archive-geometry" && h.ArchiveCard),"archive kind survives translation into sheet space");
            var hit=front.HitRegions.First();
            check(hit.Translate(5,6).ArchiveCard && hit.Translate(5,6).Bounds.Left==hit.Bounds.Left+5,"translated Ctrl hit retains representation and geometry");
            using var lease=session.Borrow();
            session.Dispose();
            using var retained=session.Render(first,CancellationToken.None);
            check(retained.HitRegions.Count==front.HitRegions.Count,"navigation worker lease survives editor mode exit");
        }
        var tooWide=new CardAppearance{WidthMm=105,HeightMm=86};
        using var invalid=ArchiveTemplateSampleSession.Build(tooWide,3,new Dictionary<string,FieldRule>(),
            PaperGeometry.Resolve("A6"),false,0,CancellationToken.None);
        check(!invalid.CanShowSheet && !invalid.Resolve(new(0,false,true)).Sheet,"invalid sheet does not disable card preview");
        using var fallback=invalid.Render(invalid.Resolve(new(0,false,true)),CancellationToken.None);
        check(fallback.Width>0,"card view still renders with invalid sheet layout");
    }

    private static void SampleTransitions(Action<bool,string> check)
    {
        var a=new CardAppearance{WidthMm=62,HeightMm=86};
        using var plan=ArchiveTemplateSample.Build(a,3);
        using var frames=new ArchiveTemplatePreviewFrames();
        SkiaPreviewScene New()=>CardSkiaRenderer.Record(plan.Cards[0],a,false);
        bool Released(SkiaPreviewScene scene)
        {
            try { scene.Retain().Dispose(); return false; }
            catch(ObjectDisposedException) { return true; }
        }
        var first=New();
        check(!frames.Present(first,true) && ReferenceEquals(frames.Current,first),"archive sample first frame without fade");
        var second=New();
        check(frames.Present(second,true) && ReferenceEquals(frames.Previous,first) && frames.PreviousOpacity==1,"archive sample opaque previous frame on commit");
        frames.Advance(.25);
        check(frames.PreviousOpacity>.5 && frames.PreviousOpacity<1,"archive sample uses elapsed transition policy");
        var third=New();
        check(frames.Present(third,true) && ReferenceEquals(frames.Previous,first) && Released(second),"archive sample rapid rebuild keeps dominant frame");
        frames.Advance(1);
        check(frames.Previous is null && frames.PreviousOpacity==0 && Released(first) && ReferenceEquals(frames.Current,third),"archive sample fade completes without clearing current");
        var fourth=New();
        check(!frames.Present(fourth,false) && Released(third) && ReferenceEquals(frames.Current,fourth),"archive sample disabled animation swaps directly");
        var fifth=New();frames.Present(fifth,true);frames.StopFade();
        check(Released(fourth) && ReferenceEquals(frames.Current,fifth),"archive sample animation disabled during fade");
        var sixth=New();frames.Present(sixth,true);frames.Clear();
        check(Released(fifth) && Released(sixth) && frames.Current is null && frames.Previous is null,"archive sample mode exit releases both frames");
    }
}
