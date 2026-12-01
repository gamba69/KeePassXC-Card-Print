using KeePassXCCardPrint.Platforms.Windows;

namespace KeePassXCCardPrint.Testing;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindows() || args.Length != 0) return 2;
        WindowsHost.Configure();
        WorkbenchApplication.Start();
        return 0;
    }
}
