using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PortingKit.Desktop;

namespace PortingKit.Addons.Hotspot;

/// <summary>Draws the sheet, its texture and its rectangles, and edits them with the pointer and keyboard.</summary>
/// <remarks>Drag empty space to draw, drag a rectangle to move the selection, and drag a handle to resize. With several
/// rectangles selected the handles sit on one frame around all of them, and every selected rectangle keeps its place
/// inside that frame while it resizes. Alt draws over existing rectangles, Shift toggles and box-selects, the wheel
/// zooms at the pointer and a right or middle drag pans.</remarks>
internal sealed class HotspotCanvas : Control
{
    private static readonly Color[] Palette = [Colors.Cyan, Colors.Orange, Colors.LimeGreen, Colors.HotPink, Colors.Yellow, Colors.DodgerBlue, Colors.Violet, Colors.SpringGreen];
    private static readonly Typeface LabelFace = new("Segoe UI", FontStyle.Normal, FontWeight.Bold);
    private readonly HotspotSession session;
    private WriteableBitmap? bitmap;
    private double zoom = 0.5;
    private bool fitted = true;
    private Point origin = new(20, 20);
    private Point down;
    private Point downTexture;
    private Point panOrigin;
    private HotspotRect[]? before;
    private HotspotRect[]? working;
    private string drag = "";
    private int handle = -1;
    private HotspotRect? box;

    public HotspotCanvas(HotspotSession session)
    {
        this.session = session;
        Focusable = true;
        ClipToBounds = true;
        session.Changed += SessionChanged;
    }

    public HashSet<int> Selection { get; } = [];
    public event EventHandler? SelectionChanged;
    public event EventHandler? SaveRequested;
    public event Action<string>? PointerMovedText;
    public bool DrawMode { get; set; }
    public bool HasPreview => bitmap is not null;

