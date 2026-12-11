using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace PortingKit.Addons.Porting;

/// <summary>Validates game-relative resource paths before they reach an output tree or a QC.</summary>
public static partial class Resources
{
    private const string NamespaceRule = "Use lowercase letters, digits and underscores, with / or \\ between folders, for example my_addon/props";

    /// <summary>What a model's static form adds to its material folder.</summary>
    public const string StaticSuffix = "_static";

    /// <summary>What a model's skybox form adds to its material folder.</summary>
    public const string SkyboxSuffix = "_skybox";

    [GeneratedRegex(@"^[a-z0-9_]+(?:/[a-z0-9_]+)*$")]
    private static partial Regex NamespacePattern();

    /// <summary>Normalizes a relative path the way a POSIX path object does, or returns null when it escapes.</summary>
    private static string? Normalize(string value)
    {
        if (value.StartsWith('/') || value.Contains(':')) return null;
        var parts = value.Split('/').Where(part => part.Length > 0 && part != ".").ToArray();
        return parts.Contains("..") || parts.Length == 0 ? null : string.Join('/', parts);
    }

    /// <summary>Normalizes a material reference without collapsing its directory identity.</summary>
    public static string Token(string value)
    {
        var text = value.Replace('\\', '/').Trim().ToLowerInvariant();
        if (text.StartsWith("materials/", StringComparison.Ordinal)) text = text["materials/".Length..];
        foreach (var suffix in new[] { ".vmat_c", ".vmat", ".vmt" })
        {
            if (!text.EndsWith(suffix, StringComparison.Ordinal)) continue;
            text = text[..^suffix.Length];
            break;
        }
        return (text.Contains('"') ? null : Normalize(text)) ?? throw new InvalidDataException($"Unsafe material resource path: {value}");
    }

    /// <summary>Drops a material's own models root, because the addon's models folder already starts the path.</summary>
    public static string AddonMaterial(string value)
    {
        var token = Token(value);
        return token.StartsWith("models/", StringComparison.Ordinal) ? token["models/".Length..] : token;
    }

    /// <summary>Validates a relative game path before it is used beneath an output root.</summary>
    public static string Relative(string value)
    {
        var text = value.Replace('\\', '/');
        return Normalize(text) ?? throw new InvalidDataException($"Unsafe source resource path: {value}");
    }

    /// <summary>Accepts a namespace as typed on Windows: backslashes, capitals, spaces and stray separators.</summary>
    public static string NormalizeNamespace(string value)
    {
        var parts = value.Replace('\\', '/').Split('/').Select(part => Regex.Replace(part.Trim(), @"\s+", "_")).Where(part => part.Length > 0);
        return string.Join('/', parts).ToLowerInvariant();
    }

    /// <summary>How many folders at the start of <paramref name="rest"/> repeat the end of <paramref name="parts"/>, looking at no more than <paramref name="limit"/>.</summary>
    private static int SharedFolders(string[] parts, string[] rest, int limit)
    {
        for (var overlap = Math.Min(parts.Length, limit); overlap > 0; overlap--)
            if (parts.TakeLast(overlap).SequenceEqual(rest.Take(overlap), StringComparer.OrdinalIgnoreCase)) return overlap;
        return 0;
    }

    /// <summary>Places a resource folder beneath a namespace, using any folder they share only once.</summary>
    /// <remarks>Someone porting <c>materials/tiles</c> naturally names the namespace <c>my_addon/tiles</c>, and joining
    /// the two blindly would give <c>my_addon/tiles/tiles</c>. The longest overlap between the end of the namespace
    /// and the start of the folder is collapsed. Files use <see cref="UnderRoot"/> instead, which keeps their own name.</remarks>
    public static string UnderNamespace(string space, string folder)
    {
        var parts = space.Split('/');
        var rest = folder.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return string.Join('/', parts.Concat(rest.Skip(SharedFolders(parts, rest, rest.Length))));
    }

    /// <summary>A file's path beneath a folder, without the folders the path repeats from the end of that folder.</summary>
    /// <remarks>This is what keeps <c>models/my_addon/props_combine</c> from holding a second <c>props_combine</c>. A model's
    /// static and skybox materials live in folders named after the namespace plus <c>_static</c> or <c>_skybox</c>, and
    /// count as that same folder.</remarks>
    public static string UnderRoot(string root, string path)
    {
        var folder = root.TrimEnd('/');
        var suffix = new[] { StaticSuffix, SkyboxSuffix }.FirstOrDefault(item => folder.EndsWith(item, StringComparison.Ordinal));
        var parts = (suffix is null ? folder : folder[..^suffix.Length]).Split('/');
        var rest = path.Split('/');
        return string.Join('/', rest.Skip(SharedFolders(parts, rest, rest.Length - 1)));
    }

    /// <summary>The <c>$cdmaterials</c> folders that find these material names, the given one first.</summary>
    /// <remarks>A ragdoll's material names carry their folders and sit under one root, so a name that <see cref="UnderRoot"/>
    /// shortened on disk needs a root that many folders further up. Names that shorten nothing add no root, so the QC stays as it was.</remarks>
    public static IEnumerable<string> SearchRoots(string cdmaterials, IEnumerable<string> names)
    {
        var parts = cdmaterials.TrimEnd('/').Split('/');
        var shared = names.Select(name => SharedFolders(parts, name.Split('/'), name.Count(character => character == '/'))).Where(count => count > 0).Distinct().Order();
        return shared.Select(count => string.Join('/', parts.SkipLast(count)) + "/").Prepend(cdmaterials);
    }

    /// <summary>Explains why a normalized namespace cannot be used, or returns an empty string.</summary>
    public static string NamespaceProblem(string value)
    {
        if (NamespacePattern().IsMatch(value)) return "";
        var invalid = value.Where(c => !(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '_' or '/')).Distinct().Order().ToArray();
        return invalid.Length > 0 ? $"{NamespaceRule}. Remove: {string.Join(' ', invalid)}" : NamespaceRule;
    }
}

/// <summary>Hashes large assets without loading them into memory.</summary>
/// <remarks>A file's hash is remembered with its size and write time for as long as the backend runs, so a resume
/// that checks gigabytes of unchanged stage outputs reads none of them again.</remarks>
public static class Digest
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Length, DateTime Written, string Hash)> Known =
        new(StringComparer.OrdinalIgnoreCase);

    public static string File(string path)
    {
        var info = new FileInfo(path);
        var full = info.FullName;
        if (info.Exists && Known.TryGetValue(full, out var known) && known.Length == info.Length && known.Written == info.LastWriteTimeUtc) return known.Hash;
        string hash;
        using (var stream = System.IO.File.OpenRead(path)) hash = Convert.ToHexStringLower(SHA256.HashData(stream));
        var before = (info.Length, info.LastWriteTimeUtc);
        info.Refresh();
        if (info.Exists && before == (info.Length, info.LastWriteTimeUtc)) Known[full] = (info.Length, info.LastWriteTimeUtc, hash);
        return hash;
    }

    public static string Text(string value) => Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));
}
