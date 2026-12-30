using System.Text.Json;
using System.Text.Json.Nodes;

namespace PortingKit.Addons.Porting;

/// <summary>Ports Source 2 brush materials into a game-ready Source 1 material tree.</summary>
/// <remarks>
/// <para>Materials follow the recipe the Half-Life: Alyx brush pack was built with: LightmappedGeneric, surface properties translated
/// to stock names, every authored blend layer exported as its own material, projected decals keeping decal intent, and emission drawn
/// by $selfillum from the base texture's alpha (see <see cref="Vmt.BrushSelfillumParams"/>). Every resource exports into its own
/// folder, because decoded maps from different materials otherwise collide under shared filenames.</para>
/// <para>Layered parallax materials are flattened into one material instead of one per layer. See <see cref="ParallaxLayers"/>.</para>
/// <para>A material painted between two layers also gets a <c>_blend</c> material that shows both on a displacement. See <see cref="BlendMaterial"/>.</para>
/// <para>A material that names a hotspot sheet gets it as a Hammer++ <c>.rect</c> beside each of its VMTs. See <see cref="HotspotSheet"/>.
/// Such a material ignores the Hammer and compile size: map editors fit a face to a rectangle in pixels of the texture they load and
/// do not apply $basetexturetransform, so a repeated texture would be fitted to a region the transform then multiplies.</para>
/// <para>Model materials are not ported here. The Model port builds them with its models, because their shader, Phong and folder
/// depend on how the model is compiled.</para>
/// </remarks>
public sealed class MaterialPortTool : ITool
{
    private const string DumpMarker = "--- Dump written to ";

    public ToolDefinition Definition { get; } = new("Material port", "Materials",
        "Ports Source 2 brush materials from a VPK, a loose .vmat/.vmat_c or an exported folder into a game-ready materials tree.",
        [
            new("sources", "Materials", ParameterKind.Lines, Required: true, Description: "One per line: vpk:<vpk path>:<resource>.vmat_c, vpk:<vpk path>:<folder>/ for every material in a pack folder, a loose .vmat or .vmat_c, or an exported folder."),
            new("output", "Output folder", ParameterKind.Directory, Required: true, Description: "Receives the materials tree."),
            new("namespace", "Namespace", ParameterKind.Text, "ports", Description: "Folder inside materials, for example my_addon/props."),
            new("resolution", "Maximum resolution", ParameterKind.Choice, "original", Choices: TextureSize.Choices),
            new("tool_size", "Hammer and compile size", ParameterKind.Choice, "off", Description: "Set this to the resolution your maps were built with. The full texture is repeated to fit that size in Hammer and in game, so every brush face keeps its scale and shifts. Hotspot rectangles are measured at that size. Materials with a ported hotspot sheet keep their own size, so editors fit them to the sheet directly.", Choices: ["off", "512", "1024", "2048", "4096"]),
            new("brush_normals", "Brush normal maps", ParameterKind.Choice, "half", Description: "Compression breaks reflections on smooth surfaces into square blocks. Half stays uncompressed at half size, which takes the same space as compressed at full size. Full is four times that. Compressed brings the blocks back.", Choices: ["half", "full", "compressed"]),
            new("vrf", "Source2Viewer-CLI", ParameterKind.File, Description: "Leave empty to use the tools.vrf setting, then PATH.")
        ]);

    private sealed record Input(string Source, string? Vpk, string? Resource, string? Path);

    /// <param name="Origin">The pack or loose file the material was read from, which locates its content tree.</param>
    private sealed record Prepared(string Vmat, string Resource, string Root, string TextureRoot, string? Archive, string? RawRoot, string Origin);

    private sealed class Run(ToolContext tool, PortContext port, string output, string space, int clamp, int toolSize, NormalStorage normalStorage, string? explicitVrf)
    {
        public ToolContext Tool { get; } = tool;
        public PortContext Port { get; } = port;
        public string Output { get; } = output;
        public string Namespace { get; } = space;
        public int Clamp { get; } = clamp;
        public int ToolSize { get; } = toolSize;
        public NormalStorage NormalStorage { get; } = normalStorage;
        private string? executable;

