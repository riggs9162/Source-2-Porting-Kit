using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using PortingKit.Core;

namespace PortingKit.Desktop;

/// <summary>Pairs a filterable job list with the progress, finished files and log of the selected job.</summary>
internal sealed class JobsPage : UserControl, IShownPage
{
    private static readonly (string Name, Func<JobStatus, bool> Match)[] Filters =
    [
        ("All", _ => true),
        ("Active", JobQueue.IsActive),
        ("Succeeded", status => status == JobStatus.Succeeded),
        ("Failed", status => status is JobStatus.Failed or JobStatus.Interrupted or JobStatus.Cancelled)
    ];

    private readonly KitHost host;
    private readonly Action<string, IReadOnlyDictionary<string, string>> rerun;
    private readonly IReadOnlyDictionary<string, ToolDefinition> tools;
    private readonly ObservableCollection<JobItem> rows = [];
    private readonly ObservableCollection<Artifact> outputs = [];
    private readonly ObservableCollection<LogLine> log = [];
    private readonly ListBox list = new();
    private readonly ListBox outputList = new() { MaxHeight = 190 };
    private readonly ListBox logList = new();
    private readonly List<ToggleButton> chips = [];
    private readonly TextBlock heading = Kit.Text("", KitKeys.SizeTitle, weight: FontWeight.SemiBold);
    private readonly StatusBadge badge = new();
    private readonly TextBlock subject = Kit.Mono("");
    private readonly ProgressLine progress = new() { Height = 5 };
    private readonly SelectableTextBlock message = new() { TextWrapping = TextWrapping.Wrap, MaxHeight = 140 };
    private readonly TextBlock created = Fact();
    private readonly TextBlock finished = Fact();
    private readonly TextBlock elapsed = Fact();
    private readonly TextBlock jobId = Fact();
    private readonly TextBlock outputsCaption = Kit.Caption("Outputs");
    private readonly Button open;
    private readonly Button again;
    private readonly Button copy;
    private readonly Button cancel;
    private readonly Control detail;
    private readonly TextBlock empty = Kit.Muted("");
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private int filter;
    private Guid? shownJob;
    private Guid? wanted;

