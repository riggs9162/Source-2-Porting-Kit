using System.Buffers.Binary;
using System.Text.Json.Nodes;

namespace PortingKit.Addons.Porting;

/// <summary>Keeps Garry's Mod from dropping meshes that need many bone batches.</summary>
/// <remarks>Before it loads a v49 strip group, <c>studiorender.dll</c> checks that every strip's flags byte is at most 1. It walks
/// the 35-byte v49 strips with the 27-byte step of v48, so only the first byte it reads is a flags byte. The sixth lands on
/// the second byte of the fifth strip's first vertex, which is above 1 for nearly every real mesh, and the third lands on the
/// index count of the third strip once that reaches 131072. A group that fails loads with no strips and draws nothing. The
/// compiler starts a new strip whenever a mesh needs more than 53 bones at once, so blended meshes on large skeletons get
/// there first. The game loads each strip group of a mesh separately, so cutting a long group into shorter ones draws the
/// same triangles and leaves the model, its vertices and its materials alone.</remarks>
public static class CompiledStripGroups
{
    /// <summary>The most strips one group may hold before the game reads a vertex offset as a flags byte.</summary>
    public const int MaximumStrips = 5;

    /// <summary>The index count from which a third strip fails the check.</summary>
    private const int ThirdStripIndices = 131072;

    private const int GroupSize = 33, StripSize = 35, VertexSize = 9, CheckedStep = 27, FlagsOffset = 18;

    private sealed record Location(int Part, int Choice, int Lod, int Mesh, int Offset)
    {
        public string Label => $"Bodypart {Part} choice {Choice} LOD {Lod} mesh {Mesh}";
    }

