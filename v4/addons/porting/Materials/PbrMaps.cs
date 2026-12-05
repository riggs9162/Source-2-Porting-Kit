using System.Text.RegularExpressions;

namespace PortingKit.Addons.Porting;

/// <summary>Averages the VMT writer uses to pick Phong and envmap parameters.</summary>
/// <remarks><see cref="PhongBoost"/> is the specular peak the Phong mask was normalised against, and <see cref="EnvmapTint"/> the linear
/// reflection colour that mask scales to; both come from <see cref="PbrMaps.Specular"/> so the VMT and the textures agree.</remarks>
public sealed record MaterialStats(double AvgRoughness, double AvgMetallic, double AvgSmoothness, bool HasMetal, bool HasReflective, bool IsRoughDielectric)
{
    public double PhongBoost { get; init; } = 1.0;
    public double[] EnvmapTint { get; init; } = [0.04, 0.04, 0.04];
}

/// <summary>Bakes PBR inputs into the channel layout the stock Source 1 shaders sample.</summary>
/// <remarks>
/// Source 2 authors albedo, normal, roughness, metallic and AO as separate maps for a physically based shader. Source 1 has no metallic
/// workflow: it has Phong, a cubemap and a rim term, each reading one channel of one texture. <c>_color</c> holds albedo with AO
/// baked in and metal darkened, alpha carrying opacity or tint mask. <c>_normal</c> holds the tangent normal with the Phong mask in
/// alpha. <c>_phong</c> holds the exponent in R, metallic in G and the rim mask in A. <c>_envmask</c> holds a coloured reflection mask
/// for shaders that read one beside no bumpmap. The approximation is not energy-conserving and never can be, because Source 1 lights
/// diffuse and specular independently, so the metal split is faked by darkening albedo and pushing the difference into Phong, the
/// cubemap and the rim light.
/// </remarks>
public static partial class PbrMaps
{
    private const int SumBlock = 128;

    private static readonly HashSet<string> OpenglTokens = ["opengl", "gl", "ogl", "normalgl", "normal_opengl", "normalopengl", "yup", "y+", "plusy"];
    private static readonly HashSet<string> DirectxTokens = ["directx", "dx", "normaldx", "normal_dx", "normaldirectx", "ydown", "y-", "minusy"];

    [GeneratedRegex(@"[\s._\-]+")]
    private static partial Regex TokenSplit();

    /// <summary>A clamped scalar map of exactly the given size.</summary>
    /// <remarks>Missing data becomes a constant, present data is reduced to its first channel and resized when needed. Honouring the size contract here is what lets a 2048px roughness sit next to a 4096px metallic.</remarks>
    public static FloatImage ScalarMap(FloatImage? data, int height, int width, float fallback)
    {
        if (data is null) return FloatImage.Filled(height, width, fallback);
        var values = (data.Channels > 1 ? data.Channel(0) : data).Clipped();
        return values.SameSize(height, width) ? values : Textures.Fit(values, height, width)!;
    }

    /// <summary>How strongly each pixel is marked as glowing, from a self-illumination mask.</summary>
    /// <remarks>The strongest colour channel rather than luminance: a saturated red glow is fully emissive though it carries only 0.21 of luminance, and the question is whether the artist marked the pixel, not how bright it reads.</remarks>
    public static FloatImage? EmissiveWeight(FloatImage? selfillum, int height, int width)
    {
        if (selfillum is null) return null;
        if (selfillum.Channels < 3) return ScalarMap(selfillum, height, width, 0f);
        var weight = new FloatImage(selfillum.Height, selfillum.Width, 1);
        for (var i = 0; i < weight.Data.Length; i++)
        {
            var at = i * selfillum.Channels;
            weight.Data[i] = MathF.Max(Math.Clamp(selfillum.Data[at], 0f, 1f), MathF.Max(Math.Clamp(selfillum.Data[at + 1], 0f, 1f), Math.Clamp(selfillum.Data[at + 2], 0f, 1f)));
        }
        return weight.SameSize(height, width) ? weight : Textures.Fit(weight, height, width);
    }

    /// <summary>Lifts AO back towards unoccluded wherever the material glows.</summary>
    /// <remarks>
    /// AO says how much ambient light reaches a surface, and an emissive panel makes its own, so baking the crevice around a glowing strip
    /// over the strip dims it for a reason that does not apply. <paramref name="amount"/> is how much occlusion to take back on a fully
    /// emissive pixel; partial pixels get a proportional share so the relief fades out with the mask. Returns the input unchanged when
    /// there is nothing to relieve.
    /// </remarks>
    public static FloatImage? RelieveAo(FloatImage? ao, FloatImage? selfillum, int height, int width, double amount = 1.0)
    {
        amount = Math.Clamp(amount, 0.0, 1.0);
        if (ao is null || amount <= 0.0) return ao;
        var weight = EmissiveWeight(selfillum, height, width);
        if (weight is null) return ao;
        var values = ScalarMap(ao, height, width, 1f);
        var factor = (float)amount;
        for (var i = 0; i < values.Data.Length; i++) values.Data[i] += (1f - values.Data[i]) * (factor * weight.Data[i]);
        return values;
    }

