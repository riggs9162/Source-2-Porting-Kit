using System.Globalization;
using System.Text.Json.Nodes;

namespace PortingKit.Addons.Porting;

/// <summary>Requires bone weights to survive compilation.</summary>
/// <remarks>studiomdl can drop a vertex's extra bones without a warning, and joints then tear in the game. StudioMDL CE does it
/// whenever a tab stands before a vertex's bone links. The check runs per source mesh, because a model that mixes
/// healthy meshes with a damaged one still holds plenty of blended vertices.</remarks>
public static class CompiledWeights
{
    /// <summary>The share of a vertex a second bone needs before its loss counts. Less than this never shows in the game.</summary>
    public const double VisibleWeight = 0.01;

    /// <summary>The studiohdr flags field, and the bit <c>$staticprop</c> sets in it.</summary>
    private const int FlagsOffset = 152, StaticPropFlag = 1 << 4;

    /// <summary>Whether two different bones visibly share a vertex.</summary>
    private static bool Blended(IEnumerable<(int Bone, double Weight)> links)
    {
        var weights = new Dictionary<int, double>();
        foreach (var (bone, weight) in links)
            if (weight > 0) weights[bone] = weights.GetValueOrDefault(bone) + weight;
        var total = weights.Values.Sum();
        return weights.Values.Count(weight => weight >= VisibleWeight * total) > 1;
    }

    private static int SmdBlended(string path)
    {
        var blended = 0;
        var inside = false;
        foreach (var line in File.ReadLines(path))
        {
            if (!inside)
            {
                inside = line.Trim() == "triangles";
                continue;
            }
            var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 14 || !int.TryParse(fields[9], NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) || count < 2) continue;
            if (fields.Length < 10 + count * 2) throw new RenderCoverageError($"Generated SMD has an incomplete bone link list: {path}");
            if (Blended(Enumerable.Range(0, count).Select(slot => (CompiledText.Int(fields[10 + slot * 2]), CompiledText.Float(fields[11 + slot * 2]))))) blended++;
        }
        return blended;
    }

    private static int DmxBlended(string path)
    {
        var state = DmxDocument.Load(path).OfType("DmeMesh")[0].Element("bindState") ?? throw new RenderCoverageError($"Expected one generated DMX mesh: {path}");
        var count = state.Contains("jointCount") ? state.Value<int>("jointCount") : 0;
        if (count < 2) return 0;
        var weights = state.Numbers("jointWeights");
        var joints = state.Array<int>("jointIndices");
        return Enumerable.Range(0, weights.Length / count).Count(row => Blended(Enumerable.Range(row * count, count).Select(slot => (joints[slot], weights[slot]))));
    }

    /// <summary>Counts the vertex records of a generated SMD or DMX that two or more bones share.</summary>
    public static int SourceBlended(string path) =>
        CompiledText.Casefold(PathText.Suffix(path)) == ".dmx" ? DmxBlended(path) : SmdBlended(path);

    /// <summary>Fails every bodypart choice and LOD whose source blends bones while its compiled vertices never do.</summary>
    /// <remarks>A static prop is skipped, since the compiler folds all of its bones into one.</remarks>
    /// <param name="mdl">The compiled model.</param>
    /// <param name="qc">The QC that produced it. Its sources are read beside it.</param>
    public static JsonObject AuditWeights(string mdl, string qc)
    {
        JsonArray errors = [], meshes = [];
        var result = new JsonObject { ["ok"] = false, ["errors"] = errors, ["meshes"] = meshes };
        try
        {
            var compiled = CompiledLodVertices.ReadCompiledVertices(mdl);
            var rigid = (BitConverter.ToInt32(compiled.MdlBytes, FlagsOffset) & StaticPropFlag) != 0;
            result["static_prop"] = rigid;
            if (!rigid) Compare(compiled, qc, errors, meshes);
        }
        catch (Exception exception) when (CompiledText.IsAuditFault(exception))
        {
            errors.Add($"Compiled bone weight audit failed: {CompiledText.Describe(exception)}");
        }
        result["ok"] = errors.Count == 0;
        return result;
    }

    private static void Compare(CompiledVertices compiled, string qc, JsonArray errors, JsonArray meshes)
    {
        var layout = CompiledRenderCoverage.ReadRenderLayout(qc);
        var directory = CompiledText.Parent(PathText.Native(qc));
        var sources = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var part = 0; part < layout.Groups.Count; part++)
            for (var choice = 0; choice < layout.Groups[part].Choices.Count; choice++)
                for (var lod = 0; lod < Math.Min(layout.Levels.Count, compiled.LodCount); lod++)
                {
                    if (CompiledRenderCoverage.SourceOf(layout, part, choice, lod, directory) is not { } source) continue;
                    if (!sources.TryGetValue(source, out var authored)) sources[source] = authored = SourceBlended(source);
                    var rows = compiled.Meshes.Where(mesh => mesh.Part == part && mesh.Choice == choice)
                        .SelectMany(mesh => mesh.LodUsed[lod].Select(vertex => mesh.VertexBase + vertex)).ToList();
                    var kept = rows.Count(row => compiled.Byte(row, 15) > 1);
                    meshes.Add(new JsonObject
                    {
                        ["part"] = part, ["choice"] = choice, ["lod"] = lod, ["source"] = source,
                        ["source_blended_corners"] = authored, ["compiled_vertices"] = rows.Count, ["compiled_blended_vertices"] = kept
                    });
                    if (authored > 0 && rows.Count > 0 && kept == 0)
                        errors.Add($"Bodypart {part} choice {choice} LOD {lod} lost its bone weights: {Path.GetFileName(source)} blends bones on {authored} triangle corners, but all {rows.Count} compiled vertices follow a single bone");
                }
    }
}
