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
    private readonly TextBlock feedback = new TextBlock().Bind(TextBlock.FontSizeProperty, KitKeys.SizeBody);
    private readonly Button showButton;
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
            editor.Changed += () => { if (!filling) { saveDraft.Stop(); saveDraft.Start(); } };
            editors.Add(editor);
        }
        saveDraft.Tick += async (_, _) =>
        {
            saveDraft.Stop();
            await SaveDraftAsync();
        };

        var form = new StackPanel { Spacing = 18, Margin = new Thickness(36, 30, 36, 36), MaxWidth = 980, HorizontalAlignment = HorizontalAlignment.Left };
        var header = new StackPanel { Spacing = 8 };
        header.Children.Add(Kit.Caption(definition.Category));
        header.Children.Add(Kit.Heading(definition.Name));
        var description = Kit.Muted(definition.Description);
        description.MaxWidth = 820;
        description.HorizontalAlignment = HorizontalAlignment.Left;
        header.Children.Add(description);
        form.Children.Add(header);
        var plain = editors.Where(editor => !FieldEditor.IsAdvanced(editor.Parameter)).ToList();
        foreach (var group in plain.GroupBy(editor => Group(editor.Parameter)))
            form.Children.Add(Kit.Section(group.Key, Arrange(group)));
        var advanced = editors.Where(editor => FieldEditor.IsAdvanced(editor.Parameter)).ToList();
        if (advanced.Count > 0)
        {
            var inner = new StackPanel { Spacing = 16, Margin = new Thickness(4, 12, 4, 4) };
            foreach (var control in Arrange(advanced))
                inner.Children.Add(control);
            var expander = new Expander
            {
                Header = Kit.Text($"Advanced  ({advanced.Count})", weight: FontWeight.SemiBold),
                Content = inner,
                IsExpanded = advanced.Any(editor => editor.Value != editor.Parameter.Default)
            };
            form.Children.Add(expander);
        }

        var run = Kit.Primary("Run " + definition.Name.ToLowerInvariant(), RunAsync);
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

        var page = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        page.Children.Add(bar);
        page.Children.Add(new ScrollViewer { Content = form });
        Content = page;
        DetachedFromVisualTree += async (_, _) =>
        {
            if (!saveDraft.IsEnabled)
                return;
            saveDraft.Stop();
            await SaveDraftAsync();
        };
    }

    /// <summary>Puts short inputs side by side and gives lists and paths a full row, keeping the schema's order.</summary>
    private static Control[] Arrange(IEnumerable<FieldEditor> group)
    {
        var result = new List<Control>();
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

    private static string Group(ToolParameter parameter) =>
        parameter.Group.Length > 0 ? parameter.Group : parameter.Required ? "Inputs" : "Options";

    private Dictionary<string, string> Values() => editors.ToDictionary(editor => editor.Parameter.Key, editor => editor.Value);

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
