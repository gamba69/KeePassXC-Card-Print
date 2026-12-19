using KeePassXCCardPrint.Models;
using KeePassXCCardPrint.Services;
using SkiaSharp;

namespace KeePassXCCardPrint.Rendering;

/// <summary>Exercise real card paint geometry on synthetic values, without
/// relying on raster pixel rounding or the old Unicode-space thresholds.</summary>
internal static class GroupedSpacingSelfTests
{
    internal static void Run(Action<bool,string> check)
    {
        // Generate deterministic, entirely fictional data at runtime. Alternating
        // character classes exercise automatic grouping; the first digit is zero
        // and 23 characters give five complete groups plus one partial group.
        string password=string.Concat(Enumerable.Range(0,23).Select(i=>(i%4) switch
        {
            0 => (char)('a'+i/4),
            1 => (char)('0'+i/4),
            2 => (char)('A'+i/4),
            _ => '!'
        }));
        var record=new VaultRecord
        {
            Uuid=Guid.Parse("55555555-1111-2222-3333-444444444444"),
            Title="Grouping fixture", Password=password
        };
        var appearance=new CardAppearance
        {
            WidthMm=86,HeightMm=90,ShowDate=false,EntryIconMode="none",
            GroupLongValues=true,GroupSize=4,GroupMinLength=12,PasswordGroupMode="auto",
            ValueSizePt=8.35,ValueWeight="600",ValueTrackingPt=.12,
            PasswordColor="#B12345",MarkZero=true
        };
        var rule=FieldMappingDefaults.Infer("PASSWORD");
        var mapping=new Dictionary<string,FieldRule>(StringComparer.OrdinalIgnoreCase)
        {
            ["PASSWORD"]=rule
        };
        static CardLine[] Values(IReadOnlyList<PhysicalCard> cards) => cards
            .SelectMany(c=>new[]{c.Front,c.Continuation}).Where(p=>p is not null)
            .SelectMany(p=>p!.Lines).Where(l=>l.Field=="PASSWORD" && l.Kind==CardLineKind.Value).ToArray();

        float previous=-1;
        foreach(double ratio in new[]{0,.1,.2,.55,.6,.65,.7,.75,.8,1,1.25,2})
        {
            appearance.GroupSpaces=ratio;
            var card=CardLayoutEngine.Build([record],appearance,mapping).Single();
            var line=Values([card]).Single();
            check(line.GroupedValue is { Length:6 } &&
                string.Concat(line.GroupedValue)==password,
                "automatic password grouping preserves every character");
            var groups=line.GroupedValue!;
            check(groups.Take(groups.Length-1).All(g=>g.Length==4),
                "password group size and trailing partial group are preserved");

            float font=CardSkiaRenderer.Pt(line.FontPt);
            using var space=ShapedTextEngine.CreateLayout(" ",font,appearance.SecretFont,"600");
            float expected=space.Width*(float)ratio;
            check(Math.Abs(line.GroupGapMm*CardSkiaRenderer.PixelsPerMillimetre-expected)<.001f,
                "password uses the exact global fractional space");
            check(line.GroupGapMm>previous,"each increase of global group spacing increases the physical gap");
            previous=line.GroupGapMm;

            // Observe the actual common render path, including the zero marker
            // and tracking. Every group starts at the previous drawn advance
            // plus exactly the requested gap, with no inserted space glyphs.
            var canvas=new GeometryCanvas();
            CardSkiaRenderer.Draw(canvas,card,appearance,false);
            check(canvas.Groups.Count==groups.Length,"renderer draws each password group separately");
            for(int i=0;i<groups.Length;i++)
            {
                using var shaped=ShapedTextEngine.CreateLayout(groups[i],font,appearance.SecretFont,
                    "600",CardSkiaRenderer.Pt(appearance.ValueTrackingPt),true);
                check(Math.Abs(canvas.Groups[i].Width-shaped.Width)<.001f,
                    "drawn group has the original shaped advance");
                if(i==0)continue;
                var before=canvas.Groups[i-1];
                var after=canvas.Groups[i];
                check(Math.Abs(after.X-before.X-before.Width-expected)<.002f &&
                    after.Baseline==before.Baseline,
                    "every actual inter-group paint interval matches the requested fraction");
            }
            using var scene=CardSkiaRenderer.Record(card,appearance,false);
            check(scene.Width>0,"fractional grouping records a valid vector preview");
        }

        // An explicit field override is intentional; zero in mapping inherits.
        appearance.GroupSpaces=.65;
        rule.GroupSpaces=.35;
        var overridden=Values(CardLayoutEngine.Build([record],appearance,mapping)).Single();
        float spaceMm=CardTextMetrics.MeasureGroupedMm(" ",overridden.FontPt,appearance.SecretFont,"600");
        check(Math.Abs(overridden.GroupGapMm-spaceMm*.35f)<.001f,"field spacing overrides global spacing");
        rule.GroupSpaces=0;
        var inherited=Values(CardLayoutEngine.Build([record],appearance,mapping)).Single();
        check(Math.Abs(inherited.GroupGapMm-spaceMm*.65f)<.001f,"zero field override inherits global spacing");
        check(CardAppearancePresets.CreateMapping("technical")["PASSWORD"].GroupSpaces==0,
            "technical preset inherits its global spacing instead of masking later edits");

        // Narrow cards wrap between original groups; no trailing spacing glyphs
        // are introduced, and the nominal gap is identical on every line.
        appearance.WidthMm=35;rule.Fit="wrap";
        var wrapped=Values(CardLayoutEngine.Build([record],appearance,mapping));
        check(wrapped.Length>1 && wrapped.All(l=>l.GroupedValue is not null &&
            Math.Abs(l.GroupGapMm-inherited.GroupGapMm)<.001f),
            "password wrapping retains exact spacing at its final font size");
        check(wrapped.SelectMany(l=>l.GroupedValue!).SequenceEqual(inherited.GroupedValue!),
            "password wrapping does not cut or duplicate groups that fit the column");

        appearance.WidthMm=86;
        rule.GroupMode="off";
        var plain=Values(CardLayoutEngine.Build([record],appearance,mapping)).Single();
        check(plain.GroupedValue is null && plain.Text==password,"disabled grouping leaves the original value untouched");

        // The smart fit policy may reduce the font, in which case the gap is a
        // fraction of the space at that actual size, not at the original size.
        var sample=inherited.GroupedValue!;
        float nominal=inherited.FontPt;
        float tracking=(float)appearance.ValueTrackingPt;
        float natural=sample.Sum(g=>CardTextMetrics.MeasureGroupedMm(g,nominal,appearance.SecretFont,
            appearance.ValueWeight,tracking,true))+(sample.Length-1)*inherited.GroupGapMm;
        var fitted=GroupedValueLayout.Fit(sample,.65,natural*.9f,nominal,appearance.SecretFont,
            appearance.ValueWeight,tracking,true,"smart",60,115);
        check(fitted.Count==1 && fitted[0].Points<nominal &&
            fitted[0].Groups.SequenceEqual(sample) && Math.Abs(fitted[0].GapMm-
                CardTextMetrics.GroupGapMm(.65,fitted[0].Points,appearance.SecretFont,appearance.ValueWeight))<.001f,
            "smart fitting recomputes exact gap at the final reduced font size");
    }

