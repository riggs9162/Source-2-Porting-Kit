using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using PortingKit.Core;
using PortingKit.Core.Automation;

namespace PortingKit.Desktop;

/// <summary>A page that wants to refresh what it shows each time it is opened.</summary>
internal interface IShownPage
{
    void Shown();
}

/// <summary>The workbench: a navigation rail, the open page, and an activity bar that follows running jobs.</summary>
internal sealed class MainWindow : Window
{
    private static readonly string[] CategoryOrder = ["Maps", "Materials", "Models", "Sounds"];

    private readonly KitHost host;
    private readonly Dictionary<string, NavEntry> entries = [];
    private readonly Dictionary<string, Control> pages = [];
    private readonly ContentControl content = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly StackPanel navigation = new() { Spacing = 1 };
    private readonly ActivityBar activity;
    private readonly TextBlock jobsBadge = Kit.Mono("", KitKeys.SizeSmall, KitKeys.Accent);
    private readonly TextBlock footer = Kit.Mono("V4");
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly IDisposable agentSettings;
    private string? current;
    private bool readyToClose;
    private bool closing;
    private int ticks;

    public MainWindow(KitHost host)
    {
        this.host = host;
        Title = AppIdentity.Name + "  |  " + AppIdentity.Purpose;
        Icon = AppIdentity.CreateIcon();
        MinWidth = 1000;
        MinHeight = 680;
        Width = 1400;
        Height = 900;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        agentSettings = host.Events.Subscribe<AgentSettingsChanged>((change, _) =>
        {
            if (change.AddonId is null && change.Key == "appearance")
                Dispatcher.UIThread.Post(() => Kit.Configure(host.Settings.Get("appearance", new AppearanceOptions())));
            return ValueTask.CompletedTask;
        });
        Kit.AppearanceChanged += AppearanceChanged;
        activity = new ActivityBar(host, ShowJob);
        Register();
        BuildNavigation();
        var shell = new Grid { ColumnDefinitions = new ColumnDefinitions("236,*") };
        shell.Children.Add(Rail());
        var workspace = new DockPanel();
        DockPanel.SetDock(activity, Dock.Bottom);
        workspace.Children.Add(activity);
        workspace.Children.Add(content);
        Grid.SetColumn(workspace, 1);
        shell.Children.Add(workspace);
        Content = shell;
        timer.Tick += (_, _) => Tick();
        timer.Start();
        Closing += OnClosing;
        Opened += (_, _) =>
        {
            NativeChrome.Apply(this);
            Open("home");
        };
        Tick();
    }

    private sealed record NavEntry(string Id, string Name, string Group, Func<Control> Create)
    {
        public Button? Button { get; set; }
    }

    private void Register()
    {
        var context = new DesktopContext(host, Open);
        Add("home", "Home", "", () => new HomePage(host, Open, ShowJob));
        foreach (var page in host.Contributions.GetAll<IDesktopPage>())
            Add(page.Id, page.Value.Name, page.Value.Category, () => page.Value.Create(context));
        foreach (var tool in host.Contributions.GetAll<ITool>().Where(tool => tool.Value.Definition.ShowInDesktop))
            Add(tool.Id, tool.Value.Definition.Name, tool.Value.Definition.Category, () => new ToolPage(host, tool, ShowJob));
        Add("jobs", "Jobs", "Application", () => new JobsPage(host, OpenWith));
        Add("addons", "Add-ons", "Application", () => new AddonsPage(host));
        Add("settings", "Settings", "Application", () => new SettingsPage(host));
        void Add(string id, string name, string group, Func<Control> create) => entries[id] = new(id, name, group, create);
    }

    private void BuildNavigation()
    {
        var groups = entries.Values.Where(entry => entry.Group is not ("" or "Application")).Select(entry => entry.Group).Distinct()
            .OrderBy(group => Array.IndexOf(CategoryOrder, group) is var index && index < 0 ? int.MaxValue : index).ThenBy(group => group);
        AddButton(entries["home"]);
        foreach (var group in groups)
        {
            navigation.Children.Add(GroupLabel(group));
            foreach (var entry in entries.Values.Where(entry => entry.Group == group).OrderBy(entry => entry.Name))
                AddButton(entry);
        }
        navigation.Children.Add(GroupLabel("Application"));
        foreach (var id in new[] { "jobs", "addons", "settings" })
            AddButton(entries[id]);
    }

    private static TextBlock GroupLabel(string text)
    {
        var label = Kit.Caption(text);
        label.Margin = new Thickness(20, 20, 0, 6);
        return label;
    }

