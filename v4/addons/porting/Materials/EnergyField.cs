namespace PortingKit.Addons.Porting;

/// <summary>One self-illumination pass of Half-Life: Alyx's <c>vr_energy_field.vfx</c>.</summary>
/// <param name="Brightness">g_flSelfIllumBrightness, in exposure stops.</param>
/// <param name="Tint">g_vSelfIllumTint as authored, in gamma space.</param>
/// <param name="Frequency">g_flSelfIllumFlowFrequency, a power of two that scales the phase.</param>
/// <param name="Speed">g_flSelfIllumFlowSpeed, in waveform cycles per second.</param>
/// <param name="DetailStrength">g_flSelfIllumFlowPhaseDetailStrength, the weight of the two detail phases.</param>
public sealed record EnergyFieldPass(PixelSource? Waveform, double Brightness, double OverallScale, double[] Tint, double Amount, double Frequency, double Speed,
    double CustomTimer, double DetailStrength)
{
    /// <summary>The linear emission colour: overall scale times two to the brightness times the linearised tint.</summary>
    public double[] Scaled => Tint.Select(component => OverallScale * Math.Pow(2.0, Brightness) * (component <= 0.04045 ? component / 12.92 : Math.Pow((component + 0.055) / 1.055, 2.4))).ToArray();
}

/// <summary>The authored inputs of a <c>vr_energy_field.vfx</c> material, the animated glow of Combine screens and fields.</summary>
/// <remarks>
/// <para>The shader's pixel program, decompiled from Half-Life: Alyx's Vulkan shader cache, computes for each pass</para>
/// <code>
/// detail = (B(uv * scale01 + offset01) - 0.5) * strength01 + (A(uv * scale02 + offset02) - 0.5) * strength02
/// phase  = 1 - lerp(1 - G(uv), distance(world, origin) / worldScale, worldWeight)
/// u      = speed * time + 2^frequency * (phase + detail * detailStrength)
/// glow   = tintScaled * (waveform(u) * amount + 1 - amount)
/// </code>
/// <para>where G, B and A are the phase and the two detail phases, and an RGB waveform is divided by three. Both passes add up,
/// are multiplied by the mask R, and the base colour adds colour times g_flBaseAlpha on top, unlit. F_TRANSLUCENT 3 blends the
/// result additively.</para>
/// </remarks>
public sealed record EnergyField
{
    public const string Shader = "vr_energy_field.vfx";

    /// <summary>F_TRANSLUCENT: 0 opaque, 1 translucent, 2 membrane, 3 additive.</summary>
    public int TranslucentMode { get; init; }
    public double BaseAlpha { get; init; }
    public bool RgbWaveform { get; init; }
    public bool CustomFlowTimer { get; init; }
    public bool PlayDirectly { get; init; }
    public PixelSource? Mask { get; init; }
    public PixelSource? Phase { get; init; }
    public PixelSource? Detail01 { get; init; }
    public PixelSource? Detail02 { get; init; }
    public (double U, double V) MaskScale { get; init; } = (1.0, 1.0);
    public (double U, double V) MaskOffset { get; init; }
    public (double U, double V) Detail01Scale { get; init; } = (1.0, 1.0);
    public (double U, double V) Detail01Offset { get; init; }
    public double Detail01Strength { get; init; } = 1.0;
    public (double U, double V) Detail02Scale { get; init; } = (1.0, 1.0);
    public (double U, double V) Detail02Offset { get; init; }
    public double Detail02Strength { get; init; } = 1.0;
    public double WorldSpaceFlowWeight { get; init; }
    public double SelfillumFresnel { get; init; }
    public double DissolveEdgeIntensity { get; init; }
    public required EnergyFieldPass Pass1 { get; init; }
    public required EnergyFieldPass Pass2 { get; init; }

    /// <summary>The DynamicParams expressions that replace parameters at run time, so their authored values are only the tools preview.</summary>
    public IReadOnlyDictionary<string, string> Expressions { get; init; } = new Dictionary<string, string>();

    public bool Additive => TranslucentMode == 3;