    /// <summary>Blurs a scalar map with a circular aperture kernel.</summary>
    public static FloatImage BokehBlur(FloatImage value, int radius = 3)
    {
        radius = Math.Max(1, radius);
        var offsets = new List<(int Y, int X)>();
        for (var y = -radius; y <= radius; y++)
            for (var x = -radius; x <= radius; x++)
                if (x * x + y * y <= radius * radius) offsets.Add((y, x));
        var weight = 1f / offsets.Count;
        var result = new FloatImage(value.Height, value.Width, 1);
        var rows = new int[value.Height + 2 * radius];
        for (var i = 0; i < rows.Length; i++) rows[i] = Math.Clamp(i - radius, 0, value.Height - 1);
        var columns = new int[value.Width + 2 * radius];
        for (var i = 0; i < columns.Length; i++) columns[i] = Math.Clamp(i - radius, 0, value.Width - 1);
        foreach (var (dy, dx) in offsets)
            for (var y = 0; y < value.Height; y++)
            {
                var source = rows[y + dy + radius] * value.Width;
                var target = y * value.Width;
                for (var x = 0; x < value.Width; x++) result.Data[target + x] += weight * value.Data[source + columns[x + dx + radius]];
            }
        return result;
    }

    /// <summary>Single-precision pairwise summation, the order NumPy's mean uses, so averages match to the last bit.</summary>
    private static float PairwiseSum(float[] data, int start, int count)
    {
        if (count < 8)
        {
            var result = -0f;
            for (var i = 0; i < count; i++) result += data[start + i];
            return result;
        }
        if (count <= SumBlock)
        {
            Span<float> r = stackalloc float[8];
            for (var i = 0; i < 8; i++) r[i] = data[start + i];
            int at;
            for (at = 8; at < count - count % 8; at += 8)
                for (var i = 0; i < 8; i++) r[i] += data[start + at + i];
            var result = ((r[0] + r[1]) + (r[2] + r[3])) + ((r[4] + r[5]) + (r[6] + r[7]));
            for (; at < count; at++) result += data[start + at];
            return result;
        }
        var half = count / 2;
        half -= half % 8;
        return PairwiseSum(data, start, half) + PairwiseSum(data, start + half, count - half);
    }

    private static double Mean(float[] data) => (float)(0f + PairwiseSum(data, 0, data.Length)) / (float)data.Length;

    /// <summary>Reduces the specular inputs to the handful of numbers the VMT needs.</summary>
    public static MaterialStats Stats(FloatImage? roughness, FloatImage? metallic, int height, int width)
    {
        var rough = ScalarMap(roughness, height, width, 0.5f);
        var metal = ScalarMap(metallic, height, width, 0f);
        var averageRoughness = Mean(rough.Data);
        var averageMetallic = Mean(metal.Data);
        var hasMetal = false;
        var hasReflective = false;
        for (var i = 0; i < rough.Data.Length; i++)
        {
            hasMetal |= metal.Data[i] > 0.05f;
            hasReflective |= (1f - rough.Data[i]) * (0.04f + 0.96f * metal.Data[i]) > 0.04f;
        }
        return new(averageRoughness, averageMetallic, 1.0 - averageRoughness, hasMetal, hasReflective, averageMetallic < 0.05 && averageRoughness > 0.75);
    }

    /// <summary>Reflectance at normal incidence the Phong mask gives a non-metal, relative to a metal's one.</summary>
    /// <remarks>Physically a dielectric reflects 0.04 to a metal's 0.5 to 1. Source 1 Phong is not normalised and has no area lights, so
    /// at that ratio plastic, paint and rubber lose their highlight entirely; this keeps a visible but clearly weaker one.</remarks>
    public const float DielectricSpecular = 0.15f;

    /// <summary>Linear reflectance a non-metal's cubemap reflection is built from.</summary>
    private const float DielectricReflectance = 0.04f;


    /// <summary>The Phong exponent that matches a GGX roughness.</summary>
    /// <remarks>GGX alpha is roughness squared, and the Blinn-Phong exponent with the same highlight width is 2/alpha^2 - 2. Source 1's
    /// Phong reflects the light vector instead of using the half vector, which is a quarter of that exponent for the same lobe. The
    /// dx9 shaders map the exponent texture's red channel to 1 + 149 * red, so the result is held to that range.</remarks>
    public static float PhongExponent(float roughness)
    {
        var alpha = MathF.Max(roughness * roughness, 0.03f);
        return Math.Clamp((2f / (alpha * alpha) - 2f) / 4f, 1f, 150f);
    }

    /// <summary>The peak brightness of a pixel's highlight, before the material's Phong boost divides it out.</summary>
    /// <remarks>A normalised lobe's peak grows with its exponent, (n + 2) / 8 for Phong, so a tight highlight is brighter as well as smaller,
    /// as it is in Source 2. Source 1 Phong has no normalisation, so it has to be baked into the mask, with the brightest pixels setting
    /// $phongboost. Without it every pixel peaks at the same value whatever its roughness, which reads as plastic.</remarks>
    private static float SpecularEnergy(float roughness, float metallic) => (DielectricSpecular + (1f - DielectricSpecular) * metallic) * (PhongExponent(roughness) + 2f) / 8f;

