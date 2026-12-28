using System.Text.Json.Nodes;

namespace PortingKit.Addons.Porting;

/// <summary>Runs the real porting stages for a workflow.</summary>
/// <remarks>A regular model and its optional static, skybox, door and player forms are separate outputs: their sources and compiled
/// files never share a path, so a stage failing on one cannot touch or block another. The player and door
/// forms reuse the regular model's materials, because they draw the same surfaces; a door adds its handle's.</remarks>
public sealed class NativeStages(ISettings settings) : IWorkflowStages
{
    private const string MaterialsImplementation = "workflow-materials-1";

    private static string SourcesFor(WorkflowOptions options, PortAsset asset, ModelVariant variant)
    {
        var sources = WorkflowPaths.Sources(options, asset);
        return variant switch
        {
            ModelVariant.Static => Path.Combine(sources, "static"),
            ModelVariant.Skybox => Path.Combine(sources, "skybox"),
            ModelVariant.Player => Path.Combine(sources, "playermodel"),
            ModelVariant.Door => Path.Combine(sources, "door"),
            _ => sources
        };
    }

    private static string MaterialRoot(WorkflowOptions options, ModelVariant variant) => variant switch
    {
        ModelVariant.Static => $"models/{options.Namespace}{Resources.StaticSuffix}",
        ModelVariant.Skybox => $"models/{options.Namespace}{Resources.SkyboxSuffix}",
        _ => $"models/{options.Namespace}"
    };

    private static string Modelname(WorkflowOptions options, PortAsset asset, ModelVariant variant) => variant switch
    {
        ModelVariant.Static => $"{WorkflowPaths.Model(options, asset)}_static.mdl",
        ModelVariant.Skybox => $"{WorkflowPaths.Model(options, asset)}_skybox.mdl",
        ModelVariant.Player => $"{WorkflowPaths.Model(options, asset)}_pm.mdl",
        ModelVariant.Door => $"{WorkflowPaths.Model(options, asset)}_door.mdl",
        _ => $"{WorkflowPaths.Model(options, asset)}.mdl"
    };

    /// <summary>Resolves pasted links, exact compiled models, or exported model sets.</summary>
    public IReadOnlyList<PortAsset> Discover(WorkflowOptions options)
    {
        var entries = KeyValues.Lines(options.Sources).Select(line => line.Trim()).Where(line => line.Length > 0).ToList();
        var names = KeyValues.Lines(options.ModelNames).Select(line => line.Split('=', 2)).Where(parts => parts.Length == 2)
            .ToDictionary(parts => Resources.Relative(parts[0].Trim()), parts => parts[1].Trim(), StringComparer.OrdinalIgnoreCase);
        var (jobs, problems) = VrfExporter.BuildExportJobs(entries);
        if (problems.Count > 0) throw new InvalidDataException(string.Join("\n", problems));
        var assets = new List<PortAsset>();
        foreach (var job in jobs)
        {
            var source = Path.GetFullPath(job.InputPath);
            if (!Path.Exists(source)) throw new InvalidDataException($"Source does not exist: {source}");
            var extension = Path.GetExtension(source).ToLowerInvariant();
            if (extension == ".vpk")
            {
                if (job.VpkFilepaths.Count == 0) throw new InvalidDataException("Select exact VMDL resources inside the VPK");
                foreach (var name in job.VpkFilepaths)
                    foreach (var path in PackModels(source, name))
                        assets.Add(PortAsset.Create(source, path, names.GetValueOrDefault(path, path)));
            }
            else if (extension == ".vmdl_c") assets.Add(PortAsset.Create(source, "", Path.GetFileName(source)));
            else assets.AddRange(ExportedAssets(options, source));
        }
        var unique = assets.GroupBy(asset => asset.Key).Select(group => group.Last()).ToList();
        if (unique.Count == 0) throw new InvalidDataException("No selected model sources were found");
        if (unique.Select(asset => WorkflowPaths.Model(options, asset).ToLowerInvariant()).Distinct().Count() != unique.Count)
            throw new InvalidDataException("Selected resources collide under the output namespace");
        return unique;
    }

    /// <summary>The compiled models one pack selection names: an exact <c>.vmdl_c</c>, or every model under a folder.</summary>
    /// <remarks>A folder such as <c>models/props_street/</c>, the link Source 2 Viewer copies for a folder, includes its
    /// subfolders.</remarks>
    private static IEnumerable<string> PackModels(string pack, string name)
    {
        var path = Resources.Relative(name);
        if (path.EndsWith(".vmdl_c", StringComparison.OrdinalIgnoreCase)) return [path];
        if (Path.GetExtension(path.TrimEnd('/')).Length > 0) throw new InvalidDataException($"Model input must name a .vmdl_c resource or a folder of them: {name}");
        var models = VpkListing.Under(pack, path, ".vmdl_c");
        return models.Count > 0 ? models : throw new InvalidDataException($"No compiled models (.vmdl_c) are in the pack under {name}");
    }

