using System.Text;
using System.Text.Json;

namespace PortingKit.Addons.Porting;

/// <summary>Frees the space model projects take: leftovers, copies of identical files, and shared exports no project uses.</summary>
public sealed class StorageCleanupTool : ITool
{
    public ToolDefinition Definition { get; } = new("Storage cleanup", "Models",
        "Frees disk space taken by model and map port projects. Removes replaced packages, abandoned exports and compiler scratch folders, keeps one copy of every identical generated file across all projects, and deletes shared extractions and material exports that no project uses any more. Editable sources and finished addons are kept, and every project resumes as before. Run it while no port is running.",
        [
            new("projects", "Other project folders", ParameterKind.Lines, Description: "Optional. Project folders kept outside the kit's own folder that have not run since the shared cache was added, one per line. Projects that have run since then are found on their own."),
            new("deduplicate", "Keep one copy of identical files", ParameterKind.Boolean, "true", Description: "Hard-links identical generated files, such as the same textures in several models and the packaged addon, to one stored copy. Reads every generated file once, so the first run takes a while."),
            new("drop_unused", "Delete shared exports no project uses", ParameterKind.Boolean, "true", Description: "Deletes shared extractions and material exports that no known project refers to. A project that needs one again exports it again."),
            new("dry_run", "Only report", ParameterKind.Boolean, "false", Description: "Lists what would be removed without changing anything. Identical files are not counted in this mode.")
        ]);

    private static readonly string[] Generated = ["staged", "extracted", "semantic-materials", "addon"];

