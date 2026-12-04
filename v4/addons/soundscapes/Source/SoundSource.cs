namespace PortingKit.Addons.Soundscapes;

/// <summary>One sound file a source holds.</summary>
/// <param name="Relative">Its path without the extension and without a leading <c>sounds/</c> or <c>sound/</c>
/// folder, with forward slashes, such as <c>ambient/wind/wind_lp_01</c>. Files that share it are duplicates.</param>
/// <param name="Extension">Its extension in lower case, such as <c>.vsnd_c</c> or <c>.mp3</c>.</param>
/// <param name="Key">Its path inside the pack, or its full path on disk.</param>
/// <param name="Loose">True for a file on disk, false for one inside a pack.</param>
public sealed record SoundFile(string Relative, string Extension, string Key, bool Loose)
{
    public string Name => Relative[(Relative.LastIndexOf('/') + 1)..];
}

/// <summary>Where the Sound port reads sounds from: a folder inside a game's pack, or a folder on disk.</summary>
/// <remarks>A pack is named the way Source 2 Viewer's "Copy URL" writes it, <c>vpk:&lt;pack&gt;_dir.vpk:sounds/</c>,
/// and may name one sound. A bare pack path means its <c>sounds/</c> folder. A folder on disk may hold compiled
/// <c>.vsnd_c</c> sounds, already decoded ones, or an addon's ported WAV, MP3 and OGG files.</remarks>
public sealed class SoundSource
{
    /// <summary>The extensions read from a folder, in the order a duplicate is preferred: lossless before lossy.</summary>
    public static readonly string[] Extensions = [".vsnd_c", ".wav", ".flac", ".ogg", ".mp3"];

    private readonly VpkArchive? pack;
    private readonly string location;
    private readonly string? only;

    /// <summary>The source as the user wrote it.</summary>
    public string Display { get; }

    private SoundSource(string display, VpkArchive? pack, string location, string? only)
    {
        Display = display;
        this.pack = pack;
        this.location = location;
        this.only = only;
    }

    /// <summary>Opens a source from the text a user pastes.</summary>
    public static SoundSource Open(string text)
    {
        var value = text.Trim().Trim('"');
        if (value.Length == 0) throw new InvalidDataException("Name a pack or a folder to read sounds from.");
        var isUrl = value.StartsWith("vpk:", StringComparison.OrdinalIgnoreCase);
        if (isUrl || value.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase))
        {
            var url = isUrl ? VpkUrl.Parse(value) : null;
            var archive = url?.Archive ?? (isUrl ? value[4..] : value);
            var inner = url?.Resource ?? "";
            if (!archive.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"Expected vpk:<pack>_dir.vpk:sounds/, got: {text}");
            var opened = VpkArchive.Open(archive);
            if (inner.EndsWith(".vsnd", StringComparison.OrdinalIgnoreCase)) inner += "_c";
            if (inner.EndsWith(".vsnd_c", StringComparison.OrdinalIgnoreCase))
                return opened.Contains(inner) ? new(value, opened, inner, inner) : throw new InvalidDataException($"The pack does not hold {inner}.");
            return new(value, opened, inner.Length == 0 ? "sounds/" : inner.TrimEnd('/') + "/", null);
        }
        if (Directory.Exists(value)) return new(value, null, Path.GetFullPath(value), null);
        if (File.Exists(value))
        {
            var full = Path.GetFullPath(value);
            return new(value, null, Path.GetDirectoryName(full)!, full);
        }
        throw new InvalidDataException($"Not a pack, a folder or a sound file: {text}");
    }

    /// <summary>Lists every sound the source holds, in path order.</summary>
    public IReadOnlyList<SoundFile> List()
    {
        if (pack is not null)
        {
            IEnumerable<string> keys = only is not null ? [only] : pack.List(location, ".vsnd_c");
            return [.. keys.Select(key => new SoundFile(Relative(key[..^".vsnd_c".Length]), ".vsnd_c", key, false))];
        }
        IEnumerable<string> files = only is not null ? [only] : Directory.EnumerateFiles(location, "*", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase);
        var list = new List<SoundFile>();
        foreach (var file in files)
        {
            var extension = file.EndsWith(".vsnd_c", StringComparison.OrdinalIgnoreCase) ? ".vsnd_c" : Path.GetExtension(file).ToLowerInvariant();
            if (!Extensions.Contains(extension)) continue;
            var relative = Path.GetRelativePath(location, file).Replace('\\', '/');
            list.Add(new(Relative(relative[..^extension.Length]), extension, file, true));
        }
        return list;
    }

    /// <summary>Reads one sound file's bytes.</summary>
    public byte[] Read(SoundFile file) => file.Loose ? File.ReadAllBytes(file.Key) : pack!.Read(file.Key);

    private static string Relative(string path)
    {
        foreach (var folder in new[] { "sounds/", "sound/" })
            if (path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) return path[folder.Length..];
        return path;
    }
}
