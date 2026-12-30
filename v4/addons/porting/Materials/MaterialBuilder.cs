namespace PortingKit.Addons.Porting;

/// <summary>A material could not be built: missing inputs, bad data or an encode failure.</summary>
public sealed class MaterialError(string message) : Exception(message);

/// <summary>A role's pixels: a file to decode, or an already-decoded image.</summary>
public sealed class PixelSource
{
    public string? Path { get; private init; }
    public FloatImage? Image { get; private init; }

    public static implicit operator PixelSource?(string? path) => path is null ? null : new PixelSource { Path = path };
    public static implicit operator PixelSource?(FloatImage? image) => image is null ? null : new PixelSource { Image = image };
}

/// <summary>Where each role's pixels come from, and the vmat scalars that go with them.</summary>
/// <remarks>
/// A role can be a file path, an in-memory image, a uniform constant or absent. In-memory images are how a packed ORM map reaches the
/// builder, split without writing temporary PNGs. Constants exist because Source 2 vmats write <c>"TextureColor" "[1 1 1 0]"</c> when
/// the artist used a solid colour. Pixels always win over constants for the same role.
/// </remarks>
public sealed class MaterialSource
{
    public PixelSource? Color { get; init; }
    public PixelSource? Normal { get; init; }
    public PixelSource? Ao { get; init; }
    public PixelSource? Roughness { get; init; }
    public PixelSource? Metallic { get; init; }
    public PixelSource? Translucency { get; init; }
    public PixelSource? Selfillum { get; init; }
    public PixelSource? Tintmask { get; init; }
    public PixelSource? Heightmap { get; init; }

    /// <summary>g_flSelfIllumAlbedoFactor: how much the albedo colours the glow, from 0 to 1.</summary>
    public double? SelfillumAlbedoFactor { get; init; }

    /// <summary>g_flOpacityScale, multiplied into the translucency.</summary>
    public double? OpacityScale { get; init; }

    /// <summary>g_flAntiAliasedEdgeStrength: how hard an alpha-tested cutout is, from 0 (the raw alpha) to 1 (a sharp cut at the
    /// reference, Source 2's default).</summary>
    public double? AntiAliasedEdgeStrength { get; init; }

    /// <summary>The tiling detail texture, present only when the material turns its detail feature on.</summary>
    public PixelSource? Detail { get; init; }
    public double[]? ColorConstant { get; init; }
    public double[]? NormalConstant { get; init; }
    public double[]? AoConstant { get; init; }
    public double[]? TranslucencyConstant { get; init; }
    public double[]? SelfillumConstant { get; init; }
    public double? RoughnessConstant { get; init; }
    public double? MetallicConstant { get; init; }
    public double[]? SelfillumTint { get; init; }
    public double? SelfillumBrightness { get; init; }
    public PixelSource? SelfillumFlowPhase { get; init; }
    public PixelSource? SelfillumFlowWaveform { get; init; }
    public double? SelfillumFlowAmount { get; init; }
    public double? SelfillumFlowSpeed { get; init; }
    public double? SelfillumFlowFrequency { get; init; }
    public double? SelfillumOverallScale { get; init; }
    public double[]? GlassTint { get; init; }
    public double? GlassMaxOpacity { get; init; }
    public double? GlassFresnelExponent { get; init; }

    /// <summary>Source 2 g_flModelTintAmount, which scales the tint mask before baking.</summary>
    public double? ModelTintAmount { get; init; }

    public double[]? ColorTint { get; init; }

    /// <summary>The animated glow of a <c>vr_energy_field.vfx</c> material, which replaces the generic self-illumination flow.</summary>
    public EnergyField? EnergyField { get; init; }

    /// <summary>The CRT picture of a <c>vr_monitor.vfx</c> material, baked into its colour.</summary>
    public MonitorScreen? Monitor { get; init; }

    /// <summary>Whether a role has any signal at all, a path or a constant.</summary>
    public bool Has(string role) => role switch
    {
        "color" => Color is not null || ColorConstant is not null,
        "normal" => Normal is not null || NormalConstant is not null,
        "ao" => Ao is not null || AoConstant is not null,
        "roughness" => Roughness is not null || RoughnessConstant is not null,
        "metallic" => Metallic is not null || MetallicConstant is not null,
        "translucency" => Translucency is not null || TranslucencyConstant is not null,
        "selfillum" => Selfillum is not null || SelfillumConstant is not null,
        "tintmask" => Tintmask is not null,
        "heightmap" => Heightmap is not null,
        "selfillum_flow_phase" => SelfillumFlowPhase is not null,
        "selfillum_flow_waveform" => SelfillumFlowWaveform is not null,
        _ => false
    };
}

/// <summary>How a normal map, and the Phong mask beside it, is stored on disk.</summary>
public enum NormalStorage
{
    /// <summary>DXT at full size. The smallest, but highlights and reflections break into square blocks.</summary>
    Compressed,

    /// <summary>Uncompressed at half size, down to 512. Takes the same space as <see cref="Compressed"/> at full size.</summary>
    Half,

    /// <summary>Uncompressed at full size, four times the space.</summary>
    Full
}

/// <summary>Everything that changes what a build produces.</summary>
public sealed class MaterialOptions
{
    /// <summary>fake uses stock shaders with PBR faked through Phong and a cubemap; exo targets the ExoPBR screenspace shader.</summary>
    public string Mode { get; set; } = "fake";

    public bool GenerateVtf { get; set; } = true;
    public bool GenerateVmt { get; set; } = true;
    public bool GenerateMipmaps { get; set; } = true;
    public VtfFormat TextureFormat { get; set; } = VtfFormat.DXT5;

    /// <summary>Caps the working resolution before any maths runs. Zero keeps native size; a negative cap divides it (see <see cref="TextureSize"/>).</summary>
    public int ClampSize { get; set; }

    /// <summary>Per-output caps keyed color, normal, phong, envmask and selfillum; zero or absent is uncapped.</summary>
    public Dictionary<string, int> OutputClamps { get; set; } = [];

    /// <summary>Fills a missing normal with a flat tangent normal instead of failing.</summary>
    public bool SynthesizeMissingMaps { get; set; }

    public string Branch { get; set; } = "gmod";
    public string Shader { get; set; } = "VertexLitGeneric";
    public string Envmap { get; set; } = "env_cubemap";
    public string Surfaceprop { get; set; } = "";
    public double AoStrength { get; set; } = 0.7;
    public double AoBokehStrength { get; set; } = 0.35;

    /// <summary>How much AO to take back where the glow mask marks the surface as emissive; one removes it there entirely.</summary>
    public double EmissiveAoRelief { get; set; } = 1.0;

    public double MetalDiffuseSuppression { get; set; } = MaterialDefaults.MetalDiffuseSuppression;
    public double EnvmaskGamma { get; set; } = 1.5;

    /// <summary>Scales the Phong and cubemap mask; one is the physically derived level, zero turns Phong off.</summary>
    public double PhongStrength { get; set; } = 1.0;

    /// <summary>The longest edge Hammer, vbsp and hotspots should see on a brush texture. Zero uses its real size.</summary>
    /// <remarks><para>A brush face stores its scale and shifts in texture pixels, and Hammer++, vbsp and the game all divide them by the size
    /// of $basetexture, so a larger texture stretches every face built against the smaller one.</para>
    /// <para>$basetexture therefore stays the full-size colour, and $basetexturetransform repeats it as many times as it is larger, with its
    /// centre at the origin so the shifts scale with it. A face's texture coordinates are then exactly those of the smaller texture,
    /// whatever its scale and shifts, in Hammer's 3D view and in the game alike. $bumptransform and $envmapmasktransform repeat the
    /// other maps to match; a detail layer already follows the base transform. Hotspot rectangles are drawn at the smaller size, since
    /// Hammer++ fits faces in pixels of the loaded texture before the transform repeats them.</para>
    /// <para>A decal is sized by its texture rather than by a face, so it gets $decalscale instead of a transform.</para></remarks>
    public int ToolSize { get; set; }

    /// <summary>Also writes the colour at <see cref="ToolSize"/> as <c>_tool.vtf</c>, for a blend whose shader cannot take a texture transform.</summary>
    public bool WriteToolCopy { get; set; }

    /// <summary>The hotspot sheet to write beside a brush material as <c>&lt;name&gt;.rect</c>, linked by <c>%rectanglemap</c>.</summary>
    /// <remarks>It is converted at <see cref="MaterialResult.MappingWidth"/> by <see cref="MaterialResult.MappingHeight"/>. Decals and
    /// model shaders never get one, since only brush faces are fitted to hotspots.</remarks>
    public HotspotSheet? Hotspot { get; set; }

