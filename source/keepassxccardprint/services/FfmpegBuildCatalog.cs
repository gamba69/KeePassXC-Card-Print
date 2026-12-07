using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KeePassXCCardPrint.Services;

// Only dated, upstream Windows x64 shared LGPL release assets. The GitHub API
// supplies the asset digest; TLS and the pinned repository authenticate the
// metadata, not an independent signature. Never execute a mutable latest URL.
internal sealed record FfmpegBuild(string Tag,string Asset,long Bytes,string Sha256)
{
    private static readonly Regex TagPattern=new(@"\Aautobuild-(?<date>[0-9]{4}-[0-9]{2}-[0-9]{2})-[0-9]{2}-[0-9]{2}\z",RegexOptions.CultureInvariant);
    private static readonly Regex AssetPattern=new(@"\Affmpeg-n(?<version>9\.[0-9]+(?:\.[0-9]+)?(?:-[0-9]+-g[0-9a-f]{7,40})?)-win64-lgpl-shared-(?<branch>9\.[0-9]+)\.zip\z",RegexOptions.CultureInvariant);
    internal const string Repository="https://github.com/FFmpeg-Builds/FFmpeg-Builds";
    internal static readonly FfmpegBuild Recommended=new("autobuild-2026-11-30-12-45","ffmpeg-n9.1-7-gb19b76de55-win64-lgpl-shared-9.1.zip",82_792_900,"6a8af335105d39a89a4314b03d913e5e2d37a54301ba3c88e9d4a02b04fdced7");
    internal DateOnly Date=>DateOnly.TryParseExact(TagPattern.Match(Tag).Groups["date"].Value,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date)?date:DateOnly.MinValue;
    internal string ReleaseVersion=>AssetPattern.Match(Asset).Groups["version"].Value;
    internal string Version=>ReleaseVersion+"-lgpl-shared";
    internal string Url=>Repository+"/releases/download/"+Tag+"/"+Asset;
    internal bool Monthly=>Date!=DateOnly.MinValue&&Date.Day==DateTime.DaysInMonth(Date.Year,Date.Month)&&Date<DateOnly.FromDateTime(DateTime.UtcNow);
    // Validate the branch independently: n9.1, n9.1.2, n9.1-7-g..., never n9.10 for branch 9.1.
    internal bool IsValid
    {
        get
        {
            if(Tag.Length>40||Asset.Length>160||Date==DateOnly.MinValue||Date>DateOnly.FromDateTime(DateTime.UtcNow)||Bytes is <=0 or >250_000_000||Sha256.Length!=64||!Sha256.All(char.IsAsciiHexDigit))return false;
            var m=AssetPattern.Match(Asset);if(!m.Success)return false;
            string v=m.Groups["version"].Value,b=m.Groups["branch"].Value;
            return v==b||v.StartsWith(b+".",StringComparison.Ordinal)||v.StartsWith(b+"-",StringComparison.Ordinal);
        }
    }
    internal string Identity=>Tag+" / "+Asset;
    internal string Display=>Date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)+" · "+Version;
    internal string Serialize()=>string.Join("\n",Tag,Asset,Bytes.ToString(CultureInfo.InvariantCulture),Sha256);
    internal static FfmpegBuild? Parse(string[] lines)
    {
        if(lines.Length!=4||!long.TryParse(lines[2],NumberStyles.None,CultureInfo.InvariantCulture,out long size))return null;
        var b=new FfmpegBuild(lines[0],lines[1],size,lines[3]);return b.IsValid?b:null;
    }
    internal bool MatchesVersionOutput(string text)
    {
        if(!IsValid||text.Contains("--enable-gpl",StringComparison.Ordinal)||text.Contains("--enable-nonfree",StringComparison.Ordinal))return false;
        string prefix="ffmpeg version n"+ReleaseVersion;
        var first=text.Split('\n',2)[0].TrimEnd('\r');
        if(!first.StartsWith(prefix,StringComparison.Ordinal)||first.Length>prefix.Length&&first[prefix.Length] is not (' ' or '-'))return false;
        return text.Contains("--enable-shared",StringComparison.Ordinal);
    }
    internal static FfmpegBuild[] ParseCatalog(JsonElement json)
    {
        if(json.ValueKind!=JsonValueKind.Array)throw new InvalidDataException("Unexpected FFmpeg release catalog.");
        var list=new List<FfmpegBuild>();
        foreach(var release in json.EnumerateArray().Take(60))
        {
            if(!release.TryGetProperty("tag_name",out var tag)||tag.ValueKind!=JsonValueKind.String||
                !release.TryGetProperty("draft",out var draft)||draft.ValueKind!=JsonValueKind.False||
                !release.TryGetProperty("assets",out var assets)||assets.ValueKind!=JsonValueKind.Array)continue;
            foreach(var asset in assets.EnumerateArray().Take(80))
            {
                if(!asset.TryGetProperty("name",out var name)||name.ValueKind!=JsonValueKind.String||
                    !asset.TryGetProperty("size",out var size)||size.ValueKind!=JsonValueKind.Number||!size.TryGetInt64(out long bytes)||
                    !asset.TryGetProperty("digest",out var digest)||digest.ValueKind!=JsonValueKind.String||
                    !asset.TryGetProperty("browser_download_url",out var url)||url.ValueKind!=JsonValueKind.String)continue;
                var sha=digest.GetString()??"";if(!sha.StartsWith("sha256:",StringComparison.Ordinal))continue;
                var build=new FfmpegBuild(tag.GetString()??"",name.GetString()??"",bytes,sha[7..]);
                if(build.IsValid&&url.GetString()==build.Url)list.Add(build);
            }
        }
        return list.DistinctBy(b=>b.Identity).OrderByDescending(b=>b.Tag,StringComparer.Ordinal)
            .ThenByDescending(b=>BranchVersion(b)).ThenByDescending(b=>b.ReleaseVersion,StringComparer.Ordinal).ToArray();
    }
    private static System.Version BranchVersion(FfmpegBuild b)=>System.Version.TryParse(AssetPattern.Match(b.Asset).Groups["branch"].Value,out var v)?v:new System.Version(0,0);
    internal static FfmpegBuild? LatestMonthly(IEnumerable<FfmpegBuild> builds)=>builds.Where(b=>b.IsValid&&b.Monthly).OrderByDescending(b=>b.Tag,StringComparer.Ordinal).ThenByDescending(BranchVersion).FirstOrDefault();
    internal static async Task<FfmpegBuild[]> Fetch(CancellationToken ct)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromSeconds(30));ct=deadline.Token;
        using var handler=new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false,AutomaticDecompression=DecompressionMethods.None};
        using var http=new HttpClient(handler){Timeout=TimeSpan.FromSeconds(30)};
        http.DefaultRequestHeaders.UserAgent.ParseAdd("KeePassXCCardPrint/"+AppBuildInfo.Version);
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        using var response=await http.GetAsync("https://api.github.com/repos/FFmpeg-Builds/FFmpeg-Builds/releases?per_page=30",HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if(response.Content.Headers.ContentLength is >12_000_000)throw new IOException("FFmpeg release catalog too large.");
        await using var input=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var output=new MemoryStream();var buffer=new byte[32768];int n;
        while((n=await input.ReadAsync(buffer,ct).ConfigureAwait(false))>0)
        {if(output.Length+n>12_000_000)throw new IOException("FFmpeg release catalog too large.");output.Write(buffer,0,n);}
        using var doc=JsonDocument.Parse(output.ToArray(),new JsonDocumentOptions{MaxDepth=32});return ParseCatalog(doc.RootElement);
    }
    internal static void Verify()
    {
        FfmpegComparison.Verify();
        var good=Recommended;
        if(!good.IsValid||!good.Monthly||Parse(good.Serialize().Split('\n'))!=good||LatestMonthly(new[]{good,good with{Tag="latest"}})!=good||
            (good with{Asset="ffmpeg-master-latest-win64-lgpl-shared.zip"}).IsValid||(good with{Asset=good.Asset.Replace("lgpl","gpl")}).IsValid||
            (good with{Asset=good.Asset.Replace("win64","win32")}).IsValid||(good with{Sha256="bad"}).IsValid||
            (good with{Tag="latest"}).IsValid||(good with{Asset=good.Asset.Replace("9.1.zip","9.10.zip")}).IsValid)
            throw new InvalidDataException("FFmpeg build catalog admission");
    }
}
