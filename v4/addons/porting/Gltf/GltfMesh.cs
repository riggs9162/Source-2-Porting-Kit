using System.Text.Json.Nodes;

namespace PortingKit.Addons.Porting;

/// <summary>A triangle list with no vertex welding or reordering.</summary>
public sealed class TriMesh(V3[] vertices, int[] faces)
{
    public V3[] Vertices { get; } = vertices;

    /// <summary>Three vertex indices per triangle.</summary>
    public int[] Faces { get; } = faces.Length % 3 == 0 ? faces : throw new InvalidDataException("Triangle indices must come in threes.");

    public int FaceCount => Faces.Length / 3;

    public static TriMesh Concatenate(IEnumerable<TriMesh> meshes)
    {
        var vertices = new List<V3>();
        var faces = new List<int>();
        foreach (var mesh in meshes)
        {
            var offset = vertices.Count;
            vertices.AddRange(mesh.Vertices);
            faces.AddRange(mesh.Faces.Select(index => index + offset));
        }
        return new(vertices.ToArray(), faces.ToArray());
    }

    /// <summary>Reads raw POSITION data without applying scene transforms, or returns null when there is none.</summary>
    /// <remarks>Source 2 Viewer physics exports keep vmdl-space inches in POSITION, the space the porter works in.</remarks>
    public static TriMesh? Load(string path)
    {
        var document = GltfDocument.Read(path);
        var parts = new List<TriMesh>();
        foreach (var mesh in document.Meshes)
            foreach (var primitive in mesh.Get("primitives").Arr())
            {
                var attributes = primitive.Get("attributes");
                if (!attributes.Has("POSITION") || !primitive.Has("indices")) continue;
                var positions = document.Accessor(attributes.Get("POSITION").Int());
                var vertices = new V3[positions.Count];
                for (var i = 0; i < vertices.Length; i++) vertices[i] = positions.Vector(i);
                parts.Add(new(vertices, document.Accessor(primitive.Get("indices").Int()).Integers()));
            }
        return parts.Count == 0 ? null : Concatenate(parts);
    }
}

/// <summary>One skinned glTF primitive kept exactly as exported.</summary>
public sealed class SkinnedPrimitive
{
    public required V3[] Vertices { get; init; }
    public V3[]? Normals { get; init; }
    public V2[]? Texcoords { get; init; }

    /// <summary>Joint indices, <see cref="Slots"/> per vertex, indexing the skin's joint list.</summary>
    public required int[] Joints { get; init; }

    /// <summary>Weights in step with <see cref="Joints"/>.</summary>
    public required double[] Weights { get; init; }

    public required int Slots { get; init; }
    public required int[] Indices { get; init; }
    public required string Material { get; init; }

    public int Joint(int vertex, int slot) => Joints[vertex * Slots + slot];
    public double Weight(int vertex, int slot) => Weights[vertex * Slots + slot];

    /// <summary>Reads per-mesh-node skinned primitives, stripping the vmdl path prefix every mesh name carries.</summary>
    public static (List<(string Name, List<SkinnedPrimitive> Primitives)> Sets, List<SkinnedPrimitive> All) Collect(GltfDocument document, PortContext? context = null)
    {
        var (sets, all) = CollectRaw(document);
        if (sets.Count == 0) throw new InvalidDataException("no skinned meshes found in the GLB");
        if (sets.Count > 1)
        {
            var prefix = sets[0].Name;
            foreach (var (name, _) in sets.Skip(1))
                while (!name.StartsWith(prefix, StringComparison.Ordinal)) prefix = prefix[..^1];
            if (prefix.Length > 3)
                sets = sets.ConvertAll(set => (set.Name.Length > prefix.Length ? set.Name[prefix.Length..] : set.Name, set.Primitives));
        }
        context?.Log($"{sets.Count} mesh set(s): {string.Join(", ", sets.Select(set => set.Name))}");
        return (sets, all);
    }

    /// <summary>Reads per-mesh-node skinned primitives under the mesh names exactly as exported.</summary>
    public static (List<(string Name, List<SkinnedPrimitive> Primitives)> Sets, List<SkinnedPrimitive> All) CollectRaw(GltfDocument document)
    {
        var sets = new List<(string Name, List<SkinnedPrimitive> Primitives)>();
        var all = new List<SkinnedPrimitive>();
        var nodes = document.Nodes;
        for (var index = 0; index < nodes.Count; index++)
        {
            var node = nodes[index];
            if (!node.Has("mesh") || !node.Has("skin")) continue;
            var mesh = document.Meshes[node.Get("mesh").Int()];
            var name = mesh.Get("name").Str();
            if (name.Length == 0) name = node.Get("name").Str();
            if (name.Length == 0) name = $"mesh{index}";
            var primitives = new List<SkinnedPrimitive>();
            foreach (var entry in mesh.Get("primitives").Arr())
            {
                var attributes = entry.Get("attributes");
                if (!attributes.Has("JOINTS_0")) continue;
                var primitive = Read(document, entry, attributes);
                primitives.Add(primitive);
                all.Add(primitive);
            }
            if (primitives.Count > 0) sets.Add((name, primitives));
        }
        return (sets, all);
    }

