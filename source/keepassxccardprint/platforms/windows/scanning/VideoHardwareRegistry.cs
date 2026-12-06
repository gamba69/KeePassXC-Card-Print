using System.Globalization;

namespace KeePassXCCardPrint.Services;

// The runtime can advertise interfaces which Card Print cannot execute yet.
// Only a registered implementation with an explicit device mapping is selectable.
internal sealed record VideoHardwareInterface(string Key,string Label,string DeviceType,
    bool SupportsStaging,Func<FfmpegRuntime,int,IAvCodecHardwareContext>? CreateContext,
    Func<string,IEnumerable<VideoDecoderCandidate>>? EnumerateDevices=null)
{
    internal bool Implemented=>CreateContext is not null&&EnumerateDevices is not null;
    internal string Prefix=>"ffmpeg-"+Key+"-";
    internal bool SupportsReadback(string? mode)=>Implemented&&(mode=="ffmpeg"||SupportsStaging&&mode=="staging");
    internal IEnumerable<string> Readbacks()
    {
        if(!Implemented)yield break;
        if(SupportsStaging)yield return "staging";
        yield return "ffmpeg";
    }
    internal bool CanTest(string mode)
    {
        if(!SupportsReadback(mode))return false;
        // Existing D3D11 diagnostic overrides affect only that interface.
        if(Key!="d3d11va")return true;
        string? forced=Environment.GetEnvironmentVariable("KPC_D3D11_READBACK");
        return forced!="off"&&(forced!="ffmpeg"||mode=="ffmpeg");
    }
}

internal interface IAvCodecHardwareContext
{
    int? Stage {get;}
    void Bind(nint context,nint decoder);
    void RequireSurface(int format);
    void TransferPixels(nint destination,nint source);
    void CopyProperties(nint destination,nint source);
    string PixelName(int format);
}

internal static class VideoHardwareRegistry
{
    internal static readonly VideoHardwareInterface D3D11=new("d3d11va","D3D11VA","d3d11va",true,
        static (runtime,adapter)=>new AvCodecD3D11(runtime,adapter),EnumerateD3D11);
    // These descriptors record the roadmap, not support claims. In particular
    // CUDA and CUVID share an AVHWDeviceType but are different decoder paths.
    private static readonly VideoHardwareInterface[] Entries=[D3D11,
        new("d3d12va","D3D12VA","d3d12va",false,null),
        new("dxva2","DXVA2","dxva2",false,null),
        new("qsv","QSV","qsv",false,null),
        new("cuda","CUDA / NVDEC","cuda",false,null),
        new("cuvid","CUVID","cuda",false,null),
        new("vulkan","Vulkan Video","vulkan",false,null),
        new("amf","AMF","amf",false,null),
        new("vaapi","VAAPI","vaapi",false,null)];
    internal static IEnumerable<VideoHardwareInterface> Interfaces=>Entries;
    internal static VideoHardwareInterface? Find(string? id)
    {
        if(id is null||id.Length>80||!id.All(c=>char.IsAsciiLetterOrDigit(c)||c=='-'))return null;
        return Entries.FirstOrDefault(x=>id.Length>x.Prefix.Length&&id.StartsWith(x.Prefix,StringComparison.Ordinal));
    }
    internal static bool TryAdapter(string line,out int ordinal,out string identity,out string driver,out string label)
    {
        ordinal=-1;identity=driver=label="";
        var fields=line.Split('|',4);
        if(fields.Length!=4||!int.TryParse(fields[0],NumberStyles.None,CultureInfo.InvariantCulture,out ordinal)||ordinal is <0 or >=32||
            fields[1].Length==0||!fields[1].All(c=>char.IsAsciiLetterOrDigit(c)||c=='-'))return false;
        identity=fields[1];driver=fields[2];label=fields[3];return true;
    }
    private static IEnumerable<VideoDecoderCandidate> EnumerateD3D11(string adapters)
    {
        foreach(var line in adapters.Split('\n',StringSplitOptions.RemoveEmptyEntries))
        {
            if(!TryAdapter(line,out int ordinal,out string identity,out _,out string label))continue;
            // DXGI ordinals are valid D3D11 selectors, NOT CUDA/QSV/Vulkan indices.
            // Future registrations must provide their own verified device mapping.
            var id=$"{D3D11.Prefix}{ordinal}-{identity}";
            yield return new(id,label+" / "+D3D11.Label,0,ordinal,true);
        }
    }
    internal static VideoDecoderCandidate[] Candidates(string adapters)
    {
        var result=new List<VideoDecoderCandidate>();
        foreach(var entry in Entries)
        {
            if(!entry.Implemented||entry.EnumerateDevices is not { } enumerate)continue;
            foreach(var candidate in enumerate(adapters))
                if(candidate.IsAvCodec&&candidate.Interface==entry&&!result.Any(x=>x.Id==candidate.Id))result.Add(candidate);
        }
        result.Add(new("libavcodec","CPU / FFmpeg",0,-1,false));
        return result.ToArray();
    }
    internal static void Verify()
    {
        if(Entries.Select(x=>x.Key).Distinct(StringComparer.Ordinal).Count()!=Entries.Length||
            Entries.Count(x=>x.Implemented)!=1||Find("ffmpeg-d3d11va-0-1234")!=D3D11||
            Find("ffmpeg-d3d11va-") is not null||Find("ffmpeg-d3d11va-0-?") is not null)
            throw new InvalidDataException("Hardware interface registration");
        var items=Candidates("0|10DE-1234-00000000-01|driver|GPU one\n1|8086-1234-00000000-02|driver|GPU two\ninvalid\n0|10DE-1234-00000000-01|driver|GPU one\n");
        if(items.Length!=3||items[0].Id!="ffmpeg-d3d11va-0-10DE-1234-00000000-01"||items[1].Adapter!=1||
            items[2].Id!="libavcodec"||items.Any(x=>!x.IsAvCodec)||
            !D3D11.Readbacks().SequenceEqual(new[]{"staging","ffmpeg"})||D3D11.SupportsReadback("native"))
            throw new InvalidDataException("Hardware candidate identity / readback registry");
        foreach(var entry in Entries.Where(x=>!x.Implemented))
            if(VideoDecoderManager.ValidId(entry.Prefix+"0-test")||entry.Readbacks().Any()||entry.SupportsReadback("ffmpeg"))
                throw new InvalidDataException("Unimplemented hardware path exposed as selectable");
    }
}
