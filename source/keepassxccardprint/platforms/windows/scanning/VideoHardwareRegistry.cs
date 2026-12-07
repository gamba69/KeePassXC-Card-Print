using System.Globalization;

namespace KeePassXCCardPrint.Services;

// The runtime can advertise interfaces which Card Print cannot execute yet.
// Only a registered implementation with an explicit device mapping is selectable.
internal sealed record VideoHardwareInterface(string Key,string Label,string DeviceType,
    bool SupportsStaging,Func<FfmpegRuntime,int,IAvCodecHardwareContext>? CreateContext,
    Func<string,VideoHardwareInterface,IEnumerable<VideoDecoderCandidate>>? EnumerateDevices=null,string DecoderSuffix="")
{
    internal bool Implemented=>CreateContext is not null&&EnumerateDevices is not null;
    internal string DecoderName(string baseName)=>baseName+DecoderSuffix;
    internal string Prefix=>"ffmpeg-"+Key+"-";
    // These pinned FFmpeg download paths accept a preallocated CPU AVFrame.
    // Do not automatically enable pooling for future interfaces.
    internal bool SupportsPooledReadback=>Implemented&&(Key is "d3d12va" or "dxva2" or "qsv" or "qsv9" or "cuda" or "cuvid" or "vulkan" or "amf");
    internal bool SupportsReadback(string? mode)=>Implemented&&(mode=="ffmpeg"||SupportsStaging&&mode=="staging"||SupportsPooledReadback&&mode=="pooled");
    internal IEnumerable<string> Readbacks()
    {
        if(!Implemented)yield break;
        if(SupportsStaging)yield return "staging";
        yield return "ffmpeg";
        if(SupportsPooledReadback)yield return "pooled";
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
    internal static readonly VideoHardwareInterface D3D12=new("d3d12va","D3D12VA","d3d12va",false,
        static (runtime,adapter)=>new AvCodecD3D12(runtime,adapter),EnumerateDirect);
    internal static readonly VideoHardwareInterface Dxva2=new("dxva2","DXVA2","dxva2",false,
        static (runtime,adapter)=>new AvCodecDxva2(runtime,adapter),EnumerateDirect);
    // Keep the existing QSV ID for the D3D11 route; the D3D9 route has its own ID.
    internal static readonly VideoHardwareInterface Qsv=new("qsv","QSV / D3D11","qsv",false,
        static (runtime,adapter)=>new AvCodecQsv(runtime,adapter),EnumerateQsv,"_qsv");
    internal static readonly VideoHardwareInterface Qsv9=new("qsv9","QSV / DXVA2","qsv",false,
        static (runtime,adapter)=>new AvCodecQsv9(runtime,adapter),static (a,entry)=>EnumerateVendor(a,entry,0x8086),"_qsv");
    internal static readonly VideoHardwareInterface Cuda=new("cuda","CUDA / NVDEC","cuda",false,
        static (runtime,adapter)=>new AvCodecCuda(runtime,adapter,false),static (a,entry)=>EnumerateVendor(a,entry,0x10DE));
    internal static readonly VideoHardwareInterface Cuvid=new("cuvid","CUVID","cuda",false,
        static (runtime,adapter)=>new AvCodecCuda(runtime,adapter,true),static (a,entry)=>EnumerateVendor(a,entry,0x10DE),"_cuvid");
    internal static readonly VideoHardwareInterface Vulkan=new("vulkan","Vulkan Video","vulkan",false,
        static (runtime,adapter)=>new AvCodecVulkan(runtime,adapter),EnumerateDirect);
    internal static readonly VideoHardwareInterface Amf=new("amf","AMF","amf",false,
        static (runtime,adapter)=>new AvCodecAmf(runtime,adapter),static (a,entry)=>EnumerateVendor(a,entry,0x1002),"_amf");
    // Registration is not a claim of actual device or codec support.
    private static readonly VideoHardwareInterface[] Entries=[D3D11,D3D12,Dxva2,
        Qsv,Qsv9,Cuda,Cuvid,Vulkan,Amf,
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
    private static IEnumerable<VideoDecoderCandidate> EnumerateD3D11(string adapters,VideoHardwareInterface entry)
    {
        foreach(var line in adapters.Split('\n',StringSplitOptions.RemoveEmptyEntries))
        {
            if(!TryAdapter(line,out int ordinal,out string identity,out _,out string label))continue;
            // DXGI ordinals are valid D3D11 selectors, NOT native vendor indices.
            var id=$"{entry.Prefix}{ordinal}-{identity}";
            yield return new(id,label+" / "+entry.Label,0,ordinal,true);
        }
    }
    private static IEnumerable<VideoDecoderCandidate> EnumerateDirect(string adapters,VideoHardwareInterface entry)
    {
        foreach(var line in adapters.Split('\n',StringSplitOptions.RemoveEmptyEntries))
        {
            if(!TryAdapter(line,out int ordinal,out string identity,out _,out string label))continue;
            // Retain the physical DXGI ordinal. DXVA2 resolves the D3D9 LUID at open.
            yield return new($"{entry.Prefix}{ordinal}-{identity}",label+" / "+entry.Label,0,ordinal,true);
        }
    }
    internal static bool IsIntel(string identity)=>identity.StartsWith("8086-",StringComparison.OrdinalIgnoreCase);
    private static IEnumerable<VideoDecoderCandidate> EnumerateQsv(string adapters,VideoHardwareInterface entry)
    {
        // QSV is derived from a D3D11 device on this exact Intel adapter.
        // Never use a DXGI ordinal as an independent oneVPL device index.
        foreach(var line in adapters.Split('\n',StringSplitOptions.RemoveEmptyEntries))
        {
            if(!TryAdapter(line,out int ordinal,out string identity,out _,out string label)||!IsIntel(identity))continue;
            yield return new($"{entry.Prefix}{ordinal}-{identity}",label+" / "+entry.Label,0,ordinal,true,0x8086);
        }
    }
    internal static bool IsNvidia(string identity)=>identity.StartsWith("10DE-",StringComparison.OrdinalIgnoreCase);
    internal static bool IsAmd(string identity)=>identity.StartsWith("1002-",StringComparison.OrdinalIgnoreCase);
    private static IEnumerable<VideoDecoderCandidate> EnumerateVendor(string adapters,VideoHardwareInterface entry,int vendor)
    {
        foreach(var line in adapters.Split('\n',StringSplitOptions.RemoveEmptyEntries))
        {
            if(!TryAdapter(line,out int ordinal,out string identity,out _,out string label)||
                !(vendor switch{0x8086=>IsIntel(identity),0x10DE=>IsNvidia(identity),0x1002=>IsAmd(identity),_=>false}))continue;
            // Adapter remains the physical DXGI ordinal for reserve comparison.
            // The native selector is resolved by identity immediately before device creation.
            yield return new($"{entry.Prefix}{ordinal}-{identity}",label+" / "+entry.Label,0,ordinal,true,vendor);
        }
    }
    internal static VideoDecoderCandidate[] Candidates(string adapters)
    {
        var result=new List<VideoDecoderCandidate>();
        foreach(var entry in Entries)
        {
            if(!entry.Implemented||entry.EnumerateDevices is not { } enumerate)continue;
            foreach(var candidate in enumerate(adapters,entry))
                if(candidate.IsAvCodec&&candidate.Interface==entry&&!result.Any(x=>x.Id==candidate.Id))result.Add(candidate);
        }
        result.Add(new("libavcodec","CPU / FFmpeg",0,-1,false));
        return result.ToArray();
    }
    internal static void Verify()
    {
        if(Entries.Select(x=>x.Key).Distinct(StringComparer.Ordinal).Count()!=Entries.Length||
            Entries.Count(x=>x.Implemented)!=9||Find("ffmpeg-d3d11va-0-1234")!=D3D11||Find("ffmpeg-qsv-1-8086-1234")!=Qsv||
            Find("ffmpeg-d3d11va-") is not null||Find("ffmpeg-d3d11va-0-?") is not null||
            D3D11.DecoderName("h264")!="h264"||Qsv.DecoderName("h264")!="h264_qsv"||Qsv.DecoderName("hevc")!="hevc_qsv")
            throw new InvalidDataException("Hardware interface registration");
        var items=Candidates("0|10DE-1234-00000000-01|driver|GPU one\n1|8086-1234-00000000-02|driver|GPU two\ninvalid\n0|10DE-1234-00000000-01|driver|GPU one\n");
        if(items.Length!=13||items[0].Id!="ffmpeg-d3d11va-0-10DE-1234-00000000-01"||items[1].Adapter!=1||
            items[2].Interface!=D3D12||items[2].Adapter!=0||items[3].Interface!=D3D12||items[3].Adapter!=1||
            items[4].Interface!=Dxva2||items[4].Adapter!=0||items[5].Interface!=Dxva2||items[5].Adapter!=1||
            items[6].Id!="ffmpeg-qsv-1-8086-1234-00000000-02"||items[6].Adapter!=1||items[6].Vendor!=0x8086||
            items[7].Interface!=Qsv9||items[7].Adapter!=1||items[8].Interface!=Cuda||items[8].Adapter!=0||
            items[9].Interface!=Cuvid||items[9].Adapter!=0||items[10].Interface!=Vulkan||items[10].Adapter!=0||
            items[11].Interface!=Vulkan||items[11].Adapter!=1||items[12].Id!="libavcodec"||items.Any(x=>!x.IsAvCodec)||
            Vulkan.DecoderName("hevc")!="hevc"||Amf.DecoderName("h264")!="h264_amf"||Amf.DecoderName("hevc")!="hevc_amf"||
            items.Any(x=>x.Interface==Amf)||!Candidates("0|1002-1234|driver|AMD").Any(x=>x.Interface==Amf&&x.Vendor==0x1002)||
            D3D12.DecoderName("hevc")!="hevc"||Dxva2.DecoderName("h264")!="h264"||
            !D3D11.Readbacks().SequenceEqual(new[]{"staging","ffmpeg"})||D3D11.SupportsReadback("native")||D3D11.SupportsReadback("pooled")||
            Qsv9.DecoderName("h264")!="h264_qsv"||
            Cuda.DecoderName("hevc")!="hevc"||Cuvid.DecoderName("hevc")!="hevc_cuvid"||
            Candidates("0|10DE-1234|driver|NVIDIA").Any(x=>x.Interface?.DeviceType=="qsv")||
            Candidates("0|8086-1234|driver|Intel").Any(x=>x.Interface?.DeviceType=="cuda"))
            throw new InvalidDataException("Hardware candidate identity / readback registry");
        foreach(var entry in new[]{D3D12,Dxva2,Qsv,Qsv9,Cuda,Cuvid,Vulkan,Amf})
            if(!entry.Readbacks().SequenceEqual(new[]{"ffmpeg","pooled"})||!entry.CanTest("pooled")||entry.SupportsReadback("staging"))
                throw new InvalidDataException("Pooled GPU readback registration");
        foreach(var entry in Entries.Where(x=>!x.Implemented))
            if(VideoDecoderManager.ValidId(entry.Prefix+"0-test")||entry.Readbacks().Any()||entry.SupportsReadback("ffmpeg")||entry.SupportsReadback("pooled"))
                throw new InvalidDataException("Unimplemented hardware path exposed as selectable");
    }
}
