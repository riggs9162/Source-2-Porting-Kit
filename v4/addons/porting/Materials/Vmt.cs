using System.Text;
using System.Text.RegularExpressions;

namespace PortingKit.Addons.Porting;

/// <summary>A generated VMT plus what the generator decided along the way.</summary>
public sealed record VmtResult(string Text, string Shader, OrderedDictionary<string, string> Params, List<string> Notes)
{
    /// <summary>Writes the file with Windows line endings, as the kit has always shipped them.</summary>
    public string Write(string path)
    {
        Fmt.WriteText(path, Text.Replace("\n", "\r\n"));
        return path;
    }
}

/// <summary>Generates VMTs.</summary>
/// <remarks>
/// A VMT is just KeyValues, but which keys are legal depends on the engine branch: <c>$phongalbedotint</c>, <c>$envmapfresnel</c> as a
/// float and <c>$blendtintbybasealpha</c> all arrived after the HL2 shaders shipped. Writing them for a
/// branch that predates them does not error: the engine silently ignores the key and the material looks wrong for reasons nothing
/// reports. So the branch table gates every parameter that is not universal, and anything absent is assumed HL2-era, because a
/// missing parameter costs fidelity while an illegal one costs a broken material. Builders return text rather than writing it.
/// </remarks>
public static partial class Vmt
{
    private static readonly HashSet<string> Modern = ["phong_albedo_tint", "envmap_fresnel_float", "blend_tint_by_base_alpha"];

    private static readonly Dictionary<string, HashSet<string>> BranchCapabilities = new()
    {
        ["hl2"] = [], ["source2013_sp"] = [], ["source2013_mp"] = Modern, ["gmod"] = Modern, ["tf2"] = Modern, ["l4d2"] = Modern
    };

    /// <summary>Parameters grouped into the comment sections a generated VMT is written in.</summary>
    private static readonly (string Title, string[] Keys)[] Sections =
    [
        ("Textures", ["$basetexture", "%rectanglemap", "$basetexture2", "$blendmodulatetexture", "%tooltexture", "$detail", "$detailscale", "$detailblendmode", "$detailblendfactor", "$bumpmap", "$bumpmap2", "$phongexponenttexture", "$texture1", "$texture2", "$texture3"]),
        ("Hammer size", ["$basetexturetransform", "$bumptransform", "$envmapmasktransform", "$decalscale"]),
        ("Shader", ["$emissionscale", "$blendemissionbycolor", "$parallaxscale", "$alphablend", "$cull"]),
        ("Phong", ["$phong", "$phongboost", "$phongexponentfactor", "$phongtint", "$phongalbedotint", "$phongalbedoboost", "$phongfresnelranges"]),
        ("Environment map", ["$envmap", "$envmapmask", "$envmaptint", "$envmapcontrast", "$envmapsaturation", "$envmapfresnel", "$normalmapalphaenvmapmask", "$basetexturenoenvmap", "$basetexture2noenvmap", "$envmaplightscale"]),
        ("Rim light", ["$rimlight", "$rimlightexponent", "$rimlightboost", "$rimmask"]),
        ("Transparency", ["$translucent", "$alphatest", "$alphatestreference", "$nocull"]),
        ("Tint (colourable prop)", ["$color2", "$blendtintbybasealpha", "$blendtintcoloroverbase"]),
        ("Self-illumination", ["$selfillum", "$selfillummask", "$selfillumtint"]),
        ("Emissive blend", ["$EmissiveBlendEnabled", "$EmissiveBlendStrength", "$EmissiveBlendTexture", "$EmissiveBlendBaseTexture", "$EmissiveBlendFlowTexture", "$EmissiveBlendTint", "$EmissiveBlendScrollVector"]),
        ("Surface", ["$surfaceprop", "$halflambert", "$model"])
    ];

    /// <summary>VMT texture keys mapped to the role names the material tools use.</summary>
    private static readonly Dictionary<string, string> TextureKeys = new()
    {
        ["$basetexture"] = "color", ["$bumpmap"] = "normal", ["$phongexponenttexture"] = "phong", ["$envmapmask"] = "envmask", ["$selfillummask"] = "selfillum"
    };

