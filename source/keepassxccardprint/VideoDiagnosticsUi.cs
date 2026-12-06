using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace KeePassXCCardPrint;

internal static class VideoDiagnosticsUi
{
    internal static IBrush? Brush(Window owner,string key)=>owner.TryFindResource(key,out var value)?value as IBrush:null;
    // The Fluent template uses its own state resources in addition to the
    // shared ComboBox style. Resolve the existing application palette, not a
    // separate set of colors or a platform-default gray input.
    internal static void Input(Window owner,TextBox box)
    {
        box.MinHeight=26;box.Padding=new Thickness(6,3);box.FontSize=12;
        if(Brush(owner,"KpInputBrush") is { } bg)box.Background=bg;
        if(Brush(owner,"KpTextBrush") is { } fg)box.Foreground=fg;
        foreach(var (key,resource) in new[]{("TextControlBackground","KpInputBrush"),("TextControlBackgroundPointerOver","KpInputBrush"),
            ("TextControlBackgroundFocused","KpInputBrush")})
            if(Brush(owner,resource) is { } brush)box.Resources[key]=brush;
    }
    internal static void Combo(Window owner,ComboBox box)
    {
        box.MinHeight=26;box.Padding=new Thickness(6,3);box.FontSize=12;box.CornerRadius=new CornerRadius(2);
        box.BorderThickness=new Thickness(1);
        if(Brush(owner,"KpInputBrush") is { } bg)box.Background=bg;
        if(Brush(owner,"KpBorderBrush") is { } border)box.BorderBrush=border;
        if(Brush(owner,"KpTextBrush") is { } fg)box.Foreground=fg;
        foreach(var (key,resource) in new[]{("ComboBoxBackground","KpInputBrush"),("ComboBoxBackgroundPointerOver","KpRowHoverBrush"),
            ("ComboBoxBackgroundPressed","KpRowMarkedBrush"),("ComboBoxBorderBrush","KpBorderBrush"),
            ("ComboBoxBorderBrushPointerOver","KpAccentBrush"),("ComboBoxBorderBrushPressed","KpAccentBrush"),
            ("ComboBoxDropDownBackground","KpInputBrush"),("ComboBoxDropDownBorderBrush","KpBorderBrush"),
            ("ComboBoxDropDownGlyphForeground","KpTextBrush"),("ComboBoxDropDownGlyphForegroundFocused","KpTextBrush"),
            ("ComboBoxDropDownGlyphForegroundFocusedPressed","KpTextBrush")})
            if(Brush(owner,resource) is { } brush)box.Resources[key]=brush;
    }
}
