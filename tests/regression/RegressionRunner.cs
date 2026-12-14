using System.Text;

namespace KeePassXCCardPrint.Testing;

// Deterministic functional subset; physical trials and high-memory benchmarks
// remain manual. Never open real vaults or camera profiles from this entry point.
internal static class RegressionRunner
{
    internal static int Run(string folder)
    {
        Directory.CreateDirectory(folder);
        var report = new List<string>();
        bool failed = false;
        for (int i = 0; i < TechnologyTests.Names.Length; i++)
        {
            string name = TechnologyTests.Names[i];
            if (i == 9)
            {
                report.Add("[SKIP] " + name + " (manual memory benchmark)");
                continue;
            }
            try
            {
                string details = i == 3 ? TechnologyTests.Argon(CancellationToken.None, vectorsOnly: true)
                    : TechnologyTests.Run(i, folder, CancellationToken.None);
                report.Add("[PASS] " + name);
                if (name is "KDBX Card Print integration" or "KDBX archive source model" or "KDBX archive recovery writer" or "KDBX independent KeePassXC CLI" or "KPC-1 archive core" or "KPC-1 archive printing" or "KPC-META candidate preparation")
                    report.AddRange(details.Split('\n', StringSplitOptions.RemoveEmptyEntries));
            }
            catch (Exception ex)
            {
                failed = true;
                report.Add("[FAIL] " + name + ": " + ex.GetType().Name + ": " + ex.Message);
            }
        }
        File.WriteAllLines(Path.Combine(folder, "regression.txt"), report, new UTF8Encoding(false));
        return failed ? 1 : 0;
    }
}
