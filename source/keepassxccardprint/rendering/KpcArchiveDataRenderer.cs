using KeePassXCCardPrint.Archive;
using KeePassXCCardPrint.Models;
using KeePassXCCardPrint.Services;
using SkiaSharp;

namespace KeePassXCCardPrint.Rendering;

internal static class KpcArchiveDataRenderer
{
    private const float Scale=CardSkiaRenderer.PixelsPerMillimetre;

    // The DATA face is the sole authority for the visible heading, physical ID
    // and record-local fragment number. Never use the card-list/sheet cursor or
    // the opposite face (which may describe another entry).
    internal static CardPart PresentationPart(KpcPrintedSide side)
    {
        var heading=side.HeaderRecord;
        var record=new VaultRecord{Uuid=side.CardId,Title=side.Label,
            Group=side.Anonymized?"":heading?.Group??"",IconId=side.Anonymized?0:heading?.IconId??0,
            CustomIconPng=side.Anonymized?null:heading?.CustomIconPng};
        return new CardPart(record,[],side.Header.Index+1,side.Header.Count);
    }

    internal static void Draw(ICardCanvas canvas,KpcPrintedSide side,CardAppearance a,bool reverse,List<PreviewHitRegion>? hits=null)
    {
        // Shared header/footer/frame/background, with data from this face only.
        var part=PresentationPart(side);
        double padding=ArchiveTemplateStyle.Padding(a);
        double header=ArchiveTemplateStyle.HeaderMm(a,part.Record,side.Anonymized),footer=ArchiveTemplateStyle.FooterMm(a);
        double qrMm=side.QrSideMm,row=ArchiveTemplateStyle.RowMm(a),captionBlock=ArchiveTemplateStyle.CaptionBlockMm(a);
        KpcLimits.Require(qrMm<=a.WidthMm-2*padding+1e-8 && qrMm<=a.HeightMm-header-footer-captionBlock+1e-8 &&
            qrMm/side.ModuleCount+1e-10>=side.MinModuleMm && side.Captions.Length<=ArchiveTemplateStyle.OptionalRows(a),KpcError.Limit);
        float width=(float)a.WidthMm*Scale,height=(float)a.HeightMm*Scale;
        int w=(int)Math.Round(width),h=(int)Math.Round(height);
        PortableFonts.RequireSecretFont(a.SecretFont);
        CardBackgroundRenderer.Draw(canvas,w,h,a,CardBackgroundRenderer.Resolve(a,reverse?"back":"front"));
        hits?.Add(new("background",reverse?(a.BackBgOverride?"back-background":"common-background"):(a.FrontBgOverride?"front-background":"common-background"),new SKRect(0,0,w,h)));
        CardSkiaRenderer.DrawHeader(canvas,w,h,a,part,CardPalette.FrontInk(a),CardPalette.FrontMuted(a),
            CardPalette.FrontAccent(a),CardPalette.FrontRule(a),"DATA",side.Anonymized);
        if(hits is not null)CardSkiaRenderer.AddHeaderHits(hits,a,part,w,"DATA",side.Anonymized);
        float qr=(float)qrMm*Scale,x=(width-qr)/2;
        // Open data is a separate block below the shared header, never part
        // of the header fill or the technical strip. Reserve it before QR sizing.
        double openBlock=ArchiveTemplateStyle.OpenDataBlockMm(a);
        if(side.Captions.Length>0)
        {
            double openBaseline=header+(row+ArchiveTemplateStyle.OpenCaptionSize(a)*CardLayoutEngine.MmPerPoint*.65)/2;
            foreach(var caption in side.Captions)
            {
                Text(caption,openBaseline,true,true);
                openBaseline+=row;
            }
            hits?.Add(new("archive-data","archive-open-labels",new SKRect((float)padding*Scale,(float)header*Scale,
                width-(float)padding*Scale,(float)(header+row*side.Captions.Length)*Scale)));
        }
        double top=header+openBlock+(a.HeightMm-header-footer-captionBlock-qrMm)/2;
        float y=(float)top*Scale,unit=qr/side.ModuleCount;
        // Black modules on a white square including the complete quiet zone.
        using var paper=new SKPaint{Color=SKColors.White,Style=SKPaintStyle.Fill,IsAntialias=false};
        canvas.DrawRect(x,y,qr,qr,paper);
        hits?.Add(new("archive-data","archive-geometry",new SKRect(x,y,x+qr,y+qr)));
        using var ink=new SKPaint{Color=SKColors.Black,Style=SKPaintStyle.Fill,IsAntialias=false};
        using var builder=new SKPathBuilder { FillType=SKPathFillType.Winding };
        side.Runs((start,r,length)=>builder.AddRect(new SKRect(x+start*unit,y+r*unit,x+(start+length)*unit,y+(r+1)*unit),SKPathDirection.Clockwise));
        using var modules=builder.Detach();
        canvas.DrawPath(modules,ink);
        // Mandatory identifiers are independent of optional header/footer flags.
        // Their backing strip protects contrast even over decorative backgrounds.
        double bodyTop=top+qrMm+ArchiveTemplateStyle.GapMm;
        int rows=1+(a.ArchiveShowQrInfo?1:0);
        float stripX=(float)padding*Scale,stripW=(float)(a.WidthMm-2*padding)*Scale;
        canvas.DrawRect(stripX,(float)bodyTop*Scale,stripW,(float)(row*rows)*Scale,paper);
        double baseline=bodyTop+(row+ArchiveTemplateStyle.CaptionSize(a)*CardLayoutEngine.MmPerPoint*.65)/2;
        Text($"KPC-1 DATA · {side.Header.Index+1}/{side.Header.Count} · {side.VisualId} {side.Side}",baseline,false);
        if(a.ArchiveShowQrInfo){baseline+=row;Text($"QR V{side.Version} · ECC Q",baseline,false);}
        hits?.Add(new("archive-data","archive-captions",new SKRect(stripX,(float)bodyTop*Scale,stripX+stripW,(float)(bodyTop+row*rows)*Scale)));
        CardSkiaRenderer.DrawFooter(canvas,w,h,a,part,hits,side.ModificationDate);
        CardSkiaRenderer.Frame(canvas,w,h,a);
        if(a.Frame && hits is not null)CardSkiaRenderer.AddFrameHits(hits,a,w,h);
        void Text(string value,double baselineMm,bool shorten,bool open=false)
        {
            string family=a.LabelFont,weight=a.LabelWeight;
            float pt=(float)(open?ArchiveTemplateStyle.OpenCaptionSize(a):ArchiveTemplateStyle.CaptionSize(a)),available=(float)(a.WidthMm-2*padding);
            float Measure(string s)=>CardTextMetrics.MeasureMm(s,pt,family,weight,0);
            if(shorten && Measure(value)>available)
            {
                var elements=System.Globalization.StringInfo.ParseCombiningCharacters(value);
                int lo=0,hi=elements.Length;
                while(lo<hi)
                {
                    int mid=(lo+hi+1)/2;
                    string candidate=value[..(mid==elements.Length?value.Length:elements[mid])]+"…";
                    if(Measure(candidate)<=available)lo=mid;else hi=mid-1;
                }
                value=value[..(lo==elements.Length?value.Length:elements[lo])]+"…";
            }
            while(Measure(value)>available && pt>5)pt=Math.Max(5,pt-.5f);
            float measured=Measure(value)*Scale;
            KpcLimits.Require(measured<=available*Scale+1e-4,KpcError.Limit);
            ShapedTextEngine.Draw(canvas,value,open?(float)padding*Scale:(width-measured)/2,(float)baselineMm*Scale,
                pt*CardLayoutEngine.MmPerPoint*Scale,open?CardPalette.FrontInk(a):SKColors.Black,family,weight,0,false);
        }
    }
}