    /// <summary>How the normal map is stored.</summary>
    /// <remarks>DXT gives each 4x4 block two 5:6:5 colours, so a nearly flat normal moves in coarse steps, and a reflection turns twice as
    /// far as the normal that drives it. On a smooth tile the cubemap therefore jumps at every block edge and breaks into hard squares,
    /// and a lower resolution only makes the squares bigger. Uncompressed normals stay smooth at any size, so half size is the
    /// better use of the same disk space on a flat surface.</remarks>
    public NormalStorage NormalStorage { get; set; } = NormalStorage.Compressed;

    /// <summary>How many times every map repeats inside its texture, for a blend layer that tiles faster than the layer it blends with.</summary>
    public (int Across, int Down) Repeat { get; set; } = (1, 1);

    /// <summary>The longest edge a repeated texture may grow to.</summary>
    public int RepeatEdge { get; set; }

    /// <summary>Ship a normal map at all. Off drops $bumpmap and $phong with it.</summary>
    /// <remarks>That is the combination a prop_static needs: every branch before the CS:GO engine throws away VRAD's baked per-vertex lighting on a model whose material carries $bumpmap, $normalmap or $phong, and lights it from a single point instead.</remarks>
    public bool EmitNormal { get; set; } = true;

    /// <summary>Bakes fixed normal relief into the base colour when normal output is off.</summary>
    public bool BakeNormalDetail { get; set; }

    public double NormalDetailStrength { get; set; } = 0.25;

    /// <summary>Green-channel handling: auto, flip or keep. Source 2 authors normals the other way up from Source 1, so the default flips.</summary>
    public string NormalGreen { get; set; } = "auto";

    public bool Translucent { get; set; }
    public bool Alphatest { get; set; }

    /// <summary>The authored cutout threshold written as $alphatestreference, and kept by the colour map's mips.</summary>
    public double AlphatestReference { get; set; } = 0.5;

    /// <summary>Draws both sides of every face, $nocull 1.</summary>
    public bool TwoSided { get; set; }

    /// <summary>Wraps diffuse light round the surface, $halflambert 1.</summary>
    public bool HalfLambert { get; set; }

    /// <summary>How many times every map repeats across the model's UVs, from Source 2's texture-coordinate scale.</summary>
    public (double U, double V) TexCoordScale { get; set; } = (1.0, 1.0);

    /// <summary>The texture-coordinate offset added after the scale.</summary>
    public (double U, double V) TexCoordOffset { get; set; }

    /// <summary>Texture repeats per second the maps scroll by.</summary>
    public (double U, double V) TexCoordScroll { get; set; }

    /// <summary>Source 2's F_DETAIL_TEXTURE value: 0 none, 1 mod2x, 2 overlay, 3 normals, 4 overlay and normals.</summary>
    public int DetailMode { get; set; }

    /// <summary>How many times the detail texture repeats across the model's UVs.</summary>
    public (double U, double V) DetailScale { get; set; } = (1.0, 1.0);

    /// <summary>The detail texture-coordinate offset.</summary>
    public (double U, double V) DetailOffset { get; set; }

    /// <summary>The detail texture's rotation in degrees.</summary>
    public double DetailRotation { get; set; }

    /// <summary>How strongly the detail texture blends in, from 0 to 1.</summary>
    public double DetailBlendFactor { get; set; } = 1.0;

    /// <summary>F_UNLIT: the surface ignores lighting. The shader is UnlitGeneric and any glow is added into the colour.
    /// Additive glowing materials are ported this way too, because Source 1's emissive pass ignores the colour's alpha and
    /// would light the whole card instead of only its translucent shape.</summary>
    public bool Unlit { get; set; }

    /// <summary>Adds the surface's colour to what is behind it, $additive 1.</summary>
    public bool Additive { get; set; }

    /// <summary>Wind animation written as $treesway. A material that sways ships no $bumpmap, because tree sway does not move bumped lighting.</summary>
    public FoliageSway? Sway { get; set; }

    public bool Tintable { get; set; }
    public bool Decal { get; set; }

    /// <summary>World units per texture pixel for a decal, from the shipped width of its colour texture. Null leaves the engine's own scale.</summary>
    public Func<int, double>? DecalScale { get; set; }

    public string GlowMode { get; set; } = "emissiveblend";
    public double EmissionScale { get; set; }
    public double ParallaxScale { get; set; }
    public bool AlphaBlend { get; set; }

    public bool Transparent => Translucent || Alphatest;

    /// <summary>Whether a missing normal map should fail this build.</summary>
    /// <remarks>Exo PBR always does, its shader reads one. Fake PBR only does when shipping a $bumpmap; the optional relief bake uses an authored normal when present without requiring one.</remarks>
    public bool WantsNormal => Mode != "fake" || EmitNormal;
}

/// <summary>What a build produced, and what it decided not to produce.</summary>
public sealed class MaterialResult(string name, string materialPath, string outputDir)
{
    public string Name { get; } = name;
    public string MaterialPath { get; } = materialPath;
    public string OutputDir { get; } = outputDir;
    public int Width { get; set; }
    public int Height { get; set; }
    public List<string> Written { get; } = [];
    public VmtResult? Vmt { get; set; }
    public MaterialStats? Stats { get; set; }

    /// <summary>The material path of the colour copy at the Hammer size, when one was written.</summary>
    public string? ToolTexture { get; set; }

    /// <summary>The texture size Hammer, vbsp and hotspot rectangles measure this material in: the Hammer size when
    /// $basetexturetransform repeats a larger colour, otherwise the colour's own size.</summary>
    public int MappingWidth { get; set; }

    /// <summary>See <see cref="MappingWidth"/>.</summary>
    public int MappingHeight { get; set; }

    /// <summary>The Hammer++ sheet written beside the VMT, when one was.</summary>
    public string? RectangleFile { get; set; }

    /// <summary>Outputs deliberately skipped, with the reason shown in the log.</summary>
    public List<(string Name, string Reason)> Dropped { get; } = [];

    public List<string> Notes { get; } = [];

    /// <summary>Files still being written, in the order they were started, or null while every write finishes before the next begins.</summary>
    internal List<(string Target, Task Work)>? Pending { get; set; }

    public IEnumerable<string> VtfFiles => Written.Where(path => path.EndsWith(".vtf", StringComparison.OrdinalIgnoreCase));
    public string? VmtFile => Written.FirstOrDefault(path => path.EndsWith(".vmt", StringComparison.OrdinalIgnoreCase));

    public string Summary()
    {
        var parts = new List<string> { $"{VtfFiles.Count()} VTF" };
        if (VmtFile is not null) parts.Add("VMT");
        if (Width > 0) parts.Add($"{Width}x{Height}");
        return string.Join(", ", parts);
    }
}

/// <summary>Decoded inputs at one shared working resolution.</summary>
public sealed record LoadedMaps(FloatImage Color, FloatImage Normal, int Width, int Height, FloatImage? Ao, FloatImage? Roughness, FloatImage? Metallic,
    FloatImage? Translucency, FloatImage? Selfillum, FloatImage? Tintmask, FloatImage? Heightmap);

/// <summary>How to turn a built Fake PBR material back into editable PBR maps.</summary>
public sealed class ExtractOptions
{
    public double MetalDiffuseSuppression { get; set; } = MaterialDefaults.MetalDiffuseSuppression;

    /// <summary>Undoes the metal darkening in the basetexture.</summary>
    public bool RecoverAlbedo { get; set; } = true;

    /// <summary>Flips the normal's green channel back. The converter flips Source 2 to Source 1, so an extract must flip back or a round trip leaves every surface inverted.</summary>
    public bool InvertGreen { get; set; } = true;

    /// <summary>Writes an opacity map when the basetexture alpha is not fully opaque.</summary>
    public bool WriteOpacity { get; set; } = true;

    public int ClampSize { get; set; }
    public bool Overwrite { get; set; }
}

/// <summary>Builds one Source 1 material from a set of PBR maps: the engine every material tool drives.</summary>
/// <remarks>
/// Nothing is emitted speculatively. A material whose source has no roughness or metallic gets no Phong block and no <c>_phong.vtf</c>;
/// a flat normal gets no bumpmap; a mask that bakes to pure black is dropped along with the VMT parameter that would have referenced
/// it. Inventing a flat default fakes a response the source never asked for, and costs disk to do it.
/// </remarks>
public static class MaterialBuilder
{
    /// <summary>Output keys that accept an individual resolution cap.</summary>
    public static readonly string[] OutputKeys = ["color", "normal", "phong", "envmask", "selfillum"];

    /// <summary>The size <see cref="NormalStorage.Half"/> stops at. Below it, grooves and rivets start to lose their shape.</summary>
    private const int SmallestHalvedNormal = 512;

