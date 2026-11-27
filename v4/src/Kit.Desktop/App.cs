using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using PortingKit.Core;

namespace PortingKit.Desktop;

/// <summary>Owns the Fluent theme, recolors it from the active palette, and opens the main window.</summary>
internal sealed class App(KitHost host) : Application
{
    private readonly ColorPaletteResources dark = new();
    private readonly ColorPaletteResources light = new();

    public override void Initialize()
    {
        var fluent = new FluentTheme();
        fluent.Palettes[ThemeVariant.Dark] = dark;
        fluent.Palettes[ThemeVariant.Light] = light;
        Styles.Add(fluent);
        Styles.Add(KitStyles());
        Kit.AppearanceChanged += (_, _) => ApplyPalette();
        Kit.Configure(host.Settings.Get("appearance", new AppearanceOptions()));
    }

    public override void OnFrameworkInitializationCompleted()
    {
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            host.Log.Write(LogLevel.Error, "desktop", e.Exception.ToString());
            e.Handled = true;
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } window })
                _ = KitDialogs.ShowErrorAsync(window, e.Exception);
        };
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            desktop.MainWindow = new MainWindow(host);
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Maps the palette onto Fluent's color slots, so every stock control follows the theme.</summary>
    private void ApplyPalette()
    {
        var p = Kit.Palette;
        var target = p.IsDark ? dark : light;
        Color Mix(Color a, Color b, double amount) => ThemePalette.Blend(a, b, amount);
        target.Accent = p.Accent;
        target.RegionColor = p.Background;
        target.AltHigh = p.Background;
        target.AltMediumHigh = p.Background;
        target.AltMedium = p.Surface;
        target.AltMediumLow = p.Surface;
        target.AltLow = p.Surface;
        target.BaseHigh = p.Text;
        target.BaseMediumHigh = Mix(p.Text, p.Background, 0.15);
        target.BaseMedium = p.Muted;
        target.BaseMediumLow = Mix(p.Muted, p.Background, 0.35);
        target.BaseLow = p.Border;
        target.ChromeAltLow = p.Text;
        target.ChromeBlackHigh = Colors.Black;
        target.ChromeBlackMedium = Mix(Colors.Black, p.Background, 0.3);
        target.ChromeBlackMediumLow = Mix(Colors.Black, p.Background, 0.6);
        target.ChromeBlackLow = Mix(Colors.Black, p.Background, 0.8);
        target.ChromeDisabledHigh = p.Border;
        target.ChromeDisabledLow = p.Muted;
        target.ChromeGray = p.Muted;
        target.ChromeHigh = p.Border;
        target.ChromeLow = p.Surface;
        target.ChromeMedium = p.Raised;
        target.ChromeMediumLow = p.Surface;
        target.ChromeWhite = Colors.White;
        target.ListLow = p.Raised;
        target.ListMedium = p.Selection;
        target.ErrorText = p.Error;
        RequestedThemeVariant = p.IsDark ? ThemeVariant.Dark : ThemeVariant.Light;
    }

    private static DynamicResourceExtension R(string key) => new(key);

    /// <summary>The few rules the Fluent theme does not cover: navigation rows, square corners and the shared type.</summary>
    private static Styles KitStyles()
    {
        var styles = new Styles();
        void Add(Func<Selector?, Selector> selector, params (AvaloniaProperty Property, object? Value)[] setters)
        {
            var style = new Style(selector);
            foreach (var (property, value) in setters)
                style.Setters.Add(new Setter(property, value));
            styles.Add(style);
        }
        Add(x => x.OfType<Window>(),
            (TemplatedControl.FontFamilyProperty, R("ContentControlThemeFontFamily")),
            (TemplatedControl.FontSizeProperty, R(KitKeys.SizeBody)),
            (TemplatedControl.BackgroundProperty, R(KitKeys.Background)),
            (TemplatedControl.ForegroundProperty, R(KitKeys.Text)));
        Add(x => x.OfType<Button>().Class("nav"),
            (TemplatedControl.BackgroundProperty, Brushes.Transparent),
            (TemplatedControl.BorderThicknessProperty, new Thickness(3, 0, 0, 0)),
            (TemplatedControl.BorderBrushProperty, Brushes.Transparent),
            (Layoutable.HorizontalAlignmentProperty, HorizontalAlignment.Stretch),
            (ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
            (ContentControl.VerticalContentAlignmentProperty, VerticalAlignment.Center),
            (TemplatedControl.PaddingProperty, new Thickness(17, 0, 14, 0)),
            (Layoutable.MinHeightProperty, R(KitKeys.RowHeight)));
        Add(x => x.OfType<Button>().Class("nav").Class("selected"),
            (TemplatedControl.BackgroundProperty, R(KitKeys.Selection)),
            (TemplatedControl.BorderBrushProperty, R(KitKeys.Accent)),
            (TemplatedControl.ForegroundProperty, R(KitKeys.Accent)),
            (TemplatedControl.FontWeightProperty, FontWeight.SemiBold));
        Add(x => x.OfType<Button>().Class("nav").Class("selected").Class(":pointerover").Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"),
            (ContentPresenter.BackgroundProperty, R(KitKeys.Selection)),
            (ContentPresenter.BorderBrushProperty, R(KitKeys.Accent)),
            (ContentPresenter.ForegroundProperty, R(KitKeys.Accent)));
        Add(x => x.OfType<Button>().Class("tile"),
            (TemplatedControl.BackgroundProperty, R(KitKeys.Surface)),
            (TemplatedControl.BorderBrushProperty, R(KitKeys.Border)),
            (TemplatedControl.BorderThicknessProperty, new Thickness(1)),
            (TemplatedControl.PaddingProperty, new Thickness(18, 16)),
            (ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
            (ContentControl.VerticalContentAlignmentProperty, VerticalAlignment.Top));
        Add(x => x.OfType<Button>().Class("tile").Class(":pointerover").Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"),
            (ContentPresenter.BackgroundProperty, R(KitKeys.Raised)),
            (ContentPresenter.BorderBrushProperty, R(KitKeys.Accent)));
        Add(x => x.OfType<Button>().Class("link"),
            (TemplatedControl.BackgroundProperty, Brushes.Transparent),
            (TemplatedControl.BorderThicknessProperty, new Thickness(0)),
            (TemplatedControl.PaddingProperty, new Thickness(4, 2)),
            (TemplatedControl.ForegroundProperty, R(KitKeys.Accent)));
        Add(x => x.OfType<ToggleButton>().Class("chip"),
            (TemplatedControl.PaddingProperty, new Thickness(12, 4)),
            (TemplatedControl.BackgroundProperty, Brushes.Transparent),
            (TemplatedControl.BorderBrushProperty, R(KitKeys.Border)),
            (TemplatedControl.BorderThicknessProperty, new Thickness(1)));
        Add(x => x.OfType<ToggleButton>().Class("chip").Class(":checked").Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"),
            (ContentPresenter.BackgroundProperty, R(KitKeys.Selection)),
            (ContentPresenter.BorderBrushProperty, R(KitKeys.Accent)),
            (ContentPresenter.ForegroundProperty, R(KitKeys.Accent)));
        Add(x => x.OfType<ListBoxItem>(),
            (TemplatedControl.PaddingProperty, new Thickness(0)),
            (ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        foreach (var state in new[] { ":selected", ":selected:pointerover", ":selected:pressed", ":selected:focus" })
        {
            var classes = state.Split(':', StringSplitOptions.RemoveEmptyEntries);
            Add(x => classes.Aggregate(x.OfType<ListBoxItem>(), (selector, name) => selector.Class(":" + name)).Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"),
                (ContentPresenter.BackgroundProperty, R(KitKeys.Selection)),
                (ContentPresenter.ForegroundProperty, R(KitKeys.Text)));
        }
        Add(x => x.OfType<ListBox>(),
            (TemplatedControl.BackgroundProperty, Brushes.Transparent));
        Add(x => x.OfType<Expander>(),
            (Layoutable.HorizontalAlignmentProperty, HorizontalAlignment.Stretch),
            (ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        return styles;
    }
}