    /// <summary>Works out the Phong boost and the cubemap colour for a material, from the same maps its bakes use.</summary>
    /// <remarks>
    /// <para>The boost is the 99th percentile of <see cref="SpecularEnergy"/>, at least one and at most twenty, so a few hot pixels do not
    /// dim everything else and the mask still uses its full range.</para>
    /// <para>The cubemap reflection is mix(0.04, albedo, metallic) times smoothness squared and AO, Source 2's split between a dielectric baseline
    /// and a metal reflecting its own colour. The shader multiplies the cubemap by the Phong mask and one $envmaptint, so the tint is the
    /// reflection summed over the surface divided by the mask summed over it: on average the engine then reflects what Source 2 would,
    /// and gold reflects gold.</para>
    /// <para>Smoothness is squared because Source 2 blurs its reflection probe by roughness and Source 1 never blurs the cubemap, so a
    /// rough surface shows a sharp mirror image of the sky. In game a combine train at roughness 0.69 turned milky with smoothness to the
    /// power 1.5 and read as metal at half that reflection, while a combine wall at 0.55 was right as it was; squaring meets both.</para>
    /// </remarks>
    public static MaterialStats Specular(MaterialStats stats, FloatImage color, FloatImage? ao, FloatImage? roughness, FloatImage? metallic, double strength)
    {
        var linear = LinearColour(color);
        int height = linear.Height, width = linear.Width, pixels = height * width;
        var rough = ScalarMap(roughness, height, width, 0.5f);
        var metal = ScalarMap(metallic, height, width, 0f);
        var occlusion = ScalarMap(ao, height, width, 1f);
        const int Bins = 4096;
        const float Top = 20f;
        var histogram = new int[Bins];
        var energy = new float[pixels];
        for (var i = 0; i < pixels; i++)
        {
            energy[i] = SpecularEnergy(rough.Data[i], metal.Data[i]);
            histogram[Math.Min(Bins - 1, (int)(energy[i] / Top * Bins))]++;
        }
        var bin = Bins - 1;
        for (var seen = 0; bin > 0 && (seen += histogram[bin]) < pixels / 100; bin--) { }
        var boost = Math.Clamp((bin + 1) * Top / Bins, 1f, Top);
        var scale = (float)Math.Max(0.0, strength) / boost;
        double maskSum = 0.0;
        Span<double> reflection = stackalloc double[3];
        for (var i = 0; i < pixels; i++)
        {
            var mask = Math.Clamp(energy[i] * occlusion.Data[i] * scale, 0f, 1f);
            maskSum += mask;
            var smooth = Math.Clamp(1f - rough.Data[i], 0f, 1f);
            var gloss = smooth * smooth * occlusion.Data[i];
            for (var c = 0; c < 3; c++) reflection[c] += (DielectricReflectance + (linear.Data[i * 3 + c] - DielectricReflectance) * metal.Data[i]) * gloss;
        }
        var tint = new double[3];
        for (var c = 0; c < 3; c++) tint[c] = maskSum > 1e-3 * pixels ? Math.Clamp(reflection[c] / maskSum, 0.0, 1.0) : DielectricReflectance;
        return stats with { PhongBoost = boost, EnvmapTint = tint };
    }

    /// <summary>Samples signed tangent normals bilinearly, without gamma or alpha mixing, at the output size.</summary>
    private static float[] NormalDetailRows(FloatImage normal, int height, int width)
    {
        var vectors = new float[height * width * 3];
        if (normal.SameSize(height, width))
        {
            for (var i = 0; i < height * width; i++)
                for (var c = 0; c < 3; c++) vectors[i * 3 + c] = normal.Data[i * normal.Channels + c] * 2f - 1f;
            return vectors;
        }
        int sourceHeight = normal.Height, sourceWidth = normal.Width;
        var x = new float[width];
        var fx = new float[width];
        var x0 = new int[width];
        var x1 = new int[width];
        var xScale = (float)((double)sourceWidth / width);
        for (var i = 0; i < width; i++)
        {
            x[i] = Math.Clamp((i + 0.5f) * xScale - 0.5f, 0f, sourceWidth - 1);
            x0[i] = (int)x[i];
            x1[i] = Math.Min(x0[i] + 1, sourceWidth - 1);
            fx[i] = x[i] - x0[i];
        }
        var yScale = (float)((double)sourceHeight / height);
        for (var row = 0; row < height; row++)
        {
            var y = Math.Clamp((row + 0.5f) * yScale - 0.5f, 0f, sourceHeight - 1);
            var y0 = (int)y;
            var y1 = Math.Min(y0 + 1, sourceHeight - 1);
            var fy = y - y0;
            for (var column = 0; column < width; column++)
                for (var c = 0; c < 3; c++)
                {
                    var top = normal[y0, x0[column], c] * (1f - fx[column]);
                    top += normal[y0, x1[column], c] * fx[column];
                    var bottom = normal[y1, x0[column], c] * (1f - fx[column]);
                    bottom += normal[y1, x1[column], c] * fx[column];
                    top *= 1f - fy;
                    top += bottom * fy;
                    vectors[(row * width + column) * 3 + c] = top * 2f - 1f;
                }
        }
        return vectors;
    }

    /// <summary>Multiplies linear RGB in place by fixed, flat-normal-neutral relief shading.</summary>
    /// <remarks>A tangent-space key at (-1, -1, 2) and equal ambient fill give subtle detail without baking specular highlights. Emissive pixels suppress the effect.</remarks>
    public static void ApplyNormalDetail(FloatImage linear, FloatImage? normal, double strength = 0.25, bool invertGreen = false, FloatImage? selfillum = null)
    {
        strength = Math.Clamp(strength, 0.0, 1.0);
        if (normal is null || strength <= 0.0 || IsFlatNormal(normal)) return;
        int height = linear.Height, width = linear.Width;
        var glow = EmissiveWeight(selfillum, height, width);
        var root = MathF.Sqrt(6f);
        float lightX = -1f / root, lightY = -1f / root, lightZ = 2f / root;
        var vectors = NormalDetailRows(normal, height, width);
        var factor = (float)strength;
        const float Tolerance = 4f / 255f;
        for (var i = 0; i < height * width; i++)
        {
            var x = Math.Clamp(vectors[i * 3], -1f, 1f);
            var y = Math.Clamp(vectors[i * 3 + 1], -1f, 1f);
            var z = Math.Clamp(vectors[i * 3 + 2], -1f, 1f);
            if (invertGreen) y *= -1f;
            var length = MathF.Sqrt(0f + x * x + y * y + z * z);
            var invalid = !float.IsFinite(length) || length <= 1e-6f;
            if (invalid) length = 1f;
            x /= length;
            y /= length;
            z /= length;
            if (invalid || (MathF.Abs(x) < Tolerance && MathF.Abs(y) < Tolerance && MathF.Abs(z - 1f) < Tolerance))
            {
                x = 0f;
                y = 0f;
                z = 1f;
            }
            var diffuse = MathF.Max(0f + x * lightX + y * lightY + z * lightZ, 0f);
            var shade = (0.5f + 0.5f * diffuse) / (0.5f + 0.5f * lightZ) - 1f;
            shade *= factor;
            if (glow is not null) shade *= 1f - glow.Data[i];
            var scale = 1f + shade;
            linear.Data[i * 3] *= scale;
            linear.Data[i * 3 + 1] *= scale;
            linear.Data[i * 3 + 2] *= scale;
        }
    }

