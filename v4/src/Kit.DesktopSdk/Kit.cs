using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace PortingKit.Desktop;

/// <summary>Names the shared resources every page binds to, so a theme change restyles open pages in place.</summary>
public static class KitKeys
{
    public const string Background = "Kit.Background";
    public const string Surface = "Kit.Surface";
    public const string Raised = "Kit.Raised";
    public const string Sidebar = "Kit.Sidebar";
    public const string Border = "Kit.Border";
    public const string Text = "Kit.Text";
    public const string Muted = "Kit.Muted";
    public const string Accent = "Kit.Accent";
    public const string Selection = "Kit.Selection";
    public const string OnAccent = "Kit.OnAccent";
    public const string Success = "Kit.Success";
    public const string Error = "Kit.Error";
    public const string Mono = "Kit.Mono";
    public const string SizeSmall = "Kit.Size.Small";
    public const string SizeBody = "Kit.Size.Body";
    public const string SizeLarge = "Kit.Size.Large";
    public const string SizeTitle = "Kit.Size.Title";
    public const string SizeHero = "Kit.Size.Hero";
    public const string RowHeight = "Kit.RowHeight";
}

/// <summary>Shared appearance state and the small set of building blocks host and add-on pages are made from.</summary>
public static class Kit
{
    public static AppearanceOptions Appearance { get; private set; } = new();
    public static ThemePalette Palette { get; private set; } = ThemePalette.Create(new());

    /// <summary>Raised on the UI thread after <see cref="Configure"/> has updated the shared resources.</summary>
    public static event EventHandler? AppearanceChanged;

    public static double Scale => Appearance.TextScale / 100.0;
    public static bool Compact => Appearance.Density == "Compact";

    /// <summary>Applies an appearance to the running application's resources.</summary>
    public static void Configure(AppearanceOptions appearance)
    {
        Appearance = appearance.Normalize();
        Palette = ThemePalette.Create(Appearance);
        if (Application.Current is { } application)
            Apply(application.Resources);
        AppearanceChanged?.Invoke(null, EventArgs.Empty);
    }

    private static void Apply(IResourceDictionary resources)
    {
        var p = Palette;
        void Brush(string key, Color color) => resources[key] = new SolidColorBrush(color);
        Brush(KitKeys.Background, p.Background);
        Brush(KitKeys.Surface, p.Surface);
        Brush(KitKeys.Raised, p.Raised);
        Brush(KitKeys.Sidebar, p.Sidebar);
        Brush(KitKeys.Border, p.Border);
        Brush(KitKeys.Text, p.Text);
        Brush(KitKeys.Muted, p.Muted);
        Brush(KitKeys.Accent, p.Accent);
        Brush(KitKeys.Selection, p.Selection);
        Brush(KitKeys.OnAccent, p.OnAccent);
        Brush(KitKeys.Success, p.Success);
        Brush(KitKeys.Error, p.Error);
        resources[KitKeys.Mono] = new FontFamily("Cascadia Mono, Consolas, Courier New");
        resources[KitKeys.SizeSmall] = 11.5 * Scale;
        resources[KitKeys.SizeBody] = 13.0 * Scale;
        resources[KitKeys.SizeLarge] = 16.0 * Scale;
        resources[KitKeys.SizeTitle] = 22.0 * Scale;
        resources[KitKeys.SizeHero] = 28.0 * Scale;
        resources[KitKeys.RowHeight] = (Compact ? 30.0 : 36.0) * Scale;
        resources["ContentControlThemeFontFamily"] = new FontFamily(Appearance.FontFamily);
        resources["ControlContentThemeFontSize"] = 13.0 * Scale;
        var hover = ThemePalette.Blend(p.Accent, p.IsDark ? Colors.White : Colors.Black, 0.14);
        var pressed = ThemePalette.Blend(p.Accent, p.IsDark ? Colors.Black : Colors.White, 0.18);
        Brush("AccentButtonBackground", p.Accent);
        Brush("AccentButtonBackgroundPointerOver", hover);
        Brush("AccentButtonBackgroundPressed", pressed);
        Brush("AccentButtonForeground", p.OnAccent);
        Brush("AccentButtonForegroundPointerOver", p.OnAccent);
        Brush("AccentButtonForegroundPressed", p.OnAccent);
        Brush("AccentButtonBorderBrush", p.Accent);
        Brush("AccentButtonBorderBrushPointerOver", hover);
        Brush("AccentButtonBorderBrushPressed", pressed);
        resources["TabItemHeaderFontSize"] = 15.0 * Scale;
        resources["ControlCornerRadius"] = new CornerRadius(0);
        resources["OverlayCornerRadius"] = new CornerRadius(0);
    }