    /// <summary>Reads the shader's parameters with the defaults its feature file declares.</summary>
    public static EnergyField From(Func<string, string?> flag, Func<string, double?> scalar, Func<string, (double U, double V)?> pair, Func<string, double[]?> vec3,
        IReadOnlyDictionary<string, string> expressions)
    {
        EnergyFieldPass Pass(string suffix) => new(null, scalar("g_flSelfIllumBrightness" + suffix) ?? 0.0, scalar("g_flSelfIllumOverallScale" + suffix) ?? 1.0,
            vec3("g_vSelfIllumTint" + suffix) ?? [1.0, 1.0, 1.0], scalar("g_flSelfIllumFlowAmount" + suffix) ?? 0.0, scalar("g_flSelfIllumFlowFrequency" + suffix) ?? 1.0,
            scalar("g_flSelfIllumFlowSpeed" + suffix) ?? 0.0, scalar("g_flSelfIllumCustomFlowTimer" + suffix) ?? 0.0,
            scalar("g_flSelfIllumFlowPhaseDetailStrength" + suffix) ?? 1.0);
        return new EnergyField
        {
            TranslucentMode = int.TryParse(flag("F_TRANSLUCENT"), out var mode) ? mode : 0,
            BaseAlpha = scalar("g_flBaseAlpha") ?? 0.0,
            RgbWaveform = flag("F_RGB_WAVEFORM") == "1",
            CustomFlowTimer = flag("F_SELF_ILLUM_CUSTOM_FLOW_TIMER") == "1",
            PlayDirectly = flag("F_PLAY_DIRECTLY_AND_CLAMP_PASS_1") == "1",
            MaskScale = pair("g_vSelfIllumMaskUVScale") ?? (1.0, 1.0),
            MaskOffset = pair("g_vSelfIllumMaskUVOffset") ?? (0.0, 0.0),
            Detail01Scale = pair("g_vSelfIllumFlowPhaseDetail01UVScale") ?? (1.0, 1.0),
            Detail01Offset = pair("g_vSelfIllumFlowPhaseDetail01UVOffset") ?? (0.0, 0.0),
            Detail01Strength = scalar("g_flSelfIllumFlowPhaseDetail01Strength") ?? 1.0,
            Detail02Scale = pair("g_vSelfIllumFlowPhaseDetail02UVScale") ?? (1.0, 1.0),
            Detail02Offset = pair("g_vSelfIllumFlowPhaseDetail02UVOffset") ?? (0.0, 0.0),
            Detail02Strength = scalar("g_flSelfIllumFlowPhaseDetail02Strength") ?? 1.0,
            WorldSpaceFlowWeight = scalar("g_flWorldSpaceFlowWeight") ?? 0.0,
            SelfillumFresnel = scalar("g_flSelfIllumFresnel") ?? 0.0,
            DissolveEdgeIntensity = scalar("g_flDissolveEdgeIntensity") ?? 0.0,
            Pass1 = Pass(""),
            Pass2 = Pass("Pass2"),
            Expressions = expressions
        };
    }
}

/// <summary>The three textures and constants that carry an energy field through Source 1's EmissiveBlend pass.</summary>
/// <param name="Mask">$EmissiveBlendBaseTexture: the glow mask, sRGB-encoded because the pass decodes that sampler.</param>
/// <param name="Flow">$EmissiveBlendFlowTexture: each pixel's waveform coordinate in R. Written as I8, the pass samples it at
/// that coordinate in both U and V, which is harmless because every row of the emission texture is the same.</param>
/// <param name="Emission">$EmissiveBlendTexture: both passes' glow colour along the waveform, divided by <paramref name="Tint"/>.</param>
/// <param name="Tint">$EmissiveBlendTint, the brightest emission channel.</param>
/// <param name="Scroll">$EmissiveBlendScrollVector's U, in flow units per second.</param>
public sealed record EnergyFieldBake(ByteImage Mask, ByteImage Flow, ByteImage Emission, double Tint, double Scroll, List<string> Notes);

/// <summary>Bakes <see cref="EnergyField"/> materials for Source 1's EmissiveBlend pass.</summary>
/// <remarks>
/// <para>That pass draws <c>base(uv) * emission(flow(uv).xy + time * scroll) * tint</c> additively, with the base and emission
/// samplers decoding sRGB and the flow sampler linear. So the mask goes to the base texture, each pixel's waveform coordinate
/// goes to the flow texture, and the emission texture holds the whole glow colour as a function of that coordinate: the
/// scrolling pass's tinted waveform plus the other pass's colour, which Source 1 cannot scroll separately and so keeps at its
/// average over the waveform.</para>
/// <para>The coordinate covers more than one waveform cycle, and storing it wrapped would put a seam where it jumps from one
/// back to zero, which filtering smears into a visible line. Instead the flow holds the coordinate divided by the number of
/// cycles it spans, and the emission texture repeats the waveform that many times. The distance term of the phase is dropped:
/// it only shifts the waveform by a constant per placement in the world.</para>
/// </remarks>
public static class EnergyFieldBaker
{
    private const int MaxCycles = 8;