    private static IEnumerable<PortAsset> ExportedAssets(WorkflowOptions options, string source)
    {
        var file = File.Exists(source);
        var root = file ? Path.GetDirectoryName(source)! : source;
        var nested = Path.Combine(root, "modelsrc");
        var modelRoot = Directory.Exists(nested) ? nested : root;
        var materialRoot = options.MaterialSource.Length > 0 ? options.MaterialSource : Path.Combine(root, "materialsrc");
        foreach (var model in new ModelSetScanner(modelRoot).FindSets())
        {
            if (file && !NativePort.PathsEqual(model.RenderPath, source)) continue;
            yield return PortAsset.Create(model.RenderPath, "", Path.GetRelativePath(modelRoot, model.RenderPath).Replace('\\', '/'), Path.GetFullPath(materialRoot));
        }
    }

    /// <summary>Bump when a change to the export makes earlier shared extractions wrong, so every project exports again.</summary>
    private const string ExtractionFormat = "extraction-1";

    private string? exporter;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> extractions = new(StringComparer.Ordinal);

    private string Exporter(WorkflowOptions options) => exporter ??= VrfExporter.ResolveExecutable(options.VrfExecutable, settings);

    private static bool ExportsAnimations(WorkflowOptions options) => options.IncludeSourceAnimations || options.ModelType == "prop";

    /// <summary>The clip names the animation list asks for, in order, without blanks or repeats.</summary>
    private static List<string> AnimationNames(WorkflowOptions options) =>
        KeyValues.Lines(options.AnimationList).Select(line => line.Trim()).Where(line => line.Length > 0).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>Where an asset's extraction lives: in the project, or shared by every project that ports the same resource.</summary>
    /// <remarks>A shared extraction is keyed by the archive's files, the resource, the exporter and whether clips were
    /// asked for, never by the project, so a model another project already extracted is not read from the game again.</remarks>
    private string Extraction(WorkflowOptions options, PortAsset asset)
    {
        if (options.SharedCache.Length == 0 || !asset.CompiledInput) return WorkflowPaths.Extraction(options, asset);
        return extractions.GetOrAdd(asset.Key, _ =>
        {
            var clips = ExportsAnimations(options) && AnimationNames(options).Count > 0 ? "\n" + string.Join(',', AnimationNames(options)) : "";
            var key = Digest.Text($"{ExtractionFormat}\n{asset.Resource.ToLowerInvariant()}\n{ExportsAnimations(options)}\n{PortWorkflow.SourceStamp(asset, Exporter(options))}{clips}")[..16];
            return Path.Combine(Path.GetFullPath(options.SharedCache), "extractions", key);
        });
    }

    /// <summary>Finds the selected render model without accidentally porting its companions.</summary>
    private string RenderSource(WorkflowOptions options, PortAsset asset) => asset.CompiledInput ? RenderSource(asset, Extraction(options, asset)) : asset.Source;

    private static string RenderSource(PortAsset asset, string extraction)
    {
        if (asset.Resource.Length > 0)
        {
            var expected = Path.Combine(extraction, "modelsrc", Path.ChangeExtension(asset.Resource, ".glb").Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(expected)) return expected;
            var laidOut = Path.Combine(extraction, "modelsrc", asset.Relative.Replace('/', Path.DirectorySeparatorChar) + ".glb");
            if (File.Exists(laidOut)) return laidOut;
        }
        var stem = Path.GetFileNameWithoutExtension(asset.Resource.Length > 0 ? asset.Resource : asset.Source);
        var selected = Directory.Exists(extraction) ? Directory.GetFiles(extraction, "*.glb", SearchOption.AllDirectories).Where(path => Path.GetFileNameWithoutExtension(path) == stem).ToList() : [];
        return selected.Count == 1 ? selected[0] : throw new InvalidDataException($"Expected one exported render model for {asset.Relative}; found {selected.Count}");
    }

    private string ModelKind(WorkflowOptions options, PortAsset asset) =>
        options.ModelType != "auto" ? options.ModelType : PropPort.ClassifyModel(RenderSource(options, asset));

    private static JsonObject Descriptor(string directory) => Json.Load(Path.Combine(directory, "build.json"));

    /// <summary>Whether this asset may produce the separate static model.</summary>
    public bool StaticEligible(WorkflowOptions options, PortAsset asset) =>
        Descriptor(WorkflowPaths.Sources(options, asset)).Get("kind").Str() == "prop" && PropPort.StaticEligible(RenderSource(options, asset), options.ModelType == "prop");

    /// <summary>Whether this asset may produce a playermodel: a ragdoll with a complete humanoid skeleton.</summary>
    public bool PlayerEligible(WorkflowOptions options, PortAsset asset)
    {
        if (Descriptor(WorkflowPaths.Sources(options, asset)).Get("kind").Str() != "ragdoll") return false;
        return GltfSkin.Parse(GltfDocument.Read(RenderSource(options, asset))) is { } skin && PlayermodelPort.IsHumanoidSkin(skin);
    }