    /// <summary>The longest-edge cap to decode at, from the tool cap and the output caps.</summary>
    /// <remarks>
    /// Everything computed is downscaled to its own output cap just before encoding, so running the maths above the largest cap buys
    /// nothing and costs the square of the ratio in memory and time. Returns zero when overrides are off, or when any emitted output is
    /// individually uncapped. Predicting the emit flags from input presence is safe: a path that later fails only makes the cap more generous.
    /// </remarks>
    private static int WorkingCap(MaterialSource source, MaterialOptions options)
    {
        var caps = options.OutputClamps;
        var outputCap = 0;
        if (caps.Count > 0)
        {
            var keys = new List<string> { "color", "normal" };
            if (source.Has("roughness") || source.Has("metallic")) keys.Add("phong");
            if (source.Has("metallic")) keys.Add("envmask");
            if (source.Has("selfillum")) keys.Add("selfillum");
            var values = keys.Select(key => caps.GetValueOrDefault(key)).ToArray();
            outputCap = values.Any(value => value <= 0) ? 0 : values.Max();
        }
        if (options.ClampSize < 0) return options.ClampSize;
        var bounds = new[] { outputCap, options.ClampSize }.Where(cap => cap > 0).ToArray();
        return bounds.Length > 0 ? bounds.Min() : 0;
    }

    private static ByteImage ApplyOutputCap(ByteImage pixels, string key, MaterialOptions options, PortContext context)
    {
        var cap = options.OutputClamps.GetValueOrDefault(key);
        if (cap <= 0 || Math.Max(pixels.Height, pixels.Width) <= cap) return pixels;
        var clamped = Textures.ClampBytes(pixels, cap)!;
        context.Log($"  {key}: {pixels.Width}x{pixels.Height} -> {clamped.Width}x{clamped.Height} (cap {cap})");
        return clamped;
    }

    /// <summary>Decodes every role the source declares, at one shared working resolution.</summary>
    /// <remarks>
    /// Colour is always required; normal output also requires a normal unless synthesis is enabled. A normal-free build can use an optional
    /// authored normal for relief, falling back to flat. Other missing roles stay null rather than inventing an unauthored signal. Brush
    /// builds keep the colour map's dimensions and aspect ratio; other shaders use the largest input. Uniform brush colours can still
    /// follow the resolution of their authored detail maps.
    /// </remarks>
    public static LoadedMaps LoadMaps(MaterialSource source, MaterialOptions options, PortContext context)
    {
        var cap = WorkingCap(source, options);
        if (cap != 0) context.Log($"Decoding at {TextureSize.Describe(cap)}");

        FloatImage? Scalar(string role, PixelSource? value, double? constant)
        {
            context.Check();
            if (value?.Image is { } image)
            {
                var data = image.Channels > 1 ? image.Channel(0) : image;
                context.Log($"  {role}: in memory {data.Width}x{data.Height}");
                return Textures.ClampFloat(data, cap);
            }
            if (value?.Path is { } path)
            {
                var data = Textures.LoadScalar(path, cap);
                if (data is not null)
                {
                    context.Log($"  {role}: {Path.GetFileName(path)}");
                    return data;
                }
                context.Log($"  {role}: could not read {Path.GetFileName(path)}");
            }
            if (constant is null) return null;
            context.Log($"  {role}: uniform {MaterialDefaults.Fixed(constant.Value, 3)}");
            return Textures.UniformScalar(constant.Value);
        }

        FloatImage? Rgba(string role, PixelSource? value, double[]? constant)
        {
            context.Check();
            if (value?.Image is { } image)
            {
                context.Log($"  {role}: in memory {image.Width}x{image.Height}");
                return Textures.ClampFloat(Textures.AsRgba(image), cap);
            }
            if (value?.Path is { } path)
            {
                var data = Textures.LoadRgba(path, cap);
                if (data is not null)
                {
                    context.Log($"  {role}: {Path.GetFileName(path)}");
                    return data;
                }
                context.Log($"  {role}: could not read {Path.GetFileName(path)}");
            }
            if (constant is null) return null;
            context.Log($"  {role}: uniform " + string.Join(" ", constant.Select(component => MaterialDefaults.Fixed(component, 3))));
            return Textures.UniformRgba(constant);
        }

        var color = Rgba("color", source.Color, source.ColorConstant) ?? throw new MaterialError("No colour map (a material cannot be built without one)");
        var normal = Rgba("normal", source.Normal, source.NormalConstant);
        if (normal is null)
        {
            if (options.WantsNormal && !options.SynthesizeMissingMaps) throw new MaterialError("No normal map (enable 'Synthesise missing maps' to build without one)");
            normal = Textures.FlatNormal();
            context.Log("  normal: synthesised flat (no bump)");
        }
        var ao = Scalar("ao", source.Ao, source.AoConstant?[0]);
        var roughness = Scalar("roughness", source.Roughness, source.RoughnessConstant);
        var metallic = Scalar("metallic", source.Metallic, source.MetallicConstant);
        var translucency = Scalar("translucency", source.Translucency, source.TranslucencyConstant?[0]);
        if (source.GlassTint is not null) color = Tinted(color, source.GlassTint);
        if (source.GlassMaxOpacity is { } maximum)
        {
            var opacity = Math.Clamp(maximum, 0.0, 1.0);
            if (translucency is null) translucency = Textures.UniformScalar(opacity);
            else
            {
                translucency = translucency.Copy();
                for (var i = 0; i < translucency.Data.Length; i++) translucency.Data[i] = MathF.Max(translucency.Data[i], (float)opacity);
            }
        }
        var heightmap = Scalar("heightmap", source.Heightmap, null);
        var selfillum = Rgba("selfillum", source.Selfillum, source.SelfillumConstant);
        var authoredTintmask = source.Tintmask is null ? null : Scalar("tintmask", source.Tintmask, null);
        if (source.ColorTint is not null) color = Tinted(color, source.ColorTint, authoredTintmask);
        var tintmask = authoredTintmask;
        if (tintmask is not null && options.Transparent)
        {
            context.Log("  tintmask: dropped from alpha, the alpha channel belongs to transparency");
            tintmask = null;
        }
        var present = new[] { color, normal, ao, roughness, metallic, translucency, selfillum, tintmask, heightmap }.OfType<FloatImage>().ToArray();
        var height = present.Max(item => item.Height);
        var width = present.Max(item => item.Width);
        if (options.Shader == "LightmappedGeneric" && source.Color is not null) (height, width) = (color.Height, color.Width);
        if (cap > 0 && Math.Max(height, width) > cap)
        {
            var scale = cap / (double)Math.Max(height, width);
            height = Math.Max(1, (int)Math.Round(height * scale));
            width = Math.Max(1, (int)Math.Round(width * scale));
        }
        var (across, down) = options.Repeat;
        if (across > 1 || down > 1) (height, width) = Textures.RepeatedSize(height, width, across, down, options.RepeatEdge);
        FloatImage? Sized(FloatImage? map) => Textures.Repeat(map, across, down, height, width);
        return new(Sized(color)!, Sized(normal)!, width, height, Sized(ao), Sized(roughness), Sized(metallic), Sized(translucency), Sized(selfillum), Sized(tintmask), Sized(heightmap));
    }

    /// <summary>Multiplies a tint into the colour, only where the tint mask allows it when there is one.</summary>
    /// <remarks>Source 2's <c>vr_complex</c> pixel shader computes lerp(colour, colour × tint, mask.r) under F_TINT_MASK, and the
    /// vertex shader folds g_vColorTint into that tint, so an authored colour tint stays inside the mask exactly as the render colour
    /// does. Without a mask the whole surface takes the tint.</remarks>
    private static FloatImage Tinted(FloatImage color, double[] tint, FloatImage? mask = null)
    {
        var output = color.Copy();
        var weight = mask is null ? null : PbrMaps.ScalarMap(mask, output.Height, output.Width, 0f);
        for (var i = 0; i < output.Height * output.Width; i++)
        {
            var amount = weight?.Data[i] ?? 1f;
            for (var c = 0; c < 3; c++) output.Data[i * output.Channels + c] *= 1f + ((float)tint[c] - 1f) * amount;
        }
        return output;
    }

    /// <summary>Builds one material and writes its files. Raises <see cref="MaterialError"/> when it cannot.</summary>
    public static MaterialResult Build(MaterialSource source, string outputDir, string name, string materialPath, MaterialOptions options, PortContext context) =>
        options.Mode == "exo" ? BuildExo(source, outputDir, name, materialPath, options, context) : BuildFake(source, outputDir, name, materialPath, options, context);

    /// <summary>Whether a previous run already produced this material.</summary>
    /// <remarks>The VMT is the canonical marker when it is being generated: it is the file a user hand-edits afterwards, so it is the one worth not clobbering. With VMT generation off, fall back to the basetexture.</remarks>
    public static bool IsAlreadyBuilt(string outputDir, string name, MaterialOptions options)
    {
        if (options.GenerateVmt && File.Exists(Path.Combine(outputDir, name + ".vmt"))) return true;
        return options.GenerateVtf && File.Exists(Path.Combine(outputDir, name + (options.Mode == "exo" ? "_base.vtf" : "_color.vtf")));
    }

