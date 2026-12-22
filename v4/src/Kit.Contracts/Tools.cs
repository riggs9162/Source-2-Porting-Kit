using System.Text.Json;

namespace PortingKit;

public enum ParameterKind { Text, File, Directory, Integer, Boolean, Choice, Lines }

/// <param name="Group">Names the desktop form section the parameter appears in. Empty uses Inputs for required
/// parameters and Options for the rest.</param>
/// <param name="Advanced">Folds the parameter away in the desktop form. Null decides from the parameter: optional
/// lists and overrides, and paths that fall back to a setting, are advanced. An advanced parameter with a group folds
/// away inside that group's section.</param>
/// <param name="Summary">A short line for the desktop form, which then keeps the full description behind a link.</param>
/// <param name="Requires">Keys of other parameters. The desktop form shows this one only while at least one of them is
/// shown and either ticked or filled in. Every other interface ignores it.</param>
public sealed record ToolParameter(
    string Key,
    string Label,
    ParameterKind Kind = ParameterKind.Text,
    string Default = "",
    bool Required = false,
    string Description = "",
    string[]? Choices = null,
    int Minimum = int.MinValue,
    int Maximum = int.MaxValue,
    string Group = "",
    bool? Advanced = null,
    string Summary = "",
    string[]? Requires = null);

public sealed record ToolDefinition(
    string Name,
    string Category,
    string Description,
    IReadOnlyList<ToolParameter> Parameters)
{
    /// <summary>Controls the generated sidebar form without affecting CLI or MCP discovery.</summary>
    public bool ShowInDesktop { get; init; } = true;
}

/// <summary>Runs through the shared queue in both the desktop app and command line.</summary>
public interface ITool
{
    ToolDefinition Definition { get; }
    Task<ToolResult> RunAsync(ToolContext context, ToolArguments arguments, CancellationToken cancellationToken);
}

/// <param name="Text">What a run with these inputs would do, or what is still missing.</param>
/// <param name="Ready">Whether the inputs are complete enough to run.</param>
public sealed record ToolPreview(string Text, bool Ready);

/// <summary>Lets a tool describe a run beside the desktop form's run button while its inputs are edited.</summary>
/// <remarks>The form asks after every edit, so an implementation must not read files or start work.</remarks>
public interface IToolPreview
{
    ToolPreview Preview(ToolArguments arguments);
}

public sealed class ToolArguments(IReadOnlyDictionary<string, string> values)
{
    public string Text(string key) => values.TryGetValue(key, out var value) ? value : "";
    public bool Boolean(string key) => bool.TryParse(Text(key), out var value) && value;
    public int Integer(string key) => int.Parse(Text(key), System.Globalization.CultureInfo.InvariantCulture);
    public IReadOnlyDictionary<string, string> Values => values;
}

public sealed record Artifact(string Path, string Label, string Kind = "file");
public sealed record ToolResult(string Summary, IReadOnlyList<Artifact>? Artifacts = null, JsonElement? Data = null);
public sealed record JobProgress(double? Fraction, string Message);

/// <summary>Provides job-scoped reporting and durable output paths to a tool.</summary>
public sealed class ToolContext(
    Guid jobId,
    string addonId,
    string outputDirectory,
    IHostServices host,
    Action<LogLevel, string> log,
    Action<JobProgress> progress)
{
    public Guid JobId { get; } = jobId;
    public string AddonId { get; } = addonId;
    public string OutputDirectory { get; } = outputDirectory;
    public IHostServices Host { get; } = host;
    public void Log(string message, LogLevel level = LogLevel.Info) => log(level, message);
    public void Report(double? fraction, string message) => progress(new(fraction, message));
}

public enum JobStatus { Queued, Running, Cancelling, Succeeded, Failed, Cancelled, Interrupted }

public sealed record JobSnapshot(
    Guid Id,
    string ToolId,
    string Name,
    JobStatus Status,
    DateTimeOffset Created,
    DateTimeOffset? Started,
    DateTimeOffset? Finished,
    JobProgress Progress,
    ToolResult? Result,
    string? Error,
    IReadOnlyDictionary<string, string> Arguments);

public sealed record JobChanged(JobSnapshot Job);

public interface IJobQueue
{
    IReadOnlyList<JobSnapshot> Snapshot();
    Task<JobSnapshot> SubmitAsync(string toolId, IReadOnlyDictionary<string, string> arguments, CancellationToken cancellationToken = default);
    bool Cancel(Guid id);
    bool HasActiveJobs { get; }
}
