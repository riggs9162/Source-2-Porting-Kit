using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PortingKit.Core;

namespace PortingKit.Desktop;

/// <summary>Formats job facts the same way across the job list, the detail pane and the activity bar.</summary>
internal static class JobText
{
    public static Color Tone(JobStatus status) => status switch
    {
        JobStatus.Succeeded => Kit.Palette.Success,
        JobStatus.Failed or JobStatus.Interrupted => Kit.Palette.Error,
        JobStatus.Running or JobStatus.Cancelling => Kit.Palette.Accent,
        _ => Kit.Palette.Muted
    };

    public static string When(DateTimeOffset time)
    {
        var local = time.ToLocalTime();
        return local.Date == DateTime.Today ? local.ToString("HH:mm") : local.ToString("MMM d, HH:mm");
    }

    public static string Duration(JobSnapshot job)
    {
        if (job.Started is not { } started)
            return "";
        var span = (job.Finished ?? DateTimeOffset.Now) - started;
        if (span.TotalHours >= 1)
            return $"{(int)span.TotalHours}h {span.Minutes:00}m";
        return span.TotalMinutes >= 1 ? $"{(int)span.TotalMinutes}m {span.Seconds:00}s" : $"{Math.Max(0, (int)span.TotalSeconds)}s";
    }

    /// <summary>The first required path the job was given, which names what it worked on.</summary>
    public static string? Subject(JobSnapshot job, IReadOnlyDictionary<string, ToolDefinition> tools)
    {
        if (!tools.TryGetValue(job.ToolId, out var tool))
            return null;
        foreach (var parameter in tool.Parameters.Where(item => item.Required))
        {
            if (!job.Arguments.TryGetValue(parameter.Key, out var value) || value.Length == 0)
                continue;
            var first = value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
            var lines = value.Count(character => character == '\n') + 1;
            var name = Path.GetFileName(first.TrimEnd('/', '\\'));
            if (name.Length == 0)
                name = first;
            return lines > 1 ? $"{name} +{lines - 1}" : name;
        }
        return null;
    }

    /// <summary>The folder that best holds a job's results.</summary>
    public static string OutputFolder(JobSnapshot job, string stateDirectory)
    {
        var artifacts = job.Result?.Artifacts ?? [];
        if (artifacts.FirstOrDefault(item => item.Kind == "directory") is { } folder)
            return folder.Path;
        return artifacts.Count > 0 && Path.GetDirectoryName(artifacts[0].Path) is { } parent
            ? parent : Path.Combine(stateDirectory, "jobs", job.Id.ToString("N"));
    }
}

/// <summary>A minimal change-notifying base for list rows that update in place.</summary>
internal abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return;
        field = value;
        PropertyChanged?.Invoke(this, new(name));
    }
}

/// <summary>One job row. Polling replaces its snapshot, and only the changed texts repaint.</summary>
internal sealed class JobItem(JobSnapshot job, string subject) : Observable
{
    private string name = job.Name;
    private string subject = subject;
    private string status = job.Status.ToString();
    private string note = "";
    private string when = JobText.When(job.Created);
    private IBrush tone = Brushes.Gray;
    private double progress;
    private bool showProgress;

    public JobSnapshot Job { get; private set; } = job;
    public Guid Id => Job.Id;
    public string Name { get => name; private set => Set(ref name, value); }
    public string Subject { get => subject; private set => Set(ref subject, value); }
    public string Status { get => status; private set => Set(ref status, value); }
    public string Note { get => note; private set => Set(ref note, value); }
    public string When { get => when; private set => Set(ref when, value); }
    public IBrush Tone { get => tone; private set => Set(ref tone, value); }
    public double Progress { get => progress; private set => Set(ref progress, value); }
    public bool ShowProgress { get => showProgress; private set => Set(ref showProgress, value); }

    public void Update(JobSnapshot snapshot, string subjectText)
    {
        Job = snapshot;
        var active = JobQueue.IsActive(snapshot.Status);
        Name = snapshot.Name;
        Subject = subjectText;
        Status = snapshot.Status.ToString();
        Note = active ? snapshot.Progress.Message : JobText.Duration(snapshot);
        When = JobText.When(snapshot.Created);
        if (Tone is not SolidColorBrush brush || brush.Color != JobText.Tone(snapshot.Status))
            Tone = new SolidColorBrush(JobText.Tone(snapshot.Status));
        ShowProgress = active && snapshot.Progress.Fraction is not null;
        Progress = (snapshot.Progress.Fraction ?? 0) * 100;
    }
}

