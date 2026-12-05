using System.Globalization;

namespace PortingKit.Addons.Porting;

/// <summary>Flattens Half-Life: Alyx's layered parallax materials into the single surface they show when seen straight on.</summary>
/// <remarks>
/// <para>vr_simple_2layer_parallax and vr_simple_3layer_parallax draw a front layer with holes, through which deeper layers show,
/// shifted by the view angle so they look recessed. The pixel shaders, decompiled from the Vulkan shader pack, combine the layers
/// like this, each sampled through its own texture coordinate scale and offset:</para>
/// <list type="bullet">
/// <item>Two layers: every map is lerp(A, B, 1 − Mask.r), the mask read at A's coordinates. Metalness follows the same weight.</item>
/// <item>Three layers: colour and metalness are lerp(lerp(C, B, B.alpha), A, MaskA.r). Normal, roughness and AO come from A alone.
/// Emission is lerp(EmissiveC × level2, EmissiveB × level1, B.alpha) × (1 − MaskA.r), added on top of the lit result.</item>
/// </list>
/// <para>Source 1 has no per-layer parallax, so the flattened material shows the layers without their depth, which is exact for a
/// face seen head on. DynamicParams that animate an offset or an emissive level are replaced by their average over time.</para>
/// </remarks>
public static class ParallaxLayers
{
    private const string TwoLayer = "vr_simple_2layer_parallax.vfx";
    private const string ThreeLayer = "vr_simple_3layer_parallax.vfx";

    private readonly record struct Placement(double ScaleU, double ScaleV, double OffsetU, double OffsetV)
    {
        public bool Identity => ScaleU == 1.0 && ScaleV == 1.0 && OffsetU == 0.0 && OffsetV == 0.0;
    }

    /// <summary>Whether these parsed layers are a parallax material this class can flatten.</summary>
    public static bool Supports(IReadOnlyList<VmatEntry> layers) =>
        layers.Count >= 2 && layers[0].Shader is TwoLayer or ThreeLayer && layers.All(layer => layer.Buildable)
        && (layers[0].Shader == ThreeLayer ? layers.Count == 3 : layers.Count == 2);

