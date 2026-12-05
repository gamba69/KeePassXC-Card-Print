using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KeePassXCCardPrint.Services;

// All fields (including the URL, which may itself contain a token) are device-local.
internal sealed class NetworkCameraProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public string User { get; set; } = "";
    public string Password { get; set; } = "";
    public bool AllowPlaintext { get; set; }
    public string Pin { get; set; } = ""; // exact SHA-256 of HTTPS / built-in RTSPS leaf DER
    public string CaFile { get; set; } = ""; // optional local PEM trust anchor for RTSPS
    // 0 = automatic. Preserve explicit values from existing device-local profiles.
    public int Fps { get; set; } = 0;
    internal int OutputFps(int automatic=30)=>Fps==0?automatic:Fps;
    public int TimeoutSeconds { get; set; } = 10;
    public bool Reconnect { get; set; } = true;
    public string Engine { get; set; } = "sharp";
    public bool WebRtc { get; set; }
    // Empty only for legacy profiles: retain the previous endpoint-based choice.
    public string WebRtcSignaling { get; set; } = "";
    public string WebRtcCodec { get; set; } = "auto";
    public string WebRtcCaCertificate { get; set; } = ""; // verified CA DER, base64; inside the device-local DPAPI profile
    private string _decoder="auto";
    public string Decoder { get=>_decoder; set=>_decoder=VideoDecoderManager.NormalizeSelection(value); }
    public bool DecoderFallback { get; set; } = false;
    public bool RtspUdp { get; set; } // plaintext RTSP only; never available for RTSPS
    public string SrtPassphrase { get; set; } = ""; // separate DPAPI-protected field, never part of the saved URL
    public int SrtLatencyMs { get; set; } = 500;
    internal bool Srt => Uri.TryCreate(Address,UriKind.Absolute,out var uri)&&uri.Scheme=="srt";
    internal bool SrtEncrypted => Srt&&SrtPassphrase.Length>0;
    internal bool UsesFfmpeg => !WebRtc&&Engine=="ffmpeg"&&Uri.TryCreate(Address,UriKind.Absolute,out var uri)&&(uri.Scheme is "rtsp" or "rtsps" or "srt");
    internal bool UsesNativeVideoDecoder => Srt&&Engine=="srt"||Engine=="sharp"&&(WebRtc||Uri.TryCreate(Address,UriKind.Absolute,out var uri)&&(uri.Scheme is "rtsp" or "rtsps"));
    internal const int SrtMinPassphraseBytes=10, SrtMaxPassphraseBytes=80;
    internal enum SrtPassphraseIssue { None, TooShort, TooLong, InvalidCharacters }
    // SRTO_PASSPHRASE takes an explicit byte length; count UTF-8, not UTF-16 chars.
    internal static SrtPassphraseIssue CheckSrtPassphrase(string value,out int byteCount)
    {
        byteCount=0;
        if(value.Length==0)return SrtPassphraseIssue.None;
        if(value.Any(char.IsControl))return SrtPassphraseIssue.InvalidCharacters;
        try{byteCount=new System.Text.UTF8Encoding(false,true).GetByteCount(value);}
        catch(System.Text.EncoderFallbackException){return SrtPassphraseIssue.InvalidCharacters;}
        if(byteCount<SrtMinPassphraseBytes)return SrtPassphraseIssue.TooShort;
        if(byteCount>SrtMaxPassphraseBytes)return SrtPassphraseIssue.TooLong;
        return SrtPassphraseIssue.None;
    }
    internal static bool ValidSrtPassphrase(string value)=>CheckSrtPassphrase(value,out _)==SrtPassphraseIssue.None;
    internal static bool ValidSrtEndpoint(Uri? uri)=>uri is {IsAbsoluteUri:true,Scheme:"srt"}&&
        !string.IsNullOrWhiteSpace(uri.Host)&&uri.HostNameType!=UriHostNameType.Unknown&&
        uri.Port is >=1 and <=65535&&uri.UserInfo.Length==0&&uri.Fragment.Length==0&&
        uri.Query.Length==0&&uri.AbsolutePath is "" or "/";

    internal string ProtocolLabel => WebRtc ? "WebRTC" : Uri.TryCreate(Address,UriKind.Absolute,out var uri) ? uri.Scheme.ToUpperInvariant() : "?";
    internal static bool IsGuardianEyeViewer(Uri uri) => uri.AbsolutePath.EndsWith("/ge/webrtc/",StringComparison.Ordinal);
    internal string WebRtcSignalingMode => !string.IsNullOrEmpty(WebRtcSignaling)?WebRtcSignaling:
        Uri.TryCreate(Address,UriKind.Absolute,out var uri)&&IsGuardianEyeViewer(uri)?"guardian-eye":"whep";
    internal string WebRtcSignalingLabel => WebRtcSignalingMode=="guardian-eye"?"Guardian Eye (JSON ICE)":"WHEP";

    // Names are labels, never identities. Disambiguate only colliding display names.
    internal string DisplayName(IReadOnlyList<NetworkCameraProfile> profiles)
    {
        var peers=profiles.Where(p=>string.Equals(p.Name,Name,StringComparison.CurrentCultureIgnoreCase)&&p.ProtocolLabel==ProtocolLabel)
            .OrderBy(p=>p.Id,StringComparer.Ordinal).ToArray();
        if(peers.Length<2)return Name;
        int index=Array.FindIndex(peers,p=>p.Id==Id);
        if(index<0)return Name;
        string codec=WebRtc?(WebRtcCodec switch{"h264"=>" · H.264","h265"=>" · H.265",_=>""}):"";
        return $"{Name}{codec} · #{index+1}";
    }

    internal NetworkCameraProfile WithDecoder(string decoder,bool fallback)
    {
        var copy=(NetworkCameraProfile)MemberwiseClone();copy.Decoder=decoder;copy.DecoderFallback=fallback;return copy;
    }

    // Consent is scoped to the endpoint and the transport's security class,
    // not to ordinary decoding, FPS or reconnect preferences.
    internal static bool ConsentScopeChanged(string before,string beforeEngine,string after,string afterEngine)
    {
        if(!string.Equals(before.Trim(),after.Trim(),StringComparison.Ordinal))return true;
        return Uri.TryCreate(after,UriKind.Absolute,out var uri)&&uri.Scheme=="rtsps"&&beforeEngine!=afterEngine;
    }

    internal bool Validate(out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 80 || Address.Length > 2048 || User.Length > 128 || Password.Length > 512 ||
            !Uri.TryCreate(Address.Trim(), UriKind.Absolute, out var parsed) || parsed.Scheme is not ("http" or "https" or "rtsp" or "rtsps" or "srt") ||
            string.IsNullOrWhiteSpace(parsed.Host) || parsed.UserInfo.Length != 0 || parsed.Fragment.Length != 0 ||
            parsed.HostNameType == UriHostNameType.Unknown || parsed.Port == 0 || Fps is < 0 or > 30 || TimeoutSeconds is < 3 or > 60 ||
            User.Any(char.IsControl) || Password.Any(char.IsControl) || (User.Length == 0 && Password.Length > 0) ||
            User.Contains(':') || (parsed.Scheme is "http" or "rtsp") && !AllowPlaintext) return false;
        if (Engine is not ("sharp" or "srt")) return false;
        if (parsed.Scheme=="srt")
        {
            // Only a caller endpoint; never allow URI options to override encryption or mode.
            if(WebRtc||Engine!="srt"||!ValidSrtEndpoint(parsed)||
                User.Length!=0||Password.Length!=0||RtspUdp||
                Pin.Length!=0||CaFile.Length!=0||WebRtcCaCertificate.Length!=0||
                SrtLatencyMs is <20 or >10000||!ValidSrtPassphrase(SrtPassphrase))return false;
        }
        else if(SrtPassphrase.Length!=0||Engine=="srt")return false;
        if (WebRtcCodec is not ("auto" or "h264" or "h265")) return false;
        if (WebRtcSignaling is not ("" or "whep" or "guardian-eye")) return false;
        if (WebRtc && WebRtcSignalingMode=="guardian-eye" && !IsGuardianEyeViewer(parsed)) return false;
        if (WebRtc && (parsed.Scheme != "https" || AllowPlaintext || RtspUdp || Engine != "sharp")) return false;
        if (WebRtcCaCertificate.Length != 0 && (!WebRtc || !WebRtcNetworkCameraSource.ValidStoredCa(WebRtcCaCertificate,Pin))) return false;
        if (!VideoDecoderManager.ValidSelection(Decoder)) return false;
        if (RtspUdp && parsed.Scheme != "rtsp") return false;
        if (Pin.Length != 0 && (!(parsed.Scheme == "https" || parsed.Scheme == "rtsps" && Engine == "sharp") || Pin.Length != 64 || !Pin.All(Uri.IsHexDigit))) return false;
        if (Pin.Length != 0 && CaFile.Length != 0) return false;
        if (CaFile.Length != 0 && (parsed.Scheme != "rtsps" || !Path.IsPathFullyQualified(CaFile) || !File.Exists(CaFile))) return false;
        uri = parsed;
        return true;
    }
    internal static string NormalizePin(string value) => value.Replace(":", "").Replace(" ", "").Replace("-", "").Trim().ToUpperInvariant();
}

