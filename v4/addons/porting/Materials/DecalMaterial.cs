using System.Globalization;
using System.Text.RegularExpressions;

namespace PortingKit.Addons.Porting;

/// <summary>How a Source 2 decal or overlay is combined with the surface under it.</summary>
public enum DecalBlend
{
    /// <summary>Lit colour over the surface by opacity, which LightmappedGeneric's $translucent does.</summary>
    Translucent,

    /// <summary>Twice the surface times the colour; mid-grey changes nothing.</summary>
    Mod2x,

    /// <summary>The surface times the colour; white changes nothing.</summary>
    Multiply,

    /// <summary>The colour added to the surface.</summary>
    Additive,

    /// <summary>The surface plus the surface times the colour, which Half-Life: Alyx draws its glowing Vortigaunt murals with.</summary>
    ModThenAdd,

    /// <summary>The surface multiplied by a tinted, reflective layer of fluid.</summary>
    Liquid
}

/// <summary>Reads what is particular to Source 2 decals and builds the ones LightmappedGeneric cannot draw.</summary>
/// <remarks>
/// <para>The numbers behind F_BLEND_MODE differ by shader. Their feature lists name them: vr_projected_decals has Translucent, Mod2X, Emissive
/// and Liquid, and vr_static_overlay has Opaque, Translucent, Alpha Test, Mod2x, Additive, Multiply and ModThenAdd.</para>
/// <para>A blend that multiplies the surface becomes DecalModulate, which draws twice the surface times the texture. That shader blends in gamma
/// space while Source 2 blends in linear space, so the factor is converted: a linear factor f is the texture value half of f to the power 1/2.2.
/// Opacity is baked in, as Source 2's pixel shader does, by moving the factor towards the value that changes nothing.</para>
/// <para>These textures stay uncompressed. Block compression cannot store the neutral grey exactly, and the decal's whole rectangle would
/// then show as a faint square on the wall.</para>
/// </remarks>
public static partial class DecalMaterial
{
    private const string ProjectedShader = "vr_projected_decals.vfx";
    private const string OverlayShader = "vr_static_overlay.vfx";
    private const double Gamma = 2.2;

    /// <summary>World units per texture pixel for a decal that names no size, the scale Hammer gives a new face and most stock decals use.</summary>
    private const double DefaultScale = 0.25;

    /// <summary>The linear brightness of the wall a <see cref="DecalBlend.ModThenAdd"/> glow is worked out for, since Source 1 cannot multiply it by the real one.</summary>
    private const double GlowSurface = 0.05;

    [GeneratedRegex(@"(^|[_\W])(decal|decals|overlay)([_\W]|$)")]
    private static partial Regex DecalName();

    /// <summary>Whether a material is drawn over another surface rather than being one.</summary>
    /// <remarks>Alyx has two decal shaders, but most of its hand-placed wear is vr_complex with F_OVERLAY. A few see-through vr_complex materials
    /// lack that flag and only say it in their name or folder.</remarks>
    public static bool Is(string shader, IReadOnlyDictionary<string, string> flags, string path, bool transparent)
    {
        if (shader.Contains("decal") || shader.Contains("overlay") || flags.GetValueOrDefault("F_OVERLAY") == "1") return true;
        var folder = Path.GetFileName(Path.GetDirectoryName(path)) ?? "";
        return transparent && shader == "vr_complex.vfx" && (folder == "decals" || DecalName().IsMatch(Path.GetFileNameWithoutExtension(path).ToLowerInvariant()));
    }

    /// <summary>The blend a decal shader's F_BLEND_MODE selects. Other shaders say it with their own flags and count as translucent.</summary>
    public static DecalBlend BlendOf(string shader, IReadOnlyDictionary<string, string> flags) => (shader, flags.GetValueOrDefault("F_BLEND_MODE", "0")) switch
    {
        (ProjectedShader, "1") or (OverlayShader, "3") => DecalBlend.Mod2x,
        (ProjectedShader, "2") or (OverlayShader, "4") => DecalBlend.Additive,
        (ProjectedShader, "3") => DecalBlend.Liquid,
        (OverlayShader, "5") => DecalBlend.Multiply,
        (OverlayShader, "6") => DecalBlend.ModThenAdd,
        _ when flags.GetValueOrDefault("F_OVERLAY") == "1" && flags.GetValueOrDefault("F_UNLIT") == "1" && flags.GetValueOrDefault("F_ADDITIVE_BLEND") == "1" => DecalBlend.Additive,
        _ => DecalBlend.Translucent
    };

