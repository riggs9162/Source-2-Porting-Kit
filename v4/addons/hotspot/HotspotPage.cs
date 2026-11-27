using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using PortingKit.Desktop;

namespace PortingKit.Addons.Hotspot;

internal sealed class HotspotPage(IAddonContext addon, HotspotSession session) : IDesktopPage
{
    public string Name => "Hotspot editor";
    public string Category => "Materials";
    public string Description => "Draw trim-sheet regions and port Source 2 rectangle maps to Hammer++ or Strata.";
    public Control Create(DesktopContext context) => new HotspotEditor(addon, session);
}

/// <summary>One row of the rectangle list.</summary>
internal sealed record RectRow(int Index, string Number, string Position, string Size);

internal sealed class HotspotEditor : UserControl, IDisposable
{
    private static readonly FileFilter[] TextureFilters = [new("Textures", "*.vtf", "*.png", "*.tga", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.tif", "*.tiff")];
    private readonly IAddonContext addon;
    private readonly HotspotSession session;
    private readonly HotspotCanvas canvas;
    private readonly CancellationTokenSource lifetime = new();
    private readonly ObservableCollection<RectRow> rows = [];
    private readonly ListBox list = new() { SelectionMode = SelectionMode.Multiple };
    private readonly TextBlock status = Kit.Muted("", KitKeys.SizeSmall);
    private readonly TextBlock cursor = Kit.Mono("");
    private readonly TextBlock target = Kit.Mono("");
    private readonly TextBox issues = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, Height = 72 };
    private readonly TextBlock fitResult = Kit.Mono("", KitKeys.SizeSmall, KitKeys.Text);
    private readonly Dictionary<string, NumericUpDown> fields = [];
    private readonly Dictionary<string, CheckBox> flags = [];
    private readonly NumericUpDown sheetWidth = Number(1, 65535, 1024);
    private readonly NumericUpDown sheetHeight = Number(1, 65535, 1024);
    private readonly NumericUpDown grid = Number(1, 1024, 16);
    private readonly NumericUpDown columns = Number(1, 64, 2);
    private readonly NumericUpDown rowCount = Number(1, 64, 2);
    private readonly NumericUpDown minimum = Number(1, 4096, 16);
    private readonly NumericUpDown faceWidth = Number(1, 65535, 128);
    private readonly NumericUpDown faceHeight = Number(1, 65535, 128);
    private readonly CheckBox snap = new() { Content = "Snap" };
    private readonly CheckBox drawOver = new() { Content = "Draw over regions" };
    private readonly CheckBox writeFlags = new() { Content = "Write Strata flags" };
    private readonly CheckBox link = new() { Content = "Link VMT when saving" };
    private readonly ComboBox format = new() { ItemsSource = new[] { "Hammer++ / Strata", "Source 2 KV3" }, SelectedIndex = 0, MinWidth = 240 };
    private readonly CheckBox showGrid = new() { Content = "Show grid" };
    private readonly ComboBox gridStyle = Choice(["Lines", "Dots", "Crosses"]);
    private readonly ComboBox gridColor = Choice(["White", "Black", "Cyan", "Lime", "Yellow", "Orange", "Magenta", "Red"]);
    private readonly NumericUpDown gridOpacity = Number(1, 100, 25);
    private readonly NumericUpDown gridMajor = Number(1, 32, 4);
    private bool refreshing;
    private bool busy;
    private bool loaded;
    private bool disposed;
    private int reportVersion;
    private HotspotDocument? displayedDocument;

    public HotspotEditor(IAddonContext addon, HotspotSession session)
    {
        this.addon = addon;
        this.session = session;
        canvas = new(session);
        list.ItemsSource = rows;
        list.ItemTemplate = new FuncDataTemplate<RectRow>((row, _) => RowView(row));
        issues.Bind(TextBox.FontFamilyProperty, KitKeys.Mono);

        var header = new StackPanel { Spacing = 10 };
        var title = new DockPanel();
        var save = Kit.Primary("Save", () => SaveAsync(false));
        var saveAs = Kit.Button("Save as...", () => SaveAsync(true));
        var saving = Kit.Row(save, saveAs);
        DockPanel.SetDock(saving, Dock.Right);
        title.Children.Add(saving);
        title.Children.Add(Kit.Heading("Hotspot editor"));
        header.Children.Add(title);
        header.Children.Add(Kit.Row(
            Kit.Button("Open texture...", () => PickTextureAsync(false)),
            Kit.Button("Open material...", () => PickTextureAsync(true)),
            Kit.Button("Open .rect / JSON...", PickRectAsync),
            Kit.Button("New sheet", NewSheetAsync)));
        var edits = Kit.Row(
            Kit.Button("Undo", () => session.Undo()), Kit.Button("Redo", () => session.Undo(true)),
            Kit.Button("Duplicate", () => canvas.DuplicateSelected()), Kit.Button("Delete", () => canvas.DeleteSelected()),
            Kit.Button("Fit view", () => canvas.Fit()), drawOver, Kit.Muted("Grid"), grid, snap);
        foreach (var child in edits.Children)
            child.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(edits);

        var tabs = new TabControl { ItemsSource = new[] { Tab("Rectangles", SelectionTab()), Tab("Sheet", SheetTab()), Tab("View and help", ViewTab()) } };
        var canvasFrame = new Border { Child = canvas, BorderThickness = new Thickness(0) };
        var workspace = new Grid { ColumnDefinitions = new ColumnDefinitions("*,360"), ColumnSpacing = 14 };
        workspace.Children.Add(canvasFrame);
        var side = Kit.Card(tabs, 10);
        Grid.SetColumn(side, 1);
        workspace.Children.Add(side);
        var footer = new DockPanel();
        DockPanel.SetDock(cursor, Dock.Right);
        footer.Children.Add(cursor);
        footer.Children.Add(status);
        var bottom = new StackPanel { Spacing = 8 };
        bottom.Children.Add(issues);
        bottom.Children.Add(footer);
        var root = new DockPanel { Margin = new Thickness(24, 20, 24, 14) };
        DockPanel.SetDock(header, Dock.Top);
        header.Margin = new Thickness(0, 0, 0, 14);
        DockPanel.SetDock(bottom, Dock.Bottom);
        bottom.Margin = new Thickness(0, 12, 0, 0);
        root.Children.Add(header);
        root.Children.Add(bottom);
        root.Children.Add(workspace);
        Content = root;

        session.Changed += Changed;
        canvas.SelectionChanged += (_, _) => RefreshSelection();
        canvas.PointerMovedText += value => cursor.Text = value;
        canvas.SaveRequested += async (_, _) => await SaveAsync(false);
        list.SelectionChanged += (_, _) =>
        {
            if (!refreshing)
                canvas.SelectIndices(list.SelectedItems?.OfType<RectRow>().Select(row => row.Index) ?? []);
        };
        drawOver.IsCheckedChanged += (_, _) => canvas.DrawMode = drawOver.IsChecked == true;
        grid.ValueChanged += (_, _) => { if (!refreshing) session.Update(d => d with { Grid = Value(grid) }); };
        snap.IsCheckedChanged += (_, _) => { if (!refreshing) session.Update(d => d with { Snap = snap.IsChecked == true }); };
        format.SelectionChanged += (_, _) => { if (!refreshing) session.Update(d => d with { Format = format.SelectedIndex == 1 ? "source2" : "hammerpp" }); };
        writeFlags.IsCheckedChanged += (_, _) => { if (!refreshing) session.Update(d => d with { WriteFlags = writeFlags.IsChecked == true }); };
        link.IsCheckedChanged += (_, _) => { if (!refreshing) session.Update(d => d with { LinkMaterial = link.IsChecked == true }); };
        showGrid.IsCheckedChanged += (_, _) => { if (!refreshing) session.Update(d => d with { ShowGrid = showGrid.IsChecked == true }); };
        gridStyle.SelectionChanged += (_, _) => { if (!refreshing && gridStyle.SelectedItem is string value) session.Update(d => d with { GridStyle = value }); };
        gridColor.SelectionChanged += (_, _) => { if (!refreshing && gridColor.SelectedItem is string value) session.Update(d => d with { GridColor = value }); };
        gridOpacity.ValueChanged += (_, _) => { if (!refreshing) session.Update(d => d with { GridOpacity = Value(gridOpacity) }); };
        gridMajor.ValueChanged += (_, _) => { if (!refreshing) session.Update(d => d with { GridMajor = Value(gridMajor) }); };
        faceWidth.ValueChanged += (_, _) => UpdateFit();
        faceHeight.ValueChanged += (_, _) => UpdateFit();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.S && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                e.Handled = true;
                _ = SaveAsync(false);
            }
        }, RoutingStrategies.Tunnel);
        AttachedToVisualTree += async (_, _) => await FirstShownAsync();
        RefreshDocument();
    }

    private static int Value(NumericUpDown box) => (int)(box.Value ?? box.Minimum);

    private static NumericUpDown Number(int min, int max, int value) =>
        new() { Minimum = min, Maximum = max, Value = value, Increment = 1, FormatString = "0", Width = 120 };

    private static ComboBox Choice(string[] values) => new() { ItemsSource = values, SelectedIndex = 0, MinWidth = 180 };

    private static TabItem Tab(string header, Control content) =>
        new() { Header = Kit.Text(header, weight: FontWeight.SemiBold), Content = new ScrollViewer { Content = content, Padding = new Thickness(4, 12, 10, 8) } };

    private static Control Pair(string label, Control control)
    {
        var caption = Kit.Muted(label);
        caption.Width = 112;
        caption.VerticalAlignment = VerticalAlignment.Center;
        return Kit.Row(caption, control);
    }

    private static Control RowView(RectRow? row)
    {
        if (row is null)
            return new TextBlock();
        var number = Kit.Mono(row.Number, KitKeys.SizeBody, KitKeys.Muted);
        number.Width = 44;
        var position = Kit.Mono(row.Position, KitKeys.SizeBody, KitKeys.Text);
        position.Width = 120;
        var size = Kit.Mono(row.Size, KitKeys.SizeBody, KitKeys.Text);
        var line = Kit.Row(number, position, size);
        line.Margin = new Thickness(8, 4);
        return line;
    }

    private Control SelectionTab()
    {
        var panel = new StackPanel { Spacing = 12 };
        var header = Kit.Row(Kit.Caption("#").With(c => c.Width = 44), Kit.Caption("Position").With(c => c.Width = 120), Kit.Caption("Size"));
        header.Margin = new Thickness(8, 0);
        panel.Children.Add(header);
        list.Height = 260;
        panel.Children.Add(new Border { Child = list, BorderThickness = new Thickness(1) }.Bind(Border.BorderBrushProperty, KitKeys.Border));
        panel.Children.Add(Kit.Muted("Select a region to edit exact pixel coordinates.", KitKeys.SizeSmall));
        var pairs = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto"), ColumnSpacing = 8, RowSpacing = 6 };
        var entries = new[] { ("x", "X", 0), ("y", "Y", 0), ("width", "W", 1), ("height", "H", 1), ("insetX", "Inset X", 0), ("insetY", "Inset Y", 0) };
        for (var index = 0; index < entries.Length; index++)
        {
            var (key, label, min) = entries[index];
            var box = Number(min, 65535, min);
            box.Width = double.NaN;
            fields.Add(key, box);
            var caption = Kit.Muted(label);
            caption.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(caption, index / 2);
            Grid.SetColumn(caption, index % 2 * 2);
            Grid.SetRow(box, index / 2);
            Grid.SetColumn(box, index % 2 * 2 + 1);
            pairs.Children.Add(caption);
            pairs.Children.Add(box);
        }
        panel.Children.Add(pairs);
        panel.Children.Add(Kit.Row(Kit.Button("Apply coordinates", ApplyCoordinates)));
        var options = new WrapPanel { ItemSpacing = 12 };
        foreach (var label in new[] { "Rotate", "Reflect", "Alt", "Tiling" })
        {
            var check = new CheckBox { Content = label, IsThreeState = true };
            flags.Add(label, check);
            options.Children.Add(check);
            check.IsCheckedChanged += (_, _) => ApplyFlag(label, check);
        }
        panel.Children.Add(options);
        panel.Children.Add(Kit.Muted("Reflect and Alt are Strata flags. Tiling and insets are Source 2. Hammer++ ignores flags.", KitKeys.SizeSmall));
        return panel;
    }

    private Control SheetTab()
    {
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(Kit.Caption("Texture dimensions"));
        panel.Children.Add(Pair("Width", sheetWidth));
        panel.Children.Add(Pair("Height", sheetHeight));
        panel.Children.Add(Kit.Row(Kit.Button("Apply size", () => ResizeSheet()), Kit.Button("Scale regions to size", () => ResizeSheet(true))));
        panel.Children.Add(Kit.Muted("Apply size keeps pixel coordinates. Scale regions resizes the existing geometry with the sheet.", KitKeys.SizeSmall));
        panel.Children.Add(Kit.Row(Kit.Button("Fix region scale", () => session.Edit(session.Draft.Document.RepairScale()))));
        panel.Children.Add(Kit.Caption("Output").With(c => c.Margin = new Thickness(0, 10, 0, 0)));
        panel.Children.Add(format);
        panel.Children.Add(writeFlags);
        panel.Children.Add(link);
        target.TextWrapping = TextWrapping.Wrap;
        panel.Children.Add(target);
        panel.Children.Add(Kit.Caption("Layouts").With(c => c.Margin = new Thickness(0, 10, 0, 0)));
        panel.Children.Add(Pair("Columns", columns));
        panel.Children.Add(Pair("Rows", rowCount));
        var layouts = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
        layouts.Children.Add(Kit.Button("Replace with grid", () => ApplyLayoutAsync("grid")));
        layouts.Children.Add(Kit.Button("Trim 1 / 2 / 4", () => ApplyLayoutAsync("124")));
        layouts.Children.Add(Kit.Button("Trim 1 / 2 / 4 / 8", () => ApplyLayoutAsync("1248")));
        layouts.Children.Add(Kit.Button("Columns 2 / 4", () => ApplyLayoutAsync("24")));
        panel.Children.Add(layouts);
        panel.Children.Add(Kit.Caption("Region detection").With(c => c.Margin = new Thickness(0, 10, 0, 0)));
        panel.Children.Add(Pair("Minimum pixels", minimum));
        panel.Children.Add(Kit.Row(Kit.Button("Detect regions", DetectAsync)));
        panel.Children.Add(Kit.Muted("Finds alpha islands or flat seams on the preview. Review the result; Undo restores the previous regions.", KitKeys.SizeSmall));
        panel.Children.Add(Kit.Caption("Fit preview (approximate)").With(c => c.Margin = new Thickness(0, 10, 0, 0)));
        panel.Children.Add(Pair("Face width", faceWidth));
        panel.Children.Add(Pair("Face height", faceHeight));
        panel.Children.Add(fitResult);
        panel.Children.Add(Kit.Muted("Aspect and area ranking, not Hammer's exact randomized choice. Alt regions are excluded.", KitKeys.SizeSmall));
        return panel;
    }

    private Control ViewTab()
    {
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(showGrid);
        panel.Children.Add(Pair("Grid style", gridStyle));
        panel.Children.Add(Pair("Grid ink", gridColor));
        panel.Children.Add(Pair("Strength %", gridOpacity));
        panel.Children.Add(Pair("Major interval", gridMajor));
        panel.Children.Add(Kit.Caption("Canvas controls").With(c => c.Margin = new Thickness(0, 10, 0, 0)));
        panel.Children.Add(Kit.Muted("Drag empty space to draw. Drag a region to move it, and its handles to resize it; with several selected, the handles resize them together. Alt-drag draws over existing regions. Shift-click toggles selection; Shift-drag selects a group."));
        panel.Children.Add(Kit.Mono("Wheel: zoom at cursor\nRight / middle drag: pan\nF: fit view    G: grid\nArrows: move 1px\nShift + arrows: move one grid cell\nDelete: remove selection\nCtrl+A: select all    Esc: clear\nCtrl+D: duplicate\nCtrl+Z / Ctrl+Y: undo / redo\nCtrl+S: save", KitKeys.SizeSmall, KitKeys.Text).With(t => t.TextWrapping = TextWrapping.Wrap));
        panel.Children.Add(Kit.Muted("Edits recover automatically from this add-on's local draft. Save writes the actual .rect. Overlapping rectangles are allowed. Existing files are backed up as .bak.", KitKeys.SizeSmall));
        return panel;
    }

    private async Task FirstShownAsync()
    {
        if (loaded)
            return;
        loaded = true;
        if (session.RecoveryError is not null)
            issues.Text = session.RecoveryError;
        if (!File.Exists(session.Draft.Texture))
            return;
        await RunAsync(async token =>
        {
            var preview = await Task.Run(() => TexturePreview.Load(session.Draft.Texture, token), token);
            if (disposed)
                return;
            canvas.SetPreview(preview);
            if (preview.Width != session.Draft.Document.Width || preview.Height != session.Draft.Document.Height)
                session.Edit(session.Draft.Document with { Width = preview.Width, Height = preview.Height });
            canvas.Fit();
        });
    }

    private void Changed(object? sender, EventArgs args) => RefreshDocument();

    private void RefreshDocument()
    {
        refreshing = true;
        var draft = session.Draft;
        var doc = draft.Document;
        sheetWidth.Value = doc.Width;
        sheetHeight.Value = doc.Height;
        grid.Value = draft.Grid;
        snap.IsChecked = draft.Snap;
        format.SelectedIndex = draft.Format == "source2" ? 1 : 0;
        writeFlags.IsChecked = draft.WriteFlags;
        link.IsChecked = draft.LinkMaterial;
        link.IsEnabled = draft.Format == "hammerpp" && File.Exists(draft.Material);
        showGrid.IsChecked = draft.ShowGrid;
        gridStyle.SelectedItem = draft.GridStyle;
        gridColor.SelectedItem = draft.GridColor;
        gridOpacity.Value = draft.GridOpacity;
        gridMajor.Value = draft.GridMajor;
        if (!ReferenceEquals(displayedDocument, doc))
        {
            rows.Clear();
            for (var i = 0; i < doc.Rectangles.Length; i++)
            {
                var r = doc.Rectangles[i];
                rows.Add(new(i, (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), $"{r.X}, {r.Y}", $"{r.Width} x {r.Height}"));
            }
            displayedDocument = doc;
        }
        target.Text = "Save: " + (draft.RectPath.Length == 0 ? "choose a .rect path" : draft.RectPath) + "\nMaterial: " + (draft.Material.Length == 0 ? "none" : draft.Material);
        _ = UpdateReportAsync(draft, ++reportVersion);
        refreshing = false;
        RefreshSelection();
        UpdateFit();
    }

    private async Task UpdateReportAsync(HotspotDraft draft, int version)
    {
        try
        {
            var report = await Task.Run(() => (Issues: string.Join(Environment.NewLine, draft.Document.Validate(draft.Grid)
                    .OrderByDescending(i => i.Message.Contains("times larger", StringComparison.Ordinal)).Select(i => i.Message)
                    .Concat(draft.Document.Losses(draft.Format, draft.WriteFlags)).Take(40)), Coverage: draft.Document.Coverage()), lifetime.Token);
            if (disposed || version != reportVersion)
                return;
            issues.Text = report.Issues.Length == 0 ? "No problems found. Overlapping rectangles are allowed." : report.Issues;
            status.Text = $"{draft.Document.Width} x {draft.Document.Height}px   {draft.Document.Rectangles.Length} regions   {report.Coverage:P0} coverage   {(draft.Dirty ? "Unsaved .rect changes; recovery draft kept" : "Ready")}";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!disposed)
                issues.Text = ex.Message;
        }
    }

    private void RefreshSelection()
    {
        refreshing = true;
        list.SelectedItems?.Clear();
        foreach (var i in canvas.Selection.Order())
            if (i < rows.Count)
                list.SelectedItems?.Add(rows[i]);
        var rects = canvas.Selection.Order().Where(i => i < session.Draft.Document.Rectangles.Length).Select(i => session.Draft.Document.Rectangles[i]).ToArray();
        foreach (var box in fields.Values)
            box.IsEnabled = rects.Length == 1;
        if (rects.Length == 1)
        {
            var r = rects[0];
            foreach (var (key, value) in new[] { ("x", r.X), ("y", r.Y), ("width", r.Width), ("height", r.Height), ("insetX", r.InsetX), ("insetY", r.InsetY) })
                fields[key].Value = Math.Clamp(value, fields[key].Minimum, fields[key].Maximum);
        }
        foreach (var (label, check) in flags)
        {
            check.IsEnabled = rects.Length > 0;
            bool Flag(HotspotRect r) => label switch { "Rotate" => r.Rotate, "Reflect" => r.Reflect, "Alt" => r.Alt, _ => r.Tiling };
            check.IsChecked = rects.Length == 0 || rects.All(r => !Flag(r)) ? false : rects.All(Flag) ? true : null;
        }
        refreshing = false;
    }

    private void ApplyCoordinates()
    {
        if (canvas.Selection.Count != 1)
            return;
        var doc = session.Draft.Document;
        var index = canvas.Selection.First();
        var rects = doc.Rectangles.ToArray();
        int Field(string key) => Value(fields[key]);
        rects[index] = rects[index] with { X = Field("x"), Y = Field("y"), Width = Field("width"), Height = Field("height"), InsetX = Field("insetX"), InsetY = Field("insetY") };
        session.Edit(doc with { Rectangles = rects });
    }

    private void ApplyFlag(string label, CheckBox check)
    {
        if (refreshing || check.IsChecked is not { } value)
            return;
        session.Edit(session.Draft.Document with
        {
            Rectangles = [.. session.Draft.Document.Rectangles.Select((r, i) => !canvas.Selection.Contains(i) ? r : label switch
            {
                "Rotate" => r with { Rotate = value }, "Reflect" => r with { Reflect = value }, "Alt" => r with { Alt = value }, _ => r with { Tiling = value }
            })]
        });
    }

    private void UpdateFit() => fitResult.Text = string.Join(Environment.NewLine, session.Draft.Document.Match(Value(faceWidth), Value(faceHeight))
        .Select((m, i) => $"{(i == 0 ? "Best" : "    ")} #{m.Rectangle + 1}   score {m.Score:F2}{(m.Rotated ? " (rotated)" : "")}"));

    private async Task<bool> DiscardAsync() => !session.Draft.Dirty ||
        await KitDialogs.ConfirmAsync(this, "Open another sheet", "Replace this sheet? Its unsaved changes and recovery draft will be replaced.", "Replace");

    private async Task NewSheetAsync()
    {
        if (!await DiscardAsync())
            return;
        canvas.SelectIndices([]);
        canvas.SetPreview(null);
        session.Replace(session.Draft with { Document = new(Value(sheetWidth), Value(sheetHeight), []), Texture = "", Material = "", RectPath = "", Dirty = false });
        canvas.Fit();
    }

    private async Task PickTextureAsync(bool material)
    {
        var start = addon.Settings.Get("lastDirectory", "");
        var file = material
            ? await KitDialogs.OpenFileAsync(this, "Open a Source 1 material", start, new FileFilter("Source 1 material", "*.vmt"))
            : await KitDialogs.OpenFileAsync(this, "Open a texture", start, TextureFilters);
        if (file is null || !await DiscardAsync())
            return;
        await RunAsync(async token =>
        {
            var loaded = await Task.Run(() =>
            {
                var vmt = material ? file : MaterialFiles.MaterialFor(file) ?? "";
                if (material && MaterialFiles.TextureFor(vmt) is null)
                    throw new InvalidDataException("Could not find this material's base texture.");
                var texture = material ? vmt : file;
                var preview = TexturePreview.Load(texture, token);
                var rect = vmt.Length > 0 ? MaterialFiles.RectFor(vmt) : Path.ChangeExtension(texture, ".rect");
                var doc = File.Exists(rect) ? HotspotFormats.Read(rect, preview.Width, preview.Height) : new HotspotDocument(preview.Width, preview.Height, []);
                return (preview, texture, vmt, rect, doc);
            }, token);
            if (disposed)
                return;
            canvas.SelectIndices([]);
            canvas.SetPreview(loaded.preview);
            session.Replace(session.Draft with
            {
                Document = loaded.doc, Texture = loaded.texture, Material = loaded.vmt, RectPath = loaded.rect,
                Format = loaded.doc.SourceFormat == "source2" ? "source2" : "hammerpp", Dirty = false, LinkMaterial = loaded.vmt.Length > 0
            });
            canvas.Fit();
            await addon.Settings.SetAsync("lastDirectory", Path.GetDirectoryName(file)!);
        });
    }

    private async Task PickRectAsync()
    {
        var file = await KitDialogs.OpenFileAsync(this, "Open a hotspot sheet", addon.Settings.Get("lastDirectory", ""), new FileFilter("Hotspot sheets", "*.rect", "*.json"));
        if (file is null || !await DiscardAsync())
            return;
        var width = Value(sheetWidth);
        var height = Value(sheetHeight);
        await RunAsync(async token =>
        {
            var doc = await Task.Run(() => HotspotFormats.Read(file, width, height), token);
            if (disposed)
                return;
            canvas.SelectIndices([]);
            var dimensionsChanged = doc.Width != session.Draft.Document.Width || doc.Height != session.Draft.Document.Height;
            if (dimensionsChanged)
                canvas.SetPreview(null);
            session.Replace(session.Draft with
            {
                Document = doc, RectPath = Path.ChangeExtension(file, ".rect"), Texture = dimensionsChanged ? "" : session.Draft.Texture,
                Format = doc.SourceFormat == "source2" ? "source2" : "hammerpp", Dirty = Path.GetExtension(file).Equals(".json", StringComparison.OrdinalIgnoreCase)
            });
            canvas.Fit();
            await addon.Settings.SetAsync("lastDirectory", Path.GetDirectoryName(file)!);
        });
    }

    private void ResizeSheet(bool scale = false)
    {
        var doc = session.Draft.Document;
        var width = Value(sheetWidth);
        var height = Value(sheetHeight);
        int X(long n) => (int)Math.Round((double)n * width / doc.Width);
        int Y(long n) => (int)Math.Round((double)n * height / doc.Height);
        var rects = scale ? [.. doc.Rectangles.Select(r => r with { X = X(r.X), Y = Y(r.Y), Width = X(r.Right) - X(r.X), Height = Y(r.Bottom) - Y(r.Y), InsetX = X(r.InsetX), InsetY = Y(r.InsetY) })] : doc.Rectangles;
        session.Edit(doc with { Width = width, Height = height, Rectangles = rects });
        canvas.Fit();
    }

    private Task ApplyLayoutAsync(string kind)
    {
        var doc = session.Draft.Document;
        var rects = kind switch
        {
            "124" => HotspotDocument.Trim(doc.Width, doc.Height, [1, 2, 4]),
            "1248" => HotspotDocument.Trim(doc.Width, doc.Height, [1, 2, 4, 8]),
            "24" => HotspotDocument.Trim(doc.Width, doc.Height, [2, 4], true),
            _ => HotspotDocument.Grid(doc.Width, doc.Height, Value(columns), Value(rowCount))
        };
        canvas.SelectIndices([]);
        session.Edit(doc with { Rectangles = rects });
        return Task.CompletedTask;
    }

    private async Task DetectAsync()
    {
        var draft = session.Draft;
        if (!File.Exists(draft.Texture))
        {
            issues.Text = "Open a texture before detecting regions.";
            return;
        }
        var min = Value(minimum);
        await RunAsync(async token =>
        {
            var rects = await Task.Run(() =>
            {
                var preview = TexturePreview.Load(draft.Texture, token);
                if (preview.Width != draft.Document.Width || preview.Height != draft.Document.Height)
                    throw new InvalidDataException("Restore the texture's original dimensions before detecting regions.");
                return RegionDetection.Detect(preview, min, draft.Snap ? draft.Grid : 0, token);
            }, token);
            if (disposed)
                return;
            if (rects.Length == 0)
            {
                issues.Text = "No regions detected. Try a smaller minimum size.";
                return;
            }
            canvas.SelectIndices([]);
            session.Edit(draft.Document with { Rectangles = rects });
        });
    }

    private async Task SaveAsync(bool choosePath)
    {
        if (busy)
            return;
        var draft = session.Draft;
        var path = draft.RectPath;
        if (choosePath || string.IsNullOrWhiteSpace(path))
        {
            var chosen = await KitDialogs.SaveFileAsync(this, "Save the rectangle map", path.Length > 0 ? path : Path.Combine(addon.Settings.Get("lastDirectory", ""), "sheet.rect"),
                "rect", new FileFilter("Hotspot rectangle map", "*.rect"));
            if (chosen is null)
                return;
            path = chosen;
        }
        var losses = draft.Document.Losses(draft.Format, draft.WriteFlags);
        if (losses.Length > 0 && !await KitDialogs.ConfirmAsync(this, "Format differences", string.Join(Environment.NewLine, losses) + "\n\nSave this format? The recovery draft keeps all flags.", "Save"))
            return;
        var output = path;
        await RunAsync(async token =>
        {
            await Task.Run(async () =>
            {
                var text = HotspotFormats.Write(draft.Document, draft.Format, draft.WriteFlags);
                if (draft.Format == "source2" && File.Exists(draft.Material) && Path.GetFullPath(MaterialFiles.RectFor(draft.Material)).Equals(Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Save the Source 2 export to a different path. This .rect is linked to a Source 1 material that requires Hammer++ format.");
                var materialText = draft.LinkMaterial && draft.Format == "hammerpp" ? MaterialFiles.LinkText(draft.Material, output) : null;
                await HotspotFormats.SaveAsync(output, text, true, token);
                if (materialText is not null)
                    await HotspotFormats.SaveAsync(draft.Material, materialText, true, token);
            }, token);
            if (disposed)
                return;
            session.Update(d => d with { RectPath = output, Dirty = false });
            addon.Host.Log.Write(LogLevel.Info, "hotspot", $"Saved {draft.Document.Rectangles.Length} rectangles to {output}");
        });
    }

    private async Task RunAsync(Func<CancellationToken, Task> work)
    {
        if (busy)
            return;
        busy = true;
        IsEnabled = false;
        Cursor = new Cursor(StandardCursorType.Wait);
        try
        {
            await work(lifetime.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            addon.Host.Log.Write(LogLevel.Error, "hotspot", ex.Message);
            if (!disposed)
                await KitDialogs.ShowErrorAsync(this, ex);
        }
        finally
        {
            if (!disposed)
            {
                busy = false;
                IsEnabled = true;
                Cursor = Cursor.Default;
                canvas.Focus();
            }
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        session.Changed -= Changed;
        canvas.Release();
        lifetime.Cancel();
        lifetime.Dispose();
    }
}