    /// <summary>Whether this asset may produce a working door: a slab from a game pack, which also holds the handle models.</summary>
    public bool DoorEligible(WorkflowOptions options, PortAsset asset)
    {
        if (!Path.GetExtension(asset.Source).Equals(".vpk", StringComparison.OrdinalIgnoreCase) || !StaticEligible(options, asset)) return false;
        var source = RenderSource(options, asset);
        return DoorPort.Eligible(source, Path.Combine(WorkflowPaths.Sources(options, asset), Path.GetFileNameWithoutExtension(source) + ".smd"));
    }

    /// <summary>The handle models a door takes from the pack its slab came from.</summary>
    private static List<PortAsset> DoorHandles(PortAsset asset) =>
        DoorPort.HandleResources.Select(resource => PortAsset.Create(asset.Source, resource, resource)).ToList();

    /// <summary>Exports the door handles from the slab's pack. Every door shares one export of each.</summary>
    private async Task<List<string>> ExtractHandlesAsync(WorkflowOptions options, PortAsset asset, PortContext context)
    {
        var sources = new List<string>();
        foreach (var handle in DoorHandles(asset))
        {
            await PackReads.ExclusiveAsync("door-handle-" + handle.Key, async () =>
            {
                if (options.SharedCache.Length > 0 || !Directory.Exists(Extraction(options, handle))) await ExtractAsync(options, handle, context);
                return true;
            }, context.Token);
            sources.Add(RenderSource(options, handle));
        }
        return sources;
    }

    public async Task<IReadOnlyList<string>> CalibrateAsync(WorkflowOptions options, PortContext context)
    {
        var project = WorkflowPaths.Project(options);
        var game = Studiomdl.CompilerGame(project, options.Game);
        await Task.Run(() => PhyAudit.CalibrateCompiler(options.Compiler, game, Path.Combine(project, "calibration"), context, options.CalibrationCache), context.Token);
        return [Path.Combine(project, "calibration", "compiler_calibration.json")];
    }

    private async Task Export(WorkflowOptions options, PortAsset asset, string destination, bool animations, PortContext context)
    {
        var export = new VrfExportOptions
        {
            VpkFilepaths = asset.Resource.Length > 0 ? [asset.Resource] : [], Threads = 1, IncludeAnimations = animations, ComposeAdditive = animations,
            AnimationList = animations ? AnimationNames(options) : [],
            NativeLodValidator = RagdollAppearance.ValidateNativeLodMesh,
            Resources = options.SharedCache.Length > 0 && asset.Resource.Length > 0 ? ResourceExports.For(options.SharedCache, PortWorkflow.SourceStamp(asset, Exporter(options))) : null
        };
        var code = await PackReads.RunAsync(() => VrfExporter.RunExportAsync(Exporter(options), asset.Source, destination, export, context), context.Token);
        context.Check();
        if (code != 0) throw new InvalidDataException($"Source 2 Viewer exited with {code}");
    }

    /// <summary>Exports one asset into <paramref name="destination"/>, which must not exist yet.</summary>
    /// <remarks>Props always keep their authored clips. Ragdolls keep them only when requested, so an automatic export
    /// without clips is repeated with them once the model turns out to be an animated prop.</remarks>
    private async Task ExportInto(WorkflowOptions options, PortAsset asset, string destination, PortContext context)
    {
        var animations = ExportsAnimations(options);
        await Export(options, asset, destination, animations, context);
        var kind = options.ModelType != "auto" ? options.ModelType : PropPort.ClassifyModel(RenderSource(asset, destination));
        if (!animations && kind == "prop" && PropPort.IsSkinned(RenderSource(asset, destination)))
        {
            context.Log("Animated prop detected; exporting again with its authored clips");
            Directory.Delete(destination, true);
            await Export(options, asset, destination, true, context);
        }
    }

    private static List<string> FilesUnder(string directory) => Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList();

    public Task<IReadOnlyList<string>> ExtractAsync(WorkflowOptions options, PortAsset asset, PortContext context) => ExtractAsync(options, asset, [], context);