    private static int Int(byte[] data, long offset)
    {
        if (offset < 0 || offset + 4 > data.Length) throw new CompiledVertexError($"VTX record at {offset} exceeds {data.Length} bytes");
        return BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan((int)offset));
    }

    private static void Put(byte[] data, int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset), value);

    private static List<Location> Meshes(byte[] vtx)
    {
        var result = new List<Location>();
        int parts = Int(vtx, 28), partTable = Int(vtx, 32);
        for (var part = 0; part < parts; part++)
        {
            var partOffset = partTable + part * 8;
            for (var choice = 0; choice < Int(vtx, partOffset); choice++)
            {
                var modelOffset = partOffset + Int(vtx, partOffset + 4) + choice * 8;
                for (var lod = 0; lod < Int(vtx, modelOffset); lod++)
                {
                    var lodOffset = modelOffset + Int(vtx, modelOffset + 4) + lod * 12;
                    for (var mesh = 0; mesh < Int(vtx, lodOffset); mesh++) result.Add(new(part, choice, lod, mesh, lodOffset + Int(vtx, lodOffset + 4) + mesh * 9));
                }
            }
        }
        return result;
    }

    /// <summary>Repeats the game's own check on one strip group.</summary>
    private static bool Loads(byte[] vtx, int group)
    {
        int strips = Int(vtx, group + 16), table = group + Int(vtx, group + 20);
        for (var strip = 0; strip < strips; strip++)
        {
            var at = table + FlagsOffset + strip * CheckedStep;
            if (at < 0 || at >= vtx.Length) throw new CompiledVertexError($"VTX strip flags at {at} exceed {vtx.Length} bytes");
            if (vtx[at] > 1) return false;
        }
        return true;
    }

    private static bool Applies(byte[] mdl) => mdl.Length >= 8 && Int(mdl, 4) == 49;

    /// <summary>Divides a group's strips into runs that pass the check.</summary>
    private static List<(int First, int Count)> Runs(byte[] vtx, int group)
    {
        int strips = Int(vtx, group + 16), table = group + Int(vtx, group + 20);
        var runs = new List<(int, int)>();
        for (var first = 0; first < strips;)
        {
            var count = Math.Min(MaximumStrips, strips - first);
            if (count > 2 && Int(vtx, table + (first + 2) * StripSize) >= ThirdStripIndices) count = 2;
            runs.Add((first, count));
            first += count;
        }
        return runs;
    }

    /// <summary>Appends a copy of some of a group's strips, with their own vertices, indices and bone batches.</summary>
    /// <remarks>Bone batches only list what changed since the previous strip, so the first strip of a copy gets every bone
    /// loaded up to that point.</remarks>
    /// <param name="header">Where the copy's header goes. Its space is already part of <paramref name="output"/>.</param>
    private static void Copy(byte[] vtx, int group, (int First, int Count) run, List<byte> output, int header)
    {
        int vertices = group + Int(vtx, group + 4), indices = group + Int(vtx, group + 12), table = group + Int(vtx, group + 20);
        int lowVertex = int.MaxValue, highVertex = 0, lowIndex = int.MaxValue, highIndex = 0;
        for (var strip = run.First; strip < run.First + run.Count; strip++)
        {
            var at = table + strip * StripSize;
            int count = Int(vtx, at), first = Int(vtx, at + 4), stripVertices = Int(vtx, at + 8), firstVertex = Int(vtx, at + 12);
            (lowIndex, highIndex) = (Math.Min(lowIndex, first), Math.Max(highIndex, first + count));
            (lowVertex, highVertex) = (Math.Min(lowVertex, firstVertex), Math.Max(highVertex, firstVertex + stripVertices));
            for (var index = first; index < first + count; index++)
            {
                int vertex = BinaryPrimitives.ReadUInt16LittleEndian(vtx.AsSpan(indices + index * 2));
                (lowVertex, highVertex) = (Math.Min(lowVertex, vertex), Math.Max(highVertex, vertex + 1));
            }
        }
        var record = new byte[GroupSize];
        record[24] = vtx[group + 24];
        Put(record, 0, highVertex - lowVertex);
        Put(record, 4, output.Count - header);
        output.AddRange(vtx.AsSpan(vertices + lowVertex * VertexSize, (highVertex - lowVertex) * VertexSize));
        Put(record, 8, highIndex - lowIndex);
        Put(record, 12, output.Count - header);
        var rebased = vtx.AsSpan(indices + lowIndex * 2, (highIndex - lowIndex) * 2).ToArray();
        for (var strip = run.First; strip < run.First + run.Count; strip++)
        {
            var at = table + strip * StripSize;
            for (var index = Int(vtx, at + 4) - lowIndex; index < Int(vtx, at + 4) - lowIndex + Int(vtx, at); index++)
            {
                var place = rebased.AsSpan(index * 2);
                BinaryPrimitives.WriteUInt16LittleEndian(place, (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(place) - lowVertex));
            }
        }
        output.AddRange(rebased);
        Put(record, 16, run.Count);
        var strips = output.Count;
        Put(record, 20, strips - header);
        output.AddRange(new byte[run.Count * StripSize]);
        var loaded = new SortedDictionary<int, int>();
        for (var strip = 0; strip < run.First + run.Count; strip++)
        {
            var at = table + strip * StripSize;
            var changes = Enumerable.Range(0, Int(vtx, at + 19)).Select(change => at + Int(vtx, at + 23) + change * 8).Select(place => (Slot: Int(vtx, place), Bone: Int(vtx, place + 4))).ToList();
            foreach (var (slot, bone) in changes) loaded[slot] = bone;
            if (strip < run.First) continue;
            if (strip == run.First) changes = loaded.Select(pair => (pair.Key, pair.Value)).ToList();
            var target = strips + (strip - run.First) * StripSize;
            var copy = vtx.AsSpan(at, StripSize).ToArray();
            Put(copy, 4, Int(vtx, at + 4) - lowIndex);
            Put(copy, 12, Int(vtx, at + 12) - lowVertex);
            Put(copy, 19, changes.Count);
            Put(copy, 23, output.Count - target);
            Put(copy, 27, 0);
            Put(copy, 31, 0);
            Overwrite(output, target, copy);
            foreach (var (slot, bone) in changes)
            {
                output.AddRange(BitConverter.GetBytes(slot));
                output.AddRange(BitConverter.GetBytes(bone));
            }
        }
        Overwrite(output, header, record);
    }

    private static void Overwrite(List<byte> output, int offset, byte[] values)
    {
        for (var index = 0; index < values.Length; index++) output[offset + index] = values[index];
    }

    /// <summary>Returns the .vtx bytes with every group the game would drop cut into shorter ones.</summary>
    private static (byte[] Vtx, JsonArray Split) Rewrite(byte[] vtx)
    {
        var output = new List<byte>(vtx);
        var split = new JsonArray();
        foreach (var mesh in Meshes(vtx))
        {
            int count = Int(vtx, mesh.Offset), table = mesh.Offset + Int(vtx, mesh.Offset + 4);
            var groups = Enumerable.Range(0, count).Select(index => table + index * GroupSize).ToList();
            if (groups.All(group => Loads(vtx, group))) continue;
            var pieces = groups.SelectMany(group => Loads(vtx, group) ? [(group, (0, Int(vtx, group + 16)))] : Runs(vtx, group).Select(run => (Group: group, Run: run))).ToList();
            var header = output.Count;
            output.AddRange(new byte[pieces.Count * GroupSize]);
            for (var piece = 0; piece < pieces.Count; piece++) Copy(vtx, pieces[piece].Item1, pieces[piece].Item2, output, header + piece * GroupSize);
            Overwrite(output, mesh.Offset, [.. BitConverter.GetBytes(pieces.Count), .. BitConverter.GetBytes(header - mesh.Offset)]);
            split.Add(new JsonObject
            {
                ["part"] = mesh.Part, ["choice"] = mesh.Choice, ["lod"] = mesh.Lod, ["mesh"] = mesh.Mesh,
                ["strips"] = groups.Sum(group => Int(vtx, group + 16)), ["groups_before"] = count, ["groups_after"] = pieces.Count
            });
        }
        return (output.ToArray(), split);
    }

    /// <summary>Cuts every strip group the game would drop, then proves that no triangle changed.</summary>
    /// <param name="mdl">The compiled model. Only its .dx90.vtx changes.</param>
    /// <param name="backupDir">Where the original files are kept when something changes.</param>
    public static JsonObject SplitLongGroups(string mdl, string? backupDir = null, PortContext? context = null)
    {
        var result = new JsonObject { ["ok"] = true, ["errors"] = new JsonArray(), ["split"] = new JsonArray() };
        var original = CompiledLodVertices.ReadCompiledVertices(mdl);
        if (!Applies(original.MdlBytes)) return result;
        var (vtx, split) = Rewrite(original.VtxBytes);
        result["split"] = split;
        if (split.Count == 0) return result;
        var backups = CompiledLodVertices.WriteCompiledVertices(original, original with { VtxBytes = vtx }, backupDir);
        result["backups"] = CompiledText.Strings(backups);
        var rewritten = CompiledLodVertices.ReadCompiledVertices(mdl);
        for (var index = 0; index < original.Meshes.Count; index++)
            foreach (var (lod, triangles) in original.Meshes[index].LodTriangles)
                if (!rewritten.Meshes[index].LodTriangles[lod].AsSpan().SequenceEqual(triangles)) throw new CompiledVertexError($"Cutting strip groups changed the triangles of mesh {original.Meshes[index].Key} at LOD {lod}");
        foreach (var row in split)
            context?.Log($"{Path.GetFileName(mdl)}: bodypart {row.Get("part").Int()} choice {row.Get("choice").Int()} LOD {row.Get("lod").Int()} needs {row.Get("strips").Int()} bone batches, so it was cut into {row.Get("groups_after").Int()} strip groups for Garry's Mod to draw it");
        return result;
    }

    /// <summary>Fails every mesh that Garry's Mod would load without strips and never draw.</summary>
    public static JsonObject AuditStripGroups(string mdl)
    {
        JsonArray errors = [];
        var result = new JsonObject { ["ok"] = false, ["errors"] = errors };
        try
        {
            var compiled = CompiledLodVertices.ReadCompiledVertices(mdl);
            var most = 0;
            if (Applies(compiled.MdlBytes))
                foreach (var mesh in Meshes(compiled.VtxBytes))
                    for (var group = 0; group < Int(compiled.VtxBytes, mesh.Offset); group++)
                    {
                        var offset = mesh.Offset + Int(compiled.VtxBytes, mesh.Offset + 4) + group * GroupSize;
                        var strips = Int(compiled.VtxBytes, offset + 16);
                        most = Math.Max(most, strips);
                        if (!Loads(compiled.VtxBytes, offset)) errors.Add($"{mesh.Label} would not draw in Garry's Mod: strip group {group} has {strips} strips, and the game misreads their flags and drops the group");
                    }
            result["most_strips"] = most;
        }
        catch (Exception exception) when (CompiledText.IsAuditFault(exception))
        {
            errors.Add($"Compiled strip group audit failed: {CompiledText.Describe(exception)}");
        }
        result["ok"] = errors.Count == 0;
        return result;
    }
}
