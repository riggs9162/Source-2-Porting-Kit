using System.Collections.Concurrent;

namespace PortingKit.Addons.Porting;

/// <summary>Converts each material once per process, however many models use it.</summary>
/// <remarks>Every model carries its own payload, so a folder of props sharing a few materials used to convert the same
/// textures again for each model. A later model links the files the first one made, after checking they are unchanged.</remarks>
internal static class BuiltMaterials
{
    private sealed class Slot
    {
        public string Payload = "";
        public Dictionary<string, string> Files = [];
        public List<string> Notes = [];
        public string Shader = "";
    }

    private static readonly ConcurrentDictionary<string, Slot> Slots = new(StringComparer.Ordinal);

    /// <summary>Returns the material's notes and shader, building its files or linking the ones already built.</summary>
    /// <param name="identity">Everything the output depends on: the source, the target and the settings. Empty always builds.</param>
    /// <param name="payload">The model's payload folder.</param>
    /// <param name="written">Receives every file the material consists of.</param>
    public static (List<string> Notes, string Shader) GetOrBuild(string identity, string payload, List<string> written, PortContext context, Func<(MaterialResult Result, string Shader)> build)
    {
        if (identity.Length == 0) return Built(build(), written);
        var slot = Slots.GetOrAdd(identity, _ => new());
        lock (slot)
        {
            if (Link(slot, payload) is { } linked)
            {
                written.AddRange(linked);
                context.Log($"Reusing {Path.GetFileName(linked[0])} and its {linked.Count - 1} other file(s) from an earlier model");
                return ([.. slot.Notes], slot.Shader);
            }
            var made = build();
            slot.Files = [];
            if (made.Result.Written.Count > 0 && made.Result.Written.All(path => WorkflowPaths.Within(path, payload)))
            {
                slot.Payload = payload;
                slot.Files = made.Result.Written.Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(path => Path.GetRelativePath(payload, path), Digest.File, StringComparer.OrdinalIgnoreCase);
                slot.Notes = [.. made.Result.Notes];
                slot.Shader = made.Shader;
            }
            return Built(made, written);
        }
    }

    private static (List<string> Notes, string Shader) Built((MaterialResult Result, string Shader) made, List<string> written)
    {
        written.AddRange(made.Result.Written);
        return ([.. made.Result.Notes], made.Shader);
    }

    /// <summary>Links a slot's files into another payload, or returns null when they changed or are gone.</summary>
    private static List<string>? Link(Slot slot, string payload)
    {
        if (slot.Files.Count == 0) return null;
        try
        {
            var linked = new List<string>();
            foreach (var (relative, digest) in slot.Files)
            {
                var source = Path.Combine(slot.Payload, relative);
                if (!File.Exists(source) || Digest.File(source) != digest) return null;
                var target = Path.Combine(payload, relative);
                if (!source.Equals(target, StringComparison.OrdinalIgnoreCase)) SharedFiles.LinkOrCopy(source, target);
                linked.Add(target);
            }
            return linked;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
