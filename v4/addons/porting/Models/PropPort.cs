using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PortingKit.Addons.Porting;

/// <summary>Editable prop sources with the material identities the addon must ship.</summary>
public sealed record PropPortResult(string Qc, List<string> Files, JsonObject Report, List<string> Warnings);

/// <summary>Assembles static and animated prop sources for the one-click model workflow.</summary>
public static partial class PropPort
{
    private sealed record Ported(string Qc, List<string> Files, JsonObject Physics, List<string> Warnings, List<string> LodLines, bool Partitioned, Dictionary<string, int>? Painted = null);

    private const string TwoWayShader = "vr_simple_2way_blend.vfx";

    [GeneratedRegex(@"^\$texturegroup\s+""[^""]*""\s*\{(.*?)^\}", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex TextureGroup();

    [GeneratedRegex(@"""([^""]+)""")]
    private static partial Regex QuotedName();

    private static string Sibling(string path, string suffix) => Path.Combine(Path.GetDirectoryName(path) ?? "", Path.GetFileNameWithoutExtension(path) + suffix);

    /// <summary>Reads the PHYS sidecar written beside an export, or nothing when it is absent.</summary>
    private static List<JsonObject> PhysicsDocuments(string glbPath)
    {
        var path = Sibling(glbPath, "_phys.txt");
        return File.Exists(path) ? Kv3.ParseDocuments(PythonText.ReadBomless(path)) : [];
    }

    /// <summary>Loads the authored model graph when the export carries one.</summary>
    private static JsonObject Fidelity(string glbPath) => File.Exists(Path.ChangeExtension(glbPath, ".fidelity.json")) ? ModelFidelity.Load(glbPath) : [];

    /// <summary>Whether the model authors the AO capsules the ragdoll converter builds a humanoid from.</summary>
    private static bool HasAoProxy(JsonObject fidelity)
    {
        var keys = Kv3.ParseDocuments(fidelity.Get("source_data").Get("m_modelInfo").Get("m_keyValueText").Str());
        return keys.Count > 0 && keys[0].Get("ao_proxy_capsule_list").Bool();
    }

    /// <summary>Whether an exported render model carries a skeleton.</summary>
    public static bool IsSkinned(string glbPath) => GltfDocument.Read(glbPath).Root.Get("skins").Bool();

    /// <summary>Returns "ragdoll" for jointed or AO-proxy characters and "prop" otherwise.</summary>
    /// <remarks>A skinned model is a ragdoll when its PHYS block joins bodies together, or when it has no PHYS bodies
    /// at all but authors the AO proxy capsules. Unskinned meshes and skinned models with rigid or bone-following
    /// collision are props.</remarks>
    public static string ClassifyModel(string glbPath)
    {
        if (!IsSkinned(glbPath)) return "prop";
        var documents = PhysicsDocuments(glbPath);
        if (documents.Any(item => item.Get("m_joints").Bool() || item.Get("m_constraints2").Bool())) return "ragdoll";
        if (!documents.Any(item => item.Get("m_parts").Bool()) && HasAoProxy(Fidelity(glbPath))) return "ragdoll";
        return "prop";
    }

    /// <summary>Whether a model may also ship as a separate static prop.</summary>
    /// <remarks>Only a model with no physics, or one rigid body, can stand still without losing behaviour. Multiple
    /// articulated bodies, as on a ragdoll, have no static form unless the port asks for a prop: a mattress or pillow
    /// that bends in Source 2 then stands still in its bind pose.</remarks>
    /// <param name="forcedProp">Whether the port's model type is set to prop, rather than detected.</param>
    public static bool StaticEligible(string glbPath, bool forcedProp = false)
    {
        var documents = PhysicsDocuments(glbPath);
        if (documents.Any(item => item.Get("m_joints").Bool() || item.Get("m_constraints2").Bool())) return forcedProp;
        return documents.Sum(item => item.Get("m_parts").Arr().Count) <= 1;
    }

    /// <summary>Totals the PHYS part masses, or nothing when any part leaves its mass to the engine.</summary>
    private static double? AuthoredMass(string glbPath)
    {
        var masses = PhysicsDocuments(glbPath).SelectMany(item => item.Get("m_parts").Arr()).Select(part => part.Get("m_flMass").Dbl()).ToList();
        return masses.Count == 0 || masses.Any(mass => mass <= 0) ? null : masses.Sum();
    }

    /// <summary>Reads the VMAT resources a set of authored LOD meshes reference.</summary>
    private static List<string> LodMaterialNames(IEnumerable<(double Distance, string Source)> lodSources)
    {
        var resources = new List<string>();
        foreach (var (_, source) in lodSources)
            foreach (var mesh in DmxDocument.Load(source).OfType("DmeMesh"))
                resources.AddRange(mesh.Elements("faceSets").Select(faceSet => faceSet!.Element("material")!.Text("mtlName") ?? ""));
        return resources;
    }

    /// <summary>Maps each compiler material name to the one VMAT resource it was exported from.</summary>
    private static Dictionary<string, string> MaterialResources(JsonObject document, JsonObject fidelity, IEnumerable<(double Distance, string Source)> lodSources)
    {
        var candidates = document.Get("materials").Arr().Select(material => material.Get("extras").Get("vmat").Get("Name").Str()).ToList();
        candidates.AddRange(fidelity.Get("skins").Arr().SelectMany(family => family.Get("m_materials").Arr()).Select(material => material.Str()));
        candidates.AddRange(LodMaterialNames(lodSources));
        var resources = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var candidate in candidates.Where(item => item.Length > 0))
        {
            var token = Resources.Token(candidate);
            var name = PythonText.PosixName(token).ToLowerInvariant();
            if (!resources.TryAdd(name, token) && resources[name] != token)
                throw new InvalidDataException($"Materials {resources[name]} and {token} share the compiler name {name}");
        }
        return resources;
    }

    /// <summary>Whether any primitive carries the per-vertex blend paint a baked Source 2 world mesh keeps.</summary>
    private static bool HasPaint(JsonObject document) =>
        document.Get("meshes").Arr().SelectMany(mesh => mesh.Get("primitives").Arr()).Any(primitive => primitive.Get("attributes").Has("_TEXCOORD_4"));

    /// <summary>Reads the two-way painted blends among a model's materials from their VMATs, for <see cref="PaintedLayers"/>.</summary>
    /// <remarks>Only a mesh carrying paint asks, so a model without it never reads a mask. The mask repeats as layer B does,
    /// g_vTexCoordScale2 times layer A's own g_vTexCoordScale. A mask that cannot be found reads as one half, the middle of the paint.</remarks>
    private static Dictionary<string, PaintedLayer> PaintedBlends(JsonObject document, string? materialRoot, List<string> warnings)
    {
        var layers = new Dictionary<string, PaintedLayer>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(materialRoot) || !Directory.Exists(materialRoot) || !HasPaint(document)) return layers;
        foreach (var material in document.Get("materials").Arr())
        {
            var vmat = material.Get("extras").Get("vmat");
            if (!vmat.Get("ShaderName").Str().Equals(TwoWayShader, StringComparison.OrdinalIgnoreCase)) continue;
            var token = Resources.Token(vmat.Get("Name").Str());
            var name = PythonText.PosixName(token).ToLowerInvariant();
            var path = new[] { token, token.Replace("/materials/", "/") }.Select(key => Path.Combine(materialRoot, key + ".vmat")).FirstOrDefault(File.Exists);
            if (path is null || layers.ContainsKey(name)) continue;
            var entries = VmatParser.ParseLayers(path, materialRoot, materialRoot);
            if (entries.Count != 2 || !entries[1].Buildable)
            {
                warnings.Add($"{token} is painted, but its second layer has no colour to port, so it shows only the first layer");
                continue;
            }
            var blend = VmatParser.ParseBlend(path, materialRoot);
            var mask = blend?.MaskConstant is { } constant ? Textures.UniformScalar(constant) : Textures.LoadScalar(blend?.Mask, 1024) ?? Textures.UniformScalar(0.5);
            var (layerU, layerV) = VmatParser.TwoWayLayerScale(path);
            var (baseU, baseV) = entries[0].TexCoordScale;
            layers[name] = new(name, mask, (baseU * layerU, baseV * layerV));
        }
        return layers;
    }