    /// <summary>Reads the mesh nodes that carry no skin, every vertex bound whole to <paramref name="joint"/>.</summary>
    /// <remarks>A Source 2 model can hold a render mesh with no bones beside its skinned ones, such as the broken state of a
    /// bodygroup. The engine draws it in model space, still when the skeleton moves, so it belongs on a stationary bone.
    /// Its node transform is applied, because unlike a skinned mesh it is placed by its node.</remarks>
    public static List<(string Name, List<SkinnedPrimitive> Primitives)> CollectRigid(GltfDocument document, int joint)
    {
        var sets = new List<(string Name, List<SkinnedPrimitive> Primitives)>();
        var nodes = document.Nodes;
        var parents = new Dictionary<int, int>();
        for (var index = 0; index < nodes.Count; index++)
            foreach (var child in nodes[index].Get("children").Arr())
                parents[child.Int()] = index;
        for (var index = 0; index < nodes.Count; index++)
        {
            var node = nodes[index];
            if (!node.Has("mesh") || node.Has("skin")) continue;
            var mesh = document.Meshes[node.Get("mesh").Int()];
            var name = mesh.Get("name").Str();
            if (name.Length == 0) name = node.Get("name").Str();
            if (name.Length == 0) name = $"mesh{index}";
            var world = NodeLocal(nodes[index]);
            for (var parent = index; parents.TryGetValue(parent, out var above); parent = above) world = NodeLocal(nodes[above]) * world;
            var primitives = new List<SkinnedPrimitive>();
            foreach (var entry in mesh.Get("primitives").Arr())
            {
                var attributes = entry.Get("attributes");
                if (attributes.Has("JOINTS_0") || !attributes.Has("POSITION") || !entry.Has("indices")) continue;
                primitives.Add(Read(document, entry, attributes, (joint, world)));
            }
            if (primitives.Count > 0) sets.Add((name, primitives));
        }
        return sets;
    }

    private static M4 NodeLocal(JsonNode? node)
    {
        if (node.Has("matrix")) throw new InvalidDataException($"An unskinned mesh node with a matrix transform is not supported: {node.Get("name").Str()}");
        var scale = node.Has("scale") ? node.Get("scale").Vec3().Single() : V3.One;
        if (Math.Abs(scale.X - 1) > 1e-6 || Math.Abs(scale.Y - 1) > 1e-6 || Math.Abs(scale.Z - 1) > 1e-6)
            throw new InvalidDataException($"An unskinned mesh node with scale is not supported: {node.Get("name").Str()}");
        var translation = node.Has("translation") ? node.Get("translation").Vec3().Single() : V3.Zero;
        var rotation = node.Has("rotation") ? node.Get("rotation").Quat().Single() : Q4.Identity;
        return M4.Trs(translation, rotation);
    }

    private static SkinnedPrimitive Read(GltfDocument document, JsonNode? primitive, JsonNode? attributes, (int Joint, M4 World)? rigid = null)
    {
        var positions = document.Accessor(attributes.Get("POSITION").Int());
        var vertices = new V3[positions.Count];
        for (var i = 0; i < vertices.Length; i++) vertices[i] = rigid is { } placed ? placed.World.Point(positions.Vector(i)) : positions.Vector(i);
        V3[]? normals = null;
        if (attributes.Has("NORMAL"))
        {
            var data = document.Accessor(attributes.Get("NORMAL").Int());
            normals = new V3[data.Count];
            for (var i = 0; i < normals.Length; i++) normals[i] = rigid is { } placed ? placed.World.Direction(data.Vector(i)) : data.Vector(i);
        }
        V2[]? texcoords = null;
        if (attributes.Has("TEXCOORD_0"))
        {
            var data = document.Accessor(attributes.Get("TEXCOORD_0").Int());
            texcoords = new V2[data.Count];
            for (var i = 0; i < texcoords.Length; i++) texcoords[i] = data.Texcoord(i);
        }
        int[] jointIndices;
        double[] values;
        var slots = 1;
        if (rigid is { } bound)
        {
            jointIndices = Enumerable.Repeat(bound.Joint, vertices.Length).ToArray();
            values = Enumerable.Repeat(1.0, vertices.Length).ToArray();
        }
        else
        {
            var joints = document.Accessor(attributes.Get("JOINTS_0").Int());
            var weights = document.Accessor(attributes.Get("WEIGHTS_0").Int());
            values = (double[])weights.Values.Clone();
            if (values.Length > 0 && values.Max() > 2.0)
                for (var i = 0; i < values.Length; i++) values[i] /= 255.0;
            jointIndices = joints.Integers();
            slots = joints.Width;
        }
        var material = "default";
        if (primitive.Has("material"))
        {
            var named = document.Materials[primitive.Get("material").Int()].Get("name");
            if (named is not null) material = named.Str();
        }
        return new()
        {
            Vertices = vertices, Normals = normals, Texcoords = texcoords,
            Joints = jointIndices, Weights = values, Slots = slots,
            Indices = document.Accessor(primitive.Get("indices").Int()).Integers(), Material = material
        };
    }
}