    /// <summary>Writes the flattened maps into <paramref name="workFolder"/> and returns layer A's entry rewired to them.</summary>
    /// <param name="maxEdge">The longest side to work at, or zero for the first layer's own size.</param>
    public static VmatEntry Flatten(string vmat, List<VmatEntry> layers, string? textureRoot, string workFolder, int maxEdge, PortContext context)
    {
        var three = layers[0].Shader == ThreeLayer;
        var root = KeyValues.Parse(File.ReadAllText(vmat));
        var block = root.Pairs.Count == 1 && root.Pairs[0].Value is KeyValueBlock only ? only : throw new InvalidDataException($"{Path.GetFileName(vmat)} has no material block.");
        var fields = block.Scalars();
        var dynamic = block.Block("DynamicParams")?.Scalars() ?? new OrderedDictionary<string, string>();
        var notes = new List<string>();
        var placements = three
            ? Enumerable.Range(0, 3).Select(index => Place(fields, dynamic, $"g_vTexCoordScale{index}", $"g_vTexCoordOffset{index}", notes)).ToArray()
            : [Place(fields, dynamic, "g_vFrontTexCoordScale", "g_vFrontTexCoordOffset", notes), Place(fields, dynamic, "g_vBackTexCoordScale", "g_vBackTexCoordOffset", notes)];

        var colourA = Textures.LoadRgba(layers[0].Resolved.GetValueOrDefault("color"), maxEdge)
            ?? Textures.UniformRgba(layers[0].Constants.GetValueOrDefault("color") ?? [1.0, 1.0, 1.0, 1.0]);
        int height = colourA.Height, width = colourA.Width;
        context.Log($"Flattening {layers.Count} parallax layers at {width}x{height}");

        var weights = three ? ThreeLayerWeights(vmat, fields, layers, textureRoot, placements, height, width, maxEdge, notes)
            : TwoLayerWeights(vmat, fields, textureRoot, placements[0], height, width, maxEdge, notes);

        Directory.CreateDirectory(workFolder);
        var name = layers[0].Name;
        var entry = layers[0];
        entry.Warnings.RemoveAll(warning => warning.StartsWith("adapted: exported authored layer", StringComparison.Ordinal));

        var colour = Blend(layers.Select(layer => Colour(layer, maxEdge)).ToArray(), placements, weights, height, width, 3, linearise: true);
        Textures.LinearToSrgb(colour.Data);
        entry.Resolved["color"] = Textures.SavePng(Textures.ToBytes(colour), Path.Combine(workFolder, name + "_flat_color.png"));
        entry.Constants.Remove("color");

        var metals = layers.Select(layer => Scalar(layer, "metallic", layer.MetallicConstant ?? 0.0, maxEdge)).ToArray();
        if (metals.All(metal => metal.Image is null) && metals.Select(metal => metal.Constant).Distinct().Count() == 1)
            entry.MetallicConstant = metals[0].Constant;
        else
        {
            var metal = Blend(metals.Select(item => item.Image ?? Textures.UniformScalar(item.Constant)).ToArray(), placements, weights, height, width, 1, linearise: false);
            entry.Resolved["metallic"] = Textures.SaveScalarPng(metal, Path.Combine(workFolder, name + "_flat_metallic.png"));
            entry.MetallicConstant = null;
        }

        if (!three)
        {
            var normal = Blend(layers.Select(layer => Textures.LoadRgba(layer.Resolved.GetValueOrDefault("normal"), maxEdge) ?? Textures.FlatNormal()).ToArray(), placements, weights, height, width, 3, linearise: false);
            Renormalise(normal);
            entry.Resolved["normal"] = Textures.SavePng(Textures.ToBytes(normal), Path.Combine(workFolder, name + "_flat_normal.png"));
            foreach (var (role, fallback) in new[] { ("roughness", 0.5), ("ao", 1.0) })
            {
                var maps = layers.Select(layer => Scalar(layer, role, role == "roughness" ? layer.RoughnessConstant ?? fallback : layer.Constants.GetValueOrDefault("ao")?[0] ?? fallback, maxEdge)).ToArray();
                if (maps.All(map => map.Image is null)) continue;
                var blended = Blend(maps.Select(item => item.Image ?? Textures.UniformScalar(item.Constant)).ToArray(), placements, weights, height, width, 1, linearise: false);
                entry.Resolved[role] = Textures.SaveScalarPng(blended, Path.Combine(workFolder, $"{name}_flat_{role}.png"));
                if (role == "roughness") entry.RoughnessConstant = null;
                else entry.Constants.Remove("ao");
            }
        }
        else
        {
            entry.Resolved.Remove("selfillum");
            entry.Constants.Remove("selfillum");
            var levels = new double[3];
            for (var index = 1; index < 3; index++)
                levels[index] = Level(fields, dynamic, $"g_flMaterial{index}EmissiveLevel", notes);
            var brightest = Math.Max(levels[1], levels[2]);
            var glows = new FloatImage[3];
            glows[0] = Textures.UniformRgba([0.0, 0.0, 0.0, 1.0]).Rgb();
            var lit = false;
            for (var index = 1; index < 3; index++)
            {
                var layer = layers[index];
                var image = Textures.LoadRgba(layer.Resolved.GetValueOrDefault("selfillum"), maxEdge)?.Rgb()
                    ?? (layer.Constants.GetValueOrDefault("selfillum") is { } constant ? Textures.UniformRgba(constant).Rgb() : null);
                if (image is null || levels[index] <= 0.0 || brightest <= 0.0)
                {
                    glows[index] = Textures.UniformRgba([0.0, 0.0, 0.0, 1.0]).Rgb();
                    continue;
                }
                Textures.SrgbToLinear(image.Data);
                var scale = (float)(levels[index] / brightest);
                for (var i = 0; i < image.Data.Length; i++) image.Data[i] *= scale;
                glows[index] = image;
                lit = true;
            }
            if (lit)
            {
                var glow = Blend(glows, placements, weights, height, width, 3, linearise: false);
                if (glow.Data.Any(value => value > 1.0f / 255.0f))
                {
                    Textures.LinearToSrgb(glow.Data);
                    entry.Resolved["selfillum"] = Textures.SavePng(Textures.ToBytes(glow), Path.Combine(workFolder, name + "_flat_selfillum.png"));
                    entry.Selfillum = true;
                    entry.SelfillumBrightness = brightest;
                    notes.Add($"Emission from the deeper layers kept at the averaged level {Fmt.G(Math.Round(brightest, 3))}");
                }
            }
            if (!entry.Resolved.ContainsKey("selfillum")) entry.Selfillum = false;
        }

        entry.Warnings.Add($"adapted: {layers.Count} parallax layers flattened into one surface as seen head on; the depth between them is not reproduced");
        foreach (var note in notes) entry.Warnings.Add("adapted: " + note);
        return entry;
    }

