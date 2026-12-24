using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PortingKit.Desktop;

namespace PortingKit.Addons.Soundscapes;

internal sealed class SoundscapePage(IAddonContext addon) : IDesktopPage
{
    public string Name => "Soundscape port";
    public string Category => "Sounds";
    public string Description => "Browse a game's soundscapes, listen to them, and port them with their sound events and sounds.";
    public Control Create(DesktopContext context) => new SoundscapeWorkspace(addon, context);
}

/// <summary>One rule of a ported soundscape, flattened for the preview list and the player.</summary>
/// <param name="Soundscape">The soundscape the rule belongs to, which differs from the selected one for nested rules.</param>
/// <param name="Loop">True for a rule that plays continuously.</param>
/// <param name="Waves">The Source 1 paths the rule plays or picks between.</param>
internal sealed record PreviewRule(string Soundscape, bool Loop, IReadOnlyList<string> Waves, double VolumeLow, double VolumeHigh, double TimeLow, double TimeHigh, string Placement)
{
    private const string SoundCharacters = "*#@<>^)}$!?&~";

    /// <summary>Lists the rules of a soundscape in a ported script, following the soundscapes it plays.</summary>
    public static List<PreviewRule> Flatten(KvBlock script, string name)
    {
        var rules = new List<PreviewRule>();
        Collect(script, name, 1, rules, new(StringComparer.OrdinalIgnoreCase));
        return rules;
    }

    public static string Clean(string wave) => wave.TrimStart(SoundCharacters.ToCharArray()).Replace('\\', '/');

    private static void Collect(KvBlock script, string name, double scale, List<PreviewRule> rules, HashSet<string> seen)
    {
        if (!seen.Add(name) || script.Block(name) is not { } body) return;
        foreach (var (key, value) in body.Pairs)
        {
            if (value is not KvBlock rule) continue;
            var (volumeLow, volumeHigh) = Pair(rule.Text("volume"), 1);
            var placement = rule.Text("origin") is { } origin ? $"at {origin}" : rule.Text("position") is { } position ? $"position {position}" : "everywhere";
            switch (key.ToLowerInvariant())
            {
                case "playlooping" when rule.Text("wave") is { } wave:
                    rules.Add(new(name, true, [Clean(wave)], volumeLow * scale, volumeHigh * scale, 0, 0, placement));
                    break;
                case "playrandom" when rule.Block("rndwave") is { } waves:
                    var (timeLow, timeHigh) = Pair(rule.Text("time"), 5);
                    rules.Add(new(name, false, [.. waves.Texts("wave").Select(Clean)], volumeLow * scale, volumeHigh * scale, timeLow, timeHigh, placement));
                    break;
                case "playsoundscape" when rule.Text("name") is { } nested:
                    Collect(script, nested, scale * volumeHigh, rules, seen);
                    break;
            }
        }
        seen.Remove(name);
    }

    private static (double Low, double High) Pair(string? text, double fallback)
    {
        var parts = (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part => double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : fallback).ToArray();
        return parts.Length switch { 0 => (fallback, fallback), 1 => (parts[0], parts[0]), _ => (Math.Min(parts[0], parts[1]), Math.Max(parts[0], parts[1])) };
    }
}

/// <summary>One soundscape in the list. Its tick mirrors membership in the workspace's picked set.</summary>
internal sealed class SoundscapeRow : INotifyPropertyChanged
{
    private readonly HashSet<string> picked;
    private readonly Action changed;