    /// <summary>Collects every material name the compiled model will reference.</summary>
    private static HashSet<string> RenderMaterials(string qc, IEnumerable<string> files)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in files)
        {
            if (!Path.GetExtension(path).Equals(".smd", StringComparison.OrdinalIgnoreCase) || Path.GetFileNameWithoutExtension(path).EndsWith("_physics", StringComparison.Ordinal)) continue;
            var text = PythonText.Read(path);
            var at = text.IndexOf("triangles\n", StringComparison.Ordinal);
            if (at < 0) continue;
            var records = PythonText.SplitLines(text[(at + "triangles\n".Length)..]);
            for (var index = 0; index < records.Count - 1; index += 4) used.Add(records[index].Trim());
        }
        if (TextureGroup().Match(PythonText.Read(qc)) is { Success: true } groups)
            foreach (Match match in QuotedName().Matches(groups.Groups[1].Value)) used.Add(match.Groups[1].Value);
        used.Remove("");
        return used;
    }

    /// <summary>The <c>$cdmaterials</c> folder that holds one material resource beneath the output root.</summary>
    private static string SearchPath(string cdmaterials, string token)
    {
        var folder = cdmaterials.TrimEnd('/') + "/";
        var parent = PythonText.PosixParent(token);
        return parent == "." ? folder : $"{folder}{parent}/";
    }

    /// <summary>Cancels the quarter turn studiomdl gives a model, so a static prop faces as its source does.</summary>
    private const string SourceFacingOrigin = "$origin 0 0 0 -90";

    /// <summary>Pins the exact model name and material search paths, then appends LOD declarations.</summary>
    /// <param name="scale">Shrinks every mesh the QC loads by this factor when above 1. <c>$scale</c> applies to the
    /// meshes loaded after it, so it goes straight after <c>$modelname</c>, ahead of every body, sequence and LOD.</param>
    private static void RewriteQc(string qc, string modelname, IEnumerable<string> materialPaths, IEnumerable<string> extraLines, bool dropBodies, int scale = 0, bool sourceFacing = false)
    {
        var paths = string.Join(' ', materialPaths.Select(path => $"\"{path}\""));
        var lines = new List<string>();
        foreach (var line in PythonText.SplitLines(PythonText.Read(qc)))
        {
            if (line.StartsWith("$scale ", StringComparison.Ordinal) || line == SourceFacingOrigin) continue;
            if (line.StartsWith("$modelname ", StringComparison.Ordinal))
            {
                lines.Add($"$modelname \"{modelname}\"");
                if (scale > 1) lines.Add($"$scale {Fmt.G(1.0 / scale)}");
                if (sourceFacing) lines.Add(SourceFacingOrigin);
            }
            else if (line.StartsWith("$cdmaterials ", StringComparison.Ordinal)) lines.Add($"$cdmaterials {paths}");
            else if (!dropBodies || !line.StartsWith("$body ", StringComparison.Ordinal)) lines.Add(line);
        }
        PythonText.Write(qc, string.Join('\n', lines.Concat(extraLines)) + "\n");
    }

    /// <summary>Adds skins that start as renamed copies of the default skin's materials, so they can be retextured later.</summary>
    /// <remarks>Each copy sits beside its original, so the QC's existing <c>$cdmaterials</c> folders find it and the
    /// materials stage only duplicates the converted VMT through <c>material_aliases</c>. Authored skin rows are kept
    /// as written; a model without a <c>$texturegroup</c> gets one whose first row is every rendered material.</remarks>
    /// <returns>Every skin family the QC now declares, and each copy's material mapped to the resource it copies.</returns>
    private static (JsonArray Families, JsonObject Aliases) AddExtraSkins(string qc, IReadOnlyList<SkinDef> authored, IEnumerable<string> used, Dictionary<string, string> resources,
        IReadOnlyList<string> skins)
    {
        var text = PythonText.Read(qc);
        var group = TextureGroup().Match(text);
        var rows = group.Success
            ? PythonText.SplitLines(group.Groups[1].Value).Select(line => QuotedName().Matches(line.Split("//")[0]).Select(match => match.Groups[1].Value).ToList()).Where(row => row.Count > 0).ToList()
            : [used.Order(StringComparer.Ordinal).ToList()];
        var names = rows.Select((_, index) => index < authored.Count ? authored[index].Name : index == 0 ? "default" : $"skin{index}").ToList();
        var taken = rows.SelectMany(row => row).Select(material => material.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        var aliases = new JsonObject();
        var added = new List<string>();
        foreach (var skin in skins)
        {
            var row = new List<string>();
            foreach (var material in rows[0])
            {
                var copy = $"{material}_{skin}".ToLowerInvariant();
                if (!taken.Add(copy)) throw new InvalidDataException($"Extra skin {skin} would reuse the material name {copy}");
                var token = resources.GetValueOrDefault(material.ToLowerInvariant()) ?? throw new InvalidDataException($"Extra skin {skin} has no exported VMAT to copy for {material}");
                var parent = PythonText.PosixParent(Resources.AddonMaterial(token));
                aliases[parent == "." ? copy : $"{parent}/{copy}"] = token;
                row.Add(copy);
            }
            rows.Add(row);
            names.Add(skin);
            added.Add($"    {{ {string.Join(' ', row.Select(material => $"\"{material}\""))} }} // {skin}");
        }
        if (group.Success)
        {
            var end = group.Groups[1].Index + group.Groups[1].Length;
            text = text[..end] + string.Join('\n', added) + "\n" + text[end..];
        }
        else
        {
            var first = $"    {{ {string.Join(' ', rows[0].Select(material => $"\"{material}\""))} }} // default";
            text = text.TrimEnd('\n') + "\n\n" + string.Join('\n', ["$texturegroup \"skinfamilies\"", "{", first, .. added, "}"]) + "\n";
        }
        PythonText.Write(qc, text);
        var families = new JsonArray(rows.Select((row, index) => (JsonNode?)new JsonObject
        {
            ["name"] = names[index], ["materials"] = new JsonArray(row.Select(material => (JsonNode?)material).ToArray())
        }).ToArray());
        return (families, aliases);
    }

    /// <summary>Writes a <c>$staticprop</c> with source collision, authored mass and authored LOD meshes.</summary>
    /// <param name="collision">Off writes no <c>$collisionmodel</c>, as a skybox prop wants: nothing can reach it, and
    /// a hull shrunk with the model would fall under vphysics' minimum sizes.</param>
    /// <param name="collisionLimit">The largest model, in units, given collision; zero has no limit.</param>
    /// <param name="painted">The painted blends whose layer B faces get a material of their own.</param>
    private static Ported PortStatic(ModelSet modelSet, string outDir, string modelname, string cdmaterials, List<(double Distance, string Source)> lodSources, bool rigid, bool collision,
        int collisionLimit, IReadOnlyDictionary<string, PaintedLayer> painted, PortContext? context)
    {
        var mass = AuthoredMass(modelSet.RenderPath);
        var planWarnings = new List<string>();
        if (PhysicsDocuments(modelSet.RenderPath).Any(item => item.Get("m_joints").Bool() || item.Get("m_constraints2").Bool()))
            planWarnings.Add("The source is jointed, so it bends in Source 2; this form is rigid and keeps the bind pose.");
        var plan = File.Exists(Path.ChangeExtension(modelSet.RenderPath, ".fidelity.json")) ? PropBodygroups.Plan(ModelFidelity.Load(modelSet.RenderPath), planWarnings) : null;
        if (plan is not null)
        {
            planWarnings.Add($"A static prop cannot switch bodygroups, so it shows the first choice of each: {string.Join(", ", plan.Groups.Select(group => $"{group.Name} {group.Choices[0].SourceValue}"))}.");
            if (lodSources.Count > 0) planWarnings.Add("The lower LODs keep every mesh group choice, because authored LOD meshes are not split by group.");
        }
        var options = new ConversionOptions
        {
            ExcludedMeshes = plan?.Hidden,
            ModelnamePrefix = PythonText.PosixParent(modelname), Cdmaterials = cdmaterials, ExportAnimations = false, Rigid = rigid, PreserveFolders = false, ReplaceExisting = true,
            AutoMass = mass is null, StaticMass = mass is { } authored && authored != 0 ? authored : 10.0, ExportPhysics = collision,
            SkipPhysicsForLarge = collisionLimit > 0, LargeModelThreshold = collisionLimit > 0 ? collisionLimit : double.MaxValue, PaintedLayers = painted
        };
        var converted = GltfSmd.ConvertModelSet(modelSet, options, modelSet.BaseDir, outDir, context);
        if (!converted.Ok) throw new InvalidDataException(converted.Reason.Length > 0 ? converted.Reason : $"Conversion returned {converted.Status}");
        var qc = Path.Combine(outDir, $"{modelSet.Name}.qc");
        var (lodLines, lodFiles, partitioned) = DmxMesh.WriteLodReferences(Path.Combine(outDir, $"{modelSet.Name}.smd"), lodSources, [], context, rigid);
        var physics = collision
            ? new JsonObject
            {
                ["collision"] = converted.HasPhysics, ["surfaceprop"] = converted.Surfaceprop, ["mass"] = converted.Mass,
                ["mass_source"] = mass is not null ? "authored" : "surfaceprop_density"
            }
            : new JsonObject { ["collision"] = false, ["surfaceprop"] = converted.Surfaceprop };
        return new(qc, [.. converted.Files, .. lodFiles], physics, [.. converted.Warnings, .. planWarnings], lodLines, partitioned, converted.PaintedFaces);
    }

    /// <summary>Writes a dynamic prop with its native skeleton, authored clips and bone-following collision.</summary>
    private static Ported PortAnimated(string glbPath, ModelSet modelSet, string outDir, string modelname, string cdmaterials, ModelOverrides overrides, PortContext? context)
    {
        var surfaceprop = SurfacepropDetector.Detect(modelSet.Name, source2Prop: Surfaceprops.Strongest(Surfaceprops.GltfSurfaceprops(modelSet.PhysicsPath)));
        var result = NativePort.Port(glbPath, outDir, modelname, new() { Cdmaterials = cdmaterials, Surfaceprop = surfaceprop, DynamicProp = true, Overrides = overrides }, context);
        var physics = new JsonObject
        {
            ["collision"] = result.Physics.Count > 0 || PythonText.Read(result.Qc).Contains("$collisionmodel", StringComparison.Ordinal),
            ["surfaceprop"] = surfaceprop, ["bones"] = result.Bones, ["sequences"] = result.Sequences, ["attachments"] = result.Attachments, ["hitboxes"] = result.Hitboxes,
            ["kinematic"] = result.Physics.DeepClone()
        };
        return new(result.Qc, [.. result.Files], physics, [.. result.Warnings], [], false);
    }

    /// <summary>Writes a compilable prop keeping the source materials, skins, LODs and collision.</summary>
    /// <remarks>Unskinned models become a <c>$staticprop</c> whose LOD meshes come from the export's
    /// <c>.lods.json</c>. Skinned models keep their native skeleton and every exported clip as a dynamic prop.
    /// Material names stay the VMAT basenames, and <c>$cdmaterials</c> lists <paramref name="cdmaterials"/> joined
    /// with each source folder, so the shipped VMTs mirror the source resource tree.</remarks>
    /// <param name="staticVariant">Writes the separate static form of a skinned model too: its bind pose as a rigid
    /// <c>$staticprop</c>, keeping source collision and collapsing weighted LODs onto the one bone.</param>
    /// <param name="overrides">The project's loop choices and the extra skins it adds to this model.</param>
    /// <param name="skyboxScale">Above zero, writes the skybox form instead: the static form shrunk by this 3D skybox
    /// scale, with no collision.</param>
    /// <param name="materialRoot">The extracted VMATs. A static mesh Source 2 painted between two blend layers reads its blends
    /// here and moves its layer B faces onto <c>&lt;material&gt;_layer_b</c>, listed under <c>material_layers</c> in the report.</param>
    public static PropPortResult Port(string glbPath, string outDir, string modelname, string cdmaterials = "models/", PortContext? context = null, bool staticVariant = false,
        ModelOverrides? overrides = null, int skyboxScale = 0, string? materialRoot = null, bool sourceFacing = false)
    {
        var skybox = skyboxScale > 0;
        staticVariant |= skybox;
        overrides ??= ModelOverrides.None;
        glbPath = Path.GetFullPath(glbPath);
        Directory.CreateDirectory(outDir);
        context?.Check();
        var document = GltfDocument.Read(glbPath).Root;
        var modelSet = new ModelSetScanner(Path.GetDirectoryName(Path.GetFullPath(glbPath)) ?? "", false).FindSets().FirstOrDefault(item => NativePort.PathsEqual(item.RenderPath, glbPath))
            ?? throw new InvalidDataException($"Could not discover the model set for {glbPath}");
        var fidelity = Fidelity(glbPath);
        var skinned = document.Get("skins").Bool();
        var animated = skinned && !staticVariant;
        var manifest = Path.ChangeExtension(glbPath, ".lods.json");
        var lodSources = File.Exists(manifest) ? NativePort.LoadLodSources(manifest) : [];
        var paintWarnings = new List<string>();
        var ported = animated
            ? PortAnimated(glbPath, modelSet, outDir, modelname, cdmaterials, overrides, context)
            : PortStatic(modelSet, outDir, modelname, cdmaterials, lodSources, skinned, !skybox, overrides.CollisionSizeLimit, PaintedBlends(document, materialRoot, paintWarnings), context);
        context?.Check();
        var resources = MaterialResources(document, fidelity, lodSources);
        var painted = ported.Painted ?? [];
        var layerSources = painted.Keys.ToDictionary(layer => layer, layer => resources[layer[..^PaintedLayers.Suffix.Length]], StringComparer.Ordinal);
        if (layerSources.Keys.FirstOrDefault(resources.ContainsKey) is { } clash) throw new InvalidDataException($"The painted layer material {clash} would replace an exported VMAT of the same name");
        var used = RenderMaterials(ported.Qc, ported.Files);
        var authoredUsed = used.Where(name => !layerSources.ContainsKey(name.ToLowerInvariant())).ToList();
        var unresolved = authoredUsed.Where(name => !resources.ContainsKey(name.ToLowerInvariant())).Order(StringComparer.Ordinal).ToList();
        if (unresolved.Count > 0) throw new InvalidDataException("Materials without an exported VMAT resource: " + string.Join(", ", unresolved));
        var tokens = authoredUsed.Select(name => resources[name.ToLowerInvariant()]).Concat(layerSources.Values).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var targets = new JsonObject();
        foreach (var token in tokens) targets[token] = Resources.AddonMaterial(token);
        if (tokens.Select(Resources.AddonMaterial).Distinct(StringComparer.Ordinal).Count() != tokens.Count)
            throw new InvalidDataException("Material resources collide once their models/ root is dropped: " + string.Join(", ", tokens));
        var materialPaths = tokens.Select(token => SearchPath(cdmaterials, Resources.UnderRoot(cdmaterials, Resources.AddonMaterial(token)))).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        RewriteQc(ported.Qc, modelname, materialPaths, ported.LodLines, ported.Partitioned, skyboxScale, sourceFacing && !animated);
        var families = new JsonArray(modelSet.Skins.Select(skin => (JsonNode?)new JsonObject
        {
            ["name"] = skin.Name, ["materials"] = new JsonArray(skin.Materials.Select(material => (JsonNode?)material).ToArray())
        }).ToArray());
        var aliases = new JsonObject();
        if (overrides.ExtraSkins.Count > 0) (families, aliases) = AddExtraSkins(ported.Qc, modelSet.Skins, used, resources, overrides.ExtraSkins);
        var warnings = ported.Warnings;
        warnings.AddRange(paintWarnings);
        if (painted.Count > 0 && lodSources.Count > 0) warnings.Add("Painted blend layers are split on the full-detail mesh only; its lower LODs show the first layer.");
        var distinct = warnings.Distinct(StringComparer.Ordinal).ToList();
        var report = new JsonObject
        {
            ["version"] = 1, ["kind"] = "prop", ["variant"] = animated ? "animated" : "static", ["source"] = glbPath, ["modelname"] = modelname,
            ["material_map"] = targets,
            ["material_search_paths"] = new JsonArray(materialPaths.Select(path => (JsonNode?)path).ToArray()),
            ["skins"] = families,
            ["lod_count"] = lodSources.Count, ["physics"] = ported.Physics,
            ["engine_validation"] = "not_run", ["warnings"] = new JsonArray(distinct.Select(warning => (JsonNode?)warning).ToArray())
        };
        if (layerSources.Count > 0)
        {
            var layers = new JsonObject();
            foreach (var (layer, token) in layerSources.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                var parent = PythonText.PosixParent(Resources.AddonMaterial(token));
                layers[parent == "." ? layer : $"{parent}/{layer}"] = new JsonObject { ["source"] = token, ["faces"] = painted[layer] };
            }
            report["material_layers"] = layers;
        }
        if (staticVariant) report["static_variant"] = true;
        if (skybox)
        {
            report["skybox_variant"] = true;
            report["skybox_scale"] = skyboxScale;
        }
        if (overrides.ExtraSkins.Count > 0)
        {
            report["material_aliases"] = aliases;
            report["extra_skins"] = new JsonArray(overrides.ExtraSkins.Select(skin => (JsonNode?)skin).ToArray());
        }
        var reportPath = Path.Combine(outDir, "prop-report.json");
        Json.Save(reportPath, report);
        var files = ported.Files;
        files.Add(reportPath);
        foreach (var warning in distinct) context?.Warn(warning);
        context?.Log($"Wrote {(animated ? "animated" : skybox ? $"1/{skyboxScale} scale skybox" : "static")} prop with {tokens.Count} material(s) and {lodSources.Count} LOD(s)", LogLevel.Success);
        return new(ported.Qc, files, report, distinct);
    }
}
