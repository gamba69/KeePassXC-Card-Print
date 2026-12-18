using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.Rendering;

internal static class ConfigurationFileSelfTests
{
    internal static void Run(Action<bool, string> check)
    {
        var root = Path.Combine(Path.GetTempPath(), "kpc-config-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "fixture.json");
            byte[] first = [1, 2, 3], second = [4, 5, 6];
            ConfigurationFile.Write(path, first);
            File.SetLastWriteTimeUtc(path, new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            var stamp = File.GetLastWriteTimeUtc(path);
            ConfigurationFile.Write(path, first);
            check(File.GetLastWriteTimeUtc(path) == stamp, "identical configuration does not rewrite file");
            ConfigurationFile.Write(path, second);
            check(ConfigurationFile.ReadAllBytes(path).SequenceEqual(second), "changed configuration replaces previous bytes");
            bool rejected = false;
            try { ConfigurationFile.Write(path, first, overwrite: false); }
            catch (IOException) { rejected = true; }
            check(rejected && ConfigurationFile.ReadAllBytes(path).SequenceEqual(second), "configuration create-only never overwrites existing file");
            int attempts = 0;
            var recovered = ConfigurationFile.Retry(() =>
            {
                if (++attempts < 3) throw new IOException("Synthetic sharing violation.", unchecked((int)0x80070020));
                return true;
            });
            check(recovered && attempts == 3, "temporary sharing violation retried");
            attempts = 0;
            rejected = false;
            try
            {
                ConfigurationFile.Retry<bool>(() =>
                {
                    ++attempts;
                    throw new UnauthorizedAccessException("Synthetic access denial.");
                });
            }
            catch (UnauthorizedAccessException) { rejected = true; }
            check(rejected && attempts == 5, "persistent access denial stops after five attempts");
            rejected = false;
            try { ConfigurationFile.ReadAllBytes(path, 2); }
            catch (IOException) { rejected = true; }
            check(rejected, "configuration read respects actual opened-file size limit");
            // Real concurrent reads and writes must see only complete versions.
            var reader = Task.Run(() =>
            {
                for (int i = 0; i < 40; i++)
                {
                    var value = ConfigurationFile.ReadAllBytes(path);
                    if (!value.SequenceEqual(first) && !value.SequenceEqual(second)) return false;
                }
                return true;
            });
            for (int i = 0; i < 20; i++) ConfigurationFile.Write(path, i % 2 == 0 ? first : second);
            check(reader.GetAwaiter().GetResult(), "concurrent configuration readers see complete versions");
            // A Windows handle opened without delete sharing prevents replacement.
            // No failed save may remove the old file or leave a temporary payload.
            if (OperatingSystem.IsWindows())
            {
                using (var blocker = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    rejected = false;
                    try { ConfigurationFile.Write(path, first); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { rejected = true; }
                    check(rejected, "blocked Windows replacement reports failure");
                }
                check(ConfigurationFile.ReadAllBytes(path).SequenceEqual(second), "blocked replacement preserves previous bytes");
            }
            check(Directory.GetFiles(root).Length == 1, "atomic configuration writes clean temporary files");
            ConfigurationFile.Delete(path);
            ConfigurationFile.Delete(path);
            check(!File.Exists(path), "configuration deletion is idempotent");
            var store = new UiSettingsStore(root);
            store.Save(new UiSettings());
            check(CloudConfigurationArchive.Signature(root).Length == 64, "strict cloud snapshot accepts valid settings");
            // Unknown JSON properties must not become active settings or prevent a strict load.
            ConfigurationFile.WriteText(store.SettingsPath,
                "{\"SchemaVersion\":1,\"PreviewToolbarDock\":\"side\",\"Theme\":\"dark\",\"PreviewWheelStepPercent\":12}");
            var settings = store.LoadForCloud();
            check(settings.Theme == "dark" && settings.PreviewWheelStepPercent == 12,
                "removed toolbar setting does not affect reading current settings");
            store.Save(settings);
            using (var saved = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(store.SettingsPath)))
                check(!saved.RootElement.TryGetProperty("PreviewToolbarDock", out _) &&
                      saved.RootElement.GetProperty("Theme").GetString() == "dark",
                    "removed toolbar setting is omitted on save without losing current settings");
            var appearance=new CardAppearance{ArchiveCustomIcons=true,ArchiveHistory=true,DuplexEnabled=true};
            var overrides=new ArchivePrintOverrides();
            var chosen=overrides.Resolve(appearance) with
            {
                Flags=KeePassXCCardPrint.Archive.KpcSelectionFlags.None,
                Mode=KeePassXCCardPrint.Archive.KpcSelectionMode.SelectedFields,Fields=["Title","UserName"],
                Duplex=false,OneRecordPerCard=true,Encrypted=true,Anonymize=true
            };
            overrides.Apply(appearance,chosen);
            settings.ArchivePrint=overrides.Snapshot();
            store.Save(settings);
            var reopened=new ArchivePrintOverrides(store.LoadForCloud().ArchivePrint).Resolve(appearance);
            check(ArchivePrintOverrides.Key(reopened)==ArchivePrintOverrides.Key(chosen),
                "explicit archive print preferences survive settings reload including disabled history/icons and encryption mode");
            appearance.ArchiveHistory=false;appearance.ArchiveCustomIcons=false;
            overrides.Apply(appearance,chosen with { Flags=KeePassXCCardPrint.Archive.KpcSelectionFlags.History });
            overrides.Apply(appearance,chosen);
            settings.ArchivePrint=overrides.Snapshot();store.Save(settings);
            appearance.ArchiveHistory=true;
            check(new ArchivePrintOverrides(store.Load().ArchivePrint).Resolve(appearance).Flags==KeePassXCCardPrint.Archive.KpcSelectionFlags.None,
                "explicitly disabled archive history remains disabled even after a template change");
            check(CloudConfigurationArchive.Signature(root).Length==64,"cloud settings accept saved archive preferences");
            ConfigurationFile.WriteText(store.SettingsPath, "not-json");
            rejected = false;
            try { CloudConfigurationArchive.Signature(root); }
            catch (System.Text.Json.JsonException) { rejected = true; }
            check(rejected, "cloud snapshot refuses corrupt UI instead of silently publishing defaults");
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