    /// <summary>Wraps one soundscape for the list.</summary>
    /// <param name="entry">The soundscape shown on the row.</param>
    /// <param name="picked">The workspace's set of ticked soundscape names, shared by every row.</param>
    /// <param name="changed">Called after the tick changes from the row itself, so the port button can follow.</param>
    public SoundscapeRow(SoundscapeEntry entry, HashSet<string> picked, Action changed)
    {
        Entry = entry;
        this.picked = picked;
        this.changed = changed;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public SoundscapeEntry Entry { get; }

    public string Name => Entry.Name;

    public string Script => Entry.File;

    public string Kind => Entry.Kind;

    public string RuleCount => (Entry.Events + Entry.Rules + Entry.Nested).ToString(CultureInfo.InvariantCulture);

    /// <summary>Whether the soundscape is ticked for porting. Setting it updates the picked set and the port button.</summary>
    public bool Picked
    {
        get => picked.Contains(Name);
        set
        {
            if (value) picked.Add(Name);
            else picked.Remove(Name);
            changed();
            Refresh();
        }
    }

    /// <summary>Tells the list that the tick changed from outside the row.</summary>
    public void Refresh() => PropertyChanged?.Invoke(this, new(nameof(Picked)));
}

/// <summary>One rule line of the Sounds tab, already formatted for display.</summary>
internal sealed record RuleLine(string Plays, string Sound, string Volume, string Every, string Where, string Tooltip);

/// <summary>Lists a game's soundscapes, previews them, and queues the port job for the ticked ones.</summary>
internal sealed class SoundscapeWorkspace : UserControl, IDisposable
{
    private const string PortToolId = "soundscapes/port";
    private readonly IAddonContext addon;
    private readonly DesktopContext desktop;
    private readonly CancellationTokenSource lifetime = new();
    private readonly SoundPlayer player = new();
    private readonly Random random = new();
    private readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly List<DispatcherTimer> schedules = [];
    private readonly HashSet<string> picked = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<SoundscapeEntry> shown = [];
    private readonly ObservableCollection<SoundscapeRow> rows = [];
    private readonly ObservableCollection<RuleLine> ruleLines = [];
    private readonly TextBox sourceBox = new() { Watermark = "vpk:S:/SteamLibrary/steamapps/common/Half-Life Alyx/game/hlvr/pak01_dir.vpk:scripts/" };
    private readonly TextBox searchBox = new() { Watermark = "Filter by name or script" };
    private readonly ListBox list = new() { SelectionMode = SelectionMode.Multiple, ItemTemplate = new FuncDataTemplate<SoundscapeRow>((_, _) => SoundscapeRowView(), true) };
    private readonly ListBox rulesList = new() { ItemTemplate = new FuncDataTemplate<RuleLine>((_, _) => RuleRowView(), true) };
    private readonly TextBox scriptBox = ReadOnlyBox(TextWrapping.NoWrap, mono: true);
    private readonly TextBox notesBox = ReadOnlyBox(TextWrapping.Wrap, mono: false);
    private readonly TextBox outputBox = new();
    private readonly TextBox prefixBox = new() { Watermark = "my_name/hlvr" };
    private readonly TextBox namePrefixBox = InputField();
    private readonly TextBox eventPrefixBox = InputField();
    private readonly TextBox scriptNameBox = InputField();
    private readonly TextBox luaNameBox = InputField();
    private readonly TextBox gmodBox = InputField();
    private readonly TextBox eventsBox = ExtraEventsBox();
    private readonly CheckBox foldCheck = new() { Content = "Fold surround beds to their front pair" };
    private readonly CheckBox monoCheck = new() { Content = "Mix the sounds down to mono, for events that entities play" };
    private readonly TextBox oneShotBox = InputField();
    private readonly CheckBox soundsCheck = new() { Content = "Port the sounds" };
    private readonly CheckBox manifestCheck = new() { Content = "Merge into Garry's Mod's soundscape manifest" };
    private readonly TextBlock status = Kit.Text("Paste a source to list its soundscapes.");
    private readonly TextBlock playing = Kit.Text("");
    private readonly Button portButton;
    private GameSource? source;
    private SoundscapeLibrary? library;
    private EventTable? table;
    private PortResult? preview;
    private List<PreviewRule> rules = [];
    private int loadVersion;
    private int previewVersion;
    private int playVersion;
    private bool restoring;
    private bool filling;
    private bool disposed;
    private SoundscapeEntry? previewed;

