using System.Globalization;
using System.Text.RegularExpressions;

namespace PortingKit.Addons.Porting;

/// <summary>One entity connection as Source 2 Viewer prints it: <c>@OnTrigger Delay=1 StartSound target param</c>.</summary>
public sealed record MapOutput(string Output, string Target, string Input, string Parameter, double Delay, int Times);

/// <summary>One entity read from a decompiled <c>.vents</c> lump.</summary>
public sealed class MapEntity
{
    public Dictionary<string, string> Keys { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<MapOutput> Outputs { get; } = [];

    public string ClassName => Get("classname");

    public string Get(string key, string fallback = "") => Keys.TryGetValue(key, out var value) ? value : fallback;

    public double Number(string key, double fallback = 0.0) =>
        double.TryParse(Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    public bool Flag(string key, bool fallback = false) => Get(key).Trim().ToLowerInvariant() switch
    {
        "1" or "true" => true,
        "0" or "false" => false,
        _ => fallback
    };

    /// <summary>A space separated vector key such as <c>origin</c> or <c>angles</c>.</summary>
    public V3 Vector(string key, V3 fallback = default)
    {
        var parts = EntityLump.Numbers(Get(key));
        return parts.Length >= 3 ? new(parts[0], parts[1], parts[2]) : fallback;
    }

    /// <summary>A colour key, either <c>[ r, g, b, a ]</c> or <c>r g b</c>, as 0 to 255 channels.</summary>
    public double[] Color(string key, double[] fallback)
    {
        var parts = EntityLump.Numbers(Get(key));
        return parts.Length >= 3 ? parts : fallback;
    }
}

/// <summary>Reads the text Source 2 Viewer writes when it decompiles an entity lump.</summary>
/// <remarks>Each entity starts with a <c>====N====</c> line and lists one key per line, the key padded out to a value
/// column. Long values such as rope path nodes are wrapped in triple quotes over several lines. Connections follow the
/// keys, one per line, starting with <c>@</c>.</remarks>
public static partial class EntityLump
{
    [GeneratedRegex(@"^====\d+====\s*$")]
    private static partial Regex Separator();

    [GeneratedRegex(@"^(?<key>\S+)\s+(?<value>.*)$")]
    private static partial Regex KeyLine();

    [GeneratedRegex(@"-?\d+(?:\.\d+)?(?:[eE][-+]?\d+)?")]
    private static partial Regex NumberPattern();

    public static double[] Numbers(string text) =>
        NumberPattern().Matches(text).Select(match => double.Parse(match.Value, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();

    public static List<MapEntity> Parse(string text)
    {
        var entities = new List<MapEntity>();
        MapEntity? current = null;
        var lines = text.Replace("\r\n", "\n").Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index].Trim();
            if (Separator().IsMatch(line))
            {
                current = new MapEntity();
                entities.Add(current);
                continue;
            }
            if (current is null || line.Length == 0) continue;
            if (line.StartsWith('@'))
            {
                if (ParseOutput(line) is { } output) current.Outputs.Add(output);
                continue;
            }
            var match = KeyLine().Match(line);
            if (!match.Success) continue;
            var value = match.Groups["value"].Value.Trim();
            if (value.StartsWith("\"\"\"", StringComparison.Ordinal))
            {
                var body = new List<string>();
                var rest = value[3..];
                while (!rest.Contains("\"\"\"", StringComparison.Ordinal) && index + 1 < lines.Length)
                {
                    body.Add(rest);
                    rest = lines[++index];
                }
                body.Add(rest.Replace("\"\"\"", ""));
                value = string.Join("\n", body);
            }
            else if (value.Length >= 2 && value[0] == '"' && value[^1] == '"') value = value[1..^1];
            current.Keys[match.Groups["key"].Value] = value;
        }
        return entities.Where(entity => entity.ClassName.Length > 0).ToList();
    }

    /// <summary>Reads <c>@Output [Delay=d] [Times=n] [OnlyOnce] Input Target [Parameter]</c>.</summary>
    private static MapOutput? ParseOutput(string line)
    {
        var tokens = line[1..].Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (tokens.Count < 3) return null;
        var output = tokens[0];
        tokens.RemoveAt(0);
        var delay = 0.0;
        var times = -1;
        while (tokens.Count > 0 && (tokens[0].Contains('=') || tokens[0].Equals("OnlyOnce", StringComparison.OrdinalIgnoreCase)))
        {
            if (tokens[0].Equals("OnlyOnce", StringComparison.OrdinalIgnoreCase))
            {
                times = 1;
                tokens.RemoveAt(0);
                continue;
            }
            var (name, value) = (tokens[0][..tokens[0].IndexOf('=')], tokens[0][(tokens[0].IndexOf('=') + 1)..]);
            if (name.Equals("Delay", StringComparison.OrdinalIgnoreCase)) double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out delay);
            else if (name.Equals("Times", StringComparison.OrdinalIgnoreCase)) int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out times);
            tokens.RemoveAt(0);
        }
        if (tokens.Count < 2) return null;
        return new MapOutput(output, tokens[1], tokens[0], string.Join(' ', tokens.Skip(2)), delay, times);
    }
}
