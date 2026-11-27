using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PortingKit.Core;

namespace PortingKit.Desktop;

/// <summary>Program paths, background work and appearance. Every change saves as soon as it is made.</summary>
internal sealed class SettingsPage : UserControl
{
    private static readonly string[] Accents = ["#E7A16A", "#76CFE1", "#A44C23", "#8FCBA9", "#C792EA", "#F2C94C"];
    private readonly KitHost host;
    private readonly TextBlock saved = Kit.Muted("", KitKeys.SizeSmall);

    public SettingsPage(KitHost host)
    {
        this.host = host;
        var stack = new StackPanel { Spacing = 18, Margin = new Thickness(36, 30, 36, 36), MaxWidth = 980, HorizontalAlignment = HorizontalAlignment.Left };
        var header = new DockPanel();
        DockPanel.SetDock(saved, Dock.Right);
        saved.VerticalAlignment = VerticalAlignment.Bottom;
        header.Children.Add(saved);
        header.Children.Add(Kit.Heading("Settings"));
        stack.Children.Add(header);
        stack.Children.Add(Programs());
        stack.Children.Add(Appearance());
        stack.Children.Add(Work());
        Content = new ScrollViewer { Content = stack };
    }

    private void Saved(string what) => saved.Text = $"{what} saved at {DateTime.Now:HH:mm:ss}";

    private Control Programs()
    {
        var rows = new List<(string Key, TextBox Box, Action Check, Func<string?> Find)>();
        Control Program(string key, string label, string help, Func<string?> find)
        {
            var box = new TextBox { Text = host.Settings.Get(key, ""), Watermark = "Not set" };
            box.Bind(TextBox.FontFamilyProperty, KitKeys.Mono);
            var state = new TextBlock { TextWrapping = TextWrapping.Wrap }.Bind(TextBlock.FontSizeProperty, KitKeys.SizeSmall);
            void Check()
            {
                var path = (box.Text ?? "").Trim();
                state.Text = path.Length == 0 ? "Not set. Tools look on PATH or ask for it." : File.Exists(path) ? "Found." : "No program at this path.";
                state.Foreground = new SolidColorBrush(path.Length == 0 ? Kit.Palette.Muted : File.Exists(path) ? Kit.Palette.Success : Kit.Palette.Error);
            }
            async Task Save()
            {
                await host.Settings.SetAsync(key, (box.Text ?? "").Trim());
                Check();
                Saved(label);
            }
            box.LostFocus += async (_, _) => { if ((box.Text ?? "").Trim() != host.Settings.Get(key, "")) await Save(); };
            var path = Kit.PathBox(box, async () =>
            {
                if (await KitDialogs.OpenFileAsync(box, label, box.Text, new FileFilter("Programs", "*.exe")) is { } chosen)
                {
                    box.Text = chosen;
                    await Save();
                }
            });
            rows.Add((key, box, Check, find));
            Check();
            var field = Kit.Field(label, path, help);
            field.Children.Add(state);
            return field;
        }
        var section = Kit.Section("Programs",
            Program("tools.vrf", "Source2Viewer-CLI", "Exports Source 2 models, materials, textures and sound events.", () => ProgramLocator.OnPath("Source2Viewer-CLI.exe")),
            Program("tools.studiomdl", "studiomdl", "Compiles ported models. StudioMDL CE or the Garry's Mod copy both work.", ProgramLocator.Studiomdl),
            Program("tools.ffmpeg", "ffmpeg", "Converts ported sounds.", () => ProgramLocator.OnPath("ffmpeg.exe")));
        var detect = Kit.Button("Find programs", async () =>
        {
            var found = 0;
            foreach (var (key, box, check, find) in rows)
            {
                if ((box.Text ?? "").Trim() is { Length: > 0 } existing && File.Exists(existing))
                    continue;
                if (await Task.Run(find) is not { } path)
                    continue;
                box.Text = path;
                await host.Settings.SetAsync(key, path);
                check();
                found++;
            }
            saved.Text = found == 0 ? "No missing programs were found." : $"Found {found} program{(found == 1 ? "" : "s")}.";
        });
        var help = Kit.Muted("Find programs looks on PATH and in your Steam libraries' Garry's Mod and Source SDK folders, and fills only the empty or broken paths.", KitKeys.SizeSmall);
        ((StackPanel)section.Child!).Children.Add(Kit.Row(detect).With(row => row.Children.Add(help.With(text => { text.VerticalAlignment = VerticalAlignment.Center; text.MaxWidth = 640; }))));
        return section;
    }

