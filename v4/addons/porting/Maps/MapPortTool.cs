using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PortingKit.Addons.Porting;

/// <summary>Ports a compiled Source 2 map into one Source 1 VMF and the addon its content needs.</summary>
/// <remarks>
/// <para>Source 2 compiles a map's world into triangle meshes, which Source 1 brushes cannot hold, so every world mesh
/// and every placed prop becomes a static prop. The models go through the Model port with their static variants, which
/// ship no normal map so VRAD's static prop lighting keeps working, and their materials keep <c>env_cubemap</c>
/// reflections. A sky shell seals the map, each Alyx light probe volume becomes a cubemap, and lights, fog, sounds,
/// ropes, particles, props and logic are carried over where Source 1 has an equivalent. Everything dropped or
/// approximated is listed in the map report.</para>
/// <para>World meshes are baked in world space, so their static props sit at the world origin with the compile's
/// quarter turn put back. Each gets an <c>info_lighting</c> at the middle of its geometry, so it picks its cubemap and
/// ambient light from where it really is rather than from the origin.</para>
/// </remarks>
public sealed partial class MapPortTool : ITool
{
    public ToolDefinition Definition { get; } = new("Map port", "Maps",
        "Ports a compiled Source 2 map into one Source 1 VMF: world meshes and props as lit static props, materials with cubemap reflections, lights, fog, cubemaps, sounds, ropes, particles and logic, plus the addon holding the content.",
        [
            new("map", "Map", ParameterKind.Text, Required: true, Description: "vpk:<pack>.vpk:maps/<name>.vmap_c, for example vpk:steam:546560/game/hlvr/maps/startup.vpk:maps/startup.vmap_c."),
            new("project", "Project folder", ParameterKind.Directory, Required: true, Description: "Keeps the extracted sources, the model project, reports, the VMF and the finished addon."),
            new("namespace", "Namespace", ParameterKind.Text, "ports", Description: "Folder inside models and materials, for example my_name/hlvr."),
            new("map_name", "Map name", ParameterKind.Text, Description: "The VMF's name. Leave empty to use the Source 2 map's name."),
            new("resolution", "Maximum texture size", ParameterKind.Choice, "1024", Choices: TextureSize.Choices),
            new("skyname", "Sky", ParameterKind.Text, Description: "The Source 1 sky to use. Leave empty for hlvr_ and the name of the map's first env_sky, as the hlvr_skies add-on names them."),
            new("sky_folder", "Sky add-on", ParameterKind.Directory, Description: "Optional. An addon holding materials/skybox, such as hlvr_skies. The chosen sky's faces are copied from it."),
            new("particles", "Particles", ParameterKind.Lines, Description: "Optional. One per line: a Source 2 effect, an equals sign and the Source 1 particle system to use, for example particles/environment/ambient_paper_debris.vpcf=hlvr_ambient_paper_debris."),
            new("merge", "Extra content", ParameterKind.Lines, Description: "Optional. Folders laid out as addons, one per line, merged into the finished addon, such as a Soundscape port's output or ported particles."),
            new("solid", "Solid props", ParameterKind.Boolean, "true", Description: "Gives world meshes and props their collision, so players and physics objects stand on them. Off leaves the whole map non-solid, which is enough for a backdrop nobody walks through."),
            new("collision_size_limit", "Largest prop with collision", ParameterKind.Integer, "1024", Minimum: 0, Maximum: 65536, Description: "World meshes and props longer than this many units on any side get no collision, because vphysics can crash the game on huge collision meshes. 0 gives every one collision."),
            new("compiler", "studiomdl", ParameterKind.File, Description: "Leave empty to use the tools.studiomdl setting."),
            new("game", "Compiler game folder", ParameterKind.Directory, Description: "The folder holding gameinfo.txt. Leave empty to look beside studiomdl."),
            new("vrf", "Source2Viewer-CLI", ParameterKind.File, Description: "Leave empty to use the tools.vrf setting, then PATH."),
            new("gmod_addons", "Garry's Mod addons folder", ParameterKind.Directory, Description: "Optional. Installs the finished addon here, so the map compiles and loads with its content."),
            new("addon_name", "Addon folder name", ParameterKind.Text, Description: "The installed addon's folder. Leave empty to use the map name."),
            new("parallel", "Models at once", ParameterKind.Integer, "3", Minimum: 1, Maximum: 16),
            new("scene_only", "Scene only", ParameterKind.Boolean, "false", Description: "Keeps only the scene and its lighting: world and props, lights, cubemaps, the fog, ropes and particles. Logic, sounds, triggers, teleports, fades, player starts and scripted props are left out."),
            new("port_models", "Port the models", ParameterKind.Boolean, "true", Description: "Off rewrites the VMF, particles and addon from the models this project already holds, without running the Model port. Rebuilding the kit makes the Model port redo every model, so this keeps entity and particle changes quick.")
        ]);