/// <summary>One displayed log row; multi-line messages become continued rows without a timestamp.</summary>
internal sealed record LogLine(DateTimeOffset? Time, LogLevel Level, string Text, bool Continued)
{
    public string Clock => Time is { } time ? $"{time.ToLocalTime():HH:mm:ss}" : "";

    public string Tag => Time is null ? "" : Level switch
    {
        LogLevel.Error => "FAIL",
        LogLevel.Warning => "WARN",
        LogLevel.Success => "DONE",
        LogLevel.Debug => "DBUG",
        _ => "INFO"
    };

    public IBrush Tone => new SolidColorBrush(Level switch
    {
        LogLevel.Error => Kit.Palette.Error,
        LogLevel.Warning => Kit.Palette.Accent,
        LogLevel.Success => Kit.Palette.Success,
        LogLevel.Debug => Kit.Palette.Muted,
        _ => Kit.Palette.Text
    });

    public override string ToString() => Time is { } time ? $"{time.ToLocalTime():HH:mm:ss} [{Level}] {Text}" : Text;

    /// <summary>The log entries written by or for one job.</summary>
    public static List<LogLine> For(JobSnapshot job, ILog log)
    {
        var tag = job.Id.ToString("N")[..8];
        var from = job.Started ?? job.Created;
        var until = (job.Finished ?? DateTimeOffset.Now).AddSeconds(1);
        var lines = new List<LogLine>();
        foreach (var entry in log.Tail(500).Where(entry => entry.Source == tag || entry.Source == job.ToolId && entry.Time >= from && entry.Time <= until))
        {
            var parts = entry.Message.Replace("\t", "    ").ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
            for (var index = 0; index < parts.Length; index++)
                lines.Add(new(index == 0 ? entry.Time : null, entry.Level, parts[index], index > 0));
        }
        if (lines.Count == 0)
            lines.Add(new(null, LogLevel.Debug, JobQueue.IsActive(job.Status) ? "Nothing logged yet." : "Older logs are in the logs folder.", false));
        return lines;
    }
}

/// <summary>A flat progress line. Work with no known fraction shows a still hatch rather than an animation.</summary>
internal sealed class ProgressLine : Control
{
    private double? fraction;

    public ProgressLine() => Height = 4;

    public double? Fraction
    {
        get => fraction;
        set
        {
            if (fraction == value)
                return;
            fraction = value;
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        var p = Kit.Palette;
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(new SolidColorBrush(p.Raised), bounds);
        if (fraction is { } known)
        {
            context.FillRectangle(new SolidColorBrush(p.Accent), new Rect(0, 0, bounds.Width * Math.Clamp(known, 0, 1), bounds.Height));
            return;
        }
        var pen = new Pen(new SolidColorBrush(ThemePalette.Blend(p.Raised, p.Accent, 0.55)), 1.5);
        using var clip = context.PushClip(bounds);
        for (var x = -bounds.Height; x < bounds.Width + bounds.Height; x += 7)
            context.DrawLine(pen, new Point(x, bounds.Height), new Point(x + bounds.Height, 0));
    }
}

/// <summary>Names a job's status in text and color, so color never carries the meaning alone.</summary>
internal sealed class StatusBadge : Border
{
    private readonly TextBlock text = new() { FontWeight = FontWeight.Bold, LetterSpacing = 0.6 };

    public StatusBadge()
    {
        Padding = new Thickness(9, 3);
        BorderThickness = new Thickness(1);
        VerticalAlignment = VerticalAlignment.Center;
        HorizontalAlignment = HorizontalAlignment.Left;
        text.Bind(TextBlock.FontSizeProperty, KitKeys.SizeSmall);
        Child = text;
    }

    public void Show(JobStatus status)
    {
        var tone = JobText.Tone(status);
        text.Text = status.ToString().ToUpperInvariant();
        text.Foreground = new SolidColorBrush(tone);
        Background = new SolidColorBrush(ThemePalette.Blend(Kit.Palette.Surface, tone, 0.14));
        BorderBrush = new SolidColorBrush(ThemePalette.Blend(Kit.Palette.Surface, tone, 0.55));
    }
}
