using System.Text;

namespace PortingKit.Addons.Porting;

/// <summary>The stage implementations a workflow runs, kept apart so its checkpoints can be proven alone.</summary>
public interface IWorkflowStages
{
    IReadOnlyList<PortAsset> Discover(WorkflowOptions options);
    bool StaticEligible(WorkflowOptions options, PortAsset asset);
    bool PlayerEligible(WorkflowOptions options, PortAsset asset);

    /// <summary>Whether this asset may produce a working door.</summary>
    bool DoorEligible(WorkflowOptions options, PortAsset asset) => false;
    Task<IReadOnlyList<string>> CalibrateAsync(WorkflowOptions options, PortContext context);
    Task<IReadOnlyList<string>> ExtractAsync(WorkflowOptions options, PortAsset asset, PortContext context);

    /// <summary>Extracts an asset, given the files of its last extraction that still match their recorded hashes.</summary>
    /// <remarks>An implementation may adopt those files instead of reading the archive again.</remarks>
    Task<IReadOnlyList<string>> ExtractAsync(WorkflowOptions options, PortAsset asset, IReadOnlyCollection<string> previous, PortContext context) => ExtractAsync(options, asset, context);
    Task<IReadOnlyList<string>> ConvertAsync(WorkflowOptions options, PortAsset asset, ModelVariant variant, PortContext context);
    Task<IReadOnlyList<string>> MaterialsAsync(WorkflowOptions options, PortAsset asset, ModelVariant variant, PortContext context);
    Task<IReadOnlyList<string>> CompileAsync(WorkflowOptions options, PortAsset asset, ModelVariant variant, PortContext context);
}

/// <summary>Where one asset's extraction, editable sources and isolated addon payload live.</summary>
public static class WorkflowPaths
{
    public static string Project(WorkflowOptions options) => Path.GetFullPath(options.Project);
    public static string Extraction(WorkflowOptions options, PortAsset asset) => Path.Combine(Project(options), "extracted", asset.Key);
    /// <summary>A model's path beneath the addon's models folder, without its extension.</summary>
    public static string Model(WorkflowOptions options, PortAsset asset) => $"{options.Namespace}/{Resources.UnderRoot(options.Namespace, asset.Relative)}";

    public static string Sources(WorkflowOptions options, PortAsset asset) => Path.Combine(Project(options), "modelsrc", asset.Relative.Replace('/', Path.DirectorySeparatorChar));
    public static string Payload(WorkflowOptions options, PortAsset asset) => Path.Combine(Project(options), "staged", asset.Key, "addon");

    /// <summary>The content store finished files are hard-linked into, or empty when the project keeps its own copies.</summary>
    public static string Store(WorkflowOptions options) => options.SharedCache.Length == 0 ? "" : Path.Combine(Path.GetFullPath(options.SharedCache), "store");

