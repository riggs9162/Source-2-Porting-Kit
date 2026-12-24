using System.Text.RegularExpressions;
using System.Text.Json.Nodes;

namespace PortingKit.Addons.Porting;

public static partial class VrfExporter
{
    /// <summary>Runs a full export into a project root and returns the viewer's exit code.</summary>
    public static async Task<int> RunExportAsync(string executable, string source, string destination, VrfExportOptions options, PortContext context)
    {
        RequireMode(options.Mode);
        executable = PathText.Native(executable);
        source = PathText.Native(source);
        destination = PathText.Native(destination);
        if (!File.Exists(executable)) throw new VrfRunnerException($"VRF executable not found: {executable}");
        if (!Path.Exists(source)) throw new VrfRunnerException($"Input path does not exist: {source}");
        var paths = options.VpkFilepaths.Where(path => !string.IsNullOrWhiteSpace(path)).ToList();
        options = options with { VpkFilepaths = paths };
        Directory.CreateDirectory(destination);
        var staging = Path.Combine(destination, ".vrf_staging");
        DeleteTree(staging);
        Directory.CreateDirectory(staging);
        var resources = options.Mode == "models" && options.Threads == 1 ? options.Resources : null;
        var blocks = options.Mode == "models" && IsVpk(source) && paths.Count == 1 && paths[0].EndsWith(".vmdl_c", StringComparison.OrdinalIgnoreCase)
            ? await ReadModelBlocksAsync(executable, source, paths[0], options.IncludeAnimations, context) : null;
        var (extraFilters, references) = IsVpk(source) && paths.Count > 0 ? await ResolveReferencesAsync(executable, source, paths, options.Mode, context, blocks, resources) : ([], []);
        var reused = resources is null ? [] : extraFilters.Where(resources.Has).Where(reference => resources.Restore(reference, staging)).ToHashSet(StringComparer.Ordinal);
        if (reused.Count > 0) context.Log($"Reusing {reused.Count} material(s) and texture(s) an earlier model already exported");
        var written = resources is null ? null : new List<string>();
        var code = await RunPassesAsync(BuildCommand(executable, source, staging, options, extraFilters.Where(reference => !reused.Contains(reference))), context, written);
        if (code == 0 && written is not null) resources!.Remember(staging, written, extraFilters);
        if (code != 0)
        {
            context.Log($"VRF exited with code {code}");
            return code;
        }
        if (options.Mode == "models") code = await ExportFromGameAsync(executable, source, staging, references, options, context);
        if (code != 0)
        {
            context.Log($"VRF exited with code {code}");
            return code;
        }
        HoistLooseMaterials(staging, context);
        if (options.Mode == "models")
        {
            if (options.FlattenMaterialsRoot) context.Log("Flatten-to-root enabled: stray images will be swept into materialsrc/ root (stray-image option overridden)");
            else if (!options.KeepStrayImages) PurgeStrayImagesNextToGltf(staging, context);
            else context.Log("Skipping stray-image cleanup (keep_stray_images=True)");
            if (IsVpk(source) && paths.Count > 0) await WriteModelSidecarsAsync(executable, source, staging, options, context, blocks);
        }
        var packages = DetectNestedPackageDirs(staging);
        HoistInnerMaterialsToTop(staging, context);
        ReorganizeToProjectLayout(staging, destination, context);
        DeleteTree(staging);
        var modelsrc = Path.Combine(destination, "modelsrc");
        var materialsrc = Path.Combine(destination, "materialsrc");
        PurgeInnerMaterialsDirs(modelsrc, context);
        PurgeUnreferencedTextures(materialsrc, context);
        PurgeCompiledTextureImages(materialsrc, context);
        PurgeCompiledTextures(materialsrc, context);
        if (packages.Count > 0) FlattenNestedPackages(destination, packages, context);
        if (options.FlattenMaterialsRoot) FlattenMaterialsToRoot(destination, context);
        return code;
    }