    /// <summary>Samples one channel with bilinear filtering, wrapping in both directions, as Source 2's flow sampler does.</summary>
    internal static double Sample(FloatImage image, double u, double v)
    {
        var x = u * image.Width - 0.5;
        var y = v * image.Height - 0.5;
        var x0 = (int)Math.Floor(x);
        var y0 = (int)Math.Floor(y);
        var fx = x - x0;
        var fy = y - y0;
        double At(int column, int row) => image[Wrap(row, image.Height), Wrap(column, image.Width), 0];
        return (At(x0, y0) * (1 - fx) + At(x0 + 1, y0) * fx) * (1 - fy) + (At(x0, y0 + 1) * (1 - fx) + At(x0 + 1, y0 + 1) * fx) * fy;
    }

    private static int Wrap(int index, int size) => ((index % size) + size) % size;

    /// <summary>A waveform's colour at a coordinate, filtered and wrapped along its first row; a single-channel waveform reads R only.</summary>
    private static double[] Waveform(FloatImage? waveform, bool rgb, double u)
    {
        if (waveform is null) return [1.0, 1.0, 1.0];
        var x = u * waveform.Width - 0.5;
        var x0 = (int)Math.Floor(x);
        var fx = x - x0;
        var colour = new double[3];
        for (var channel = 0; channel < 3; channel++)
        {
            var source = rgb ? channel : 0;
            colour[channel] = waveform[0, Wrap(x0, waveform.Width), source] * (1 - fx) + waveform[0, Wrap(x0 + 1, waveform.Width), source] * fx;
        }
        return colour;
    }

    /// <summary>One pass's glow at a waveform coordinate: its scaled tint times the waveform blended by its amount.</summary>
    private static double[] Glow(EnergyFieldPass pass, FloatImage? waveform, bool rgb, double u)
    {
        var scale = rgb ? 1.0 / 3.0 : 1.0;
        var wave = Waveform(waveform, rgb, u);
        var tint = pass.Scaled;
        return [.. Enumerable.Range(0, 3).Select(channel => tint[channel] * (wave[channel] * scale * pass.Amount + 1.0 - pass.Amount))];
    }

    /// <summary>A pass's glow averaged over a whole waveform cycle.</summary>
    private static double[] MeanGlow(EnergyFieldPass pass, FloatImage? waveform, bool rgb)
    {
        var samples = Math.Max(1, waveform?.Width ?? 1);
        var sum = new double[3];
        for (var index = 0; index < samples; index++)
        {
            var glow = Glow(pass, waveform, rgb, (index + 0.5) / samples);
            for (var channel = 0; channel < 3; channel++) sum[channel] += glow[channel] / samples;
        }
        return sum;
    }

    /// <summary>How far a pass's glow swings along its waveform: its brightest channel's range.</summary>
    private static double Swing(EnergyFieldPass pass, FloatImage? waveform, bool rgb)
    {
        if (waveform is null || pass.Amount == 0.0) return 0.0;
        var samples = Enumerable.Range(0, waveform.Width).Select(index => Glow(pass, waveform, rgb, (index + 0.5) / waveform.Width)).ToList();
        return Enumerable.Range(0, 3).Max(channel => samples.Max(glow => glow[channel]) - samples.Min(glow => glow[channel]));
    }

    private static FloatImage? Load(PixelSource? source, int clamp, bool rgba) =>
        source?.Image ?? (rgba ? Textures.LoadRgba(source?.Path) : Textures.LoadScalar(source?.Path, clamp));