    /// <summary>Linear RGB from the colour channels of an image.</summary>
    private static FloatImage LinearColour(FloatImage color)
    {
        var rgb = color.Rgb().Clipped();
        Textures.SrgbToLinear(rgb.Data);
        return rgb;
    }

    /// <summary>Bakes the <c>_color</c> basetexture: RGB with AO and metal darkening, plus alpha.</summary>
    /// <remarks>
    /// <para>RGB is AO-multiplied and darkened where the surface is metallic, because Source 1 has no metallic energy split and a metal
    /// keeping its full albedo reads as bright plastic. The darkening is partial: the cubemap and Phong give back only part of what a
    /// metal reflects in Source 2, so removing all of its diffuse leaves it near black.</para>
    /// <para>Alpha carries, in priority order, translucency so $translucent and $alphatest see the authored opacity, then the tint mask
    /// for opaque colourable props via $blendtintbybasealpha, then the colour texture's own alpha or opaque. Transparency always wins
    /// the channel, because Source 1 cannot honour both a blend and a masked tint. <paramref name="tintAmount"/> scales the mask.</para>
    /// <para><paramref name="normalDetail"/> optionally bakes fixed relief into linear RGB, with alpha untouched and the
    /// self-illumination mask suppressing it.</para>
    /// </remarks>
    public static ByteImage BakeBasetexture(FloatImage color, FloatImage? ao, FloatImage? metallic, double aoStrength = 0.7, double aoBokehStrength = 0.35,
        double metalDiffuseSuppression = MaterialDefaults.MetalDiffuseSuppression,
        FloatImage? translucency = null, FloatImage? tintmask = null, double? tintAmount = null, FloatImage? normalDetail = null,
        double normalDetailStrength = 0.25, bool invertNormalGreen = false, FloatImage? selfillum = null)
    {
        var linear = LinearColour(color);
        int height = linear.Height, width = linear.Width, pixels = height * width;
        var aoValues = ScalarMap(ao, height, width, 1f);
        var metalValues = ScalarMap(metallic, height, width, 0f);
        var bokehStrength = Math.Clamp(aoBokehStrength, 0.0, 1.0);
        if (bokehStrength > 0.0)
        {
            var soft = BokehBlur(aoValues);
            var keep = (float)(1.0 - bokehStrength);
            var blend = (float)bokehStrength;
            for (var i = 0; i < pixels; i++) aoValues.Data[i] = aoValues.Data[i] * keep + soft.Data[i] * blend;
        }
        var exponent = (float)aoStrength;
        for (var i = 0; i < pixels; i++)
        {
            var occlusion = MathF.Pow(aoValues.Data[i], exponent);
            linear.Data[i * 3] *= occlusion;
            linear.Data[i * 3 + 1] *= occlusion;
            linear.Data[i * 3 + 2] *= occlusion;
        }
        var suppression = (float)metalDiffuseSuppression;
        for (var i = 0; i < pixels; i++)
        {
            var keep = 1f - suppression * metalValues.Data[i];
            linear.Data[i * 3] *= keep;
            linear.Data[i * 3 + 1] *= keep;
            linear.Data[i * 3 + 2] *= keep;
        }
        ApplyNormalDetail(linear, normalDetail, normalDetailStrength, invertNormalGreen, selfillum);
        Textures.LinearToSrgb(linear.Data);
        var output = new ByteImage(height, width, 4);
        FloatImage? alpha = null;
        if (translucency is not null) alpha = ScalarMap(translucency, height, width, 1f);
        else if (tintmask is not null)
        {
            alpha = ScalarMap(tintmask, height, width, 0f);
            var amount = tintAmount is null ? 1.0 : Math.Clamp(tintAmount.Value, 0.0, 1.0);
            if (amount < 1.0)
                for (var i = 0; i < pixels; i++) alpha.Data[i] *= (float)amount;
        }
        for (var i = 0; i < pixels; i++)
        {
            output.Data[i * 4] = Quantize(linear.Data[i * 3]);
            output.Data[i * 4 + 1] = Quantize(linear.Data[i * 3 + 1]);
            output.Data[i * 4 + 2] = Quantize(linear.Data[i * 3 + 2]);
            var value = alpha is not null ? alpha.Data[i] : color.Channels >= 4 ? color.Data[i * color.Channels + 3] : 1f;
            output.Data[i * 4 + 3] = Quantize(value);
        }
        return output;
    }

    private static byte Quantize(float value) => (byte)(Math.Clamp(value, 0f, 1f) * 255f);

