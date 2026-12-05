using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace PortingKit.Addons.Porting;

/// <summary>A Source 2 material's hotspot rectangles, ready to be written as a Hammer++ <c>.rect</c> beside each ported brush material.</summary>
/// <remarks>
/// <para>A Source 2 material names its sheet in <c>ToolAttributes</c>, for example
/// <c>"SubrectDefinition" "materials\combine\combine_wall_hs01a.rect"</c>, and several materials often share one sheet. The resource
/// compiler leaves <c>.rect</c> files out of the game packs, so the sheet is read from the uncompiled content tree the Workshop Tools
/// install: <c>content\&lt;mod&gt;</c> beside the <c>game\&lt;mod&gt;</c> folder the material came from.</para>
/// <para>Source 2 measures each axis from 0 to 32768 whatever the texture's size. Hammer++ measures in pixels of the texture the
/// material loads, so the conversion happens per material once that size is known. The Material port does not repeat a hotspot
/// material with $basetexturetransform, because editors fit faces without the transform and the game would then repeat the fitted
/// region.</para>
/// <para>allowRotation becomes <c>rotate</c>. Hammer++ has no tiling, inset or named sets, so those are reported rather than written.</para>
/// </remarks>
public sealed class HotspotSheet
{
    /// <summary>The fixed-point extent of each axis in a Source 2 sheet.</summary>
    public const int Extent = 32768;

    private const string ReferenceKey = "SubrectDefinition";

    private readonly record struct Rect(double MinX, double MinY, double MaxX, double MaxY, bool Rotate);

    private readonly List<Rect> rectangles;

    /// <summary>The content path the material named, as authored.</summary>
    public string Reference { get; }

    /// <summary>The sheet file that was read.</summary>
    public string Source { get; }

    /// <summary>What Hammer++ cannot represent, worded for the material report.</summary>
    public IReadOnlyList<string> Notes { get; }

    public int Count => rectangles.Count;

    private HotspotSheet(string reference, string source, List<Rect> rectangles, List<string> notes)
    {
        Reference = reference;
        Source = source;
        this.rectangles = rectangles;
        Notes = notes;
    }

    /// <summary>The sheet a material names, or null when it names none.</summary>
    /// <remarks>Read from the material's own file, because the documents built for each blend layer keep only its system attributes.</remarks>
    public static string? ReferenceOf(string vmat)
    {
        var document = KeyValues.Parse(File.ReadAllText(vmat));
        if (document.Pairs.Count != 1 || document.Pairs[0].Value is not KeyValueBlock root) return null;
        if (root.Block("ToolAttributes") is not { } attributes) return null;
        foreach (var (key, value) in attributes.Scalars())
            if (key.Equals(ReferenceKey, StringComparison.OrdinalIgnoreCase) && value.Trim().Length > 0) return value.Trim();
        return null;
    }