    /// <summary>Bakes the mask, flow and emission textures at the mask's working resolution.</summary>
    public static EnergyFieldBake Bake(EnergyField field, int clamp)
    {
        var notes = new List<string>();
        field = AtRuntime(field, notes);
        var mask = Load(field.Mask, clamp, false) ?? throw new MaterialError("The energy field has no glow mask");
        var phase = Load(field.Phase, clamp, false);
        var detail01 = Load(field.Detail01, clamp, false);
        var detail02 = Load(field.Detail02, clamp, false);
        var waves = new[] { Load(field.Pass1.Waveform, 0, true), Load(field.Pass2.Waveform, 0, true) };
        var passes = new[] { field.Pass1, field.Pass2 };
        var swings = new[] { Swing(passes[0], waves[0], field.RgbWaveform), Swing(passes[1], waves[1], field.RgbWaveform) };
        var primary = swings[1] > swings[0] ? 1 : 0;
        var pass = passes[primary];
        var waveform = waves[primary];
        var other = MeanGlow(passes[1 - primary], waves[1 - primary], field.RgbWaveform);
        if (swings[1 - primary] > 0.0)
            notes.Add($"Energy field pass {2 - primary} glows at its average over its waveform: Source 1's emissive pass scrolls only one waveform");
        if (field.WorldSpaceFlowWeight != 0.0)
            notes.Add("Energy field world-space phase is dropped; it only shifts the waveform by a constant for each placement");
        if (field.SelfillumFresnel != 0.0) notes.Add("Energy field glow Fresnel has no Source 1 equivalent and is left out");
        if (field.DissolveEdgeIntensity != 0.0) notes.Add("Energy field dissolve edge has no Source 1 equivalent and is left out");
        if (field.PlayDirectly) notes.Add("F_PLAY_DIRECTLY_AND_CLAMP_PASS_1 is ported as a looping waveform");
        var frequency = Math.Pow(2.0, pass.Frequency);
        var timer = pass.Speed * (field.CustomFlowTimer ? pass.CustomTimer : 0.0);
        int height = mask.Height, width = mask.Width;
        var coordinates = new double[height * width];
        var weights = new double[height * width];
        var (low, high) = (double.MaxValue, double.MinValue);
        for (var row = 0; row < height; row++)
            for (var column = 0; column < width; column++)
            {
                var u = (column + 0.5) / width;
                var v = (row + 0.5) / height;
                var index = row * width + column;
                weights[index] = Math.Clamp(Sample(mask, u * field.MaskScale.U + field.MaskOffset.U, v * field.MaskScale.V + field.MaskOffset.V), 0.0, 1.0);
                var g = phase is null ? 1.0 : Sample(phase, u, v);
                var b = detail01 is null ? 1.0 : Sample(detail01, u * field.Detail01Scale.U + field.Detail01Offset.U, v * field.Detail01Scale.V + field.Detail01Offset.V);
                var a = detail02 is null ? 1.0 : Sample(detail02, u * field.Detail02Scale.U + field.Detail02Offset.U, v * field.Detail02Scale.V + field.Detail02Offset.V);
                var detail = (b - 0.5) * field.Detail01Strength + (a - 0.5) * field.Detail02Strength;
                var coordinate = timer + frequency * (1.0 - (1.0 - field.WorldSpaceFlowWeight) * (1.0 - g) + detail * pass.DetailStrength);
                coordinates[index] = coordinate;
                if (weights[index] <= 0.0) continue;
                low = Math.Min(low, coordinate);
                high = Math.Max(high, coordinate);
            }
        if (low > high) (low, high) = (0.0, 0.0);
        var texels = Math.Max(1, waveform?.Width ?? 1);
        var start = Math.Floor(low * texels) / texels;
        var cycles = Math.Max(1, (int)Math.Ceiling(high - start - 1e-9));
        if (cycles > MaxCycles)
        {
            notes.Add($"Energy field phase spans {cycles} waveform cycles; it wraps every {MaxCycles}, which leaves a seam where it does");
            cycles = MaxCycles;
        }
        var maskOut = new FloatImage(height, width, 4);
        var flow = new FloatImage(height, width, 4);
        for (var index = 0; index < height * width; index++)
        {
            var stored = (coordinates[index] - start) / cycles;
            flow.Data[index * 4] = (float)(stored - Math.Floor(stored));
            flow.Data[index * 4 + 1] = 0.5f;
            flow.Data[index * 4 + 3] = 1f;
            for (var channel = 0; channel < 3; channel++) maskOut.Data[index * 4 + channel] = (float)weights[index];
            maskOut.Data[index * 4 + 3] = 1f;
        }
        var emissionWidth = texels * cycles;
        var emission = new FloatImage(4, emissionWidth, 4);
        var colours = new double[emissionWidth][];
        for (var column = 0; column < emissionWidth; column++)
        {
            var glow = Glow(pass, waveform, field.RgbWaveform, start + (column + 0.5) / texels);
            colours[column] = [.. Enumerable.Range(0, 3).Select(channel => glow[channel] + other[channel])];
        }
        var peak = colours.SelectMany(colour => colour).DefaultIfEmpty(0.0).Max();
        var tint = peak > 0.0 ? peak : 1.0;
        for (var row = 0; row < 4; row++)
            for (var column = 0; column < emissionWidth; column++)
            {
                var at = (row * emissionWidth + column) * 4;
                for (var channel = 0; channel < 3; channel++) emission.Data[at + channel] = (float)Math.Max(0.0, colours[column][channel] / tint);
                emission.Data[at + 3] = 1f;
            }
        SrgbRgb(maskOut);
        SrgbRgb(emission);
        var rate = pass.Speed;
        if (rate == 0.0 && !field.CustomFlowTimer && DetailRate(field, primary == 0 ? "" : "Pass2", frequency, mask, detail01, detail02) is var (measured, moving) && moving)
        {
            rate = measured;
            notes.Add($"Energy field detail phases sway back and forth in Source 2; the port scrolls the waveform at their average rate, {Fmt.G(Math.Round(rate, 4))} cycles per second");
        }
        var scroll = field.CustomFlowTimer ? 0.0 : rate / cycles;
        return new EnergyFieldBake(Rounded(maskOut), Rounded(flow), Rounded(emission), tint, scroll, notes);
    }