    public async Task<ToolResult> RunAsync(ToolContext context, ToolArguments arguments, CancellationToken cancellationToken)
    {
        var shared = ModelPortTool.SharedCache(context);
        var dryRun = arguments.Boolean("dry_run");
        var report = new StringBuilder();
        var projects = Projects(context, shared, arguments.Text("projects"));
        if (projects.FirstOrDefault(Running) is { } busy) throw new InvalidDataException($"A port is running in {busy}. Run the cleanup once it has finished.");
        report.Append($"Projects: {projects.Count}\n");
        var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(context.Host.StateDirectory))!);
        var free = drive.AvailableFreeSpace;
        long leftovers = 0, dead = 0, saved = 0, unused = 0, collected = 0;
        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await Task.Run(() =>
        {
            foreach (var (project, index) in projects.Select((project, index) => (project, index)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                context.Report(0.6 * index / Math.Max(1, projects.Count), $"Cleaning {Path.GetFileName(project)}");
                var outputs = Outputs(project);
                referenced.UnionWith(outputs);
                leftovers += Leftovers(project, dryRun, context);
                dead += DeadFolders(project, outputs, dryRun, context);
            }
            if (arguments.Boolean("drop_unused"))
            {
                context.Report(0.6, "Dropping shared exports no project uses");
                unused = DropUnused(shared, referenced, dryRun, context);
            }
            if (arguments.Boolean("deduplicate") && !dryRun)
            {
                var store = Path.Combine(shared, "store");
                foreach (var (project, index) in projects.Select((project, index) => (project, index)))
                {
                    context.Report(0.65 + 0.3 * index / Math.Max(1, projects.Count), $"Keeping one copy of identical files in {Path.GetFileName(project)}");
                    foreach (var folder in Generated) saved += SharedFiles.InternTree(store, Path.Combine(project, folder), token: cancellationToken);
                }
                foreach (var folder in new[] { "extractions", "semantic-materials" })
                    saved += SharedFiles.InternTree(store, Path.Combine(shared, folder), path => !Path.GetFileName(path).StartsWith(".export-", StringComparison.Ordinal), cancellationToken);
            }
            context.Report(0.97, "Deleting stored files nothing uses");
            collected = SharedFiles.Collect(Path.Combine(shared, "store"), dryRun, cancellationToken);
        }, cancellationToken);
        report.Append($"Replaced packages, abandoned exports and compiler scratch: {Size(leftovers)}\n");
        report.Append($"Extractions and material exports a project no longer uses: {Size(dead)}\n");
        report.Append($"Shared exports no project uses: {Size(unused)}\n");
        report.Append($"Stored files nothing links to: {Size(collected)}\n");
        if (!dryRun) report.Append($"Identical files now stored once: {Size(saved)}\n");
        var freed = new DriveInfo(drive.Name).AvailableFreeSpace - free;
        var summary = dryRun
            ? $"Would free about {Size(leftovers + dead + unused + collected)}"
            : $"Freed {Size(Math.Max(0, freed))} on {drive.Name.TrimEnd('\\')}";
        report.Insert(0, summary + "\n\n");
        var path = Path.Combine(context.OutputDirectory, "storage-cleanup.md");
        Fmt.WriteText(path, report.ToString());
        context.Log(summary, LogLevel.Success);
        return new(summary, [new(path, "Cleanup report")], JsonSerializer.SerializeToElement(new { dryRun, leftovers, dead, unused, collected, saved, freed }));
    }

    /// <summary>The kit's own projects, every project registered with the shared cache, and the ones listed by hand.</summary>
    private static List<string> Projects(ToolContext context, string shared, string extra)
    {
        var folders = new List<string>();
        var own = Path.Combine(context.Host.StateDirectory, "addons", "porting", "projects");
        if (Directory.Exists(own)) folders.AddRange(Directory.EnumerateDirectories(own));
        folders.AddRange(SharedProjects.List(shared));
        folders.AddRange(KeyValues.Lines(extra).Select(line => line.Trim().Trim('"')).Where(line => line.Length > 0));
        return [.. folders.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).Where(folder => File.Exists(Path.Combine(folder, "workflow-queue.json")))];
    }

    /// <summary>Whether a port holds the project's workflow lock right now.</summary>
    private static bool Running(string project)
    {
        var gate = Path.Combine(project, ".workflow.lock");
        if (!File.Exists(gate)) return false;
        try
        {
            using var stream = new FileStream(gate, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    /// <summary>Every file a project's checkpoint refers to.</summary>
    private static HashSet<string> Outputs(string project)
    {
        var state = WorkflowState.Load(Path.Combine(project, "workflow-queue.json"));
        return [.. state.Tasks.Values.SelectMany(record => record.Outputs.Keys).Select(Path.GetFullPath)];
    }

    /// <summary>Folders no run will read again: replaced packages, extractions an export replaced, interrupted staging and
    /// the compiler's scratch games, which every compile writes afresh.</summary>
    private static long Leftovers(string project, bool dryRun, ToolContext context)
    {
        var folders = new List<string>();
        foreach (var pattern in new[] { "addon-previous-*", "addon-staging-*" }) folders.AddRange(Directory.EnumerateDirectories(project, pattern));
        foreach (var name in new[] { "cg", "compiler-game" })
            if (Directory.Exists(Path.Combine(project, name))) folders.Add(Path.Combine(project, name));
        var extracted = Path.Combine(project, "extracted");
        if (Directory.Exists(extracted))
            folders.AddRange(Directory.EnumerateDirectories(extracted).Where(folder => Path.GetFileName(folder).Contains("-previous-", StringComparison.Ordinal) || Path.GetFileName(folder).Contains("-export-", StringComparison.Ordinal)));
        return folders.Sum(folder => Remove(folder, dryRun, context));
    }

    /// <summary>A project's own extractions and material exports once its checkpoint refers to none of their files, as
    /// happens after a run moves them into the shared cache.</summary>
    private static long DeadFolders(string project, HashSet<string> outputs, bool dryRun, ToolContext context)
    {
        long total = 0;
        foreach (var name in new[] { "extracted", "semantic-materials" })
        {
            var root = Path.Combine(project, name);
            if (!Directory.Exists(root)) continue;
            var used = Entries(outputs, root);
            foreach (var entry in Directory.EnumerateDirectories(root))
                if (!used.Contains(Path.GetFileName(entry))) total += Remove(entry, dryRun, context);
            if (!dryRun && !Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);
        }
        return total;
    }

    /// <summary>The names of the folders directly under <paramref name="root"/> that hold any of <paramref name="paths"/>.</summary>
    private static HashSet<string> Entries(IEnumerable<string> paths, string root) =>
        [.. paths.Where(path => WorkflowPaths.Within(path, root)).Select(path => Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar)[0])];

    /// <summary>Shared extractions and material exports no known project refers to.</summary>
    private static long DropUnused(string shared, HashSet<string> referenced, bool dryRun, ToolContext context)
    {
        long total = 0;
        foreach (var name in new[] { "extractions", "semantic-materials" })
        {
            var root = Path.Combine(shared, name);
            if (!Directory.Exists(root)) continue;
            var used = Entries(referenced, root);
            foreach (var entry in Directory.EnumerateDirectories(root))
            {
                if (used.Contains(Path.GetFileName(entry))) continue;
                total += Remove(entry, dryRun, context);
                var manifest = entry + ".json";
                if (!dryRun && File.Exists(manifest)) File.Delete(manifest);
            }
        }
        return total;
    }

    /// <summary>Deletes a folder, returning the bytes only it held. Files still linked elsewhere free nothing.</summary>
    private static long Remove(string folder, bool dryRun, ToolContext context)
    {
        long bytes = 0;
        foreach (var path in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            if (SharedFiles.Links(path) <= 1) bytes += new FileInfo(path).Length;
        if (dryRun)
        {
            context.Log($"Would remove {folder} ({Size(bytes)})");
            return bytes;
        }
        try
        {
            Directory.Delete(folder, true);
            context.Log($"Removed {folder} ({Size(bytes)})");
            return bytes;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            context.Log($"Could not remove {folder}: {exception.Message}", LogLevel.Warning);
            return 0;
        }
    }

    private static string Size(long bytes) => bytes >= 1L << 30
        ? $"{bytes / (double)(1L << 30):0.0} GB"
        : $"{bytes / (double)(1L << 20):0.0} MB";
}