    private void SessionChanged(object? sender, EventArgs args)
    {
        Selection.RemoveWhere(i => i >= session.Draft.Document.Rectangles.Length);
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Kit.AppearanceChanged += AppearanceChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Kit.AppearanceChanged -= AppearanceChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void AppearanceChanged(object? sender, EventArgs args) => InvalidateVisual();

    /// <summary>Shows a decoded preview, or clears it with null.</summary>
    public void SetPreview(TexturePreview? value)
    {
        bitmap?.Dispose();
        bitmap = value is null ? null : ToBitmap(value);
        InvalidateVisual();
    }

    private static WriteableBitmap ToBitmap(TexturePreview preview)
    {
        var result = new WriteableBitmap(new PixelSize(preview.PixelWidth, preview.PixelHeight), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using var locked = result.Lock();
        for (var y = 0; y < preview.PixelHeight; y++)
            Marshal.Copy(preview.Pixels, y * preview.PixelWidth, locked.Address + y * locked.RowBytes, preview.PixelWidth);
        return result;
    }

    public void Fit()
    {
        fitted = true;
        var doc = session.Draft.Document;
        var size = Bounds.Size;
        zoom = Math.Clamp(Math.Min(Math.Max(1, size.Width - 40) / doc.Width, Math.Max(1, size.Height - 40) / doc.Height), 0.005, 32);
        origin = new((size.Width - doc.Width * zoom) / 2, (size.Height - doc.Height * zoom) / 2);
        InvalidateVisual();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (fitted)
            Fit();
    }

    private Point ToTexture(Point point) => new((point.X - origin.X) / zoom, (point.Y - origin.Y) / zoom);
    private Rect ToScreen(HotspotRect r) => new(origin.X + r.X * zoom, origin.Y + r.Y * zoom, r.Width * zoom, r.Height * zoom);
    private int Snap(double value) => session.Draft.Snap ? (int)Math.Round(value / session.Draft.Grid) * session.Draft.Grid : (int)Math.Round(value);

    public override void Render(DrawingContext context)
    {
        var p = Kit.Palette;
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(new SolidColorBrush(p.Sidebar), bounds);
        var doc = session.Draft.Document;
        var area = new Rect(origin.X, origin.Y, doc.Width * zoom, doc.Height * zoom);
        using (context.PushClip(area))
        {
            context.FillRectangle(new SolidColorBrush(p.Surface), area);
            if (bitmap is not null)
                using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = zoom >= 1 ? BitmapInterpolationMode.None : BitmapInterpolationMode.HighQuality }))
                    context.DrawImage(bitmap, new Rect(bitmap.Size), area);
            DrawGrid(context, doc, bounds);
            var rects = working ?? doc.Rectangles;
            for (var i = 0; i < rects.Length; i++)
            {
                var rectangle = ToScreen(rects[i]);
                if (!rectangle.Intersects(bounds) || rectangle.Width < 0 || rectangle.Height < 0)
                    continue;
                var color = Palette[i % Palette.Length];
                var selected = Selection.Contains(i);
                if (selected)
                    context.FillRectangle(new SolidColorBrush(color, 40 / 255.0), rectangle);
                context.DrawRectangle(new Pen(new SolidColorBrush(Colors.Black, 180 / 255.0), selected ? 4 : 3), rectangle);
                context.DrawRectangle(new Pen(new SolidColorBrush(color), selected ? 2 : 1), rectangle);
                if (rectangle.Width > 24 && rectangle.Height > 18)
                {
                    var label = new FormattedText((i + 1).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, LabelFace, 11.5, new SolidColorBrush(color));
                    context.FillRectangle(new SolidColorBrush(Color.FromRgb(25, 25, 25)), new Rect(rectangle.X + 3, rectangle.Y + 2, label.Width + 4, label.Height));
                    context.DrawText(label, new Point(rectangle.X + 5, rectangle.Y + 2));
                }
                if (selected && Selection.Count == 1)
                    foreach (var point in Handles(rectangle))
                        context.FillRectangle(new SolidColorBrush(color), new Rect(point.X - 4, point.Y - 4, 8, 8));
            }
            if (Selection.Count > 1 && SelectionBounds(rects) is { } group)
            {
                var frame = ToScreen(group);
                context.DrawRectangle(new Pen(Brushes.White, 1, DashStyle.Dot), frame);
                foreach (var point in Handles(frame))
                    context.DrawRectangle(Brushes.White, new Pen(Brushes.Black), new Rect(point.X - 4, point.Y - 4, 8, 8));
            }
            if (box is not null)
                context.DrawRectangle(new Pen(Brushes.White, 2, DashStyle.Dash), ToScreen(box));
        }
        context.DrawRectangle(new Pen(new SolidColorBrush(IsFocused ? p.Accent : p.Border)), bounds.Deflate(0.5));
        if (bitmap is null && doc.Rectangles.Length == 0)
        {
            var hint = new FormattedText("Open a texture or material, or draw on this blank sheet.", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(Kit.Appearance.FontFamily), 14 * Kit.Scale, new SolidColorBrush(p.Text)) { MaxTextWidth = Math.Max(10, bounds.Width - 40) };
            context.DrawText(hint, new Point(20, 20));
        }
    }

    private void DrawGrid(DrawingContext context, HotspotDocument doc, Rect bounds)
    {
        var settings = session.Draft;
        if (!settings.ShowGrid)
            return;
        var step = settings.Grid;
        while (step * zoom < 12)
            step *= 2;
        var color = Color.TryParse(settings.GridColor, out var parsed) ? parsed : Colors.White;
        var minor = new Pen(new SolidColorBrush(color, settings.GridOpacity / 100.0));
        var major = new Pen(new SolidColorBrush(color, Math.Min(255, settings.GridOpacity * 4) / 255.0));
        var left = Math.Max(0, (int)Math.Floor(-origin.X / zoom / step) * step);
        var top = Math.Max(0, (int)Math.Floor(-origin.Y / zoom / step) * step);
        var right = Math.Min(doc.Width, (int)Math.Ceiling((bounds.Width - origin.X) / zoom));
        var bottom = Math.Min(doc.Height, (int)Math.Ceiling((bounds.Height - origin.Y) / zoom));
        for (var x = left; x <= right; x += step)
        {
            var sx = origin.X + x * zoom;
            if (settings.GridStyle == "Lines")
                context.DrawLine(x / step % settings.GridMajor == 0 ? major : minor, new Point(sx, origin.Y), new Point(sx, origin.Y + doc.Height * zoom));
            else
                for (var y = top; y <= bottom; y += step)
                {
                    var sy = origin.Y + y * zoom;
                    var pen = x / step % settings.GridMajor == 0 && y / step % settings.GridMajor == 0 ? major : minor;
                    var radius = settings.GridStyle == "Crosses" ? 3 : 1;
                    context.DrawLine(pen, new Point(sx - radius, sy), new Point(sx + radius, sy));
                    context.DrawLine(pen, new Point(sx, sy - radius), new Point(sx, sy + radius));
                }
        }
        if (settings.GridStyle == "Lines")
            for (var y = top; y <= bottom; y += step)
                context.DrawLine(y / step % settings.GridMajor == 0 ? major : minor, new Point(origin.X, origin.Y + y * zoom), new Point(origin.X + doc.Width * zoom, origin.Y + y * zoom));
    }

    /// <summary>The smallest rectangle around every selected rectangle, or null when nothing valid is selected.</summary>
    private HotspotRect? SelectionBounds(HotspotRect[] rects)
    {
        var selected = Selection.Where(i => i < rects.Length).Select(i => rects[i]).ToArray();
        if (selected.Length == 0)
            return null;
        var x = selected.Min(r => r.X);
        var y = selected.Min(r => r.Y);
        return new(x, y, (int)(selected.Max(r => r.Right) - x), (int)(selected.Max(r => r.Bottom) - y));
    }

    private static Point[] Handles(Rect r) => [new(r.Left, r.Top), new(r.Left + r.Width / 2, r.Top), new(r.Right, r.Top),
        new(r.Right, r.Top + r.Height / 2), new(r.Right, r.Bottom), new(r.Left + r.Width / 2, r.Bottom), new(r.Left, r.Bottom), new(r.Left, r.Top + r.Height / 2)];

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (drag.Length != 0)
            return;
        var point = e.GetCurrentPoint(this);
        var properties = point.Properties;
        if (properties.IsMiddleButtonPressed && e.ClickCount == 2)
        {
            Fit();
            return;
        }
        down = point.Position;
        downTexture = ToTexture(down);
        panOrigin = origin;
        if (properties.IsRightButtonPressed || properties.IsMiddleButtonPressed)
        {
            drag = "pan";
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }
        if (!properties.IsLeftButtonPressed)
            return;
        var doc = session.Draft.Document;
        if (downTexture.X < 0 || downTexture.Y < 0 || downTexture.X > doc.Width || downTexture.Y > doc.Height)
            return;
        before = doc.Rectangles;
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var forceDraw = DrawMode || e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        handle = -1;
        if (!forceDraw && SelectionBounds(before) is { } bounds)
        {
            var handles = Handles(ToScreen(bounds));
            handle = Array.FindIndex(handles, h => Math.Abs(h.X - down.X) <= 7 && Math.Abs(h.Y - down.Y) <= 7);
        }
        var hit = forceDraw ? -1 : Enumerable.Range(0, before.Length)
            .Where(i => downTexture.X >= before[i].X && downTexture.X <= before[i].Right && downTexture.Y >= before[i].Y && downTexture.Y <= before[i].Bottom)
            .OrderBy(i => (long)before[i].Width * before[i].Height).ThenByDescending(i => i).DefaultIfEmpty(-1).First();
        if (handle >= 0)
            drag = "resize";
        else if (hit >= 0)
        {
            if (shift)
            {
                if (!Selection.Add(hit))
                    Selection.Remove(hit);
                before = null;
                SelectionChanged?.Invoke(this, EventArgs.Empty);
                InvalidateVisual();
                e.Handled = true;
                return;
            }
            if (!Selection.Contains(hit))
            {
                Selection.Clear();
                Selection.Add(hit);
            }
            drag = "move";
        }
        else
        {
            if (!shift)
                Selection.Clear();
            drag = shift ? "select" : "draw";
        }
        e.Pointer.Capture(this);
        e.Handled = true;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var position = e.GetPosition(this);
        var point = ToTexture(position);
        PointerMovedText?.Invoke($"{(int)point.X}, {(int)point.Y}px   {zoom:P0}");
        if (drag == "")
            return;
        if (drag == "pan")
        {
            fitted = false;
            origin = new(panOrigin.X + position.X - down.X, panOrigin.Y + position.Y - down.Y);
            InvalidateVisual();
            return;
        }
        var doc = session.Draft.Document;
        if (before is null)
            return;
        if (drag is "draw" or "select")
        {
            var x = Math.Clamp(Snap(downTexture.X), 0, doc.Width);
            var y = Math.Clamp(Snap(downTexture.Y), 0, doc.Height);
            var right = Math.Clamp(Snap(point.X), 0, doc.Width);
            var bottom = Math.Clamp(Snap(point.Y), 0, doc.Height);
            box = new(Math.Min(x, right), Math.Min(y, bottom), Math.Abs(right - x), Math.Abs(bottom - y));
        }
        if (drag == "move")
        {
            var selected = Selection.Where(i => i < before.Length).Select(i => before[i]).ToArray();
            if (selected.Length == 0 || selected.Any(r => r.X < 0 || r.Y < 0 || r.Right > doc.Width || r.Bottom > doc.Height))
                return;
            var dx = Math.Clamp(Snap(point.X - downTexture.X), -selected.Min(r => r.X), doc.Width - (int)selected.Max(r => r.Right));
            var dy = Math.Clamp(Snap(point.Y - downTexture.Y), -selected.Min(r => r.Y), doc.Height - (int)selected.Max(r => r.Bottom));
            working = [.. before.Select((r, i) => Selection.Contains(i) ? r with { X = r.X + dx, Y = r.Y + dy } : r)];
        }
        if (drag == "resize")
            working = Resized(before, doc, point) ?? working;
        InvalidateVisual();
    }

    /// <summary>Moves the dragged handle of the selection frame and maps every selected rectangle into the new frame.</summary>
    private HotspotRect[]? Resized(HotspotRect[] rects, HotspotDocument doc, Point point)
    {
        if (SelectionBounds(rects) is not { } r || r.X < 0 || r.Y < 0 || r.Right > doc.Width || r.Bottom > doc.Height || r.Width <= 0 || r.Height <= 0)
            return null;
        var x = r.X;
        var y = r.Y;
        var right = (int)r.Right;
        var bottom = (int)r.Bottom;
        if (handle is 0 or 6 or 7) x = Math.Clamp(Snap(point.X), 0, right - 1);
        if (handle is 0 or 1 or 2) y = Math.Clamp(Snap(point.Y), 0, bottom - 1);
        if (handle is 2 or 3 or 4) right = Math.Clamp(Snap(point.X), x + 1, doc.Width);
        if (handle is 4 or 5 or 6) bottom = Math.Clamp(Snap(point.Y), y + 1, doc.Height);
        int MapX(long edge) => Math.Clamp(Snap(x + (edge - r.X) * (double)(right - x) / r.Width), 0, doc.Width);
        int MapY(long edge) => Math.Clamp(Snap(y + (edge - r.Y) * (double)(bottom - y) / r.Height), 0, doc.Height);
        return [.. rects.Select((s, i) =>
        {
            if (!Selection.Contains(i))
                return s;
            var left = Math.Min(MapX(s.X), doc.Width - 1);
            var top = Math.Min(MapY(s.Y), doc.Height - 1);
            return s with { X = left, Y = top, Width = Math.Max(1, MapX(s.Right) - left), Height = Math.Max(1, MapY(s.Bottom) - top) };
        })];
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (drag == "")
            return;
        var doc = session.Draft.Document;
        if (drag == "draw" && box is { Width: > 0, Height: > 0 } && doc.Rectangles.Length < HotspotDocument.MaxRectangles)
        {
            working = [.. doc.Rectangles, box];
            Selection.Clear();
            Selection.Add(working.Length - 1);
        }
        if (drag == "select" && box is not null)
            for (var i = 0; i < doc.Rectangles.Length; i++)
            {
                var r = doc.Rectangles[i];
                if (r.X >= box.X && r.Y >= box.Y && r.Right <= box.Right && r.Bottom <= box.Bottom)
                    Selection.Add(i);
            }
        var result = working;
        ResetDrag();
        e.Pointer.Capture(null);
        if (result is not null)
            session.Edit(doc with { Rectangles = result });
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (drag == "")
            return;
        ResetDrag();
        InvalidateVisual();
    }

    private void ResetDrag()
    {
        drag = "";
        before = null;
        working = null;
        box = null;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (drag.Length != 0)
            return;
        fitted = false;
        var position = e.GetPosition(this);
        var at = ToTexture(position);
        zoom = Math.Clamp(zoom * Math.Pow(1.15, e.Delta.Y), 0.005, 32);
        origin = new(position.X - at.X * zoom, position.Y - at.Y * zoom);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnGotFocus(GotFocusEventArgs e)
    {
        base.OnGotFocus(e);
        InvalidateVisual();
    }

    protected override void OnLostFocus(Avalonia.Interactivity.RoutedEventArgs e)
    {
        base.OnLostFocus(e);
        InvalidateVisual();
    }

    public void SelectIndices(IEnumerable<int> indices)
    {
        Selection.Clear();
        foreach (var i in indices)
            if (i >= 0 && i < session.Draft.Document.Rectangles.Length)
                Selection.Add(i);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    public void DeleteSelected()
    {
        var rects = session.Draft.Document.Rectangles.Where((_, i) => !Selection.Contains(i)).ToArray();
        Selection.Clear();
        session.Edit(session.Draft.Document with { Rectangles = rects });
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void DuplicateSelected()
    {
        var doc = session.Draft.Document;
        if (doc.Rectangles.Length + Selection.Count > HotspotDocument.MaxRectangles)
            return;
        var copies = Selection.Order().Select(i => (doc.Rectangles[i] with { X = doc.Rectangles[i].X + session.Draft.Grid, Y = doc.Rectangles[i].Y + session.Draft.Grid }).Clamp(doc.Width, doc.Height)).ToArray();
        SelectIndices([]);
        session.Edit(doc with { Rectangles = [.. doc.Rectangles, .. copies] });
        SelectIndices(Enumerable.Range(doc.Rectangles.Length, copies.Length));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var doc = session.Draft.Document;
        var control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (e.Key == Key.Escape) { ResetDrag(); SelectIndices([]); }
        else if (control && e.Key == Key.A) SelectIndices(Enumerable.Range(0, doc.Rectangles.Length));
        else if (control && e.Key == Key.S) SaveRequested?.Invoke(this, EventArgs.Empty);
        else if (control && e.Key == Key.D) DuplicateSelected();
        else if (control && e.Key is Key.Z or Key.Y) session.Undo(e.Key == Key.Y || shift);
        else if (e.Key is Key.Delete or Key.Back) DeleteSelected();
        else if (e.Key == Key.F && !control) Fit();
        else if (e.Key == Key.G && !control) session.Update(d => d with { ShowGrid = !d.ShowGrid });
        else if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down) Nudge(e.Key, shift ? session.Draft.Grid : 1);
        else
        {
            base.OnKeyDown(e);
            return;
        }
        e.Handled = true;
    }

    private void Nudge(Key key, int step)
    {
        var doc = session.Draft.Document;
        var dx = key == Key.Left ? -step : key == Key.Right ? step : 0;
        var dy = key == Key.Up ? -step : key == Key.Down ? step : 0;
        var selected = Selection.Where(i => i < doc.Rectangles.Length).Select(i => doc.Rectangles[i]).ToArray();
        if (selected.Length == 0 || !selected.All(r => r.X >= 0 && r.Y >= 0 && r.Right <= doc.Width && r.Bottom <= doc.Height))
            return;
        dx = Math.Clamp(dx, -selected.Min(r => r.X), doc.Width - (int)selected.Max(r => r.Right));
        dy = Math.Clamp(dy, -selected.Min(r => r.Y), doc.Height - (int)selected.Max(r => r.Bottom));
        session.Edit(doc with { Rectangles = [.. doc.Rectangles.Select((r, i) => Selection.Contains(i) ? r with { X = r.X + dx, Y = r.Y + dy } : r)] });
    }

    /// <summary>Releases the decoded preview and stops following the session.</summary>
    public void Release()
    {
        session.Changed -= SessionChanged;
        bitmap?.Dispose();
        bitmap = null;
    }
}