    /// <summary>Writes one VTF, or starts writing it in the background while the result is collecting pending writes.</summary>
    /// <param name="keepSize">Keeps a single-value texture at its full size. A brush's base texture needs it, because its pixel
    /// size sets the texture's scale in the world and what its hotspot rectangles measure.</param>
    private static void Encode(ByteImage pixels, string target, MaterialResult result, MaterialOptions options, PortContext context, VtfFormat? format = null, uint flags = 0, double? coverageReference = null, bool keepSize = false)
    {
        var vtfFormat = format ?? options.TextureFormat;
        if (result.Pending is { } pending)
        {
            result.Written.Add(target);
            pending.Add((target, Task.Run(() => Textures.EncodeVtf(pixels, target, vtfFormat, flags, false, options.GenerateMipmaps, coverageReference, !keepSize))));
            return;
        }
        Textures.EncodeVtf(pixels, target, vtfFormat, flags, false, options.GenerateMipmaps, coverageReference, !keepSize);
        result.Written.Add(target);
        context.Log($"  wrote {Path.GetFileName(target)}");
    }

    /// <summary>Records a file written on the calling thread, keeping its log line in order with any background writes.</summary>
    private static void Wrote(string target, MaterialResult result, PortContext context)
    {
        result.Written.Add(target);
        if (result.Pending is { } pending) pending.Add((target, Task.CompletedTask));
        else context.Log($"  wrote {Path.GetFileName(target)}");
    }

    /// <summary>Writes a hotspot sheet as a Hammer++ <c>.rect</c> in pixels of the size faces are fitted to, and notes what it could not keep.</summary>
    internal static string WriteHotspot(HotspotSheet sheet, string target, int width, int height, MaterialResult result, PortContext context)
    {
        Fmt.WriteText(target, sheet.Hammer(width, height));
        Wrote(target, result, context);
        result.Notes.Add($"Hotspot sheet {sheet.Reference} written as {Path.GetFileName(target)} at {width}x{height}, {sheet.Count} rectangles");
        result.Notes.AddRange(sheet.Notes);
        return target;
    }

    /// <summary>Waits for every background write and logs each file in the order it was started, then rethrows the first failure.</summary>
    /// <remarks>A material's textures are independent of each other, so they encode side by side; the files are identical to writing them one at a time.</remarks>
    private static void FinishWrites(MaterialResult result, PortContext context)
    {
        if (result.Pending is not { } pending) return;
        result.Pending = null;
        Exception? failure = null;
        foreach (var (target, work) in pending)
        {
            try
            {
                work.GetAwaiter().GetResult();
                context.Log($"  wrote {Path.GetFileName(target)}");
            }
            catch (Exception exception)
            {
                failure ??= exception;
            }
        }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
    }

    /// <summary>Waits out any background writes a failed build left running, so no file is still being written once the build has returned.</summary>
    private static void AbandonWrites(MaterialResult result)
    {
        if (result.Pending is not { } pending) return;
        result.Pending = null;
        try
        {
            Task.WaitAll([.. pending.Select(item => item.Work)]);
        }
        catch (AggregateException)
        {
        }
    }

    private static void EncodeNormal(ByteImage pixels, string target, MaterialResult result, MaterialOptions options, PortContext context) =>
        EncodeLightingMap(pixels, target, result, options, context, Textures.FlagNormal);

    /// <summary>Writes a texture that shapes highlights and reflections, stored as <see cref="MaterialOptions.NormalStorage"/> says.</summary>
    /// <remarks>Normal maps and Phong masks share it. Compression blocks in either show as squares in every highlight, far more
    /// plainly than they do in a colour texture.</remarks>
    private static void EncodeLightingMap(ByteImage pixels, string target, MaterialResult result, MaterialOptions options, PortContext context, uint flags = 0)
    {
        if (options.NormalStorage == NormalStorage.Half) pixels = Textures.ClampBytes(pixels, Math.Max(SmallestHalvedNormal, Math.Max(pixels.Width, pixels.Height) / 2))!;
        Encode(pixels, target, result, options, context, options.NormalStorage == NormalStorage.Compressed ? null : VtfFormat.BGRA8888, flags);
    }

    /// <summary>The size a texture would have had at the tool size, or null when it already does.</summary>
    /// <remarks>Worked out per texture with the clamp that sized it, so a 256 source a 512 limit never touched needs nothing, and only
    /// brush materials ask: a model's UVs are normalized and never depend on texture size.</remarks>
    private static (int Height, int Width)? ToolDimensions(MaterialSource source, MaterialOptions options, int width, int height)
    {
        if (options.ToolSize <= 0 || options.Shader != "LightmappedGeneric") return null;
        (int Width, int Height)? native = source.Color?.Image is { } image ? (image.Width, image.Height)
            : source.Color?.Path is { } path ? (SourceImage.ProbeFile(path).Width, SourceImage.ProbeFile(path).Height) : null;
        if (native is not var (nativeWidth, nativeHeight)) return null;
        var (toolHeight, toolWidth) = Textures.ScaledSize(nativeHeight, nativeWidth, options.ToolSize) ?? (nativeHeight, nativeWidth);
        return toolWidth == width && toolHeight == height ? null : (toolHeight, toolWidth);
    }

    /// <summary>The colour's alpha as its own opacity map, so g_flOpacityScale can scale a material that has no separate one.</summary>
    /// <remarks>Source 2 takes a translucent surface's opacity from the colour alpha when no opacity texture is authored, then
    /// multiplies it by g_flOpacityScale; a tinted screen glass authored as a solid colour is 0.4 opaque, not solid.</remarks>
    private static FloatImage ColourAlpha(FloatImage color)
    {
        var alpha = new FloatImage(color.Height, color.Width, 1);
        for (var i = 0; i < alpha.Data.Length; i++) alpha.Data[i] = color.Channels >= 4 ? color.Data[i * color.Channels + 3] : 1f;
        return alpha;
    }

    /// <summary>The opacity Source 2 really draws for an alpha-tested material that softens its cutout, or null when the cut stays hard.</summary>
    /// <remarks>
    /// vr_complex's alpha test writes <c>lerp(step(reference, alpha), alpha, 1 - e)</c> to alpha to coverage up close, where e is
    /// g_flAntiAliasedEdgeStrength (default 1). An author who lowers e lets alpha under the reference draw part-covered instead of
    /// vanishing: the bus stop plexiglass (e 0, reference 0.538, clear glass at alpha 0.3) is a faint pane in Alyx, not a hole.
    /// Source 1's $alphatest always cuts at the reference, so such a material ports as $translucent with that blend baked into the
    /// alpha. A cutout whose texels under the reference are almost all clear, such as foliage, looks the same either way and keeps
    /// $alphatest, which writes depth and needs no sorting.
    /// </remarks>
    private static FloatImage? SoftCoverage(MaterialSource source, MaterialOptions options, LoadedMaps maps)
    {
        if (!options.Alphatest || options.Translucent || source.AntiAliasedEdgeStrength is not { } strength || strength >= 1.0) return null;
        var edge = (float)Math.Clamp(strength, 0.0, 1.0);
        var reference = (float)Math.Clamp(options.AlphatestReference, 0.0, 1.0);
        var opacity = maps.Translucency ?? ColourAlpha(maps.Color);
        var coverage = new FloatImage(opacity.Height, opacity.Width, 1);
        var partial = 0L;
        for (var i = 0; i < coverage.Data.Length; i++)
        {
            var alpha = opacity.Data[i * opacity.Channels];
            var cut = alpha >= reference ? 1f : 0f;
            coverage.Data[i] = edge * cut + (1f - edge) * alpha;
            if (cut == 0f && coverage.Data[i] >= SoftCoverageVisible) partial++;
        }
        return partial >= coverage.Data.Length * SoftCoverageShare ? coverage : null;
    }

    /// <summary>The drawn opacity from which a texel under the reference counts as visible.</summary>
    private const float SoftCoverageVisible = 0.1f;

    /// <summary>The share of texels that must draw visibly under the reference before a cutout ports as translucent. The bus stop
    /// plexiglass has 54%; Alyx's weeds (e 0.408) have 0.5% and hooks (e 0) 0.01%.</summary>
    private const double SoftCoverageShare = 0.05;