    public static HashSet<string> Capabilities(string branch) => BranchCapabilities.GetValueOrDefault(branch) ?? BranchCapabilities["hl2"];

    /// <summary>Writes a texture scale with enough digits that a face hundreds of repeats from its origin still lands on the same texel.</summary>
    private static string Ratio(double value) => value.ToString("0.#########", System.Globalization.CultureInfo.InvariantCulture);

    public static string Number(double value) => MaterialDefaults.Fixed(value, 3).TrimEnd('0').TrimEnd('.');

    private static string Vec3(IEnumerable<double> values) => "[" + string.Join(" ", values.Select(Number)) + "]";

    /// <summary>Formats a parameter dictionary as VMT text, grouped into comment sections.</summary>
    /// <remarks><paramref name="trailer"/> lines are emitted inside the shader block after the parameters, for nested blocks that are not key and value pairs.</remarks>
    public static string Render(string shader, OrderedDictionary<string, string> parameters, IReadOnlyList<string>? header = null, IReadOnlyList<string>? trailer = null)
    {
        var lines = (header ?? []).Select(line => "// " + line).ToList();
        if (lines.Count > 0) lines.Add("");
        lines.Add($"\"{shader}\"");
        lines.Add("{");
        var emitted = new HashSet<string>();
        foreach (var (title, keys) in Sections)
        {
            var present = keys.Where(parameters.ContainsKey).ToArray();
            if (present.Length == 0) continue;
            if (emitted.Count > 0) lines.Add("");
            lines.Add("    // " + title);
            foreach (var key in present)
            {
                lines.Add($"    \"{key}\" \"{parameters[key]}\"");
                emitted.Add(key);
            }
        }
        var extra = parameters.Keys.Where(key => !emitted.Contains(key)).ToArray();
        if (extra.Length > 0)
        {
            lines.Add("");
            lines.Add("    // Other parameters");
            foreach (var key in extra) lines.Add($"    \"{key}\" \"{parameters[key]}\"");
        }
        if (trailer is { Count: > 0 })
        {
            lines.Add("");
            lines.AddRange(trailer.Select(line => "    " + line));
        }
        lines.Add("}");
        return string.Join("\n", lines) + "\n";
    }

