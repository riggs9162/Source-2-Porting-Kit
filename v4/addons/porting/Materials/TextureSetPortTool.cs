using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PortingKit.Addons.Porting;

/// <summary>Builds Source 1 materials from folders of loose PBR textures, with no vmat to read.</summary>
/// <remarks>
/// <para>This is for textures edited or painted outside Source 2, such as a Substance Painter export of a retextured model. Files are
/// grouped into sets by <see cref="TextureSets"/>, and each set goes through the same <see cref="MaterialBuilder"/> the Model port and
/// Material port use, so a rebuilt material matches what a port of the original would have written.</para>
/// <para>Filenames carry no intent, so translucency, glow and the target shader are chosen once for the whole run. A set with no normal
/// map still builds, without a <c>$bumpmap</c>.</para>
/// </remarks>
public sealed class TextureSetPortTool : ITool
{
    public ToolDefinition Definition { get; } = new("Texture set port", "Materials",
        "Builds VMT and VTF materials from a folder of loose PNG or TGA textures, grouping files such as body_color, body_normal and body_roughness into one material.",
        [
            new("source", "Texture folder", ParameterKind.Directory, Required: true, Description: "Holds the loose textures, for example a Substance Painter export."),
            new("output", "Output folder", ParameterKind.Directory, Required: true, Description: "Receives the materials tree."),
            new("folder", "Material folder", ParameterKind.Text, "models/ports", Description: "Folder inside materials, for example models/my_addon/metrocop. It must match the folder the model's $cdmaterials names."),
            new("subfolders", "Include subfolders", ParameterKind.Boolean, "true", Description: "Scans subfolders too and mirrors them under the material folder."),
            new("filter", "Only names containing", ParameterKind.Text, Description: "Case-insensitive. Empty builds every set."),
            new("surface", "Used on", ParameterKind.Choice, "models", Description: "Models get VertexLitGeneric with Phong. Brushes get LightmappedGeneric, uncompressed half-size normal maps and no Phong, as the Material port writes them.", Choices: ["models", "brushes"]),
            new("transparency", "Transparency", ParameterKind.Choice, "opaque", Description: "Applies to every set, because filenames say nothing about it.", Choices: ["opaque", "translucent", "alphatest"]),
            new("resolution", "Maximum resolution", ParameterKind.Choice, "original", Choices: ["512", "1024", "2048", "4096", "original"]),
            new("normal_green", "Normal green channel", ParameterKind.Choice, "auto", Description: "Auto flips Source 2 and OpenGL normals into Source 1's convention and keeps a normal named _directx or _dx as it is.", Choices: ["auto", "flip", "keep"]),
            new("emit_normal", "Ship a normal map", ParameterKind.Boolean, "true", Description: "Off bakes the normal's relief into the colour instead. Static props need that, because $bumpmap and $phong throw away their baked lighting."),
            new("glow", "Use emissive maps as glow", ParameterKind.Boolean, "true", Description: "An emissive map that is black everywhere is dropped either way."),
            new("scan_only", "Scan only", ParameterKind.Boolean, "false", Description: "Reports how the files group without writing anything.")
        ]);

