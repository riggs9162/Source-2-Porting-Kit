using System.Text.Json;

namespace PortingKit.Addons.Porting;

/// <summary>Ports Source 2 particle systems on their own, without a map, into one Source 1 particle file.</summary>
/// <remarks>Uses the same conversion as the Map port: every system is exported with the children it names, its sprites
/// become SpriteCard materials, and the addon gets the <c>.pcf</c> and a Lua file that registers and precaches it. What
/// Source 1 cannot draw or simulate is listed in the job's report rather than dropped silently.</remarks>
public sealed class ParticlePortTool : ITool
{
    public ToolDefinition Definition { get; } = new("Particle port", "Particles",
        "Ports Source 2 particle systems from a pack, one system or a whole folder, into one Source 1 .pcf with its SpriteCard materials and a Lua file that registers it.",
        [
            new("sources", "Particles", ParameterKind.Lines, Required: true, Description: "One per line: vpk:<pack>.vpk:<effect>.vpcf_c for one system, or vpk:<pack>.vpk:<folder>/ for every system in a pack folder, for example vpk:steam:546560/game/hlvr/pak01_dir.vpk:particles/multitool/."),
            new("addon", "Addon folder", ParameterKind.Directory, Required: true, Description: "Receives particles/, materials/particle/ and lua/autorun/."),
            new("name", "Particle file name", ParameterKind.Text, Required: true, Description: "The .pcf's name without extension, for example hlvr_multitool."),
            new("prefix", "System name prefix", ParameterKind.Text, Description: "Put before every system's name, for example hlvr_. Leave empty to keep the Source 2 names."),
            new("namespace", "Namespace", ParameterKind.Text, "ports", Description: "Folder inside materials/particle, for example my_name/hlvr."),
            new("resolution", "Maximum texture size", ParameterKind.Choice, "512", Choices: TextureSize.Choices),
            new("vrf", "Source2Viewer-CLI", ParameterKind.File, Description: "Leave empty to use the tools.vrf setting, then PATH.")
        ]);

    public async Task<ToolResult> RunAsync(ToolContext context, ToolArguments arguments, CancellationToken cancellationToken)
    {
        var port = new PortContext(context.Host.Processes, (message, level) => context.Log(message, level), cancellationToken);
        var name = arguments.Text("name").Trim();
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new InvalidDataException("Give the particle file a plain name, such as hlvr_multitool.");
        var space = Resources.NormalizeNamespace(arguments.Text("namespace"));
        var problem = Resources.NamespaceProblem(space);
        if (problem.Length > 0) throw new InvalidDataException(problem);
        var addon = Path.GetFullPath(arguments.Text("addon"));
        var vrf = VrfExporter.ResolveExecutable(arguments.Text("vrf"), context.Host.Settings);
        var resolution = TextureSize.Parse(arguments.Text("resolution"));

        var packs = new List<string>();
        var effects = new List<string>();
        foreach (var line in KeyValues.Lines(arguments.Text("sources")).Select(line => line.Trim()).Where(line => line.Length > 0))
        {
            if (VpkUrl.Parse(line) is not { Resource.Length: > 0 } url) throw new InvalidDataException($"Expected vpk:<pack>.vpk:<effect>.vpcf_c or vpk:<pack>.vpk:<folder>/, got: {line}");
            var pack = Path.GetFullPath(url.Archive);
            if (!File.Exists(pack)) throw new InvalidDataException($"The pack does not exist: {pack}");
            if (!packs.Contains(pack, StringComparer.OrdinalIgnoreCase)) packs.Add(pack);
            var found = url.Resource.EndsWith('/')
                ? VpkListing.Under(pack, url.Resource, ".vpcf_c")
                : [url.Resource.EndsWith(".vpcf", StringComparison.OrdinalIgnoreCase) ? url.Resource + "_c" : url.Resource];
            if (found.Count == 0) context.Log($"{line} holds no particle systems", LogLevel.Warning);
            effects.AddRange(found.Select(file => file[..^2]));
        }
        foreach (var pack in packs.ToList())
        {
            var game = Path.GetDirectoryName(Path.GetDirectoryName(pack)) ?? "";
            var core = Path.Combine(game, "core", "pak01_dir.vpk");
            if (File.Exists(core) && !packs.Contains(core, StringComparer.OrdinalIgnoreCase)) packs.Add(core);
        }
        effects = effects.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToList();
        if (effects.Count == 0) throw new InvalidDataException("No particle systems were found in the sources.");

        context.Report(0.05, $"Porting {effects.Count} particle system(s)");
        var work = Path.Combine(context.OutputDirectory, "source");
        var report = new List<string>();
        var ported = await ParticleAssets.PortAsync(vrf, packs, effects, name, space, resolution > 0 ? resolution : 1024, work, addon, report, port,
            arguments.Text("prefix").Trim(), false);
        var reportPath = Path.Combine(context.OutputDirectory, "particle-report.md");
        var lines = new List<string> { $"# Particle port: {name}", "", $"Ported {ported.Count} of {effects.Count} named systems into particles/{name}.pcf.", "", "## Systems", "" };
        lines.AddRange(ported.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"- {pair.Key} -> {pair.Value}"));
        lines.AddRange(["", "## Approximated or left out", ""]);
        lines.AddRange(report.Distinct().Select(note => $"- {note}"));
        Fmt.WriteText(reportPath, string.Join('\n', lines) + "\n");
        if (ported.Count == 0) throw new InvalidDataException($"No particle system could be ported; see {reportPath}");
        var summary = $"{ported.Count} of {effects.Count} systems ported into particles/{name}.pcf, {report.Distinct().Count()} notes";
        return new ToolResult(summary, null, JsonSerializer.SerializeToElement(new { ported = ported.Count, named = effects.Count, notes = report.Distinct().Count(), report = reportPath, addon }));
    }
}
