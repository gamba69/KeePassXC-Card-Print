using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using KeePassXCCardPrint.Models;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.Rendering;

public enum CardLineKind { Title, Label, Value, Meta, Recovery, Qr, Section, Gap }
public sealed record CardLine(CardLineKind Kind, string Text, float HeightMm, float FontPt = 0,
    string Role = "text", string Field = "", string? QrUri = null,
    string? Label = null, string Section = "", string Weight = "inherit", double? TrackingPt = null,
    string[]? Cells = null, bool QrInline = false, string? QrMetadata = null, float QrValuePt = 0,
    string[][]? QrGroupedRows = null, float QrGroupGapMm = 0,
    string[]? GroupedValue = null, float GroupGapMm = 0,
    bool RecoveryGrouped = false, float RecoveryGroupGapMm = 0,
    float QrFirstBlackRowFraction = 0, string? ProseAlignment = null, bool ParagraphFinal = true,
    bool QrStrict = false, string QrPosition = "center", string QrEcc = "Q");
public sealed record CardPart(VaultRecord Record, IReadOnlyList<CardLine> Lines, int Number, int Total, int UuidLength = 12);
public sealed record PhysicalCard(CardPart Front, CardPart? Continuation)
{
    internal KeePassXCCardPrint.Archive.KpcPrintedSide? ArchiveFront { get; init; }
    internal KeePassXCCardPrint.Archive.KpcPrintedSide? ArchiveBack { get; init; }
    internal bool IsArchive => ArchiveFront is not null;
}

/// <summary>Physical card compositor. All text widths are measured with the real Skia fonts.
/// Layout and rendering use identical typefaces; only presentation strings are grouped,
/// never the original KDBX fields. Parts are RAM-only, no print spool or file writes.</summary>
public static class CardLayoutEngine
{
    public const float MmPerPoint = CardTextMetrics.MmPerPoint;
    public static float DensityScale(CardAppearance a) => a.Density switch
    { "compact"=>.90f, "large" or "spacious"=>1.12f, _=>1f };
    private sealed record Field(string Name,string Value,FieldRule Rule,int Index);
    private static readonly string[] OtpMetaNames = ["account","issuer","algorithm","digits","period","counter","encoder","parameters","settings"];

    public static float HeaderHeight(CardAppearance a,VaultRecord record) =>
        CardHeaderLayout.Measure(a,record).ContentY;

    public static float ContentHeight(CardAppearance a,VaultRecord record) =>
        (float)(a.HeightMm-a.FooterBottomInsetMm-a.FooterHeightMm-.9)-HeaderHeight(a,record);