    /// <summary>The bumpmap alpha that drives $phong, and the cubemap with it.</summary>
    /// <remarks>
    /// Each pixel's highlight peak (<see cref="SpecularEnergy"/>) times AO, divided by the material's <paramref name="boost"/>, which the
    /// VMT writes back as $phongboost. A metal's colour is not in here: the exponent texture's green channel lets $phongalbedotint tint
    /// it, and $phongalbedoboost undoes the basetexture's metal darkening, so nothing is divided by albedo and dark pixels do not blow
    /// out. <paramref name="strength"/> scales the whole mask; zero disables Phong.
    /// </remarks>
    public static FloatImage PhongMask(FloatImage? roughness, FloatImage? metallic, FloatImage? ao, int height, int width, double boost, double strength = 1.0)
    {
        var aoValues = ScalarMap(ao, height, width, 1f);
        var rough = ScalarMap(roughness, height, width, 0.5f);
        var metal = ScalarMap(metallic, height, width, 0f);
        var mask = new FloatImage(height, width, 1);
        var scale = (float)(Math.Max(0.0, strength) / Math.Max(1.0, boost));
        for (var i = 0; i < height * width; i++) mask.Data[i] = Math.Clamp(SpecularEnergy(rough.Data[i], metal.Data[i]) * aoValues.Data[i] * scale, 0f, 1f);
        return mask;
    }

    /// <summary>Reads a normal map's stated convention off its filename, returning opengl, directx or null.</summary>
    /// <remarks>Only an explicit token counts. A bare <c>_normal</c> is not a claim, and guessing from pixels is not reliable, because a normal map's green channel looks equally plausible either way unless you already know which way the surface bulges.</remarks>
    public static string? NormalConvention(string? source)
    {
        if (source is null) return null;
        var tokens = TokenSplit().Split(Path.GetFileNameWithoutExtension(source).ToLowerInvariant()).Where(token => token.Length > 0).ToArray();
        if (tokens.Any(DirectxTokens.Contains)) return "directx";
        return tokens.Any(OpenglTokens.Contains) ? "opengl" : null;
    }

    /// <summary>Whether to flip the green channel, for a mode and this source file.</summary>
    /// <remarks>
    /// <c>flip</c> always, <c>keep</c> never, <c>auto</c> flips unless the filename says the map is already in Source 1's convention.
    /// Per the Valve Developer Community, Source takes the DirectX format and Source 2 the OpenGL format. Source 2's VR Standard shader
    /// takes OpenGL +Y, and its own texture compiler calls the other setting "Legacy Source 1 inverted normals". So a Source 2 export is
    /// green-up and Source 1 wants green-down: porting inverts green, always, or every bump reads inside out. The exception is a map
    /// labelled <c>_normal_dx</c>, already in Source 1's convention. Several third-party blogs state this backwards; do not trust them.
    /// </remarks>
    public static bool ShouldInvertGreen(string mode, string? source = null)
    {
        mode = string.IsNullOrEmpty(mode) ? "auto" : mode.ToLowerInvariant();
        if (mode == "flip") return true;
        if (mode == "keep") return false;
        return NormalConvention(source) != "directx";
    }

    /// <summary>Packs the <c>_normal</c> bumpmap: RGB tangent normal, alpha Phong mask.</summary>
    /// <remarks>With <paramref name="includePhong"/> off the alpha is left opaque, a well-formed VTF making no specular claim.</remarks>
    public static ByteImage BakeBumpmap(FloatImage normal, FloatImage? ao, FloatImage? metallic, FloatImage? roughness, bool invertGreen = false, bool includePhong = true,
        double phongBoost = 1.0, double phongStrength = 1.0)
    {
        int height = normal.Height, width = normal.Width;
        var alpha = includePhong ? PhongMask(roughness, metallic, ao, height, width, phongBoost, phongStrength) : null;
        var output = new ByteImage(height, width, 4);
        for (var i = 0; i < height * width; i++)
        {
            var at = i * normal.Channels;
            var green = Math.Clamp(normal.Data[at + 1], 0f, 1f);
            if (invertGreen) green = 1f - green;
            output.Data[i * 4] = Quantize(normal.Data[at]);
            output.Data[i * 4 + 1] = Quantize(green);
            output.Data[i * 4 + 2] = Quantize(normal.Data[at + 2]);
            output.Data[i * 4 + 3] = alpha is null ? (byte)255 : Quantize(alpha.Data[i]);
        }
        return output;
    }

    /// <summary>Carries a reflection mask in a bumpmap's alpha, the only place the engine reads one beside a bumpmap.</summary>
    /// <remarks>Both stock lit shaders discard $envmapmask whenever $bumpmap is set, which Garry's Mod confirms at runtime, so a
    /// separate mask file on a bumped brush is never loaded. The alpha is one channel, so the mask's colour becomes its luminance.</remarks>
    public static ByteImage PackEnvmapMask(ByteImage normal, ByteImage envmask)
    {
        var output = new ByteImage(normal.Height, normal.Width, 4);
        Array.Copy(normal.Data, output.Data, output.Data.Length);
        for (var y = 0; y < normal.Height; y++)
            for (var x = 0; x < normal.Width; x++)
            {
                var at = (y * envmask.Height / normal.Height * envmask.Width + x * envmask.Width / normal.Width) * envmask.Channels;
                var value = 0.2126f * envmask.Data[at] + 0.7152f * envmask.Data[at + 1] + 0.0722f * envmask.Data[at + 2];
                output.Data[(y * normal.Width + x) * 4 + 3] = (byte)Math.Clamp((int)MathF.Round(value), 0, 255);
            }
        return output;
    }

    /// <summary>The <c>$blendmodulatetexture</c> of a painted blend: R softness, G the blend mask.</summary>
    /// <remarks>Both engines compute smoothstep(mask - softness, mask + softness, painted value), so the authored mask copies across untouched. The shader reads this texture as linear, as Source 2 reads its own mask.</remarks>
    public static ByteImage BakeBlendMask(FloatImage mask, double softness)
    {
        var output = new ByteImage(mask.Height, mask.Width, 3);
        var red = Quantize((float)softness);
        for (var i = 0; i < mask.Height * mask.Width; i++)
        {
            output.Data[i * 3] = red;
            output.Data[i * 3 + 1] = Quantize(Math.Clamp(mask.Data[i * mask.Channels], 0f, 1f));
        }
        return output;
    }

