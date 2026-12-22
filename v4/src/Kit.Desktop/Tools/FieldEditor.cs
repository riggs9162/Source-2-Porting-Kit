using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace PortingKit.Desktop;

/// <summary>One generated input for a tool parameter: its control, its value as text, and a change signal.</summary>
internal sealed partial class FieldEditor
{
    private readonly Func<string> read;
    private readonly Action<string> write;

    private FieldEditor(ToolParameter parameter, Control view, Func<string> read, Action<string> write)
    {
        Parameter = parameter;
        View = view;
        this.read = read;
        this.write = write;
    }

    public ToolParameter Parameter { get; }
    public Control View { get; }
    public event Action? Changed;
    public string Value { get => read(); set => write(value); }

    /// <summary>Whether the field counts as set for the fields that require it: a ticked box, or any other text.</summary>
    public bool IsOn => Parameter.Kind == ParameterKind.Boolean ? bool.TryParse(Value, out var on) && on : Value.Trim().Length > 0;

    /// <summary>Optional lists and overrides, and paths that fall back to a setting, are folded away unless a tool says otherwise.</summary>
    public static bool IsAdvanced(ToolParameter parameter) => parameter.Advanced ?? (!parameter.Required &&
        (parameter.Description.StartsWith("Optional", StringComparison.OrdinalIgnoreCase) ||
         parameter.Description.StartsWith("Leave empty", StringComparison.OrdinalIgnoreCase)));

    public static FieldEditor Create(ToolParameter parameter, string value)
    {
        FieldEditor editor = parameter.Kind switch
        {
            ParameterKind.Boolean => Boolean(parameter, value),
            ParameterKind.Integer => Integer(parameter, value),
            ParameterKind.Choice => Choice(parameter, value),
            ParameterKind.Lines => Lines(parameter, value),
            ParameterKind.File or ParameterKind.Directory => PathField(parameter, value),
            _ => Text(parameter, value)
        };
        return editor;
    }

    private void Raise() => Changed?.Invoke();

    private static Control Labelled(ToolParameter parameter, Control input, Control? beside = null)
    {
        var stack = new StackPanel { Spacing = 6 };
        var label = Kit.Text(parameter.Label + (parameter.Required ? "  *" : ""), weight: FontWeight.SemiBold);
        if (beside is null)
            stack.Children.Add(label);
        else
        {
            var header = new DockPanel();
            DockPanel.SetDock(beside, Dock.Right);
            header.Children.Add(beside);
            header.Children.Add(label);
            stack.Children.Add(header);
        }
        stack.Children.Add(input);
        if (Help(parameter) is { } help)
            stack.Children.Add(help);
        return stack;
    }