    /// <summary>Builds the page and restores the draft the user left last time.</summary>
    public SoundscapeWorkspace(IAddonContext addon, DesktopContext desktop)
    {
        this.addon = addon;
        this.desktop = desktop;
        portButton = Kit.Primary(Kit.Button("Port ticked soundscapes", () => Run(PortAsync)));
        list.ItemsSource = rows;
        rulesList.ItemsSource = ruleLines;
        Padding = new Thickness(28, 24, 28, 20);
        Content = Page();

        debounce.Tick += (_, _) =>
        {
            debounce.Stop();
            Run(LoadSourceAsync);
        };
        sourceBox.TextChanged += (_, _) => Restart(debounce);
        searchBox.TextChanged += (_, _) => RefreshList();
        eventsBox.TextChanged += (_, _) => UpdatePortButton();
        list.SelectionChanged += (_, _) => Run(SelectionChangedAsync);
        list.AddHandler(InputElement.KeyDownEvent, new EventHandler<KeyEventArgs>(ListKeyDown), RoutingStrategies.Tunnel);
        rulesList.DoubleTapped += (_, e) =>
        {
            if (e.Source is Visual visual && visual.FindAncestorOfType<ListBoxItem>() is not null)
                Run(PlayRuleAsync);
        };
        foldCheck.IsCheckedChanged += (_, _) => Run(OptionChangedAsync);
        prefixBox.LostFocus += (_, _) => Run(OptionChangedAsync);
        namePrefixBox.LostFocus += (_, _) => Run(OptionChangedAsync);
        Restore();
    }

    private static TextBox InputField() => new() { Width = 360 * Kit.Scale };

    private static TextBox ExtraEventsBox()
    {
        var box = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Width = 360 * Kit.Scale, Height = 80 * Kit.Scale };
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        return box;
    }