    /// <summary>Whether a path is the root or lies beneath it, ignoring case as Windows does.</summary>
    public static bool Within(string path, string root)
    {
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Runs independent model stages serially with durable per-stage output hashes.</summary>
public static class PortWorkflow
{
    private const string CheckpointName = "workflow-queue.json";

    /// <summary>Rejects ambiguous output names and writes that overlap an input.</summary>
    public static void Validate(WorkflowOptions options, IReadOnlyList<PortAsset> assets)
    {
        var problem = Resources.NamespaceProblem(options.Namespace);
        if (problem.Length > 0) throw new InvalidDataException($"Output namespace: {problem}");
        if (string.IsNullOrWhiteSpace(options.Project)) throw new InvalidDataException("Choose a workflow project folder.");
        if (options.ModelType is not ("auto" or "ragdoll" or "prop")) throw new InvalidDataException("Model type must be automatic, ragdoll or prop.");
        if (!ModelForms.From(options).Any) throw new InvalidDataException("Choose at least one thing to build: the regular model, a static prop, a skybox prop, a door or a playermodel.");
        ModelOverrides.Validate(options, assets);
        var project = WorkflowPaths.Project(options);
        foreach (var root in assets.Select(asset => Path.GetDirectoryName(asset.Source) ?? asset.Source).Distinct(StringComparer.OrdinalIgnoreCase))
            if (WorkflowPaths.Within(project, root) || WorkflowPaths.Within(root, project))
                throw new InvalidDataException("Choose a project folder outside the input tree.");
        if (options.MaterialSource.Length > 0)
        {
            if (!Directory.Exists(options.MaterialSource)) throw new InvalidDataException("Material source must be an existing folder.");
            if (WorkflowPaths.Within(project, options.MaterialSource) || WorkflowPaths.Within(options.MaterialSource, project))
                throw new InvalidDataException("Choose a project folder outside the material input tree.");
        }
        if (!options.Install) return;
        if (options.AddonFolder.Length > 0)
        {
            var folder = Path.GetFullPath(options.AddonFolder).TrimEnd(Path.DirectorySeparatorChar);
            if (!Directory.Exists(folder)) throw new InvalidDataException("The addon folder must already exist.");
            if (Path.GetDirectoryName(folder) is null || Path.GetFileName(folder).Equals("addons", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Choose the addon's own folder, not a drive or the addons folder that holds it.");
            if (WorkflowPaths.Within(project, folder) || WorkflowPaths.Within(folder, project))
                throw new InvalidDataException("Keep the project folder outside the addon folder. Leave the project folder empty to keep it in the kit's own folder.");
            return;
        }
        if (options.GmodAddons.Length == 0 || !Path.GetFileName(Path.GetFullPath(options.GmodAddons).TrimEnd(Path.DirectorySeparatorChar)).Equals("addons", StringComparison.OrdinalIgnoreCase) || !Directory.Exists(options.GmodAddons))
            throw new InvalidDataException("Installation requires the existing GMod addons folder.");
        if (WorkflowPaths.Within(project, options.GmodAddons) || WorkflowPaths.Within(options.GmodAddons, project))
            throw new InvalidDataException("Keep editable project sources outside the GMod addons folder.");
    }

    private static string Location(string value) => value.Length == 0 ? "" : Path.GetFullPath(value).ToLowerInvariant();

    private static string Identity(WorkflowOptions options)
    {
        return string.Join('|', options.Sources, Location(options.Project), options.Namespace, options.ModelType, Location(options.MaterialSource),
            Location(options.VrfExecutable), Location(options.Compiler), Location(options.Game), options.IncludeSourceAnimations, options.EmitNormal, options.ModelNormals, options.FoliageSway, options.Resolution,
            options.StaticVariant, options.StaticResolution, options.SkyboxVariant, options.SkyboxResolution, options.SkyboxScale, options.CreatePlayermodels, options.Install, Location(options.GmodAddons), Location(options.AddonFolder), options.LoopAnimations, options.AnimationList, options.SourceScript, options.ExtraSkins, options.TextureSizes, options.HardEdges, options.CollisionSizeLimit, options.StaticOnly, options.SourceFacing);
    }

    /// <summary>Stamps selected archives and companions by size and time, without walking an entire game.</summary>
    public static string InputSignature(WorkflowOptions options, IReadOnlyList<PortAsset> assets)
    {
        var files = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var asset in assets)
        {
            files.Add(asset.Source);
            var directory = Path.GetDirectoryName(asset.Source) ?? "";
            var stem = Path.GetFileNameWithoutExtension(asset.Source);
            if (Path.GetExtension(asset.Source).Equals(".vpk", StringComparison.OrdinalIgnoreCase)) files.UnionWith(PackParts(asset.Source));
            else if (!asset.CompiledInput)
            {
                files.UnionWith(Directory.EnumerateFiles(directory, stem + ".*"));
                files.UnionWith(Directory.EnumerateFiles(directory, stem + "_phys.txt"));
                var fidelity = Path.Combine(directory, stem + "_fidelity");
                if (Directory.Exists(fidelity)) files.UnionWith(Directory.EnumerateFiles(fidelity, "*", SearchOption.AllDirectories));
                if (asset.MaterialRoot.Length > 0 && Directory.Exists(asset.MaterialRoot))
                    files.UnionWith(Directory.EnumerateFiles(asset.MaterialRoot, "*", SearchOption.AllDirectories));
            }
        }
        if (options.MaterialSource.Length > 0) files.UnionWith(Directory.EnumerateFiles(options.MaterialSource, "*", SearchOption.AllDirectories));
        foreach (var executable in new[] { options.Compiler, options.VrfExecutable }.Where(File.Exists))
        {
            files.Add(Path.GetFullPath(executable));
            files.UnionWith(Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(executable)) ?? "", "*.dll"));
        }
        if (Studiomdl.ResolveGameArgument(options.Game) is { } game && File.Exists(Path.Combine(game, "gameinfo.txt"))) files.Add(Path.Combine(game, "gameinfo.txt"));
        return Stamp(Identity(options), files);
    }

    /// <summary>The numbered archives a <c>_dir.vpk</c> keeps its data in.</summary>
    private static IEnumerable<string> PackParts(string pack)
    {
        var stem = Path.GetFileNameWithoutExtension(pack);
        var prefix = stem.EndsWith("_dir", StringComparison.OrdinalIgnoreCase) ? stem[..^4] : stem;
        return Directory.EnumerateFiles(Path.GetDirectoryName(pack) ?? "", prefix + "_*.vpk").Where(path => char.IsAsciiDigit(Path.GetFileName(path)[prefix.Length + 1]));
    }

    private static string Stamp(string heading, IEnumerable<string> files)
    {
        var text = new StringBuilder(heading).Append('\n');
        foreach (var path in files)
        {
            var info = new FileInfo(path);
            text.Append($"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}\n");
        }
        return Digest.Text(text.ToString());
    }

    /// <summary>Stamps what a compiled asset's extraction and isolated material exports are read from: its archive or
    /// file, and the exporter. Unlike <see cref="InputSignature"/> it leaves out the project and every setting, so every
    /// project porting the same resource with the same exporter can share one export.</summary>
    public static string SourceStamp(PortAsset asset, string exporter)
    {
        var files = new SortedSet<string>(StringComparer.OrdinalIgnoreCase) { asset.Source };
        if (Path.GetExtension(asset.Source).Equals(".vpk", StringComparison.OrdinalIgnoreCase)) files.UnionWith(PackParts(asset.Source));
        if (File.Exists(exporter))
        {
            files.Add(Path.GetFullPath(exporter));
            files.UnionWith(Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(exporter)) ?? "", "*.dll"));
        }
        return Stamp("source", files);
    }

    /// <summary>Whether a model is listed as shipping only its static prop and nothing else needs its regular model.</summary>
    internal static bool StaticOnly(WorkflowOptions options, PortAsset asset) =>
        options.StaticVariant && (!options.CreatePlayermodels || options.ModelType == "prop") &&
        SourceLines(options.StaticOnly).Any(line => line.Equals(asset.Resource, StringComparison.OrdinalIgnoreCase));

    internal static string StageSignature(string kind) => Digest.Text(kind + ":" + typeof(PortWorkflow).Module.ModuleVersionId.ToString("N"));

    private static string DependencySignature(WorkflowState state, IEnumerable<string> dependencies)
    {
        var text = new StringBuilder();
        foreach (var key in dependencies.Order(StringComparer.Ordinal))
        {
            var record = state.Tasks[key];
            text.Append(key).Append('|').Append(record.Status).Append('|').Append(record.ConverterSignature).Append('\n');
            foreach (var (path, digest) in record.Outputs.OrderBy(pair => pair.Key, StringComparer.Ordinal)) text.Append(path).Append('|').Append(digest).Append('\n');
        }
        return Digest.Text(text.ToString());
    }

    /// <summary>Lists every stage of a run. Each model is always converted, because its other forms are made from that
    /// conversion, and its regular materials are also built for a playermodel or a door, which draw with them.</summary>
    private static List<(string Key, string Kind, PortAsset? Asset, string[] Dependencies)> Queue(WorkflowOptions options, WorkflowState state, IReadOnlyList<PortAsset> assets)
    {
        var queue = new List<(string, string, PortAsset?, string[])> { ("calibrate", "calibrate", null, []) };
        foreach (var asset in assets)
        {
            var forms = state.FormsOf(asset);
            var prerequisite = Array.Empty<string>();
            if (asset.CompiledInput)
            {
                queue.Add(($"extract:{asset.Key}", "extract", asset, []));
                prerequisite = [$"extract:{asset.Key}"];
            }
            queue.Add(($"native:{asset.Key}", "native", asset, [.. prerequisite, "calibrate"]));
            if (forms.Regular || forms.Player || forms.Door) queue.Add(($"materials:{asset.Key}", "materials", asset, [$"native:{asset.Key}"]));
            if (forms.Regular) queue.Add(($"compile:{asset.Key}", "compile", asset, [$"native:{asset.Key}", $"materials:{asset.Key}"]));
            if (forms.Static)
            {
                queue.Add(($"static:{asset.Key}", "static", asset, [$"native:{asset.Key}"]));
                queue.Add(($"static_materials:{asset.Key}", "static_materials", asset, [$"static:{asset.Key}"]));
                queue.Add(($"static_compile:{asset.Key}", "static_compile", asset, [$"static:{asset.Key}", $"static_materials:{asset.Key}"]));
            }
            if (forms.Skybox)
            {
                queue.Add(($"skybox:{asset.Key}", "skybox", asset, [$"native:{asset.Key}"]));
                queue.Add(($"skybox_materials:{asset.Key}", "skybox_materials", asset, [$"skybox:{asset.Key}"]));
                queue.Add(($"skybox_compile:{asset.Key}", "skybox_compile", asset, [$"skybox:{asset.Key}", $"skybox_materials:{asset.Key}"]));
            }
            if (forms.Door)
            {
                queue.Add(($"door:{asset.Key}", "door", asset, [$"native:{asset.Key}"]));
                queue.Add(($"door_materials:{asset.Key}", "door_materials", asset, [$"door:{asset.Key}"]));
                queue.Add(($"door_compile:{asset.Key}", "door_compile", asset, [$"door:{asset.Key}", $"door_materials:{asset.Key}", $"materials:{asset.Key}"]));
            }
            if (!forms.Player) continue;
            queue.Add(($"player:{asset.Key}", "player", asset, [$"native:{asset.Key}"]));
            queue.Add(($"compile_pm:{asset.Key}", "compile_pm", asset, [$"player:{asset.Key}", $"materials:{asset.Key}"]));
        }
        queue.Add(("package", "package", null, []));
        if (options.Install) queue.Add(("install", "install", null, ["package"]));
        return queue;
    }

    /// <summary>The namespace a project folder was last run with, or null when it holds no project yet.</summary>
    public static string? ProjectNamespace(string project)
    {
        var checkpoint = Path.Combine(project, CheckpointName);
        return File.Exists(checkpoint) ? WorkflowState.Load(checkpoint).Options.Namespace : null;
    }

    /// <summary>Adds the models a project already holds to the requested ones, so a run extends a project instead of replacing it.</summary>
    private static WorkflowOptions WithProjectSources(WorkflowOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.Project)) return options;
        var checkpoint = Path.Combine(WorkflowPaths.Project(options), CheckpointName);
        if (!File.Exists(checkpoint)) return options;
        var saved = WorkflowState.Load(checkpoint).Options.Sources;
        var known = SourceLines(saved).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = SourceLines(options.Sources).Where(known.Add).ToList();
        return known.Count == added.Count ? options : options with { Sources = string.Join('\n', [saved, .. added]) };
    }

    /// <summary>Works out each model's forms: the requested ones for the models this run lists, and the ones the
    /// project last used for the rest.</summary>
    /// <remarks>Projects are shared by namespace and an install withdraws what a project stops shipping, so applying a
    /// run's choice to models it does not list would delete earlier ports from the addon.</remarks>
    private static Dictionary<string, ModelForms> Forms(WorkflowOptions requested, WorkflowOptions merged, IReadOnlyList<PortAsset> assets, IWorkflowStages stages)
    {
        var wanted = ModelForms.From(requested);
        var checkpoint = Path.Combine(WorkflowPaths.Project(merged), CheckpointName);
        if (merged.Sources == requested.Sources || !File.Exists(checkpoint)) return assets.ToDictionary(asset => asset.Key, _ => wanted);
        var saved = WorkflowState.Load(checkpoint);
        var kept = saved.Assets.ToDictionary(asset => asset.Key, saved.FormsOf);
        var listed = stages.Discover(requested).Select(asset => asset.Key).ToHashSet(StringComparer.Ordinal);
        return assets.ToDictionary(asset => asset.Key, asset => listed.Contains(asset.Key) ? wanted : kept.GetValueOrDefault(asset.Key) ?? wanted);
    }

    private static IEnumerable<string> SourceLines(string sources) => KeyValues.Lines(sources).Select(line => line.Trim()).Where(line => line.Length > 0);

    /// <summary>Drops the stages a changed setting feeds. Stages after them rerun through the dependency chain.</summary>
    private static void Invalidate(WorkflowState saved, WorkflowOptions options, IReadOnlyList<PortAsset> assets, PortContext context)
    {
        void Drop(string setting, Func<WorkflowOptions, object> read, Func<string, bool> affected)
        {
            if (Equals(read(saved.Options), read(options))) return;
            foreach (var key in saved.Tasks.Where(pair => affected(pair.Value.Kind)).Select(pair => pair.Key).ToList()) saved.Tasks.Remove(key);
            context.Log($"The {setting} setting changed, so the stages that use it will run again.");
        }
        static bool Built(string kind) => kind != "extract";
        Drop("Source2Viewer", item => Location(item.VrfExecutable), _ => true);
        Drop("namespace", item => item.Namespace, Built);
        Drop("model type", item => item.ModelType, Built);
        Drop("material folder", item => Location(item.MaterialSource), Built);
        Drop("source animations", item => item.IncludeSourceAnimations, Built);
        Drop("animation list", item => item.AnimationList, _ => true);
        Drop("source script", item => item.SourceScript, kind => kind == "compile");
        Drop("studiomdl", item => Location(item.Compiler), Built);
        Drop("compiler game folder", item => Location(item.Game), Built);
        Drop("texture size", item => item.Resolution, kind => kind is "materials" or "door_materials");
        Drop("normal map", item => item.EmitNormal, kind => kind is "materials" or "door_materials");
        Drop("model normal map", item => item.ModelNormals, kind => kind is "materials" or "skybox_materials" or "door_materials");
        Drop("foliage sway", item => item.FoliageSway, kind => kind is "materials" or "static_materials");
        Drop("static texture size", item => item.StaticResolution, kind => kind == "static_materials");
        Drop("skybox texture size", item => item.SkyboxResolution, kind => kind == "skybox_materials");
        Drop("skybox scale", item => item.SkyboxScale, kind => kind == "skybox");
        Drop("source facing", item => item.SourceFacing, kind => kind is "native" or "static" or "skybox");
        Drop("door sound prefix", item => item.DoorSoundPrefix, kind => kind == "door");
        Drop("loop animations", item => item.LoopAnimations, kind => kind == "native");
        Drop("extra skins", item => item.ExtraSkins, kind => kind is "native" or "static" or "skybox" or "door");
        Drop("model names", item => item.ModelNames, Built);
        Drop("collision size limit", item => item.CollisionSizeLimit, kind => kind is "native" or "static" or "door");
        Drop("texture sizes", item => item.TextureSizes, kind => kind is "materials" or "static_materials" or "skybox_materials" or "door_materials");
        Drop("hard edges", item => item.HardEdges, kind => kind == "native");
        Drop("addons folder", item => Location(item.GmodAddons), kind => kind == "install");
        Drop("addon folder", item => Location(item.AddonFolder), kind => kind == "install");
        Drop("replace existing files", item => item.ReplaceExisting, kind => kind == "install");
        var previous = saved.Assets.ToDictionary(asset => asset.Key);
        foreach (var asset in assets.Where(asset => previous.TryGetValue(asset.Key, out var old) && old != asset))
            foreach (var key in saved.Tasks.Keys.Where(key => key.EndsWith(":" + asset.Key, StringComparison.Ordinal)).ToList())
                saved.Tasks.Remove(key);
    }

    /// <summary>Hashes the files the source script names, so editing the script recompiles without converting again.</summary>
    private static string ScriptSignature(WorkflowOptions options)
    {
        var text = new StringBuilder();
        foreach (var part in NativeStages.SourceScriptLines(options).Where(File.Exists)) text.Append(part).Append('|').Append(Digest.File(part)).Append('\n');
        return text.Length == 0 ? "" : "script|" + Digest.Text(text.ToString());
    }

    private static bool InputsUnchanged(WorkflowState saved, string signature)
    {
        if (saved.Signature == signature) return true;
        try
        {
            return saved.Signature == InputSignature(saved.Options, saved.Assets);
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>Continues a saved project with the requested settings, keeping every stage they leave valid.</summary>
    /// <remarks>Only a changed input file or an older checkpoint format starts the project over.</remarks>
    private static WorkflowState Resume(string checkpoint, WorkflowOptions options, IReadOnlyList<PortAsset> assets, string signature, PortContext context)
    {
        var fresh = new WorkflowState { Options = options, Signature = signature, Assets = assets.ToList() };
        if (!File.Exists(checkpoint)) return fresh;
        var saved = WorkflowState.Load(checkpoint);
        if (saved.Version != WorkflowState.CurrentVersion || !InputsUnchanged(saved, signature)) return fresh;
        var added = assets.Count(asset => saved.Assets.All(item => item.Key != asset.Key));
        if (added > 0) context.Log($"Adding {added} new {(added == 1 ? "model" : "models")} to this project.");
        Invalidate(saved, options, assets, context);
        saved.Options = options;
        saved.Signature = signature;
        saved.Assets = assets.ToList();
        return saved;
    }

    /// <summary>Runs or plans a project, returning its final state with status success, incomplete or interrupted.</summary>
    /// <remarks>Each stage is reused only when its outputs still match their recorded hashes and its code and
    /// prerequisites are unchanged, so a resume after a failure or cancellation repeats only what it must.
    /// Up to <paramref name="concurrency"/> stages of different models run at once, each as soon as its prerequisites
    /// finish. Extractions read the game's packs, which often sit on a slow drive, so only one runs at a time; packaging
    /// waits for every model, and installing for packaging.</remarks>
    public static async Task<WorkflowState> RunAsync(WorkflowOptions options, IWorkflowStages stages, bool planOnly, PortContext context, Action<int, int>? progress = null, int concurrency = 1)
    {
        var requested = options;
        options = WithProjectSources(options);
        var assets = stages.Discover(options);
        Validate(options, assets);
        var project = WorkflowPaths.Project(options);
        Directory.CreateDirectory(project);
        if (!planOnly) SharedProjects.Register(options.SharedCache, project);
        FileStream gate;
        try
        {
            gate = new(Path.Combine(project, ".workflow.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException exception)
        {
            throw new InvalidDataException("This workflow project is already running in another session.", exception);
        }
        using (gate)
        {
            var checkpoint = Path.Combine(project, CheckpointName);
            var signature = InputSignature(options, assets);
            var forms = Forms(requested, options, assets, stages);
            var state = planOnly ? new WorkflowState { Options = options, Signature = signature, Assets = assets.ToList() } : Resume(checkpoint, options, assets, signature, context);
            state.Forms = forms;
            var queue = Queue(options, state, assets);
            foreach (var key in state.Tasks.Keys.Except(queue.Select(stage => stage.Key)).ToList()) state.Tasks.Remove(key);
            state.Findings = assets.Select(asset => new Finding("info", asset.Relative, asset.CompiledInput
                ? "Source metadata and physics are validated after extraction"
                : "Native sources selected; compiled and engine behavior will be checked separately")).ToList();
            foreach (var (key, kind, asset, dependencies) in queue)
                if (!state.Tasks.ContainsKey(key))
                    state.Tasks[key] = new() { Id = key, Kind = kind, Source = asset?.Source ?? "", Dependencies = [.. dependencies], Status = planOnly ? "planned" : "pending" };
            if (planOnly)
            {
                state.WriteReport(project);
                return state;
            }
            state.Status = "running";
            var run = new StageRun(state, options, assets, stages, context, checkpoint);
            try
            {
                await Schedule(queue, run, Math.Max(1, concurrency), progress);
                state.Status = state.Tasks.Values.All(record => record.Status is "success" or "skipped") ? "success" : "incomplete";
            }
            catch (OperationCanceledException) when (context.Token.IsCancellationRequested)
            {
                state.Status = "interrupted";
            }
            state.UpdatedAt = DateTimeOffset.UtcNow;
            lock (state)
            {
                state.Save(checkpoint);
                state.WriteReport(project);
            }
            return state;
        }
    }

    /// <summary>What every stage of one run shares, with the checkpoint written at most every few seconds.</summary>
    /// <remarks>The checkpoint holds every stage's messages, so on a large project it runs to megabytes. Writing it
    /// around each of hundreds of stages cost more than many of the stages did; a crash now loses at most a few
    /// seconds of progress, which the resume check repeats.</remarks>
    private sealed class StageRun(WorkflowState state, WorkflowOptions options, IReadOnlyList<PortAsset> assets, IWorkflowStages stages, PortContext context, string checkpoint)
    {
        private static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(10);
        private DateTime saved = DateTime.MinValue;

        public WorkflowState State => state;
        public WorkflowOptions Options => options;
        public IReadOnlyList<PortAsset> Assets => assets;
        public IWorkflowStages Stages => stages;
        public PortContext Context => context;

        public void Checkpoint(bool force = false)
        {
            lock (state)
            {
                if (!force && DateTime.UtcNow - saved < SaveInterval) return;
                state.UpdatedAt = DateTimeOffset.UtcNow;
                state.Save(checkpoint);
                saved = DateTime.UtcNow;
            }
        }
    }

    /// <summary>Whether a stage may start once the stages in <paramref name="done"/> have finished.</summary>
    private static bool Ready((string Key, string Kind, PortAsset? Asset, string[] Dependencies) stage, HashSet<string> done,
        IReadOnlyList<(string Key, string Kind, PortAsset? Asset, string[] Dependencies)> queue) =>
        stage.Kind == "package" ? queue.All(other => other.Kind is "package" or "install" || done.Contains(other.Key)) : stage.Dependencies.All(done.Contains);

    /// <summary>Runs the queue with at most <paramref name="concurrency"/> stages in flight, plus one extraction beside them.</summary>
    /// <remarks>An extraction mostly waits for the viewer, so it does not take a slot from the models being converted. With a
    /// concurrency of 1 everything still runs one at a time.
    /// A cancellation stops new stages from starting, lets the running ones finish or stop, then surfaces.</remarks>
    private static async Task Schedule(List<(string Key, string Kind, PortAsset? Asset, string[] Dependencies)> queue, StageRun run, int concurrency, Action<int, int>? progress)
    {
        var waiting = new List<(string Key, string Kind, PortAsset? Asset, string[] Dependencies)>(queue);
        var active = new Dictionary<Task, (string Key, string Kind, PortAsset? Asset, string[] Dependencies)>();
        var done = new HashSet<string>(StringComparer.Ordinal);
        Exception? failure = null;
        while (waiting.Count > 0 || active.Count > 0)
        {
            while (failure is null && !run.Context.Token.IsCancellationRequested)
            {
                var extracting = active.Values.Any(stage => stage.Kind == "extract");
                var lanes = concurrency > 1 ? active.Values.Count(stage => stage.Kind != "extract") : active.Count;
                var index = extracting || concurrency == 1 && lanes > 0 ? -1 : waiting.FindIndex(stage => stage.Kind == "extract" && Ready(stage, done, queue));
                if (index < 0 && lanes < concurrency) index = waiting.FindIndex(stage => stage.Kind != "extract" && Ready(stage, done, queue));
                if (index < 0) break;
                var next = waiting[index];
                waiting.RemoveAt(index);
                active[Task.Run(() => RunStage(next, run))] = next;
            }
            if (active.Count == 0)
            {
                run.Context.Check();
                if (failure is not null || waiting.Count == 0) break;
                throw new InvalidDataException("The workflow queue has stages whose prerequisites can never finish.");
            }
            var finished = await Task.WhenAny(active.Keys);
            done.Add(active[finished].Key);
            active.Remove(finished);
            try
            {
                await finished;
            }
            catch (Exception exception)
            {
                failure ??= exception;
            }
            progress?.Invoke(done.Count, queue.Count);
        }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        run.Context.Check();
    }

    /// <summary>Hard-links a finished stage's generated files into the shared store, so identical bytes are kept once.</summary>
    /// <remarks>Only generated folders take part: extractions, isolated material exports, model payloads and the packaged
    /// addon. Editable sources in <c>modelsrc</c> stay private, so editing one can never change another project.</remarks>
    private static void Share(WorkflowOptions options, Dictionary<string, string> outputs)
    {
        var store = WorkflowPaths.Store(options);
        if (store.Length == 0) return;
        var project = WorkflowPaths.Project(options);
        string[] roots = [.. new[] { "staged", "extracted", "semantic-materials", "addon" }.Select(folder => Path.Combine(project, folder)), Path.GetFullPath(options.SharedCache)];
        foreach (var (path, digest) in outputs)
            if (roots.Any(root => WorkflowPaths.Within(path, root)) && !WorkflowPaths.Within(path, store)) SharedFiles.Intern(store, path, digest);
    }

    private static async Task RunStage((string Key, string Kind, PortAsset? Asset, string[] Dependencies) stage, StageRun run)
    {
        var (state, options, assets, stages, context) = (run.State, run.Options, run.Assets, run.Stages, run.Context);
        var (key, kind, asset, dependencies) = stage;
        var record = state.Tasks[key];
        var code = StageSignature(kind);
        var cacheDependencies = kind == "package" ? state.Tasks.Keys.Where(name => name is not ("package" or "install")).ToArray() : dependencies;
        var dependencySignature = DependencySignature(state, cacheDependencies) + (kind == "compile" ? ScriptSignature(options) : "");
        var current = record.Status == "success" && record.Outputs.Count > 0 && record.ConverterSignature == code &&
            (cacheDependencies.Length == 0 || record.DependencySignature == dependencySignature);
        var intact = (current || kind == "extract") && record.Status == "success" && record.Outputs.Count > 0 &&
            record.Outputs.All(pair => File.Exists(pair.Key) && Digest.File(pair.Key) == pair.Value);
        var reusable = current && intact;
        IReadOnlyCollection<string> previous = kind == "extract" && intact ? [.. record.Outputs.Keys] : [];
        if (kind == "package" && state.Tasks.Any(pair => pair.Key is not ("package" or "install") && pair.Value.Rerun)) reusable = false;
        if (reusable && !dependencies.Any(name => state.Tasks[name].Rerun))
        {
            record.Rerun = false;
            return;
        }
        var skybox = kind.StartsWith("skybox", StringComparison.Ordinal);
        if ((skybox || kind.StartsWith("static", StringComparison.Ordinal)) && state.Tasks[$"native:{asset!.Key}"].Status == "success" && !stages.StaticEligible(options, asset))
        {
            record.Status = "skipped";
            record.Error = "";
            record.Rerun = false;
            record.Outputs = [];
            record.Messages = [["Info", $"{(skybox ? "Skybox" : "Static")} props are built only from models with no physics or one rigid body, or from jointed models when the model type is prop"]];
            return;
        }
        if (kind.StartsWith("door", StringComparison.Ordinal) && state.Tasks[$"native:{asset!.Key}"].Status == "success" && !stages.DoorEligible(options, asset))
        {
            record.Status = "skipped";
            record.Error = "";
            record.Rerun = false;
            record.Outputs = [];
            record.Messages = [["Info", "Doors are built only from two-sided slabs in a game pack that have a handle attachment"]];
            return;
        }
        if (kind is "materials" or "compile" && StaticOnly(options, asset!) && state.Tasks[$"native:{asset!.Key}"].Status == "success" && stages.StaticEligible(options, asset))
        {
            record.Status = "skipped";
            record.Error = "";
            record.Rerun = false;
            record.Outputs = [];
            record.Messages = [["Info", "Only the static prop is used, so the regular model is not built"]];
            return;
        }
        if ((kind is "player" or "compile_pm" || kind == "materials" && !state.FormsOf(asset!).Regular) && state.Tasks[$"native:{asset!.Key}"].Status == "success" && !stages.PlayerEligible(options, asset) &&
            !(kind == "materials" && state.FormsOf(asset).Door && stages.DoorEligible(options, asset)))
        {
            record.Status = "skipped";
            record.Error = "";
            record.Rerun = false;
            record.Outputs = [];
            record.Messages = [["Info", "Playermodels are built only from humanoid characters"]];
            return;
        }
        record.Status = "running";
        record.Messages = [];
        record.Error = "";
        record.Rerun = true;
        if (dependencies.Any(name => state.Tasks[name].Status != "success"))
        {
            record.Status = "blocked";
            record.Error = "A prerequisite failed";
            return;
        }
        run.Checkpoint();
        var label = asset?.Relative ?? key;
        var scoped = context.For(label).Tee((message, level) =>
        {
            lock (state)
            {
                record.Messages.Add([level.ToString(), message]);
                if (record.Messages.Count > 1000) record.Messages.RemoveAt(0);
            }
        });
        try
        {
            IReadOnlyList<string> outputs = kind switch
            {
                "calibrate" => await stages.CalibrateAsync(options, scoped),
                "extract" => await stages.ExtractAsync(options, asset!, previous, scoped),
                "native" => await stages.ConvertAsync(options, asset!, ModelVariant.Regular, scoped),
                "materials" => await stages.MaterialsAsync(options, asset!, ModelVariant.Regular, scoped),
                "compile" => await stages.CompileAsync(options, asset!, ModelVariant.Regular, scoped),
                "static" => await stages.ConvertAsync(options, asset!, ModelVariant.Static, scoped),
                "static_materials" => await stages.MaterialsAsync(options, asset!, ModelVariant.Static, scoped),
                "static_compile" => await stages.CompileAsync(options, asset!, ModelVariant.Static, scoped),
                "skybox" => await stages.ConvertAsync(options, asset!, ModelVariant.Skybox, scoped),
                "skybox_materials" => await stages.MaterialsAsync(options, asset!, ModelVariant.Skybox, scoped),
                "skybox_compile" => await stages.CompileAsync(options, asset!, ModelVariant.Skybox, scoped),
                "door" => await stages.ConvertAsync(options, asset!, ModelVariant.Door, scoped),
                "door_materials" => await stages.MaterialsAsync(options, asset!, ModelVariant.Door, scoped),
                "door_compile" => await stages.CompileAsync(options, asset!, ModelVariant.Door, scoped),
                "player" => await stages.ConvertAsync(options, asset!, ModelVariant.Player, scoped),
                "compile_pm" => await stages.CompileAsync(options, asset!, ModelVariant.Player, scoped),
                "package" => AddonPackager.Package(options, assets, state, scoped),
                _ => AddonPackager.Install(options, scoped)
            };
            scoped.Check();
            if (outputs.Count == 0 || outputs.Any(path => !File.Exists(path))) throw new InvalidDataException("Stage did not produce its expected files.");
            record.Status = "success";
            record.ConverterSignature = code;
            record.DependencySignature = dependencySignature;
            record.Outputs = outputs.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(path => path, Digest.File);
            Share(options, record.Outputs);
        }
        catch (OperationCanceledException) when (context.Token.IsCancellationRequested)
        {
            record.Status = "interrupted";
            record.Error = "Cancelled; resume reruns this stage";
            throw;
        }
        catch (Exception exception)
        {
            record.Status = "failed";
            record.Error = exception.Message;
            scoped.Log(exception.Message, LogLevel.Error);
        }
        run.Checkpoint(kind is "package" or "install");
    }
}
