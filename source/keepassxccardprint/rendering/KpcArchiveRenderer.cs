using KeePassXCCardPrint.Archive;
using KeePassXCCardPrint.Services;
using SkiaSharp;

namespace KeePassXCCardPrint.Rendering;

internal static class KpcArchiveRenderer
{
    private const float Scale=CardSkiaRenderer.PixelsPerMillimetre;
    internal static void Draw(ICardCanvas canvas,PhysicalCard card,CardAppearance appearance,bool reverse,List<PreviewHitRegion>? hits=null)
    {
        float width=(float)appearance.WidthMm*Scale,height=(float)appearance.HeightMm*Scale;
        using var paper=new SKPaint{Color=SKColors.White,Style=SKPaintStyle.Fill,IsAntialias=false};
        canvas.DrawRect(0,0,width,height,paper);
        var side=reverse?card.ArchiveBack:card.ArchiveFront;
        if(side is null)
        {
            // No DATA packet on this face. Reuse the ordinary empty-reverse
            // design, but only the archive's sanitized presentation and Card ID.
            if(!reverse || !appearance.DuplexEnabled || card.ArchiveFront is not { Calibration:null } front)return;
            int w=(int)Math.Round(width),h=(int)Math.Round(height);
            if(appearance.DuplexBackFill=="blank")
            {
                hits?.Add(new("reverse","empty-reverse",new SKRect(0,0,w,h)));
                return;
            }
            PortableFonts.RequireSecretFont(appearance.SecretFont);
            CardBackgroundRenderer.Draw(canvas,w,h,appearance,CardBackgroundRenderer.Resolve(appearance,"empty"));
            hits?.Add(new("background","empty-background",new SKRect(0,0,w,h)));
            CardSkiaRenderer.DrawBack(canvas,w,h,appearance,KpcArchiveDataRenderer.PresentationPart(front),
                hits,front.Anonymized,front.ModificationDate,authOverride:"DATA");
            return;
        }
        if(side.Calibration is null)
        {
            KpcArchiveDataRenderer.Draw(canvas,side,appearance,reverse,hits);
            return;
        }
        double mm=side.QrSideMm;
        KpcLimits.Require(mm<=appearance.WidthMm-4 && mm<=appearance.HeightMm-28 && mm/side.ModuleCount+1e-10>=side.MinModuleMm,KpcError.Limit);
        float qr=(float)mm*Scale,x=(width-qr)/2,y=(height-qr)/2;
        float unit=qr/side.ModuleCount;
        using var ink=new SKPaint{Color=SKColors.Black,Style=SKPaintStyle.Fill,IsAntialias=false};
        // One nonzero-winding fill for the whole symbol. Independent rectangle
        // painting can introduce compositing seams when a vector consumer
        // antialiases touching edges. Keep the exact same module boundaries;
        // never enlarge black modules into white modules or the quiet zone.
        using var builder=new SKPathBuilder { FillType=SKPathFillType.Winding };
        side.Runs((start,row,length)=>builder.AddRect(new SKRect(
            x+start*unit,y+row*unit,x+(start+length)*unit,y+(row+1)*unit),SKPathDirection.Clockwise));
        using var modules=builder.Detach();
        canvas.DrawPath(modules,ink);
        // All mandatory identifiers are independent of arbitrary record title text.
        // Header/footer are physically separated from the QR quiet zone.
        string font=appearance.LabelFont;
        Center(side.Calibration is not null?"QR TEST":"KPC-1  DATA",(y/Scale-8)*Scale,7.5f,font,"600");
        Center(side.Label,(y/Scale-3)*Scale,9.5f,appearance.TitleFont,appearance.TitleWeight,true);
        Center(side.Calibration is { } test?$"{(test.Binary?"Binary":"Text")} · V{test.Version}-{test.Ecc}":$"{side.Header.Index+1}/{side.Header.Count}   ·   {side.VisualId}   {side.Side}",y+qr+5*Scale,8,font,"600");
        Center(side.Calibration is { } spec?$"50 mm · {spec.Length} B":"QR / Q"+side.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),y+qr+10*Scale,7,font,"400");
        void Center(string value,float baseline,float pt,string family,string weight,bool shorten=false)
        {
            float available=(float)(appearance.WidthMm-4);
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
            while(Measure(value)>available && pt>5)pt-=.5f;
            float measured=Measure(value)*Scale;
            if(measured>available*Scale)throw new KpcException(KpcError.Limit);
            ShapedTextEngine.Draw(canvas,value,(width-measured)/2,baseline,pt*CardLayoutEngine.MmPerPoint*Scale,SKColors.Black,family,weight,0,false);
        }
    }
}