    private static TextBox ReadOnlyBox(TextWrapping wrapping, bool mono)
    {
        var box = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = wrapping };
        ScrollViewer.SetHorizontalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        return mono ? box.Bind(TextBox.FontFamilyProperty, KitKeys.Mono).Bind(TextBox.FontSizeProperty, KitKeys.SizeSmall) : box;
    }

    private static void Restart(DispatcherTimer timer)
    {
        timer.Stop();
        timer.Start();
    }

    /// <summary>Starts asynchronous work from a UI event without blocking it, and reports a failure in a dialog.</summary>
    private void Run(Func<Task> work) => _ = RunAsync(work);

    private async Task RunAsync(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception exception)
        {
            await KitDialogs.ShowErrorAsync(this, exception);
        }
    }

    private static T At<T>(T control, int column = 0, int row = 0) where T : Control
    {
        Grid.SetColumn(control, column);
        Grid.SetRow(control, row);
        return control;
    }

    private static T Spaced<T>(T control) where T : Control
    {
        control.Margin = new Thickness(0, 0, 8, 8);
        return control;
    }

    private static TextBlock FieldLabel(string text)
    {
        var label = Kit.Text(text, weight: FontWeight.SemiBold);
        label.VerticalAlignment = VerticalAlignment.Center;
        label.TextWrapping = TextWrapping.NoWrap;
        return label;
    }

    private static TextBlock ColumnTitle(string text)
    {
        var title = Kit.Text(text, KitKeys.SizeSmall, KitKeys.Muted, FontWeight.SemiBold);
        title.TextWrapping = TextWrapping.NoWrap;
        return title;
    }

    private static TextBlock RowText(string path)
    {
        var text = Kit.Text("");
        text.TextWrapping = TextWrapping.NoWrap;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.VerticalAlignment = VerticalAlignment.Center;
        text.Bind(TextBlock.TextProperty, new Binding(path));
        return text;
    }

    private static ColumnDefinitions Columns(params GridLength[] widths)
    {
        var columns = new ColumnDefinitions();
        foreach (var width in widths)
            columns.Add(new ColumnDefinition(width));
        return columns;
    }

    private static ColumnDefinitions SoundscapeColumns() => Columns(
        new GridLength(36 * Kit.Scale), GridLength.Star, new GridLength(150 * Kit.Scale), new GridLength(80 * Kit.Scale), new GridLength(52 * Kit.Scale));

    private static ColumnDefinitions RuleColumns() => Columns(
        new GridLength(64 * Kit.Scale), GridLength.Star, new GridLength(72 * Kit.Scale), new GridLength(72 * Kit.Scale), new GridLength(150 * Kit.Scale));

    private static Grid Cells(ColumnDefinitions columns, params Control[] cells)
    {
        var grid = new Grid { ColumnDefinitions = columns, ColumnSpacing = 8 };
        for (var index = 0; index < cells.Length; index++)
            grid.Children.Add(At(cells[index], index));
        return grid;
    }

    private static Grid HeaderRow(ColumnDefinitions columns, params string[] titles)
    {
        var header = Cells(columns, titles.Select(ColumnTitle).Cast<Control>().ToArray());
        header.Margin = new Thickness(10, 0, 10, 4);
        return header;
    }

    private static Control SoundscapeRowView()
    {
        var check = new CheckBox { VerticalAlignment = VerticalAlignment.Center };
        check.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(SoundscapeRow.Picked)) { Mode = BindingMode.TwoWay });
        var row = Cells(
            SoundscapeColumns(),
            check,
            RowText(nameof(SoundscapeRow.Name)),
            RowText(nameof(SoundscapeRow.Script)),
            RowText(nameof(SoundscapeRow.Kind)),
            RowText(nameof(SoundscapeRow.RuleCount)));
        return row.Bind(Layoutable.MinHeightProperty, KitKeys.RowHeight);
    }

    private static Control RuleRowView()
    {
        var sound = RowText(nameof(RuleLine.Sound));
        sound.Bind(ToolTip.TipProperty, new Binding(nameof(RuleLine.Tooltip)));
        return Cells(
            RuleColumns(),
            RowText(nameof(RuleLine.Plays)),
            sound,
            RowText(nameof(RuleLine.Volume)),
            RowText(nameof(RuleLine.Every)),
            RowText(nameof(RuleLine.Where))).Bind(Layoutable.MinHeightProperty, KitKeys.RowHeight);
    }

    private Control Page()
    {
        var page = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto,Auto"), RowSpacing = 12 };
        var header = new StackPanel { Spacing = 6 };
        header.Children.Add(Kit.Heading("Soundscape port"));
        header.Children.Add(Kit.Muted("Paste a game's pack, tick the soundscapes you want and port them. You get a Source 1 soundscape script, Lua definitions for every sound event, and the sounds under your own folder."));
        page.Children.Add(At(header, 0, 0));
        page.Children.Add(At(SourceRow(), 0, 1));
        page.Children.Add(At(Body(), 0, 2));
        page.Children.Add(At(OutputRow(), 0, 3));
        page.Children.Add(At(Footer(), 0, 4));
        return page;
    }

    private Control SourceRow()
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 12 };
        row.Children.Add(At(FieldLabel("Source"), 0));
        row.Children.Add(At(Kit.PathBox(sourceBox, BrowseSourceAsync), 1));
        return row;
    }

    private Control Body()
    {
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("46*,54*"), ColumnSpacing = 16, Margin = new Thickness(0, 6) };
        body.Children.Add(At(Soundscapes(), 0));
        body.Children.Add(At(Details(), 1));
        return body;
    }

    private Control Soundscapes()
    {
        var left = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*"), RowSpacing = 8 };
        var filter = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8 };
        filter.Children.Add(At(searchBox, 0));
        filter.Children.Add(At(Kit.Button("Tick shown", () => TickShown(true)), 1));
        filter.Children.Add(At(Kit.Button("Untick all", () => TickShown(false)), 2));
        left.Children.Add(At(filter, 0, 0));
        left.Children.Add(At(HeaderRow(SoundscapeColumns(), "", "Soundscape", "Script", "Kind", "Rules"), 0, 1));
        left.Children.Add(At(Kit.Card(list, 0), 0, 2));
        return left;
    }

    private Control Details()
    {
        var right = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 8 };
        right.Children.Add(At(Listen(), 0, 0));
        right.Children.Add(At(Tabs(), 0, 1));
        return right;
    }

    private Control Listen()
    {
        var listen = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        listen.Children.Add(Spaced(Kit.Button("Play soundscape", () => Run(PlaySoundscapeAsync))));
        listen.Children.Add(Spaced(Kit.Button("Play sound", () => Run(PlayRuleAsync))));
        listen.Children.Add(Spaced(Kit.Button("Stop", StopPlayback)));
        playing.Margin = new Thickness(4, 8, 0, 0);
        listen.Children.Add(playing);
        return listen;
    }

    private Control Tabs()
    {
        var tabs = new TabControl();
        tabs.Items.Add(new TabItem { Header = "Sounds", Content = RulesPanel() });
        tabs.Items.Add(new TabItem { Header = "Ported script", Content = scriptBox });
        tabs.Items.Add(new TabItem { Header = "Notes", Content = notesBox });
        tabs.Items.Add(new TabItem { Header = "Options", Content = OptionsPanel() });
        return tabs;
    }

    private Control RulesPanel()
    {
        var panel = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 8 };
        panel.Children.Add(At(HeaderRow(RuleColumns(), "Plays", "Sound", "Volume", "Every", "Where"), 0, 0));
        panel.Children.Add(At(Kit.Card(rulesList, 0), 0, 1));
        return panel;
    }

    private Control OptionsPanel()
    {
        var panel = new StackPanel { Spacing = 14, Margin = new Thickness(8) };
        panel.Children.Add(Option("Script name", scriptNameBox, "Written as scripts/<name>.txt. Name it soundscapes_<map name> and that map loads it by itself."));
        panel.Children.Add(Option("Lua file name", luaNameBox, "Written as lua/autorun/<name>.lua. It registers every sound event the soundscapes use."));
        panel.Children.Add(Option("Soundscape name prefix", namePrefixBox, "Optional. Soundscape names are shared by the whole game, so a ported one replaces a stock one of the same name."));
        panel.Children.Add(Option("Sound event name prefix", eventPrefixBox, "Optional. Put before every sound event name in the Lua definitions."));
        panel.Children.Add(Option("Extra sound events", eventsBox, "Optional. Sound events to port although no ticked soundscape uses them, one per line. * matches any run of characters."));
        panel.Children.Add(foldCheck);
        panel.Children.Add(monoCheck);
        panel.Children.Add(Option("Play loops once, for milliseconds", oneShotBox, "Cuts every looping sound to this length and fades it out, for events that entities play. 750 fits a door's quarter turn at speed 120. 0 keeps the loops, which soundscapes need."));
        panel.Children.Add(soundsCheck);
        panel.Children.Add(manifestCheck);
        panel.Children.Add(Option("Garry's Mod game folder", gmodBox, "The garrysmod folder. Only needed to merge the manifest, for scripts that are not named after a map."));
        return new ScrollViewer { Content = panel };
    }

    private static StackPanel Option(string label, Control input, string help)
    {
        var field = Kit.Field(label, input, help);
        field.MaxWidth = 420 * Kit.Scale;
        return field;
    }

    private Control OutputRow()
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,62*,Auto,Auto,38*"), ColumnSpacing = 12 };
        row.Children.Add(At(FieldLabel("Output folder"), 0));
        row.Children.Add(At(outputBox, 1));
        row.Children.Add(At(Kit.Button("Browse...", BrowseOutputAsync), 2));
        row.Children.Add(At(FieldLabel("Sound folder"), 3));
        row.Children.Add(At(prefixBox, 4));
        return row;
    }

    private Control Footer()
    {
        var footer = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        footer.Children.Add(Spaced(portButton));
        footer.Children.Add(Spaced(Kit.Button("View jobs", () => desktop.OpenTool("jobs"))));
        status.Margin = new Thickness(6, 8, 0, 0);
        footer.Children.Add(status);
        return footer;
    }

    private void Restore()
    {
        restoring = true;
        var draft = addon.Settings.Get<Dictionary<string, string>>("draft", []);
        string Saved(string key, string fallback) => draft.GetValueOrDefault(key, fallback);
        outputBox.Text = Saved("output", "");
        prefixBox.Text = Saved("sound_prefix", "ports");
        namePrefixBox.Text = Saved("name_prefix", "");
        eventPrefixBox.Text = Saved("event_prefix", "");
        scriptNameBox.Text = Saved("script_name", "soundscapes_ports");
        luaNameBox.Text = Saved("lua_name", "ports_sound_events");
        eventsBox.Text = Saved("events", "");
        gmodBox.Text = Saved("gmod", "");
        foldCheck.IsChecked = Saved("fold_surround", "True") != "False";
        monoCheck.IsChecked = Saved("mono", "False") == "True";
        oneShotBox.Text = Saved("one_shot", "0");
        soundsCheck.IsChecked = Saved("port_sounds", "True") != "False";
        manifestCheck.IsChecked = Saved("manifest", "none") == "merge";
        restoring = false;
        sourceBox.Text = Saved("source", "");
        UpdatePortButton();
    }

    private static string Typed(TextBox box) => (box.Text ?? "").Trim();

    private static bool IsOn(CheckBox box) => box.IsChecked == true;

    private Dictionary<string, string> Arguments(string soundscapes) => new(StringComparer.Ordinal)
    {
        ["source"] = Typed(sourceBox),
        ["soundscapes"] = soundscapes,
        ["events"] = Typed(eventsBox),
        ["output"] = Typed(outputBox),
        ["sound_prefix"] = Typed(prefixBox),
        ["name_prefix"] = Typed(namePrefixBox),
        ["event_prefix"] = Typed(eventPrefixBox),
        ["script_name"] = Typed(scriptNameBox),
        ["lua_name"] = Typed(luaNameBox),
        ["fold_surround"] = IsOn(foldCheck).ToString(),
        ["mono"] = IsOn(monoCheck).ToString(),
        ["one_shot"] = Typed(oneShotBox) is { Length: > 0 } length ? length : "0",
        ["port_sounds"] = IsOn(soundsCheck).ToString(),
        ["manifest"] = IsOn(manifestCheck) ? "merge" : "none",
        ["gmod"] = Typed(gmodBox),
        ["ffmpeg"] = "",
        ["vrf"] = ""
    };

    private PortOptions Options() => new(Typed(prefixBox), Typed(namePrefixBox), Typed(eventPrefixBox), IsOn(foldCheck));

    private SoundscapeEntry? Selected => (list.SelectedItem as SoundscapeRow)?.Entry;

    private async Task LoadSourceAsync()
    {
        var version = ++loadVersion;
        var text = Typed(sourceBox);
        StopPlayback();
        source = null;
        library = null;
        table = null;
        picked.Clear();
        RefreshList();
        if (text.Length == 0)
        {
            status.Text = "Paste a source to list its soundscapes.";
            return;
        }
        status.Text = "Reading soundscapes...";
        try
        {
            var token = lifetime.Token;
            var (opened, read) = await Task.Run(() =>
            {
                var game = GameSource.Open(text);
                return (game, game.ReadLibrary());
            }, token);
            if (version != loadVersion || disposed) return;
            source = opened;
            library = read;
            RefreshList();
            status.Text = $"{read.Entries.Count} soundscapes. Reading sound events...";
            await addon.Settings.SetAsync("draft", Arguments(""), token);
            var events = await Task.Run(() => opened.LoadEventsAsync(
                () => ExternalTools.Locate(null, addon.Host.Settings, "tools.vrf", "Source2Viewer-CLI.exe", "decompile sound events"),
                addon.Host.Processes, SoundscapePortTool.CacheDirectory(addon.Host), _ => { }, token), token);
            if (version != loadVersion || disposed) return;
            table = events;
            status.Text = $"{read.Entries.Count} soundscapes and {events.Count} sound events. Tick the ones to port; select one to preview it.";
            if (read.Problems.Count > 0) status.Text += $" {read.Problems.Count} scripts could not be read.";
            await RefreshPreviewAsync();
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception)
        {
            if (version == loadVersion && !disposed) status.Text = exception.Message;
        }
    }

    private void RefreshList()
    {
        var filter = Typed(searchBox);
        shown.Clear();
        if (library is not null)
            shown.AddRange(library.Entries.Where(entry => filter.Length == 0 || entry.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) || entry.File.Contains(filter, StringComparison.OrdinalIgnoreCase)));
        filling = true;
        rows.Clear();
        foreach (var entry in shown)
            rows.Add(new(entry, picked, UpdatePortButton));
        filling = false;
        UpdatePortButton();
        Run(RefreshPreviewAsync);
    }

    private void Toggle(IEnumerable<SoundscapeRow> targets)
    {
        foreach (var row in targets.ToList())
            row.Picked = !row.Picked;
    }

    private void ListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space) return;
        Toggle(list.SelectedItems?.OfType<SoundscapeRow>() ?? []);
        e.Handled = true;
    }

    private void TickShown(bool tick)
    {
        if (!tick) picked.Clear();
        else picked.UnionWith(shown.Select(entry => entry.Name));
        foreach (var row in rows)
            row.Refresh();
        UpdatePortButton();
    }

    private void UpdatePortButton()
    {
        portButton.Content = picked.Count == 1 ? "Port 1 soundscape" : $"Port {picked.Count} soundscapes";
        portButton.IsEnabled = picked.Count > 0 || Typed(eventsBox).Length > 0;
    }

    private async Task OptionChangedAsync()
    {
        if (!restoring) await RefreshPreviewAsync();
    }

    private async Task SelectionChangedAsync()
    {
        if (filling || ReferenceEquals(Selected, previewed) && preview is not null) return;
        await RefreshPreviewAsync();
    }

    private async Task RefreshPreviewAsync()
    {
        var version = ++previewVersion;
        StopPlayback();
        previewed = Selected;
        preview = null;
        rules = [];
        ruleLines.Clear();
        if (library is not { } read || source is not { } game || Selected is not { } entry)
        {
            scriptBox.Text = "";
            notesBox.Text = "";
            return;
        }
        if (table is not { } events)
        {
            scriptBox.Text = "Sound events are still being read.";
            return;
        }
        var options = Options();
        try
        {
            var (result, flat) = await Task.Run(() =>
            {
                var ported = new SoundscapePorter(read, events, options, game.HasSound).Port([entry.Name], []);
                return (ported, PreviewRule.Flatten(ported.Script, options.NamePrefix + entry.Name));
            }, lifetime.Token);
            if (version != previewVersion || disposed) return;
            preview = result;
            rules = flat;
            scriptBox.Text = result.ScriptText;
            notesBox.Text = result.Warnings.Count == 0 ? "Nothing was left out or changed." : string.Join(Environment.NewLine, result.Warnings);
            foreach (var rule in flat)
            {
                var sound = Path.GetFileName(rule.Waves[0]) + (rule.Waves.Count == 1 ? "" : $"  (+{rule.Waves.Count - 1} more)");
                ruleLines.Add(new(
                    rule.Loop ? "Loop" : "Random",
                    sound,
                    Range(rule.VolumeLow, rule.VolumeHigh),
                    rule.Loop ? "" : Range(rule.TimeLow, rule.TimeHigh) + " s",
                    rule.Placement,
                    string.Join(Environment.NewLine, rule.Waves)));
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception)
        {
            if (version == previewVersion && !disposed) notesBox.Text = exception.Message;
        }
    }

    private static string Range(double low, double high)
    {
        var from = low.ToString("0.##", CultureInfo.InvariantCulture);
        var to = high.ToString("0.##", CultureInfo.InvariantCulture);
        return from == to ? from : $"{from} - {to}";
    }

    /// <summary>Writes the playable files behind a set of waves, off the UI thread.</summary>
    /// <returns>The file for each wave the source holds. Stock Half-Life 2 sounds are not in the source and are left out.</returns>
    private async Task<Dictionary<string, string>> PreviewFilesAsync(IEnumerable<string> waves)
    {
        if (preview is not { } result || source is not { } game) return [];
        var folder = Path.Combine(SoundscapePortTool.CacheDirectory(addon.Host), "preview");
        var wanted = waves.Distinct(StringComparer.OrdinalIgnoreCase).Where(result.Waves.ContainsKey).ToList();
        var token = lifetime.Token;
        return await Task.Run(() =>
        {
            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var wave in wanted)
            {
                token.ThrowIfCancellationRequested();
                if (AudioPorter.WritePreview(game, result.Waves[wave], folder) is { } file) files[wave] = file;
            }
            return files;
        }, token);
    }

    private async Task PlayRuleAsync()
    {
        var index = rulesList.SelectedIndex;
        if (index < 0 || index >= rules.Count) return;
        var rule = rules[index];
        var wave = rule.Waves[random.Next(rule.Waves.Count)];
        StopPlayback();
        var version = playVersion;
        try
        {
            var files = await PreviewFilesAsync([wave]);
            if (version != playVersion || disposed) return;
            playing.Text = files.TryGetValue(wave, out var file) && player.Play(file, rule.VolumeHigh, false) ? $"Playing {wave}" : "This sound is not in the source, so it cannot be played here.";
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (IOException exception)
        {
            playing.Text = exception.Message;
        }
    }

    private async Task PlaySoundscapeAsync()
    {
        if (rules.Count == 0) return;
        StopPlayback();
        var version = playVersion;
        var current = rules;
        playing.Text = "Reading sounds...";
        try
        {
            var files = await PreviewFilesAsync(current.SelectMany(rule => rule.Waves));
            if (version != playVersion || disposed) return;
            var started = 0;
            foreach (var rule in current)
            {
                var available = rule.Waves.Where(files.ContainsKey).ToList();
                if (available.Count == 0) continue;
                started++;
                if (rule.Loop)
                {
                    player.Play(files[available[0]], rule.VolumeHigh, true);
                    continue;
                }
                var schedule = new DispatcherTimer { Interval = Delay(rule) };
                schedule.Tick += (_, _) =>
                {
                    schedule.Interval = Delay(rule);
                    player.Play(files[available[random.Next(available.Count)]], rule.VolumeLow + random.NextDouble() * (rule.VolumeHigh - rule.VolumeLow), false);
                };
                schedules.Add(schedule);
                schedule.Start();
            }
            playing.Text = started == 0 ? "None of these sounds are in the source." : $"Playing {started} of {current.Count} rules";
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (IOException exception)
        {
            playing.Text = exception.Message;
        }
    }

    private TimeSpan Delay(PreviewRule rule) => TimeSpan.FromMilliseconds(Math.Clamp((rule.TimeLow + random.NextDouble() * (rule.TimeHigh - rule.TimeLow)) * 1000, 100, 600_000));

    private void StopPlayback()
    {
        playVersion++;
        foreach (var schedule in schedules)
            schedule.Stop();
        schedules.Clear();
        player.StopAll();
        playing.Text = "";
    }

    private async Task BrowseSourceAsync()
    {
        var file = await KitDialogs.OpenFileAsync(this, "Soundscape source", null,
            new FileFilter("Game pack (*_dir.vpk)", "*_dir.vpk"), new FileFilter("Soundscape script (*.txt)", "*.txt"));
        if (file is not null)
            sourceBox.Text = file.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase) ? $"vpk:{file.Replace('\\', '/')}:scripts/" : file;
    }

    private async Task BrowseOutputAsync()
    {
        var folder = await KitDialogs.OpenFolderAsync(this, "Output folder");
        if (folder is not null)
            outputBox.Text = folder;
    }

    private async Task PortAsync()
    {
        try
        {
            if (Typed(outputBox).Length == 0) throw new InvalidDataException("Choose an output folder.");
            var names = library is not null && picked.Count == library.Entries.Count && picked.Count > 0 ? "*" : string.Join("\n", library?.Entries.Select(entry => entry.Name).Where(picked.Contains) ?? []);
            var arguments = Arguments(names);
            await addon.Settings.SetAsync("draft", Arguments(""));
            await addon.Host.Jobs.SubmitAsync(PortToolId, arguments);
            desktop.OpenTool("jobs");
        }
        catch (Exception exception)
        {
            await KitDialogs.ShowErrorAsync(this, exception);
        }
    }

    /// <summary>Stops playback and cancels pending work when the window closes.</summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        lifetime.Cancel();
        debounce.Stop();
        foreach (var schedule in schedules)
            schedule.Stop();
        schedules.Clear();
        player.Dispose();
        lifetime.Dispose();
    }
}