    public JobsPage(KitHost host, Action<string, IReadOnlyDictionary<string, string>> rerun)
    {
        this.host = host;
        this.rerun = rerun;
        tools = host.Contributions.GetAll<ITool>().ToDictionary(tool => tool.Id, tool => tool.Value.Definition);
        message.Bind(TextBlock.FontSizeProperty, KitKeys.SizeBody);
        list.ItemsSource = rows;
        list.ItemTemplate = new FuncDataTemplate<JobItem>((_, _) => JobRow(), true);
        list.SelectionChanged += (_, _) => RefreshDetail();
        outputList.ItemsSource = outputs;
        outputList.ItemTemplate = new FuncDataTemplate<Artifact>((artifact, _) => OutputRow(artifact));
        outputList.DoubleTapped += (_, _) => RevealOutput();
        outputList.KeyDown += (_, e) => { if (e.Key == Key.Enter) RevealOutput(); };
        logList.ItemsSource = log;
        logList.ItemTemplate = new FuncDataTemplate<LogLine>((line, _) => LogRow(line));
        open = Kit.Primary("Open outputs", () => { if (Selected() is { } job) Reveal(JobText.OutputFolder(job, host.StateDirectory)); });
        again = Kit.Button("Edit and run again", () => { if (Selected() is { } job) rerun(job.ToolId, job.Arguments); });
        copy = Kit.Button("Copy log", () => KitDialogs.CopyTextAsync(this, string.Join(Environment.NewLine, log.Select(line => line.ToString()))));
        cancel = Kit.Button("Cancel job", () =>
        {
            if (Selected() is { } job)
                host.Jobs.Cancel(job.Id);
            Refresh();
        });
        detail = BuildDetail();

        var chipRow = Kit.Row();
        chipRow.Spacing = 4;
        for (var index = 0; index < Filters.Length; index++)
        {
            var chosen = index;
            var chip = new ToggleButton { Content = Filters[index].Name, IsChecked = index == 0 };
            chip.Classes.Add("chip");
            chip.Click += (_, _) =>
            {
                filter = chosen;
                Refresh();
            };
            chips.Add(chip);
            chipRow.Children.Add(chip);
        }
        var left = new DockPanel();
        var leftHeader = new StackPanel { Spacing = 14, Margin = new Thickness(0, 0, 0, 14) };
        leftHeader.Children.Add(Kit.Heading("Jobs"));
        leftHeader.Children.Add(chipRow);
        DockPanel.SetDock(leftHeader, Dock.Top);
        left.Children.Add(leftHeader);
        left.Children.Add(Kit.Card(list, 0));

        var right = new Grid();
        right.Children.Add(Kit.Card(detail, 24));
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        empty.VerticalAlignment = VerticalAlignment.Center;
        right.Children.Add(empty);
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("380,*"), ColumnSpacing = 16, Margin = new Thickness(28, 26, 28, 20) };
        body.Children.Add(left);
        Grid.SetColumn(right, 1);
        body.Children.Add(right);
        Content = body;
        timer.Tick += (_, _) => Refresh();
        AttachedToVisualTree += (_, _) => timer.Start();
        DetachedFromVisualTree += (_, _) => timer.Stop();
    }

    private static TextBlock Fact() => Kit.Mono("", KitKeys.SizeBody, KitKeys.Text);

    public void Shown() => Refresh();

    /// <summary>Selects a job once it appears in the list, switching to the All filter if the current one hides it.</summary>
    public void Select(Guid id)
    {
        wanted = id;
        if (!host.Jobs.Snapshot().Any(job => job.Id == id && Filters[filter].Match(job.Status)))
            filter = 0;
        Refresh();
    }

    private Control BuildDetail()
    {
        var title = new DockPanel();
        DockPanel.SetDock(badge, Dock.Right);
        title.Children.Add(badge);
        heading.TextWrapping = TextWrapping.NoWrap;
        heading.TextTrimming = TextTrimming.CharacterEllipsis;
        title.Children.Add(heading);
        var facts = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,Auto,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto"), ColumnSpacing = 24, RowSpacing = 4 };
        var names = new[] { "Created", "Finished", "Duration", "Job" };
        var values = new[] { created, finished, elapsed, jobId };
        for (var index = 0; index < names.Length; index++)
        {
            var caption = Kit.Caption(names[index]);
            Grid.SetColumn(caption, index);
            facts.Children.Add(caption);
            Grid.SetColumn(values[index], index);
            Grid.SetRow(values[index], 1);
            facts.Children.Add(values[index]);
        }
        var top = new StackPanel { Spacing = 12 };
        top.Children.Add(title);
        top.Children.Add(subject);
        top.Children.Add(progress);
        top.Children.Add(message);
        top.Children.Add(facts);
        top.Children.Add(Kit.Row(open, again, copy, cancel));
        var outputHeader = Kit.Row(outputsCaption, Kit.Muted("Double-click to show in Explorer", KitKeys.SizeSmall));
        outputHeader.Spacing = 12;
        outputHeader.Margin = new Thickness(0, 8, 0, 0);
        top.Children.Add(outputHeader);
        top.Children.Add(new Border { Child = outputList, BorderThickness = new Thickness(1) }.Bind(Border.BorderBrushProperty, KitKeys.Border));
        var logCaption = Kit.Caption("Log");
        logCaption.Margin = new Thickness(0, 8, 0, 0);
        top.Children.Add(logCaption);
        var layout = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        layout.Children.Add(top);
        layout.Children.Add(new Border { Child = logList, BorderThickness = new Thickness(1), Margin = new Thickness(0, 8, 0, 0) }
            .Bind(Border.BorderBrushProperty, KitKeys.Border).Bind(Border.BackgroundProperty, KitKeys.Background));
        return layout;
    }

    private static Control JobRow()
    {
        var stripe = new Border { Width = 3, HorizontalAlignment = HorizontalAlignment.Left };
        stripe.Bind(Border.BackgroundProperty, new Binding(nameof(JobItem.Tone)));
        var name = Kit.Text("", weight: FontWeight.SemiBold);
        name.TextWrapping = TextWrapping.NoWrap;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.Bind(TextBlock.TextProperty, new Binding(nameof(JobItem.Name)));
        var subject = Kit.Muted("", KitKeys.SizeSmall);
        subject.TextWrapping = TextWrapping.NoWrap;
        subject.TextTrimming = TextTrimming.CharacterEllipsis;
        subject.Bind(TextBlock.TextProperty, new Binding(nameof(JobItem.Subject)));
        var when = Kit.Mono("");
        when.Bind(TextBlock.TextProperty, new Binding(nameof(JobItem.When)));
        var status = Kit.Text("", KitKeys.SizeSmall, weight: FontWeight.Bold);
        status.TextWrapping = TextWrapping.NoWrap;
        status.Bind(TextBlock.TextProperty, new Binding(nameof(JobItem.Status)));
        status.Bind(TextBlock.ForegroundProperty, new Binding(nameof(JobItem.Tone)));
        var note = Kit.Muted("", KitKeys.SizeSmall);
        note.TextWrapping = TextWrapping.NoWrap;
        note.TextTrimming = TextTrimming.CharacterEllipsis;
        note.Bind(TextBlock.TextProperty, new Binding(nameof(JobItem.Note)));
        var first = new DockPanel();
        DockPanel.SetDock(when, Dock.Right);
        first.Children.Add(when);
        var title = Kit.Row(name, subject);
        title.Spacing = 8;
        first.Children.Add(title);
        var second = Kit.Row(status, note);
        var text = new StackPanel { Spacing = 3, Margin = new Thickness(16, 10, 12, 10) };
        text.Children.Add(first);
        text.Children.Add(second);
        var bar = new ProgressBar { Height = 2, MinHeight = 2, VerticalAlignment = VerticalAlignment.Bottom, Minimum = 0, Maximum = 100 };
        bar.Bind(RangeBase.ValueProperty, new Binding(nameof(JobItem.Progress)));
        bar.Bind(Visual.IsVisibleProperty, new Binding(nameof(JobItem.ShowProgress)));
        var row = new Grid();
        row.Children.Add(text);
        row.Children.Add(stripe);
        row.Children.Add(bar);
        return new Border { Child = row, BorderThickness = new Thickness(0, 0, 0, 1) }.Bind(Border.BorderBrushProperty, KitKeys.Border);
    }

    private static Control OutputRow(Artifact? artifact)
    {
        if (artifact is null)
            return new TextBlock();
        var tag = Kit.Mono(artifact.Kind == "directory" ? "DIR" : "FILE", KitKeys.SizeSmall, KitKeys.Accent);
        tag.Width = 40;
        tag.VerticalAlignment = VerticalAlignment.Center;
        var text = new StackPanel { Spacing = 1 };
        text.Children.Add(Kit.Text(artifact.Label, weight: FontWeight.SemiBold).With(label => label.TextWrapping = TextWrapping.NoWrap));
        text.Children.Add(Kit.Mono(artifact.Path));
        var row = new DockPanel { Margin = new Thickness(10, 6) };
        DockPanel.SetDock(tag, Dock.Left);
        row.Children.Add(tag);
        row.Children.Add(text);
        ToolTip.SetTip(row, artifact.Path);
        return row;
    }

    private static Control LogRow(LogLine? line)
    {
        if (line is null)
            return new TextBlock();
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(8, 1) };
        var clock = Kit.Mono(line.Clock);
        clock.Width = 64;
        var tag = LogText(line.Tag, line.Tone);
        tag.Width = 38;
        var text = LogText(line.Text, line.Time is null && !line.Continued ? new SolidColorBrush(Kit.Palette.Muted) : line.Level != LogLevel.Info ? line.Tone : new SolidColorBrush(Kit.Palette.Text));
        if (line.Time is not null || line.Continued)
        {
            row.Children.Add(clock);
            row.Children.Add(tag);
        }
        row.Children.Add(text);
        return row;
    }

    private static TextBlock LogText(string text, IBrush brush) =>
        new TextBlock { Text = text, Foreground = brush, TextWrapping = TextWrapping.NoWrap }
            .Bind(TextBlock.FontFamilyProperty, KitKeys.Mono).Bind(TextBlock.FontSizeProperty, KitKeys.SizeSmall);

    private JobSnapshot? Selected() => (list.SelectedItem as JobItem)?.Job;

    private void Refresh()
    {
        var jobs = host.Jobs.Snapshot();
        for (var index = 0; index < Filters.Length; index++)
        {
            var match = Filters[index].Match;
            chips[index].Content = $"{Filters[index].Name}  {jobs.Count(job => match(job.Status))}";
            chips[index].IsChecked = index == filter;
        }
        var visible = jobs.Where(job => Filters[filter].Match(job.Status)).ToArray();
        var same = visible.Length == rows.Count && visible.Select(job => job.Id).SequenceEqual(rows.Select(row => row.Id));
        if (same)
        {
            for (var index = 0; index < visible.Length; index++)
                rows[index].Update(visible[index], JobText.Subject(visible[index], tools) ?? "");
        }
        else
        {
            var keep = (list.SelectedItem as JobItem)?.Id;
            rows.Clear();
            foreach (var job in visible)
            {
                var item = new JobItem(job, "");
                item.Update(job, JobText.Subject(job, tools) ?? "");
                rows.Add(item);
            }
            list.SelectedItem = rows.FirstOrDefault(row => row.Id == keep);
        }
        if (wanted is { } id && rows.FirstOrDefault(row => row.Id == id) is { } target)
        {
            list.SelectedItem = target;
            list.ScrollIntoView(target);
            wanted = null;
        }
        if (list.SelectedItem is null && rows.Count > 0)
            list.SelectedItem = rows[0];
        RefreshDetail();
    }

    private void RefreshDetail()
    {
        var job = Selected();
        detail.IsVisible = job is not null;
        empty.IsVisible = job is null;
        if (job is null)
        {
            shownJob = null;
            empty.Text = host.Jobs.Snapshot().Count == 0
                ? "Run a tool to see its progress, logs and saved outputs here."
                : $"No {Filters[filter].Name.ToLowerInvariant()} jobs right now.";
            return;
        }
        var changed = job.Id != shownJob;
        shownJob = job.Id;
        var active = JobQueue.IsActive(job.Status);
        heading.Text = job.Name;
        badge.Show(job.Status);
        subject.Text = JobText.Subject(job, tools) is { } name ? name : job.ToolId;
        progress.IsVisible = active;
        progress.Fraction = job.Progress.Fraction;
        var text = job.Error ?? job.Result?.Summary ?? job.Progress.Message;
        if (active && job.Progress.Fraction is { } fraction)
            text = $"{fraction:P0}  {text}";
        message.Text = text;
        message.Foreground = new SolidColorBrush(job.Error is not null ? Kit.Palette.Error : Kit.Palette.Text);
        created.Text = JobText.When(job.Created);
        finished.Text = job.Finished is { } time ? JobText.When(time) : "-";
        elapsed.Text = JobText.Duration(job) is { Length: > 0 } duration ? duration : "-";
        jobId.Text = job.Id.ToString("N")[..8];
        cancel.IsEnabled = active && job.Status != JobStatus.Cancelling;
        open.IsEnabled = job.Status != JobStatus.Queued;
        again.IsVisible = tools.TryGetValue(job.ToolId, out var definition) && definition.ShowInDesktop;
        var artifacts = (job.Result?.Artifacts ?? []).Take(200).ToArray();
        if (changed || !artifacts.SequenceEqual(outputs))
        {
            outputs.Clear();
            foreach (var artifact in artifacts)
                outputs.Add(artifact);
        }
        outputsCaption.Text = $"OUTPUTS  {artifacts.Length}";
        outputList.IsVisible = outputsCaption.IsVisible = artifacts.Length > 0;
        if (outputList.Parent is Control frame)
            frame.IsVisible = artifacts.Length > 0;
        if (outputsCaption.Parent is Control header)
            header.IsVisible = artifacts.Length > 0;
        var lines = LogLine.For(job, host.Log);
        var follow = changed || IsAtEnd();
        var prefix = !changed && lines.Count >= log.Count && log.Select((line, index) => line == lines[index]).All(equal => equal);
        if (!prefix)
            log.Clear();
        for (var index = log.Count; index < lines.Count; index++)
            log.Add(lines[index]);
        copy.IsEnabled = lines.Any(line => line.Time is not null);
        if (follow && log.Count > 0)
            logList.ScrollIntoView(log.Count - 1);
    }

    private bool IsAtEnd()
    {
        if (logList.Scroll is not ScrollViewer scroll)
            return true;
        return scroll.Offset.Y + scroll.Viewport.Height >= scroll.Extent.Height - 24;
    }

    private void RevealOutput()
    {
        if (outputList.SelectedItem is Artifact artifact)
            Reveal(artifact.Path);
    }

    private void Reveal(string path)
    {
        if (!Kit.Reveal(path))
            _ = KitDialogs.ShowAsync(this, AppIdentity.Name, "This output is no longer there:\n" + path);
    }
}
