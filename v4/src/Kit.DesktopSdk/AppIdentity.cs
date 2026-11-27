using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace PortingKit.Desktop;

/// <summary>Defines the Source Backport identity and its code-drawn direction mark.</summary>
public static class AppIdentity
{
    public const string Name = "Source Backport";
    public const string Purpose = "Source 2 → Source 1";
    public const string Description = "Source 2 to Source 1 asset porting";

    /// <summary>Draws the mark: two offset engine-number blocks joined by a return arrow, on a 48-unit grid.</summary>
    public static void DrawMark(DrawingContext context, Rect bounds, ThemePalette palette)
    {
        var scale = Math.Min(bounds.Width, bounds.Height) / 48;
        using var push = context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(bounds.X, bounds.Y));
        var accent = new SolidColorBrush(palette.Accent);
        var pen = new Pen(accent, 2);
        context.DrawRectangle(null, pen, new Rect(25, 2, 21, 21));
        context.DrawRectangle(accent, null, new Rect(1, 25, 23, 22));
        Digit(context, "2", new Rect(24, 1, 23, 23), accent);
        Digit(context, "1", new Rect(1, 25, 23, 22), new SolidColorBrush(palette.OnAccent));
        var arrow = new StreamGeometry();
        using (var path = arrow.Open())
        {
            path.BeginFigure(new Point(21, 12), false);
            path.LineTo(new Point(11, 12));
            path.LineTo(new Point(11, 20));
            path.EndFigure(false);
            path.BeginFigure(new Point(7, 16), false);
            path.LineTo(new Point(11, 20));
            path.LineTo(new Point(15, 16));
            path.EndFigure(false);
        }
        context.DrawGeometry(null, pen, arrow);
    }

    private static void Digit(DrawingContext context, string digit, Rect box, IBrush brush)
    {
        var text = new FormattedText(digit, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI", FontStyle.Normal, FontWeight.Bold), 14, brush);
        context.DrawText(text, new Point(box.X + (box.Width - text.Width) / 2, box.Y + (box.Height - text.Height) / 2));
    }

    /// <summary>Renders the mark in the current palette for the window and taskbar.</summary>
    public static WindowIcon CreateIcon()
    {
        var bitmap = new RenderTargetBitmap(new PixelSize(64, 64));
        using (var context = bitmap.CreateDrawingContext())
            DrawMark(context, new Rect(4, 4, 56, 56), Kit.Palette);
        return new WindowIcon(bitmap);
    }
}

/// <summary>The mark as a control, redrawn when the palette changes.</summary>
public sealed class BrandMark : Control
{
    public BrandMark() => Width = Height = 40;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Kit.AppearanceChanged += Repaint;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Kit.AppearanceChanged -= Repaint;
        base.OnDetachedFromVisualTree(e);
    }

    private void Repaint(object? sender, EventArgs e) => InvalidateVisual();

    public override void Render(DrawingContext context) => AppIdentity.DrawMark(context, new Rect(Bounds.Size), Kit.Palette);
}