    /// <summary>Builds a stock-shader VMT that fakes PBR with Phong and a cubemap.</summary>
    /// <remarks>
    /// <para>The <c>emit</c> flags gate whole parameter blocks. Turn one off when the source had no matching signal: no roughness or
    /// metallic means no Phong, a flat normal means no bumpmap. Skip the corresponding VTF too, so the VMT never references a file
    /// that was not written.</para>
    /// <para>Bump-mapped VertexLitGeneric uses the normal alpha for its reflection mask; its stock Phong path never loads the separate
    /// envmap mask, so that texture can stay an intermediate artifact but is not referenced.</para>
    /// <para><paramref name="emitBumpmap"/> takes Phong down with it: Phong shades against the bumpmap's normal and is ignored without
    /// one. That is also the shape a prop_static wants, since every branch before the CS:GO engine discards VRAD's baked per-vertex
    /// lighting on a model carrying $bumpmap, $normalmap or $phong on any skin. $envmap survives, needing no tangent normal.</para>
    /// <para>Brush reflections take only $envmap and their mask. The mask already carries the reflection's full strength, and the engine
    /// reads $envmaptint in gamma space, so 0.16 is really 0.018 and multiplying it in leaves about a thousandth of the cubemap.
    /// $envmaplightscale dims reflections by the lightmap, which blacks them out in a dark room, and Garry's Mod's brush shader has
    /// no $envmapfresnel. $envmapcontrast and $envmapsaturation only restated their defaults.</para>
    /// <para>VertexLitGeneric reads $envmaptint as linear, unlike the brush shader: measured in Garry's Mod, a tint of 0.5 returns half
    /// of a tint of one, not the fifth a gamma conversion would leave. So the reflection colour is written as it was computed.</para>
    /// <para><paramref name="mappingScale"/> is how many times larger the colour texture is than the size the maps were built with. Every
    /// texture the shader samples then repeats that many times over, so faces measured against the smaller size keep their scale and
    /// shifts; a decal shrinks by it instead. <see cref="MaterialOptions.ToolSize"/> says why.</para>
    /// <para>Brushes get no Phong block. Garry's Mod's brush shader has no $phongexponenttexture, $phongboost or $phongfresnelranges, and
    /// its own $phong only answers a cascaded-shadow key light that stock Garry's Mod does not have.</para>
    /// <para><paramref name="tintable"/> enables the colourable-prop block; the mask must already be baked into basetexture alpha, and
    /// the entity's render colour then tints only the masked regions with no proxy. It is skipped when the branch lacks the
    /// parameter, the shader is not VertexLitGeneric, or $selfillum, $translucent or $alphatest would break the shader combo.</para>
    /// </remarks>
    public static VmtResult FakePbr(string materialName, string materialPath, string shader = "VertexLitGeneric", string branch = "gmod", string envmap = "env_cubemap",
        MaterialStats? stats = null, bool emitBumpmap = true, bool emitPhong = true, bool emitEnvmap = true, bool hasEnvmapMask = true, string surfaceprop = "",
        bool tintable = false, double metalDiffuseSuppression = MaterialDefaults.MetalDiffuseSuppression, OrderedDictionary<string, string>? extra = null, (double Across, double Down)? mappingScale = null,
        IReadOnlyList<string>? trailer = null)
    {
        var capabilities = Capabilities(branch);
        var vertexLit = shader == "VertexLitGeneric";
        var lightmapped = shader == "LightmappedGeneric";
        var notes = new List<string>();
        var averageRoughness = stats?.AvgRoughness ?? 0.5;
        var averageMetallic = stats?.AvgMetallic ?? 0.0;
        var roughDielectric = stats?.IsRoughDielectric ?? false;
        var colour = $"{materialPath}/{materialName}_color";
        var parameters = new OrderedDictionary<string, string> { ["$basetexture"] = colour };
        var decal = extra?.GetValueOrDefault("$decal") == "1";
        var transform = mappingScale is var (across, down) && !decal ? $"center 0 0 scale {Ratio(across)} {Ratio(down)} rotate 0 translate 0 0" : null;
        if (transform is not null) parameters["$basetexturetransform"] = transform;
        if (mappingScale is var (decalAcross, _) && decal) parameters["$decalscale"] = Ratio(1.0 / decalAcross);
        if (emitBumpmap) parameters["$bumpmap"] = $"{materialPath}/{materialName}_normal";
        if (emitBumpmap && transform is not null) parameters["$bumptransform"] = transform;
        if (emitBumpmap && emitPhong && vertexLit)
        {
            parameters["$phong"] = "1";
            parameters["$phongexponenttexture"] = $"{materialPath}/{materialName}_phong";
            parameters["$phongboost"] = Number(stats?.PhongBoost ?? 1.0);
            parameters["$phongfresnelranges"] = FresnelRanges(averageMetallic);
            if (capabilities.Contains("phong_albedo_tint"))
            {
                parameters["$phongalbedotint"] = "1";
                var keep = 1.0 - Math.Clamp(metalDiffuseSuppression, 0.0, 0.95);
                if (keep < 1.0) parameters["$phongalbedoboost"] = Number(1.0 / keep);
            }
            else parameters["$phongtint"] = "[1 1 1]";
            if (stats?.HasMetal == true)
            {
                parameters["$rimlight"] = "1";
                parameters["$rimlightexponent"] = "4";
                parameters["$rimlightboost"] = "1";
                parameters["$rimmask"] = "1";
            }
        }
        if (emitEnvmap && !roughDielectric)
        {
            parameters["$envmap"] = envmap;
            if (!lightmapped)
            {
                var tint = emitBumpmap ? stats?.EnvmapTint ?? [0.04, 0.04, 0.04] : [1.0 / 3.0, 1.0 / 3.0, 1.0 / 3.0];
                parameters["$envmaptint"] = Vec3(tint.Select(channel => Math.Clamp(channel, 0.0, 1.0)));
                parameters["$envmapcontrast"] = "0";
                parameters["$envmapsaturation"] = "1";
            }
            if (emitBumpmap) parameters["$normalmapalphaenvmapmask"] = "1";
            if (hasEnvmapMask && !emitBumpmap) parameters["$envmapmask"] = $"{materialPath}/{materialName}_envmask";
            if (hasEnvmapMask && !emitBumpmap && transform is not null) parameters["$envmapmasktransform"] = transform;
            else if (hasEnvmapMask) notes.Add(lightmapped ? "envmap mask packed into the bumpmap alpha; the shader discards $envmapmask beside a $bumpmap" : "envmap mask uses bumpmap alpha");
            if (!lightmapped && capabilities.Contains("envmap_fresnel_float")) parameters["$envmapfresnel"] = "1.0";
        }
        else if (emitEnvmap && roughDielectric) notes.Add("envmap skipped: rough dielectric, nothing would reflect");
        if (vertexLit)
        {
            parameters["$halflambert"] = "0";
            parameters["$model"] = "1";
        }
        if (surfaceprop.Trim().Length > 0) parameters["$surfaceprop"] = surfaceprop.Trim();
        if (extra is not null)
            foreach (var (key, value) in extra) parameters[key] = value;
        if (tintable)
        {
            var conflicts = new[] { "$selfillum", "$translucent", "$alphatest" }.Where(key => parameters.GetValueOrDefault(key, "0").Trim() == "1").ToArray();
            if (!capabilities.Contains("blend_tint_by_base_alpha")) notes.Add($"tint skipped: '{branch}' has no $blendtintbybasealpha");
            else if (!vertexLit) notes.Add($"tint skipped: $blendtintbybasealpha is VertexLitGeneric-only, shader is '{shader}'");
            else if (conflicts.Length > 0) notes.Add("tint skipped: conflicts with " + string.Join(", ", conflicts));
            else
            {
                parameters["$color2"] = "[1 1 1]";
                parameters["$blendtintbybasealpha"] = "1";
                parameters["$blendtintcoloroverbase"] = "0";
                notes.Add("tint on: mask in basetexture alpha, white = tinted");
            }
        }
        var header = new List<string>
        {
            "Generated by Source 2 Porting Kit - Fake PBR",
            $"Material: {materialPath}/{materialName}",
            $"Branch: {branch}   Shader: {shader}",
            $"Approximation from metallic={MaterialDefaults.Fixed(averageMetallic, 3)} roughness={MaterialDefaults.Fixed(averageRoughness, 3)}; not energy-conserving"
        };
        if (vertexLit && !emitBumpmap) header.Add("No $bumpmap, and no $phong with it - a prop_static using this keeps its baked lighting");
        header.AddRange(notes);
        return new(Render(shader, parameters, header, trailer), shader, parameters, notes);
    }