        public string Vrf => executable ??= Locate(explicitVrf, Tool.Host.Settings.Get("tools.vrf", ""));
    }

    public async Task<ToolResult> RunAsync(ToolContext context, ToolArguments arguments, CancellationToken cancellationToken)
    {
        var space = Resources.NormalizeNamespace(arguments.Text("namespace"));
        var problem = Resources.NamespaceProblem(space);
        if (problem.Length > 0) throw new InvalidDataException(problem);
        var sources = KeyValues.Lines(arguments.Text("sources")).Select(line => line.Trim()).Where(line => line.Length > 0).Select(Classify).ToArray();
        if (sources.Length == 0) throw new InvalidDataException("Name at least one material.");
        var output = Path.GetFullPath(arguments.Text("output"));
        var resolution = arguments.Text("resolution");
        var clamp = TextureSize.Parse(resolution);
        var toolSize = arguments.Text("tool_size") is var size && size == "off" ? 0 : int.Parse(size, System.Globalization.CultureInfo.InvariantCulture);
        var port = new PortContext(context.Host.Processes, (message, level) => context.Log(message, level == LogLevel.Info ? LogLevel.Debug : level), cancellationToken);
        var run = new Run(context, port, output, space, clamp, toolSize, Enum.Parse<NormalStorage>(arguments.Text("brush_normals"), ignoreCase: true), arguments.Text("vrf"));
        var brushes = new List<JsonNode>();
        var artifacts = new List<Artifact>();
        var failures = 0;
        var files = 0;
        var inputs = new List<Input>();
        foreach (var source in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                inputs.AddRange(await Expand(source, run));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failures++;
                Fail(source, exception, context, brushes);
            }
        }
        inputs = [.. inputs.DistinctBy(Identity, StringComparer.OrdinalIgnoreCase)];
        var outcomes = new Outcome[inputs.Count];
        var finished = 0;
        context.Report(0, $"Porting {inputs.Count} materials");
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = Concurrency(clamp), CancellationToken = cancellationToken };
        await Parallel.ForEachAsync(Enumerable.Range(0, inputs.Count), parallel, async (index, token) =>
        {
            outcomes[index] = await PortInput(inputs[index], run);
            var count = Interlocked.Increment(ref finished);
            context.Report((double)count / inputs.Count, $"Ported {count} of {inputs.Count}: {inputs[index].Source}");
        });
        foreach (var outcome in outcomes)
        {
            brushes.AddRange(outcome.Records);
            failures += outcome.Failures;
            files += outcome.Files;
        }
        var report = Path.Combine(context.OutputDirectory, "material-report.json");
        Json.Save(report, new JsonObject { ["brushes"] = new JsonArray([.. brushes]) });
        artifacts.Add(new(report, "Material report"));
        artifacts.Add(new(Path.Combine(output, "materials"), "Materials folder", "directory"));
        context.Report(1.0, "Done");
        var summary = $"{brushes.Count - failures} of {brushes.Count} materials ported, {files} files written";
        if (failures > 0 && failures == brushes.Count) throw new InvalidDataException("No material could be ported. " + summary);
        return new(summary, artifacts, JsonSerializer.SerializeToElement(new { brushes = brushes.Count, failures, files }));
    }

    /// <summary>How many materials port at once.</summary>
    /// <remarks>Most of a material's time is spent waiting on the viewer or in single-threaded decoding, so several run side by side.
    /// Full-size and 4096 textures hold far more memory per material, so those runs keep fewer going.</remarks>
    private static int Concurrency(int clamp) => Math.Clamp(Environment.ProcessorCount / 4, 1, clamp is 0 or -2 or > 2048 ? 2 : 4);

    /// <summary>Names the material an input resolves to, so one listed twice is ported once instead of twice into the same folders at the same time.</summary>
    private static string Identity(Input input) => input.Vpk is null ? Path.GetFullPath(input.Path!) : $"{Path.GetFullPath(input.Vpk)}:{input.Resource}";

    private sealed record Outcome(List<JsonNode> Records, int Failures, int Files);

    /// <summary>Exports and converts one input, keeping its report records apart so they can be put back in input order.</summary>
    private static async Task<Outcome> PortInput(Input input, Run run)
    {
        var records = new List<JsonNode>();
        var failures = 0;
        var files = 0;
        try
        {
            foreach (var prepared in await Prepare(input, run))
            {
                run.Port.Check();
                files += PortBrush(prepared, run, records, ref failures);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            failures++;
            Fail(input, exception, run.Tool, records);
        }
        return new(records, failures, files);
    }

    private static void Fail(Input input, Exception exception, ToolContext context, List<JsonNode> brushes)
    {
        context.Log($"{input.Source}: {exception.Message}", LogLevel.Error);
        brushes.Add(new JsonObject { ["resource"] = input.Resource ?? input.Source, ["status"] = "failed", ["reason"] = exception.Message, ["layers"] = new JsonArray() });
    }

    /// <summary>Splits a pack line that names a folder into one line per material under it.</summary>
    /// <remarks>
    /// The viewer's path filter is a starts-with match, so exporting a folder in one run decodes every material into the same folder,
    /// where maps of different materials overwrite each other under shared filenames. The materials are listed first and then exported
    /// one at a time. Pack paths are lower case and the filter is case sensitive, so the folder is lowered to match.
    /// </remarks>
    private static async Task<IReadOnlyList<Input>> Expand(Input input, Run run)
    {
        const string compiled = ".vmat_c";
        if (input.Vpk is null || input.Resource!.EndsWith(compiled, StringComparison.OrdinalIgnoreCase)) return [input];
        if (!File.Exists(input.Vpk)) throw new FileNotFoundException($"VPK not found: {input.Vpk}");
        var folder = input.Resource.ToLowerInvariant();
        var names = new SortedSet<string>(StringComparer.Ordinal);
        await Viewer(["-i", input.Vpk, "-l", "-e", "vmat_c", "-f", folder], run.Tool.OutputDirectory, run, line =>
        {
            var end = line.LastIndexOf(compiled, StringComparison.Ordinal);
            if (end < 0) return;
            var name = line[..(end + compiled.Length)].Trim();
            if (name.StartsWith(folder, StringComparison.Ordinal)) lock (names) names.Add(name);
        });
        if (names.Count == 0) throw new InvalidDataException($"No materials found under {input.Resource} in {Path.GetFileName(input.Vpk)}.");
        return [.. names.Select(name => new Input($"vpk:{input.Vpk}:{name}", input.Vpk, name, null))];
    }

    private static Input Classify(string line)
    {
        var text = line.Trim().Trim('"');
        if (!VpkUrl.IsUrl(text)) return new(text, null, null, text);
        if (VpkUrl.Parse(text) is not { Resource.Length: > 0 } url)
            throw new InvalidDataException($"Expected vpk:<vpk path>:<resource>.vmat_c or vpk:<vpk path>:<folder>/, got: {line}");
        return new(text, url.Archive, url.Resource, null);
    }

    private static string Locate(string? explicitPath, string? setting)
    {
        foreach (var candidate in new[] { explicitPath, setting })
        {
            if (string.IsNullOrEmpty(candidate) || !File.Exists(candidate)) continue;
            if (!Path.GetFileNameWithoutExtension(candidate).Contains("cli", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"'{Path.GetFileName(candidate)}' looks like the GUI build of Source 2 Viewer. This tool needs the command-line build (Source2Viewer-CLI.exe), which is a separate download on the VRF releases page: https://github.com/ValveResourceFormat/ValveResourceFormat/releases");
            return candidate;
        }
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var path = Path.Combine(folder, "Source2Viewer-CLI.exe");
            if (File.Exists(path)) return path;
        }
        throw new InvalidDataException("Could not locate Source2Viewer-CLI.exe. Pass an explicit path, set 'tools.vrf' in settings, or put it on your PATH. Note: this is the CLI build, a separate download from the GUI Source2Viewer.exe.");
    }

    private static async Task<List<Prepared>> Prepare(Input input, Run run)
    {
        if (input.Vpk is not null) return [await ExportFromArchive(input.Vpk, input.Resource!, run)];
        var path = Path.GetFullPath(input.Path!);
        if (Directory.Exists(path))
        {
            var nested = Path.Combine(path, "materials");
            var root = Directory.Exists(nested) ? nested : path;
            var vmats = VmatParser.FindVmats(path);
            if (vmats.Count == 0) throw new InvalidDataException($"No .vmat files found in {path}. A folder source must hold exported materials.");
            return vmats.Select(vmat => Loose(vmat, root)).ToList();
        }
        if (!File.Exists(path)) throw new FileNotFoundException($"Material not found: {path}");
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".vmat" => [Loose(path, MaterialsRoot(path) ?? Path.GetDirectoryName(path)!)],
            ".vmat_c" => [await ExportLoose(path, run)],
            _ => throw new InvalidDataException($"Expected a .vmat, a .vmat_c, a folder or a vpk: line, got: {path}")
        };
    }

    private static string? MaterialsRoot(string file)
    {
        for (var parent = Path.GetDirectoryName(file); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
            if (Path.GetFileName(parent).Equals("materials", StringComparison.OrdinalIgnoreCase)) return parent;
        return null;
    }

    /// <summary>Describes an exported vmat. Authored paths start with <c>materials/</c>, so they resolve from the folder above that one.</summary>
    private static Prepared Loose(string vmat, string root)
    {
        var relative = Path.GetRelativePath(root, vmat).Replace('\\', '/');
        var underMaterials = Path.GetFileName(root).Equals("materials", StringComparison.OrdinalIgnoreCase);
        var textureRoot = underMaterials ? Path.GetDirectoryName(root)! : root;
        return new(vmat, underMaterials ? "materials/" + relative : relative, root, textureRoot, null, null, vmat);
    }

    private static async Task Viewer(IReadOnlyList<string> arguments, string workingDirectory, Run run, Action<string>? observe = null)
    {
        Directory.CreateDirectory(workingDirectory);
        var result = await run.Port.Processes.RunAsync(new ProcessRequest(run.Vrf, arguments, workingDirectory, TimeSpan.FromSeconds(240)), line =>
        {
            run.Port.Log(line.Text);
            observe?.Invoke(line.Text);
        }, run.Port.Token);
        if (result.ExitCode != 0) throw new InvalidDataException($"VRF exited {result.ExitCode}: {string.Join(" ", arguments)}");
    }

    /// <summary>Keeps shader-aware exports isolated, so decoded maps from other materials cannot overwrite these.</summary>
    private static async Task<Prepared> ExportFromArchive(string vpk, string resource, Run run)
    {
        if (!File.Exists(vpk)) throw new FileNotFoundException($"VPK not found: {vpk}");
        var key = Digest.Text(resource)[..16];
        var folder = Path.Combine(run.Tool.OutputDirectory, "materialsrc", key);
        await Viewer(["-i", vpk, "-o", folder, "-d", "--threads", "1", "-e", "vmat_c,vtex_c", "-f", resource], folder, run);
        var found = Directory.GetFiles(folder, "*.vmat", SearchOption.AllDirectories);
        if (found.Length != 1) throw new InvalidDataException($"VRF selected unexpected materials: [{string.Join(", ", found)}]");
        await ResolveDefaults(vpk, folder, found[0], run);
        var materials = Path.Combine(folder, "materials");
        return new(found[0], resource, Directory.Exists(materials) ? materials : folder, folder, vpk, folder, vpk);
    }

    /// <summary>Exports a compiled material from a folder laid out like a game, so the viewer can find its compiled textures.</summary>
    /// <remarks>
    /// The viewer joins the output folder to the input path, and an absolute input wins that join, so a loose file dumps beside itself.
    /// A relative input does not dump at all. The dumped files are therefore gathered from what the viewer reports and moved into
    /// the isolated folder straight away. A file that was already there before the export is copied instead of moved, so a port
    /// never removes anything it did not create.
    /// </remarks>
    private static async Task<Prepared> ExportLoose(string file, Run run)
    {
        var resourceRoot = MaterialsRoot(file);
        var folder = Path.Combine(run.Tool.OutputDirectory, "materialsrc", Digest.Text(file)[..16]);
        Directory.CreateDirectory(folder);
        var game = resourceRoot is null ? Path.GetDirectoryName(file)! : Path.GetDirectoryName(resourceRoot)!;
        var dumped = new List<string>();
        var started = DateTime.UtcNow;
        await Viewer(["-i", file, "-o", folder, "-d", "--threads", "1", "-e", "vmat_c"], folder, run, line =>
        {
            var at = line.IndexOf(DumpMarker, StringComparison.Ordinal);
            if (at >= 0) lock (dumped) dumped.Add(line[(at + DumpMarker.Length)..].Trim().Trim('"'));
        });
        foreach (var path in dumped.Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists).ToArray())
        {
            if (path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) continue;
            var target = Path.Combine(folder, Path.GetRelativePath(game, path));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (File.GetCreationTimeUtc(path) < started) File.Copy(path, target, true);
            else File.Move(path, target, true);
        }
        var found = Directory.GetFiles(folder, "*.vmat", SearchOption.AllDirectories);
        if (found.Length != 1) throw new InvalidDataException($"VRF selected unexpected materials: [{string.Join(", ", found)}]");
        var materials = Path.Combine(folder, "materials");
        return new(found[0], Path.GetRelativePath(game, file).Replace('\\', '/'), Directory.Exists(materials) ? materials : Path.GetDirectoryName(found[0])!, folder, null, folder, file);
    }

    /// <summary>Recovers only exact compiled builtin identities and their verified neutral channels.</summary>
    /// <remarks>
    /// A material naming a builtin such as <c>materials/default/default_ao.tga</c> is exported without that map. The compiled default is
    /// fetched by its exact identity and written under the authored name, as PNG data despite the name, and only once its pixels prove
    /// they carry the neutral meaning the role expects. Defaults that export as HDR have no PNG here and stay absent, as they did in v3.
    /// </remarks>
    private static async Task ResolveDefaults(string vpk, string folder, string vmat, Run run)
    {
        var (fields, compiled) = SemanticMaterials.Fields(vmat);
        var proofs = new JsonArray();
        foreach (var (key, image) in fields)
        {
            if (!image.StartsWith("materials/default/", StringComparison.Ordinal)) continue;
            var stem = Path.GetFileNameWithoutExtension(image);
            var matches = compiled.Values.Where(value => Path.GetFileNameWithoutExtension(value).StartsWith(stem + "_", StringComparison.Ordinal)).Distinct().ToArray();
            if (matches.Length != 1) continue;
            var source = await ExportDefault(vpk, matches[0], folder, run);
            if (source is null) continue;
            var target = Path.Combine(folder, image);
            if (File.Exists(target)) continue;
            var rgba = SourceImage.Open(source)!.ToRgba();
            var selected = SelectDefault(key, rgba, out var channel);
            if (selected is null) continue;
            Textures.SavePng(selected, target);
            proofs.Add(new JsonObject { ["parameter"] = key, ["resource"] = matches[0], ["source_sha256"] = Digest.File(source), ["target"] = target, ["channel"] = channel, ["sha256"] = Digest.File(target) });
        }
        if (proofs.Count > 0) Fmt.WriteText(Path.Combine(folder, "default-inputs.json"), proofs.ToJsonString(Json.Options) + "\n");
    }

    private static async Task<string?> ExportDefault(string vpk, string resource, string folder, Run run)
    {
        var compiled = resource + "_c";
        var path = Path.Combine(folder, Path.ChangeExtension(resource, ".png"));
        if (File.Exists(path)) return path;
        foreach (var archive in new[] { vpk, Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(vpk)!)!, "core", "pak01_dir.vpk") })
        {
            if (!File.Exists(archive)) continue;
            await Viewer(["-i", archive, "-o", folder, "-d", "--threads", "1", "-e", "vtex_c", "-f", compiled], folder, run);
            if (File.Exists(path)) return path;
        }
        return null;
    }

    private static ByteImage? SelectDefault(string key, ByteImage rgba, out string channel)
    {
        channel = "";
        var data = rgba.Data;
        bool whiteRed = true, flatNormal = true, blackRgb = true;
        for (var i = 0; i < data.Length; i += 4)
        {
            whiteRed &= data[i] == 255;
            flatNormal &= Math.Abs(data[i] - 128) <= 1 && Math.Abs(data[i + 1] - 128) <= 1 && data[i + 2] == 255;
            blackRgb &= data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 0;
        }
        if (key.StartsWith("TextureAmbientOcclusion", StringComparison.Ordinal) && whiteRed)
        {
            channel = "R: validated neutral AO";
            return rgba.Channel(0);
        }
        if (key.StartsWith("TextureNormal", StringComparison.Ordinal) && flatNormal)
        {
            channel = "RGB: validated flat tangent normal";
            var rgb = new ByteImage(rgba.Height, rgba.Width, 3);
            for (var i = 0; i < rgba.Height * rgba.Width; i++)
                for (var c = 0; c < 3; c++) rgb.Data[i * 3 + c] = data[i * 4 + c];
            return rgb;
        }
        if (key.StartsWith("TextureSelfIllum", StringComparison.Ordinal) && blackRgb)
        {
            channel = "R: validated black emission";
            return rgba.Channel(0);
        }
        if (!key.StartsWith("TextureColor", StringComparison.Ordinal)) return null;
        channel = "RGBA: compiled builtin colour";
        return rgba;
    }

    /// <summary>Converts every authored surface layer and records exact map identities.</summary>
    private static int PortBrush(Prepared prepared, Run run, List<JsonNode> brushes, ref int failures)
    {
        var started = DateTime.UtcNow;
        var entries = VmatParser.ParseLayers(prepared.Vmat, prepared.Root, prepared.TextureRoot);
        if (ParallaxLayers.Supports(entries))
        {
            var work = Path.Combine(Path.GetDirectoryName(prepared.Vmat)!, "_flattened", entries[0].Name);
            try
            {
                entries = [ParallaxLayers.Flatten(prepared.Vmat, entries, prepared.TextureRoot, work, run.Clamp, run.Port.For(entries[0].Name))];
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or TextureError or KeyValuesError)
            {
                run.Tool.Log($"{prepared.Resource}: the parallax layers could not be flattened, so each is ported on its own: {exception.Message}", LogLevel.Warning);
            }
        }
        var layers = new JsonArray();
        var built = new List<MaterialResult>();
        var written = 0;
        var failed = false;
        var blends = BlendMaterial.Supports(entries);
        var (sheet, hotspot) = Hotspot(prepared, run);
        foreach (var entry in entries)
        {
            run.Port.Check();
            if (!entry.Buildable || entry.Decal && DecalMaterial.LostOpacity(entry))
            {
                failed = true;
                var reason = entry.Buildable ? "the decal's opacity map is not in the pack, so it would be a solid rectangle" : "no authored colour map or constant";
                run.Tool.Log($"{prepared.Resource}: {reason}", LogLevel.Error);
                layers.Add(new JsonObject { ["name"] = entry.Name, ["layer"] = entry.Layer, ["status"] = "failed", ["reason"] = reason, ["warnings"] = Strings(entry.Warnings) });
                continue;
            }
            var surfaceprop = BrushMaterials.Source1Surfaceprop(entry.Surfaceprop);
            var options = BrushOptions(entry, surfaceprop, run);
            options.WriteToolCopy = blends && built.Count == 0;
            if (sheet is not null) options.ToolSize = 0;
            if (sheet is not null && HotspotSheet.SharesLayerUvs(prepared.Vmat, entry.Layer)) options.Hotspot = sheet;
            var materialPath = Resources.UnderNamespace(run.Namespace, entry.RelDir);
            var folder = Path.Combine(run.Output, "materials", materialPath);
            var result = entry.Decal && DecalMaterial.NeedsOwnShader(entry.DecalBlend)
                ? DecalMaterial.Build(entry, folder, materialPath, options, run.Port.For(entry.Name))
                : MaterialBuilder.Build(entry.ToSource(includeTint: false), folder, entry.Name, materialPath, options, run.Port.For(entry.Name));
            built.Add(result);
            var missing = entry.Warnings.Where(warning => warning.StartsWith("missing:", StringComparison.Ordinal) || warning.StartsWith("ambiguous:", StringComparison.Ordinal)).ToList();
            var adapted = entry.Warnings.Where(warning => warning.StartsWith("adapted:", StringComparison.Ordinal)).ToList();
            if (entry.Shader.Contains("parallax")) adapted.Add("Source 2 parallax is represented by base colour and tangent normals");
            if (entry.Decal) adapted.AddRange(DecalMaterial.Adaptations(entry));
            if (entry.Shader.Contains("glass")) adapted.Add("Source 2 glass effects adapted to stock brush transparency and cubemap reflection");
            if (entry.Selfillum) adapted.Add("Brush emission uses $selfillum from the base alpha; dynamic emissive flow is not reproduced");
            if (surfaceprop != entry.Surfaceprop) adapted.Add($"Surface property {entry.Surfaceprop} mapped to {surfaceprop}");
            if (sheet is not null && run.ToolSize > 0)
                adapted.Add($"Hammer and compile size {run.ToolSize} not applied: hotspot faces are fitted to the sheet, which map editors measure in pixels of the texture itself");
            if (sheet is not null && options.Hotspot is null)
                adapted.Add($"Hotspot sheet {sheet.Reference} not written: this layer is sampled at its own scale, so the first layer's rectangles do not fit it");
            var maps = new JsonObject();
            foreach (var (role, image) in entry.Resolved)
                maps[role] = new JsonObject { ["path"] = image, ["sha256"] = Digest.File(image), ["resolution"] = entry.Sources.GetValueOrDefault(role) };
            var constants = new JsonObject();
            foreach (var (key, value) in entry.Constants) constants[key] = Numbers(value);
            var dropped = new JsonArray();
            foreach (var (name, reason) in result.Dropped) dropped.Add(new JsonArray(name, reason));
            var filesList = new JsonArray();
            foreach (var path in result.Written)
                filesList.Add(new JsonObject { ["path"] = Path.GetRelativePath(run.Output, path).Replace('\\', '/'), ["sha256"] = Digest.File(path), ["bytes"] = new FileInfo(path).Length });
            written += result.Written.Count;
            layers.Add(new JsonObject
            {
                ["name"] = entry.Name, ["layer"] = entry.Layer, ["status"] = adapted.Count > 0 || missing.Count > 0 || result.Notes.Count > 0 ? "adapted" : "converted", ["shader"] = entry.Shader,
                ["vmat"] = prepared.Vmat, ["vmat_sha256"] = Digest.File(prepared.Vmat), ["material"] = $"{materialPath}/{entry.Name}", ["size"] = new JsonArray(result.Width, result.Height),
                ["source_maps"] = maps, ["constants"] = constants, ["roughness_constant"] = entry.RoughnessConstant, ["metallic_constant"] = entry.MetallicConstant,
                ["color_tint"] = entry.ColorTint is null ? null : Numbers(entry.ColorTint), ["surfaceprop"] = entry.Surfaceprop, ["warnings"] = Strings(entry.Warnings),
                ["adaptations"] = Strings(adapted.Concat(result.Notes)), ["dropped"] = dropped, ["files"] = filesList
            });
        }
        if (failed) failures++;
        var record = new JsonObject { ["resource"] = prepared.Resource, ["status"] = failed ? "failed" : "complete", ["seconds"] = Math.Round((DateTime.UtcNow - started).TotalSeconds, 2), ["layers"] = layers };
        if (hotspot is not null) record["hotspot"] = hotspot;
        if (!failed && BlendMaterial.Supports(entries) && VmatParser.ParseBlend(prepared.Vmat, prepared.TextureRoot) is { } blend) written += PortBlend(blend, entries[1], built, run, record, sheet);
        brushes.Add(record);
        return written;
    }

    /// <summary>Reads the hotspot sheet the material names, with the report entry that says where it came from or why it is missing.</summary>
    /// <remarks>A missing or unreadable sheet only costs the material its <c>.rect</c>, so it is logged and reported instead of failing the port.</remarks>
    private static (HotspotSheet? Sheet, JsonObject? Report) Hotspot(Prepared prepared, Run run)
    {
        string? reference;
        try
        {
            reference = HotspotSheet.ReferenceOf(prepared.Vmat);
        }
        catch (Exception exception) when (exception is KeyValuesError or IOException)
        {
            return (null, null);
        }
        if (reference is null) return (null, null);
        var path = HotspotSheet.Locate(reference, prepared.Origin, prepared.TextureRoot);
        if (path is null)
        {
            run.Tool.Log($"{prepared.Resource}: hotspot sheet {reference} not found. Game packs leave .rect files out; install the Workshop Tools so content\\<mod> holds them.", LogLevel.Warning);
            return (null, new JsonObject { ["reference"] = reference, ["status"] = "missing", ["reason"] = "no content folder beside the source holds the sheet" });
        }
        try
        {
            var sheet = HotspotSheet.Load(reference, path);
            return (sheet, new JsonObject { ["reference"] = reference, ["status"] = "converted", ["source"] = path, ["sha256"] = Digest.File(path), ["rectangles"] = sheet.Count, ["notes"] = Strings(sheet.Notes) });
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or InvalidOperationException or FormatException)
        {
            run.Tool.Log($"{prepared.Resource}: hotspot sheet {path} could not be read: {exception.Message}", LogLevel.Warning);
            return (null, new JsonObject { ["reference"] = reference, ["status"] = "failed", ["source"] = path, ["reason"] = exception.Message });
        }
    }

    private static MaterialOptions BrushOptions(VmatEntry entry, string surfaceprop, Run run) => new()
    {
        ClampSize = run.Clamp, ToolSize = run.ToolSize, NormalStorage = run.NormalStorage, Branch = "gmod", Shader = "LightmappedGeneric", Surfaceprop = surfaceprop, Decal = entry.Decal, DecalScale = entry.Decal ? width => DecalMaterial.Scale(entry, width) : null,
        EmitNormal = entry.Has("normal") && !entry.Decal, BakeNormalDetail = entry.Decal && entry.Has("normal"),
        Translucent = entry.Translucent && !entry.Additive, Alphatest = entry.Alphatest, Additive = entry.Additive, AlphatestReference = entry.AlphatestReference ?? 0.5, TwoSided = entry.TwoSided,
        Tintable = false, NormalGreen = "flip", GlowMode = "selfillum", MetalDiffuseSuppression = MaterialDefaults.BrushMetalDiffuseSuppression
    };

    /// <summary>Builds the material that blends two already built layers, repeating the second one first when it tiles faster.</summary>
    /// <remarks>The repeat goes in textures of its own, because the plain second layer may already sit on brushes in compiled maps.</remarks>
    private static int PortBlend(VmatBlend blend, VmatEntry second, List<MaterialResult> built, Run run, JsonObject record, HotspotSheet? sheet)
    {
        var (first, plain) = (built[0], built[1]);
        var surfaceprop = BrushMaterials.Source1Surfaceprop(second.Surfaceprop);
        MaterialResult? repeated = null;
        if (blend.Repeat is not (1, 1))
        {
            var name = first.Name + "_blend_b";
            var options = BrushOptions(second, surfaceprop, run);
            options.ToolSize = 0;
            options.GenerateVmt = false;
            options.Repeat = blend.Repeat;
            options.RepeatEdge = BlendMaterial.RepeatEdge(plain, run.Clamp);
            repeated = MaterialBuilder.Build(second.ToSource(includeTint: false), first.OutputDir, name, first.MaterialPath, options, run.Port.For(name));
        }
        var result = BlendMaterial.Build(blend, first, plain, repeated, run.Clamp, surfaceprop, run.Port.For(first.Name + "_blend"), first.RectangleFile is null ? null : sheet);
        var written = result.Written.Concat(repeated?.Written ?? []).ToList();
        var files = new JsonArray();
        foreach (var path in written)
            files.Add(new JsonObject { ["path"] = Path.GetRelativePath(run.Output, path).Replace('\\', '/'), ["sha256"] = Digest.File(path), ["bytes"] = new FileInfo(path).Length });
        record["blend"] = new JsonObject
        {
            ["material"] = $"{result.MaterialPath}/{result.Name}", ["shader"] = result.Vmt!.Shader, ["mask"] = blend.Mask, ["softness"] = BlendMaterial.Softness,
            ["layer_b_repeat"] = new JsonArray(blend.Repeat.Across, blend.Repeat.Down), ["adaptations"] = Strings(result.Notes), ["files"] = files
        };
        return written.Count;
    }

    private static JsonArray Strings(IEnumerable<string> values) => new(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
    private static JsonArray Numbers(IEnumerable<double> values) => new(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
}