    /// <summary>A plain lightmapped material every Source 1 game ships, for the hidden lighting anchor.</summary>
    /// <remarks>A ported map is all static props inside a sky shell, so it has no lightmapped faces. Source only turns on
    /// HDR for a map with HDR lightmaps, and VRAD then also leaves the LDR world-light list empty, so dynamic props go
    /// unlit. One small brush below everything, where nobody can see it, gives VRAD lightmaps to write in both modes.</remarks>
    private const string LightmapAnchorMaterial = "CONCRETE/CONCRETEFLOOR001A";

    [GeneratedRegex(@"m_vMinBounds\s*=\s*\[([^\]]*)\]\s*m_vMaxBounds\s*=\s*\[([^\]]*)\]")]
    private static partial Regex PhysicsBounds();

    [GeneratedRegex(@"^\[\d+/\d+\]\s+(\S+)\s*$", RegexOptions.Multiline)]
    private static partial Regex DumpHeader();

    [GeneratedRegex(@"^node\d+_lr\d+_|_im\d+_cb\d+|_vism\d+_mt|_mesh(?=_)")]
    private static partial Regex WorldMeshNoise();

    private const int LongestName = 56;

    /// <summary>A short output name for each of the map's own models, which keeps model paths under the 127
    /// characters a static prop may name. World meshes are called <c>node000_lr0_b9_im1_cb1_vism1_mt_canal_grate01b</c>
    /// and the like; their batch number and material are kept, the rest is noise.</summary>
    private static Dictionary<string, string> ShortNames(MapSource map, IEnumerable<string> models)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var model in models.Where(model => model.StartsWith(map.Folder, StringComparison.OrdinalIgnoreCase)))
        {
            var stem = WorldMeshNoise().Replace(Path.GetFileNameWithoutExtension(model), "").Trim('_');
            if (stem.Length > LongestName) stem = stem[..(LongestName - 9)].TrimEnd('_') + "_" + Digest.Text(model)[..8];
            var name = stem;
            for (var copy = 2; !used.Add(name); copy++) name = $"{stem}_{copy}";
            names[model] = $"maps/{map.Name}/{name}";
        }
        return names;
    }

    public async Task<ToolResult> RunAsync(ToolContext context, ToolArguments arguments, CancellationToken cancellationToken)
    {
        var port = new PortContext(context.Host.Processes, (message, level) => context.Log(message, level), cancellationToken);
        var map = MapSource.Resolve(arguments.Text("map"));
        var project = Path.GetFullPath(arguments.Text("project"));
        var work = Path.Combine(project, "map-source");
        Directory.CreateDirectory(work);
        var vrf = VrfExporter.ResolveExecutable(arguments.Text("vrf"), context.Host.Settings);
        var space = Resources.NormalizeNamespace(arguments.Text("namespace"));
        var mapName = arguments.Text("map_name").Trim().Length > 0 ? arguments.Text("map_name").Trim() : map.Name;
        var notes = new List<string>();

        context.Report(0.02, "Reading entities and world nodes");
        var entities = await map.ReadEntitiesAsync(vrf, work, port);
        var scene = await map.ReadSceneObjectsAsync(vrf, port);
        var blockers = scene.Count(item => item.Model.Contains("blocklight", StringComparison.OrdinalIgnoreCase));
        if (blockers > 0) notes.Add($"Left out {blockers} light-blocker mesh(es): they only shape Source 2's baked lighting and draw nothing");
        scene = scene.Where(item => !item.Model.Contains("blocklight", StringComparison.OrdinalIgnoreCase)).ToList();

        var mapFiles = new HashSet<string>(VpkListing.Files(map.Pack), StringComparer.OrdinalIgnoreCase);
        var propModels = entities.Where(entity => entity.ClassName.StartsWith("prop_", StringComparison.OrdinalIgnoreCase))
            .Select(entity => Resources.Relative(entity.Get("model").Replace("\\\\", "/"))).Where(model => model.EndsWith(".vmdl", StringComparison.OrdinalIgnoreCase));
        var models = scene.Select(item => item.Model).Concat(propModels).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToList();
        var placedOnly = StaticOnlyModels(scene, propModels);
        string PackOf(string model) => mapFiles.Contains(model + "_c") ? map.Pack : map.GamePack;
        var shortNames = ShortNames(map, models);
        string OutputName(string model) => shortNames.TryGetValue(model, out var name) ? name : model + "_c";
        var missing = models.Where(model => PackOf(model).Length == 0).ToList();
        if (missing.Count > 0) throw new InvalidDataException($"The game's shared pack was not found beside the map, and these models are not in the map's pack: {string.Join(", ", missing)}");

        context.Report(0.06, "Exporting materials");
        var materials = new List<string>();
        foreach (var group in models.GroupBy(PackOf))
            materials.AddRange(await MapSource.MaterialsOfAsync(vrf, group.Key, group.Select(model => model + "_c").ToList(), port));
        var materialRoot = await MapMaterials.ExportAsync(vrf, [map.Pack, map.GamePack, map.CorePack], materials.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), work, port);
        var brushBounds = await BrushBoundsAsync(map, entities, vrf, port);

        context.Report(0.1, "Porting models");
        var compiler = Compiler(context, arguments);
        var resolution = TextureSize.Parse(arguments.Text("resolution"));
        var options = new WorkflowOptions
        {
            Sources = string.Join('\n', models.Select(model => $"vpk:{PackOf(model)}:{model}_c")), Project = Path.Combine(project, "models"), Namespace = space,
            MaterialSource = materialRoot, VrfExecutable = arguments.Text("vrf"), Compiler = compiler, Game = Game(compiler, arguments),
            IncludeSourceAnimations = true, EmitNormal = true, FoliageSway = true, Resolution = resolution, StaticVariant = true, StaticResolution = resolution,
            SkyboxVariant = false, CollisionSizeLimit = ModelPortTool.CollisionSizeLimit(arguments.Text("collision_size_limit")), ModelNames = string.Join(Environment.NewLine, shortNames.Select(pair => $"{pair.Key}_c={pair.Value}")),
            StaticOnly = StaticOnlyLines(placedOnly), AnimationCache = Path.Combine(context.Host.StateDirectory, "addons", "porting", "player_animations"),
            CalibrationCache = Path.Combine(context.Host.StateDirectory, "addons", "porting", "compiler_calibration"), SharedCache = ModelPortTool.SharedCache(context)
        };
        var parallel = int.TryParse(arguments.Text("parallel"), out var count) ? Math.Clamp(count, 1, 16) : 3;
        var status = "reused";
        if (arguments.Boolean("port_models"))
        {
            var state = await PortWorkflow.RunAsync(options, new NativeStages(context.Host.Settings), false, port,
                (done, total) => context.Report(0.1 + 0.8 * done / total, $"Models: finished {done} of {total} stages"), parallel);
            if (state.Status == "interrupted") cancellationToken.ThrowIfCancellationRequested();
            var flat = placedOnly.Where(model => IsFlatStaticOnly(options, PortAsset.Create(PackOf(model), model + "_c", OutputName(model)))).ToList();
            if (flat.Count > 0)
            {
                context.Report(0.9, "Building regular models for flat meshes");
                placedOnly.ExceptWith(flat);
                options = options with { StaticOnly = StaticOnlyLines(placedOnly) };
                state = await PortWorkflow.RunAsync(options, new NativeStages(context.Host.Settings), false, port, null, parallel);
                if (state.Status == "interrupted") cancellationToken.ThrowIfCancellationRequested();
            }
            if (state.Status == "incomplete") notes.Add($"Some models did not finish; see {Path.Combine(options.Project, "port-report.md")}. The VMF leaves them out.");
            status = state.Status;
        }

        context.Report(0.92, "Writing the VMF");
        var compiled = Path.Combine(WorkflowPaths.Project(options), "addon");
        PortedModel? Resolve(string resource)
        {
            var asset = PortAsset.Create(PackOf(resource), resource + "_c", OutputName(resource));
            var model = "models/" + WorkflowPaths.Model(options, asset);
            var regular = Path.Combine(compiled, model + ".mdl");
            var statics = Path.Combine(compiled, model + "_static.mdl");
            if (!File.Exists(regular) && !File.Exists(statics)) return null;
            var local = VvdBounds.Read(Path.ChangeExtension(File.Exists(statics) ? statics : regular, ".vvd"));
            var regularPhysics = File.Exists(Path.ChangeExtension(regular, ".phy"));
            var staticPhysics = File.Exists(Path.ChangeExtension(statics, ".phy"));
            return File.Exists(regular)
                ? new PortedModel(model + ".mdl", File.Exists(statics) ? model + "_static.mdl" : model + ".mdl", local, regularPhysics, File.Exists(statics) ? staticPhysics : regularPhysics)
                : new PortedModel(model + "_static.mdl", model + "_static.mdl", local, staticPhysics, staticPhysics);
        }
        var cache = new Dictionary<string, PortedModel?>(StringComparer.OrdinalIgnoreCase);
        PortedModel? Cached(string resource) => cache.TryGetValue(resource, out var found) ? found : cache[resource] = Resolve(resource);

        var addon = Path.Combine(project, "addon");
        var effects = entities.Where(entity => entity.ClassName.Equals("info_particle_system", StringComparison.OrdinalIgnoreCase)).Select(entity => entity.Get("effect_name"))
            .Where(effect => effect.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        context.Report(0.91, "Porting particles");
        var particles = await ParticleAssets.PortAsync(vrf, [map.Pack, map.GamePack, map.CorePack], effects, mapName, space, Math.Min(resolution > 0 ? resolution : 1024, 1024), work, addon, notes, port);
        foreach (var parts in KeyValues.Lines(arguments.Text("particles")).Select(line => line.Split('=', 2)).Where(parts => parts.Length == 2))
            particles[parts[0].Trim()] = parts[1].Trim();
        var skyname = Sky(arguments, entities);
        var inputs = new MapConversionInputs
        {
            Model = Cached, Particle = effect => particles.GetValueOrDefault(effect), BrushBounds = brushBounds,
            FogColor = HorizonColor(arguments.Text("sky_folder"), skyname), SceneOnly = arguments.Boolean("scene_only"), SolidProps = arguments.Boolean("solid")
        };
        var vmfEntities = new List<VmfEntity>();
        var extent = new Bounds();
        var index = 0;
        foreach (var item in scene)
        {
            var model = Cached(item.Model);
            if (model is null)
            {
                notes.Add($"Left out {item.Model}: its model did not port");
                continue;
            }
            var scale = item.Rotation.Scale;
            var uniform = (scale.X + scale.Y + scale.Z) / 3;
            var rotation = item.Rotation.Normalized().Then(Basis.CompiledModelYaw);
            var placed = VvdBounds.Transform(model.Local, new Basis(rotation.Forward * uniform, rotation.Left * uniform, rotation.Up * uniform), item.Origin);
            extent.Add(placed);
            var light = $"lighting_{++index}";
            VmfEntity prop;
            if (model.Local.Points < 4)
            {
                prop = new VmfEntity("prop_dynamic").Set("model", model.Model).Set("solid", "0").Set("DisableBoneFollowers", "1");
                notes.Add($"{item.Model} is a single flat triangle, which VBSP rejects as a static prop, so it is a prop_dynamic");
            }
            else if (Math.Abs(uniform - 1) > 0.01)
            {
                prop = new VmfEntity("prop_dynamic").Set("model", model.Model).Set("modelscale", uniform).Set("solid", "0").Set("DisableBoneFollowers", "1");
                notes.Add($"{item.Model} is scaled by {Vmf.Number(uniform)}; Garry's Mod static props cannot scale, so it is a prop_dynamic and is lit at run time");
            }
            else prop = new VmfEntity("prop_static").Set("model", model.Static).Set("solid", MapEntities.Solid(inputs.SolidProps && model.StaticSolid)).Set("disableshadows", "0").Set("screenspacefade", "0")
                .Set("fademindist", "-1").Set("fademaxdist", "0").Set("lightingorigin", light);
            prop.Set("origin", item.Origin).Set("angles", rotation.ToAngles()).Set("skin", "0");
            if (item.Tint.Length >= 3 && item.Tint.Take(3).Any(value => value is > 0 and < 0.999))
                prop.Set("rendercolor", string.Join(' ', item.Tint.Take(3).Select(value => Math.Round(value * 255).ToString(System.Globalization.CultureInfo.InvariantCulture))));
            vmfEntities.Add(prop);
            if (prop.ClassName == "prop_static") vmfEntities.Add(new VmfEntity("info_lighting").Set("targetname", light).Set("origin", placed.Empty ? item.Origin : placed.Center));
        }
        var converted = MapEntities.Convert(entities, inputs);
        notes.AddRange(inputs.Notes);
        foreach (var entity in converted)
            if (EntityLump.Numbers(entity.Get("origin")) is [var x, var y, var z]) extent.Add(new V3(x, y, z));
        vmfEntities.AddRange(converted);

        var world = new VmfEntity("worldspawn").Set("mapversion", "1").Set("skyname", skyname).Set("maxpropscreenwidth", "-1").Set("detailvbsp", "detail.vbsp")
            .Set("detailmaterial", "detail/detailsprites").Set("comment", $"Ported from {map.Resource} by the Source 2 Porting Kit");
        if (extent.Empty) throw new InvalidDataException("Nothing in the map could be placed, so there is nothing to seal");
        var margin = new V3(256, 256, 256);
        var min = new V3(Math.Floor((extent.Min.X - margin.X) / 16) * 16, Math.Floor((extent.Min.Y - margin.Y) / 16) * 16, Math.Floor((extent.Min.Z - margin.Z) / 16) * 16);
        var max = new V3(Math.Ceiling((extent.Max.X + margin.X) / 16) * 16, Math.Ceiling((extent.Max.Y + margin.Y) / 16) * 16, Math.Ceiling((extent.Max.Z + margin.Z) / 16) * 16);
        world.Brushes.AddRange(Vmf.Shell(min, max, 16, "TOOLS/TOOLSSKYBOX"));
        var anchor = new V3(Math.Round(extent.Center.X / 16) * 16, Math.Round(extent.Center.Y / 16) * 16, min.Z + 16);
        world.Brushes.Add(new VmfBox(anchor, anchor + new V3(16, 16, 16), LightmapAnchorMaterial));
        var vmf = Path.Combine(project, "addon", "mapsrc", mapName + ".vmf");
        Vmf.Write(vmf, world, vmfEntities);

        context.Report(0.95, "Assembling the addon");
        Mirror(Path.Combine(compiled, "models"), Path.Combine(addon, "models"));
        Mirror(Path.Combine(compiled, "materials"), Path.Combine(addon, "materials"));
        CopySky(arguments.Text("sky_folder"), world.Get("skyname"), addon, notes);
        foreach (var folder in KeyValues.Lines(arguments.Text("merge")).Select(line => line.Trim()).Where(line => line.Length > 0))
            if (Directory.Exists(folder)) Mirror(folder, addon);
            else notes.Add($"Extra content folder {folder} does not exist");
        var installed = "";
        var addons = arguments.Text("gmod_addons");
        if (addons.Length > 0)
        {
            var name = arguments.Text("addon_name").Trim().Length > 0 ? arguments.Text("addon_name").Trim() : mapName;
            installed = Path.Combine(addons, name);
            Mirror(addon, installed);
        }
        var report = WriteReport(project, map, mapName, scene.Count, vmfEntities, notes, status, installed);
        var artifacts = new List<Artifact> { new(vmf, "VMF"), new(report, "Map report"), new(addon, "Finished addon", "directory") };
        return new($"Wrote {mapName}.vmf with {vmfEntities.Count(entity => entity.ClassName == "prop_static")} static props and {converted.Count} converted entities",
            artifacts, JsonSerializer.SerializeToElement(new { vmf, models = status, notes = notes.Count, installed }));
    }

    /// <summary>The world meshes that only ever become a <c>prop_static</c>, so the Model port builds just their static variant.</summary>
    /// <remarks>A scaled scene object becomes a <c>prop_dynamic</c> with the regular model, and so does any model a
    /// <c>prop_</c> entity names, so those keep their regular model. A mesh that compiles to one flat triangle is only
    /// found after compiling, and gets its regular model in a second pass.</remarks>
    private static HashSet<string> StaticOnlyModels(IReadOnlyList<SceneObject> scene, IEnumerable<string> propModels)
    {
        var entityModels = propModels.ToHashSet(StringComparer.OrdinalIgnoreCase);
        static bool Unscaled(SceneObject item) => Math.Abs((item.Rotation.Scale.X + item.Rotation.Scale.Y + item.Rotation.Scale.Z) / 3 - 1) <= 0.01;
        return scene.GroupBy(item => item.Model, StringComparer.OrdinalIgnoreCase)
            .Where(group => !entityModels.Contains(group.Key) && group.All(Unscaled)).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static string StaticOnlyLines(IEnumerable<string> models) => string.Join(Environment.NewLine, models.Order(StringComparer.Ordinal).Select(model => model + "_c"));

    /// <summary>Whether a static-only model compiled to one flat triangle, which VBSP rejects as a static prop, so it needs its regular model.</summary>
    private static bool IsFlatStaticOnly(WorkflowOptions options, PortAsset asset)
    {
        var model = Path.Combine(WorkflowPaths.Project(options), "addon", "models", WorkflowPaths.Model(options, asset));
        var statics = model + "_static.vvd";
        return !File.Exists(model + ".mdl") && File.Exists(statics) && VvdBounds.Read(statics).Points < 4;
    }

    /// <summary>Reads the collision bounds of the map's brush entities, which are compiled into their own small models.</summary>
    private static async Task<Dictionary<string, Bounds>> BrushBoundsAsync(MapSource map, IReadOnlyList<MapEntity> entities, string vrf, PortContext context)
    {
        var physics = entities.Select(entity => entity.Get("model").Replace("\\\\", "/").Replace('\\', '/')).Where(model => model.StartsWith("maps/", StringComparison.OrdinalIgnoreCase))
            .Select(model => Path.ChangeExtension(Resources.Relative(model), ".vphys_c")).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var result = new Dictionary<string, Bounds>(StringComparer.OrdinalIgnoreCase);
        if (physics.Count == 0) return result;
        var dump = await PackReads.RunAsync(() => VrfExporter.RunBlockDumpAsync(vrf, map.Pack, string.Join(',', physics), "vphys_c", "DATA", context), context.Token) ?? "";
        var headers = DumpHeader().Matches(dump).ToList();
        for (var at = 0; at < headers.Count; at++)
        {
            var start = headers[at].Index;
            var end = at + 1 < headers.Count ? headers[at + 1].Index : dump.Length;
            var bounds = new Bounds();
            foreach (Match match in PhysicsBounds().Matches(dump[start..end]))
                if (EntityLump.Numbers(match.Groups[1].Value) is [var ax, var ay, var az] && EntityLump.Numbers(match.Groups[2].Value) is [var bx, var by, var bz])
                {
                    bounds.Add(new V3(ax, ay, az));
                    bounds.Add(new V3(bx, by, bz));
                }
            result[Path.ChangeExtension(headers[at].Groups[1].Value.Replace('\\', '/'), null)] = bounds;
        }
        return result;
    }

    private static string Sky(ToolArguments arguments, IReadOnlyList<MapEntity> entities)
    {
        var chosen = arguments.Text("skyname").Trim();
        if (chosen.Length > 0) return chosen;
        var sky = entities.FirstOrDefault(entity => entity.ClassName == "env_sky")?.Get("skyname") ?? entities.FirstOrDefault(entity => entity.ClassName == "worldspawn")?.Get("skyname") ?? "";
        return sky.Length > 0 ? "hlvr_" + Path.GetFileNameWithoutExtension(sky) : "sky_day01_01";
    }

    /// <summary>The average colour of a sky's four side faces, as gamma-space <c>r g b</c> for a fog controller, scaled
    /// by the calibrated fog brightness.</summary>
    /// <remarks>Reads the HDR faces hlvr_skies builds, BGRA8888 with linear value <c>rgb * alpha * 8</c>, where Source 2's
    /// cubemap fog samples the same sky. Empty when the faces are not there.</remarks>
    private static string HorizonColor(string folder, string skyname)
    {
        if (folder.Length == 0) return "";
        var sums = new double[3];
        var count = 0L;
        foreach (var face in new[] { "ft", "bk", "lf", "rt" })
        {
            var path = Path.Combine(folder, "materials", "skybox", $"{skyname}_hdr{face}.vtf");
            if (!File.Exists(path)) return "";
            var texture = Vtf.Read(path);
            if (texture.Format != VtfFormat.BGRA8888 || texture.Mips.Count == 0) return "";
            var pixels = texture.Mips.MaxBy(mip => mip.Length)!;
            for (var at = 0; at + 3 < pixels.Length; at += 4)
            {
                var scale = pixels[at + 3] / 255.0 * 8 / 255.0;
                sums[0] += pixels[at + 2] * scale;
                sums[1] += pixels[at + 1] * scale;
                sums[2] += pixels[at] * scale;
                count++;
            }
        }
        if (count == 0) return "";
        return string.Join(' ', sums.Select(sum => Math.Round(255 * MapEntities.FogBrightness * Math.Pow(Math.Clamp(sum / count, 0, 1), 1 / 2.2)).ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    private static void CopySky(string folder, string skyname, string addon, List<string> notes)
    {
        if (folder.Length == 0) return;
        var skybox = Path.Combine(folder, "materials", "skybox");
        var faces = Directory.Exists(skybox) ? Directory.GetFiles(skybox, skyname + "*").Where(path => Regex.IsMatch(Path.GetFileNameWithoutExtension(path)[skyname.Length..], "^(_hdr)?(bk|dn|ft|lf|rt|up)$")).ToList() : [];
        if (faces.Count == 0)
        {
            notes.Add($"The sky {skyname} is not in {skybox}; the map needs it from another addon");
            return;
        }
        var target = Path.Combine(addon, "materials", "skybox");
        Directory.CreateDirectory(target);
        foreach (var face in faces) CopyIfChanged(face, Path.Combine(target, Path.GetFileName(face)));
    }

    /// <summary>Copies a folder's files into another, writing only files that are new or differ in size or time.</summary>
    private static void Mirror(string from, string to)
    {
        if (!Directory.Exists(from)) return;
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            CopyIfChanged(file, Path.Combine(to, Path.GetRelativePath(from, file)));
    }

    private static void CopyIfChanged(string from, string to)
    {
        var source = new FileInfo(from);
        var target = new FileInfo(to);
        if (target.Exists && target.Length == source.Length && target.LastWriteTimeUtc >= source.LastWriteTimeUtc) return;
        Directory.CreateDirectory(target.DirectoryName!);
        File.Copy(from, to, true);
    }

    private static string WriteReport(string project, MapSource map, string mapName, int sceneObjects, IReadOnlyList<VmfEntity> entities, IReadOnlyList<string> notes, string models, string installed)
    {
        var text = new StringBuilder();
        text.Append($"# Map port: {mapName}\n\nSource: `{map.Resource}` in `{map.Pack}`\n\n");
        text.Append($"- Models: {models}\n- Scene objects placed: {sceneObjects}\n");
        foreach (var group in entities.GroupBy(entity => entity.ClassName).OrderByDescending(group => group.Count()))
            text.Append($"- {group.Key}: {group.Count()}\n");
        if (installed.Length > 0) text.Append($"\nInstalled to `{installed}`.\n");
        text.Append("\n## Dropped and approximated\n\n");
        foreach (var note in notes.Distinct()) text.Append($"- {note}\n");
        var path = Path.Combine(project, "map-report.md");
        Fmt.WriteText(path, text.ToString());
        return path;
    }

    private static string Compiler(ToolContext context, ToolArguments arguments)
    {
        var compiler = arguments.Text("compiler");
        if (compiler.Length == 0) compiler = context.Host.Settings.Get("tools.studiomdl", "");
        return File.Exists(compiler) ? Path.GetFullPath(compiler) : throw new InvalidDataException("Set an existing studiomdl executable, here or in the tools.studiomdl setting.");
    }

    private static string Game(string compiler, ToolArguments arguments)
    {
        var game = arguments.Text("game");
        var install = Path.GetDirectoryName(Path.GetDirectoryName(compiler));
        var resolved = game.Length > 0 ? Studiomdl.ResolveGameArgument(game) : install is null ? null : Studiomdl.ResolveGameDirectory(install);
        return resolved ?? throw new InvalidDataException("Set a compiler game folder containing gameinfo.txt.");
    }
}
