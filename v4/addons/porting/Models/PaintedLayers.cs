namespace PortingKit.Addons.Porting;

/// <summary>The second layer of one painted Source 2 blend material, as a mesh split needs it.</summary>
/// <param name="Material">The compiler material name the blend's faces carry.</param>
/// <param name="Mask">The blend mask; a constant mask is a small uniform image.</param>
/// <param name="MaskScale">How many times the mask repeats across one unit of the mesh's UVs.</param>
public sealed record PaintedLayer(string Material, FloatImage Mask, (double U, double V) MaskScale)
{
    /// <summary>The name of the material the painted faces move to.</summary>
    public string LayerMaterial => Material + PaintedLayers.Suffix;
}

/// <summary>Moves the faces of a painted blend mesh that Source 2 draws as the second layer onto a material of their own.</summary>
/// <remarks>
/// <para>Source 2 blends per pixel: <c>smoothstep(max(0, mask - soft), min(1, mask + soft), paint)</c> with
/// <c>soft = max(0.5 * softness, 0.1)</c>, the paint and softness interpolated from the vertices and the mask sampled at layer B's UVs.
/// Source 1's VertexLitGeneric has no second layer, so each face takes the layer that covers its centre: layer B when that blend
/// is over one half. The paint edge therefore follows whole triangles instead of the mask's pixels.</para>
/// <para>Faces move only when they really are painted, so an unpainted mesh keeps exactly the materials it had.</para>
/// </remarks>
public static class PaintedLayers
{
    /// <summary>Appended to a blend's material name for its second layer, the same name the Material port gives that layer.</summary>
    public const string Suffix = "_layer_b";

    /// <summary>The smallest softness Source 2 uses.</summary>
    private const double MinimumSoftness = 0.1;

    /// <summary>Moves every face whose centre shows layer B onto that layer's material.</summary>
    /// <returns>How many faces moved for each layer material, leaving out layers nothing moved to.</returns>
    public static Dictionary<string, int> Split(ModelMesh mesh, IReadOnlyDictionary<string, PaintedLayer> layers)
    {
        var moved = new Dictionary<string, int>(StringComparer.Ordinal);
        if (mesh.Paint is not { } paint || mesh.MaterialNames is not { } names || mesh.FaceMaterials is not { } materials || layers.Count == 0) return moved;
        var softness = mesh.PaintSoftness;
        var byIndex = names.Select(name => layers.GetValueOrDefault(name.ToLowerInvariant())).ToArray();
        var targets = new int[names.Count];
        Array.Fill(targets, -1);
        for (var face = 0; face < materials.Length; face++)
        {
            if (byIndex[materials[face]] is not { } layer) continue;
            var (a, b, c) = (mesh.Faces[face * 3], mesh.Faces[face * 3 + 1], mesh.Faces[face * 3 + 2]);
            var weight = (paint[a] + paint[b] + paint[c]) / 3.0;
            if (weight <= 0.0) continue;
            var soft = Math.Max(0.5 * (softness is null ? 0.0 : (softness[a] + softness[b] + softness[c]) / 3.0), MinimumSoftness);
            var uv = mesh.Uvs is { } uvs ? new V2((uvs[a].X + uvs[b].X + uvs[c].X) / 3f, (uvs[a].Y + uvs[b].Y + uvs[c].Y) / 3f) : default;
            var mask = Sample(layer.Mask, uv.X * layer.MaskScale.U, (1.0 - uv.Y) * layer.MaskScale.V);
            if (Blend(mask, soft, weight) <= 0.5) continue;
            var original = materials[face];
            if (targets[original] < 0)
            {
                targets[original] = names.Count;
                names.Add(layer.LayerMaterial);
            }
            materials[face] = targets[original];
            moved[layer.LayerMaterial] = moved.GetValueOrDefault(layer.LayerMaterial) + 1;
        }
        return moved;
    }

    /// <summary>How much of layer B Source 2 shows for a mask value, softness and paint weight.</summary>
    public static double Blend(double mask, double softness, double paint)
    {
        var low = Math.Max(0.0, mask - softness);
        var high = Math.Min(1.0, mask + softness);
        if (high <= low) return paint >= high ? 1.0 : 0.0;
        var t = Math.Clamp((paint - low) / (high - low), 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }

    /// <summary>Samples a scalar image bilinearly with wrapping, at texture coordinates whose V runs down the image.</summary>
    private static double Sample(FloatImage image, double u, double v)
    {
        var x = (u - Math.Floor(u)) * image.Width - 0.5;
        var y = (v - Math.Floor(v)) * image.Height - 0.5;
        var (x0, y0) = ((int)Math.Floor(x), (int)Math.Floor(y));
        var (fx, fy) = (x - x0, y - y0);
        double At(int px, int py) => image[((py % image.Height) + image.Height) % image.Height, ((px % image.Width) + image.Width) % image.Width, 0];
        var top = At(x0, y0) * (1 - fx) + At(x0 + 1, y0) * fx;
        var bottom = At(x0, y0 + 1) * (1 - fx) + At(x0 + 1, y0 + 1) * fx;
        return top * (1 - fy) + bottom * fy;
    }
}
