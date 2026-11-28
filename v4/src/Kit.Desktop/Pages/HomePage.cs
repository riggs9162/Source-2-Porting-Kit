using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PortingKit.Core;

namespace PortingKit.Desktop;

/// <summary>Starts work: every tool as a tile, what still needs setting up, and the latest results.</summary>
internal sealed class HomePage : UserControl, IShownPage
{
    private static readonly string[] CategoryOrder = ["Models", "Maps", "Materials", "Sounds"];
    private readonly KitHost host;
    private readonly Action<string> open;
    private readonly Action<Guid> showJob;
    private readonly TextBlock title = Kit.Text("", KitKeys.SizeHero, weight: FontWeight.SemiBold);
    private readonly StackPanel setup = new() { Spacing = 10 };
    private readonly StackPanel recent = new() { Spacing = 0 };
    private readonly StackPanel project = new() { Spacing = 10 };

    public HomePage(KitHost host, Action<string> open, Action<Guid> showJob)
    {
        this.host = host;
        this.open = open;
        this.showJob = showJob;
        var stack = new StackPanel { Spacing = 24, Margin = new Thickness(36, 32, 36, 36), MaxWidth = 1180, HorizontalAlignment = HorizontalAlignment.Left };
        var header = new StackPanel { Spacing = 6 };
        header.Children.Add(title);
        header.Children.Add(Kit.Muted("Port Source 2 models, materials and soundscapes to Source 1 and Garry's Mod. Pick a tool to start; jobs run in the background and their results stay under Jobs."));
        stack.Children.Add(header);
        stack.Children.Add(Tiles());
        var lower = new Grid { ColumnDefinitions = new ColumnDefinitions("3*,2*"), ColumnSpacing = 18 };
        var jobsHeader = new DockPanel();
        var all = Kit.Button("All jobs", () => open("jobs"));
        all.Classes.Add("link");
        DockPanel.SetDock(all, Dock.Right);
        jobsHeader.Children.Add(all);
        jobsHeader.Children.Add(Kit.Caption("Recent jobs").With(caption => caption.VerticalAlignment = VerticalAlignment.Center));
        var jobsPanel = new StackPanel { Spacing = 12 };
        jobsPanel.Children.Add(jobsHeader);
        jobsPanel.Children.Add(recent);
        lower.Children.Add(Kit.Card(jobsPanel));
        var side = new StackPanel { Spacing = 18 };
        side.Children.Add(Kit.Section("Setup", setup));
        side.Children.Add(Kit.Section("Project", project));
        Grid.SetColumn(side, 1);
        lower.Children.Add(side);
        stack.Children.Add(lower);
        Content = new ScrollViewer { Content = stack };
        Kit.AppearanceChanged += (_, _) => title.Text = Kit.Appearance.WorkspaceName;
    }

    public void Shown()
    {
        title.Text = Kit.Appearance.WorkspaceName;
        RefreshSetup();
        RefreshRecent();
        RefreshProject();
    }