    /// <summary>Finds the sheet a material names, searching the content trees that belong to where the material came from.</summary>
    /// <param name="reference">The authored path, which starts at the content root and may use either slash.</param>
    /// <param name="origin">The pack or loose file the material was read from.</param>
    /// <param name="exportRoot">The folder the material was exported or read into, searched first for a loose content tree.</param>
    /// <returns>The file, or null when no content tree holds it, which is normal without the Workshop Tools or for a workshop pack.</returns>
    public static string? Locate(string reference, string origin, string exportRoot)
    {
        var relative = reference.Replace('\\', '/').Trim('/');
        var parts = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(part => part is "." or "..") || Path.IsPathRooted(relative)) return null;
        foreach (var root in ContentRoots(origin, exportRoot))
        {
            var candidate = Path.Combine([root, .. parts]);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>The folders a content path resolves against: the export folder, then <c>content\&lt;mod&gt;</c> and the other content mods.</summary>
    private static List<string> ContentRoots(string origin, string exportRoot)
    {
        var roots = new List<string>();
        void Add(string path)
        {
            if (Directory.Exists(path) && !roots.Contains(path, StringComparer.OrdinalIgnoreCase)) roots.Add(path);
        }
        Add(exportRoot);
        for (var folder = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(origin))!); folder?.Parent is { } parent; folder = parent)
        {
            if (!parent.Name.Equals("game", StringComparison.OrdinalIgnoreCase) || parent.Parent is null) continue;
            var content = Path.Combine(parent.Parent.FullName, "content");
            Add(Path.Combine(content, folder.Name));
            if (Directory.Exists(content))
                foreach (var other in Directory.EnumerateDirectories(content).Take(64)) Add(other);
            break;
        }
        return roots;
    }

    /// <summary>Reads a Source 2 text KV3 sheet.</summary>
    public static HotspotSheet Load(string reference, string path)
    {
        if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new InvalidDataException($"Hotspot sheet {path} is larger than 4 MiB.");
        var documents = Kv3.ParseDocuments(File.ReadAllText(path));
        if (documents.Count != 1 || documents[0]["RectangleSets"] is not JsonArray sets)
            throw new InvalidDataException($"{Path.GetFileName(path)} is not a Source 2 rectangle sheet.");
        var rectangles = new List<Rect>();
        bool named = false, tiling = false, inset = false;
        var empty = 0;
        foreach (var entry in sets)
        {
            if (entry is not JsonObject set) throw new InvalidDataException($"{Path.GetFileName(path)}: a rectangle set is not an object.");
            named |= set["name"]?.GetValue<string>() is { Length: > 0 };
            var (setRotate, setTiling) = Properties(set["properties"]);
            tiling |= setTiling;
            foreach (var item in set["rectangles"] as JsonArray ?? [])
            {
                if (item is not JsonObject values) throw new InvalidDataException($"{Path.GetFileName(path)}: a rectangle is not an object.");
                var (min, max) = (Pair(values["min"], path), Pair(values["max"], path));
                if (values["inset"] is JsonArray offsets && offsets.Any(value => Number(value, path) != 0)) inset = true;
                var (rotate, tiles) = Properties(values["properties"]);
                tiling |= tiles;
                var rect = new Rect(Math.Min(min.X, max.X), Math.Min(min.Y, max.Y), Math.Max(min.X, max.X), Math.Max(min.Y, max.Y), values["properties"] is JsonObject own && own.ContainsKey("allowRotation") ? rotate : setRotate);
                if (rect.MaxX <= rect.MinX || rect.MaxY <= rect.MinY) empty++;
                else rectangles.Add(rect);
                if (rectangles.Count > 4096) throw new InvalidDataException($"{Path.GetFileName(path)} has more than 4096 rectangles.");
            }
        }
        if (rectangles.Count == 0) throw new InvalidDataException($"{Path.GetFileName(path)} has no rectangles.");
        var notes = new List<string>();
        if (named) notes.Add("Named Source 2 rectangle sets are merged into one Hammer++ sheet");
        if (tiling) notes.Add("Hammer++ has no allowTiling; tiling rectangles are written as plain ones");
        if (inset) notes.Add("Hammer++ has no rectangle inset; insets are dropped");
        if (empty > 0) notes.Add($"{empty} zero-area rectangles skipped");
        return new(reference, path, rectangles, notes);
    }

    private static (bool Rotate, bool Tiling) Properties(JsonNode? node) => node is JsonObject properties
        ? (properties["allowRotation"]?.GetValue<bool>() == true, properties["allowTiling"]?.GetValue<bool>() == true)
        : (false, false);

    private static (double X, double Y) Pair(JsonNode? node, string path) => node is JsonArray { Count: 2 } values
        ? (Number(values[0], path), Number(values[1], path))
        : throw new InvalidDataException($"{Path.GetFileName(path)}: rectangle coordinates must be two numbers.");

    private static double Number(JsonNode? node, string path) => node is JsonValue value &&
        (value.TryGetValue<long>(out var whole) ? whole : value.TryGetValue<double>(out var real) ? real : double.NaN) is var number && double.IsFinite(number)
        ? number : throw new InvalidDataException($"{Path.GetFileName(path)}: invalid rectangle coordinate {node?.ToJsonString()}.");

    /// <summary>Writes the sheet as Hammer++ text in pixels of a <paramref name="width"/> by <paramref name="height"/> texture.</summary>
    /// <remarks>Coordinates round the way the Hotspot editor rounds them, so both give the same file for the same sheet and size.</remarks>
    public string Hammer(int width, int height)
    {
        int Pixels(double units, int size) => checked((int)Math.Round(units * size / Extent));
        var output = new StringBuilder("Rectangles\n{\n");
        foreach (var rect in rectangles)
        {
            var (x, y, right, bottom) = (Pixels(rect.MinX, width), Pixels(rect.MinY, height), Pixels(rect.MaxX, width), Pixels(rect.MaxY, height));
            output.Append(CultureInfo.InvariantCulture, $"\trectangle\n\t{{\n\t\tmin\t\t\"{x} {y}\"\n\t\tmax\t\t\"{right} {bottom}\"\n");
            if (rect.Rotate) output.Append("\t\trotate\t1\n");
            output.Append("\t}\n");
        }
        return output.Append("}\n").ToString();
    }

    /// <summary>Whether a blend layer is sampled with the first layer's texture coordinates, so the first layer's sheet fits it too.</summary>
    /// <remarks>
    /// Each layer is ported as a brush material of its own, and a brush face maps its whole texture the same way. A layer authored at
    /// another scale or projected along the world axes has a different layout, so the sheet would cut it in the wrong places. Layers
    /// of shaders this does not know keep the sheet, as the parallax and two-way materials Alyx hotspots all share one layout.
    /// </remarks>
    public static bool SharesLayerUvs(string vmat, string layer)
    {
        var index = layer.Length == 1 && layer[0] is >= 'A' and <= 'Z' ? layer[0] - 'A' : 0;
        if (index == 0) return true;
        var document = KeyValues.Parse(File.ReadAllText(vmat));
        if (document.Pairs.Count != 1 || document.Pairs[0].Value is not KeyValueBlock root) return true;
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in root.Scalars()) fields[key] = value;
        var shader = fields.GetValueOrDefault("shader", "");
        if (shader.Contains("triplanar", StringComparison.OrdinalIgnoreCase) || shader.Contains("membrane", StringComparison.OrdinalIgnoreCase)) return false;
        string? first, own;
        if (fields.ContainsKey("g_vTexCoordScale0")) (first, own) = ("g_vTexCoordScale0", $"g_vTexCoordScale{index}");
        else if (fields.ContainsKey("g_vFrontTexCoordScale") || fields.ContainsKey("g_vBackTexCoordScale")) (first, own) = ("g_vFrontTexCoordScale", index == 1 ? "g_vBackTexCoordScale" : null);
        else (first, own) = (null, index == 1 ? "g_vTexCoordScale2" : null);
        return Scale(fields, first) == Scale(fields, own);
    }

    private static (double U, double V) Scale(Dictionary<string, string> fields, string? key)
    {
        if (key is null || !fields.TryGetValue(key, out var text)) return (1.0, 1.0);
        var values = text.Trim('[', ']', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(value => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : 1.0).ToArray();
        return values.Length >= 2 ? (values[0], values[1]) : (1.0, 1.0);
    }
}
