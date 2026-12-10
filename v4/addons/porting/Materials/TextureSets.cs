using System.Text.RegularExpressions;

namespace PortingKit.Addons.Porting;

/// <summary>One asset's loose textures, grouped by filename and resolved to roles.</summary>
public sealed class TextureSet(string key, string name, string directory)
{
    public string Key { get; } = key;
    public string Name { get; } = name;
    public string Directory { get; } = directory;
    public List<string> Files { get; } = [];
    public Dictionary<string, string> Resolved { get; } = [];
    public string? Orm { get; set; }
    public List<string> Warnings { get; } = [];

    /// <summary>Whether a role has a file, counting the three maps a packed ORM carries.</summary>
    public bool Has(string role) => Resolved.ContainsKey(role) || (Orm is not null && role is "ao" or "roughness" or "metallic");

    public bool Buildable => Resolved.ContainsKey("color");

    /// <summary>The roles found, in claim order, for logs and the report.</summary>
    public string Roles()
    {
        var found = TextureSets.Roles.Where(Has).ToList();
        if (Orm is not null) found.Add("orm");
        return found.Count == 0 ? "-" : string.Join(", ", found);
    }

    /// <summary>The builder's input record, with any packed ORM split in memory.</summary>
    /// <remarks>An explicit single-channel map beside an ORM wins its role, because authoring one deliberately is the stronger signal.</remarks>
    public MaterialSource ToSource(bool includeSelfillum)
    {
        FloatImage? ao = null, roughness = null, metallic = null;
        if (Orm is not null && Textures.LoadRgba(Orm) is { } packed) (ao, roughness, metallic) = PbrMaps.SplitOrm(packed);
        PixelSource? Pick(string role, FloatImage? fallback) => Resolved.TryGetValue(role, out var path) ? path : fallback;
        return new MaterialSource
        {
            Color = Pick("color", null),
            Normal = Pick("normal", null),
            Ao = Pick("ao", ao),
            Roughness = Pick("roughness", roughness),
            Metallic = Pick("metallic", metallic),
            Translucency = Pick("translucency", null),
            Heightmap = Pick("heightmap", null),
            Selfillum = includeSelfillum ? Pick("selfillum", null) : null
        };
    }
}

/// <summary>Groups a folder of loose PBR textures into material sets by filename.</summary>
/// <remarks>
/// <para>Substance exports, marketplace packs and hand-edited Source 2 textures arrive as PNG, TGA or JPEG files whose only structure is their names, such
/// as <c>crate_01_BaseColor.png</c> beside <c>crate_01_Normal.png</c>. A stem is split on <c>_</c>, <c>-</c>, <c>.</c> and space, and
/// role and noise words are dropped to leave the asset key, so both of those reduce to <c>crate_01</c> and group. Grouping is per
/// folder, so two folders can each hold a <c>crate_01</c> without one stealing the other's normal map.</para>
/// <para>A packed ORM is claimed first, because <c>foo_orm</c> would otherwise score as roughness. The rest are scored per role: exact
/// role words beat weak ones such as <c>base</c>, a normal labelled DirectX beats one labelled OpenGL, and files beside the ORM are
/// preferred.</para>
/// <para>Two files that claim one role equally, such as <c>_metal</c> beside <c>_metallic</c>, usually mean a re-export left an older
/// file behind, so the most recently written one wins and the others are named in a warning. Files written at the same moment are a
/// real question about which map was meant, so that role stays empty instead of taking a coin flip.</para>
/// </remarks>
public static partial class TextureSets
{
    /// <summary>Roles resolved by name, in the order they are claimed.</summary>
    public static readonly string[] Roles = ["color", "normal", "ao", "roughness", "metallic", "selfillum", "heightmap", "translucency"];

    /// <summary>Image formats the texture decoders read.</summary>
    public static readonly string[] Extensions = [".png", ".tga", ".jpg", ".jpeg"];

    private static readonly Dictionary<string, string[]> RoleTokens = new()
    {
        ["orm"] = ["orm", "arm", "rma", "occlusionroughnessmetallic"],
        ["color"] = ["color", "colour", "albedo", "diffuse", "basecolor", "base_color", "basecolour", "base", "col", "bc", "diff"],
        ["normal"] = ["normal", "normalgl", "normal_opengl", "normaldx", "normal_dx", "nrm", "nor", "normals", "nrml"],
        ["ao"] = ["ao", "occlusion", "ambientocclusion", "ambient_occlusion", "occ", "mixed_ao"],
        ["roughness"] = ["roughness", "rough", "rgh"],
        ["metallic"] = ["metallic", "metal", "metalness", "mtl"],
        ["selfillum"] = ["emissive", "emission", "emit", "illum", "illumin", "glow", "selfillum", "self_illum"],
        ["heightmap"] = ["height", "displacement", "disp", "heightmap", "parallax"],
        ["translucency"] = ["opacity", "transparency", "translucency", "alpha", "opac"]
    };

    private static readonly HashSet<string> NoiseTokens =
    [
        "psd", "tga", "png", "jpg", "jpeg", "tif", "tiff", "bmp", "1k", "2k", "4k", "8k", "16k", "512", "1024", "2048", "4096", "8192",
        "directx", "opengl", "dx", "gl", "ogl", "hi", "lo", "low", "high", "tile", "tiling", "map"
    ];