    /// <summary>The parameters every decal needs, whatever draws it.</summary>
    /// <remarks>The game fades a decal or an overlay out through its vertex alpha, which the shader ignores unless it is told to read it.
    /// Nearly every stock decal sets both vertex switches, except those of DecalModulate, which has no use for them.</remarks>
    public static OrderedDictionary<string, string> DecalParams(double? scale, bool modulates = false)
    {
        var parameters = new OrderedDictionary<string, string> { ["$decal"] = "1" };
        if (!modulates) (parameters["$vertexcolor"], parameters["$vertexalpha"]) = ("1", "1");
        if (scale is { } units) parameters["$decalscale"] = Ratio(units);
        return parameters;
    }

    /// <summary>Builds a decal that multiplies or adds to the surface under it.</summary>
    public static VmtResult Decal(string materialName, string materialPath, bool additive, double scale, IReadOnlyList<string> notes)
    {
        var shader = additive ? "UnlitGeneric" : "DecalModulate";
        var parameters = new OrderedDictionary<string, string> { ["$basetexture"] = $"{materialPath}/{materialName}_color" };
        foreach (var (key, value) in DecalParams(scale, !additive)) parameters[key] = value;
        if (additive) parameters["$additive"] = "1";
        var header = new List<string> { "Generated by Source 2 Porting Kit - decal", $"Material: {materialPath}/{materialName}" };
        header.AddRange(notes);
        return new(Render(shader, parameters, header), shader, parameters, [.. notes]);
    }

