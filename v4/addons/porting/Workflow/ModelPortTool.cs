using System.Globalization;
using System.Text.Json;

namespace PortingKit.Addons.Porting;

/// <summary>Turns Source 2 models into a finished, verified Source 1 addon.</summary>
public sealed class ModelPortTool : ITool
{
    private static readonly string[] Resolutions = TextureSize.Choices;

    public ToolDefinition Definition { get; } = new("Model port", "Models",
        "Ports Source 2 models into a compiled Source 1 addon: props and ragdolls with their textures, skins, LODs, animations and physics. Stages are checkpointed: running a project again resumes it, adds any new models to it, and rebuilds only what changed settings affect.",
        [
            new("sources", "Models", ParameterKind.Lines, Required: true, Description: "One per line: vpk:<vpk path>:<resource>.vmdl_c, a loose .vmdl_c, an exported .glb, or an exported folder."),
            new("project", "Project folder", ParameterKind.Directory, Description: "Keeps editable sources, reports and the finished addon. It must be outside the input folders and the addon folder. Leave empty to keep it in the kit's own folder, named after the namespace."),
            new("namespace", "Namespace", ParameterKind.Text, "ports", Description: "Folder inside models and materials, for example my_addon/props."),
            new("model_type", "Model type", ParameterKind.Choice, "auto", Description: "Auto makes jointed characters ragdolls and everything else a prop.", Choices: ["auto", "prop", "ragdoll"]),
            new("include_animations", "Include source animations", ParameterKind.Boolean, "true"),
            new("animation_list", "Source animations to include", ParameterKind.Lines, Description: "Optional. Clip names to export with the model, one per line, for a model with too many clips to take them all. Leave empty for every clip. Only used when source animations are included."),
            new("source_script", "Source script", ParameterKind.Lines, Description: "Optional. A program on the first line and its arguments on the lines after, run on each model's written sources before they compile, with the sources folder added as the last argument. For changes the port cannot make itself, such as sequences built from the exported clips. It runs again whenever the model compiles again, so it must leave sources it already changed as they are."),
            new("resolution", "Maximum texture size", ParameterKind.Choice, "half", Choices: Resolutions),
            new("emit_normal", "Ship normal maps", ParameterKind.Boolean, "true"),
            new("model_normals", "Model normal maps and Phong masks", ParameterKind.Choice, "full", Description: "Compression breaks highlights and reflections into square blocks. Full stays uncompressed at full size. Half stays uncompressed at half size, a quarter of that space and the same as compressed. Compressed is the smallest and brings the blocks back.", Choices: ["full", "half", "compressed"]),
            new("foliage_sway", "Sway foliage in the wind", ParameterKind.Boolean, "true", Description: "Ports Source 2 foliage wind animation as $treesway. Tree sway cannot move a bumpmapped surface, so swaying materials bake their normal detail into the colour instead of shipping a normal map."),
            new("collision_size_limit", "Largest prop with collision", ParameterKind.Integer, "1024", Minimum: 0, Maximum: 65536, Description: "Props and static props longer than this many units on any side get no collision, because vphysics can crash the game on huge collision meshes. 0 gives every prop collision. Skybox props never get any."),
            new("static_variant", "Also build a static prop", ParameterKind.Boolean, "true", Description: "Adds a separate <name>_static model for models with no physics or one rigid body. It compiles as $staticprop with the source's collision, or one built from the render mesh when the source has none, bakes normal detail into its textures, and uses its own material folder so it keeps VRAD's baked lighting."),
            new("static_resolution", "Static prop maximum texture size", ParameterKind.Choice, "quarter", Choices: Resolutions),
            new("skybox_variant", "Also build a skybox prop", ParameterKind.Boolean, "true", Description: "Adds a separate <name>_skybox model for the same models as the static prop: a static prop shrunk by the skybox scale so it can stand in a 3D skybox, with no collision and its own material folder."),
            new("skybox_scale", "Skybox scale", ParameterKind.Integer, "16", Minimum: 2, Maximum: 128, Description: "The scale set on the map's sky_camera. The skybox prop is this many times smaller than the regular one; 16 is the Source default."),
            new("skybox_resolution", "Skybox prop maximum texture size", ParameterKind.Choice, "eighth", Choices: Resolutions),
            new("create_playermodels", "Also build a playermodel", ParameterKind.Boolean, "false", Description: "Adds a separate <name>_pm model for humanoid characters, on the ValveBiped skeleton with Garry's Mod's player animations, and lists it in the player model menu. The animation sources download once, the first time this runs."),
            new("loop_animations", "Loop animations", ParameterKind.Lines, Description: "Optional. Sequence names to play on a loop whatever the source says, one per line. * loops every sequence."),
            new("extra_skins", "Extra skins", ParameterKind.Lines, Description: "Optional. One per line: a prop's name, a colon and the skins to add, for example citadel_static: damaged. Each new skin starts as copies of the default skin's materials, ready to retexture."),
            new("hard_edges", "Hard edges", ParameterKind.Lines, Description: "Optional. One per line: a model's name, a colon and an angle in degrees, for example vr_shotgun: 40. Its vertex normals are rebuilt so faces meeting past that angle get a hard edge, for sources smoothed into one surface whose flat faces streak. Off by default, because it replaces the authored normals."),
            new("texture_sizes", "Texture sizes", ParameterKind.Lines, Description: "Optional. One per line: a model's name, a colon and the maximum texture size for it in place of the ones above, for example citadel_static: original. A second size after a comma sets its static prop on its own, and a third its skybox prop."),
            new("material_source", "Material folder", ParameterKind.Directory, Description: "Optional. VMATs and textures for models that were exported separately."),
            new("compiler", "studiomdl", ParameterKind.File, Description: "Leave empty to use the tools.studiomdl setting."),
            new("game", "Compiler game folder", ParameterKind.Directory, Description: "The folder holding gameinfo.txt. Leave empty to look beside studiomdl."),
            new("vrf", "Source2Viewer-CLI", ParameterKind.File, Description: "Leave empty to use the tools.vrf setting, then PATH."),
            new("install", "Install into Garry's Mod", ParameterKind.Boolean, "false"),
            new("gmod_addons", "Garry's Mod addons folder", ParameterKind.Directory, Description: "Installing puts the port in a new s2kit_<namespace> addon here."),
            new("addon_folder", "Install into addon folder", ParameterKind.Directory, Description: "Optional. Writes the port straight into this existing addon as it is, for example S:\\Garry's Mod Addons\\Half-Life Alyx Mounts, in place of a new s2kit_ addon. Setting it installs without the switch above. Only changed files are written, files the port does not own are never replaced, and the folder's own addon.json is left alone."),
            new("parallel", "Models at once", ParameterKind.Integer, "3", Minimum: 1, Maximum: 16, Description: "How many models convert and compile side by side. Reading the game's packs always happens one at a time, so a slow game drive is never hit by several reads at once. Lower it if the computer struggles."),
            new("replace_existing", "Replace existing files in the addon folder", ParameterKind.Boolean, "false", Description: "Lets an install into the addon folder replace files this project did not put there, such as an earlier port of the same models. Each replaced file is listed in the log."),
            new("plan_only", "Only plan", ParameterKind.Boolean, "false", Description: "Writes the stage plan and report without converting anything.")
        ]);

