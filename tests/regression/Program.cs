using System.Runtime.CompilerServices;
using KeePassXCCardPrint.Platforms.Windows;

namespace KeePassXCCardPrint.Testing;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindows() || args.Length != 2 ||
            args[0] is not ("--managed" or "--aot")) return 2;
        if (RuntimeFeature.IsDynamicCodeSupported != (args[0] == "--managed"))
        {
            Console.Error.WriteLine("[FAIL] Unexpected runtime mode.");
            return 2;
        }
        WindowsHost.Configure();
        return RegressionRunner.Run(args[1]);
    }
}
