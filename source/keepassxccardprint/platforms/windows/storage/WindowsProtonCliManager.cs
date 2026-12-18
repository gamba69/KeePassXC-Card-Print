using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using KeePassXC.CloudTransport;
using KeePassXCCardPrint.Platforms;

namespace KeePassXCCardPrint.Platforms.Windows.Storage;

/// <summary>Windows-specific CLI discovery and verified installation.
/// Uses Proton's release index and its per-architecture SHA-512 only.</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsProtonCliManager
{
    private static readonly Uri Index = new("https://proton.me/download/drive/cli/index.html");
    private const string Executable = "proton-drive.exe";
    private static string ManagedPath => ProtonCliRuntime.ManagedExecutable;
    private static string LegacyPath => Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "keepassxccardprint", "tools", Executable);

    internal static string Resolve(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
            return Path.GetFullPath(Environment.ExpandEnvironmentVariables(explicitPath.Trim().Trim('"')));
        if (File.Exists(ManagedPath)) return ManagedPath;
        // Existing automatic configurations keep working until the user installs
        // the shared managed CLI. Do not overwrite a legacy or PATH executable.
        foreach (var directory in new[] { AppContext.BaseDirectory,
            Path.Combine(AppContext.BaseDirectory, "tools"), Path.GetDirectoryName(LegacyPath)! })
        {
            var candidate = Path.Combine(directory, Executable);
            if (File.Exists(candidate)) return candidate;
        }
        foreach (var raw in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(
            Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var dir = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
                if (!Path.IsPathFullyQualified(dir)) continue;
                var path = Path.Combine(dir, Executable);
                if (File.Exists(path)) return path;
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException) { }
        }
        return ManagedPath;
    }

    private sealed record Release(Version Version, Uri Download, string Sha512);
    private static Release ParseIndex(string html, Architecture architecture)
    {
        var platform = architecture switch
        {
            Architecture.X64 => "windows-x64",
            Architecture.Arm64 => "windows-arm64",
            _ => throw new PlatformNotSupportedException("Proton CLI Windows architecture is unsupported.")
        };
        var text = WebUtility.HtmlDecode(Regex.Replace(html, @"<[^>]*>", " "));
        var versionMatch = Regex.Match(text,
            @"Proton\s+Drive\s+CLI\s+(?<v>\d+\.\d+\.\d+)", RegexOptions.IgnoreCase);
        if (!versionMatch.Success || !Version.TryParse(versionMatch.Groups["v"].Value, out var version))
            throw new InvalidDataException("Invalid official Proton CLI release index.");
        foreach (Match row in Regex.Matches(html, @"<tr\b[^>]*>.*?</tr>",
                     RegexOptions.IgnoreCase | RegexOptions.Singleline))
        {
            var rowText = WebUtility.HtmlDecode(Regex.Replace(row.Value, @"<[^>]*>", " "));
            if (!rowText.Contains(architecture == Architecture.X64 ? "windows/x64" : "windows/arm64",
                    StringComparison.OrdinalIgnoreCase)) continue;
            var link = Regex.Match(row.Value, "href\\s*=\\s*['\\\"](?<url>[^'\\\"]+)['\\\"]",
                RegexOptions.IgnoreCase);
            var digest = Regex.Match(rowText, @"(?<![0-9a-f])(?<hash>[0-9a-f]{128})(?![0-9a-f])",
                RegexOptions.IgnoreCase);
            if (!link.Success || !digest.Success) break;
            var url = new Uri(Index, WebUtility.HtmlDecode(link.Groups["url"].Value));
            var expected = $"/download/drive/cli/{version}/{platform}/proton-drive.exe";
            if (url.Scheme != Uri.UriSchemeHttps || url.Host != "proton.me" || url.Port != 443 ||
                url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0 ||
                url.AbsolutePath != expected)
                throw new InvalidDataException("Unexpected Proton CLI download address.");
            return new Release(version, url, digest.Groups["hash"].Value.ToUpperInvariant());
        }
        throw new InvalidDataException("No matching signed-hash Proton CLI release found.");
    }
    private static async Task<Release> LatestAsync(CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(40) };
        using var response = await http.GetAsync(Index, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > 1_000_000)
            throw new InvalidDataException("Proton release index is too large.");
        var html = await response.Content.ReadAsStringAsync(ct);
        if (html.Length > 1_000_000) throw new InvalidDataException("Proton release index is too large.");
        return ParseIndex(html, RuntimeInformation.ProcessArchitecture);
    }
    internal static async Task<ProtonCliStatus> CheckAsync(string? configured, CancellationToken ct)
    {
        var path = Resolve(configured);
        if (!File.Exists(path)) return new ProtonCliStatus("missing", Path: path);
        try
        {
            var installed = await ProtonCliRuntime.InspectAsync(path, ct);
            if (!installed.Compatible)
                return new ProtonCliStatus("error", Path: path, Error: "Unsupported Proton CLI version: " + installed.Version);
            var latest = await LatestAsync(ct);
            return new ProtonCliStatus(latest.Version > Version.Parse(installed.Version) ? "available" : "current",
                installed.Version, latest.Version.ToString(), path);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) { return new ProtonCliStatus("error", Path: path, Error: e.Message); }
    }
    internal static async Task<string> InstallAsync(string? configured, IProgress<int>? progress,
        CancellationToken ct)
    {
        // Only the library-managed executable may be installed or replaced.
        // An explicitly selected external binary is never silently redirected.
        if (!string.IsNullOrWhiteSpace(configured) && !string.Equals(Resolve(configured),
            ManagedPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Clear the external Proton CLI path to use the managed installation.");
        var release = await LatestAsync(ct);
        progress?.Report(-1);
        if (File.Exists(ManagedPath))
        {
            var installed = await ProtonCliRuntime.InspectAsync(ManagedPath, ct);
            if (installed.Compatible && Version.Parse(installed.Version) >= release.Version)
            { progress?.Report(100); return ManagedPath; }
        }
        // Release discovery and the trusted vendor digest are host inputs;
        // downloading, validation, locking, and atomic replacement are library-owned.
        await ProtonCliRuntime.InstallAsync(release.Version.ToString(), release.Sha512, ct);
        progress?.Report(100);
        return ManagedPath;
    }
}
