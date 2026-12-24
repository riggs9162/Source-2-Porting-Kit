using System.Collections.Concurrent;

namespace PortingKit.Addons.Porting;

/// <summary>Remembers what the viewer wrote for each material and texture, so models sharing them do not decode them again.</summary>
/// <remarks>
/// Each model is extracted on its own, and most of that time goes into decoding materials. A folder of props repeats them
/// heavily: one HLA folder of 637 models asked for 143 materials 1865 times. The first export of a resource keeps its files here,
/// exactly as the viewer wrote them, and every later model that references it receives those files instead.
/// <para>The files live for one process, in a folder of their own that the next process clears. Images are hard links, which
/// nothing rewrites. VMATs are copies, because later steps edit them in place.</para>
/// </remarks>
public sealed class ResourceExports
{
    private const string WrittenMarker = "--- Dump written to \"";
    private static readonly ConcurrentDictionary<string, ResourceExports> Open = new(StringComparer.OrdinalIgnoreCase);

    private readonly string folder;
    private readonly ConcurrentDictionary<string, List<string>> files = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, List<string>> references = new(StringComparer.OrdinalIgnoreCase);

    private ResourceExports(string folder) => this.folder = folder;

    /// <summary>The exports read from one version of one archive with one exporter.</summary>
    /// <param name="shared">The shared cache folder.</param>
    /// <param name="stamp">Identifies the archive's files and the exporter.</param>
    public static ResourceExports For(string shared, string stamp)
    {
        var root = Path.Combine(Path.GetFullPath(shared), ".resources");
        return Open.GetOrAdd(Path.Combine(root, $"{Environment.ProcessId}-{stamp[..16]}"), folder =>
        {
            if (Directory.Exists(root))
                foreach (var old in Directory.GetDirectories(root).Where(path => !Open.ContainsKey(path)))
                    try
                    {
                        Directory.Delete(old, true);
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                    }
            return new(folder);
        });
    }

    /// <summary>The path the viewer printed for a file it wrote, or null for any other line.</summary>
    public static string? WrittenFile(string line)
    {
        var start = line.IndexOf(WrittenMarker, StringComparison.Ordinal);
        if (start < 0) return null;
        start += WrittenMarker.Length;
        var end = line.LastIndexOf('"');
        return end > start ? line[start..end] : null;
    }

    public bool Has(string reference) => files.ContainsKey(reference);

    /// <summary>The textures a material references, when an earlier model already asked.</summary>
    public List<string>? References(string material) => references.GetValueOrDefault(material);

    public void RememberReferences(string material, List<string> found) => references[material] = found;

    /// <summary>Puts a resource's files into a staging folder as the viewer would have written them.</summary>
    /// <returns>False when a file is gone or cannot be placed, so the resource must be exported again.</returns>
    public bool Restore(string reference, string staging)
    {
        if (!files.TryGetValue(reference, out var relative)) return false;
        try
        {
            foreach (var path in relative) Place(Path.Combine(folder, path), Path.Combine(staging, path));
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            files.TryRemove(reference, out _);
            return false;
        }
    }

    /// <summary>Keeps the files one successful export wrote, sorted by the resource each belongs to.</summary>
    /// <param name="written">Every file the viewer reported, in order. With one thread, a VMAT is followed by its own images.</param>
    /// <param name="requested">The references the export was asked for; a file belonging to anything else is not kept.</param>
    public void Remember(string staging, IReadOnlyList<string> written, IEnumerable<string> requested)
    {
        var wanted = new HashSet<string>(requested, StringComparer.OrdinalIgnoreCase);
        var found = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        List<string>? material = null;
        foreach (var path in written)
        {
            var relative = Path.GetRelativePath(staging, path);
            var name = relative.Replace('\\', '/');
            var extension = Path.GetExtension(name).ToLowerInvariant();
            if (extension == ".vmat")
            {
                material = wanted.Contains(name) ? found[name] = [relative] : null;
                continue;
            }
            if (extension != ".png")
            {
                material = null;
                continue;
            }
            var texture = Path.ChangeExtension(name, ".vtex");
            if (wanted.Contains(texture)) found[texture] = [relative];
            else if (material is not null && !material.Contains(relative)) material.Add(relative);
        }
        foreach (var (reference, relative) in found)
        {
            if (files.ContainsKey(reference)) continue;
            try
            {
                foreach (var path in relative)
                    if (!File.Exists(Path.Combine(folder, path))) Place(Path.Combine(staging, path), Path.Combine(folder, path));
                files[reference] = relative;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static void Place(string source, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (Path.GetExtension(source).Equals(".vmat", StringComparison.OrdinalIgnoreCase)) File.Copy(source, target, true);
        else SharedFiles.LinkOrCopy(source, target);
    }
}
