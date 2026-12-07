namespace PortingKit.Addons.Porting;

/// <summary>Vertex normals rebuilt with hard edges, for models whose source smooths every face into the next.</summary>
/// <remarks>Some Source 2 meshes are one smoothing group, so a flat face's normals and tangents slide toward its
/// neighbours and only a normal map baked against exactly those normals hides it. When that map does not line up, the
/// faces show streaks and gradients in either engine. Rebuilt here, a corner takes the average of the faces at its
/// position that meet its own face within the angle, weighted by each face's corner angle, so faces meeting at a
/// sharper angle stay apart and flat faces shade flat.</remarks>
public static class HardEdgeNormals
{
    private const double Weld = 1e-4;

    /// <summary>One normal per index of each primitive, in the primitive's own space.</summary>
    /// <param name="primitives">Primitives that are welded together by position, so edges between materials are judged too.</param>
    /// <param name="angleDegrees">Faces that meet at more than this angle get a hard edge between them.</param>
    public static List<V3[]> Compute(IReadOnlyList<SkinnedPrimitive> primitives, double angleDegrees)
    {
        if (angleDegrees is <= 0 or >= 180) throw new InvalidDataException($"Hard edges: {angleDegrees} must be between 0 and 180 degrees");
        var limit = Math.Cos(angleDegrees * Math.PI / 180.0);
        var faces = new List<(V3 Normal, V3 Weights)>();
        var corners = new Dictionary<(long, long, long), List<(int Face, int Corner)>>();
        var faceOf = new List<int[]>();
        foreach (var primitive in primitives)
        {
            var owned = new int[primitive.Indices.Length / 3];
            for (var index = 0; index < primitive.Indices.Length; index += 3)
            {
                var a = primitive.Vertices[primitive.Indices[index]];
                var b = primitive.Vertices[primitive.Indices[index + 1]];
                var c = primitive.Vertices[primitive.Indices[index + 2]];
                var cross = (b - a).Cross(c - a);
                var normal = cross.Length > 1e-20 ? cross / cross.Length : V3.Zero;
                var face = faces.Count;
                faces.Add((normal, new V3(Corner(a, b, c), Corner(b, c, a), Corner(c, a, b))));
                owned[index / 3] = face;
                for (var corner = 0; corner < 3; corner++)
                {
                    var key = Key(primitive.Vertices[primitive.Indices[index + corner]]);
                    if (!corners.TryGetValue(key, out var list)) corners[key] = list = [];
                    list.Add((face, corner));
                }
            }
            faceOf.Add(owned);
        }
        var result = new List<V3[]>(primitives.Count);
        for (var part = 0; part < primitives.Count; part++)
        {
            var primitive = primitives[part];
            var normals = new V3[primitive.Indices.Length];
            for (var index = 0; index < primitive.Indices.Length; index++)
            {
                var own = faces[faceOf[part][index / 3]].Normal;
                var sum = V3.Zero;
                foreach (var (face, corner) in corners[Key(primitive.Vertices[primitive.Indices[index]])])
                {
                    var other = faces[face];
                    if (other.Normal.Dot(own) >= limit) sum += other.Normal * other.Weights[corner];
                }
                normals[index] = sum.Length > 1e-20 ? sum / sum.Length : own;
            }
            result.Add(normals);
        }
        return result;
    }

    private static (long, long, long) Key(V3 position) =>
        ((long)Math.Round(position.X / Weld), (long)Math.Round(position.Y / Weld), (long)Math.Round(position.Z / Weld));

    private static double Corner(V3 at, V3 next, V3 previous)
    {
        var first = next - at;
        var second = previous - at;
        var lengths = first.Length * second.Length;
        return lengths > 1e-20 ? Math.Acos(Math.Clamp(first.Dot(second) / lengths, -1.0, 1.0)) : 0.0;
    }
}