    private Control Appearance()
    {
        var options = Kit.Appearance;
        async Task Apply(Func<AppearanceOptions, AppearanceOptions> change)
        {
            var next = change(Kit.Appearance).Normalize();
            if (next == Kit.Appearance)
                return;
            Kit.Configure(next);
            await host.Settings.SetAsync("appearance", next);
            Saved("Appearance");
        }
        var themes = new WrapPanel { Orientation = Orientation.Horizontal };
        var swatches = new List<(string Name, Button Button)>();
        foreach (var name in AppearanceOptions.Themes)
        {
            var button = ThemeSwatch(name);
            button.Click += async (_, _) => await Apply(current => current with { Theme = name });
            swatches.Add((name, button));
            themes.Children.Add(button);
        }
        void MarkTheme()
        {
            foreach (var (name, button) in swatches)
                button.BorderBrush = new SolidColorBrush(name == Kit.Appearance.Theme ? Kit.Palette.Accent : Kit.Palette.Border);
        }
        MarkTheme();
        Kit.AppearanceChanged += (_, _) => MarkTheme();

        var accent = new TextBox { Text = options.AccentColor, Watermark = "Theme default", Width = 140 };
        accent.Bind(TextBox.FontFamilyProperty, KitKeys.Mono);
        accent.LostFocus += async (_, _) =>
        {
            var text = (accent.Text ?? "").Trim();
            if (text.Length == 0 || AppearanceOptions.TryColor(text, out _))
                await Apply(current => current with { AccentColor = text });
            else
                accent.Text = Kit.Appearance.AccentColor;
        };
        var accentRow = Kit.Row(accent);
        foreach (var color in Accents)
        {
            var dot = new Button { Width = 28, Height = 28, Background = new SolidColorBrush(Color.Parse(color)), Padding = new Thickness(0) };
            ToolTip.SetTip(dot, color);
            dot.Click += async (_, _) =>
            {
                accent.Text = color;
                await Apply(current => current with { AccentColor = color });
            };
            accentRow.Children.Add(dot);
        }
        var reset = Kit.Button("Theme default", async () =>
        {
            accent.Text = "";
            await Apply(current => current with { AccentColor = "" });
        });
        accentRow.Children.Add(reset);

        ComboBox Choice(IEnumerable<string> values, string selected, Func<AppearanceOptions, string, AppearanceOptions> change)
        {
            var items = values.ToArray();
            var combo = new ComboBox { ItemsSource = items, SelectedItem = selected, MinWidth = 180 };
            combo.SelectionChanged += async (_, _) => { if (combo.SelectedItem is string value) await Apply(current => change(current, value)); };
            return combo;
        }
        var font = Choice(AppearanceOptions.Fonts, options.FontFamily, (current, value) => current with { FontFamily = value });
        var size = Choice(AppearanceOptions.Scales.Select(scale => scale + "%"), options.TextScale + "%",
            (current, value) => current with { TextScale = int.Parse(value.TrimEnd('%'), CultureInfo.InvariantCulture) });
        var density = Choice(AppearanceOptions.Densities, options.Density, (current, value) => current with { Density = value });
        var workshop = new TextBox { Text = options.WorkspaceName, MaxLength = 60, Width = 300, HorizontalAlignment = HorizontalAlignment.Left };
        workshop.LostFocus += async (_, _) => await Apply(current => current with { WorkspaceName = workshop.Text ?? "" });
        var memory = new CheckBox { Content = "Show memory use under the navigation", IsChecked = options.ShowMemory };
        memory.IsCheckedChanged += async (_, _) => await Apply(current => current with { ShowMemory = memory.IsChecked == true });
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto"), ColumnSpacing = 24 };
        var cells = new[] { Kit.Field("Interface font", font), Kit.Field("Text size", size), Kit.Field("Spacing", density) };
        for (var index = 0; index < cells.Length; index++)
        {
            Grid.SetColumn(cells[index], index);
            grid.Children.Add(cells[index]);
        }
        return Kit.Section("Appearance",
            Kit.Field("Palette", themes),
            Kit.Field("Accent color", accentRow, "A #RRGGBB color. Accents too faint to read are adjusted."),
            grid,
            Kit.Field("Workshop name", workshop, "Shown on the home page."),
            memory);
    }

