using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;

namespace PortingKit.Desktop;

/// <summary>Picks files or folders inside a game's pack and returns them as <c>vpk:</c> source lines.</summary>
internal sealed class PackPicker : Window
{
    private const int MaxLines = 250;
    private static string lastPack = "";
    private readonly TextBox pack = new() { Watermark = "Path to a _dir.vpk file" };
    private readonly TextBox filter = new() { Watermark = "Filter: words that must all appear, for example props_ crate" };
    private readonly CheckBox onlyType = new();
    private readonly ListBox list = new() { SelectionMode = SelectionMode.Multiple };
    private readonly TextBlock status = Kit.Muted("", KitKeys.SizeSmall);
    private readonly Button addSelected;
    private readonly Button addShown;
    private readonly Button addFolder;
    private readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(160) };
    private readonly string extension;
    private readonly bool folders;
    private string[] files = [];
    private List<string> shown = [];
    private int version;

    private PackPicker(string extension, bool folders)
    {
        this.extension = extension;
        this.folders = folders;
        Title = "Add from a pack";
        Width = 980;
        Height = 700;
        MinWidth = 720;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        pack.Bind(TextBox.FontFamilyProperty, KitKeys.Mono);
        onlyType.Content = extension.Length > 0 ? $"Only {extension} files" : "Only Source 2 resources";
        onlyType.IsChecked = true;
        list.ItemTemplate = new FuncDataTemplate<string>((path, _) =>
        {
            var text = Kit.Mono(path ?? "", KitKeys.SizeBody, KitKeys.Text);
            text.Margin = new Thickness(10, 4);
            return text;
        });
        addSelected = Kit.Primary("Add selected", () => Close(Lines(list.SelectedItems?.Cast<string>() ?? [])));
        addShown = Kit.Button("Add all shown", () => Close(Lines(shown)));
        addFolder = Kit.Button("Add folder", () => Close(Lines([FolderPrefix()])));
        var cancel = Kit.Button("Cancel", () => Close(Array.Empty<string>()));
        cancel.IsCancel = true;

        var detected = Kit.Row();
        detected.Children.Add(Kit.Muted("Found:", KitKeys.SizeSmall));
        foreach (var (game, path) in SteamPacks.Find())
        {
            var link = Kit.Button(game, () => pack.Text = path);
            link.Classes.Add("link");
            ToolTip.SetTip(link, path);
            detected.Children.Add(link);
        }
        detected.IsVisible = detected.Children.Count > 1;
        var browse = Kit.PathBox(pack, async () =>
        {
            if (await KitDialogs.OpenFileAsync(this, "Choose a pack", pack.Text, new FileFilter("Pack directory", "*_dir.vpk"), new FileFilter("All packs", "*.vpk")) is { } chosen)
                pack.Text = chosen;
        });

        var top = new StackPanel { Spacing = 10, Margin = new Thickness(24, 20, 24, 12) };
        top.Children.Add(Kit.Subheading("Add from a pack"));
        top.Children.Add(Kit.Muted("Pick models, materials or folders straight out of a game's pack. They are added as vpk: lines, the same text Source 2 Viewer copies."));
        top.Children.Add(browse);
        top.Children.Add(detected);
        var search = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 16 };
        search.Children.Add(filter);
        Grid.SetColumn(onlyType, 1);
        search.Children.Add(onlyType);
        top.Children.Add(search);
        var bottom = new DockPanel { Margin = new Thickness(24, 12, 24, 18) };
        var buttons = Kit.Row(addSelected, addShown, addFolder, cancel);
        DockPanel.SetDock(buttons, Dock.Right);
        bottom.Children.Add(buttons);
        status.VerticalAlignment = VerticalAlignment.Center;
        bottom.Children.Add(status);
        var body = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        body.Children.Add(top);
        body.Children.Add(bottom);
        body.Children.Add(Kit.Card(list, 0).With(card => card.Margin = new Thickness(24, 0)));
        Content = body;

        pack.TextChanged += (_, _) => _ = LoadAsync();
        filter.TextChanged += (_, _) => { debounce.Stop(); debounce.Start(); };
        onlyType.IsCheckedChanged += (_, _) => Apply();
        debounce.Tick += (_, _) => { debounce.Stop(); Apply(); };
        list.SelectionChanged += (_, _) => UpdateButtons();
        list.DoubleTapped += (_, _) => { if (list.SelectedItem is string one) Close(Lines([one])); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(Array.Empty<string>()); };
        Opened += (_, _) =>
        {
            pack.Text = lastPack.Length > 0 ? lastPack : SteamPacks.Find().Select(found => found.Path).FirstOrDefault() ?? "";
            filter.Focus();
        };
        Closed += (_, _) => debounce.Stop();
        UpdateButtons();
    }

    /// <summary>Shows the picker over the window that holds <paramref name="owner"/>.</summary>
    /// <param name="extension">The resource type the tool takes, for example <c>.vmdl_c</c>, or empty for any.</param>
    /// <param name="folders">Whether the tool also takes a pack folder, written with a trailing slash.</param>
    public static async Task<IReadOnlyList<string>> ShowAsync(Visual owner, string extension, bool folders)
    {
        if (TopLevel.GetTopLevel(owner) is not Window window)
            return [];
        return await new PackPicker(extension, folders).ShowDialog<string[]?>(window) ?? [];
    }

    private async Task LoadAsync()
    {
        var path = (pack.Text ?? "").Trim().Trim('"');
        var current = ++version;
        files = [];
        Apply();
        if (path.Length == 0 || !File.Exists(path))
        {
            status.Text = path.Length == 0 ? "Choose a pack." : "There is no pack at that path.";
            return;
        }
        status.Text = "Reading the pack...";
        try
        {
            var read = await Task.Run(() => VpkIndex.Read(path));
            if (current != version)
                return;
            files = read;
            lastPack = path;
            Apply();
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or EndOfStreamException)
        {
            if (current == version)
                status.Text = exception.Message;
        }
    }

    private void Apply()
    {
        var terms = (filter.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var typed = onlyType.IsChecked == true;
        shown = [.. files.Where(file =>
            (!typed || (extension.Length > 0 ? file.EndsWith(extension, StringComparison.OrdinalIgnoreCase) : file.EndsWith("_c", StringComparison.OrdinalIgnoreCase))) &&
            terms.All(term => file.Contains(term, StringComparison.OrdinalIgnoreCase)))];
        list.ItemsSource = shown;
        if (files.Length > 0)
            status.Text = $"{files.Length.ToString("N0", CultureInfo.CurrentCulture)} files in the pack, {shown.Count.ToString("N0", CultureInfo.CurrentCulture)} shown";
        UpdateButtons();
    }

    /// <summary>The folder the filter names, when it reads as one, for example <c>materials/tiles/</c>.</summary>
    private string FolderPrefix()
    {
        var text = (filter.Text ?? "").Trim().Replace('\\', '/');
        return text.EndsWith('/') ? text.TrimStart('/') : "";
    }

    private void UpdateButtons()
    {
        var selected = list.SelectedItems?.Count ?? 0;
        addSelected.Content = selected <= 1 ? "Add selected" : $"Add {selected} selected";
        addSelected.IsEnabled = selected is > 0 and <= MaxLines;
        addShown.Content = $"Add all {shown.Count.ToString("N0", CultureInfo.CurrentCulture)} shown";
        addShown.IsEnabled = shown.Count is > 0 and <= MaxLines;
        ToolTip.SetTip(addShown, shown.Count > MaxLines ? $"Narrow the filter to {MaxLines} files or fewer, or add their folder." : null);
        var folder = FolderPrefix();
        addFolder.IsVisible = folders;
        addFolder.IsEnabled = folder.Length > 0 && files.Any(file => file.StartsWith(folder, StringComparison.OrdinalIgnoreCase));
        addFolder.Content = folder.Length > 0 ? $"Add folder {folder}" : "Add folder (type one ending in /)";
    }

    private string[] Lines(IEnumerable<string> entries)
    {
        var path = (pack.Text ?? "").Trim().Trim('"').Replace('\\', '/');
        return [.. entries.Where(entry => entry.Length > 0).Select(entry => $"vpk:{path}:{entry}")];
    }
}