    private static MaterialResult BuildFake(MaterialSource source, string outputDir, string name, string materialPath, MaterialOptions options, PortContext context)
    {
        var result = new MaterialResult(name, materialPath, outputDir);
        var emitPhong = !options.Unlit && (source.Has("roughness") || source.Has("metallic"));
        var emitEnvmap = !options.Unlit && source.Has("metallic");
        var phongDrop = options.Unlit ? "an unlit surface has no specular" : emitPhong ? "" : "no roughness or metallic signal";
        if (emitPhong && !options.EmitNormal) (emitPhong, phongDrop) = (false, "shipped without a normal map");
        if (emitPhong && options.Shader == "LightmappedGeneric") (emitPhong, phongDrop) = (false, "the brush shader reads no Phong exponent texture");
        var compute = options.GenerateVtf;
        context.Log("Loading inputs");
        var maps = LoadMaps(source, options, context);
        result.Width = maps.Width;
        result.Height = maps.Height;
        context.Log($"Working resolution {maps.Width}x{maps.Height}");
        result.Stats = PbrMaps.Specular(PbrMaps.Stats(maps.Roughness, maps.Metallic, maps.Height, maps.Width), maps.Color, maps.Ao, maps.Roughness, maps.Metallic, options.PhongStrength);
        if (source.OpacityScale is { } opacityScale && opacityScale != 1.0 && options.Translucent && maps.Translucency is null)
            maps = maps with { Translucency = ColourAlpha(maps.Color) };
        if (source.OpacityScale is { } scale && scale != 1.0 && maps.Translucency is { } opacity)
        {
            for (var i = 0; i < opacity.Data.Length; i++) opacity.Data[i] = Math.Clamp(opacity.Data[i] * (float)scale, 0f, 1f);
            context.Log($"  opacity scaled by {Fmt.G(scale)}");
        }
        if (SoftCoverage(source, options, maps) is { } coverage)
        {
            maps = maps with { Translucency = coverage };
            (options.Alphatest, options.Translucent) = (false, true);
            var note = $"Source 2 draws this alpha-tested surface part-covered below its reference (edge strength {Fmt.G(source.AntiAliasedEdgeStrength!.Value)}), so it ports as $translucent with that coverage in the alpha; unlike the original it sorts with other translucent surfaces";
            result.Notes.Add(note);
            context.Log("  " + note);
        }
        if (source.SelfillumAlbedoFactor is > 0.0 && maps.Selfillum is { } glowMask)
            maps = maps with { Selfillum = PbrMaps.TintGlowByAlbedo(glowMask, maps.Color, source.SelfillumAlbedoFactor.Value) };
        var flatNormal = PbrMaps.IsFlatNormal(maps.Normal);
        if (source.GlassTint is not null && flatNormal) (emitPhong, phongDrop) = (false, "flat glass uses the separate reflection mask");
        var emitBumpmap = options.EmitNormal && !(flatNormal && !emitPhong);
        if (!emitBumpmap) result.Dropped.Add(("bumpmap", !options.EmitNormal ? "the material is shipping without one" : "the normal map is flat"));
        ByteImage? basetexture = null, normal = null, phong = null, envmask = null, selfillum = null;
        var glowInBaseAlpha = !compute && BrushGlowInBaseAlpha(options) && source.Has("selfillum");
        var maskInNormal = false;
        var tintable = options.Tintable;
        var bakeDetail = false;
        var toolDimensions = ToolDimensions(source, options, maps.Width, maps.Height);
        (double Across, double Down)? mappingScale = toolDimensions is var (mappingHeight, mappingWidth) ? (maps.Width / (double)mappingWidth, maps.Height / (double)mappingHeight) : null;
        (result.MappingHeight, result.MappingWidth) = toolDimensions ?? (maps.Height, maps.Width);
        var hotspot = options.Shader == "LightmappedGeneric" && !options.Decal ? options.Hotspot : null;
        if (options.BakeNormalDetail)
        {
            string detailNote;
            if (options.EmitNormal) detailNote = "Normal detail bake skipped: Ship a normal map is on";
            else if (!compute) detailNote = "Normal detail bake requires VTF texture generation";
            else if (options.NormalDetailStrength <= 0.0) detailNote = "Normal detail bake skipped: strength is zero";
            else if (!source.Has("normal")) detailNote = "Normal detail bake skipped: no source normal map";
            else if (flatNormal) detailNote = "Normal detail bake skipped: normal map is flat or unavailable";
            else
            {
                bakeDetail = true;
                detailNote = $"Normal detail baked into base texture (strength {MaterialDefaults.Fixed(options.NormalDetailStrength, 2)})";
            }
            if (!bakeDetail) result.Notes.Add(detailNote);
            context.Log(detailNote);
        }
        if (compute)
        {
            var ao = PbrMaps.RelieveAo(maps.Ao, maps.Selfillum, maps.Height, maps.Width, options.EmissiveAoRelief);
            if (!ReferenceEquals(ao, maps.Ao)) context.Log($"  AO relieved on the glow mask ({MaterialDefaults.Fixed(options.EmissiveAoRelief, 2)})");
            context.Check();
            context.Log("Baking basetexture");
            if (tintable && maps.Tintmask is null) context.Log("  no tint mask - the whole surface will take the render colour");
            var invertGreen = PbrMaps.ShouldInvertGreen(options.NormalGreen, source.Normal?.Path);
            basetexture = PbrMaps.BakeBasetexture(maps.Color, ao, maps.Metallic, options.AoStrength, options.AoBokehStrength, options.MetalDiffuseSuppression, maps.Translucency,
                tintable ? maps.Tintmask : null, source.ModelTintAmount, bakeDetail ? maps.Normal : null, options.NormalDetailStrength, invertGreen, maps.Selfillum);
            if (source.Monitor is { } monitor) basetexture = MonitorScreenBaker.Bake(basetexture, monitor, WorkingCap(source, options), result.Notes);
            context.Check();
            if (emitBumpmap)
            {
                context.Log("Packing bumpmap" + (emitPhong ? $" (Phong mask, boost {Fmt.G(result.Stats.PhongBoost)})" : " (no Phong mask)"));
                context.Log("  green channel: " + (invertGreen ? "flipped for Source 1" : "kept as authored"));
                normal = PbrMaps.BakeBumpmap(maps.Normal, ao, maps.Metallic, maps.Roughness, invertGreen, emitPhong, result.Stats.PhongBoost, options.PhongStrength);
            }
            context.Check();
            if (emitPhong)
            {
                context.Log("Baking Phong exponent");
                phong = PbrMaps.BakePhongExponent(maps.Roughness, maps.Metallic, ao, maps.Height, maps.Width);
                if (PbrMaps.IsEffectivelyBlack(phong))
                {
                    phong = null;
                    emitPhong = false;
                    result.Dropped.Add(("phong", "bakes to black"));
                }
            }
            else result.Dropped.Add(("phong", phongDrop));
            context.Check();
            if (emitEnvmap)
            {
                context.Log("Baking envmap mask");
                envmask = PbrMaps.BakeEnvmapMask(maps.Color, ao, maps.Metallic, maps.Roughness, options.EnvmaskGamma);
                if (PbrMaps.IsEffectivelyBlack(envmask))
                {
                    envmask = null;
                    emitEnvmap = false;
                    result.Dropped.Add(("envmask", "bakes to black"));
                }
            }
            else result.Dropped.Add(("envmask", "no metallic signal"));
            if (options.Shader == "LightmappedGeneric" && normal is not null && envmask is not null && result.Stats?.IsRoughDielectric != true)
            {
                context.Log("Packing envmap mask into the bumpmap alpha");
                normal = PbrMaps.PackEnvmapMask(normal, envmask);
                maskInNormal = true;
            }
            if (maps.Selfillum is not null)
            {
                selfillum = PbrMaps.BakeSelfillum(maps.Selfillum);
                if (PbrMaps.IsEffectivelyBlack(selfillum))
                {
                    selfillum = null;
                    result.Dropped.Add(("selfillum", "the glow mask is black"));
                }
            }
            if (BrushGlowInBaseAlpha(options) && selfillum is not null && basetexture is not null)
            {
                if (options.Additive)
                {
                    PbrMaps.ReplaceWithGlow(basetexture, selfillum);
                    result.Notes.Add("Additive brush glow drawn with $selfillum and $additive; the glow is the base texture");
                }
                else
                {
                    PbrMaps.PackGlowIntoAlpha(basetexture, selfillum);
                    result.Notes.Add("Brush glow drawn with $selfillum from the base texture's alpha; its colour comes from the base colour times the tint");
                }
                selfillum = null;
                glowInBaseAlpha = true;
            }
            if (options.Unlit && selfillum is not null && basetexture is not null)
            {
                PbrMaps.AddGlow(basetexture, selfillum, source.SelfillumTint ?? [1.0, 1.0, 1.0], (source.SelfillumBrightness ?? 1.0) * (source.SelfillumOverallScale ?? 1.0));
                selfillum = null;
                result.Notes.Add("unlit: the glow is added into the colour, since UnlitGeneric has no emissive pass");
            }
        }
        else context.Log("VTF generation off - writing the VMT only");
        context.Check();
        var energy = EnergyFlow(source, options) && (selfillum is not null || !compute) ? EnergyFieldBaker.Bake(source.EnergyField!, WorkingCap(source, options)) : null;
        if (energy is not null)
        {
            result.Notes.AddRange(energy.Notes);
            if (basetexture is not null && source.EnergyField!.Additive) basetexture = AdditiveBase(basetexture, source.EnergyField.BaseAlpha, result);
        }
        result.Pending = [];
        try
        {
            if (options.GenerateVtf && basetexture is not null)
            {
                Directory.CreateDirectory(outputDir);
                Encode(ApplyOutputCap(basetexture, "color", options, context), Path.Combine(outputDir, name + "_color.vtf"), result, options, context, flags: Textures.FlagSrgb,
                    coverageReference: options.Alphatest && !options.Translucent ? options.AlphatestReference : null, keepSize: !ModelShader(options));
                if (DetailWanted(source, options) && Textures.LoadRgba(source.Detail!.Path, options.ClampSize) is { } detail)
                    Encode(Textures.ToBytes(detail), Path.Combine(outputDir, name + "_detail.vtf"), result, options, context);
                if (toolDimensions is var (toolHeight, toolWidth) && options.WriteToolCopy)
                {
                    Encode(Textures.ToBytes(Textures.Fit(Textures.ToFloat(basetexture), toolHeight, toolWidth)!), Path.Combine(outputDir, name + "_tool.vtf"), result, options, context, flags: Textures.FlagSrgb, keepSize: true);
                    result.ToolTexture = $"{materialPath}/{name}_tool";
                }
                if (normal is not null) EncodeNormal(ApplyOutputCap(normal, "normal", options, context), Path.Combine(outputDir, name + "_normal.vtf"), result, options, context);
                if (phong is not null) EncodeLightingMap(ApplyOutputCap(phong, "phong", options, context), Path.Combine(outputDir, name + "_phong.vtf"), result, options, context);
                if (energy is not null)
                {
                    Encode(ApplyOutputCap(energy.Mask, "selfillum", options, context), Path.Combine(outputDir, name + "_selfillum.vtf"), result, options, context, flags: Textures.FlagSrgb);
                    Encode(ApplyOutputCap(energy.Flow, "selfillum", options, context), Path.Combine(outputDir, name + "_flow.vtf"), result, options, context, VtfFormat.I8);
                    Encode(energy.Emission, Path.Combine(outputDir, name + "_waveform.vtf"), result, options, context, VtfFormat.RGBA8888, Textures.FlagSrgb);
                }
                else if (selfillum is not null)
                {
                    Encode(ApplyOutputCap(selfillum, "selfillum", options, context), Path.Combine(outputDir, name + "_selfillum.vtf"), result, options, context, flags: Textures.FlagSrgb);
                    if (HasSelfillumFlow(source, options)) BuildSelfillumFlow(source, outputDir, name, result, options, context);
                }
            }
            if (hotspot is not null)
            {
                Directory.CreateDirectory(outputDir);
                result.RectangleFile = WriteHotspot(hotspot, Path.Combine(outputDir, name + ".rect"), result.MappingWidth, result.MappingHeight, result, context);
            }
            if (options.GenerateVmt)
            {
                context.Check();
                var extra = FakeExtraParams(source, options, name, materialPath, compute ? selfillum is not null : source.Has("selfillum") && !glowInBaseAlpha, energy, glowInBaseAlpha, maps.Width);
                if (hotspot is not null) extra["%rectanglemap"] = $"{materialPath}/{name}";
                if (tintable && extra.GetValueOrDefault("$selfillum") == "1")
                    result.Notes.Add("$selfillum breaks the $blendtintbybasealpha combo - switch the glow mode to Emissive Blend to keep the prop colourable");
                result.Vmt = Vmt.FakePbr(name, materialPath, options.Shader, options.Branch, options.Envmap, result.Stats, emitBumpmap && (normal is not null || !compute), emitPhong, emitEnvmap,
                    envmask is not null || !compute, options.Surfaceprop, tintable, options.MetalDiffuseSuppression, extra, mappingScale,
                    ScrollProxies(options, emitBumpmap && (normal is not null || !compute), result.Notes));
                result.Notes.AddRange(result.Vmt.Notes);
                if (source.GlassMaxOpacity is not null)
                    result.Notes.Add("Source 2 glass Fresnel opacity is approximated by its maximum opacity; Source 1 VertexLitGeneric has no matching opacity curve");
                if (energy is not null)
                    result.Notes.Add("Source 2 energy field glow uses its authored mask, phase, detail phases, both waveforms and tints through the native EmissiveBlend pass");
                else if (HasSelfillumFlow(source, options))
                    result.Notes.Add("Source 2 self-illumination uses its authored phase, waveform, flow speed and tint through the native EmissiveBlend pass");
                Wrote(result.Vmt.Write(Path.Combine(outputDir, name + ".vmt")), result, context);
            }
            if (options.GenerateVtf && basetexture is not null && envmask is not null)
            {
                if (options.GenerateVmt ? result.Vmt!.Params.ContainsKey("$envmapmask") : !maskInNormal) Encode(ApplyOutputCap(envmask, "envmask", options, context), Path.Combine(outputDir, name + "_envmask.vtf"), result, options, context);
                else result.Dropped.Add(("envmask", "nothing in the material reads a separate mask"));
            }
            FinishWrites(result, context);
        }
        finally
        {
            AbandonWrites(result);
        }
        foreach (var (what, why) in result.Dropped) context.Log($"  skipped {what}: {why}");
        return result;
    }