    private static int Resolution(string value) => TextureSize.Parse(value);

    /// <summary>The skybox scale setting, or the Source default when a caller leaves it out.</summary>
    private static int SkyboxScale(ToolArguments arguments)
    {
        var text = arguments.Text("skybox_scale").Trim();
        if (text.Length == 0) return 16;
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var scale) && scale is >= 2 and <= 128
            ? scale
            : throw new InvalidDataException("Set the skybox scale to a whole number from 2 to 128, the scale on the map's sky_camera.");
    }

    /// <summary>Reads a collision size limit setting, or the default when a caller leaves it out.</summary>
    public static int CollisionSizeLimit(string value)
    {
        var text = value.Trim();
        if (text.Length == 0) return WorkflowOptions.DefaultCollisionSizeLimit;
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var limit) && limit is >= 0 and <= 65536
            ? limit
            : throw new InvalidDataException("Set the largest prop with collision to a whole number of units from 0 to 65536; 0 gives every prop collision.");
    }

    private static string Compiler(ToolContext context, ToolArguments arguments)
    {
        var compiler = arguments.Text("compiler");
        if (compiler.Length == 0) compiler = context.Host.Settings.Get("tools.studiomdl", "");
        return File.Exists(compiler) ? Path.GetFullPath(compiler) : throw new InvalidDataException("Set an existing studiomdl executable, here or in the tools.studiomdl setting.");
    }

    /// <summary>A StudioMDL CE install keeps its game folder beside <c>bin</c>, so the setting can usually be left empty.</summary>
    private static string Game(string compiler, ToolArguments arguments)
    {
        var game = arguments.Text("game");
        var install = Path.GetDirectoryName(Path.GetDirectoryName(compiler));
        var resolved = game.Length > 0 ? Studiomdl.ResolveGameArgument(game) : install is null ? null : Studiomdl.ResolveGameDirectory(install);
        return resolved ?? throw new InvalidDataException("Set a compiler game folder containing gameinfo.txt.");
    }

    /// <summary>The folder every project shares extractions, material exports and stored files through.</summary>
    public static string SharedCache(ToolContext context) => Path.Combine(context.Host.StateDirectory, "addons", "porting", "shared");

    /// <summary>The kit's own project folder for a namespace, which no other namespace shares.</summary>
    /// <remarks>Slashes become underscores in the folder's name, so <c>my_addon/props/street</c> and
    /// <c>my_addon/props_street</c> ask for the same one. A port that joined the other's project would move its models
    /// to the new namespace and withdraw them from the addon, so the second namespace gets a folder of its own.</remarks>
    public static string NamespaceProject(string projects, string space)
    {
        var folder = Path.Combine(projects, space.Length > 0 ? space.Replace('/', '_') : "ports");
        var owner = PortWorkflow.ProjectNamespace(folder);
        return owner is null || owner == space ? folder : $"{folder}_{Digest.Text(space)[..8]}";
    }

    /// <summary>An empty project folder resolves to one per namespace under the kit's state folder.</summary>
    /// <remarks>A project folder that is, holds or sits inside the addon folder resolves the same way, because editable
    /// sources must never land in the addon. The desktop remembers the last project folder, so this is a common slip.</remarks>
    private static string Project(ToolContext context, ToolArguments arguments)
    {
        var project = arguments.Text("project");
        var addon = arguments.Text("addon_folder");
        var overlaps = project.Length > 0 && addon.Length > 0 && (WorkflowPaths.Within(project, addon) || WorkflowPaths.Within(addon, project));
        if (project.Length > 0 && !overlaps) return project;
        var projects = Path.Combine(context.Host.StateDirectory, "addons", "porting", "projects");
        var fallback = NamespaceProject(projects, Resources.NormalizeNamespace(arguments.Text("namespace")));
        if (overlaps) context.Log($"The project folder overlaps the addon folder, so the project is kept in {fallback} and only the finished files go to the addon.", LogLevel.Warning);
        return fallback;
    }

    public async Task<ToolResult> RunAsync(ToolContext context, ToolArguments arguments, CancellationToken cancellationToken)
    {
        var compiler = Compiler(context, arguments);
        var options = new WorkflowOptions
        {
            Sources = arguments.Text("sources"), Project = Project(context, arguments), Namespace = Resources.NormalizeNamespace(arguments.Text("namespace")),
            ModelType = arguments.Text("model_type"), MaterialSource = arguments.Text("material_source"), VrfExecutable = arguments.Text("vrf"), Compiler = compiler,
            Game = Game(compiler, arguments), IncludeSourceAnimations = arguments.Boolean("include_animations"), EmitNormal = arguments.Boolean("emit_normal"), ModelNormals = arguments.Text("model_normals") is { Length: > 0 } normals ? Enum.Parse<NormalStorage>(normals, ignoreCase: true) : NormalStorage.Full,
            FoliageSway = arguments.Boolean("foliage_sway"),
            Resolution = Resolution(arguments.Text("resolution")), StaticVariant = arguments.Boolean("static_variant"), StaticResolution = Resolution(arguments.Text("static_resolution")),
            SkyboxVariant = arguments.Boolean("skybox_variant"), SkyboxResolution = Resolution(arguments.Text("skybox_resolution")), SkyboxScale = SkyboxScale(arguments),
            CreatePlayermodels = arguments.Boolean("create_playermodels"), AnimationCache = Path.Combine(context.Host.StateDirectory, "addons", "porting", "player_animations"),
            CalibrationCache = Path.Combine(context.Host.StateDirectory, "addons", "porting", "compiler_calibration"), SharedCache = SharedCache(context),
            Install = arguments.Boolean("install") || arguments.Text("addon_folder").Length > 0, GmodAddons = arguments.Text("gmod_addons"), AddonFolder = arguments.Text("addon_folder"),
            ReplaceExisting = arguments.Boolean("replace_existing"),
            LoopAnimations = arguments.Text("loop_animations"), AnimationList = arguments.Text("animation_list"), SourceScript = arguments.Text("source_script"), ExtraSkins = arguments.Text("extra_skins"),
            TextureSizes = arguments.Text("texture_sizes"), HardEdges = arguments.Text("hard_edges"), CollisionSizeLimit = CollisionSizeLimit(arguments.Text("collision_size_limit"))
        };
        var port = new PortContext(context.Host.Processes, (message, level) => context.Log(message, level), cancellationToken);
        var state = await PortWorkflow.RunAsync(options, new NativeStages(context.Host.Settings), arguments.Boolean("plan_only"), port,
            (done, total) => context.Report((double)done / total, $"Finished {done} of {total} stages"), int.TryParse(arguments.Text("parallel"), out var parallel) ? Math.Clamp(parallel, 1, 16) : 3);
        var project = WorkflowPaths.Project(options);
        var complete = state.Tasks.Values.Count(record => record.Status is "success" or "skipped");
        var summary = $"{char.ToUpperInvariant(state.Status[0])}{state.Status[1..]}: {complete}/{state.Tasks.Count} stages complete";
        if (state.Status == "interrupted") cancellationToken.ThrowIfCancellationRequested();
        if (state.Status == "incomplete") throw new InvalidDataException($"{summary}. See {Path.Combine(project, "port-report.md")} for the failed or blocked items.");
        var artifacts = new List<Artifact> { new(Path.Combine(project, "port-report.md"), "Port report"), new(Path.Combine(project, "port-report.json"), "Port report data") };
        var addon = Path.Combine(project, "addon");
        if (Directory.Exists(addon)) artifacts.Add(new(addon, "Finished addon", "directory"));
        return new(summary, artifacts, JsonSerializer.SerializeToElement(new { state.Status, stages = state.Tasks.Count, complete }));
    }
}