    /// <summary>The <c>_phong</c> exponent texture: R exponent, G albedo tint, B zero, A rim mask.</summary>
    /// <remarks>
    /// <para>R is <see cref="PhongExponent"/> stored as the dx9 shaders read it back, (exponent - 1) / 149. No $phongexponentfactor goes
    /// with it: Garry's Mod's dx9 stdshader has no such parameter, so the texture alone sets the exponent. There is no AO here on
    /// purpose: the exponent controls highlight tightness, and occluding a highlight by broadening it is not what AO means.</para>
    /// <para>G is metallic, which $phongalbedotint reads as how much the highlight takes the basetexture's colour, so metal highlights
    /// are coloured and plastic ones white. A is the $rimmask: metal times AO, so the rim's fake environment light lands on metal,
    /// which has almost no diffuse left to carry it, and stays out of crevices.</para>
    /// </remarks>
    public static ByteImage BakePhongExponent(FloatImage? roughness, FloatImage? metallic, FloatImage? ao, int height, int width)
    {
        var rough = ScalarMap(roughness, height, width, 0.5f);
        var metal = ScalarMap(metallic, height, width, 0f);
        var occlusion = ScalarMap(ao, height, width, 1f);
        var output = new ByteImage(height, width, 4);
        for (var i = 0; i < height * width; i++)
        {
            output.Data[i * 4] = Quantize((PhongExponent(rough.Data[i]) - 1f) / 149f);
            output.Data[i * 4 + 1] = Quantize(metal.Data[i]);
            output.Data[i * 4 + 3] = Quantize(metal.Data[i] * occlusion.Data[i]);
        }
        return output;
    }

    private static float Power(float value, double exponent) => exponent == 2.0 ? value * value : MathF.Pow(value, (float)exponent);

    /// <summary>The <c>_envmask</c> texture: a coloured $envmapmask for metal tint fakery.</summary>
    /// <remarks>Reflection colour is mix(0.04, albedo, metallic), the dielectric baseline for non-metals and the albedo itself for metals, which is what makes gold reflect gold, scaled by smoothness and AO. It is stored three times brighter so dark reflections keep their 8-bit precision, and a model VMT reading it takes an $envmaptint of a third to undo that.</remarks>
    public static ByteImage BakeEnvmapMask(FloatImage color, FloatImage? ao, FloatImage? metallic, FloatImage? roughness, double envmaskGamma = 1.5)
    {
        var mask = LinearColour(color);
        int height = mask.Height, width = mask.Width;
        var aoValues = ScalarMap(ao, height, width, 1f);
        var rough = ScalarMap(roughness, height, width, 0.5f);
        var metal = ScalarMap(metallic, height, width, 0f);
        var exponent = (float)envmaskGamma;
        var output = new ByteImage(height, width, 4);
        for (var i = 0; i < height * width; i++)
        {
            var gloss = Power(Math.Clamp(1f - rough.Data[i], 0f, 1f), exponent);
            for (var c = 0; c < 3; c++)
            {
                var value = mask.Data[i * 3 + c];
                value -= 0.04f;
                value *= metal.Data[i];
                value += 0.04f;
                value *= gloss;
                value *= aoValues.Data[i];
                output.Data[i * 4 + c] = Quantize(Math.Clamp(value * 3f, 0f, 1f));
            }
            output.Data[i * 4 + 3] = 255;
        }
        return output;
    }

    /// <summary>Colours a glow mask by the surface's albedo, as Source 2's g_flSelfIllumAlbedoFactor does.</summary>
    /// <remarks>Source 2 multiplies the emission by <c>lerp(1, albedo, factor)</c> in linear light, so a factor of 1 makes a white mask
    /// glow in the surface's own colour and 0 leaves the tint alone. Both maps are sRGB-encoded here, so the product is taken in linear
    /// and encoded back.</remarks>
    public static FloatImage TintGlowByAlbedo(FloatImage selfillum, FloatImage color, double factor)
    {
        int height = selfillum.Height, width = selfillum.Width;
        var albedo = Rgb(color, height, width);
        var glow = Rgb(selfillum, height, width);
        Textures.SrgbToLinear(albedo);
        Textures.SrgbToLinear(glow);
        var amount = (float)Math.Clamp(factor, 0.0, 1.0);
        for (var i = 0; i < glow.Length; i++) glow[i] *= 1f - amount + amount * albedo[i];
        Textures.LinearToSrgb(glow);
        return new FloatImage(height, width, 3, glow);
    }

    /// <summary>Adds a tinted glow into a basetexture's colour, for an unlit material whose shader has no separate emissive pass.</summary>
    /// <remarks>Source 2's unlit output is the albedo plus the self-illumination; both are added in linear light and clamped, since an
    /// 8-bit basetexture cannot hold anything brighter than white.</remarks>
    public static void AddGlow(ByteImage basetexture, ByteImage selfillum, IReadOnlyList<double> tint, double brightness)
    {
        var pixels = basetexture.Height * basetexture.Width;
        var baseRgb = new float[pixels * 3];
        var glowRgb = new float[pixels * 3];
        for (var i = 0; i < pixels; i++)
            for (var c = 0; c < 3; c++)
            {
                baseRgb[i * 3 + c] = basetexture.Data[i * basetexture.Channels + c] / 255f;
                glowRgb[i * 3 + c] = selfillum.Data[i * selfillum.Channels + c] / 255f;
            }
        Textures.SrgbToLinear(baseRgb);
        Textures.SrgbToLinear(glowRgb);
        for (var i = 0; i < baseRgb.Length; i++) baseRgb[i] = Math.Clamp(baseRgb[i] + glowRgb[i] * (float)(tint[i % 3] * brightness), 0f, 1f);
        Textures.LinearToSrgb(baseRgb);
        for (var i = 0; i < pixels; i++)
            for (var c = 0; c < 3; c++) basetexture.Data[i * basetexture.Channels + c] = Quantize(baseRgb[i * 3 + c]);
    }