    private Control Tiles()
    {
        var items = host.Contributions.GetAll<ITool>().Where(tool => tool.Value.Definition.ShowInDesktop)
            .Select(tool => (tool.Id, tool.Value.Definition.Name, tool.Value.Definition.Category, Description: FirstSentence(tool.Value.Definition.Description)))
            .Concat(host.Contributions.GetAll<IDesktopPage>().Select(page => (page.Id, page.Value.Name, page.Value.Category, Description: FirstSentence(page.Value.Description))))
            .OrderBy(item => Array.IndexOf(CategoryOrder, item.Category) is var index && index < 0 ? int.MaxValue : index).ThenBy(item => item.Name);
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 12, LineSpacing = 12 };
        foreach (var item in items)
        {
            var body = new StackPanel { Spacing = 6 };
            body.Children.Add(Kit.Caption(item.Category));
            body.Children.Add(Kit.Subheading(item.Name));
            body.Children.Add(Kit.Muted(item.Description, KitKeys.SizeSmall));
            var tile = new Button { Content = body, Width = 272, Height = 150 };
            tile.Classes.Add("tile");
            var id = item.Id;
            tile.Click += (_, _) => open(id);
            wrap.Children.Add(tile);
        }
        return wrap;
    }

    private static string FirstSentence(string text)
    {
        var end = text.IndexOf(". ", StringComparison.Ordinal);
        return end < 0 ? text : text[..(end + 1)];
    }

    private void RefreshSetup()
    {
        setup.Children.Clear();
        void Item(bool done, string text, string? action = null, Action? run = null)
        {
            var mark = Kit.Text(done ? "✓" : "!", weight: FontWeight.Bold, brush: done ? KitKeys.Success : KitKeys.Accent);
            mark.Width = 18;
            var row = new DockPanel();
            DockPanel.SetDock(mark, Dock.Left);
            row.Children.Add(mark);
            if (action is not null && run is not null)
            {
                var button = Kit.Button(action, run);
                button.Classes.Add("link");
                DockPanel.SetDock(button, Dock.Right);
                row.Children.Add(button);
            }
            row.Children.Add(Kit.Text(text, brush: done ? KitKeys.Muted : KitKeys.Text));
            setup.Children.Add(row);
        }
        foreach (var (key, name) in new[] { ("tools.vrf", "Source2Viewer-CLI"), ("tools.studiomdl", "studiomdl"), ("tools.ffmpeg", "ffmpeg") })
        {
            var path = host.Settings.Get(key, "");
            var found = path.Length > 0 && File.Exists(path);
            Item(found, found ? $"{name} is set" : $"{name} is not set", found ? null : "Settings", () => open("settings"));
        }
        var addons = host.Addons.Snapshot();
        var failed = addons.Count(addon => addon.State == AddonState.Failed);
        Item(failed == 0, failed == 0 ? $"{addons.Count(addon => addon.State == AddonState.Loaded)} add-ons loaded" : $"{failed} add-on{(failed == 1 ? "" : "s")} failed to load",
            failed == 0 ? null : "Add-ons", () => open("addons"));
    }

    private void RefreshRecent()
    {
        recent.Children.Clear();
        var tools = host.Contributions.GetAll<ITool>().ToDictionary(tool => tool.Id, tool => tool.Value.Definition);
        var jobs = host.Jobs.Snapshot().Take(7).ToArray();
        if (jobs.Length == 0)
        {
            recent.Children.Add(Kit.Muted("Nothing has run yet. Finished jobs and their files will be listed here."));
            return;
        }
        foreach (var job in jobs)
        {
            var status = new TextBlock { Text = job.Status.ToString(), FontWeight = FontWeight.Bold, Foreground = new SolidColorBrush(JobText.Tone(job.Status)) }
                .Bind(TextBlock.FontSizeProperty, KitKeys.SizeSmall);
            status.Width = 86;
            status.VerticalAlignment = VerticalAlignment.Center;
            var when = Kit.Mono(JobText.When(job.Created));
            when.VerticalAlignment = VerticalAlignment.Center;
            var name = Kit.Text(job.Name, weight: FontWeight.SemiBold);
            name.TextWrapping = TextWrapping.NoWrap;
            var subject = Kit.Muted(JobText.Subject(job, tools) ?? "", KitKeys.SizeSmall);
            subject.TextWrapping = TextWrapping.NoWrap;
            subject.TextTrimming = TextTrimming.CharacterEllipsis;
            var text = Kit.Row(name, subject);
            text.VerticalAlignment = VerticalAlignment.Center;
            var row = new DockPanel { Margin = new Thickness(0, 2) };
            DockPanel.SetDock(status, Dock.Left);
            DockPanel.SetDock(when, Dock.Right);
            row.Children.Add(status);
            row.Children.Add(when);
            row.Children.Add(text);
            var button = new Button { Content = row, Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(6, 6) };
            var id = job.Id;
            button.Click += (_, _) => showJob(id);
            recent.Children.Add(button);
        }
    }

    private void RefreshProject()
    {
        project.Children.Clear();
        var workspace = host.Workspaces.Current;
        project.Children.Add(Kit.Text(workspace?.Name ?? "No project open", weight: FontWeight.SemiBold));
        project.Children.Add(workspace is null
            ? Kit.Muted("A project folder keeps your sources and outputs together. Tools still work without one.", KitKeys.SizeSmall)
            : Kit.Mono(workspace.RootDirectory));
        project.Children.Add(Kit.Row(
            Kit.Button("New project", () => PickAsync(true)),
            Kit.Button("Open project", () => PickAsync(false))));
        foreach (var path in host.Workspaces.Recent.Take(3).Where(path => path != workspace?.RootDirectory))
        {
            var link = Kit.Button(Path.GetFileName(path.TrimEnd('\\', '/')), async () =>
            {
                await host.Workspaces.OpenAsync(path);
                RefreshProject();
            });
            link.Classes.Add("link");
            ToolTip.SetTip(link, path);
            project.Children.Add(link);
        }
    }

    private async Task PickAsync(bool create)
    {
        if (await KitDialogs.OpenFolderAsync(this, create ? "Choose a folder for the new project" : "Choose an existing project") is not { } folder)
            return;
        if (create)
            await host.Workspaces.CreateAsync(folder);
        else
            await host.Workspaces.OpenAsync(folder);
        RefreshProject();
    }
}