[JsonSerializable(typeof(List<NetworkCameraProfile>))]
internal partial class NetworkCameraJson : JsonSerializerContext { }

// Separate from the cloud-synchronized UI settings; DPAPI CurrentUser, no plaintext fallback.
internal static class NetworkCameraProfiles
{
    private static string FileName => Path.Combine(SettingsLocation.AppDataRoot, "scanner-network.dpapi");
    // Opaque profile ID only, no endpoint/name/credentials, local to this device.
    private static string SelectionFile=>Path.Combine(SettingsLocation.AppDataRoot,"scanner-network-selection.txt");
    internal static string? LoadSelectedId()
    {
        if(!File.Exists(SelectionFile)||new FileInfo(SelectionFile).Length>64)return null;
        var id=File.ReadAllText(SelectionFile);return Guid.TryParseExact(id,"N",out _)?id:null;
    }
    internal static void SaveSelectedId(string? id)
    {
        if(id is null){if(File.Exists(SelectionFile))File.Delete(SelectionFile);return;}
        if(!Guid.TryParseExact(id,"N",out _))throw new FormatException();
        Directory.CreateDirectory(SettingsLocation.AppDataRoot);
        string tmp=SelectionFile+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.WriteAllText(tmp,id);File.Move(tmp,SelectionFile,true);}finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    internal static List<NetworkCameraProfile> Load() => LoadFrom(FileName);
    // Explicit paths allow the persistence regression test to use an isolated store.
    internal static List<NetworkCameraProfile> LoadFrom(string fileName)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(fileName)) return [];
        if (new FileInfo(fileName).Length > 256 * 1024) throw new IOException("Profile store too large.");
        var encrypted = File.ReadAllBytes(fileName);
        var plain = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
        try
        {
            var profiles=JsonSerializer.Deserialize(plain, NetworkCameraJson.Default.ListNetworkCameraProfile) ?? [];
            foreach(var profile in profiles)if(profile.Engine=="ffmpeg")profile.Engine=profile.Srt?"srt":"sharp";
            return profiles;
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }
    internal static void Save(List<NetworkCameraProfile> profiles) => SaveTo(FileName, profiles);
    internal static void SaveTo(string fileName, List<NetworkCameraProfile> profiles)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (profiles.Count > 32) throw new IOException("Too many profiles.");
        var plain = JsonSerializer.SerializeToUtf8Bytes(profiles, NetworkCameraJson.Default.ListNetworkCameraProfile);
        try
        {
            var encrypted = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(Path.GetDirectoryName(fileName)!);
            string tmp = fileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllBytes(tmp, encrypted); File.Move(tmp, fileName, true); }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }
    internal static void DeleteAll() { if (File.Exists(FileName)) File.Delete(FileName);if(File.Exists(SelectionFile))File.Delete(SelectionFile);VideoDecoderManager.DeleteCache(); }
}