    /// <summary>Three-channel colour from a map of any channel count, grey for single-channel maps.</summary>
    private static float[] Rgb(FloatImage image, int height, int width)
    {
        var output = new float[height * width * 3];
        for (var i = 0; i < height * width; i++)
            for (var c = 0; c < 3; c++) output[i * 3 + c] = image.Data[i * image.Channels + Math.Min(c, image.Channels - 1)];
        return output;
    }

    /// <summary>Writes a brush's glow into its base texture's alpha, as LightmappedGeneric's $selfillum reads it.</summary>
    /// <remarks>The shader draws base × tint where alpha is one, so each pixel's alpha is the glow's linear luminance over the base
    /// colour's, clamped to one. Where the glow is brighter than its base allows, the tint makes up the difference.</remarks>
    public static void PackGlowIntoAlpha(ByteImage basetexture, ByteImage glow)
    {
        var resized = glow.Width == basetexture.Width && glow.Height == basetexture.Height ? glow : Resampler.Resize(glow, basetexture.Width, basetexture.Height, Resampler.Filter.Lanczos);
        var lookup = new float[256];
        for (var i = 0; i < 256; i++) lookup[i] = i / 255f <= 0.04045f ? i / 255f / 12.92f : MathF.Pow((i / 255f + 0.055f) / 1.055f, 2.4f);
        float Luminance(byte[] data, int at, int channels) => 0.2126f * lookup[data[at]] + 0.7152f * lookup[data[at + 1]] + 0.0722f * lookup[data[at + 2]];
        for (var i = 0; i < basetexture.Width * basetexture.Height; i++)
        {
            var emitted = Luminance(resized.Data, i * resized.Channels, resized.Channels);
            var albedo = Luminance(basetexture.Data, i * 4, 4);
            var alpha = emitted <= 0f ? 0f : albedo <= 1e-4f ? 1f : Math.Clamp(emitted / albedo, 0f, 1f);
            basetexture.Data[i * 4 + 3] = Quantize(alpha);
        }
    }

    /// <summary>Makes the glow the whole base texture, fully self-lit, for an additive brush that shows nothing but its glow.</summary>
    public static void ReplaceWithGlow(ByteImage basetexture, ByteImage glow)
    {
        var resized = glow.Width == basetexture.Width && glow.Height == basetexture.Height ? glow : Resampler.Resize(glow, basetexture.Width, basetexture.Height, Resampler.Filter.Lanczos);
        for (var i = 0; i < basetexture.Width * basetexture.Height; i++)
        {
            for (var c = 0; c < 3; c++) basetexture.Data[i * 4 + c] = resized.Data[i * resized.Channels + c];
            basetexture.Data[i * 4 + 3] = 255;
        }
    }

    /// <summary>The <c>_selfillum</c> mask: an sRGB colour map where non-black pixels glow.</summary>
    public static ByteImage BakeSelfillum(FloatImage selfillum)
    {
        int height = selfillum.Height, width = selfillum.Width;
        var output = new ByteImage(height, width, 4);
        for (var i = 0; i < height * width; i++)
        {
            if (selfillum.Channels >= 3)
            {
                var at = i * selfillum.Channels;
                output.Data[i * 4] = Quantize(selfillum.Data[at]);
                output.Data[i * 4 + 1] = Quantize(selfillum.Data[at + 1]);
                output.Data[i * 4 + 2] = Quantize(selfillum.Data[at + 2]);
                output.Data[i * 4 + 3] = selfillum.Channels >= 4 ? Quantize(selfillum.Data[at + 3]) : (byte)255;
            }
            else
            {
                var grey = Quantize(selfillum.Data[i * selfillum.Channels]);
                output.Data[i * 4] = output.Data[i * 4 + 1] = output.Data[i * 4 + 2] = grey;
                output.Data[i * 4 + 3] = 255;
            }
        }
        return output;
    }

    /// <summary>The packed ARM texture the ExoPBR shader samples: R AO, G roughness, B metallic, A height.</summary>
    /// <remarks>Unlike the Fake PBR bakes this is a straight repack: the shader does the PBR maths itself, so nothing is approximated here.</remarks>
    public static ByteImage BakeArm(FloatImage? ao, FloatImage? roughness, FloatImage? metallic, FloatImage? heightmap, int height, int width)
    {
        FloatImage red = ScalarMap(ao, height, width, 1f), green = ScalarMap(roughness, height, width, 1f), blue = ScalarMap(metallic, height, width, 0f), alpha = ScalarMap(heightmap, height, width, 1f);
        var output = new ByteImage(height, width, 4);
        for (var i = 0; i < height * width; i++)
        {
            output.Data[i * 4] = Quantize(red.Data[i]);
            output.Data[i * 4 + 1] = Quantize(green.Data[i]);
            output.Data[i * 4 + 2] = Quantize(blue.Data[i]);
            output.Data[i * 4 + 3] = Quantize(alpha.Data[i]);
        }
        return output;
    }