    /// <summary>Exports one asset on its own, so an unrelated resource cannot block it.</summary>
    /// <remarks>The export lands in a temporary folder and replaces the previous one only once it is complete. A shared
    /// extraction is reused when its recorded files still match. When it is missing, a verified extraction this project
    /// made before the cache existed is moved in rather than read from the game again.</remarks>
    public async Task<IReadOnlyList<string>> ExtractAsync(WorkflowOptions options, PortAsset asset, IReadOnlyCollection<string> previous, PortContext context)
    {
        var destination = Extraction(options, asset);
        if (options.SharedCache.Length == 0)
        {
            var fresh = $"{destination}-export-{DateTime.UtcNow.Ticks}";
            try
            {
                await ExportInto(options, asset, fresh, context);
                if (Directory.Exists(destination)) Directory.Delete(destination, true);
                Directory.Move(fresh, destination);
            }
            finally
            {
                if (Directory.Exists(fresh)) Directory.Delete(fresh, true);
            }
            return FilesUnder(destination);
        }
        return await PackReads.ExclusiveAsync(destination, async () =>
        {
            var manifest = destination + ".json";
            if (SharedExtraction(destination, manifest) is { } reused)
            {
                context.Log("Reusing the extraction another port already made");
                return reused;
            }
            var parent = Path.GetDirectoryName(destination)!;
            Directory.CreateDirectory(parent);
            var temporary = Path.Combine(parent, ".export-" + Guid.NewGuid().ToString("N")[..12]);
            try
            {
                var legacy = WorkflowPaths.Extraction(options, asset);
                if (!Adopt(legacy, previous, temporary)) await ExportInto(options, asset, temporary, context);
                else context.Log("Moved this project's earlier extraction into the shared cache");
                var inventory = new JsonObject();
                foreach (var path in FilesUnder(temporary)) inventory[Path.GetRelativePath(temporary, path).Replace('\\', '/')] = Digest.File(path);
                if (File.Exists(manifest)) File.Delete(manifest);
                if (Directory.Exists(destination)) Directory.Delete(destination, true);
                Directory.Move(temporary, destination);
                Json.Save(manifest, new JsonObject { ["version"] = 1, ["source"] = asset.Source, ["resource"] = asset.Resource, ["files"] = inventory });
            }
            finally
            {
                if (Directory.Exists(temporary)) Directory.Delete(temporary, true);
            }
            return SharedExtraction(destination, manifest) ?? throw new InvalidDataException($"The shared extraction did not verify after export: {destination}");
        }, context.Token);
    }