    /// <summary>Per-pixel weights of each layer in two-layer blending: A where the mask is white, B through the holes.</summary>
    private static FloatImage[] TwoLayerWeights(string vmat, IReadOnlyDictionary<string, string> fields, string? textureRoot, Placement front, int height, int width, int maxEdge, List<string> notes)
    {
        var mask = Mask(vmat, fields, "TextureMask", textureRoot, front, height, width, maxEdge, notes);
        var back = new FloatImage(height, width, 1);
        for (var i = 0; i < back.Data.Length; i++) back.Data[i] = 1f - mask.Data[i];
        return [mask, back];
    }

    /// <summary>Per-pixel weights of each layer in three-layer blending: A by its mask, then B by its alpha over C.</summary>
    private static FloatImage[] ThreeLayerWeights(string vmat, IReadOnlyDictionary<string, string> fields, List<VmatEntry> layers, string? textureRoot, Placement[] placements,
        int height, int width, int maxEdge, List<string> notes)
    {
        var front = Mask(vmat, fields, "TextureMaskA", textureRoot, placements[0], height, width, maxEdge, notes);
        FloatImage middle;
        if (fields.ContainsKey("TextureMaskB")) middle = Mask(vmat, fields, "TextureMaskB", textureRoot, placements[1], height, width, maxEdge, notes);
        else
        {
            var colour = Textures.LoadRgba(layers[1].Resolved.GetValueOrDefault("color"), maxEdge);
            middle = colour is null ? FloatImage.Filled(height, width, 1f) : Sample(colour.Channel(3), placements[1], height, width);
        }
        var a = new FloatImage(height, width, 1);
        var b = new FloatImage(height, width, 1);
        var c = new FloatImage(height, width, 1);
        for (var i = 0; i < a.Data.Length; i++)
        {
            var open = 1f - front.Data[i];
            a.Data[i] = front.Data[i];
            b.Data[i] = open * middle.Data[i];
            c.Data[i] = open * (1f - middle.Data[i]);
        }
        return [a, b, c];
    }

    /// <summary>A mask's red channel sampled at a layer's coordinates, or an authored literal, or opaque when it is missing.</summary>
    private static FloatImage Mask(string vmat, IReadOnlyDictionary<string, string> fields, string key, string? textureRoot, Placement placement, int height, int width, int maxEdge, List<string> notes)
    {
        if (!fields.TryGetValue(key, out var raw)) return FloatImage.Filled(height, width, 1f);
        if (VmatParser.ParseRgba(raw) is { } literal) return FloatImage.Filled(height, width, (float)Math.Clamp(literal[0], 0.0, 1.0));
        var warnings = new List<string>();
        var path = VmatParser.ResolveTexture(raw, vmat, textureRoot, warnings);
        if (Textures.LoadScalar(path, maxEdge) is not { } image)
        {
            notes.Add($"{key} could not be read, so the front layer covers the whole surface");
            return FloatImage.Filled(height, width, 1f);
        }
        return Sample(image, placement, height, width);
    }

    private static FloatImage Colour(VmatEntry layer, int maxEdge)
    {
        var image = Textures.LoadRgba(layer.Resolved.GetValueOrDefault("color"), maxEdge)
            ?? Textures.UniformRgba(layer.Constants.GetValueOrDefault("color") ?? [1.0, 1.0, 1.0, 1.0]);
        return image.Rgb().Clipped();
    }

    private static (FloatImage? Image, double Constant) Scalar(VmatEntry layer, string role, double fallback, int maxEdge) =>
        (Textures.LoadScalar(layer.Resolved.GetValueOrDefault(role), maxEdge), fallback);

    /// <summary>Sums each layer's map, sampled through its placement, times that layer's weight.</summary>
    /// <param name="linearise">Decode sRGB before blending, as the GPU does when it samples a colour texture.</param>
    private static FloatImage Blend(FloatImage[] maps, Placement[] placements, FloatImage[] weights, int height, int width, int channels, bool linearise)
    {
        var output = new FloatImage(height, width, channels);
        for (var layer = 0; layer < maps.Length && layer < weights.Length; layer++)
        {
            var source = maps[layer].Channels == channels ? maps[layer] : channels == 1 ? maps[layer].Channel(0) : maps[layer].Rgb();
            if (linearise)
            {
                source = source.Copy();
                Textures.SrgbToLinear(source.Data);
            }
            var sampled = Sample(source, placements[layer], height, width);
            var weight = weights[layer].Data;
            Parallel.For(0, height, y =>
            {
                for (var x = 0; x < width; x++)
                {
                    var pixel = y * width + x;
                    var amount = weight[pixel];
                    if (amount == 0f) continue;
                    for (var c = 0; c < channels; c++) output.Data[pixel * channels + c] += sampled.Data[pixel * channels + c] * amount;
                }
            });
        }
        return output;
    }