    private static Button ThemeSwatch(string name)
    {
        var palette = ThemePalette.Create(new AppearanceOptions(Theme: name));
        var sample = new Grid { ColumnDefinitions = new ColumnDefinitions("40,*"), Height = 64, Width = 150 };
        sample.Children.Add(new Border { Background = new SolidColorBrush(palette.Sidebar) });
        var body = new StackPanel { Spacing = 6, Margin = new Thickness(10), Background = new SolidColorBrush(palette.Background) };
        body.Children.Add(new Border { Height = 6, Width = 70, HorizontalAlignment = HorizontalAlignment.Left, Background = new SolidColorBrush(palette.Text) });
        body.Children.Add(new Border { Height = 6, Width = 50, HorizontalAlignment = HorizontalAlignment.Left, Background = new SolidColorBrush(palette.Muted) });
        body.Children.Add(new Border { Height = 12, Width = 44, HorizontalAlignment = HorizontalAlignment.Left, Background = new SolidColorBrush(palette.Accent) });
        Grid.SetColumn(body, 1);
        sample.Children.Add(body);
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(sample);
        content.Children.Add(Kit.Text(name, weight: FontWeight.SemiBold));
        return new Button { Content = content, Padding = new Thickness(8), BorderThickness = new Thickness(2), Margin = new Thickness(0, 0, 12, 0), Background = Brushes.Transparent };
    }

    private Control Work()
    {
        var options = host.Settings.Get("runtime", host.Options);
        var workers = new NumericUpDown { Minimum = 1, Maximum = 4, Value = options.Workers, FormatString = "0", Width = 160, HorizontalAlignment = HorizontalAlignment.Left };
        var cache = new NumericUpDown { Minimum = 16, Maximum = 65536, Increment = 128, Value = options.DiskCacheMegabytes, FormatString = "0", Width = 160, HorizontalAlignment = HorizontalAlignment.Left };
        async Task Save()
        {
            try
            {
                await host.Settings.SetAsync("runtime", new HostOptions((int)(workers.Value ?? 1), (int)(cache.Value ?? 512)).Validate());
                Saved("Background work");
            }
            catch (Exception exception)
            {
                await KitDialogs.ShowErrorAsync(this, exception);
            }
        }
        workers.ValueChanged += async (_, _) => await Save();
        cache.ValueChanged += async (_, _) => await Save();
        var clear = Kit.Button("Clear preview cache", async () =>
        {
            await host.Cache.ClearAsync();
            await KitDialogs.ShowAsync(this, AppIdentity.Name, "Unused cached previews were removed. Active previews were kept.");
        });
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto"), ColumnSpacing = 32 };
        var first = Kit.Field("Jobs at once", workers, "How many jobs run side by side.");
        var second = Kit.Field("Disk cache (MB)", cache, "Space kept for previews and exports.");
        Grid.SetColumn(second, 1);
        grid.Children.Add(first);
        grid.Children.Add(second);
        return Kit.Section("Background work", grid, Kit.Muted("These apply the next time Source Backport starts.", KitKeys.SizeSmall), Kit.Row(clear));
    }
}

/// <summary>Looks for helper programs in a few fixed places, never by searching whole drives.</summary>
internal static class ProgramLocator
{
    public static string? OnPath(string name)
    {
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var path = Path.Combine(folder.Trim('"'), name);
                if (File.Exists(path))
                    return path;
            }
            catch (ArgumentException)
            {
            }
        }
        return null;
    }

    public static string? Studiomdl()
    {
        string[] games = ["GarrysMod/bin/studiomdl.exe", "Source SDK Base 2013 Multiplayer/bin/studiomdl.exe", "Source SDK Base 2013 Singleplayer/bin/studiomdl.exe", "Half-Life 2/bin/studiomdl.exe"];
        foreach (var library in SteamPacks.Libraries())
            foreach (var game in games)
            {
                var path = Path.Combine(library, "steamapps", "common", game.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(path))
                    return path;
            }
        return OnPath("studiomdl.exe");
    }
}