    /// <summary>Transparency and glow parameters, which sit outside the standard blocks.</summary>
    /// <remarks>An alpha-blended draw and the normal-alpha envmap mask cannot coexist, so transparency turns the latter off. Tree sway
    /// is vertex-shader only, so it rides on any VertexLitGeneric material; LightmappedGeneric brushes do not have it. Source 2
    /// draws alpha-tested surfaces with alpha to coverage, so their edges stay soft under multisampling; $allowalphatocoverage
    /// does the same in Source 1 when MSAA is on and falls back to the hard cutout when it is off.</remarks>
    private static OrderedDictionary<string, string> FakeExtraParams(MaterialSource source, MaterialOptions options, string name, string materialPath, bool hasSelfillum,
        EnergyFieldBake? energy, bool glowInBaseAlpha, int width)
    {
        var extra = new OrderedDictionary<string, string>();
        if (options.Decal) foreach (var (key, value) in Vmt.DecalParams(options.DecalScale?.Invoke(width))) extra[key] = value;
        if (options.Translucent) extra["$translucent"] = "1";
        else if (options.Alphatest)
        {
            extra["$alphatest"] = "1";
            extra["$alphatestreference"] = Fmt.G(Math.Round(Math.Clamp(options.AlphatestReference, 0.0, 1.0), 4));
            extra["$allowalphatocoverage"] = "1";
        }
        if (options.Transparent || options.TwoSided) extra["$nocull"] = options.TwoSided ? "1" : "0";
        if (options.Transparent) extra["$normalmapalphaenvmapmask"] = "0";
        if (options.HalfLambert && options.Shader == "VertexLitGeneric") extra["$halflambert"] = "1";
        if (options.Sway is not null && options.Shader == "VertexLitGeneric")
            foreach (var (key, value) in options.Sway.Parameters()) extra[key] = value;
        if (options.Additive || energy is not null && source.EnergyField!.Additive) extra["$additive"] = "1";
        if (options.Shader == "UnlitGeneric") extra["$model"] = "1";
        if (DetailWanted(source, options))
            foreach (var (key, value) in DetailParams(options, $"{materialPath}/{name}_detail")) extra[key] = value;
        if (UvTransform(options) is { } transform)
            foreach (var key in new[] { "$basetexturetransform", "$bumptransform", "$envmapmasktransform" }) extra[key] = transform;
        if (energy is not null)
        {
            extra["$EmissiveBlendEnabled"] = "1";
            extra["$EmissiveBlendStrength"] = "1.000";
            extra["$EmissiveBlendTexture"] = $"{materialPath}/{name}_waveform";
            extra["$EmissiveBlendBaseTexture"] = $"{materialPath}/{name}_selfillum";
            extra["$EmissiveBlendFlowTexture"] = $"{materialPath}/{name}_flow";
            var tint = Fmt.G(Math.Round(energy.Tint, 4));
            extra["$EmissiveBlendTint"] = $"[{tint} {tint} {tint}]";
            extra["$EmissiveBlendScrollVector"] = $"[{Fmt.G(Math.Round(energy.Scroll, 6))} 0]";
        }
        else if (glowInBaseAlpha)
        {
            foreach (var (key, value) in Vmt.BrushSelfillumParams(source.SelfillumTint, (source.SelfillumBrightness ?? 1.0) * (source.SelfillumOverallScale ?? 1.0))) extra[key] = value;
        }
        else if (hasSelfillum)
        {
            var brightness = (source.SelfillumBrightness ?? 1.0) * (source.SelfillumOverallScale ?? 1.0);
            var glow = options.Shader == "LightmappedGeneric"
                ? Vmt.BrushGlowDetailParams($"{materialPath}/{name}_selfillum", source.SelfillumTint, brightness)
                : Vmt.SelfillumParams($"{materialPath}/{name}_selfillum", $"{materialPath}/{name}_color", options.GlowMode, source.SelfillumTint, brightness);
            foreach (var (key, value) in glow) extra[key] = value;
            if (HasSelfillumFlow(source, options))
            {
                extra["$EmissiveBlendBaseTexture"] = $"{materialPath}/{name}_selfillum";
                extra["$EmissiveBlendTexture"] = $"{materialPath}/{name}_waveform";
                extra["$EmissiveBlendFlowTexture"] = $"{materialPath}/{name}_flow";
                extra["$EmissiveBlendScrollVector"] = $"[{Fmt.G(source.SelfillumFlowSpeed ?? 1.0)} 0]";
            }
        }
        return extra;
    }