    private const double Span = 120.0;
    private const int Steps = 4096;
    private const int MotionSteps = 256;
    private const int MotionGrid = 96;
    private const double MotionDelta = 1.0 / 120.0;

    private static DynamicExpression? Expression(EnergyField field, string key) =>
        field.Expressions.TryGetValue(key, out var text) ? DynamicExpression.TryParse(text) : null;

    /// <summary>Replaces each scalar a DynamicParams expression drives with its average over two minutes of play.</summary>
    /// <remarks>Brightness and frequency are exponents, so their powers of two are averaged, which is what the glow averages to.
    /// An expression the reader cannot follow keeps the authored value, and the report says so.</remarks>
    private static EnergyField AtRuntime(EnergyField field, List<string> notes)
    {
        var applied = new List<string>();
        var failed = new List<string>();
        double Mean(string key, double authored, bool exponent = false)
        {
            if (!field.Expressions.ContainsKey(key)) return authored;
            if (Expression(field, key) is not { } expression)
            {
                failed.Add(key);
                return authored;
            }
            var random = new Random(1);
            var sum = 0.0;
            for (var step = 0; step < Steps; step++)
            {
                var value = expression.Evaluate((step + 0.5) * Span / Steps, random)[0];
                sum += exponent ? Math.Pow(2.0, value) : value;
            }
            var mean = exponent ? Math.Log2(sum / Steps) : sum / Steps;
            if (!double.IsFinite(mean))
            {
                failed.Add(key);
                return authored;
            }
            applied.Add(key);
            return mean;
        }
        EnergyFieldPass Pass(EnergyFieldPass pass, string suffix) => pass with
        {
            Brightness = Mean("g_flSelfIllumBrightness" + suffix, pass.Brightness, true),
            OverallScale = Mean("g_flSelfIllumOverallScale" + suffix, pass.OverallScale),
            Amount = Mean("g_flSelfIllumFlowAmount" + suffix, pass.Amount),
            Frequency = Mean("g_flSelfIllumFlowFrequency" + suffix, pass.Frequency, true),
            Speed = Mean("g_flSelfIllumFlowSpeed" + suffix, pass.Speed),
            DetailStrength = Mean("g_flSelfIllumFlowPhaseDetailStrength" + suffix, pass.DetailStrength)
        };
        var result = field with
        {
            Pass1 = Pass(field.Pass1, ""), Pass2 = Pass(field.Pass2, "Pass2"),
            Detail01Strength = Mean("g_flSelfIllumFlowPhaseDetail01Strength", field.Detail01Strength),
            Detail02Strength = Mean("g_flSelfIllumFlowPhaseDetail02Strength", field.Detail02Strength),
            BaseAlpha = Mean("g_flBaseAlpha", field.BaseAlpha)
        };
        if (applied.Count > 0) notes.Add($"Energy field {string.Join(", ", applied)} follow their DynamicParams expressions, averaged over time");
        if (failed.Count > 0) notes.Add($"Energy field {string.Join(", ", failed)} keep their authored values; their DynamicParams expressions use something the port cannot evaluate");
        return result;
    }