    /// <summary>The text under a field: its description, or its short summary with the description one click away.</summary>
    private static Control? Help(ToolParameter parameter)
    {
        if (parameter.Summary.Length == 0)
            return parameter.Description.Length > 0 ? Kit.Muted(parameter.Description, KitKeys.SizeSmall) : null;
        var summary = Kit.Muted(parameter.Summary, KitKeys.SizeSmall);
        if (parameter.Description.Length == 0)
            return summary;
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10, HorizontalAlignment = HorizontalAlignment.Left };
        line.Children.Add(summary);
        var full = Kit.Muted(parameter.Description, KitKeys.SizeSmall);
        full.IsVisible = false;
        Button? more = null;
        more = Kit.Button("More", () =>
        {
            full.IsVisible = !full.IsVisible;
            more!.Content = full.IsVisible ? "Less" : "More";
        });
        more.Classes.Add("link");
        more.Padding = new Thickness(0);
        more.Bind(Avalonia.Controls.Primitives.TemplatedControl.FontSizeProperty, KitKeys.SizeSmall);
        AutomationProperties.SetName(more, "More about " + parameter.Label);
        more.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetColumn(more, 1);
        line.Children.Add(more);
        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(line);
        stack.Children.Add(full);
        return stack;
    }

    private static FieldEditor Text(ToolParameter parameter, string value)
    {
        var box = new TextBox { Text = value };
        FieldEditor? editor = null;
        editor = new(parameter, Labelled(parameter, box), () => box.Text ?? "", text => box.Text = text);
        box.TextChanged += (_, _) => editor.Raise();
        return editor;
    }

    private static FieldEditor Boolean(ToolParameter parameter, string value)
    {
        var check = new CheckBox { IsChecked = bool.TryParse(value, out var on) && on, Content = Kit.Text(parameter.Label, weight: FontWeight.SemiBold) };
        var stack = new StackPanel { Spacing = 2 };
        stack.Children.Add(check);
        if (Help(parameter) is { } help)
        {
            help.Margin = new Thickness(32, 0, 0, 0);
            stack.Children.Add(help);
        }
        FieldEditor? editor = null;
        editor = new(parameter, stack, () => (check.IsChecked == true).ToString(), text => check.IsChecked = bool.TryParse(text, out var set) && set);
        check.IsCheckedChanged += (_, _) => editor.Raise();
        return editor;
    }

    private static FieldEditor Integer(ToolParameter parameter, string value)
    {
        var number = new NumericUpDown
        {
            Minimum = parameter.Minimum, Maximum = parameter.Maximum, Increment = 1, FormatString = "0", Width = 180,
            HorizontalAlignment = HorizontalAlignment.Left,
            Value = int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? Math.Clamp(parsed, parameter.Minimum, parameter.Maximum) : null
        };
        FieldEditor? editor = null;
        editor = new(parameter, Labelled(parameter, number), () => number.Value is { } current ? ((int)current).ToString(CultureInfo.InvariantCulture) : "",
            text => number.Value = int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var set) ? set : null);
        number.ValueChanged += (_, _) => editor.Raise();
        return editor;
    }

    private static FieldEditor Choice(ToolParameter parameter, string value)
    {
        var choices = parameter.Choices ?? [];
        var combo = new ComboBox { ItemsSource = choices, MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Stretch, SelectedItem = choices.Contains(value) ? value : choices.FirstOrDefault() };
        FieldEditor? editor = null;
        editor = new(parameter, Labelled(parameter, combo), () => combo.SelectedItem as string ?? "",
            text => combo.SelectedItem = choices.Contains(text) ? text : choices.FirstOrDefault());
        combo.SelectionChanged += (_, _) => editor.Raise();
        return editor;
    }

    private static FieldEditor PathField(ToolParameter parameter, string value)
    {
        var box = new TextBox { Text = value, Watermark = parameter.Kind == ParameterKind.Directory ? "Folder" : "File" };
        box.Bind(TextBox.FontFamilyProperty, KitKeys.Mono);
        var row = Kit.PathBox(box, async () =>
        {
            var chosen = parameter.Kind == ParameterKind.Directory
                ? await KitDialogs.OpenFolderAsync(box, parameter.Label, box.Text)
                : await KitDialogs.OpenFileAsync(box, parameter.Label, box.Text, Filters(parameter));
            if (chosen is not null)
                box.Text = chosen;
        });
        row.MaxWidth = 760;
        row.HorizontalAlignment = HorizontalAlignment.Left;
        row.MinWidth = 520;
        FieldEditor? editor = null;
        editor = new(parameter, Labelled(parameter, row), () => box.Text ?? "", text => box.Text = text);
        box.TextChanged += (_, _) => editor.Raise();
        return editor;
    }

    private static FileFilter[] Filters(ToolParameter parameter)
    {
        var text = parameter.Label + " " + parameter.Description;
        return text.Contains("studiomdl", StringComparison.OrdinalIgnoreCase) || text.Contains("CLI", StringComparison.Ordinal) ||
               text.Contains("ffmpeg", StringComparison.OrdinalIgnoreCase) || text.Contains(".exe", StringComparison.OrdinalIgnoreCase)
            ? [new("Programs", "*.exe"), new("All files", "*")] : [];
    }

    /// <summary>A multi-line list. A list of Source 2 sources also gets buttons to add files, folders and pack entries.</summary>
    private static FieldEditor Lines(ToolParameter parameter, string value)
    {
        var box = new TextBox
        {
            Text = value, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, MinHeight = 96, MaxHeight = 280,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        box.Bind(TextBox.FontFamilyProperty, KitKeys.Mono);
        var count = Kit.Mono("");
        void Count()
        {
            var lines = (box.Text ?? "").Split('\n').Count(line => line.Trim().Length > 0);
            count.Text = lines == 0 ? "" : lines == 1 ? "1 entry" : $"{lines} entries";
        }
        var stack = new StackPanel { Spacing = 8 };
        var input = new StackPanel { Spacing = 8 };
        input.Children.Add(box);
        var sources = parameter.Description.Contains("vpk:", StringComparison.OrdinalIgnoreCase);
        if (sources)
        {
            var resource = ResourceExtension().Match(parameter.Description) is { Success: true } match ? match.Value : "";
            var folders = parameter.Description.Contains("<folder>/", StringComparison.Ordinal);
            void Append(IEnumerable<string> lines)
            {
                var existing = (box.Text ?? "").Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).ToList();
                var known = existing.ToHashSet(StringComparer.OrdinalIgnoreCase);
                existing.AddRange(lines.Where(known.Add));
                box.Text = string.Join(Environment.NewLine, existing);
            }
            var pack = Kit.Button("Add from a pack...", async () => Append(await PackPicker.ShowAsync(box, resource, folders)));
            var files = Kit.Button("Add files...", async () =>
            {
                var extension = resource.Length > 0 ? resource.TrimStart('.') : "*";
                Append(await KitDialogs.OpenFilesAsync(box, parameter.Label, null, true,
                    new FileFilter("Source 2 files", $"*.{extension}", $"*.{extension.TrimEnd('c').TrimEnd('_')}", "*.glb"), new FileFilter("All files", "*")));
            });
            var folder = Kit.Button("Add folder...", async () =>
            {
                if (await KitDialogs.OpenFolderAsync(box, parameter.Label) is { } chosen)
                    Append([chosen]);
            });
            var clear = Kit.Button("Clear", () => box.Text = "");
            var tools = Kit.Row(pack, files, folder, clear);
            input.Children.Insert(0, tools);
        }
        stack.Children.Add(Labelled(parameter, input, count));
        FieldEditor? editor = null;
        editor = new(parameter, stack, () => (box.Text ?? "").ReplaceLineEndings("\n").Trim(), text => box.Text = text.ReplaceLineEndings(Environment.NewLine));
        box.TextChanged += (_, _) =>
        {
            Count();
            editor.Raise();
        };
        Count();
        return editor;
    }

    [GeneratedRegex(@"\.[a-z0-9]+_c\b", RegexOptions.IgnoreCase)]
    private static partial Regex ResourceExtension();
}