    /// <summary>The files of a complete shared extraction, or null unless every recorded file is there with its recorded bytes.</summary>
    private static IReadOnlyList<string>? SharedExtraction(string directory, string manifest)
    {
        if (!File.Exists(manifest) || !Directory.Exists(directory)) return null;
        try
        {
            var recorded = Json.Load(manifest).Get("files").Obj();
            var files = FilesUnder(directory);
            if (files.Count != recorded.Count) return null;
            foreach (var path in files)
                if (recorded.Get(Path.GetRelativePath(directory, path).Replace('\\', '/')).Str() != Digest.File(path)) return null;
            return files;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or KeyNotFoundException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Moves a project's own earlier extraction to <paramref name="target"/> when every one of its files was
    /// verified against the hashes its stage recorded.</summary>
    private static bool Adopt(string legacy, IReadOnlyCollection<string> previous, string target)
    {
        if (previous.Count == 0 || !Directory.Exists(legacy) || !previous.All(path => WorkflowPaths.Within(path, legacy))) return false;
        if (FilesUnder(legacy).Count != previous.Count) return false;
        try
        {
            Directory.Move(legacy, target);
        }
        catch (IOException)
        {
            return false;
        }
        var parent = Path.GetDirectoryName(legacy);
        if (parent is not null && !Directory.EnumerateFileSystemEntries(parent).Any()) Directory.Delete(parent);
        return true;
    }

    /// <summary>Writes prop or ragdoll sources and keeps their complete conversion audit.</summary>
    public async Task<IReadOnlyList<string>> ConvertAsync(WorkflowOptions options, PortAsset asset, ModelVariant variant, PortContext context)
    {
        var handles = variant == ModelVariant.Door ? await ExtractHandlesAsync(options, asset, context) : [];
        return await Task.Run(() => Convert(options, asset, variant, handles, context), context.Token);
    }

    private IReadOnlyList<string> Convert(WorkflowOptions options, PortAsset asset, ModelVariant variant, IReadOnlyList<string> handles, PortContext context)
    {
        var source = RenderSource(options, asset);
        var destination = SourcesFor(options, asset, variant);
        var modelname = Modelname(options, asset, variant);
        var cdmaterials = MaterialRoot(options, variant) + "/";
        var kind = variant switch { ModelVariant.Static or ModelVariant.Skybox or ModelVariant.Door => "prop", ModelVariant.Player => "ragdoll", _ => ModelKind(options, asset) };
        var calibration = Path.Combine(WorkflowPaths.Project(options), "calibration", "compiler_calibration.json");
        var friction = File.Exists(calibration) ? Json.Load(calibration).Get("friction_compile_scale").Dbl(1.0) : 1.0;
        var overrides = ModelOverrides.For(options, asset);
        if (overrides.ExtraSkins.Count > 0 && kind != "prop" && variant != ModelVariant.Player)
            throw new InvalidDataException($"Extra skins can be added to props only; {asset.Relative} ports as a {kind}.");
        string qc;
        string? animationQc = null;
        List<string> files, warnings;
        JsonObject report;
        if (variant == ModelVariant.Player)
            (qc, animationQc, files, report, warnings) = PlayermodelPort.Port(source, destination, modelname, cdmaterials, options.AnimationCache.Length > 0 ? options.AnimationCache : null, friction, options.IncludeSourceAnimations, context);
        else if (kind == "prop")
            (qc, files, report, warnings) = PropPort.Port(source, destination, modelname, cdmaterials, context, variant is ModelVariant.Static or ModelVariant.Skybox, overrides,
                variant == ModelVariant.Skybox ? options.SkyboxScale : 0, MaterialSources(options, asset), options.SourceFacing);
        else (qc, files, report, warnings) = RagdollPort.Port(source, destination, modelname, cdmaterials, options.IncludeSourceAnimations, friction, context, overrides);
        if (variant != ModelVariant.Player && asset.CompiledInput && options.MaterialSource.Length == 0)
            warnings.AddRange(QcWriter.AddRenderFlags(qc, VmatParser.ParseAll(VmatParser.FindVmats(MaterialSources(options, asset)))));
        if (variant == ModelVariant.Door) DoorPort.Build(new(qc, files, report, warnings), source, handles, options.DoorSoundPrefix, cdmaterials, context);
        var descriptor = Path.Combine(destination, "build.json");
        Json.Save(descriptor, new JsonObject
        {
            ["modelname"] = modelname, ["qcs"] = new JsonArray((animationQc is null ? [qc] : new[] { animationQc, qc }).Select(path => (JsonNode?)path).ToArray()),
            ["source"] = source, ["kind"] = kind, ["static_variant"] = variant == ModelVariant.Static, ["skybox_variant"] = variant == ModelVariant.Skybox, ["door_variant"] = variant == ModelVariant.Door, ["playermodel"] = variant == ModelVariant.Player,
            ["report"] = report.DeepClone(), ["warnings"] = new JsonArray(warnings.Select(warning => (JsonNode?)warning).ToArray())
        });
        return [.. files, descriptor];
    }

    private string MaterialSources(WorkflowOptions options, PortAsset asset)
    {
        if (options.MaterialSource.Length > 0) return options.MaterialSource;
        return asset.CompiledInput ? Path.Combine(Extraction(options, asset), "materialsrc") : asset.MaterialRoot;
    }

    private static List<(string Relative, string Path)> SelectMaterials(string root, JsonObject required)
    {
        var paths = Directory.Exists(root) ? Directory.GetFiles(root, "*.vmat", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList() : [];
        var selected = paths.ConvertAll(path => (Path.ChangeExtension(Path.GetRelativePath(root, path), null).Replace('\\', '/'), path));
        if (required.Count > 0)
        {
            selected = [];
            var missing = new List<string>();
            foreach (var key in required.Select(pair => Resources.Token(pair.Key)).Distinct().Order(StringComparer.Ordinal))
            {
                var candidates = new[] { key, key.Replace("/materials/", "/").Replace("/material/", "/") }
                    .Select(name => Path.Combine(root, name + ".vmat")).Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists).ToList();
                if (candidates.Count > 1) throw new InvalidDataException($"Ambiguous extracted material resource: {key}");
                if (candidates.Count == 1) selected.Add((key, candidates[0]));
                else missing.Add(key);
            }
            if (missing.Count > 0) throw new InvalidDataException("Missing referenced VMATs: " + string.Join(", ", missing));
        }
        return selected.Count > 0 ? selected : throw new InvalidDataException($"No referenced VMAT materials were found under {root}");
    }

    private static List<(string Relative, string Path, string Root)> Rooted(string root, JsonObject required) =>
        SelectMaterials(root, required).ConvertAll(item => (item.Relative, item.Path, root));

    /// <summary>Converts full resource-relative material paths into an isolated addon payload.</summary>
    /// <remarks>The static form obeys Source 1's static-prop lighting rules: normal detail is baked into the base
    /// texture and no $bumpmap, $normalmap or $phong reaches any skin, because any one of them discards the
    /// vertex lighting VRAD baked. Cubemap reflections, masks, metal darkening, opacity, tint and emission all
    /// stay. Its folder is separate, so the two lighting setups can never overwrite each other.
    /// <para>The skybox form is lit the same way and gets its own folder for its own texture size. It never sways: tree
    /// sway moves vertices by world-unit distances, which a model shrunk for the skybox would multiply.</para></remarks>
    public async Task<IReadOnlyList<string>> MaterialsAsync(WorkflowOptions options, PortAsset asset, ModelVariant variant, PortContext context)
    {
        var skyboxVariant = variant == ModelVariant.Skybox;
        var staticVariant = variant == ModelVariant.Static || skyboxVariant;
        var door = variant == ModelVariant.Door;
        var destination = SourcesFor(options, asset, variant);
        var payload = WorkflowPaths.Payload(options, asset);
        var report = Descriptor(destination).Get("report");
        var handles = report.Get("door").Get("handle_materials").Obj();
        var required = report.Get("material_map").Obj();
        if (door) required = new(required.Where(pair => handles.ContainsKey(pair.Key)).Select(pair => KeyValuePair.Create(pair.Key, pair.Value?.DeepClone())));
        var aliases = door ? [] : report.Get("material_aliases").Obj();
        foreach (var (alias, source) in aliases)
        {
            Resources.Relative(alias);
            if (!required.ContainsKey(Resources.Token(source.Str()))) throw new InvalidDataException($"Unmapped material source for compiler alias {alias}: {source.Str()}");
        }
        var selected = door
            ? handles.GroupBy(pair => pair.Value.Int()).SelectMany(group => Rooted(MaterialSources(options, DoorHandles(asset)[group.Key]), new(group.Select(pair => KeyValuePair.Create(pair.Key, pair.Value?.DeepClone()))))).ToList()
            : Rooted(MaterialSources(options, asset), required);
        var folder = MaterialRoot(options, variant);
        if (required.Select(pair => Resources.UnderRoot(folder, pair.Value.Str())).Distinct(StringComparer.Ordinal).Count() != required.Count)
            throw new InvalidDataException("Material resources collide under the output namespace");
        var written = new List<string>();
        var audits = new JsonArray();
        var compiled = asset.CompiledInput && options.MaterialSource.Length == 0;
        var overrides = ModelOverrides.For(options, asset);
        var clamp = variant switch
        {
            ModelVariant.Skybox => overrides.SkyboxResolution ?? options.SkyboxResolution,
            ModelVariant.Static => overrides.StaticResolution ?? options.StaticResolution,
            _ => overrides.Resolution ?? options.Resolution
        };
        var signature = compiled ? PortWorkflow.SourceStamp(asset, Exporter(options)) : "";
        var legacySignature = compiled && options.SharedCache.Length > 0 ? PortWorkflow.InputSignature(options, [asset]) : "";
        (List<string> Notes, string Shader) BuildMaterial(VmatEntry entry, string source, string target, (double U, double V) layerScale)
        {
            var identity = signature.Length == 0 || options.SharedCache.Length == 0 ? "" : string.Join('\n', signature, source, folder, target, variant, layerScale, clamp, options.EmitNormal, options.FoliageSway, options.ModelNormals);
            return BuiltMaterials.GetOrBuild(identity, payload, written, context, () => ConvertMaterial(entry, target, layerScale));
        }
        (MaterialResult Result, string Shader) ConvertMaterial(VmatEntry entry, string target, (double U, double V) layerScale)
        {
            var cut = target.LastIndexOf('/');
            var materialPath = cut >= 0 ? $"{folder}/{target[..cut]}" : folder;
            var sway = options.FoliageSway && !skyboxVariant ? entry.Sway : null;
            var unlit = entry.Unlit || entry.Additive && entry.Has("selfillum") && entry.EnergyField is null;
            var material = new MaterialOptions
            {
                ClampSize = clamp, EmitNormal = !staticVariant && sway is null && !unlit && options.EmitNormal && entry.Has("normal"), BakeNormalDetail = staticVariant || sway is not null,
                Translucent = entry.Translucent, Alphatest = entry.Alphatest, Tintable = entry.Tintable,
                AlphatestReference = entry.AlphatestReference ?? 0.5, TwoSided = entry.TwoSided, HalfLambert = entry.WrapLighting, Sway = sway,
                TexCoordScale = (entry.TexCoordScale.U * layerScale.U, entry.TexCoordScale.V * layerScale.V),
                TexCoordOffset = (entry.TexCoordOffset.U * layerScale.U, entry.TexCoordOffset.V * layerScale.V), TexCoordScroll = entry.TexCoordScroll, Additive = entry.Additive,
                DetailMode = entry.DetailMode, DetailScale = entry.DetailScale, DetailOffset = entry.DetailOffset, DetailRotation = entry.DetailRotation,
                DetailBlendFactor = entry.DetailBlendFactor, Unlit = unlit, Shader = unlit ? "UnlitGeneric" : "VertexLitGeneric", NormalStorage = options.ModelNormals
            };
            var result = MaterialBuilder.Build(entry.ToSource(), Path.Combine(payload, "materials", materialPath.Replace('/', Path.DirectorySeparatorChar)), target[(cut + 1)..], materialPath, material, context);
            return (result, material.Shader);
        }
        foreach (var (relative, path, root) in selected)
        {
            context.Check();
            VmatEntry entry;
            JsonObject provenance;
            if (compiled)
            {
                List<string> sources;
                (entry, provenance, sources) = await SemanticMaterials.Resolve(relative + ".vmat", path, root, asset.Source,
                    options.SharedCache.Length > 0 ? options.SharedCache : WorkflowPaths.Project(options), Exporter(options), signature, MaterialsImplementation, context,
                    options.SharedCache.Length > 0 ? WorkflowPaths.Project(options) : "", legacySignature);
                written.AddRange(sources);
            }
            else
            {
                entry = VmatParser.Parse(path, root, root);
                provenance = SemanticMaterials.MaterialProvenance(entry);
                provenance["mode"] = options.MaterialSource.Length > 0 ? "explicit_material_source" : "exported_vmat";
            }
            if (!entry.Buildable) throw new InvalidDataException($"No resolved base color for {path}");
            var target = Resources.UnderRoot(folder, Resources.Relative(required.Get(relative).Str(relative)));
            var (notes, shader) = BuildMaterial(entry, relative, target, (1.0, 1.0));
            if (report.Get("material_layers").Obj().Any(pair => Resources.Token(pair.Value.Get("source").Str()) == relative))
                notes.Add($"The faces Source 2 paints with this blend's second layer use {target}{PaintedLayers.Suffix} instead");
            var unknown = VmatCoverage.UnknownKeys(entry);
            if (unknown.Count > 0) context.Warn($"{relative} ({entry.Shader}) has parameters the kit does not translate yet: {string.Join(", ", unknown)}");
            audits.Add(new JsonObject
            {
                ["source"] = relative, ["target"] = target, ["status"] = "adapted",
                ["notes"] = new JsonArray(entry.Warnings.Concat(notes).Select(note => (JsonNode?)note).ToArray()),
                ["shader"] = entry.Shader, ["target_shader"] = shader, ["coverage"] = VmatCoverage.Report(entry), ["source_provenance"] = provenance
            });
        }
        foreach (var (layer, item) in (door ? [] : report.Get("material_layers").Obj()).OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            context.Check();
            var source = Resources.Token(item.Get("source").Str());
            var (_, path, root) = selected.FirstOrDefault(item => item.Relative == source);
            if (path is null) throw new InvalidDataException($"Painted layer {layer} has no exported VMAT {source}");
            var layers = VmatParser.ParseLayers(path, root, root);
            if (layers.Count != 2 || !layers[1].Buildable) throw new InvalidDataException($"Painted layer {layer} needs a second layer in {source}");
            var entry = layers[1];
            var target = Resources.UnderRoot(folder, Resources.Relative(layer));
            var (notes, shader) = BuildMaterial(entry, source, target, VmatParser.TwoWayLayerScale(path));
            var faces = item.Get("faces").Int();
            audits.Add(new JsonObject
            {
                ["source"] = source, ["layer"] = "B", ["target"] = target, ["status"] = "approximated",
                ["notes"] = new JsonArray(entry.Warnings.Append(PaintedLayerNote(faces)).Concat(notes).Select(note => (JsonNode?)note).ToArray()),
                ["shader"] = entry.Shader, ["target_shader"] = shader, ["coverage"] = VmatCoverage.Report(entry), ["painted_faces"] = faces,
                ["source_provenance"] = SemanticMaterials.MaterialProvenance(entry)
            });
        }
        var aliasAudits = WriteAliases(payload, folder, required, aliases, audits, written, context);
        var reportPath = Path.Combine(destination, "material-report.json");
        Json.Save(reportPath, new JsonObject { ["materials"] = audits, ["aliases"] = aliasAudits });
        written.Add(reportPath);
        return written;
    }

    /// <summary>The material report's account of how a painted blend's second layer reaches Source 1.</summary>
    private static string PaintedLayerNote(int faces) =>
        $"Painted layer B of a Source 2 two-way blend, shown on the {faces} face(s) whose centre Source 2 paints past the blend mask. " +
        "VertexLitGeneric has no second layer, so the paint edge follows whole triangles instead of the mask's pixels and has no soft fade.";

    private static JsonArray WriteAliases(string payload, string folder, JsonObject required, JsonObject aliases, JsonArray audits, List<string> written, PortContext context)
    {
        string Vmt(string token) => Path.Combine(payload, "materials", (folder + "/" + token + ".vmt").Replace('/', Path.DirectorySeparatorChar));
        var originals = audits.Select(entry => Vmt(entry.Get("target").Str())).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new JsonArray();
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (alias, value) in aliases.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            context.Check();
            var token = Resources.Token(alias);
            var source = Resources.Token(value.Str());
            if (seen.TryGetValue(token, out var known) && known != source) throw new InvalidDataException($"Conflicting compiler material alias: {token}");
            seen[token] = source;
            var sourceTarget = Resources.UnderRoot(folder, Resources.Relative(required.Get(source).Str()));
            var content = File.ReadAllBytes(Vmt(sourceTarget));
            var target = Vmt(Resources.UnderRoot(folder, token));
            if (originals.Contains(target) && !File.ReadAllBytes(target).AsSpan().SequenceEqual(content))
                throw new InvalidDataException($"Compiler material alias replaces another source material: {token}");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            SharedFiles.Unshare(target);
            File.WriteAllBytes(target, content);
            written.Add(target);
            result.Add(new JsonObject
            {
                ["target"] = token, ["source"] = source, ["source_target"] = sourceTarget, ["status"] = "generated", ["vmt_bytes_preserved"] = true, ["additional_textures"] = 0
            });
        }
        return result;
    }

    /// <summary>The source script's command and arguments, one per line, without blank lines.</summary>
    public static List<string> SourceScriptLines(WorkflowOptions options) =>
        KeyValues.Lines(options.SourceScript).Select(line => line.Trim()).Where(line => line.Length > 0).ToList();

    /// <summary>Copies a model's sources into the folder the source script works on, skipping files already there unchanged.</summary>
    /// <remarks>The script never edits the converter's own files, so a resume still finds them intact and does not
    /// convert the model again. A file the script changed differs from its source and is copied back before each run.</remarks>
    private static string MirrorSources(string destination)
    {
        var work = destination + "_scripted";
        foreach (var source in Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(destination, source);
            if (relative.StartsWith("compiler-backups", StringComparison.OrdinalIgnoreCase)) continue;
            var target = Path.Combine(work, relative);
            var from = new FileInfo(source);
            var to = new FileInfo(target);
            if (to.Exists && to.Length == from.Length && to.LastWriteTimeUtc == from.LastWriteTimeUtc) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target, true);
            File.SetLastWriteTimeUtc(target, from.LastWriteTimeUtc);
        }
        return work;
    }

