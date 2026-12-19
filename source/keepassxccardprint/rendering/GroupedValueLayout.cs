using System.Text;

namespace KeePassXCCardPrint.Rendering;

/// <summary>Fit visual groups with real physical gaps, keeping the original
/// characters separate from presentation and preserving the field's fit mode.</summary>
internal static class GroupedValueLayout
{
    internal sealed record Row(string[] Groups,float Points,float GapMm);

    internal static IReadOnlyList<Row> Fit(string[] groups,double ratio,float widthMm,float pointSize,
        string family,string weight,float trackingPt,bool markZero,string mode,int shrinkFloor,int splitBoost)
    {
        float Measure(string group,float points) =>
            CardTextMetrics.MeasureGroupedMm(group,points,family,weight,trackingPt,markZero);
        float Gap(float points) => CardTextMetrics.GroupGapMm(ratio,points,family,weight);
        float[] Widths(float points) => groups.Select(g=>Measure(g,points)).ToArray();
        static float Total(float[] widths,float gap) => widths.Sum()+Math.Max(0,widths.Length-1)*gap;
        var normalWidths=Widths(pointSize);
        float normalGap=Gap(pointSize);
        if(Total(normalWidths,normalGap)<=widthMm)
            return [new Row(groups,pointSize,normalGap)];

        if(mode is "shrink" or "smart")
            for(int percent=98;percent>=Math.Clamp(shrinkFloor,40,100);percent-=2)
            {
                float reduced=pointSize*percent/100f;
                float gap=Gap(reduced);
                if(Total(Widths(reduced),gap)<=widthMm)
                    return [new Row(groups,reduced,gap)];
            }

        if(mode is "split" or "smart")
        {
            float boosted=pointSize*Math.Clamp(splitBoost,100,200)/100f;
            float gap=Gap(boosted);
            var widths=Widths(boosted);
            var prefix=new double[widths.Length+1];
            for(int i=0;i<widths.Length;i++)prefix[i+1]=prefix[i]+widths[i];
            foreach(int middle in Enumerable.Range(1,groups.Length-1)
                .OrderBy(i=>Math.Abs(i-groups.Length/2f)))
                if(prefix[middle]+(middle-1)*gap<=widthMm &&
                   prefix[^1]-prefix[middle]+(widths.Length-middle-1)*gap<=widthMm)
                    return [new Row(groups[..middle],boosted,gap),new Row(groups[middle..],boosted,gap)];
        }

        // Wrap complete groups without a trailing delimiter. Only a group
        // physically wider than the whole column may itself span lines.
        var rows=new List<Row>();
        var current=new List<string>();
        float used=0;
        void Flush()
        {
            if(current.Count==0)return;
            rows.Add(new Row(current.ToArray(),pointSize,normalGap));
            current.Clear();used=0;
        }
        for(int i=0;i<groups.Length;i++)
        {
            if(normalWidths[i]>widthMm)
            {
                Flush();
                string part="";
                foreach(var rune in groups[i].EnumerateRunes())
                {
                    string next=part+rune.ToString();
                    if(Measure(next,pointSize)>widthMm)
                    {
                        if(part.Length==0)
                            throw new InvalidOperationException("Один символ не помещается при выбранном шрифте.");
                        rows.Add(new Row([part],pointSize,normalGap));
                        part=rune.ToString();
                        if(Measure(part,pointSize)>widthMm)
                            throw new InvalidOperationException("Один символ не помещается при выбранном шрифте.");
                    }
                    else part=next;
                }
                if(part.Length>0){current.Add(part);used=Measure(part,pointSize);}
                continue;
            }
            if(current.Count>0 && used+normalGap+normalWidths[i]>widthMm)Flush();
            used+=normalWidths[i]+(current.Count>0?normalGap:0);
            current.Add(groups[i]);
        }
        Flush();
        return rows;
    }
}