    /// <summary>Samples an image with wrapping and bilinear filtering at <c>uv × scale + offset</c> for every output pixel.</summary>
    private static FloatImage Sample(FloatImage image, Placement placement, int height, int width)
    {
        if (placement.Identity && image.SameSize(height, width)) return image;
        var output = new FloatImage(height, width, image.Channels);
        int sourceHeight = image.Height, sourceWidth = image.Width, channels = image.Channels;
        Parallel.For(0, height, y =>
        {
            var v = ((y + 0.5) / height * placement.ScaleV + placement.OffsetV) * sourceHeight - 0.5;
            var y0 = (int)Math.Floor(v);
            var fy = (float)(v - y0);
            var row0 = Wrap(y0, sourceHeight) * sourceWidth;
            var row1 = Wrap(y0 + 1, sourceHeight) * sourceWidth;
            for (var x = 0; x < width; x++)
            {
                var u = ((x + 0.5) / width * placement.ScaleU + placement.OffsetU) * sourceWidth - 0.5;
                var x0 = (int)Math.Floor(u);
                var fx = (float)(u - x0);
                int left = Wrap(x0, sourceWidth), right = Wrap(x0 + 1, sourceWidth);
                for (var c = 0; c < channels; c++)
                {
                    var top = image.Data[(row0 + left) * channels + c] * (1f - fx) + image.Data[(row0 + right) * channels + c] * fx;
                    var bottom = image.Data[(row1 + left) * channels + c] * (1f - fx) + image.Data[(row1 + right) * channels + c] * fx;
                    output.Data[(y * width + x) * channels + c] = top * (1f - fy) + bottom * fy;
                }
            }
        });
        return output;
    }

    private static int Wrap(int value, int size) => ((value % size) + size) % size;

    /// <summary>Turns blended normal colours back into unit vectors, since a lerp between two normals is shorter than one.</summary>
    private static void Renormalise(FloatImage normal)
    {
        for (var i = 0; i < normal.Data.Length; i += 3)
        {
            var x = normal.Data[i] * 2f - 1f;
            var y = normal.Data[i + 1] * 2f - 1f;
            var z = normal.Data[i + 2] * 2f - 1f;
            var length = MathF.Sqrt(x * x + y * y + z * z);
            if (length < 1e-6f) (x, y, z, length) = (0f, 0f, 1f, 1f);
            normal.Data[i] = (x / length + 1f) * 0.5f;
            normal.Data[i + 1] = (y / length + 1f) * 0.5f;
            normal.Data[i + 2] = (z / length + 1f) * 0.5f;
        }
    }

    /// <summary>A layer's texture coordinate scale and offset, with an animated offset replaced by its average.</summary>
    private static Placement Place(IReadOnlyDictionary<string, string> fields, IReadOnlyDictionary<string, string> dynamic, string scaleKey, string offsetKey, List<string> notes)
    {
        var scale = fields.TryGetValue(scaleKey, out var rawScale) && VmatParser.ParseRgba(rawScale) is { } s ? (s[0], s[1]) : (1.0, 1.0);
        var offset = fields.TryGetValue(offsetKey, out var rawOffset) && VmatParser.ParseRgba(rawOffset) is { } o ? (o[0], o[1]) : (0.0, 0.0);
        if (dynamic.TryGetValue(offsetKey, out var expression))
        {
            if (DynamicExpression.Mean(expression) is { Length: >= 2 } mean)
            {
                offset = (mean[0], mean[1]);
                notes.Add($"{offsetKey} is animated in Source 2; its average ({Fmt.G(Math.Round(mean[0], 4))}, {Fmt.G(Math.Round(mean[1], 4))}) is used");
            }
            else notes.Add($"{offsetKey} is animated by an expression the port cannot read; the authored offset is used");
        }
        return new(scale.Item1, scale.Item2, offset.Item1, offset.Item2);
    }

    /// <summary>An emissive level, with an animated one replaced by its average.</summary>
    private static double Level(IReadOnlyDictionary<string, string> fields, IReadOnlyDictionary<string, string> dynamic, string key, List<string> notes)
    {
        var authored = fields.TryGetValue(key, out var raw) && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0.0;
        if (!dynamic.TryGetValue(key, out var expression)) return authored;
        if (DynamicExpression.Mean(expression) is { Length: >= 1 } mean)
        {
            notes.Add($"{key} flickers in Source 2; its average {Fmt.G(Math.Round(mean[0], 3))} is used instead of the authored {Fmt.G(authored)}");
            return mean[0];
        }
        notes.Add($"{key} is animated by an expression the port cannot read; the authored level is used");
        return authored;
    }
}