    /// <summary>How much steeper a projected decal's opacity is under the Cutoff alpha mode, or null in the simple mode.</summary>
    /// <remarks>The shader divides the opacity by g_flAlphaCutoffSoftness after adding the fade, so an unfaded decal is solid wherever its map
    /// reaches the softness. The way it shrinks while fading has no Source 1 counterpart.</remarks>
    public static double? CutoffScale(IReadOnlyDictionary<string, string> flags, Func<string, double?> scalar) =>
        flags.GetValueOrDefault("F_ALPHA_MODE") == "1" && scalar("g_flAlphaCutoffSoftness") is > 0.0 and var softness ? 1.0 / softness : null;

    /// <summary>The width in world units the material asks for, or null when it names none.</summary>
    /// <remarks>DecalWorldWidth is what the game sizes an impact decal with. WorldMappingWidth is the same size rounded for Hammer.</remarks>
    public static double? WorldWidth(string text)
    {
        foreach (var key in new[] { "DecalWorldWidth", "WorldMappingWidth" })
        {
            var match = Regex.Match(text, "\"" + key + "\"\\s+\"(?<value>[0-9.]+)\"");
            if (match.Success && double.TryParse(match.Groups["value"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var width) && width > 0) return width;
        }
        return null;
    }

    /// <summary>The $decalscale that gives a shipped texture its authored width, or the default scale of the texture it was made from.</summary>
    /// <remarks>A decal is one unit per texture pixel times $decalscale, so a smaller texture needs a larger scale to cover the same wall.</remarks>
    public static double Scale(VmatEntry entry, int width)
    {
        if (entry.DecalWidth is { } authored) return authored / width;
        var maps = entry.Resolved.GetValueOrDefault("color") is { } colour ? [colour] : entry.Resolved.Values.ToArray();
        return maps.Select(path => SourceImage.ProbeFile(path).Width).DefaultIfEmpty(width).Max() * DefaultScale / width;
    }

    /// <summary>Whether the material names an opacity map its pack does not hold. Without it the decal would be a solid rectangle.</summary>
    public static bool LostOpacity(VmatEntry entry) => !entry.Has("translucency") && entry.Authored.TryGetValue("TextureTranslucency", out var path) && !path.TrimStart().StartsWith('[');

    /// <summary>Whether the blend needs a texture and shader of its own instead of the ordinary brush material.</summary>
    public static bool NeedsOwnShader(DecalBlend blend) => blend is not (DecalBlend.Translucent or DecalBlend.Liquid);

    /// <summary>Builds a decal that multiplies or adds to the surface under it.</summary>
    public static MaterialResult Build(VmatEntry entry, string outputDir, string materialPath, MaterialOptions options, PortContext context)
    {
        var source = entry.ToSource(includeTint: false);
        options.EmitNormal = false;
        var maps = MaterialBuilder.LoadMaps(source, options, context);
        var result = new MaterialResult(entry.Name, materialPath, outputDir) { Width = maps.Width, Height = maps.Height };
        var adds = entry.DecalBlend is DecalBlend.Additive or DecalBlend.ModThenAdd;
        var pixels = adds ? Glow(entry, maps) : Factor(entry, maps);
        Directory.CreateDirectory(outputDir);
        var texture = Path.Combine(outputDir, entry.Name + "_color.vtf");
        Textures.EncodeVtf(pixels, texture, adds ? VtfFormat.DXT1 : VtfFormat.BGR888);
        result.Written.Add(texture);
        result.Notes.Add(entry.DecalBlend switch
        {
            DecalBlend.Mod2x => "Mod2x decal drawn with DecalModulate; its opacity is baked into the colour",
            DecalBlend.Multiply => "Multiply decal drawn with DecalModulate; its opacity is baked into the colour" + (entry.Lit ? ", and its highlights are not reproduced" : ""),
            DecalBlend.Additive => "Emissive decal drawn with UnlitGeneric and $additive; its opacity and brightness are baked into the colour",
            _ => "Source 2 multiplies this glow by the lit wall; Source 1 adds a fixed glow worked out for a dim wall, so it does not follow the light"
        });
        result.Vmt = Vmt.Decal(entry.Name, materialPath, adds, Scale(entry, maps.Width), result.Notes);
        result.Written.Add(result.Vmt.Write(Path.Combine(outputDir, entry.Name + ".vmt")));
        return result;
    }

    /// <summary>What a decal loses or changes on the way to Source 1, for the port's report.</summary>
    public static IEnumerable<string> Adaptations(VmatEntry entry)
    {
        if (entry.OpacityScale is > 1.0) yield return "Cutoff alpha mode baked at full strength; the decal fades evenly instead of shrinking";
        yield return "Source 2 projected decal adapted to a Source 1 decal/overlay";
        if (entry.DecalWidth is null) yield return $"No authored size: $decalscale gives {DefaultScale.ToString(CultureInfo.InvariantCulture)} units for each pixel of the original texture";
        if (entry.Has("normal") && !NeedsOwnShader(entry.DecalBlend)) yield return "Normal map baked into the colour as light relief: a decal's $bumpmap needs bumped lightmaps from the surface it lands on";
        if (entry.DecalBlend == DecalBlend.Liquid) yield return "Liquid blend adapted to $translucent; the fluid does not multiply the surface under it";
    }

    private static double Opacity(VmatEntry entry, LoadedMaps maps, int pixel)
    {
        var alpha = maps.Translucency is { } map ? map.Data[pixel * map.Channels] : maps.Color.Channels >= 4 && entry.Resolved.ContainsKey("color") ? maps.Color.Data[pixel * maps.Color.Channels + 3] : 1.0;
        return Math.Clamp(alpha * (entry.OpacityScale ?? 1.0), 0.0, 1.0);
    }

    /// <summary>What DecalModulate must hold to change the surface as the Source 2 blend does.</summary>
    /// <remarks>vr_projected_decals stores a Mod2x colour as plain numbers, so 128 is neutral there. vr_static_overlay stores the same mode as an
    /// sRGB colour, where 128 darkens; both are kept as the shaders read them.</remarks>
    private static ByteImage Factor(VmatEntry entry, LoadedMaps maps)
    {
        var multiply = entry.DecalBlend == DecalBlend.Multiply;
        var plain = entry.Shader == ProjectedShader;
        var neutral = multiply ? 1.0 : 0.5;
        var output = new ByteImage(maps.Height, maps.Width, 3);
        for (var i = 0; i < maps.Width * maps.Height; i++)
        {
            var opacity = Opacity(entry, maps, i);
            for (var c = 0; c < 3; c++)
            {
                double colour = maps.Color.Data[i * maps.Color.Channels + c];
                var factor = neutral + ((plain ? colour : Linear(colour)) - neutral) * opacity;
                output.Data[i * 3 + c] = Byte(0.5 * Math.Pow(Math.Max(0.0, factor / neutral), 1.0 / Gamma));
            }
        }
        return output;
    }

    /// <summary>The light an emissive decal adds, kept in hue where it is brighter than a texture can hold.</summary>
    private static ByteImage Glow(VmatEntry entry, LoadedMaps maps)
    {
        var modulated = entry.DecalBlend == DecalBlend.ModThenAdd;
        var selfillum = Math.Pow(2.0, entry.SelfillumBrightness ?? 0.0) * (entry.SelfillumScale ?? 1.0);
        var brightness = modulated ? selfillum * GlowSurface : entry.Shader == ProjectedShader ? Math.Pow(2.0, entry.EmissiveBrightness ?? 0.0) : 1.0 + (entry.Selfillum ? selfillum : 0.0);
        var glowTint = modulated ? entry.SelfillumTint : entry.EmissiveTint;
        var albedo = entry.SelfillumAlbedoFactor ?? 0.0;
        var output = new ByteImage(maps.Height, maps.Width, 3);
        Span<double> light = stackalloc double[3];
        for (var i = 0; i < maps.Width * maps.Height; i++)
        {
            var opacity = Opacity(entry, maps, i);
            var peak = 1.0;
            for (var c = 0; c < 3; c++)
            {
                var colour = Linear(maps.Color.Data[i * maps.Color.Channels + c]);
                var glow = modulated ? Mask(maps.Selfillum, i, c) * (1.0 + (colour - 1.0) * albedo) : colour;
                light[c] = glow * brightness * Linear(glowTint?[c] ?? 1.0) * opacity;
                peak = Math.Max(peak, light[c]);
            }
            for (var c = 0; c < 3; c++) output.Data[i * 3 + c] = Byte(Math.Pow(light[c] / peak, 1.0 / Gamma));
        }
        return output;
    }

    private static double Mask(FloatImage? mask, int pixel, int channel) => mask is null ? 0.0 : Linear(mask.Data[pixel * mask.Channels + Math.Min(channel, mask.Channels - 1)]);

    private static double Linear(double value) => Math.Pow(Math.Max(0.0, value), Gamma);

    private static byte Byte(double value) => (byte)Math.Clamp(Math.Round(value * 255.0), 0.0, 255.0);
}