    /// <summary>Whether a brush's glow goes into its base alpha for $selfillum: an opaque, lit, non-decal LightmappedGeneric material.</summary>
    private static bool BrushGlowInBaseAlpha(MaterialOptions options) =>
        options.Shader == "LightmappedGeneric" && !options.Unlit && !options.Transparent && !options.Decal;

    /// <summary>The model shaders, lit and unlit, which both take texture transforms, scrolling and $detail.</summary>
    private static bool ModelShader(MaterialOptions options) => options.Shader is "VertexLitGeneric" or "UnlitGeneric";

    /// <summary>Whether the material's detail texture can be ported: the feature is on, the shader is VertexLitGeneric and the map is a file.</summary>
    /// <remarks>Modes 3 and 4 add detail normals, which Source 1 has no slot for; mode 4 still keeps its overlay colour.</remarks>
    private static bool DetailWanted(MaterialSource source, MaterialOptions options) =>
        ModelShader(options) && options.DetailMode is 1 or 2 or 4 && source.Detail?.Path is not null;

    /// <summary>The $detail block for an authored detail texture.</summary>
    /// <remarks>
    /// <para>Source 1's blend mode 0 multiplies the base by twice the detail, lerped by $detailblendfactor, which is Source 2's mod2x
    /// exactly. Source 1 has no overlay mode; overlay equals mod2x wherever the base is darker than mid-grey, which bark, leaves and
    /// most surfaces carrying a detail texture are, so mod2x stands in for it.</para>
    /// <para>$detailscale is uniform, so a different V scale is approximated by U. An offset or rotation needs $detailtexturetransform,
    /// which also breaks $treesway (a known engine bug), so a swaying material keeps the scale and drops those two.</para>
    /// </remarks>
    private static OrderedDictionary<string, string> DetailParams(MaterialOptions options, string texture)
    {
        var parameters = new OrderedDictionary<string, string>
        {
            ["$detail"] = texture, ["$detailscale"] = Fmt.G(options.DetailScale.U), ["$detailblendmode"] = "0",
            ["$detailblendfactor"] = Fmt.G(Math.Round(Math.Clamp(options.DetailBlendFactor, 0.0, 1.0), 4))
        };
        var (offsetU, offsetV) = options.DetailOffset;
        if (options.Sway is null && (offsetU != 0.0 || offsetV != 0.0 || options.DetailRotation != 0.0))
            parameters["$detailtexturetransform"] = $"center 0.5 0.5 scale 1 1 rotate {Fmt.G(options.DetailRotation)} translate {Fmt.G(offsetU)} {Fmt.G(offsetV)}";
        return parameters;
    }

    /// <summary>The authored texture-coordinate scale and offset as a Source 1 transform, or null when they are the identity.</summary>
    /// <remarks>Source 2 computes <c>uv * scale + offset</c>, which is exactly a Source 1 transform centred on the origin with no rotation.
    /// Model UVs reach the engine with the same orientation in both, so the values carry over unchanged. Brushes are excluded: their
    /// transform is already spent on the Hammer texture size.</remarks>
    private static string? UvTransform(MaterialOptions options)
    {
        if (!ModelShader(options)) return null;
        var ((scaleU, scaleV), (offsetU, offsetV)) = (options.TexCoordScale, options.TexCoordOffset);
        if (scaleU == 1.0 && scaleV == 1.0 && offsetU == 0.0 && offsetV == 0.0) return null;
        return $"center 0 0 scale {Fmt.G(scaleU)} {Fmt.G(scaleV)} rotate 0 translate {Fmt.G(offsetU)} {Fmt.G(offsetV)}";
    }

    /// <summary>TextureScroll proxies for authored texture scrolling, one per transform the material reads.</summary>
    /// <remarks>The proxy rewrites its transform every frame as a pure translation at <c>rate</c> repeats per second along <c>angle</c>
    /// degrees, with an optional uniform <c>texturescale</c>. An authored offset is therefore lost while scrolling, and a scale that
    /// differs between U and V falls back to U; both cases are noted.</remarks>
    private static List<string> ScrollProxies(MaterialOptions options, bool bumpmapped, List<string> notes)
    {
        var (speedU, speedV) = options.TexCoordScroll;
        if (!ModelShader(options) || (speedU == 0.0 && speedV == 0.0)) return [];
        var rate = Math.Sqrt(speedU * speedU + speedV * speedV);
        var angle = Math.Atan2(speedV, speedU) * 180.0 / Math.PI;
        var (scaleU, scaleV) = options.TexCoordScale;
        if (scaleU != scaleV) notes.Add($"scrolling uses the U scale {Fmt.G(scaleU)} for both axes; TextureScroll only takes a uniform scale");
        if (options.TexCoordOffset != (0.0, 0.0)) notes.Add("the texture offset is dropped while scrolling; TextureScroll writes a pure translation");
        var lines = new List<string> { "\"Proxies\"", "{" };
        foreach (var variable in bumpmapped ? new[] { "$basetexturetransform", "$bumptransform" } : ["$basetexturetransform"])
        {
            lines.Add("    \"TextureScroll\"");
            lines.Add("    {");
            lines.Add($"        \"texturescrollvar\" \"{variable}\"");
            lines.Add($"        \"texturescrollrate\" \"{Fmt.G(Math.Round(rate, 5))}\"");
            lines.Add($"        \"texturescrollangle\" \"{Fmt.G(Math.Round(angle, 3))}\"");
            if (scaleU != 1.0) lines.Add($"        \"texturescale\" \"{Fmt.G(scaleU)}\"");
            lines.Add("    }");
        }
        lines.Add("}");
        return lines;
    }

    /// <summary>Whether an energy field material goes through its own EmissiveBlend bake.</summary>
    /// <remarks>Only VertexLitGeneric has the emissive pass, and only the EmissiveBlend glow modes ask for it.</remarks>
    private static bool EnergyFlow(MaterialSource source, MaterialOptions options) =>
        options.Shader == "VertexLitGeneric" && options.GlowMode.StartsWith("emissiveblend", StringComparison.Ordinal) && source.EnergyField is not null && source.Selfillum is not null;

    /// <summary>The base colour an additive energy field adds: its colour times g_flBaseAlpha, so an alpha of zero adds nothing.</summary>
    /// <remarks>Source 2 adds this term unlit, scaled by a Fresnel curve; Source 1 lights it, so a non-zero alpha is an approximation.</remarks>
    private static ByteImage AdditiveBase(ByteImage basetexture, double baseAlpha, MaterialResult result)
    {
        var scale = Math.Clamp(baseAlpha, 0.0, 1.0);
        if (scale >= 1.0) return basetexture;
        var output = basetexture.Copy();
        for (var i = 0; i < output.Data.Length; i += output.Channels)
            for (var channel = 0; channel < Math.Min(3, output.Channels); channel++) output.Data[i + channel] = (byte)Math.Round(output.Data[i + channel] * scale);
        result.Notes.Add(scale == 0.0
            ? "Energy field base colour has no alpha, so the additive surface adds only its glow"
            : "Energy field base colour is lit in Source 1; Source 2 adds it unlit through a Fresnel curve");
        return output;
    }

    /// <summary>Whether the native emissive pass can sample the authored phase waveform.</summary>
    private static bool HasSelfillumFlow(MaterialSource source, MaterialOptions options) =>
        options.Shader != "LightmappedGeneric" && options.GlowMode.StartsWith("emissiveblend", StringComparison.Ordinal) && source.Has("selfillum_flow_phase") && source.Has("selfillum_flow_waveform");

