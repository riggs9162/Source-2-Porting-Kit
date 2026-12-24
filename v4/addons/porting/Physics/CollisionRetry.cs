using System.Globalization;
using System.Text.RegularExpressions;

namespace PortingKit.Addons.Porting;

/// <summary>Rebuilds a prop's collision in a simpler shape when studiomdl cannot compile the exact one.</summary>
/// <remarks>
/// studiomdl's convex hull builder is not robust. Facets a few thousandths of an inch from coplanar can make it loop
/// forever, and a tiny hull with hundreds of facets can make it crash. Hulling the same points again on a grid usually
/// removes both without moving a surface by more than half a grid step. Whether one grid works still depends on the order
/// of the facets, so a coarser grid follows, and then a box around each piece, which always compiles. None of this is used
/// until the exact collision has failed.
/// </remarks>
public static partial class CollisionRetry
{
    /// <summary>The grids to try in order, in inches. Zero stands for a box around each piece.</summary>
    public static readonly double[] Grids = [0.0625, 0.125, 0.0];

    /// <summary>What a grid does to the collision, for the log.</summary>
    public static string Describe(double grid) => grid > 0 ? $"rounded to a {Fmt.G(grid)} inch grid" : "replaced with a box around each piece";

    [GeneratedRegex(@"^(\s*\$collisionmodel\s+"")([^""]+)("")", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex CollisionModelLine();

    /// <summary>Writes a second QC beside <paramref name="qc"/> that uses the simplified collision.</summary>
    /// <param name="grid">One of <see cref="Grids"/>.</param>
    /// <returns>The new QC, or null when the model has no collision or it follows more than one bone.</returns>
    public static string? Write(string qc, double grid)
    {
        var text = File.ReadAllText(qc);
        var match = CollisionModelLine().Match(text);
        if (!match.Success) return null;
        var directory = Path.GetDirectoryName(Path.GetFullPath(qc))!;
        var source = Path.Combine(directory, match.Groups[2].Value);
        if (!File.Exists(source) || Read(source) is not var (header, bone, mesh)) return null;
        var pieces = Simplify(mesh, grid);
        if (pieces.Count == 0) return null;
        var simplified = Path.GetFileNameWithoutExtension(source) + "_simplified.smd";
        WritePieces(Path.Combine(directory, simplified), header, bone, pieces);
        var target = Path.Combine(directory, Path.GetFileNameWithoutExtension(qc) + "_simplified.qc");
        Fmt.WriteText(target, CollisionModelLine().Replace(text, $"$1{simplified}$3", 1));
        return target;
    }

    /// <summary>Hulls each connected element again from its points rounded to the grid, or from the corners of its box.</summary>
    private static List<TriMesh> Simplify(TriMesh mesh, double grid)
    {
        StaticCollision.WeldVertices(ref mesh, 1e-4);
        var pieces = new List<TriMesh>();
        foreach (var element in MeshOps.SplitElements(mesh))
        {
            var points = grid > 0 ? element.Vertices.Select(vertex => new V3(Round(vertex.X, grid), Round(vertex.Y, grid), Round(vertex.Z, grid))) : Corners(MeshOps.Bounds(element));
            if (StaticCollision.HullOfPoints(points) is not { } hull) continue;
            var repaired = StaticCollision.ThickenThinPieces(hull);
            if (repaired is { Mesh: { } solid, Dropped: 0 }) pieces.Add(solid);
        }
        return pieces;
    }

    private static double Round(double value, double grid) => MeshOps.Rint(value / grid) * grid;

    private static IEnumerable<V3> Corners((V3 Low, V3 High) box) =>
        from x in new[] { box.Low.X, box.High.X } from y in new[] { box.Low.Y, box.High.Y } from z in new[] { box.Low.Z, box.High.Z } select new V3(x, y, z);

    /// <summary>Reads a collision SMD whose triangles all sit on one bone, or null for any other.</summary>
    private static (string Header, int Bone, TriMesh Mesh)? Read(string path)
    {
        var text = File.ReadAllText(path).Replace("\r\n", "\n");
        var start = text.IndexOf("triangles\n", StringComparison.Ordinal);
        if (start < 0) return null;
        var vertices = new List<V3>();
        int? bone = null;
        foreach (var line in text[start..].Split('\n'))
        {
            var fields = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 9 || !int.TryParse(fields[0], CultureInfo.InvariantCulture, out var index)) continue;
            if (bone is { } known && known != index) return null;
            bone = index;
            double Field(int at) => double.Parse(fields[at], CultureInfo.InvariantCulture);
            vertices.Add(new(Field(1), Field(2), Field(3)));
        }
        if (bone is not { } single || vertices.Count % 3 != 0) return null;
        return (text[..start], single, new([.. vertices], Enumerable.Range(0, vertices.Count).ToArray()));
    }

    private static void WritePieces(string path, string header, int bone, List<TriMesh> pieces)
    {
        var normals = NativePhysics.CollisionNormals(pieces.Count);
        using var output = Fmt.OpenText(path);
        output.Write(header + "triangles\n");
        for (var piece = 0; piece < pieces.Count; piece++)
            for (var corner = 0; corner < pieces[piece].Faces.Length; corner++)
            {
                if (corner % 3 == 0) output.Write("physics\n");
                output.Write(SmdSkeleton.VertexLine(pieces[piece].Vertices[pieces[piece].Faces[corner]], normals[piece], new(0, 0), [(bone, 1.0)]));
            }
        output.Write("end\n");
    }
}