    /// <summary>Builds the stock material that blends two brush layers by the alpha painted on a displacement.</summary>
    /// <remarks>
    /// <para>Each layer's reflection mask stays in its own normal alpha, because the shader blends that alpha with the normal whenever it has
    /// a <paramref name="mask"/>. A layer with no reflection turns its share off with its noenvmap switch, since its alpha would otherwise
    /// read as fully reflective.</para>
    /// <para>Nothing here may set $basetexturetransform, $bumptransform or $detail. Any of them leaves the shader's fast path, and outside it
    /// the mask's texture coordinates come from a constant the shader only sets for $maskedblending, so the mask would read whatever was
    /// left in that register.</para>
    /// </remarks>
    public static VmtResult Blend(string materialName, string materialPath, string baseTexture, string baseTexture2, string? mask, string? bumpmap, string? bumpmap2,
        string? envmap, bool firstReflects, bool secondReflects, string surfaceprop, IEnumerable<string> notes, string? rectangleMap = null)
    {
        const string Shader = "WorldVertexTransition";
        var parameters = new OrderedDictionary<string, string> { ["$basetexture"] = baseTexture, ["$basetexture2"] = baseTexture2 };
        if (rectangleMap is not null) parameters["%rectanglemap"] = rectangleMap;
        if (mask is not null) parameters["$blendmodulatetexture"] = mask;
        if (bumpmap is not null && bumpmap2 is not null)
        {
            parameters["$bumpmap"] = bumpmap;
            parameters["$bumpmap2"] = bumpmap2;
        }
        if (envmap is not null && mask is not null && bumpmap is not null && (firstReflects || secondReflects))
        {
            parameters["$envmap"] = envmap;
            parameters["$normalmapalphaenvmapmask"] = "1";
            if (!firstReflects) parameters["$basetexturenoenvmap"] = "1";
            if (!secondReflects) parameters["$basetexture2noenvmap"] = "1";
        }
        if (surfaceprop.Trim().Length > 0) parameters["$surfaceprop"] = surfaceprop.Trim();
        var header = new List<string>
        {
            "Generated by Source 2 Porting Kit - painted blend",
            $"Material: {materialPath}/{materialName}",
            "Use on a displacement and paint its alpha: 0 shows the first layer, 255 the second. A plain brush shows the first layer."
        };
        var list = notes.ToList();
        header.AddRange(list);
        return new(Render(Shader, parameters, header), Shader, parameters, list);
    }

    /// <summary>Picks <c>$phongfresnelranges</c> from the material's average character.</summary>
    /// <remarks>The three numbers scale Phong, and with $envmapfresnel the cubemap, at facing, mid and grazing angles. The mask already
    /// holds each pixel's facing reflectance, so facing is one. A metal's reflectance barely changes with angle, while a dielectric's
    /// climbs steeply towards grazing, so a non-metal brightens to three times its facing value at the edges.</remarks>
    private static string FresnelRanges(double averageMetallic)
    {
        var metal = Math.Clamp(averageMetallic, 0.0, 1.0);
        return Vec3([1.0, 1.5 - 0.5 * metal, 3.0 - 2.0 * metal]);
    }

    /// <summary>Brush emission through LightmappedGeneric's $selfillum, with the glow mask in the base texture's alpha.</summary>
    /// <remarks>Verified in Garry's Mod: LightmappedGeneric ignores $selfillummask and draws detail blend mode 5 like mode 0, which turns
    /// every unlit pixel of the surface black, so the mask has to ride in the base alpha. The shader lerps the lit colour towards
    /// base × $selfillumtint by that alpha, so the tint carries the glow's colour and brightness.</remarks>
    public static OrderedDictionary<string, string> BrushSelfillumParams(IReadOnlyList<double>? tint = null, double brightness = 1.0) => new()
    {
        ["$selfillum"] = "1",
        ["$selfillumtint"] = Vec3((tint ?? [1.0, 1.0, 1.0]).Select(channel => Math.Max(0.0, channel * brightness)))
    };

