using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using PortingKit.Core;

namespace PortingKit.Desktop;

/// <summary>A form generated from a tool's parameter schema. Required inputs come first, rarely changed ones fold away,
/// and running it queues a job without leaving the page.</summary>
internal sealed class ToolPage : UserControl
{
    private readonly KitHost host;
    private readonly Contribution<ITool> tool;
    private readonly Action<Guid> showJob;
    private readonly List<FieldEditor> editors = [];
    private readonly List<(Expander Fold, IReadOnlyList<FieldEditor> Fields)> folds = [];
    private readonly TextBlock feedback = new TextBlock().Bind(TextBlock.FontSizeProperty, KitKeys.SizeBody);
    private readonly Button showButton;
    private readonly Button run;
    private readonly DispatcherTimer saveDraft = new() { Interval = TimeSpan.FromMilliseconds(800) };
    private Guid? lastJob;
    private bool filling;

    public ToolPage(KitHost host, Contribution<ITool> tool, Action<Guid> showJob)
    {
        this.host = host;
        this.tool = tool;
        this.showJob = showJob;
        var definition = tool.Value.Definition;
        var draft = host.Settings.Get<Dictionary<string, string>>("draft." + tool.Id, []);
        foreach (var parameter in definition.Parameters)
        {
            var editor = FieldEditor.Create(parameter, draft.GetValueOrDefault(parameter.Key, parameter.Default));
            editor.Changed += Edited;
            editors.Add(editor);
        }
        saveDraft.Tick += async (_, _) =>
        {
            saveDraft.Stop();
            await SaveDraftAsync();
        };

        var form = new StackPanel { Spacing = 18, Margin = new Thickness(36, 30, 36, 36) };
        var header = new StackPanel { Spacing = 8 };
        header.Children.Add(Kit.Caption(definition.Category));
        header.Children.Add(Kit.Heading(definition.Name));
        var description = Kit.Muted(definition.Description);
        description.MaxWidth = 820;
        description.HorizontalAlignment = HorizontalAlignment.Left;
        header.Children.Add(description);
        form.Children.Add(header);
        foreach (var group in editors.Where(editor => !SharedFold(editor)).GroupBy(editor => Group(editor.Parameter)))
        {
            var folded = group.Where(editor => FieldEditor.IsAdvanced(editor.Parameter)).ToList();
            var open = Arrange(group.Except(folded));
            if (open.Length == 0)
                form.Children.Add(Fold(group.Key, folded));
            else
                form.Children.Add(Kit.Section(group.Key, folded.Count == 0 ? open : [.. open, Fold("More options", folded)]));
        }
        var advanced = editors.Where(SharedFold).ToList();
        if (advanced.Count > 0)
            form.Children.Add(Fold("Advanced", advanced));

        run = Kit.Primary("Run " + definition.Name.ToLowerInvariant(), RunAsync);
        run.MinWidth = 160;
        var reset = Kit.Button("Reset to defaults", ResetAsync);
        showButton = Kit.Button("Show job", () => { if (lastJob is { } id) showJob(id); });
        showButton.Classes.Add("link");
        showButton.IsVisible = false;
        feedback.VerticalAlignment = VerticalAlignment.Center;
        feedback.TextWrapping = TextWrapping.Wrap;
        var actions = new DockPanel { Margin = new Thickness(36, 12, 24, 12) };
        var buttons = Kit.Row(run, reset);
        buttons.Margin = new Thickness(0, 0, 18, 0);
        DockPanel.SetDock(buttons, Dock.Left);
        actions.Children.Add(buttons);
        DockPanel.SetDock(showButton, Dock.Right);
        actions.Children.Add(showButton);
        actions.Children.Add(feedback);
        var bar = new Border { Child = actions, BorderThickness = new Thickness(0, 1, 0, 0) }
            .Bind(Border.BackgroundProperty, KitKeys.Surface).Bind(Border.BorderBrushProperty, KitKeys.Border);

        var column = new Grid();
        column.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star) { MaxWidth = 1052 });
        column.Children.Add(form);
        var page = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        page.Children.Add(bar);
        page.Children.Add(new ScrollViewer { Content = column });
        Content = page;
        OpenFolds();
        Refresh();
        DetachedFromVisualTree += async (_, _) =>
        {
            if (!saveDraft.IsEnabled)
                return;
            saveDraft.Stop();
            await SaveDraftAsync();
        };
    }

    /// <summary>Whether a field goes in the fold shared by every advanced field that names no section.</summary>
    private static bool SharedFold(FieldEditor editor) => FieldEditor.IsAdvanced(editor.Parameter) && editor.Parameter.Group.Length == 0;

    private Expander Fold(string title, IReadOnlyList<FieldEditor> fields)
    {
        var inner = new StackPanel { Spacing = 16, Margin = new Thickness(4, 12, 4, 4) };
        foreach (var control in Arrange(fields))
            inner.Children.Add(control);
        var fold = new Expander { Header = Kit.Text($"{title}  ({fields.Count})", weight: FontWeight.SemiBold), Content = inner };
        folds.Add((fold, fields));
        return fold;
    }

    /// <summary>Opens the folds that hold a changed setting, so nothing that affects a run stays out of sight.</summary>
    private void OpenFolds()
    {
        foreach (var (fold, fields) in folds)
            fold.IsExpanded = fields.Any(editor => !editor.Value.Equals(editor.Parameter.Default, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Puts short inputs side by side and gives lists and paths a full row, keeping the schema's order.</summary>
    /// <remarks>When a short input requires a tickbox of the same group, the group's tickboxes become tiles that hold
    /// their own settings.</remarks>
    private Control[] Arrange(IEnumerable<FieldEditor> fields)
    {
        var group = fields.ToList();
        var boxes = group.Where(editor => editor.Parameter.Kind == ParameterKind.Boolean).ToDictionary(editor => editor.Parameter.Key);
        var owned = group.Where(editor => editor.Parameter.Kind is ParameterKind.Integer or ParameterKind.Choice && editor.Parameter.Requires is [var owner, ..] && boxes.ContainsKey(owner))
            .ToLookup(editor => editor.Parameter.Requires![0]);
        var result = new List<Control>();
        if (owned.Count > 0)
        {
            result.Add(Tiles([.. boxes.Values], owned));
            group.RemoveAll(editor => boxes.ContainsValue(editor) || owned.Any(children => children.Contains(editor)));
        }
        WrapPanel? compact = null;
        foreach (var editor in group)
        {
            if (editor.Parameter.Kind is ParameterKind.Lines or ParameterKind.File or ParameterKind.Directory)
            {
                compact = null;
                result.Add(editor.View);
                continue;
            }
            if (compact is null)
            {
                compact = new WrapPanel { ItemSpacing = 28, LineSpacing = 18 };
                result.Add(compact);
            }
            editor.View.Width = 400;
            compact.Children.Add(editor.View);
        }
        return [.. result];
    }

    private static Grid Tiles(IReadOnlyList<FieldEditor> boxes, ILookup<string, FieldEditor> owned)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 14, RowSpacing = 14 };
        for (var index = 0; index < boxes.Count; index++)
        {
            var box = boxes[index];
            var content = new StackPanel { Spacing = 14 };
            content.Children.Add(box.View);
            foreach (var child in owned[box.Parameter.Key])
            {
                child.View.Margin = new Thickness(32, 0, 0, 0);
                content.Children.Add(child.View);
            }
            var tile = new Border { Child = content, Padding = new Thickness(16, 12, 16, 16), BorderThickness = new Thickness(1) };
            void Mark() => tile.Bind(Border.BorderBrushProperty, box.IsOn ? KitKeys.Accent : KitKeys.Border)
                .Bind(Border.BackgroundProperty, box.IsOn ? KitKeys.Raised : KitKeys.Surface);
            box.Changed += Mark;
            Mark();
            if (index % 2 == 0)
                grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Grid.SetRow(tile, index / 2);
            Grid.SetColumn(tile, index % 2);
            grid.Children.Add(tile);
        }
        return grid;
    }

    private void Edited()
    {
        if (filling)
            return;
        saveDraft.Stop();
        saveDraft.Start();
        Refresh();
    }

    /// <summary>Shows the fields whose requirements are met, then updates the tool's description of the run.</summary>
    private void Refresh()
    {
        var known = editors.ToDictionary(editor => editor.Parameter.Key);
        foreach (var editor in editors)
            editor.View.IsVisible = Shown(editor);
        if (tool.Value is not IToolPreview preview)
            return;
        var state = preview.Preview(new ToolArguments(Values()));
        run.IsEnabled = state.Ready;
        showButton.IsVisible = false;
        Say(state.Text, Kit.Palette.Muted);

        bool Shown(FieldEditor editor) => editor.Parameter.Requires is not { Length: > 0 } keys ||
            keys.Any(key => known.TryGetValue(key, out var other) && other.IsOn && Shown(other));
    }

    private static string Group(ToolParameter parameter) =>
        parameter.Group.Length > 0 ? parameter.Group : parameter.Required ? "Inputs" : "Options";

    /// <summary>The form's values. A hidden number left blank falls back to its default, so a field nobody can see never
    /// stops a run.</summary>
    private Dictionary<string, string> Values() => editors.ToDictionary(editor => editor.Parameter.Key, editor =>
        !editor.View.IsVisible && editor.Parameter.Kind == ParameterKind.Integer && editor.Value.Length == 0 ? editor.Parameter.Default : editor.Value);

    private async Task SaveDraftAsync()
    {
        try
        {
            await host.Settings.SetAsync("draft." + tool.Id, Values());
        }
        catch (Exception exception)
        {
            host.Log.Write(LogLevel.Warning, "desktop", "Could not keep the form draft: " + exception.Message);
        }
    }

    /// <summary>Loads the arguments of an earlier job, ready to edit and run again.</summary>
    public void Fill(IReadOnlyDictionary<string, string> arguments)
    {
        filling = true;
        try
        {
            foreach (var editor in editors)
                editor.Value = arguments.GetValueOrDefault(editor.Parameter.Key, editor.Parameter.Default);
        }
        finally
        {
            filling = false;
        }
        OpenFolds();
        Refresh();
        Say("Loaded the settings of the earlier job. Change anything, then run it again.", Kit.Palette.Muted);
        _ = SaveDraftAsync();
    }

    private async Task ResetAsync()
    {
        if (!await KitDialogs.ConfirmAsync(this, "Reset to defaults", "Clear every field back to its default value?", "Reset"))
            return;
        filling = true;
        try
        {
            foreach (var editor in editors)
                editor.Value = editor.Parameter.Default;
        }
        finally
        {
            filling = false;
        }
        showButton.IsVisible = false;
        Say("", Kit.Palette.Muted);
        Refresh();
        await SaveDraftAsync();
    }

    private async Task RunAsync()
    {
        IReadOnlyDictionary<string, string> values;
        try
        {
            values = ToolValidation.Normalize(tool.Value.Definition, Values());
        }
        catch (ArgumentException exception)
        {
            Say(exception.Message, Kit.Palette.Error);
            return;
        }
        await SaveDraftAsync();
        var job = await host.Jobs.SubmitAsync(tool.Id, values);
        lastJob = job.Id;
        showButton.IsVisible = true;
        Say($"Queued at {JobText.When(job.Created)}. Its progress shows in the bar below; the form keeps your settings for the next run.", Kit.Palette.Success);
    }

    private void Say(string text, Color color)
    {
        feedback.Text = text;
        feedback.Foreground = new SolidColorBrush(color);
    }
}