    private static readonly HashSet<string> WeakTokens = ["base", "d", "n", "r", "m"];
    private static readonly HashSet<string> DirectxTokens = ["directx", "dx", "normaldx", "normal_dx", "normaldirectx"];
    private static readonly HashSet<string> OpenglTokens = ["opengl", "gl", "ogl", "normalgl", "normal_opengl"];
    private static readonly HashSet<string> Droppable = [.. RoleTokens.Values.SelectMany(tokens => tokens), .. NoiseTokens];

    [GeneratedRegex(@"[\s._\-]+")]
    private static partial Regex Separators();

    [GeneratedRegex("^(?=[0-9a-f]*[0-9])(?=[0-9a-f]*[a-f])[0-9a-f]{6,}$", RegexOptions.IgnoreCase)]
    private static partial Regex HashToken();

    /// <summary>Whether a filename token is a content hash rather than part of the asset's name.</summary>
    /// <remarks>Source 2 Viewer names a texture that one channel was split out of after the compiled resource, so the roughness and
    /// metal of <c>combine_lock01</c> arrive as <c>combine_lock01_c2dc8ec_rough</c> and <c>combine_lock01_db1e9f58_metal</c>. Kept, those
    /// hashes make every map its own set and the colour loses its specular inputs. A hash needs six or more hex characters mixing digits
    /// and letters, so plain words such as <c>facade</c> and numbers such as <c>202401</c> stay part of the name.</remarks>
    private static bool IsHash(string token) => HashToken().IsMatch(token);

    private static string[] Split(string stem) => Separators().Split(stem).Where(token => token.Length > 0).ToArray();

    private static HashSet<string> Tokens(string path) => [.. Split(Path.GetFileNameWithoutExtension(path)).Select(token => token.ToLowerInvariant())];

    /// <summary>Reduces a filename stem to its grouping key and the material name it produces.</summary>
    public static (string Key, string Name) AssetKey(string stem)
    {
        var kept = Split(stem).Where(token => !Droppable.Contains(token.ToLowerInvariant()) && !IsHash(token)).ToArray();
        if (kept.Length == 0) return (stem.ToLowerInvariant(), stem);
        return (string.Join('_', kept).ToLowerInvariant(), string.Join('_', kept));
    }

    /// <summary>Groups every texture under a folder into role-resolved sets, ordered by folder and key.</summary>
    public static List<TextureSet> Scan(string root, bool recursive)
    {
        var groups = new Dictionary<(string, string), TextureSet>();
        var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        foreach (var path in System.IO.Directory.EnumerateFiles(root, "*", option))
        {
            if (!Extensions.Contains(Path.GetExtension(path).ToLowerInvariant())) continue;
            var directory = Path.GetDirectoryName(path)!;
            var (key, name) = AssetKey(Path.GetFileNameWithoutExtension(path));
            if (!groups.TryGetValue((directory, key), out var group)) groups[(directory, key)] = group = new TextureSet(key, name, directory);
            group.Files.Add(path);
        }
        var sets = groups.Values.OrderBy(set => set.Directory, StringComparer.OrdinalIgnoreCase).ThenBy(set => set.Key, StringComparer.Ordinal).ToList();
        foreach (var set in sets) Resolve(set);
        return sets;
    }

    /// <summary>Assigns each file in a set to at most one role.</summary>
    public static void Resolve(TextureSet set)
    {
        var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        set.Orm = Best(set, "orm", claimed);
        if (set.Orm is not null) claimed.Add(set.Orm);
        foreach (var role in Roles)
        {
            if (Best(set, role, claimed) is not { } chosen) continue;
            set.Resolved[role] = chosen;
            claimed.Add(chosen);
        }
    }

    private static double Score(TextureSet set, string role, string path)
    {
        var tokens = Tokens(path);
        var matches = RoleTokens[role].Where(tokens.Contains).ToArray();
        if (matches.Length == 0) return double.NaN;
        var score = matches.Max(token => WeakTokens.Contains(token) ? 50.0 : 100.0);
        if (role == "normal" && tokens.Overlaps(DirectxTokens)) score += 20.0;
        else if (role == "normal" && tokens.Overlaps(OpenglTokens)) score -= 10.0;
        if (set.Orm is not null && Path.GetDirectoryName(path) == Path.GetDirectoryName(set.Orm)) score += 10.0;
        return score;
    }

    private static string? Best(TextureSet set, string role, HashSet<string> claimed)
    {
        var scored = set.Files.Where(path => !claimed.Contains(path)).Select(path => (Score: Score(set, role, path), Path: path)).Where(item => !double.IsNaN(item.Score)).ToArray();
        if (scored.Length == 0) return null;
        var best = scored.Max(item => item.Score);
        var tied = scored.Where(item => item.Score == best).Select(item => item.Path).OrderByDescending(File.GetLastWriteTimeUtc).ThenBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).ToArray();
        if (tied.Length == 1) return tied[0];
        var names = string.Join(", ", tied.Select(Path.GetFileName));
        if (File.GetLastWriteTimeUtc(tied[0]) == File.GetLastWriteTimeUtc(tied[1]))
        {
            set.Warnings.Add($"ambiguous {role}, written at the same time: {names}");
            return null;
        }
        set.Warnings.Add($"{role}: took the newest of {names}");
        return tied[0];
    }
}