    /// <summary>Finds the out-of-tree resources a selection depends on, so their exact paths can join the filter.</summary>
    /// <remarks>Models recurse one level: each discovered VMAT is asked for its VTEX files by exact path. Falling back
    /// to parent folders would pull every unrelated texture sharing the VMAT's folder. Materials under the requested
    /// paths are already targets, so only out-of-tree ones are named, which also keeps the command line short.</remarks>
    /// <returns>The out-of-tree references to add to the filter, and every reference found.</returns>
    private static async Task<(List<string> Extra, List<string> All)> ResolveReferencesAsync(string executable, string source, IReadOnlyList<string> paths, string mode, PortContext context,
        IReadOnlyDictionary<string, string>? blocks = null, ResourceExports? resources = null)
    {
        var prefixes = ExpandVpkFilters(paths);
        var joined = string.Join(',', prefixes);
        List<string> references;
        if (mode == "models")
        {
            context.Log("Resolving model references via `-b RERL`...");
            var first = blocks is null ? await DumpRerlAsync(executable, source, joined, "vmdl_c", context) : References(blocks["RERL"]);
            var materials = first.Where(reference => reference.EndsWith(".vmat", StringComparison.OrdinalIgnoreCase)).ToList();
            var second = new List<string>();
            if (materials.Count > 0)
            {
                context.Log($"Resolving texture references from {materials.Count} material(s)...");
                second = await MaterialReferencesAsync(executable, source, prefixes, materials, resources, context);
            }
            references = first.Concat(second).Distinct().ToList();
        }
        else
        {
            context.Log("Resolving texture references via `-b RERL`...");
            references = await DumpRerlAsync(executable, source, joined, "vmat_c", context);
        }
        if (references.Count == 0)
        {
            context.Log("No references resolved; falling back to parallel-path filter only.");
            return ([], []);
        }
        var extra = ReferencesOutsideFilters(references, prefixes);
        context.Log($"Found {references.Count} referenced resource(s); {references.Count - extra.Count} already inside the requested paths");
        if (extra.Count > 0) context.Log($"Adding {extra.Count} out-of-tree reference(s):");
        foreach (var reference in extra) context.Log($"  - {reference}");
        return (extra, references);
    }