    /// <summary>The ExoPBR normal: RGB inverted, blue zeroed, alpha preserved.</summary>
    /// <remarks>The screenspace shader reconstructs Z itself and reads the inverted XY, so the blue channel is dead weight and cleared rather than carried.</remarks>
    public static ByteImage BakeExoNormal(FloatImage normal, int height, int width)
    {
        var output = new ByteImage(height, width, 4);
        for (var i = 0; i < height * width; i++)
        {
            var at = i * normal.Channels;
            output.Data[i * 4] = Quantize(1f - Math.Clamp(normal.Data[at], 0f, 1f));
            output.Data[i * 4 + 1] = Quantize(1f - Math.Clamp(normal.Data[at + 1], 0f, 1f));
            output.Data[i * 4 + 3] = normal.Channels >= 4 ? Quantize(normal.Data[at + 3]) : (byte)255;
        }
        return output;
    }

    /// <summary>The ExoPBR base texture: RGB albedo untouched, alpha opacity.</summary>
    public static ByteImage BakeExoBase(FloatImage color, FloatImage? transparency, int height, int width)
    {
        var output = new ByteImage(height, width, 4);
        var opacity = transparency is null ? null : ScalarMap(transparency, height, width, 1f);
        for (var i = 0; i < height * width; i++)
        {
            var at = i * color.Channels;
            if (color.Channels >= 3)
            {
                output.Data[i * 4] = Quantize(color.Data[at]);
                output.Data[i * 4 + 1] = Quantize(color.Data[at + 1]);
                output.Data[i * 4 + 2] = Quantize(color.Data[at + 2]);
            }
            else output.Data[i * 4] = output.Data[i * 4 + 1] = output.Data[i * 4 + 2] = Quantize(color.Data[at]);
            output.Data[i * 4 + 3] = opacity is not null ? Quantize(opacity.Data[i]) : color.Channels >= 4 ? Quantize(color.Data[at + 3]) : (byte)255;
        }
        return output;
    }

    /// <summary>Recovers roughness from a <c>_phong</c> red channel.</summary>
    /// <remarks>The inverse of <see cref="PhongExponent"/>: roughness = sqrt(alpha), alpha = sqrt(2 / (4n + 2)). The bake clamps the
    /// exponent, so roughness below about 0.17 comes back at that floor and a fully rough material at one.</remarks>
    public static FloatImage UnbakeRoughness(FloatImage phongRed)
    {
        var output = new FloatImage(phongRed.Height, phongRed.Width, 1);
        for (var i = 0; i < output.Data.Length; i++)
        {
            var exponent = 1f + 149f * Math.Clamp(phongRed.Data[i], 0f, 1f);
            var alpha = MathF.Sqrt(2f / (4f * exponent + 2f));
            output.Data[i] = Math.Clamp(MathF.Sqrt(alpha), 0f, 1f);
        }
        return output;
    }

    /// <summary>Undoes the metal darkening in a baked basetexture.</summary>
    /// <remarks>Only the metal term is recoverable. AO was multiplied into the same pixels with no second equation to separate it, so what comes back is the AO-baked albedo with the darkening removed: good enough to re-author from, not an exact original.</remarks>
    public static FloatImage UnbakeAlbedo(FloatImage colorRgb, FloatImage? metallic, double metalDiffuseSuppression = MaterialDefaults.MetalDiffuseSuppression)
    {
        var rgb = colorRgb.Clipped();
        if (metallic is null || metalDiffuseSuppression <= 0.0) return rgb;
        var metal = ScalarMap(metallic, rgb.Height, rgb.Width, 0f);
        var suppression = (float)metalDiffuseSuppression;
        for (var i = 0; i < metal.Data.Length; i++)
        {
            var divisor = MathF.Max(1f - suppression * metal.Data[i], 1e-3f);
            for (var c = 0; c < 3; c++) rgb.Data[i * 3 + c] = Math.Clamp(rgb.Data[i * 3 + c] / divisor, 0f, 1f);
        }
        return rgb;
    }

    /// <summary>Splits a packed ORM texture into AO, roughness and metallic scalar maps.</summary>
    public static (FloatImage Ao, FloatImage Roughness, FloatImage Metallic) SplitOrm(FloatImage orm)
    {
        if (orm.Channels < 3) throw new ArgumentException("An ORM map needs at least three channels");
        var clipped = orm.Clipped();
        return (clipped.Channel(0), clipped.Channel(1), clipped.Channel(2));
    }

    /// <summary>Whether a normal map is uniformly (0.5, 0.5, 1.0), carrying no bump.</summary>
    /// <remarks>A material whose source authored no bump detail should not reference a $bumpmap: the VTF costs disk and the shader combo costs fill rate for a texture that says "flat" at every pixel.</remarks>
    public static bool IsFlatNormal(FloatImage normal, double tolerance = 2.0 / 255.0)
    {
        var worst = 0f;
        for (var i = 0; i < normal.Height * normal.Width; i++)
        {
            var at = i * normal.Channels;
            worst = MathF.Max(worst, MathF.Abs(Math.Clamp(normal.Data[at], 0f, 1f) - 0.5f));
            worst = MathF.Max(worst, MathF.Abs(Math.Clamp(normal.Data[at + 1], 0f, 1f) - 0.5f));
            worst = MathF.Max(worst, MathF.Abs(Math.Clamp(normal.Data[at + 2], 0f, 1f) - 1f));
        }
        return worst < (float)tolerance;
    }

    /// <summary>Whether a baked 8-bit RGB buffer is black enough to not be worth writing.</summary>
    /// <remarks>Threshold 4 tolerates DXT encoder noise. A vmat with g_flMetalness 0 bakes a pure-black envmask, and writing it costs disk for a runtime contribution of nothing.</remarks>
    public static bool IsEffectivelyBlack(ByteImage pixels, int threshold = 4)
    {
        var channels = pixels.Channels;
        for (var i = 0; i < pixels.Data.Length; i += channels)
            for (var c = 0; c < Math.Min(3, channels); c++)
                if (pixels.Data[i + c] >= threshold) return false;
        return true;
    }
}