    public Task<ToolResult> RunAsync(ToolContext context, ToolArguments arguments, CancellationToken cancellationToken)
    {
        var source = Path.GetFullPath(arguments.Text("source"));
        if (!Directory.Exists(source)) throw new DirectoryNotFoundException($"Texture folder not found: {source}");
        var folder = Resources.NormalizeNamespace(arguments.Text("folder"));
        var problem = Resources.NamespaceProblem(folder);
        if (problem.Length > 0) throw new InvalidDataException(problem);
        var output = Path.GetFullPath(arguments.Text("output"));
        var filter = arguments.Text("filter").Trim();
        var port = new PortContext(context.Host.Processes, (message, level) => context.Log(message, level == LogLevel.Info ? LogLevel.Debug : level), cancellationToken);

        var found = TextureSets.Scan(source, arguments.Boolean("subfolders"));
        if (found.Count == 0) throw new InvalidDataException($"No PNG or TGA textures found in {source}");
        var sets = found.Where(set => filter.Length == 0 || set.Key.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
        context.Log($"{sets.Count} texture set(s) from {sets.Sum(set => set.Files.Count)} file(s)");
        var report = new JsonArray();
        var built = 0;
        var failures = 0;
        var files = 0;
        for (var index = 0; index < sets.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var set = sets[index];
            var relative = Path.GetRelativePath(source, set.Directory).Replace('\\', '/');
            var materialPath = relative == "." ? folder : folder + "/" + Resources.NormalizeNamespace(relative);
            var name = set.Name.ToLowerInvariant();
            foreach (var warning in set.Warnings) context.Log($"{name}: {warning}", LogLevel.Warning);
            var entry = new JsonObject
            {
                ["material"] = $"{materialPath}/{name}", ["directory"] = set.Directory, ["roles"] = set.Roles(),
                ["files"] = new JsonObject(set.Resolved.OrderBy(pair => Array.IndexOf(TextureSets.Roles, pair.Key)).Select(pair => KeyValuePair.Create(pair.Key, (JsonNode?)Path.GetFileName(pair.Value)))),
                ["orm"] = set.Orm is null ? null : Path.GetFileName(set.Orm),
                ["warnings"] = new JsonArray(set.Warnings.Select(warning => (JsonNode?)warning).ToArray())
            };
            report.Add(entry);
            context.Log($"{name}: {set.Roles()}");
            if (!set.Buildable)
            {
                entry["status"] = "skipped";
                entry["reason"] = "no colour map";
                context.Log($"{name}: skipped, no colour map", LogLevel.Warning);
                continue;
            }
            if (arguments.Boolean("scan_only"))
            {
                entry["status"] = "scanned";
                continue;
            }
            context.Report((double)index / sets.Count, $"Building {name}");
            try
            {
                var options = Options(arguments);
                var target = Path.Combine(output, "materials", materialPath.Replace('/', Path.DirectorySeparatorChar));
                var result = MaterialBuilder.Build(set.ToSource(arguments.Boolean("glow")), target, name, materialPath, options, port.For(name));
                foreach (var note in result.Notes) context.Log($"{name}: {note}", LogLevel.Warning);
                entry["status"] = "built";
                entry["size"] = $"{result.Width}x{result.Height}";
                entry["written"] = new JsonArray(result.Written.Select(path => (JsonNode?)Path.GetRelativePath(output, path).Replace('\\', '/')).ToArray());
                entry["dropped"] = new JsonArray(result.Dropped.Select(item => (JsonNode?)$"{item.Name}: {item.Reason}").ToArray());
                built++;
                files += result.Written.Count;
                context.Log($"{name}: {result.Summary()}");
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failures++;
                entry["status"] = "failed";
                entry["reason"] = exception.Message;
                context.Log($"{name}: {exception.Message}", LogLevel.Error);
            }
        }

        var reportPath = Path.Combine(context.OutputDirectory, "texture-set-report.json");
        Json.Save(reportPath, new JsonObject { ["source"] = source, ["sets"] = report });
        var artifacts = new List<Artifact> { new(reportPath, "Texture set report") };
        if (built > 0) artifacts.Add(new(Path.Combine(output, "materials"), "Materials folder", "directory"));
        context.Report(1.0, "Done");
        var buildable = sets.Count(set => set.Buildable);
        var summary = arguments.Boolean("scan_only")
            ? $"{buildable} of {sets.Count} texture sets can be built"
            : $"{built} of {buildable} materials built, {files} files written";
        if (!arguments.Boolean("scan_only") && built == 0) throw new InvalidDataException("No material could be built. " + summary);
        return Task.FromResult(new ToolResult(summary, artifacts, JsonSerializer.SerializeToElement(new { sets = sets.Count, built, failures, files })));
    }

    private static MaterialOptions Options(ToolArguments arguments)
    {
        var resolution = arguments.Text("resolution");
        var transparency = arguments.Text("transparency");
        var emitNormal = arguments.Boolean("emit_normal");
        var options = new MaterialOptions
        {
            ClampSize = resolution == "original" ? 0 : int.Parse(resolution, CultureInfo.InvariantCulture),
            SynthesizeMissingMaps = true, EmitNormal = emitNormal, BakeNormalDetail = !emitNormal, NormalGreen = arguments.Text("normal_green"),
            Translucent = transparency == "translucent", Alphatest = transparency == "alphatest"
        };
        if (arguments.Text("surface") != "brushes") return options;
        options.Shader = "LightmappedGeneric";
        options.NormalStorage = NormalStorage.Half;
        options.GlowMode = "selfillum";
        options.PhongTintMode = "off";
        return options;
    }
}
