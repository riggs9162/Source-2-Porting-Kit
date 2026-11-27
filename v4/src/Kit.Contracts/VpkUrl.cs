using System.Text.RegularExpressions;

namespace PortingKit;

/// <summary>Reads the link Source 2 Viewer copies for a file or folder inside a pack.</summary>
/// <remarks>
/// <para>The viewer writes two forms. The older one names the pack by its full path,
/// <c>vpk:S:/SteamLibrary/steamapps/common/Half-Life Alyx/game/hlvr/pak01_dir.vpk:materials/tiles/</c>. The newer one
/// names it by Steam app id and a path inside that game's install folder,
/// <c>vpk:steam:546560/game/hlvr/pak01_dir.vpk:materials/tiles/</c>, which is resolved through the Steam libraries
/// on this machine.</para>
/// <para>A full path contains a drive colon of its own, so the split is anchored on the <c>.vpk:</c> boundary rather
/// than the first colon.</para>
/// </remarks>
public static partial class VpkUrl
{
    private const string SteamPrefix = "steam:";

    /// <summary>True when the text starts like a copied link, well-formed or not.</summary>
    public static bool IsUrl(string text) => Clean(text).StartsWith("vpk:", StringComparison.OrdinalIgnoreCase);

    /// <summary>Splits a copied link into the pack on disk and the path inside it.</summary>
    /// <returns>The pack as a filesystem path and the inner path with forward slashes and no leading slash, which is
    /// empty when the link names only the pack. Null when the text is not a link or has no <c>.vpk:</c> boundary.</returns>
    /// <exception cref="InvalidDataException">The link names a Steam app that is not installed in any Steam library.</exception>
    public static (string Archive, string Resource)? Parse(string text)
    {
        var value = Clean(text);
        if (!value.StartsWith("vpk:", StringComparison.OrdinalIgnoreCase)) return null;
        var body = value[4..];
        var at = body.IndexOf(".vpk:", StringComparison.OrdinalIgnoreCase);
        if (at < 0) return null;
        var archive = body[..(at + 4)];
        if (archive.Length == ".vpk".Length) return null;
        var resource = body[(at + 5)..].Trim().Replace('\\', '/').TrimStart('/');
        return (ResolveArchive(archive), resource);
    }

    /// <summary>Turns the pack part of a link into a filesystem path; a plain path is returned unchanged.</summary>
    /// <exception cref="InvalidDataException">The pack names a Steam app that is not installed in any Steam library.</exception>
    public static string ResolveArchive(string archive)
    {
        if (!archive.StartsWith(SteamPrefix, StringComparison.OrdinalIgnoreCase)) return archive;
        var rest = archive[SteamPrefix.Length..].Replace('\\', '/');
        var slash = rest.IndexOf('/');
        var appId = slash < 0 ? rest : rest[..slash];
        if (appId.Length == 0 || !appId.All(char.IsAsciiDigit))
            throw new InvalidDataException($"Expected vpk:steam:<app id>/<path>.vpk:<resource>, got a pack of: {archive}");
        var inner = slash < 0 ? "" : rest[(slash + 1)..].TrimStart('/');
        var install = SteamInstallFolder(appId)
            ?? throw new InvalidDataException($"Steam app {appId} is not installed in any Steam library on this computer, so {archive} cannot be found. Install the game or paste the pack's full path instead.");
        return Path.Combine(install, inner.Replace('/', Path.DirectorySeparatorChar));
    }

    /// <summary>The install folder of a Steam app, found through every library Steam knows about.</summary>
    public static string? SteamInstallFolder(string appId)
    {
        foreach (var library in SteamLibraries())
        {
            var manifest = Path.Combine(library, "steamapps", $"appmanifest_{appId}.acf");
            if (!File.Exists(manifest)) continue;
            var match = InstallDirPattern().Match(File.ReadAllText(manifest));
            if (!match.Success) continue;
            var folder = Path.Combine(library, "steamapps", "common", Unescape(match.Groups[1].Value));
            if (Directory.Exists(folder)) return folder;
        }
        return null;
    }

    private static IEnumerable<string> SteamLibraries()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in SteamRoots())
        {
            var full = Path.GetFullPath(root);
            if (!Directory.Exists(full) || !seen.Add(full)) continue;
            yield return full;
            var folders = Path.Combine(full, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(folders)) continue;
            foreach (Match match in LibraryPathPattern().Matches(File.ReadAllText(folders)))
            {
                var library = Path.GetFullPath(Unescape(match.Groups[1].Value));
                if (Directory.Exists(library) && seen.Add(library)) yield return library;
            }
        }
    }

    private static IEnumerable<string> SteamRoots()
    {
        if (OperatingSystem.IsWindows())
        {
            foreach (var (hive, key, name) in new[]
            {
                (Microsoft.Win32.Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
                (Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
                (Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath"),
            })
            {
                using var opened = hive.OpenSubKey(key);
                if (opened?.GetValue(name) is string path && path.Length > 0) yield return path;
            }
            var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            if (programs.Length > 0) yield return Path.Combine(programs, "Steam");
        }
        else
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            yield return Path.Combine(home, ".steam", "steam");
            yield return Path.Combine(home, ".local", "share", "Steam");
        }
    }

    private static string Clean(string text) => text.Trim().Trim('"').Trim();

    /// <summary>Steam's KeyValues files escape backslashes in quoted values.</summary>
    private static string Unescape(string value) => value.Replace(@"\\", @"\");

    [GeneratedRegex("\"path\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.IgnoreCase)]
    private static partial Regex LibraryPathPattern();

    [GeneratedRegex("\"installdir\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.IgnoreCase)]
    private static partial Regex InstallDirPattern();
}
