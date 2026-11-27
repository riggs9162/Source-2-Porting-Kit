using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PortingKit.Desktop;

/// <summary>Lists the files in a Valve pack from its <c>_dir.vpk</c> alone, without opening the numbered archives.</summary>
internal static class VpkIndex
{
    private const uint Signature = 0x55AA1234;
    private static readonly ConcurrentDictionary<(string Path, DateTime Written), string[]> Cache = new();

    /// <summary>Every file path in the pack, in name order. Repeated reads of an unchanged pack come from memory.</summary>
    public static string[] Read(string path)
    {
        var full = Path.GetFullPath(path);
        var key = (full.ToUpperInvariant(), File.GetLastWriteTimeUtc(full));
        return Cache.GetOrAdd(key, _ => Parse(full));
    }

    private static string[] Parse(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        using var reader = new BinaryReader(stream, Encoding.UTF8);
        if (reader.ReadUInt32() != Signature)
            throw new InvalidDataException("This is not a Valve pack directory. Choose a file ending in _dir.vpk.");
        var version = reader.ReadUInt32();
        reader.ReadUInt32();
        if (version == 2)
            reader.ReadBytes(16);
        else if (version != 1)
            throw new InvalidDataException($"Pack version {version} is not supported.");
        var files = new List<string>();
        while (ReadText(reader) is { Length: > 0 } extension)
            while (ReadText(reader) is { Length: > 0 } folder)
                while (ReadText(reader) is { Length: > 0 } name)
                {
                    reader.ReadUInt32();
                    var preload = reader.ReadUInt16();
                    reader.ReadBytes(12);
                    if (preload > 0)
                        reader.ReadBytes(preload);
                    var file = extension == " " ? name : $"{name}.{extension}";
                    files.Add(folder == " " ? file : $"{folder}/{file}");
                }
        files.Sort(StringComparer.OrdinalIgnoreCase);
        return [.. files];
    }

    private static string ReadText(BinaryReader reader)
    {
        var bytes = new List<byte>(48);
        for (var value = reader.ReadByte(); value != 0; value = reader.ReadByte())
            bytes.Add(value);
        return Encoding.UTF8.GetString([.. bytes]);
    }
}

/// <summary>Finds installed Steam games' Source 2 packs by checking a handful of known paths, never by scanning drives.</summary>
internal static partial class SteamPacks
{
    private static readonly (string Game, string Pack)[] Known =
    [
        ("Half-Life: Alyx", "Half-Life Alyx/game/hlvr/pak01_dir.vpk"),
        ("Counter-Strike 2", "Counter-Strike Global Offensive/game/csgo/pak01_dir.vpk"),
        ("Deadlock", "Deadlock/game/citadel/pak01_dir.vpk"),
        ("Dota 2", "dota 2 beta/game/dota/pak01_dir.vpk"),
        ("SteamVR Home", "SteamVR/tools/steamvr_environments/game/steamtours/pak01_dir.vpk"),
        ("Half-Life: Alyx core", "Half-Life Alyx/game/core/pak01_dir.vpk")
    ];

    /// <summary>The Steam library folders named in Steam's own library list.</summary>
    public static IReadOnlyList<string> Libraries()
    {
        var steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string
                    ?? Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string;
        if (steam is null)
            return [];
        var libraries = new List<string> { Path.GetFullPath(steam) };
        var list = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        try
        {
            if (File.Exists(list))
                foreach (Match match in LibraryPath().Matches(File.ReadAllText(list)))
                    libraries.Add(Path.GetFullPath(match.Groups[1].Value.Replace(@"\\", @"\")));
        }
        catch (IOException)
        {
        }
        return [.. libraries.Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The known game packs present on this computer.</summary>
    public static IReadOnlyList<(string Game, string Path)> Find()
    {
        var found = new List<(string, string)>();
        foreach (var library in Libraries())
            foreach (var (game, pack) in Known)
            {
                var path = Path.Combine(library, "steamapps", "common", pack.Replace('/', Path.DirectorySeparatorChar));
                try
                {
                    if (File.Exists(path))
                        found.Add((game, path));
                }
                catch (IOException)
                {
                }
            }
        return found;
    }

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex LibraryPath();
}
