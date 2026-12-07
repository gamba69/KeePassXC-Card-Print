namespace KeePassXCCardPrint.Services;

// Stable machine-readable test identities are independent of diagnostic wording.
// Missing evidence (including a crashed worker) is never interpreted as a failure.
internal static class FfmpegComparison
{
    private const string Header="KPC-FFMPEG-COMPARISON-1";
    private const string Separator="KPC-FFMPEG-AFTER-1";
    internal sealed record Check(string Key,string Label,string State,string Detail);
    internal sealed record Difference(string Label,Check? Before,Check? After,string Change);
    internal sealed record Report(string BeforeVersion,string AfterVersion,string Before,string After);
    private static string Clean(string value)=>value.Replace('\t',' ').Replace('\r',' ').Replace('\n',' ');
    internal static string Line(string key,string label,string state,string detail="")=>
        string.Join('\t',"KPCROW",Clean(key),Clean(label),state,Clean(detail));
    internal static string Pack(string beforeVersion,string afterVersion,string before,string after)=>
        // A final tab denotes an empty detail field. Remove only line endings.
        string.Join('\n',Header,Clean(beforeVersion),Clean(afterVersion),before.TrimEnd('\r','\n'),Separator,after.TrimEnd('\r','\n'));
    internal static Report? Read(string text)
    {
        var parts=text.Replace("\r\n","\n").Split('\n',4);
        if(parts.Length!=4||parts[0]!=Header)return null;
        // Older readers trimmed the final newline of an empty candidate report.
        string body=parts[3];if(body.EndsWith("\n"+Separator,StringComparison.Ordinal))body+="\n";
        var reports=body.Split("\n"+Separator+"\n",2,StringSplitOptions.None);
        return reports.Length==2?new(parts[1],parts[2],reports[0],reports[1]):null;
    }
    internal static Dictionary<string,Check> Checks(string text)
    {
        var rows=new Dictionary<string,Check>(StringComparer.Ordinal);
        foreach(string line in text.Split('\n'))
        {
            if(!line.StartsWith("KPCROW\t",StringComparison.Ordinal))continue;
            var p=line.TrimEnd('\r').Split('\t',5);
            // Compatibility with reports previously saved with TrimEnd(): a
            // complete key/label/state may have lost only its empty detail field.
            // Missing or invalid state is still not evidence of a failed check.
            if(p.Length is not (4 or 5)||p[1].Length==0||p[3] is not ("pass" or "fail" or "unknown"))continue;
            rows[p[1]]=new(p[1],p[2],p[3],p.Length==5?p[4]:"");
        }
        return rows;
    }
    internal static Difference[] Compare(Report report)
    {
        var before=Checks(report.Before);var after=Checks(report.After);
        return before.Keys.Concat(after.Keys).Distinct(StringComparer.Ordinal).Select(key=>
        {
            before.TryGetValue(key,out var a);after.TryGetValue(key,out var b);
            string old=a?.State??"unknown",next=b?.State??"unknown";
            string change=old=="unknown"||next=="unknown"?"unknown":old==next?"same":next=="pass"?"gained":"lost";
            return new Difference(b?.Label??a!.Label,a,b,change);
        }).OrderBy(r=>r.Change switch{"lost"=>0,"gained"=>1,"unknown"=>2,_=>3}).ThenBy(r=>r.Label,StringComparer.Ordinal).ToArray();
    }
    internal static string Technical(string text)=>string.Join('\n',text.Split('\n').Where(l=>!l.StartsWith("KPCROW\t",StringComparison.Ordinal)));
    internal static void Verify()
    {
        string before=string.Join('\n',Line("a","A","pass"),Line("b","B","fail"),Line("c","C","fail"),Line("d","D","pass"));
        string after=string.Join('\n',Line("a","A","fail"),Line("b","B","pass"),Line("c","C","fail"),Line("e","E","pass"));
        var report=Read(Pack("old","new",before,after))??throw new InvalidDataException("FFmpeg comparison envelope");
        var rows=Compare(report).ToDictionary(r=>r.Label,r=>r.Change);
        if(rows.Count!=5||rows["A"]!="lost"||rows["B"]!="gained"||rows["C"]!="same"||rows["D"]!="unknown"||rows["E"]!="unknown"||Read("old report") is not null)
            throw new InvalidDataException("FFmpeg comparison classifications");
        if(!report.Before.EndsWith('\t')||!report.After.EndsWith('\t')||Checks(report.Before)["d"].Detail!=""||Checks(report.After)["e"].Detail!="")
            throw new InvalidDataException("FFmpeg comparison empty final detail");
        string legacy=string.Join('\n',Header,"old","new",before.TrimEnd(),Separator,after.TrimEnd());
        var restored=Read(legacy)??throw new InvalidDataException("FFmpeg legacy comparison envelope");
        if(Compare(restored).Length!=5||Checks(restored.Before)["d"].State!="pass"||Checks(restored.After)["e"].State!="pass")
            throw new InvalidDataException("FFmpeg legacy final row");
        string detail=Line("f","F","fail","reason  ");
        var withDetail=Read(Pack("old","new",before+"\r\n",detail+"\r\n"));
        if(withDetail is null||Checks(withDetail.After)["f"].Detail!="reason  "||Checks(withDetail.Before).Count!=4)
            throw new InvalidDataException("FFmpeg comparison preserves detail whitespace");
        var empty=Read(Pack("","new","", ""));
        var trimmedEmpty=Read(Pack("","new","", "").TrimEnd());
        if(empty is null||trimmedEmpty is null||Compare(empty).Length!=0||Compare(trimmedEmpty).Length!=0||Checks("KPCROW\tx\tX").Count!=0||Checks("KPCROW\tx\tX\tinvalid").Count!=0)
            throw new InvalidDataException("FFmpeg empty or incomplete comparison");
    }
}