    private void AddButton(NavEntry entry)
    {
        var label = new TextBlock { Text = entry.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        Control body = label;
        if (entry.Id == "jobs")
        {
            var row = new DockPanel();
            DockPanel.SetDock(jobsBadge, Dock.Right);
            jobsBadge.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(jobsBadge);
            row.Children.Add(label);
            body = row;
        }
        var button = new Button { Content = body };
        button.Classes.Add("nav");
        ToolTip.SetTip(button, entry.Group.Length == 0 ? null : entry.Group + " / " + entry.Name);
        button.Click += (_, _) => Open(entry.Id);
        entry.Button = button;
        navigation.Children.Add(button);
    }

    private Control Rail()
    {
        var mark = new BrandMark { Width = 40, Height = 40, VerticalAlignment = VerticalAlignment.Center };
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = -2 };
        words.Children.Add(Kit.Text("SOURCE", KitKeys.SizeSmall, KitKeys.Muted, FontWeight.Bold));
        words.Children.Add(Kit.Text("BACKPORT", KitKeys.SizeLarge, weight: FontWeight.Bold));
        var brand = new StackPanel { Spacing = 10, Margin = new Thickness(20, 24, 20, 14) };
        brand.Children.Add(Kit.Row(mark, words));
        brand.Children.Add(Kit.Mono(AppIdentity.Purpose, KitKeys.SizeSmall, KitKeys.Accent));
        var rail = new DockPanel();
        DockPanel.SetDock(brand, Dock.Top);
        rail.Children.Add(brand);
        footer.Margin = new Thickness(20, 10, 20, 14);
        DockPanel.SetDock(footer, Dock.Bottom);
        rail.Children.Add(footer);
        rail.Children.Add(new ScrollViewer { Content = navigation, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        return new Border { Child = rail, BorderThickness = new Thickness(0, 0, 1, 0) }
            .Bind(Border.BackgroundProperty, KitKeys.Sidebar).Bind(Border.BorderBrushProperty, KitKeys.Border);
    }

    /// <summary>Opens a page by id, creating it the first time.</summary>
    public void Open(string id)
    {
        if (!entries.TryGetValue(id, out var entry))
        {
            _ = KitDialogs.ShowAsync(this, AppIdentity.Name, "This page is not available. Check its add-on under Add-ons.");
            return;
        }
        if (!pages.TryGetValue(id, out var page))
        {
            try
            {
                page = entry.Create();
            }
            catch (Exception exception)
            {
                host.Log.Write(LogLevel.Error, "desktop", exception.ToString());
                page = new Border { Padding = new Thickness(32), Child = Kit.Text(entry.Name + " could not open: " + exception.Message, brush: KitKeys.Error) };
            }
            pages[id] = page;
        }
        if (current is not null && entries.TryGetValue(current, out var previous))
            previous.Button?.Classes.Remove("selected");
        entry.Button?.Classes.Add("selected");
        current = id;
        content.Content = page;
        if (page is IShownPage shown)
            shown.Shown();
    }

    private void ShowJob(Guid id)
    {
        Open("jobs");
        if (pages.GetValueOrDefault("jobs") is JobsPage jobs)
            jobs.Select(id);
    }

    /// <summary>Opens a tool with the arguments of an earlier job, ready to edit and run again.</summary>
    private void OpenWith(string toolId, IReadOnlyDictionary<string, string> arguments)
    {
        Open(toolId);
        if (pages.GetValueOrDefault(toolId) is ToolPage tool)
            tool.Fill(arguments);
    }

    private void Tick()
    {
        var jobs = host.Jobs.Snapshot();
        var active = jobs.Count(job => JobQueue.IsActive(job.Status));
        jobsBadge.Text = active == 0 ? "" : active.ToString(System.Globalization.CultureInfo.InvariantCulture);
        activity.Refresh(jobs);
        if (ticks++ % 4 != 0)
            return;
        var text = "V4";
        if (Kit.Appearance.ShowMemory)
        {
            using var process = Process.GetCurrentProcess();
            text += $"  /  {process.WorkingSet64 / 1048576.0:N0} MB";
        }
        if (host.Workspaces.Current is { } workspace)
            text += "  /  " + workspace.Name;
        footer.Text = text;
    }

    private void AppearanceChanged(object? sender, EventArgs e)
    {
        Icon = AppIdentity.CreateIcon();
        NativeChrome.Apply(this);
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (readyToClose)
            return;
        e.Cancel = true;
        if (closing)
            return;
        closing = true;
        try
        {
            var active = host.Jobs.Snapshot().Count(job => JobQueue.IsActive(job.Status));
            if (active > 0 && !await KitDialogs.ConfirmAsync(this, "Close Source Backport",
                    $"{active} {(active == 1 ? "job is" : "jobs are")} still running. Closing stops {(active == 1 ? "it" : "them")}; a model port resumes from its last finished stage when run again.",
                    "Close anyway", "Keep working"))
            {
                closing = false;
                return;
            }
            IsEnabled = false;
            timer.Stop();
            await host.Queue.DisposeAsync();
            foreach (var page in pages.Values.OfType<IDisposable>())
                page.Dispose();
            agentSettings.Dispose();
            Kit.AppearanceChanged -= AppearanceChanged;
            readyToClose = true;
            Close();
        }
        catch (Exception exception)
        {
            closing = false;
            IsEnabled = true;
            timer.Start();
            await KitDialogs.ShowErrorAsync(this, exception);
        }
    }
}

/// <summary>A strip under every page that shows the running job, or the last finished one.</summary>
internal sealed class ActivityBar : Border
{
    private readonly IReadOnlyDictionary<string, ToolDefinition> tools;
    private readonly StatusBadge badge = new();
    private readonly TextBlock title = Kit.Text("", weight: FontWeight.SemiBold);
    private readonly TextBlock detail = Kit.Muted("");
    private readonly TextBlock queue = Kit.Mono("");
    private readonly ProgressLine progress = new() { VerticalAlignment = VerticalAlignment.Bottom };
    private readonly Button open;
    private Guid? shown;

    public ActivityBar(KitHost host, Action<Guid> showJob)
    {
        tools = host.Contributions.GetAll<ITool>().ToDictionary(tool => tool.Id, tool => tool.Value.Definition);
        BorderThickness = new Thickness(0, 1, 0, 0);
        this.Bind(BackgroundProperty, KitKeys.Surface).Bind(BorderBrushProperty, KitKeys.Border);
        title.TextWrapping = TextWrapping.NoWrap;
        detail.TextWrapping = TextWrapping.NoWrap;
        detail.TextTrimming = TextTrimming.CharacterEllipsis;
        open = Kit.Button("Show job", () => { if (shown is { } id) showJob(id); });
        open.Classes.Add("link");
        var row = new DockPanel { Margin = new Thickness(20, 0, 12, 0), Height = 40 };
        foreach (var right in new Control[] { open, queue })
        {
            right.VerticalAlignment = VerticalAlignment.Center;
            right.Margin = new Thickness(12, 0, 0, 0);
            DockPanel.SetDock(right, Dock.Right);
            row.Children.Add(right);
        }
        var left = Kit.Row(badge, title, detail);
        left.Spacing = 12;
        left.VerticalAlignment = VerticalAlignment.Center;
        title.VerticalAlignment = detail.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(left);
        var stack = new Grid();
        stack.Children.Add(row);
        stack.Children.Add(progress);
        Child = stack;
        PointerPressed += (_, _) => { if (shown is { } id) showJob(id); };
    }

    public void Refresh(IReadOnlyList<JobSnapshot> jobs)
    {
        var running = jobs.Where(job => JobQueue.IsActive(job.Status)).OrderBy(job => job.Status == JobStatus.Queued).ThenBy(job => job.Created).ToArray();
        var job = running.FirstOrDefault() ?? jobs.Where(job => job.Finished is not null).MaxBy(job => job.Finished);
        IsVisible = job is not null;
        if (job is null)
        {
            shown = null;
            return;
        }
        shown = job.Id;
        var active = JobQueue.IsActive(job.Status);
        badge.Show(job.Status);
        var subject = JobText.Subject(job, tools);
        title.Text = job.Name + (subject is null ? "" : "  ·  " + subject);
        var message = job.Error ?? job.Result?.Summary ?? job.Progress.Message;
        if (active && job.Progress.Fraction is { } fraction)
            message = $"{fraction:P0}  {message}";
        detail.Text = active ? message.ReplaceLineEndings(" ") : $"{JobText.When(job.Finished ?? job.Created)}  ·  {message.ReplaceLineEndings(" ")}";
        var waiting = running.Count(item => item.Status == JobStatus.Queued);
        queue.Text = running.Length > 1 ? $"{running.Length - waiting} running, {waiting} queued" : "";
        progress.IsVisible = active;
        progress.Fraction = job.Progress.Fraction;
    }
}