    /// <summary>Encodes scalar phase as waveform UV and retains a linear emission waveform.</summary>
    /// <remarks>
    /// Source 1's emissive pass samples its emission texture at flow.xy + time * scroll, so a one-dimensional waveform uses the phase in R
    /// and a constant G. Flow is uncompressed linear data, because DXT mangles flow vectors. The waveform is sRGB-encoded because the native
    /// emissive shader always enables sRGB on that sampler.
    /// </remarks>
    private static void BuildSelfillumFlow(MaterialSource source, string outputDir, string name, MaterialResult result, MaterialOptions options, PortContext context)
    {
        var phase = source.SelfillumFlowPhase?.Image ?? Textures.LoadScalar(source.SelfillumFlowPhase?.Path, options.ClampSize);
        var waveformImage = source.SelfillumFlowWaveform?.Image ?? Textures.LoadRgba(source.SelfillumFlowWaveform?.Path);
        if (phase is null || waveformImage is null) throw new MaterialError("Could not read the self-illumination phase or waveform");
        if (phase.Channels > 1) phase = phase.Channel(0);
        var frequency = source.SelfillumFlowFrequency ?? 1.0;
        var flow = new FloatImage(phase.Height, phase.Width, 4);
        for (var i = 0; i < phase.Data.Length; i++)
        {
            flow.Data[i * 4] = frequency == 1.0 ? phase.Data[i] : phase.Data[i] * (float)frequency % 1f;
            flow.Data[i * 4 + 1] = 0.5f;
            flow.Data[i * 4 + 3] = 1f;
        }
        var amount = Math.Clamp(source.SelfillumFlowAmount ?? 1.0, 0.0, 1.0);
        var waveform = Textures.AsRgba(waveformImage).Copy();
        var linear = new float[waveform.Height * waveform.Width * 3];
        for (var i = 0; i < waveform.Height * waveform.Width; i++)
            for (var c = 0; c < 3; c++) linear[i * 3 + c] = (float)(1.0 - amount + amount * waveform.Data[i * 4 + c]);
        Textures.LinearToSrgb(linear);
        for (var i = 0; i < waveform.Height * waveform.Width; i++)
        {
            for (var c = 0; c < 3; c++) waveform.Data[i * 4 + c] = linear[i * 3 + c];
            waveform.Data[i * 4 + 3] = 1f;
        }
        if (waveform.Height < 4)
        {
            var repeated = new FloatImage(4, waveform.Width, 4);
            for (var row = 0; row < 4; row++) Array.Copy(waveform.Data, 0, repeated.Data, row * waveform.Width * 4, waveform.Width * 4);
            waveform = repeated;
        }
        Encode(ApplyOutputCap(Textures.ToBytes(flow), "selfillum", options, context), Path.Combine(outputDir, name + "_flow.vtf"), result, options, context, VtfFormat.RGBA8888);
        Encode(ApplyOutputCap(Textures.ToBytes(waveform), "selfillum", options, context), Path.Combine(outputDir, name + "_waveform.vtf"), result, options, context, VtfFormat.RGBA8888);
    }

    /// <summary>Builds for the ExoPBR shader.</summary>
    /// <remarks>An emissive map with no emission scale would encode a texture the shader never samples, so it defaults on; likewise parallax when the source carried a height map.</remarks>
    private static MaterialResult BuildExo(MaterialSource source, string outputDir, string name, string materialPath, MaterialOptions options, PortContext context)
    {
        var result = new MaterialResult(name, materialPath, outputDir);
        context.Log("Loading inputs");
        var maps = LoadMaps(source, options, context);
        result.Width = maps.Width;
        result.Height = maps.Height;
        context.Log($"Working resolution {maps.Width}x{maps.Height}");
        result.Stats = PbrMaps.Stats(maps.Roughness, maps.Metallic, maps.Height, maps.Width);
        var hasEmissive = maps.Selfillum is not null;
        if (options.GenerateVtf)
        {
            context.Check();
            Directory.CreateDirectory(outputDir);
            context.Log("Packing base, ARM and normal");
            Encode(ApplyOutputCap(PbrMaps.BakeExoBase(maps.Color, maps.Translucency, maps.Height, maps.Width), "color", options, context), Path.Combine(outputDir, name + "_base.vtf"), result, options, context);
            context.Check();
            Encode(ApplyOutputCap(PbrMaps.BakeArm(maps.Ao, maps.Roughness, maps.Metallic, maps.Heightmap, maps.Height, maps.Width), "color", options, context), Path.Combine(outputDir, name + "_arm.vtf"), result, options, context);
            context.Check();
            Encode(ApplyOutputCap(PbrMaps.BakeExoNormal(maps.Normal, maps.Height, maps.Width), "normal", options, context), Path.Combine(outputDir, name + "_normal.vtf"), result, options, context);
            if (hasEmissive)
            {
                context.Check();
                Encode(ApplyOutputCap(PbrMaps.BakeSelfillum(maps.Selfillum!), "selfillum", options, context), Path.Combine(outputDir, name + "_emissive.vtf"), result, options, context);
            }
        }
        if (options.GenerateVmt)
        {
            var emission = options.EmissionScale;
            if (hasEmissive && emission == 0.0)
            {
                emission = 1.0;
                context.Log("  $emissionscale 1.0 (emissive map present)");
            }
            var parallax = options.ParallaxScale;
            if (maps.Heightmap is not null && parallax == 0.0)
            {
                parallax = 0.03;
                context.Log("  $parallaxscale 0.03 (height map present)");
            }
            result.Vmt = Vmt.ExoPbr(name, materialPath, emission, parallax, options.AlphaBlend || options.Transparent, hasEmissive);
            result.Written.Add(result.Vmt.Write(Path.Combine(outputDir, name + ".vmt")));
            context.Log($"  wrote {name}.vmt");
        }
        return result;
    }

    /// <summary>Decodes a built material's VTFs back into PBR PNGs.</summary>
    /// <remarks>
    /// Exactly inverts the Phong exponent bake, which recovers roughness and metallic cleanly. Colour is the lossy direction: AO was
    /// multiplied into the same pixels with no second equation to separate it, so what comes out is the AO-baked albedo with the metal
    /// darkening removed. The bumpmap alpha is skipped for the same reason.
    /// </remarks>
    public static List<string> ExtractMaterial(IReadOnlyDictionary<string, string> sources, string outputDir, string name, ExtractOptions options, PortContext context)
    {
        Directory.CreateDirectory(outputDir);
        var targets = new List<string> { Path.Combine(outputDir, name + "_color.png"), Path.Combine(outputDir, name + "_normal.png") };
        if (sources.ContainsKey("phong"))
        {
            targets.Add(Path.Combine(outputDir, name + "_roughness.png"));
            targets.Add(Path.Combine(outputDir, name + "_metallic.png"));
        }
        if (!options.Overwrite && targets.All(File.Exists))
        {
            context.Log($"{name}: outputs exist");
            return [];
        }
        ByteImage? Decode(string role) => sources.TryGetValue(role, out var path) ? Textures.ClampBytes(Textures.DecodeVtf(path).Pixels, options.ClampSize) : null;
        var color = Decode("color");
        var normal = Decode("normal");
        var phong = Decode("phong");
        var written = new List<string>();
        FloatImage? metallic = null;
        if (phong is not null)
        {
            var red = Textures.ToFloat(phong.Channel(0));
            var roughness = PbrMaps.UnbakeRoughness(red);
            metallic = Textures.ToFloat(phong.Channel(1)).Clipped();
            written.Add(Textures.SaveScalarPng(roughness, Path.Combine(outputDir, name + "_roughness.png")));
            written.Add(Textures.SaveScalarPng(metallic, Path.Combine(outputDir, name + "_metallic.png")));
        }
        if (normal is not null)
        {
            var rgb = new ByteImage(normal.Height, normal.Width, 3);
            for (var i = 0; i < normal.Height * normal.Width; i++)
            {
                rgb.Data[i * 3] = normal.Data[i * 4];
                rgb.Data[i * 3 + 1] = options.InvertGreen ? (byte)(255 - normal.Data[i * 4 + 1]) : normal.Data[i * 4 + 1];
                rgb.Data[i * 3 + 2] = normal.Data[i * 4 + 2];
            }
            written.Add(Textures.SavePng(rgb, Path.Combine(outputDir, name + "_normal.png")));
        }
        if (color is not null)
        {
            var rgb = new ByteImage(color.Height, color.Width, 3);
            for (var i = 0; i < color.Height * color.Width; i++)
                for (var c = 0; c < 3; c++) rgb.Data[i * 3 + c] = color.Data[i * 4 + c];
            if (options.RecoverAlbedo && metallic is not null)
            {
                var albedo = PbrMaps.UnbakeAlbedo(Textures.ToFloat(rgb), metallic, options.MetalDiffuseSuppression);
                for (var i = 0; i < rgb.Data.Length; i++) rgb.Data[i] = (byte)(albedo.Data[i] * 255f + 0.5f);
            }
            written.Add(Textures.SavePng(rgb, Path.Combine(outputDir, name + "_color.png")));
            var alpha = color.Channel(3);
            if (options.WriteOpacity && alpha.Data.Any(value => value < 255))
                written.Add(Textures.SaveScalarPng(Textures.ToFloat(alpha), Path.Combine(outputDir, name + "_opacity.png")));
        }
        context.Log($"{name}: {written.Count} map(s)");
        return written;
    }
}