    /// <summary>Runs the source script, if one is set, on a copy of a model's sources, failing the compile when it fails.</summary>
    /// <returns>The folder to compile from: the script's copy, or the sources themselves when no script is set.</returns>
    private static async Task<string> RunSourceScriptAsync(WorkflowOptions options, string destination, PortContext context)
    {
        var lines = SourceScriptLines(options);
        if (lines.Count == 0) return destination;
        var work = MirrorSources(destination);
        var arguments = lines.Skip(1).Append(work).ToList();
        context.Log($"source script: {lines[0]} {string.Join(' ', arguments)}");
        var result = await context.Processes.RunAsync(new(lines[0], arguments, work), line => context.Log(line.Text, line.IsError ? LogLevel.Warning : LogLevel.Info), context.Token);
        if (result.ExitCode != 0) throw new InvalidDataException($"The source script exited with {result.ExitCode}: {lines[0]}");
        return work;
    }

    /// <summary>Compiles a prop again with simpler and simpler collision, returning the QC that worked or null.</summary>
    private static async Task<string?> RetryCollisionAsync(WorkflowOptions options, string qc, string game, PortContext context)
    {
        foreach (var grid in CollisionRetry.Grids)
        {
            if (CollisionRetry.Write(qc, grid) is not { } retry) return null;
            context.Warn($"The compiler could not build this model, so it is compiled again with its collision {CollisionRetry.Describe(grid)}");
            if (await Studiomdl.CompileQcAsync(retry, options.Compiler, game, context)) return retry;
            context.Check();
        }
        return null;
    }

