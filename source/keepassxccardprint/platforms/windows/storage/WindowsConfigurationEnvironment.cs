using System.Runtime.Versioning;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.Platforms.Windows.Storage;

/// <summary>Windows configuration roots and the portable/system mode selector.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsConfigurationEnvironment : IConfigurationEnvironment
{
    // The selector is not part of the portable data folder; on an unknown PC,
    // an existing portable data folder takes precedence when no selector exists.
    private string ModeFile => Path.Combine(AppDataRoot, "storage-mode.txt");
    public string AppDataRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "keepassxccardprint");
    public string LocalRoot => Path.Combine(ProgramFolder(), "data");

    private static string ProgramFolder()
    {
        var exe = new DirectoryInfo(AppContext.BaseDirectory);
        // Every checkout build shares repository data/, outside generated outputs.
        // An extracted release remains fully portable beside its executable.
        DirectoryInfo? sourceRoot = null;
        if (exe.Name.Equals("publish", StringComparison.OrdinalIgnoreCase))
            sourceRoot = exe.Parent;
        else if (exe.Name.Equals("local-dev", StringComparison.OrdinalIgnoreCase) ||
                 exe.Name.Equals("local-fast", StringComparison.OrdinalIgnoreCase))
        {
            var bin = exe.Parent;
            var project = bin?.Parent;
            var source = project?.Parent;
            if (bin is not null && bin.Name.Equals("bin", StringComparison.OrdinalIgnoreCase) &&
                project is not null && project.Name.Equals("keepassxccardprint", StringComparison.OrdinalIgnoreCase) &&
                source is not null && source.Name.Equals("source", StringComparison.OrdinalIgnoreCase))
                sourceRoot = source.Parent;
        }
        if (sourceRoot is not null &&
            File.Exists(Path.Combine(sourceRoot.FullName, "build.bat")) &&
            File.Exists(Path.Combine(sourceRoot.FullName, "source", "keepassxccardprint", "KeePassXCCardPrint.csproj")))
            return sourceRoot.FullName;
        return exe.FullName;
    }

    public ConfigurationStorage ReadMode()
    {
        try
        {
            if (File.Exists(ModeFile) && new FileInfo(ModeFile).Length <= 32)
            {
                var mode = File.ReadAllText(ModeFile).Trim();
                if (mode == "local") return ConfigurationStorage.Local;
                if (mode == "appdata") return ConfigurationStorage.AppData;
                if (mode == "cloud") return ConfigurationStorage.Cloud;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return ConfigurationStorage.AppData;
    }

    public void Activate(ConfigurationStorage mode)
    {
        Directory.CreateDirectory(AppDataRoot);
        var temp = ModeFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, mode switch
            {
                ConfigurationStorage.Local => "local",
                ConfigurationStorage.Cloud => "cloud",
                _ => "appdata"
            });
            File.Move(temp, ModeFile, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
