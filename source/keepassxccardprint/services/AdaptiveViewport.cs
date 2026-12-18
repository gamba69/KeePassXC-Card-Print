using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace KeePassXCCardPrint.Services;

// UI-only dimensions in DIPs. Docking is derived from the viewport, never
// from a saved preference, and does not change print geometry.
internal static class AdaptiveViewport
{
    internal static double MappingFraction(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, .25, .75) : .45;

    internal static double SourceConnectionHeight(double height) =>
        Math.Max(32, Math.Min(height*.65, height-160)-40);

    internal static double RestrictionsHeight(double height) =>
        Math.Max(0, Math.Min(150, Math.Min(height*.3, height-190)));

    // A side-docked column uses one uniform width, including the help button
    // and all dropdowns. Horizontal docking retains the compact dimensions.
    internal static double ToolbarButtonWidth(bool dockedSide, bool flyout) =>
        dockedSide || flyout ? 42 : 29;

    // 11/10 commands: seven/six normal tools, four flyouts, 2-DIP
    // intra-group gaps and five 8-DIP group divisions (including the rule).
    // Reserve the 4-DIP host padding and a small layout-rounding allowance.
    internal static double CompactToolbarWidth(bool duplex) =>
        (duplex ? 7 : 6)*ToolbarButtonWidth(false, false) + 4*ToolbarButtonWidth(false, true) +
        (duplex ? 5 : 4)*2 + 5*8 + 4 + 3;
    internal static bool UseSideToolbar(double width, bool duplex) =>
        double.IsFinite(width) && width > 0 && width < CompactToolbarWidth(duplex);

    internal static double DialogHeight(double workingHeightPx, double scaling) =>
        Math.Max(120, workingHeightPx / Math.Max(.1, scaling) - 40);

    internal static void LimitDialog(Window window)
    {
        window.Opened += (_, _) =>
        {
            var screen = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary;
            if (screen is null) return;
            double limit = Math.Min(window.MaxHeight, DialogHeight(screen.WorkingArea.Height, screen.Scaling));
            window.MinHeight = Math.Min(window.MinHeight, limit);
            window.MaxHeight = limit;
            if (double.IsFinite(window.Height) && window.Height > limit) window.Height = limit;
            Dispatcher.UIThread.Post(() =>
            {
                if (!window.IsVisible) return;
                var area = screen.WorkingArea;
                int height = (int)Math.Ceiling(window.Bounds.Height * screen.Scaling);
                int y = Math.Clamp(window.Position.Y, area.Y, Math.Max(area.Y,area.Bottom-height-32));
                if (window.Position.Y != y) window.Position = new PixelPoint(window.Position.X,y);
            }, DispatcherPriority.Loaded);
        };
    }
}
