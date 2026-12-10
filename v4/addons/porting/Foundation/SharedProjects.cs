namespace PortingKit.Addons.Porting;

/// <summary>The model and map projects that use the shared cache, so a cleanup knows whose files it must keep.</summary>
public static class SharedProjects
{
    private static readonly object Gate = new();

    private static string ListPath(string sharedCache) => Path.Combine(Path.GetFullPath(sharedCache), "projects.txt");

    /// <summary>Records a project folder as a user of the shared cache.</summary>
    public static void Register(string sharedCache, string project)
    {
        if (sharedCache.Length == 0) return;
        var full = Path.GetFullPath(project);
        lock (Gate)
        {
            var known = List(sharedCache);
            if (known.Contains(full, StringComparer.OrdinalIgnoreCase)) return;
            Fmt.WriteText(ListPath(sharedCache), string.Join('\n', [.. known, full]) + "\n");
        }
    }

    /// <summary>Every project folder recorded so far, whether or not it still exists.</summary>
    public static List<string> List(string sharedCache)
    {
        var path = ListPath(sharedCache);
        return File.Exists(path) ? [.. File.ReadAllLines(path).Select(line => line.Trim()).Where(line => line.Length > 0)] : [];
    }
}