    /// <summary>How fast the waveform coordinate moves on average when DynamicParams animate the detail phases, in cycles per second.</summary>
    /// <remarks>Alyx's screens leave the flow speed at zero and slide the two detail phases back and forth instead. Source 1 can
    /// only scroll the waveform at a constant rate, so the port measures the mean absolute rate of change of each glowing pixel's
    /// coordinate over two minutes and scrolls at that.</remarks>
    private static (double Rate, bool Moving) DetailRate(EnergyField field, string suffix, double frequency, FloatImage mask, FloatImage? detail01, FloatImage? detail02)
    {
        var offset01 = Expression(field, "g_vSelfIllumFlowPhaseDetail01UVOffset");
        var offset02 = Expression(field, "g_vSelfIllumFlowPhaseDetail02UVOffset");
        var strength01 = Expression(field, "g_flSelfIllumFlowPhaseDetail01Strength");
        var strength02 = Expression(field, "g_flSelfIllumFlowPhaseDetail02Strength");
        var strength = Expression(field, "g_flSelfIllumFlowPhaseDetailStrength" + suffix);
        if (offset01 is null && offset02 is null && strength01 is null && strength02 is null && strength is null) return (0.0, false);
        var pixels = new List<(double U, double V)>();
        for (var row = 0; row < MotionGrid; row++)
            for (var column = 0; column < MotionGrid; column++)
            {
                var (u, v) = ((column + 0.5) / MotionGrid, (row + 0.5) / MotionGrid);
                if (Sample(mask, u * field.MaskScale.U + field.MaskOffset.U, v * field.MaskScale.V + field.MaskOffset.V) > 0.0) pixels.Add((u, v));
            }
        if (pixels.Count == 0) return (0.0, false);
        (double U, double V) Offset(DynamicExpression? expression, (double U, double V) authored, double time, Random random) =>
            expression?.Evaluate(time, random) is { Length: >= 2 } value ? (value[0], value[1]) : authored;
        double Scalar(DynamicExpression? expression, double authored, double time, Random random) =>
            expression?.Evaluate(time, random) is [var value, ..] ? value : authored;
        double[] Coordinates(double time, int seed)
        {
            var random = new Random(seed);
            var o1 = Offset(offset01, field.Detail01Offset, time, random);
            var o2 = Offset(offset02, field.Detail02Offset, time, random);
            var s1 = Scalar(strength01, field.Detail01Strength, time, random);
            var s2 = Scalar(strength02, field.Detail02Strength, time, random);
            var weight = Scalar(strength, suffix.Length == 0 ? field.Pass1.DetailStrength : field.Pass2.DetailStrength, time, random);
            return [.. pixels.Select(pixel =>
            {
                var b = detail01 is null ? 1.0 : Sample(detail01, pixel.U * field.Detail01Scale.U + o1.U, pixel.V * field.Detail01Scale.V + o1.V);
                var a = detail02 is null ? 1.0 : Sample(detail02, pixel.U * field.Detail02Scale.U + o2.U, pixel.V * field.Detail02Scale.V + o2.V);
                return frequency * weight * ((b - 0.5) * s1 + (a - 0.5) * s2);
            })];
        }
        var total = 0.0;
        for (var step = 0; step < MotionSteps; step++)
        {
            var time = (step + 0.5) * Span / MotionSteps;
            var before = Coordinates(time, step);
            var after = Coordinates(time + MotionDelta, step);
            for (var index = 0; index < before.Length; index++) total += Math.Abs(after[index] - before[index]) / MotionDelta;
        }
        var rate = total / (MotionSteps * pixels.Count);
        return double.IsFinite(rate) ? (rate, true) : (0.0, false);
    }

    /// <summary>Quantises to 8 bits by rounding, so a stored waveform coordinate carries no half-step bias.</summary>
    private static ByteImage Rounded(FloatImage image)
    {
        var output = new ByteImage(image.Height, image.Width, image.Channels);
        for (var i = 0; i < output.Data.Length; i++) output.Data[i] = (byte)Math.Round(Math.Clamp(image.Data[i], 0f, 1f) * 255f);
        return output;
    }

    /// <summary>Encodes an RGBA image's colour channels as sRGB, in place, leaving alpha linear.</summary>
    private static void SrgbRgb(FloatImage image)
    {
        var rgb = new float[image.Height * image.Width * 3];
        for (var i = 0; i < image.Height * image.Width; i++)
            for (var channel = 0; channel < 3; channel++) rgb[i * 3 + channel] = image.Data[i * 4 + channel];
        Textures.LinearToSrgb(rgb);
        for (var i = 0; i < image.Height * image.Width; i++)
            for (var channel = 0; channel < 3; channel++) image.Data[i * 4 + channel] = rgb[i * 3 + channel];
    }
}