    /// <summary>Brush emission for a transparent brush, whose base alpha already holds its opacity: an additive detail layer.</summary>
    /// <remarks>Detail blend mode 1 adds the glow to the colour before lighting, so it shows only where the surface is lit. It is the
    /// closest LightmappedGeneric offers once the base alpha is taken, because mode 5 is drawn like mode 0 on brushes.</remarks>
    public static OrderedDictionary<string, string> BrushGlowDetailParams(string glowPath, IReadOnlyList<double>? tint = null, double brightness = 1.0) => new()
    {
        ["$detail"] = glowPath,
        ["$detailblendmode"] = "1",
        ["$detailblendfactor"] = "1",
        ["$detailscale"] = "1",
        ["$detailtint"] = Vec3((tint ?? [1.0, 1.0, 1.0]).Select(channel => Math.Max(0.0, channel * brightness)))
    };

    /// <summary>Builds the glow parameters for one of the three techniques.</summary>
    /// <remarks>
    /// <c>selfillum</c> is classic $selfillum with $selfillummask, folding brightness into $selfillumtint because older branches lack
    /// $selfillummaskscale; it is incompatible with $translucent on some branches and breaks the $blendtintbybasealpha combo.
    /// <c>emissiveblend</c> uses the $EmissiveBlend family with the glow mask as emission source and coexists with $translucent and
    /// $phong. <c>emissiveblend_basecolor</c> makes the base colour the emission source and the mask decide where it glows.
    /// $EmissiveBlendStrength clamps to one in the shader, so anything brighter rides along in the tint, and $EmissiveBlendTexture is
    /// required even when the glow is static, with stock white the recommended placeholder.
    /// </remarks>
    public static OrderedDictionary<string, string> SelfillumParams(string glowPath, string baseColorPath, string mode = "selfillum", IReadOnlyList<double>? tint = null, double brightness = 1.0)
    {
        tint ??= [1.0, 1.0, 1.0];
        mode = string.IsNullOrEmpty(mode) ? "selfillum" : mode.ToLowerInvariant();
        var parameters = new OrderedDictionary<string, string>();
        if (mode is "emissiveblend" or "emissiveblend_basecolor")
        {
            parameters["$EmissiveBlendEnabled"] = "1";
            var value = Math.Max(0.0, brightness);
            parameters["$EmissiveBlendStrength"] = MaterialDefaults.Fixed(Math.Min(1.0, value), 3);
            var scale = Math.Max(1.0, value);
            if (mode == "emissiveblend_basecolor")
            {
                parameters["$EmissiveBlendTexture"] = glowPath;
                parameters["$EmissiveBlendBaseTexture"] = baseColorPath;
            }
            else
            {
                parameters["$EmissiveBlendTexture"] = "vgui/white";
                parameters["$EmissiveBlendBaseTexture"] = glowPath;
            }
            parameters["$EmissiveBlendFlowTexture"] = "vgui/white";
            parameters["$EmissiveBlendTint"] = Vec3(tint.Select(component => Math.Max(0.0, component * scale)));
            parameters["$EmissiveBlendScrollVector"] = "[0 0]";
            return parameters;
        }
        parameters["$selfillum"] = "1";
        parameters["$selfillummask"] = glowPath;
        var scaled = tint.Select(component => Math.Max(0.0, component * brightness)).ToArray();
        if (!scaled.SequenceEqual([1.0, 1.0, 1.0])) parameters["$selfillumtint"] = Vec3(scaled);
        return parameters;
    }