    /// <summary>Compiles, checks and stages exactly this model's runtime files.</summary>
    public async Task<IReadOnlyList<string>> CompileAsync(WorkflowOptions options, PortAsset asset, ModelVariant variant, PortContext context)
    {
        var destination = SourcesFor(options, asset, variant);
        var payload = WorkflowPaths.Payload(options, asset);
        var descriptor = Descriptor(destination);
        var game = Studiomdl.CompilerGame(WorkflowPaths.Project(options), options.Game, payload);
        var written = new List<string>();
        var physicsAudits = new JsonArray();
        var modelAudits = new JsonArray();
        var work = variant == ModelVariant.Regular ? await RunSourceScriptAsync(options, destination, context) : destination;
        foreach (var name in descriptor.Get("qcs").Arr())
        {
            var qc = Path.Combine(work, Path.GetRelativePath(destination, name.Str()));
            if (!await Studiomdl.CompileQcAsync(qc, options.Compiler, game, context))
            {
                context.Check();
                qc = (descriptor.Get("kind").Str() == "prop" ? await RetryCollisionAsync(options, qc, game, context) : null) ?? throw new InvalidDataException($"Compiler failed: {qc}");
            }
            var mdl = Studiomdl.ModelPathFor(qc, game) ?? throw new InvalidDataException($"The QC names no model: {qc}");
            var geometry = Studiomdl.HasGeometry(qc);
            var check = Studiomdl.CheckCompiledModel(mdl, geometry);
            if (!check.Ok) throw new InvalidDataException(string.Join("; ", check.Problems()));
            var outputs = new List<string> { mdl };
            outputs.AddRange(Studiomdl.Shipped(check.Siblings.Keys));
            if (geometry) await CompiledStage.FinalizeAsync(options, descriptor, destination, qc, mdl, payload, physicsAudits, modelAudits, context);
            var ani = Path.ChangeExtension(mdl, ".ani");
            if (File.Exists(ani)) outputs.Add(ani);
            foreach (var source in outputs)
            {
                var target = Path.Combine(payload, Path.GetRelativePath(game, source));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                SharedFiles.Unshare(target);
                File.Copy(source, target, true);
                written.Add(target);
            }
        }
        written.AddRange(CompiledStage.CopyDrivers(descriptor, payload));
        JsonObject? playerAudit = null;
        if (variant == ModelVariant.Player)
        {
            var qcs = descriptor.Get("qcs").Arr();
            playerAudit = PlayerAnimations.AuditCompiledPlayerModel(Studiomdl.ModelPathFor(qcs[^1].Str(), game)!, Studiomdl.ModelPathFor(qcs[0].Str(), game)!);
        }
        var reportPath = Path.Combine(destination, "compiled-report.json");
        Json.Save(reportPath, new JsonObject
        {
            ["checksum_validation"] = "passed", ["modelname"] = descriptor.Get("modelname").Str(), ["engine_validation"] = "not_run",
            ["files"] = new JsonArray(written.Select(path => (JsonNode?)path).ToArray()), ["physics_audits"] = physicsAudits, ["model_audits"] = modelAudits,
            ["player_animation_audit"] = playerAudit
        });
        written.Add(reportPath);
        return written;
    }
}
