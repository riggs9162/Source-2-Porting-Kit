namespace PortingKit.Addons.Porting;

/// <summary>The authored inputs of a <c>vr_monitor.vfx</c> material, Half-Life: Alyx's CRT screen.</summary>
/// <remarks>
/// <para>The shader's pixel program, decompiled from Half-Life: Alyx's Vulkan shader cache, is opaque and unlit:</para>
/// <code>
/// screen = colour(uv * scale + offset, jittered per channel)
///        * scanlines.G(uv + scanlineOffset) * tint * 2^tintScale * vignette.G(uv)
///        * (filmGrain.G(uv + time * (19.2, 7.1)) * grainStrength * contrast.G(time, 0) + 0.5)
///        + reflectionStrength * specularDirt.G * fresnel * cubemap
/// </code>
/// <para>The colour is a movie in game when the material binds one through DynamicParams; the authored colour texture is the
/// still frame shown otherwise.</para>
/// </remarks>
public sealed record MonitorScreen
{
    public const string Shader = "vr_monitor.vfx";

    public PixelSource? Scanlines { get; init; }
    public PixelSource? Vignette { get; init; }
    public PixelSource? FilmGrain { get; init; }
    public PixelSource? Contrast { get; init; }

    /// <summary>g_vColorTint as authored, in gamma space.</summary>
    public double[] Tint { get; init; } = [1.0, 1.0, 1.0];

    /// <summary>g_flTintScale, in exposure stops.</summary>
    public double TintScale { get; init; } = 1.0;
    public double FilmGrainStrength { get; init; } = 0.5;
    public (double U, double V) ScanlineOffset { get; init; }
    public double ReflectionStrength { get; init; } = 10.0;
    public bool Movie { get; init; }

    /// <summary>The linear colour multiplier: the linearised tint times two to the tint scale.</summary>
    public double[] Scaled => Tint.Select(component => Math.Pow(2.0, TintScale) * (component <= 0.04045 ? component / 12.92 : Math.Pow((component + 0.055) / 1.055, 2.4))).ToArray();
}

/// <summary>Bakes a <see cref="MonitorScreen"/> into the colour of an opaque UnlitGeneric screen.</summary>
/// <remarks>Source 1 has no CRT shader, so the still parts of the picture are baked: scanlines, vignette, tint and the film
/// grain at its average brightness. The per-channel jitter, VSYNC roll and moving grain are animation Source 1 cannot draw,
/// and a colour brighter than white clips, as an LDR screen does.</remarks>
public static class MonitorScreenBaker
{
    private static FloatImage? Load(PixelSource? source, int clamp) => source?.Image ?? Textures.LoadScalar(source?.Path, clamp);

    /// <summary>The mean of an image's first channel, or the fallback when it is absent.</summary>
    private static double Mean(FloatImage? image, double fallback, bool firstRow = false)
    {
        if (image is null) return fallback;
        var count = firstRow ? image.Width : image.Height * image.Width;
        var sum = 0.0;
        for (var index = 0; index < count; index++) sum += image.Data[index * image.Channels];
        return sum / count;
    }

    /// <summary>Multiplies the screen's still factors into an sRGB colour texture, in linear light, and makes it opaque.</summary>
    public static ByteImage Bake(ByteImage colour, MonitorScreen screen, int clamp, List<string> notes)
    {
        var scanlines = Load(screen.Scanlines, clamp);
        var vignette = Load(screen.Vignette, clamp);
        var grain = Mean(Load(screen.FilmGrain, clamp), 0.5) * screen.FilmGrainStrength * Mean(Load(screen.Contrast, 0), 0.5, firstRow: true) + 0.5;
        var tint = screen.Scaled;
        int height = colour.Height, width = colour.Width;
        var linear = new float[height * width * 3];
        for (var row = 0; row < height; row++)
            for (var column = 0; column < width; column++)
            {
                var u = (column + 0.5) / width;
                var v = (row + 0.5) / height;
                var scan = scanlines is null ? 0.5 : EnergyFieldBaker.Sample(scanlines, u + screen.ScanlineOffset.U, v + screen.ScanlineOffset.V);
                var edge = vignette is null ? 1.0 : Math.Clamp(EnergyFieldBaker.Sample(vignette, u, v), 0.0, 1.0);
                var factor = scan * edge * grain;
                var at = (row * width + column) * colour.Channels;
                for (var channel = 0; channel < 3; channel++)
                {
                    var value = colour.Data[at + channel] / 255f;
                    var decoded = value > 0.04045f ? MathF.Pow((value + 0.055f) / 1.055f, 2.4f) : value / 12.92f;
                    linear[(row * width + column) * 3 + channel] = (float)Math.Clamp(decoded * factor * tint[channel], 0.0, 1.0);
                }
            }
        Textures.LinearToSrgb(linear);
        var output = new ByteImage(height, width, 4);
        for (var index = 0; index < height * width; index++)
        {
            for (var channel = 0; channel < 3; channel++) output.Data[index * 4 + channel] = (byte)Math.Round(linear[index * 3 + channel] * 255f);
            output.Data[index * 4 + 3] = 255;
        }
        notes.Add("Source 2 monitor screen: scanlines, vignette, tint and average film grain are baked into an unlit colour; its colour jitter, VSYNC roll and moving grain are not drawn");
        if (screen.Movie) notes.Add("Source 2 monitor screen plays a movie in game; the port shows the material's still colour texture");
        if (screen.ReflectionStrength > 0.0) notes.Add("Source 2 monitor screen glass reflection has no unlit Source 1 equivalent and is left out");
        return output;
    }
}
