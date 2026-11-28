namespace PortingKit.Addons.Porting;

/// <summary>A rotation stored as three basis columns, the way Source's <c>matrix3x4_t</c> holds forward, left and up.</summary>
public readonly record struct Basis(V3 Forward, V3 Left, V3 Up)
{
    public static readonly Basis Identity = new(new(1, 0, 0), new(0, 1, 0), new(0, 0, 1));

    /// <summary>A quarter turn back about Z. Studiomdl turns every model +90 degrees of yaw as it compiles (measured on
    /// a ported world mesh's VVD against its Source 2 bounds), so a ported model is placed with -90 to undo it.</summary>
    public static readonly Basis CompiledModelYaw = FromAngles(new V3(0, -90, 0));

    public V3 Apply(V3 vector) => Forward * vector.X + Left * vector.Y + Up * vector.Z;

    /// <summary>The rotation that applies <paramref name="inner"/> first, then this one.</summary>
    public Basis Then(Basis inner) => new(Apply(inner.Forward), Apply(inner.Left), Apply(inner.Up));

    /// <summary>Source's <c>AngleMatrix</c>: pitch, yaw and roll in degrees, pitch positive looking down.</summary>
    public static Basis FromAngles(V3 angles)
    {
        var (sp, cp) = Math.SinCos(Fmt.Radians(angles.X));
        var (sy, cy) = Math.SinCos(Fmt.Radians(angles.Y));
        var (sr, cr) = Math.SinCos(Fmt.Radians(angles.Z));
        return new(new(cp * cy, cp * sy, -sp),
            new(sr * sp * cy - cr * sy, sr * sp * sy + cr * cy, sr * cp),
            new(cr * sp * cy + sr * sy, cr * sp * sy - sr * cy, cr * cp));
    }

    /// <summary>Source's <c>MatrixAngles</c>, the inverse of <see cref="FromAngles"/>.</summary>
    public V3 ToAngles()
    {
        var distance = Math.Sqrt(Forward.X * Forward.X + Forward.Y * Forward.Y);
        if (distance > 0.001)
            return new(Fmt.Degrees(Math.Atan2(-Forward.Z, distance)), Fmt.Degrees(Math.Atan2(Forward.Y, Forward.X)), Fmt.Degrees(Math.Atan2(Left.Z, Up.Z)));
        return new(Fmt.Degrees(Math.Atan2(-Forward.Z, distance)), Fmt.Degrees(Math.Atan2(-Left.X, Left.Y)), 0);
    }

    /// <summary>The length of each basis column, which is the scale a transform carries on that axis.</summary>
    public V3 Scale => new(Forward.Length, Left.Length, Up.Length);

    public Basis Normalized() => new(Forward.Normalized(), Left.Normalized(), Up.Normalized());
}

/// <summary>An axis-aligned box that grows to hold every point added to it.</summary>
public sealed class Bounds
{
    public V3 Min { get; private set; } = new(double.MaxValue, double.MaxValue, double.MaxValue);
    public V3 Max { get; private set; } = new(double.MinValue, double.MinValue, double.MinValue);
    public bool Empty => Min.X > Max.X;

    /// <summary>How many points were added.</summary>
    public int Points { get; private set; }
    public V3 Center => (Min + Max) * 0.5;

    public void Add(V3 point)
    {
        if (!point.IsFinite) return;
        Points++;
        Min = new(Math.Min(Min.X, point.X), Math.Min(Min.Y, point.Y), Math.Min(Min.Z, point.Z));
        Max = new(Math.Max(Max.X, point.X), Math.Max(Max.Y, point.Y), Math.Max(Max.Z, point.Z));
    }

    public void Add(Bounds other)
    {
        if (other.Empty) return;
        Add(other.Min);
        Add(other.Max);
    }
}

/// <summary>Reads vertex positions from a compiled <c>.vvd</c>, in the model's own space.</summary>
public static class VvdBounds
{
    private const int VertexBytes = 48;
    private const int PositionOffset = 16;

    /// <summary>The bounds of every stored vertex, or an empty box when the file is unreadable.</summary>
    /// <remarks>The vertex block runs up to the tangent block, so models with LOD fixups are covered in full.</remarks>
    public static Bounds Read(string path)
    {
        var bounds = new Bounds();
        if (!File.Exists(path)) return bounds;
        var data = File.ReadAllBytes(path);
        if (data.Length < 64 || BitConverter.ToInt32(data, 0) != 0x56534449) return bounds;
        var start = BitConverter.ToInt32(data, 56);
        var tangents = BitConverter.ToInt32(data, 60);
        var count = tangents > start ? (tangents - start) / VertexBytes : BitConverter.ToInt32(data, 16);
        for (var vertex = 0; vertex < count; vertex++)
        {
            var at = start + vertex * VertexBytes + PositionOffset;
            if (at + 12 > data.Length) break;
            bounds.Add(new V3(BitConverter.ToSingle(data, at), BitConverter.ToSingle(data, at + 4), BitConverter.ToSingle(data, at + 8)));
        }
        return bounds;
    }

    /// <summary>A model-space box carried through a rotation and translation, as the box of its eight corners.</summary>
    public static Bounds Transform(Bounds local, Basis rotation, V3 origin)
    {
        var result = new Bounds();
        if (local.Empty) return result;
        for (var corner = 0; corner < 8; corner++)
        {
            var point = new V3((corner & 1) == 0 ? local.Min.X : local.Max.X, (corner & 2) == 0 ? local.Min.Y : local.Max.Y, (corner & 4) == 0 ? local.Min.Z : local.Max.Z);
            result.Add(origin + rotation.Apply(point));
        }
        return result;
    }
}