    private sealed class GeometryCanvas : ICardCanvas
    {
        internal readonly List<(float X,float Baseline,float Width)> Groups=[];
        public void DrawGlyphRuns(ShapedTextLayout layout,float left,float baseline,SKPaint paint)
        {
            if(paint.Color.Equals(new SKColor(0xB1,0x23,0x45)))
                Groups.Add((left,baseline,layout.Width));
        }
        public void Save(){}
        public void Restore(){}
        public void Translate(float x,float y){}
        public void Scale(float x,float y){}
        public void Scale(float scale){}
        public void ClipRect(SKRect rect,SKClipOperation operation,bool antialias){}
        public void ClipRoundRect(SKRoundRect rect,SKClipOperation operation,bool antialias){}
        public void DrawRect(float x,float y,float width,float height,SKPaint paint){}
        public void DrawRect(SKRect rect,SKPaint paint){}
        public void DrawRoundRect(SKRect rect,float radiusX,float radiusY,SKPaint paint){}
        public void DrawLine(float x0,float y0,float x1,float y1,SKPaint paint){}
        public void DrawCircle(float x,float y,float radius,SKPaint paint){}
        public void DrawPath(SKPath path,SKPaint paint){}
        public void DrawBitmap(SKBitmap bitmap,SKRect destination,SKSamplingOptions sampling){}
        public void DrawPicture(SKPicture picture){}
    }
}