    /// <summary>Exports the materials a pack's models use but do not contain, from the game the pack belongs to.</summary>
    /// <remarks>A Workshop add-on for Half-Life: Alyx ships its own models but can reuse the game's materials, such as
    /// <c>dev/primary_black</c> from <c>core</c>; a game pack can likewise use another of the game's packs. Each pack from
    /// <see cref="GamePacks"/> is asked in search-path order for the materials still missing, with their textures. The viewer
    /// exits with 1 when a pack holds none of them, which only means the search goes on.</remarks>
    private static async Task<int> ExportFromGameAsync(string executable, string source, string staging, List<string> references, VrfExportOptions options, PortContext context)
    {
        List<string> Missing() => references.Where(reference => reference.EndsWith(".vmat", StringComparison.OrdinalIgnoreCase) &&
            !File.Exists(Path.Combine(staging, reference.Replace('/', Path.DirectorySeparatorChar)))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var missing = Missing();
        if (missing.Count == 0) return 0;
        foreach (var pack in GamePacks(source))
        {
            context.Log($"{missing.Count} referenced material(s) are not in {Path.GetFileName(source)}; looking in {pack}");
            var textures = await DumpRerlAsync(executable, pack, string.Join(',', missing), "vmat_c", context);
            var code = await RunPassesAsync(BuildCommand(executable, pack, staging, options with { Mode = "vmats", VpkFilepaths = missing }, textures), context);
            var before = missing.Count;
            missing = Missing();
            if (code != 0 && missing.Count == before) context.Log($"None of them are in {Path.GetFileName(Path.GetDirectoryName(pack))}");
            if (missing.Count == 0) return 0;
        }
        context.Log($"{missing.Count} referenced material(s) were found in no pack: {string.Join(", ", missing)}");
        return 0;
    }

    /// <summary>The packs of the game a pack belongs to, in the search-path order of its <c>gameinfo.gi</c>, without the pack itself.</summary>
    /// <remarks>A pack inside a game's folder belongs to that game. A Workshop item, under
    /// <c>steamapps/workshop/content/&lt;app id&gt;</c>, belongs to the installed game with that app id. The game's own
    /// <c>gameinfo.gi</c> files are read before the engine's <c>core</c> one, so the game's packs come first.</remarks>
    public static List<string> GamePacks(string source)
    {
        var full = Path.GetFullPath(source);
        var parts = full.Split(Path.DirectorySeparatorChar);
        var workshop = Array.FindIndex(parts, part => part.Equals("workshop", StringComparison.OrdinalIgnoreCase));
        string? game = null;
        if (workshop >= 0 && workshop + 2 < parts.Length && parts[workshop + 1].Equals("content", StringComparison.OrdinalIgnoreCase))
            game = VpkUrl.SteamInstallFolder(parts[workshop + 2]) is { } install ? Path.Combine(install, "game") : null;
        else
            for (var folder = Path.GetDirectoryName(full); folder is not null && game is null; folder = Path.GetDirectoryName(folder))
                if (Directory.Exists(folder) && Directory.EnumerateFiles(folder, "gameinfo.gi", SearchOption.TopDirectoryOnly).Any()) game = Path.GetDirectoryName(folder);
        if (game is null || !Directory.Exists(game)) return [];
        var packs = new List<string>();
        var gameinfos = Directory.EnumerateDirectories(game).Select(folder => Path.Combine(folder, "gameinfo.gi")).Where(File.Exists)
            .OrderBy(path => Path.GetFileName(Path.GetDirectoryName(path))!.Equals("core", StringComparison.OrdinalIgnoreCase)).ThenBy(path => path, StringComparer.OrdinalIgnoreCase);
        foreach (var gameinfo in gameinfos)
            foreach (Match match in GameSearchPath().Matches(File.ReadAllText(gameinfo)))
            {
                var pack = Path.Combine(game, match.Groups[1].Value, "pak01_dir.vpk");
                if (File.Exists(pack) && !packs.Contains(pack, StringComparer.OrdinalIgnoreCase) && !pack.Equals(full, StringComparison.OrdinalIgnoreCase)) packs.Add(pack);
            }
        return packs;
    }

    [GeneratedRegex(@"^\s*Game\s+""?([A-Za-z0-9_\-]+)""?\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex GameSearchPath();

    /// <summary>Runs an export, spreading a filter list too long for one command line across several passes.</summary>
    /// <remarks>Passes write into the same staging folder and their outputs are per file, so they compose.</remarks>
    private static async Task<int> RunPassesAsync(List<string> arguments, PortContext context, List<string>? written = null)
    {
        var commands = new List<List<string>> { arguments };
        var at = arguments.IndexOf("-f");
        if (at >= 0)
        {
            var bare = arguments.Where((_, index) => index != at && index != at + 1).ToList();
            var tokens = arguments[at + 1].Split(',');
            var chunks = SplitFilters(bare, tokens);
            if (chunks.Count > 1)
            {
                context.Log($"{tokens.Length} filter path(s) exceed one command line; splitting the export into {chunks.Count} passes");
                commands = chunks.Select(chunk => (List<string>)[.. bare, "-f", string.Join(',', chunk)]).ToList();
            }
        }
        var code = 0;
        for (var pass = 0; pass < commands.Count; pass++)
        {
            if (commands.Count > 1) context.Log($"Export pass {pass + 1}/{commands.Count}");
            var result = await StreamAsync(commands[pass], context, written);
            for (var retry = 1; result.Code != 0 && result.Contended && retry <= ContentionRetries; retry++)
            {
                context.Log($"Source 2 Viewer collided with itself writing a file; exporting again ({retry}/{ContentionRetries})");
                result = await StreamAsync(commands[pass], context, written);
            }
            code = code != 0 ? code : result.Code;
        }
        return code;
    }

    private const int ContentionRetries = 2;

    /// <summary>Runs the viewer and forwards each output line to the log. A launch failure fails this export only;
    /// cancellation is left to propagate.</summary>
    /// <remarks>Source 2 Viewer writes textures on parallel tasks, and a render model and its physics model can both write
    /// the same shared image, such as <c>physics_world.png</c>, at once. The loser fails with a sharing violation and the
    /// whole export exits non-zero, so <see cref="RunPassesAsync"/> runs such a pass again.</remarks>
    /// <returns>The exit code, and whether the viewer reported a file another process was using.</returns>
    private static async Task<(int Code, bool Contended)> StreamAsync(IReadOnlyList<string> arguments, PortContext context, List<string>? written = null)
    {
        context.Check();
        context.Log("Running: " + PathText.Format(arguments));
        var contended = false;
        try
        {
            var result = await context.Processes.RunAsync(new(arguments[0], arguments.Skip(1).ToArray()), line =>
            {
                contended |= line.Text.Contains("because it is being used by another process", StringComparison.Ordinal);
                if (written is not null && ResourceExports.WrittenFile(line.Text) is { } file) written.Add(file);
                context.Log(line.Text);
            }, context.Token);
            return (result.ExitCode, contended);
        }
        catch (Exception exception) when (ExportErrors.IsStart(exception))
        {
            throw new VrfRunnerException(ExportErrors.Start(arguments[0], exception), exception);
        }
    }

    /// <summary>Writes every sidecar while the archive is still at hand, so reorganizing carries them into modelsrc.</summary>
    /// <remarks>Material groups become Source 1 texture groups. The PHYS text holds the real per-bone shapes and joint
    /// limits the merged physics glTF loses. A model whose fidelity data cannot be read keeps its glTF and only loses
    /// the fidelity sidecar, with a warning.</remarks>
    private static async Task WriteModelSidecarsAsync(string executable, string source, string staging, VrfExportOptions options, PortContext context,
        IReadOnlyDictionary<string, string>? ready = null)
    {
        var filter = string.Join(',', ExpandVpkFilters(options.VpkFilepaths));
        var dataDump = await BlockAsync(executable, source, filter, "DATA", context, ready);
        var groups = ParseMaterialGroups(dataDump ?? "");
        if (groups.Count > 0) WriteSkinSidecars(staging, groups, context);
        var metadataDumps = new Dictionary<string, Dictionary<string, string>>();
        var metadata = await DumpModelMetadataAsync(executable, source, filter, context, dataDump, options.IncludeAnimations, metadataDumps, ready);
        if (metadata.Count > 0) WriteMetadataSidecars(staging, metadata, context);
        var physics = await DumpPhysBlocksAsync(executable, source, filter, context, ready);
        if (physics.Count > 0) WritePhysSidecars(staging, physics, context);
        var dumps = new Dictionary<string, Dictionary<string, string>>
        {
            ["DATA"] = ModelDumpSections(dataDump ?? ""), ["PHYS"] = physics, ["MDAT"] = metadataDumps.GetValueOrDefault("MDAT") ?? []
        };
        foreach (var block in new[] { "CTRL", "MRPH" })
            dumps[block] = ModelDumpSections(await BlockAsync(executable, source, filter, block, context, ready) ?? "");
        foreach (var resource in dumps["DATA"].Keys)
        {
            var model = Path.Combine(staging, PathText.Native(Path.ChangeExtension(resource, ".glb")));
            if (!File.Exists(model)) model = Path.ChangeExtension(model, ".gltf");
            if (!File.Exists(model)) continue;
            try
            {
                var blocks = dumps.ToDictionary(pair => pair.Key, pair => pair.Value.GetValueOrDefault(resource, ""));
                ModelFidelity.WriteSidecar(model, blocks, resource, new JsonObject { ["included"] = options.IncludeAnimations, ["additive_composed"] = options.ComposeAdditive });
                await ModelFidelity.PreserveLodsAsync(executable, source, resource, model, context, validator: options.NativeLodValidator);
            }
            catch (Exception exception) when (ExportErrors.IsData(exception))
            {
                context.Warn($"{resource}: model fidelity sidecar failed: {exception.Message}");
            }
        }
    }
}
