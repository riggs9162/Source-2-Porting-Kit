using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Media;

namespace PortingKit.Desktop;

/// <summary>Colors the native Windows title bar to match the palette.</summary>
internal static partial class NativeChrome
{
    private const int DarkMode = 20;
    private const int CaptionColor = 35;
    private const int TextColor = 36;

    public static void Apply(Window window)
    {
        if (window.TryGetPlatformHandle()?.Handle is not { } handle || handle == 0)
            return;
        var p = Kit.Palette;
        var dark = p.IsDark ? 1 : 0;
        DwmSetWindowAttribute(handle, DarkMode, ref dark, sizeof(int));
        var caption = ColorRef(p.Sidebar);
        DwmSetWindowAttribute(handle, CaptionColor, ref caption, sizeof(int));
        var text = ColorRef(p.Text);
        DwmSetWindowAttribute(handle, TextColor, ref text, sizeof(int));
    }

    private static int ColorRef(Color color) => color.R | color.G << 8 | color.B << 16;

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