    /// <summary>Builds a VMT for the ExoPBR <c>screenspace_general_8tex</c> shader.</summary>
    /// <remarks>
    /// This is a real PBR shader, so the VMT is short: $basetexture holds albedo and opacity, $texture1 the ARM map (R AO, G roughness,
    /// B metallic, A height), $texture2 the normal in DirectX convention, and $texture3 the emission gated by $emissionscale. The shader
    /// is driven by a material proxy, a nested block rather than a key and value pair, hence the trailer.
    /// </remarks>
    public static VmtResult ExoPbr(string materialName, string materialPath, double emissionScale = 0.0, double parallaxScale = 0.0, bool alphaBlend = false, bool hasEmissive = false)
    {
        const string Shader = "screenspace_general_8tex";
        var parameters = new OrderedDictionary<string, string>
        {
            ["$basetexture"] = $"{materialPath}/{materialName}_base",
            ["$texture1"] = $"{materialPath}/{materialName}_arm",
            ["$texture2"] = $"{materialPath}/{materialName}_normal"
        };
        if (hasEmissive) parameters["$texture3"] = $"{materialPath}/{materialName}_emissive";
        if (emissionScale != 0.0)
        {
            parameters["$emissionscale"] = Number(emissionScale);
            parameters["$blendemissionbycolor"] = "1";
        }
        if (parallaxScale != 0.0) parameters["$parallaxscale"] = Number(parallaxScale);
        if (alphaBlend) parameters["$alphablend"] = "1";
        parameters["$model"] = "1";
        parameters["$cull"] = "1";
        string[] header = ["Generated by Source 2 Porting Kit - Exo PBR", $"Material: {materialPath}/{materialName}"];
        string[] trailer = ["\"Proxies\"", "{", "    ExoPBR {}", "}"];
        return new(Render(Shader, parameters, header, trailer), Shader, parameters, []);
    }

    [GeneratedRegex("^\"?\\s*(\\$[A-Za-z_][A-Za-z_0-9]*)\\s*\"?\\s+\"?([^\"\\s{}]+)\"?")]
    private static partial Regex TexturePattern();

    /// <summary>Pulls the texture references out of an existing VMT, keyed by role.</summary>
    /// <remarks>Comments are stripped per line and the first value for a key wins, which is how the engine itself reads a VMT. The pattern tolerates unquoted keys and the trailing whitespace real VMTs sometimes carry inside the quotes.</remarks>
    public static Dictionary<string, string> ReadTextureRefs(string path)
    {
        var references = new Dictionary<string, string>();
        string text;
        try
        {
            text = Encoding.UTF8.GetString(File.ReadAllBytes(path));
        }
        catch (IOException)
        {
            return references;
        }
        foreach (var raw in KeyValues.Lines(text))
        {
            var cut = raw.IndexOf("//", StringComparison.Ordinal);
            var line = (cut >= 0 ? raw[..cut] : raw).Trim();
            if (line.Length == 0 || line is "{" or "}") continue;
            var match = TexturePattern().Match(line);
            if (!match.Success || !TextureKeys.TryGetValue(match.Groups[1].Value.ToLowerInvariant(), out var role) || references.ContainsKey(role)) continue;
            references[role] = match.Groups[2].Value;
        }
        return references;
    }

    /// <summary>Turns a VMT texture reference into a real <c>.vtf</c> path.</summary>
    /// <remarks>References are relative to the game's materials folder, which may or may not be near the folder being scanned, so this tries the VMT's own directory, the scan root, and any materials ancestor.</remarks>
    public static string? ResolveTextureRef(string reference, string vmtDirectory, string? searchRoot = null)
    {
        var cleaned = reference.Replace('\\', '/').Trim();
        if (cleaned.Length == 0) return null;
        var stem = cleaned.EndsWith(".vtf", StringComparison.OrdinalIgnoreCase) ? cleaned[..^4] : cleaned;
        var candidates = new List<string>
        {
            Path.Combine(vmtDirectory, stem[(stem.LastIndexOf('/') + 1)..] + ".vtf"),
            Path.Combine(vmtDirectory, stem + ".vtf")
        };
        if (searchRoot is not null) candidates.Add(Path.Combine(searchRoot, stem + ".vtf"));
        if (MaterialsRoot(vmtDirectory) is { } materials) candidates.Add(Path.Combine(materials, stem + ".vtf"));
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string? MaterialsRoot(string start)
    {
        for (var parent = Path.GetFullPath(start); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent)!)
        {
            if (Path.GetFileName(parent).Equals("materials", StringComparison.OrdinalIgnoreCase)) return parent;
            var candidate = Path.Combine(parent, "materials");
            if (Directory.Exists(candidate)) return candidate;
        }
        return null;
    }
}