    /// <summary>Binds a property to a shared resource, following later theme changes.</summary>
    public static T Bind<T>(this T control, AvaloniaProperty property, string key) where T : Control
    {
        control.Bind(property, control.GetResourceObservable(key));
        return control;
    }

    /// <summary>Applies a small change to a control inline while building a tree.</summary>
    public static T With<T>(this T control, Action<T> change) where T : Control
    {
        change(control);
        return control;
    }

    /// <summary>A text block in one of the shared sizes and colors. Long text wraps.</summary>
    public static TextBlock Text(string text, string size = KitKeys.SizeBody, string brush = KitKeys.Text, FontWeight? weight = null) =>
        new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontWeight = weight ?? FontWeight.Normal }
            .Bind(TextBlock.FontSizeProperty, size).Bind(TextBlock.ForegroundProperty, brush);

    public static TextBlock Muted(string text, string size = KitKeys.SizeBody) => Text(text, size, KitKeys.Muted);

    public static TextBlock Heading(string text) => Text(text, KitKeys.SizeTitle, weight: FontWeight.SemiBold);

    public static TextBlock Subheading(string text) => Text(text, KitKeys.SizeLarge, weight: FontWeight.SemiBold);

    /// <summary>A small upper-case label that names a group of controls.</summary>
    public static TextBlock Caption(string text)
    {
        var caption = Text(text.ToUpperInvariant(), KitKeys.SizeSmall, KitKeys.Muted, FontWeight.Bold);
        caption.LetterSpacing = 0.6;
        caption.TextWrapping = TextWrapping.NoWrap;
        return caption;
    }

    /// <summary>Paths, identifiers and counters, in the monospace face.</summary>
    public static TextBlock Mono(string text, string size = KitKeys.SizeSmall, string brush = KitKeys.Muted)
    {
        var mono = Text(text, size, brush).Bind(TextBlock.FontFamilyProperty, KitKeys.Mono);
        mono.TextWrapping = TextWrapping.NoWrap;
        mono.TextTrimming = TextTrimming.LeadingCharacterEllipsis;
        return mono;
    }

    public static Button Button(string text, Action click)
    {
        var button = new Button { Content = text };
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>A button whose work runs asynchronously. It stays disabled until the work ends and reports a failure in a dialog.</summary>
    public static Button Button(string text, Func<Task> click)
    {
        var button = new Button { Content = text };
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try
            {
                await click();
            }
            catch (Exception exception)
            {
                await KitDialogs.ShowErrorAsync(button, exception);
            }
            finally
            {
                button.IsEnabled = true;
            }
        };
        return button;
    }

    /// <summary>The next meaningful action on a page, drawn in the accent color.</summary>
    public static Button Primary(Button button)
    {
        button.Classes.Add("accent");
        return button;
    }

    public static Button Primary(string text, Action click) => Primary(Button(text, click));

    public static Button Primary(string text, Func<Task> click) => Primary(Button(text, click));

    /// <summary>A labelled input with optional help underneath.</summary>
    public static StackPanel Field(string label, Control input, string? help = null)
    {
        var field = new StackPanel { Spacing = 5 };
        field.Children.Add(Text(label, weight: FontWeight.SemiBold));
        field.Children.Add(input);
        if (!string.IsNullOrWhiteSpace(help))
            field.Children.Add(Muted(help, KitKeys.SizeSmall));
        return field;
    }

    /// <summary>A flat surface panel with a thin structural border.</summary>
    public static Border Card(Control child, double padding = 18) =>
        new Border { Child = child, Padding = new Thickness(padding), BorderThickness = new Thickness(1) }
            .Bind(Border.BackgroundProperty, KitKeys.Surface).Bind(Border.BorderBrushProperty, KitKeys.Border);

    /// <summary>A titled group of controls on a card.</summary>
    public static Border Section(string title, params Control[] children)
    {
        var stack = new StackPanel { Spacing = 16 };
        stack.Children.Add(Caption(title));
        foreach (var child in children)
            stack.Children.Add(child);
        return Card(stack);
    }

    /// <summary>Lays controls out side by side with a gap.</summary>
    public static StackPanel Row(params Control[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var child in children)
            row.Children.Add(child);
        return row;
    }

    /// <summary>A path box with a browse button beside it.</summary>
    public static Grid PathBox(TextBox box, Func<Task> browse)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        grid.Children.Add(box);
        var button = Button("Browse...", browse);
        Grid.SetColumn(button, 1);
        grid.Children.Add(button);
        return grid;
    }

    /// <summary>Opens a folder, or its parent with the file selected.</summary>
    /// <returns>False when the path no longer exists.</returns>
    public static bool Reveal(string path)
    {
        if (Directory.Exists(path))
        {
            var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            start.ArgumentList.Add(path);
            Process.Start(start)?.Dispose();
            return true;
        }
        if (!File.Exists(path))
            return false;
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false })?.Dispose();
        return true;
    }
}