    public static IReadOnlyList<PhysicalCard> Build(IReadOnlyList<VaultRecord> records,
        CardAppearance a, IReadOnlyDictionary<string,FieldRule> mapping,
        IReadOnlyList<VaultRecord>? knownRecords = null, CancellationToken cancellationToken = default)
    {
        if(!double.IsFinite(a.WidthMm)||!double.IsFinite(a.HeightMm)||
           a.WidthMm is <35 or >205 || a.HeightMm is <45 or >292 ||
           !double.IsFinite(a.PaddingMm)||a.PaddingMm<0 || a.PaddingMm>15)
            throw new InvalidOperationException("Недопустимая геометрия карточки.");
        if(a.RecoveryColumns is <1 or >3) throw new InvalidOperationException("Недопустимое число колонок кодов.");
        var prefixLengths=CardUuidFormatter.UniquePrefixLengths(knownRecords??records,a.FooterUuidLength);
        // Independent records have no layout dependency. Compute them concurrently while
        // keeping deterministic input order; duplex pairing across records is a final pass.
        var ordered=new PhysicalCard[records.Count][];
        var options=new ParallelOptions
        {
            CancellationToken=cancellationToken,
            MaxDegreeOfParallelism=Math.Clamp(Environment.ProcessorCount-1,1,8)
        };
        Parallel.For(0,records.Count,options,index =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var record=records[index];
            float height=ContentHeight(a,record);
            if(height<5)throw new InvalidOperationException("Недостаточно места для содержимого карточки.");
            var rows=BuildLines(record,a,mapping);
            var parts=CardPagination.Paginate(rows,height,a,mapping);
            if(a.NotesMode=="optional" && rows.Any(l=>l.Field.Equals("NOTES",StringComparison.OrdinalIgnoreCase)))
            {
                var without=CardPagination.Paginate(rows.Where(l=>!l.Field.Equals("NOTES",StringComparison.OrdinalIgnoreCase)).ToList(),height,a,mapping);
                if(without.Count<parts.Count)parts=without;
            }
            if(a.RecoveryAutosize && rows.Any(l=>l.Kind==CardLineKind.Recovery))
            {
                int baseline=parts.Count;
                // Enlarge only while card count is unchanged. Do not sacrifice one code.
                for(float size=(float)a.RecoveryMaxFontPt;size>Math.Max(a.RecoveryMinFontPt,a.ValueSizePt*.88)+.01;size-=.25f)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        var bigger=BuildLines(record,a,mapping,size);
                        var trial=CardPagination.Paginate(bigger,height,a,mapping);
                        if(trial.Count<=baseline){rows=bigger;parts=trial;break;}
                    }
                    catch(InvalidOperationException) { /* test a smaller size */ }
                }
            }
            if(a.AdaptiveFieldGaps && a.AdaptiveGapMaxMm>0)
                parts=parts.Select(p=>ExpandGaps(p,height,(float)a.AdaptiveGapMaxMm)).ToList();
            // Records without printable fields do not generate header-only cards.
            if(parts.Count==0)
            {
                ordered[index]=[];
                return;
            }
            int uniqueLength=prefixLengths.TryGetValue(record.Uuid,out int calculated)
                ? calculated : Math.Clamp(a.FooterUuidLength,4,32);
            var counted=parts.Select((lines,i)=>new CardPart(record,lines,i+1,parts.Count,uniqueLength)).ToList();
            var physical=new List<PhysicalCard>();
            for(int i=0;i<counted.Count;i++)
            {
                CardPart? continuation = null;
                if(a.DuplexEnabled && a.DuplexContinuation && i+1<counted.Count)
                    continuation=counted[++i];
                physical.Add(new PhysicalCard(counted[continuation is null?i:i-1],continuation));
            }
            // Do not append from concurrent workers: iteration order must remain stable.
            ordered[index]=physical.ToArray();
        });
        var cards=new List<PhysicalCard>();
        foreach(var group in ordered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            cards.AddRange(group);
        }
        if(a.DuplexEnabled && a.DuplexCombineDifferent)
        {
            var merged=new List<PhysicalCard>();
            for(int i=0;i<cards.Count;i++)
            {
                var current=cards[i];
                if(i+1<cards.Count && current.Continuation is null && cards[i+1].Continuation is null &&
                   current.Front.Total==1 && cards[i+1].Front.Total==1 &&
                   !ReferenceEquals(current.Front.Record,cards[i+1].Front.Record))
                    merged.Add(new PhysicalCard(current.Front,cards[++i].Front));
                else merged.Add(current);
            }
            return merged;
        }
        return cards;
    }

    private static List<CardLine> ExpandGaps(List<CardLine> lines,float allowed,float maximum)
    {
        float spare=Math.Max(0,allowed-lines.Sum(l=>l.HeightMm)-.35f);
        var indexes=Enumerable.Range(0,lines.Count).Where(i=>lines[i].Kind==CardLineKind.Gap &&
            lines.Skip(i+1).Any(l=>l.Kind!=CardLineKind.Gap)).ToArray();
        if(indexes.Length==0 || spare<=0)return lines;
        float grow=Math.Min(maximum,spare/indexes.Length);
        var set=new HashSet<int>(indexes);
        return lines.Select((l,i)=>set.Contains(i)?l with {HeightMm=l.HeightMm+grow}:l).ToList();
    }

    private static float RequiredQrSide(string payload,FieldRule rule,float width,float height,string field,int density)
    {
        try { return QrPrintPolicy.RequiredSide(payload,rule,width,height,density); }
        catch(InvalidOperationException ex)
        { throw new InvalidOperationException(ex.Message+$" Поле: «{field}».",ex); }
    }

    private static string Family(Field f,CardAppearance a) => a.SecretFont;
    private static string Weight(Field f,CardAppearance a)=>f.Rule.ValueWeight=="inherit"?a.ValueWeight:f.Rule.ValueWeight;
    private static float Tracking(Field f,CardAppearance a)=>(float)(f.Rule.ValueTrackingPt??a.ValueTrackingPt);
    private static float Height(float pt,CardAppearance a,float multiplier=1.35f) =>
        Math.Max(2.1f,pt*MmPerPoint*(float)Math.Clamp(a.LineSpacing,.8,2)*multiplier);
    private static string Title(Field f,CardAppearance a) => a.LabelsUpper?f.Rule.Label.ToUpperInvariant():f.Rule.Label;

    // Used by BOTH card layout and drawing. Measure the actual first caption
    // glyphs, so side-aligned QR starts at the visual ink top (not the line box).
    internal static float InlineQrLabelInkTopMm(string text,float fontPt,float rowHeightMm,CardAppearance a)
    {
        if(string.IsNullOrEmpty(text))return 0;
        float fontPx=fontPt*MmPerPoint*CardSkiaRenderer.PixelsPerMillimetre;
        using var font=new SkiaSharp.SKFont(CardTextMetrics.Typeface(a.LabelFont,a.LabelWeight),fontPx);
        font.MeasureText(text,out SkiaSharp.SKRect bounds);
        float top=Math.Min(fontPt*MmPerPoint,rowHeightMm*.82f)+bounds.Top/CardSkiaRenderer.PixelsPerMillimetre;
        return Math.Clamp(top,0,rowHeightMm);
    }

    // Mapping chooses which URL to print. The same selector is used for
    // KeePassXC additional URL attributes, never duplicated in the renderer.
    internal static string ResolveMappedUrl(VaultRecord record, IReadOnlyDictionary<string,FieldRule> map) =>
        UrlSourceSelector.Resolve(record, map.TryGetValue("URL", out var rule) ? rule.UrlSource : "fallback");

    private static List<CardLine> BuildLines(VaultRecord entry,CardAppearance a,
        IReadOnlyDictionary<string,FieldRule> map,float? recoverySize=null)
    {
        var fields=new List<Field>();int stable=0;
        void Add(string name,string? value,bool enabled)
        {
            if(!enabled)return;
            var rule=map.TryGetValue(name,out var r)?r:FieldMappingDefaults.Infer(name);
            // Visibility never turns an empty value into a printable label.
            // In particular, a blank recovery-code field must not produce a
            // caption-only continuation card, even with Visibility="always".
            if(rule.Visibility=="hidden" || string.IsNullOrWhiteSpace(value))return;
            fields.Add(new Field(name,value,rule,stable++));
        }
        Add("GROUP",entry.Group,a.PrintGroup);
        Add("USERNAME",PhoneLoginFormatter.Format(entry.UserName,
            map.TryGetValue("USERNAME",out var loginRule) && loginRule.PhoneFormat),a.PrintUsername);
        Add("PASSWORD",entry.Password,a.PrintPassword);
        Add("URL", ResolveMappedUrl(entry,map),a.PrintUrl);
        if(a.PrintCustom)foreach(var (key,value) in entry.AdditionalFields)Add(key,value,true);
        // Computed field: never persist the unencrypted .passkey data in a template.
        if (a.PrintCustom && PasskeyExport.HasPasskey(entry))
        {
            var passkeyRule=map.TryGetValue(PasskeyExport.FieldName,out var configured)
                ? configured : FieldMappingDefaults.Infer(PasskeyExport.FieldName);
            if (passkeyRule.Visibility!="hidden")
                Add(PasskeyExport.FieldName,PasskeyExport.Create(entry),true);
        }
        Add("NOTES",entry.Notes,a.PrintNotes);
        fields=fields.OrderBy(x=>FieldMappingDefaults.SectionRank(x.Rule.Section)).ThenBy(x=>x.Rule.Order).ThenBy(x=>x.Index).ToList();
        var result=new List<CardLine>();
        string lastSection="";float density=DensityScale(a);
        float width=(float)(a.WidthMm-2*a.PaddingMm);
        float labelPt=(float)a.LabelSizePt*density;
        float labelH=Height(labelPt,a,1.25f);
        // Independently of custom sort order, OTP metadata follows its secret.
        // Metadata without a corresponding secret is still printed normally.
        var consumed=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(a.OtpCompact)
            foreach(var secretField in fields.Where(f=>OtpKind(f.Name,f.Rule)=="secret"))
            {
                var family=secretField.Name.StartsWith("HOTP",StringComparison.OrdinalIgnoreCase)?"HOTP":"TOTP";
                foreach(var detail in fields.Where(f=>OtpKind(f.Name,f.Rule)=="meta" &&
                    f.Rule.Section==secretField.Rule.Section &&
                    f.Name.StartsWith(family,StringComparison.OrdinalIgnoreCase)))
                    consumed.Add(detail.Name);
            }
        foreach(var f in fields)
        {
            if(consumed.Contains(f.Name))continue;
            // Create labels and section headings only for fields with content.
            // When a formatting rule yields no printable payload, roll back
            // the entire field block, including its caption and spacing.
            int blockStart=result.Count;
            string previousSection=lastSection;
            string? otpType=OtpKind(f.Name,f.Rule);
            var details=new List<Field>();
            if(a.OtpCompact && otpType=="secret")
            {
                string mode=f.Name.StartsWith("HOTP",StringComparison.OrdinalIgnoreCase)?"HOTP":"TOTP";
                details=fields.Where(other=>other.Index!=f.Index && OtpKind(other.Name,other.Rule)=="meta" &&
                    other.Rule.Section==f.Rule.Section && other.Name.StartsWith(mode,StringComparison.OrdinalIgnoreCase))
                    .OrderBy(other=>other.Rule.Order).ToList();
                foreach(var detail in details)consumed.Add(detail.Name);
            }
            if(a.SectionHeadings && lastSection!=f.Rule.Section)
                result.Add(new CardLine(CardLineKind.Section,SectionLabel(f.Rule.Section),labelH+1,labelPt,Field:f.Name,Section:f.Rule.Section));
            lastSection=f.Rule.Section;
            string label=Title(f,a);
            int beforeFieldLabel=result.Count;
            if(f.Rule.ShowLabel && a.LabelsPosition!="left")
                foreach(var l in CardTextMetrics.WrapExact(label,width,labelPt,a.LabelFont,a.LabelWeight))
                    result.Add(new CardLine(CardLineKind.Label,l,labelH,labelPt,Field:f.Name,Section:f.Rule.Section));
            if (f.Rule.QrMode=="qr")
            {
                AppendGenericQr(result,f,entry,a,width);
                AddGap(result,f,a,density);
                continue;
            }
            if(f.Rule.Role=="codes")
            {
                AddRecovery(result,f,a,width,density,recoverySize);
                if (f.Rule.QrMode=="both") AppendGenericQr(result,f,entry,a,width);
                if(!HasPayload(result,blockStart))
                {
                    result.RemoveRange(blockStart,result.Count-blockStart);
                    lastSection=previousSection;
                    continue;
                }
                AddGap(result,f,a,density);
                continue;
            }
            string value=DisplayValue(f);
            string face=Family(f,a),weight=Weight(f,a);
            float tracking=Tracking(f,a);
            bool isNotes=f.Name.Equals("NOTES",StringComparison.OrdinalIgnoreCase)||f.Rule.Role=="multiline";
            float pt=(float)((isNotes && a.NotesMode is "small" or "optional" ? a.NotesSizePt :
                isNotes ? a.ValueSizePt*.93 : a.ValueSizePt) * density*f.Rule.ValueSizePct/100.0);
            var leftLabel=f.Rule.ShowLabel && a.LabelsPosition=="left" && !isNotes ? label:null;
            float dataWidth=leftLabel is null?width:width*(1-Math.Clamp(a.LabelColumnPct,15,55)/100f)-1.2f;
            if(dataWidth<=2)throw new InvalidOperationException("Слишком узкая колонка значений.");
            string? metadata=null;
            if(details.Count>0)
                metadata=string.Join(" · ",details.Select(d=>OtpCaption(d.Name)+": "+d.Value));
            // Unmodified OTP mappings retain legacy QR rendering. Per-field QR
            // settings opt in to the same physical policy used by other fields.
            bool mappedOtp=otpType=="secret" && (f.Rule.QrOtpOverride || f.Rule.QrMode!="text");
            bool otpQrEnabled=otpType=="secret" &&
                (mappedOtp ? f.Rule.QrMode=="both" : a.TotpQrEnabled);
            string otpQrPosition=mappedOtp ? f.Rule.QrPosition : a.TotpQrPosition;
            float qrSize=0, legacyMinimum=0;
            bool hasOtpQr=otpQrEnabled && TryQrUri(entry,f.Name,out _);
            float otpCapacity=hasOtpQr?ContentHeight(a,entry):0;
            bool inlineQr=hasOtpQr && otpQrPosition is "left" or "right";
            if(hasOtpQr && TryQrUri(entry,f.Name,out var otpPayload))
            {
                if(mappedOtp)
                    qrSize=RequiredQrSide(otpPayload,f.Rule,width,otpCapacity-1,f.Name,a.ApplicationQrDensity);
                else
                {
                    // Appearance stores a preferred size, not a strict mapped size.
                    // First reserve the actual scanner-safe minimum (including quiet zone).
                    legacyMinimum=RequiredQrSide(otpPayload,new FieldRule
                    {
                        QrEcc="M", QrMinModuleMm=.35,
                        QrSizeMm=double.IsFinite(a.TotpQrMinHeightMm)?Math.Max(0,a.TotpQrMinHeightMm):14
                    },width,otpCapacity-1,f.Name,a.ApplicationQrDensity);
                    float preferred=double.IsFinite(a.TotpQrHeightMm)?(float)a.TotpQrHeightMm:28;
                    qrSize=Math.Max(legacyMinimum,Math.Min(preferred,Math.Min(width,otpCapacity-1)));
                }
            }
            float qrTextWidth=width-qrSize-2;
            string[][]? groupedQrRows=null;
            float qrGapMm=0;
            List<string>? textRows=null;
            if(inlineQr && qrTextWidth>=6)
            {
                if(ShouldGroup(f,a,f.Value) && OtpCanGroup(f.Value))
                {
                    int groupSize=f.Rule.GroupSize>=2?f.Rule.GroupSize:a.GroupSize;
                    double groupGap=f.Rule.GroupSpaces>0?f.Rule.GroupSpaces:a.GroupSpaces;
                    groupedQrRows=PackOtpGroups(f.Value,groupSize,groupGap,qrTextWidth,pt,face,weight,
                        tracking,out qrGapMm,a.MarkZero);
                    // If even two entire groups cannot fit next to QR, a below-text QR is cleaner.
                    if(groupedQrRows is null || groupedQrRows.Any(row=>row.Length<2))inlineQr=false;
                }
                else
                {
                    textRows=CardTextMetrics.WrapExact(f.Value,qrTextWidth,pt,face,weight,tracking);
                    if(textRows.Count>3)inlineQr=false;
                }
            }
            else inlineQr=false;
            // Keep the caption on one line beside the QR. If the text column
            // cannot hold it, preserve the classic full-width label + below QR.
            if(inlineQr && f.Rule.ShowLabel &&
               CardTextMetrics.MeasureMm(label,labelPt,a.LabelFont,a.LabelWeight)>qrTextWidth*1.03f)
                inlineQr=false;
            bool inlinePlaced=false;
            if(inlineQr && TryQrUri(entry,f.Name,out var qr))
            {
                textRows??=groupedQrRows!.Select(row=>string.Join(" ",row)).ToList();
                // QRCodeData.ModuleMatrix includes a required white scanner quiet
                // zone. Align the first BLACK QR row with the caption's visible
                // ink top: aligning the white outer box is visually incorrect.
                // Keep that white zone intact for reliable scanning.
                // Preserve the original caption until the inline placement is accepted.
                var labelRows=f.Rule.ShowLabel ? new List<string>{label} : new List<string>();
                float captionHeight=labelRows.Count*labelH;
                float blackRowFraction=CardSkiaRenderer.QrFirstBlackRowFraction(qr,
                    mappedOtp ? f.Rule.QrEcc : "M");
                float labelInkTop=labelRows.Count>0
                    ? InlineQrLabelInkTopMm(labelRows[0],labelPt,labelH,a):0;
                float blackTop=qrSize*blackRowFraction;
                float textShift=labelRows.Count>0 ? Math.Max(0,blackTop-labelInkTop):0;
                float qrShift=labelRows.Count>0 ? Math.Max(0,labelInkTop-blackTop):0;
                float textHeight=textRows.Count*Height(pt,a);
                var metaRows=OtpMetadataRows(details,qrTextWidth,labelPt,a).ToArray();
                float metaHeight=metaRows.Length*Height(labelPt,a,1.25f);
                float blockHeight=Math.Max(qrShift+qrSize,
                    textShift+captionHeight+textHeight+metaHeight)+1;
                float sectionHeight=result.Skip(blockStart).Take(beforeFieldLabel-blockStart).Sum(l=>l.HeightMm);
                if(sectionHeight+blockHeight<=otpCapacity+.001f)
                {
                    result.RemoveRange(beforeFieldLabel,result.Count-beforeFieldLabel);
                    result.Add(new CardLine(CardLineKind.Qr,string.Join("\n",textRows),blockHeight,
                        qrSize,"totp",f.Name,qr,labelRows.Count>0?string.Join("\n",labelRows):null,
                        f.Rule.Section,weight,tracking,null,true,
                        string.Join("\n",metaRows),pt,groupedQrRows,qrGapMm,
                        QrFirstBlackRowFraction:blackRowFraction,
                        QrStrict:mappedOtp,QrPosition:otpQrPosition,
                        QrEcc:mappedOtp ? f.Rule.QrEcc : "M"));
                    inlinePlaced=true;
                }
            }
            if(!inlinePlaced)
            {
                // TOTP is always grouped at complete boundaries. This also covers a
                // centered/below-value QR or an automatic fallback from an inline QR.
                float normalGapMm=0;
                string[][]? normalOtpGroups=null;
                if(otpType=="secret" && ShouldGroup(f,a,f.Value) && OtpCanGroup(f.Value))
                    normalOtpGroups=PackOtpGroups(f.Value,f.Rule.GroupSize>=2?f.Rule.GroupSize:a.GroupSize,
                        f.Rule.GroupSpaces>0?f.Rule.GroupSpaces:a.GroupSpaces,dataWidth,pt,face,weight,
                        tracking,out normalGapMm,a.MarkZero);
                // A phone-formatted USERNAME uses the SAME measured fractional gap
                // as secret/TOTP groups. Literal spaces are kept only in diagnostic
                // CardLine.Text; Skia never draws them as full-width glyphs.
                string[][]? phoneRows=null;
                float phoneGapMm=0;
                if(f.Name.Equals("USERNAME",StringComparison.OrdinalIgnoreCase) && f.Rule.PhoneFormat &&
                   PhoneLoginFormatter.PrintableGroups(value) is { Length: > 1 } phoneGroups)
                {
                    // A phone should be compact even with noncompact appearance spacing
                    // preset whose general group gap defaults to 1 full space.
                    // An explicit USERNAME group-spacing override takes priority.
                    double phoneSpacing=f.Rule.GroupSpaces>0?f.Rule.GroupSpaces:
                        Math.Min(a.GroupSpaces,.2);
                    phoneRows=PackMeasuredGroups(phoneGroups,phoneSpacing,
                        dataWidth,pt,face,weight,tracking,out phoneGapMm,a.MarkZero);
                }
                var valueGroups=normalOtpGroups is not null || phoneRows is not null
                    ? null : SplitValueGroups(f,a,value);
                bool first=true;
                if(phoneRows is not null)
                {
                    foreach(var groups in phoneRows)
                    {
                        result.Add(new CardLine(CardLineKind.Value,string.Join(" ",groups),Height(pt,a),pt,
                            f.Rule.Role,f.Name,Label:first?leftLabel:null,Section:f.Rule.Section,
                            Weight:weight,TrackingPt:tracking,GroupedValue:groups,GroupGapMm:phoneGapMm));
                        first=false;
                    }
                }
                else if(normalOtpGroups is not null)
                {
                    foreach(var groups in normalOtpGroups)
                    {
                        result.Add(new CardLine(CardLineKind.Value,string.Join(" ",groups),Height(pt,a),pt,
                            f.Rule.Role,f.Name,Label:first?leftLabel:null,Section:f.Rule.Section,
                            Weight:weight,TrackingPt:tracking,GroupedValue:groups,GroupGapMm:normalGapMm));
                        first=false;
                    }
                }
                else if(valueGroups is not null)
                {
                    double ratio=f.Rule.GroupSpaces>0?f.Rule.GroupSpaces:a.GroupSpaces;
                    foreach(var row in GroupedValueLayout.Fit(valueGroups,ratio,dataWidth,pt,face,weight,
                        tracking,a.MarkZero,f.Rule.Fit,a.ShortFitMinPct,a.SplitBoostPct))
                    {
                        result.Add(new CardLine(CardLineKind.Value,string.Join(" ",row.Groups),Height(row.Points,a),
                            row.Points,f.Rule.Role,f.Name,Label:first?leftLabel:null,Section:f.Rule.Section,
                            Weight:weight,TrackingPt:tracking,GroupedValue:row.Groups,GroupGapMm:row.GapMm));
                        first=false;
                    }
                }
                else if(isNotes && FieldMappingDefaults.SupportsProseAlignment(f.Name, f.Rule.Role) && otpType is null &&
                    (FieldMappingDefaults.ResolveHyphenation(f.Rule,a) || FieldMappingDefaults.ResolveAlignment(f.Rule,a) is "center" or "right" or "justify"))
                {
                    foreach(var line in ProseLayout.Wrap(value,dataWidth,pt,face,weight,tracking,
                        FieldMappingDefaults.ResolveHyphenation(f.Rule,a),FieldMappingDefaults.ResolveHyphenLanguage(f.Rule,a)))
                        result.Add(new CardLine(CardLineKind.Value,line.Text,Height(pt,a),pt,f.Rule.Role,f.Name,
                            Section:f.Rule.Section,Weight:weight,TrackingPt:tracking,
                            ProseAlignment:FieldMappingDefaults.ResolveAlignment(f.Rule,a),ParagraphFinal:line.ParagraphFinal));
                }
                else
                {
                    var pieces=isNotes?
                        CardTextMetrics.WrapExact(value,dataWidth,pt,face,weight,tracking).Select(v=>(v,pt)).ToList():
                        CardTextMetrics.Fit(value,dataWidth,pt,face,weight,f.Rule.Fit,a.ShortFitMinPct,a.SplitBoostPct,tracking);
                    foreach(var (str,size) in pieces)
                    {
                        result.Add(new CardLine(CardLineKind.Value,str,Height(size,a),size,f.Rule.Role,f.Name,
                            Label:first?leftLabel:null,Section:f.Rule.Section,Weight:weight,TrackingPt:tracking));
                        first=false;
                    }
                }
                if(metadata is not null)
                    foreach(var line in OtpMetadataRows(details,width,labelPt,a))
                        result.Add(new CardLine(CardLineKind.Meta,line,Height(labelPt,a),labelPt,Field:f.Name,Section:f.Rule.Section));
                if(otpQrEnabled && TryQrUri(entry,f.Name,out var qrUri))
                {
                    // Measure every existing row of the OTP block, including any
                    // section heading, label and metadata. Fit only against an
                    // EMPTY side: never shrink to fill a preceding field's remainder.
                    if(!mappedOtp)
                    {
                        float textHeight=result.Skip(blockStart).Sum(l=>l.HeightMm);
                        float available=otpCapacity-textHeight-1;
                        if(available+.001f<legacyMinimum)
                            throw new InvalidOperationException($"QR не помещается: для блока OTP требуется {textHeight+legacyMinimum+1:0.0} мм, доступно {otpCapacity:0.0} мм. Поле: «{f.Name}».");
                        qrSize=Math.Max(legacyMinimum,Math.Min(qrSize,available));
                    }
                    result.Add(new CardLine(CardLineKind.Qr,"",qrSize+1,qrSize,"totp",f.Name,qrUri,
                        Section:f.Rule.Section,QrStrict:mappedOtp,QrPosition:otpQrPosition,
                        QrEcc:mappedOtp ? f.Rule.QrEcc : "M"));
                }
            }
            if (f.Rule.QrMode=="both" && otpType!="secret") AppendGenericQr(result,f,entry,a,width);
            if(!HasPayload(result,blockStart))
            {
                result.RemoveRange(blockStart,result.Count-blockStart);
                lastSection=previousSection;
                continue;
            }
            AddGap(result,f,a,density);
        }
        return result;
    }

    // Generic QR is an indivisible physical block. It never inherits the legacy
    // OTP shrink-to-fit path or its position/text layout.
    private static void AppendGenericQr(List<CardLine> result, Field field, VaultRecord record,
        CardAppearance appearance, float width)
    {
        string payload=field.Value;
        if (field.Rule.Role=="totp" && TryQrUri(record,field.Name,out var otpUri))
            payload=otpUri;
        float size=RequiredQrSide(payload,field.Rule,width,ContentHeight(appearance,record)-1,field.Name,appearance.ApplicationQrDensity);
        // Standalone QR needs its own caption even in left-label mode or when
        // preceded by a splittable text representation of the same field.
        if(field.Rule.ShowLabel && (result.Count==0 || result[^1].Kind!=CardLineKind.Label ||
            !result[^1].Field.Equals(field.Name,StringComparison.OrdinalIgnoreCase)))
        {
            float pt=(float)appearance.LabelSizePt*DensityScale(appearance);
            foreach(var line in CardTextMetrics.WrapExact(Title(field,appearance),width,pt,appearance.LabelFont,appearance.LabelWeight))
                result.Add(new CardLine(CardLineKind.Label,line,Height(pt,appearance,1.25f),pt,
                    Field:field.Name,Section:field.Rule.Section));
        }
        result.Add(new CardLine(CardLineKind.Qr,"",size+1,size,field.Rule.Role,
            field.Name,payload,Section:field.Rule.Section,QrStrict:true,
            QrPosition:field.Rule.QrPosition,QrEcc:field.Rule.QrEcc));
    }

    // Only real values contribute to layout, pagination, and page numbering.
    // Captions, section headings, and spacing are not printable payloads.
    internal static bool HasPayload(IReadOnlyList<CardLine> lines,int start=0)
    {
        for(int i=start;i<lines.Count;i++)
        {
            var line=lines[i];
            if(line.Kind==CardLineKind.Value &&
               (!string.IsNullOrWhiteSpace(line.Text) ||
                line.GroupedValue?.Any(v=>!string.IsNullOrWhiteSpace(v))==true))
                return true;
            if(line.Kind==CardLineKind.Recovery &&
               line.Cells?.Any(v=>!string.IsNullOrWhiteSpace(v))==true)
                return true;
            if(line.Kind==CardLineKind.Qr && !string.IsNullOrWhiteSpace(line.QrUri))
                return true;
            if(line.Kind==CardLineKind.Meta && !string.IsNullOrWhiteSpace(line.Text))
                return true;
        }
        return false;
    }

    // Preserve preformatted seeds verbatim instead of inserting new group delimiters.
    private static bool OtpCanGroup(string secret) => secret.Length>0 &&
        !secret.Any(c=>char.IsWhiteSpace(c) || c is '-' or '=' or '\uE000');

    // Packs *whole* groups for the narrow column beside an OTP QR.
    // Gaps are measured as a precise fraction of a real space glyph: no U+200A/U+2009
    // fallback, no wrap inside whitespace and no trailing invisible separators.
    internal static string[][]? PackOtpGroups(string secret,int groupSize,double ratio,float widthMm,
        float fontPt,string family,string weight,float trackingPt,out float gapMm,bool markZero=false)
    {
        gapMm=0;
        if(widthMm<=0 || groupSize<2 || groupSize>16 || secret.Length==0)return null;
        var chars=secret.EnumerateRunes().Select(r=>r.ToString()).ToArray();
        var groups=Enumerable.Range(0,(chars.Length+groupSize-1)/groupSize)
            .Select(i=>string.Concat(chars.Skip(i*groupSize).Take(groupSize))).ToArray();
        if(groups.Length==0)return null;
        gapMm=CardTextMetrics.GroupGapMm(ratio,fontPt,family,weight);
        float[] widths=groups.Select(g=>CardTextMetrics.MeasureGroupedMm(g,fontPt,family,weight,trackingPt,markZero)).ToArray();
        if(widths.Any(w=>w>widthMm+.0001f))return null;
        var rows=new List<string[]>();
        // Balance the rows: e.g. 8 groups at up to 3 per line -> 3/3/2;
        // 7 groups -> 3/2/2 (not 3/3/1 with a lonely last group).
        float widest=widths.Max();
        int perRow=Math.Max(1,(int)Math.Floor((widthMm+gapMm)/(widest+gapMm)));
        perRow=Math.Min(perRow,groups.Length);
        int rowCount=(groups.Length+perRow-1)/perRow;
        int small=groups.Length/rowCount, extra=groups.Length%rowCount;
        int offset=0;
        for(int i=0;i<rowCount;i++)
        {
            int count=small+(i<extra?1:0);
            if(widths.Skip(offset).Take(count).Sum()+gapMm*(count-1)>widthMm+.0001f)
                return null;
            rows.Add(groups.Skip(offset).Take(count).ToArray());
            offset+=count;
        }
        return rows.ToArray();
    }

    // Phone groups have unequal lengths (+country, (area), subscriber blocks).
    // Measure the glyphs themselves and insert physical gaps, not U+0020 or thin
    // Unicode spaces. For narrow cards choose the fewest rows that fit; within
    // that count, prefer balanced rows over a stranded final group.
    internal static string[][]? PackMeasuredGroups(string[] groups,double ratio,float widthMm,
        float sizePt,string family,string weight,float trackingPt,out float gapMm,bool markZero=false)
    {
        gapMm=0;
        if(groups.Length is < 2 or > 10 || widthMm<=0 || !double.IsFinite(ratio))return null;
        gapMm=CardTextMetrics.GroupGapMm(ratio,sizePt,family,weight);
        var widths=groups.Select(g=>CardTextMetrics.MeasureGroupedMm(g,sizePt,family,weight,trackingPt,markZero)).ToArray();
        if(widths.Any(w=>w>widthMm+.0001f))return null;
        string[][]? best=null;
        int bestRows=int.MaxValue;
        double bestScore=double.PositiveInfinity;
        for(int mask=0;mask<(1<<(groups.Length-1));mask++)
        {
            var segments=new List<string[]>();
            var start=0;
            bool fits=true;
            double score=0;
            for(int i=0;i<groups.Length;i++)
            {
                if(i<groups.Length-1 && (mask&(1<<i))==0)continue;
                int count=i-start+1;
                float lineWidth=widths.Skip(start).Take(count).Sum()+gapMm*(count-1);
                if(lineWidth>widthMm+.0001f){fits=false;break;}
                segments.Add(groups[start..(i+1)]);
                double slack=Math.Max(0,widthMm-lineWidth);
                score+=slack*slack;
                if(count==1 && groups.Length>1)score+=widthMm*widthMm;
                start=i+1;
            }
            if(!fits)continue;
            if(segments.Count<bestRows || (segments.Count==bestRows && score<bestScore))
            {
                best=segments.ToArray();bestRows=segments.Count;bestScore=score;
            }
        }
        return best;
    }

    private static IEnumerable<string> OtpMetadataRows(IReadOnlyList<Field> fields,float widthMm,float sizePt,CardAppearance a)
    {
        string current="";
        foreach(var field in fields)
        {
            string part=OtpCaption(field.Name)+": "+field.Value;
            string joined=current.Length==0?part:current+" · "+part;
            if(CardTextMetrics.MeasureMm(joined,sizePt,a.LabelFont,a.LabelWeight)<=widthMm)
            {
                current=joined;
                continue;
            }
            if(current.Length>0){yield return current;current="";}
            if(CardTextMetrics.MeasureMm(part,sizePt,a.LabelFont,a.LabelWeight)<=widthMm)
                current=part;
            else
                foreach(string fragment in CardTextMetrics.WrapExact(part,widthMm,sizePt,a.LabelFont,a.LabelWeight))
                    yield return fragment;
        }
        if(current.Length>0)yield return current;
    }

    private static void AddGap(List<CardLine> lines,Field f,CardAppearance a,float density)
    { if(a.FieldGapPt>0)lines.Add(new CardLine(CardLineKind.Gap,"",(float)a.FieldGapPt*density*MmPerPoint,Field:f.Name)); }

    private static void AddRecovery(List<CardLine> result,Field f,CardAppearance a,float width,float density,float? sizeOverride)
    {
        var codes=f.Value.Replace("\r\n","\n").Replace('\r','\n').Split('\n')
            .Where(s=>!string.IsNullOrWhiteSpace(s)).ToArray();
        if(codes.Length==0)return;

        float size=(sizeOverride??(float)(a.ValueSizePt*.88))*density*f.Rule.ValueSizePct/100f;
        // KeePassXC recovery codes sometimes already contain spaces between digit
        // clusters. Normalize those display separators before applying the user gap.
        static string NormalizeRecoveryCode(string code) =>
            string.Concat(code.Where(ch=>!char.IsWhiteSpace(ch)));
        bool grouped=codes.All(code=>
            ShouldGroup(f,a,NormalizeRecoveryCode(code)) &&
            OtpCanGroup(NormalizeRecoveryCode(code)) &&
            NormalizeRecoveryCode(code).All(char.IsLetterOrDigit));
        int groupSize=f.Rule.GroupSize>=2?f.Rule.GroupSize:a.GroupSize;
        double groupRatio=f.Rule.GroupSpaces>0?f.Rule.GroupSpaces:a.GroupSpaces;
        var display=grouped?codes.Select(NormalizeRecoveryCode).ToArray():codes;
        string weight=Weight(f,a);
        float tracking=Tracking(f,a);

        var maxColumns = Math.Max(1, Math.Min(a.RecoveryColumns, display.Length));
        RecoveryLayout? best = null;
        for (int columns = 1; columns <= maxColumns; columns++)
        {
            var candidate = BuildRecoveryLayout(display, columns, width, size, a, weight, tracking, grouped, groupSize, groupRatio);
            if (candidate is null) continue;
            if (best is null || candidate.TotalHeight < best.TotalHeight - 0.01f ||
                (Math.Abs(candidate.TotalHeight - best.TotalHeight) < 0.01f && candidate.Columns > best.Columns))
            {
                best = candidate;
            }
        }

        if (best is null)
            throw new InvalidOperationException("Коды восстановления не помещаются по ширине.");

        foreach (var row in best.Rows)
        {
            result.Add(new CardLine(CardLineKind.Recovery, "", row.HeightMm, size,
                f.Rule.Role, f.Name, Section:f.Rule.Section, Weight:weight, TrackingPt:tracking,
                Cells:row.Cells, RecoveryGrouped:grouped, RecoveryGroupGapMm:best.GroupGapMm));
        }
    }

    private sealed record RecoveryRow(string[] Cells, float HeightMm);
    private sealed record RecoveryLayout(int Columns, List<RecoveryRow> Rows, float TotalHeight, float GroupGapMm);

    private static RecoveryLayout? BuildRecoveryLayout(string[] display, int columns, float width, float size,
        CardAppearance a, string weight, float tracking, bool grouped, int groupSize, double groupRatio)
    {
        float gapMm = 1.5f;
        float checkboxMm = a.RecoveryCheckboxes ? 2.8f : 0f;
        float textGapMm = a.RecoveryCheckboxes ? 0.45f : 0f;
        float usableWidth = width - gapMm * (columns - 1);
        if (usableWidth <= 0) return null;
        float columnWidth = usableWidth / columns;
        float textWidth = columnWidth - checkboxMm - textGapMm - .25f;
        if (textWidth < 6f) return null;

        float actualGroupGap=0;
        var wrapped=new string[display.Length][];
        for(int i=0;i<display.Length;i++)
        {
            if(grouped)
            {
                var groups=PackOtpGroups(display[i],groupSize,groupRatio,textWidth,size,
                    a.SecretFont,weight,tracking,out actualGroupGap,a.MarkZero);
                if(groups is null)return null;
                wrapped[i]=groups.Select(line=>string.Join(" ",line)).ToArray();
            }
            else wrapped[i]=CardTextMetrics.WrapExact(display[i],textWidth,size,a.SecretFont,weight,tracking).ToArray();
        }
        var count = new int[columns];
        int baseCount = display.Length / columns, extra = display.Length % columns;
        for (int i = 0; i < columns; i++) count[i] = baseCount + (i < extra ? 1 : 0);
        var offsets = new int[columns];
        for (int i = 1; i < columns; i++) offsets[i] = offsets[i - 1] + count[i - 1];

        var rows = new List<RecoveryRow>();
        float totalHeight = 0;
        for (int r = 0; r < count.Max(); r++)
        {
            var rowCells = new string[columns];
            int maxLines = 1;
            for (int col = 0; col < columns; col++)
            {
                if (r < count[col])
                {
                    var lines = wrapped[offsets[col] + r];
                    rowCells[col] = string.Join("\n", lines);
                    if (lines.Length > maxLines) maxLines = lines.Length;
                }
                else rowCells[col] = string.Empty;
            }
            float rowHeight = Math.Max(1, maxLines) * Height(size, a) + .25f;
            rows.Add(new RecoveryRow(rowCells, rowHeight));
            totalHeight += rowHeight;
        }
        return new RecoveryLayout(columns, rows, totalHeight, actualGroupGap);
    }

    private static bool ShouldGroup(Field f,CardAppearance a,string value)
    {
        string mode=f.Rule.GroupMode=="inherit" ? a.PasswordGroupMode : f.Rule.GroupMode;
        if(mode is "off" or "never")return false;
        if(mode is "on" or "always")return true;
        if(f.Rule.Role=="codes")return true;
        if(!a.GroupLongValues || value.Length<a.GroupMinLength || value.Any(char.IsWhiteSpace))return false;
        if(f.Name is "USERNAME" or "URL" or "GROUP" or "NOTES")return false;
        if(mode=="auto" && f.Name=="PASSWORD")
        {
            if(!value.All(c=>c<128) || value.Contains('-') || value.Contains('_') || value.Contains('/'))return false;
            int lower=value.Count(char.IsLower),upper=value.Count(char.IsUpper),digits=value.Count(char.IsDigit);
            if(Math.Min(lower,Math.Min(upper,digits))<2)return false;
            int changes=0;
            for(int i=1;i<value.Length;i++)if(CharClass(value[i])!=CharClass(value[i-1]))changes++;
            return changes>=Math.Max(7,(int)(value.Length*.45));
        }
        return f.Rule.Role is "secret" or "totp" or "bitlocker";
    }
    private static int CharClass(char c)=>char.IsLower(c)?1:char.IsUpper(c)?2:char.IsDigit(c)?3:4;
    // Keep the same eligibility rules as the old GroupText formatter, but
    // return original characters in groups instead of inserting Unicode
    // separators. Existing literal spaces, hyphens and emails are untouched.
    private static string[]? SplitValueGroups(Field f,CardAppearance a,string value)
    {
        int groupSize=f.Rule.GroupSize>=2?f.Rule.GroupSize:a.GroupSize;
        if(!ShouldGroup(f,a,value) || groupSize is <2 or >16 || value.Length<a.GroupMinLength ||
           value.Any(c=>char.IsWhiteSpace(c)||c=='-'||c=='\uE000') ||
           Regex.IsMatch(value,@"\A[^@\s]+@[^@\s]+\.[^@\s]+\z"))return null;
        var chars=value.EnumerateRunes().Select(r=>r.ToString()).ToArray();
        if(chars.Length<=groupSize)return null;
        return Enumerable.Range(0,(chars.Length+groupSize-1)/groupSize)
            .Select(i=>string.Concat(chars.Skip(i*groupSize).Take(groupSize))).ToArray();
    }

    private static string DisplayValue(Field f) =>
        f.Name.Equals("URL",StringComparison.OrdinalIgnoreCase) || f.Rule.UrlMode!="full" ?
            DisplayUrl(f.Value,f.Rule.UrlMode):f.Value;

    public static string DisplayUrl(string input,string mode)
    {
        if(mode=="full" || !Uri.TryCreate(input,UriKind.Absolute,out var uri))return input;
        string host=uri.Host;
        if(mode=="domain"||uri.HostNameType!=UriHostNameType.Dns)return host;
        var labels=host.Split('.').ToList();
        var prefixes=DomainPrefixStore.Load();
        int suffix=(host.EndsWith(".co.uk",StringComparison.OrdinalIgnoreCase)||
                    host.EndsWith(".com.au",StringComparison.OrdinalIgnoreCase))?3:2;
        while(labels.Count>suffix && prefixes.Contains(labels[0],StringComparer.OrdinalIgnoreCase))labels.RemoveAt(0);
        return string.Join('.',labels);
    }
    private static string SectionLabel(string section)=>section switch
    {"account"=>"ОСНОВНОЕ","auth"=>"ДОСТУП","recovery"=>"ВОССТАНОВЛЕНИЕ",_=>"ДОПОЛНИТЕЛЬНО"};
    private static string? OtpKind(string name,FieldRule rule)
    {
        if(rule.Role!="totp")return null;
        var match=Regex.Match(name,@"^(TOTP|HOTP)[ _-]+(Secret(?: \(.+\))?|Account|Issuer|Algorithm|Digits|Period|Counter|Encoder|Parameters|Settings)$",RegexOptions.IgnoreCase);
        return match.Success?(match.Groups[2].Value.StartsWith("Secret",StringComparison.OrdinalIgnoreCase)?"secret":"meta"):null;
    }
    private static string OtpCaption(string key)=>key.Split(' ',2).Last() switch
    { "Account"=>"Аккаунт", "Issuer"=>"Сервис", "Algorithm"=>"Алгоритм",
      "Digits"=>"Цифр", "Period"=>"Период", "Counter"=>"Счётчик", _=>key };
    private static bool TryQrUri(VaultRecord record,string secretField,out string uri)
    {
        uri="";var f=record.AdditionalFields;
        if(!f.TryGetValue(secretField,out var secret)||string.IsNullOrWhiteSpace(secret))return false;
        secret=Regex.Replace(secret.ToUpperInvariant(),@"[\s=-]","");
        if(!Regex.IsMatch(secret,@"\A[A-Z2-7]{8,}\z"))return false;
        var prefix=secretField.StartsWith("HOTP",StringComparison.OrdinalIgnoreCase)?"HOTP":"TOTP";
        string Read(string name,string fallback)=>f.GetValueOrDefault(prefix+" "+name)??fallback;
        string digits=Read("Digits","6"),period=Read("Period","30"),algo=Read("Algorithm","SHA1");
        if(!int.TryParse(digits,out int d)||d is <4 or >10||
           !int.TryParse(period,out int p)||p is <1 or >3600)return false;
        algo=Regex.Replace(algo.ToUpperInvariant(),"[^A-Z0-9]","");
        if(algo is not ("SHA1" or "SHA256" or "SHA512"))return false;
        if(Read("Encoder","").Equals("Steam",StringComparison.OrdinalIgnoreCase))return false;
        string issuer=Read("Issuer", ""),account=Read("Account",record.UserName);
        if(account.Length==0)account=record.Title;
        string label=issuer.Length>0&&!account.StartsWith(issuer+":",StringComparison.Ordinal)?issuer+":"+account:account;
        uri="otpauth://totp/"+Uri.EscapeDataString(label)+"?secret="+secret+
             (issuer.Length>0?"&issuer="+Uri.EscapeDataString(issuer):"")+
             "&algorithm="+algo+"&digits="+d+"&period="+p;
        return true;
    }
}
