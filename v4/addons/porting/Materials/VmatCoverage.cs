using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PortingKit.Addons.Porting;

/// <summary>Accounts for every authored Source 2 material key: what the port did with it, so nothing is lost silently.</summary>
/// <remarks>
/// <para>Each key gets one status. <c>translated</c> means a Source 1 parameter or texture carries the authored value;
/// <c>approximated</c> means the closest Source 1 behaviour stands in for it; <c>baked</c> means it is folded into a texture;
/// <c>no_equivalent</c> means Source 1 has nothing that could carry it; <c>not_applicable</c> means it only affects Source 2's
/// own renderer, editor or lighting and has no visible meaning in a port; <c>unknown</c> means this table has never seen it.</para>
/// <para>Keys left at their default value do nothing in Source 2 either, so they are not listed. An unknown key is a gap in the
/// kit, not in the material, and is raised as a warning so the next port of that shader fixes it rather than shipping without it.</para>
/// <para>The table was built from the 253 distinct Half-Life: Alyx materials the kit has ported (vr_complex, vr_simple,
/// vr_xen_foliage, vr_bloody_simple, vr_skin, vr_cilia, vr_glass, vr_monitor, vr_energy_field and a painted blend).</para>
/// </remarks>
public static partial class VmatCoverage
{
    public const string Translated = "translated";
    public const string Approximated = "approximated";
    public const string Baked = "baked";
    public const string NoEquivalent = "no_equivalent";
    public const string NotApplicable = "not_applicable";
    public const string Unknown = "unknown";

    private static readonly (Regex Pattern, string Status, string Note)[] Rules =
    [
        Rule("^(TextureColor|TextureColorA|TextureNormal|TextureNormalA|TextureMetalness|TextureRoughness|TextureRoughnessA|TextureTranslucency|TextureTintMask|TextureSelfIllumMask|TextureSelfIllumFlowPhase|TextureSelfIllumFlowWaveform)$", Translated, "carried by the colour, normal, Phong, envmap, tint or self-illumination textures"),
        Rule("^(TextureAmbientOcclusion|TextureAmbientOcclusionA)$", Baked, "multiplied into the colour texture"),
        Rule("^(F_ALPHA_TEST|g_flAlphaTestReference)$", Translated, "$alphatest and $alphatestreference"),
        Rule("^g_flAntiAliasedEdgeStrength$", Approximated, "a soft cutout that draws a visible share of its alpha under the reference ports as $translucent with Source 2's coverage baked into the alpha; a nearly binary one keeps the hard $alphatest cut"),
        Rule("^F_RENDER_BACKFACES$", Translated, "$nocull"),
        Rule("^(F_TRANSLUCENT|F_BLEND_MODE|F_ALPHA_BLEND)$", Translated, "$translucent, or $additive for vr_energy_field's additive mode"),
        Rule("^(F_ADDITIVE_BLEND|F_ADDITIVE_BLEND_OVER_ALPHA)$", Translated, "$additive"),
        Rule("^F_UNLIT$", Translated, "UnlitGeneric, with any glow added into the colour"),
        Rule("^g_flSelfIllumAlbedoFactor$", Baked, "the glow mask is coloured by the albedo"),
        Rule("^g_flOpacityScale$", Baked, "multiplied into the translucency"),
        Rule("^g_vSelfIllumScrollSpeed$", NoEquivalent, "a scrolling glow mask; Source 1's emissive pass can only scroll a flow texture"),
        Rule("^(F_SELF_ILLUM|g_flSelfIllumBrightness|g_flSelfIllumScale|g_vSelfIllumTint|g_flSelfIllumFlowAmount|g_flSelfIllumFlowSpeed|g_flSelfIllumFlowFrequency|g_flSelfIllumOverallScale)$", Translated, "self-illumination mask, tint, brightness and EmissiveBlend flow"),
        Rule("^(F_RGB_WAVEFORM|F_SELF_ILLUM_CUSTOM_FLOW_TIMER|g_flSelfIllumCustomFlowTimer(Pass2)?|g_flBaseAlpha|TextureSelfIllumFlowPhaseDetail0[12]|TextureSelfIllumFlowWaveformPass2|g_flSelfIllum(Brightness|OverallScale|FlowAmount|FlowFrequency|FlowSpeed|FlowPhaseDetailStrength)Pass2|g_vSelfIllumTintPass2|g_flSelfIllumFlowPhaseDetail(0[12])?Strength|g_vSelfIllumFlowPhaseDetail0[12]UV(Scale|Offset)|g_vSelfIllumMaskUV(Scale|Offset))$", Translated, "vr_energy_field glow baked into the EmissiveBlend mask, flow and waveform textures"),
        Rule("^(g_flWorldSpaceFlowWeight|g_flBaseFresnel|F_PLAY_DIRECTLY_AND_CLAMP_PASS_1)$", Approximated, "vr_energy_field: the world-space weight keeps its effect on the phase without the distance term, the base colour is lit without its Fresnel curve, and a clamped pass loops"),
        Rule("^(g_flWorldSpaceFlowScale|g_vWorldSpaceFlowOrigin|g_flSelfIllumFresnel|g_flDissolve.*|g_vDissolveEdgeColor|TextureDissolveMap)$", NoEquivalent, "vr_energy_field's world-space phase offset, glow Fresnel and dissolve edge"),
        Rule("^(TextureScanlines|TextureVignette|TextureFilmGrain|TextureContrastControl|g_flTintScale|g_flFilmGrainStrength|g_vScanlineTextureOffset)$", Baked, "vr_monitor scanlines, vignette, tint and average film grain baked into the unlit colour"),
        Rule("^(g_flTexCoordOffsetU|g_flTexCoordOffsetV)$", Translated, "vr_monitor picture offset, carried by $basetexturetransform"),
        Rule("^(g_flRedShift|g_flGreenShift|g_flBlueShift|g_flJitterSpeed|TextureJitterControl|g_flVSYNCJumpScale|g_flReflectionStrength|g_fSpecularRoughness|g_flAlphaOutputMaximum|g_flAlphaOutputMinimum)$", NoEquivalent, "vr_monitor colour jitter, VSYNC roll and glass reflection"),
        Rule("^g_t[A-Z][A-Za-z0-9]*$", NotApplicable, "a compiled texture name; the port reads the authored texture it was built from"),
        Rule("^(F_TINT_MASK|g_flModelTintAmount)$", Translated, "$blendtintbybasealpha with the mask in basetexture alpha"),
        Rule("^g_vColorTint$", Baked, "multiplied into the colour texture, only inside the tint mask when there is one"),
        Rule("^(g_flMetalness|g_flRoughness|F_METALNESS_TEXTURE|F_SPECULAR|F_SPECULAR_CUBE_MAP|F_AMBIENT_OCCLUSION_TEXTURE)$", Translated, "Phong and envmap response derived from roughness and metalness"),
        Rule("^(g_vTexCoordScale|g_vTexCoordOffset)$", Translated, "$basetexturetransform and the matching normal and mask transforms"),
        Rule("^g_vTexCoordScrollSpeed$", Translated, "TextureScroll proxy"),
        Rule("^(F_DETAIL_TEXTURE|TextureDetail|g_flDetailBlendFactor|g_vDetailTexCoordScale|g_vDetailTexCoordOffset|g_flDetailTexCoordRotation)$", Translated, "$detail with its blend mode, factor and transform"),
        Rule("^(TextureDetailMask|g_flDetailBlendToFull|TextureNormalDetail)$", Approximated, "Source 1 detail blends uniformly; a per-pixel mask cannot be carried"),
        Rule("^(F_FOLIAGE_ANIMATION|g_fl(Trunk|Branch|Frond)Deflection(Start|End)?|g_flFrondFlutter|g_flFrondSpatialIncoherence|g_flSpatialIncoherence|g_flFrondPivotLength)$", Approximated, "$treesway with the authored wind bands"),
        Rule("^g_b(BranchMotionPerpendicular|JitterMotion|ExtendBranchInfluence|ReversePush|CollideWithXYPlane|TrunkBendsWithHandInteraction|FrondAnimationNormalFacing|UseObjectPivot)$", NoEquivalent, "wind shaping $treesway has no setting for"),
        Rule("^(F_FOLIAGE_UV_ANIMATION|g_flFoliageUvAnimation|FoliageUvAnimation)$", NoEquivalent, "per-pixel leaf UV wobble"),
        Rule("^(F_DIFFUSE_WRAP|F_DIFFSUE_WRAP|g_flDiffuseWrap|g_vDiffuseWrapColor|g_flDiffuseExponent|F_TRANSMISSIVE_BACKFACE_NDOTL|TextureTransmissiveColor|TextureTransmissiveMask|g_vTransmissionColor|g_flTransmissionFalloff|g_flTransmissionFalloffDistance|g_vTransmissionFalloffColor)$", Approximated, "$halflambert wraps the light; the wrap and transmission colours have no Source 1 slot"),
        Rule("^(g_flAmbientOcclusionDirectDiffuse|g_flAmbientOcclusionDirectSpecular|g_vAmbientOcclusionColorBleed)$", Baked, "ambient occlusion is baked into the colour at the kit's AO strength"),
        Rule("^(g_bFogEnabled|g_flFadeExponent|g_flDirectionalLightmapStrength|g_flDirectionalLightmapMinZ|g_vFakeTangentSpaceAmbientLightDirection|F_PREPASS_ALPHA_TEST|F_DISABLE_Z_PREPASS|F_SUPPORTS_DECALS|F_MORPH_SUPPORTED|F_HIGH_QUALITY_GLOSS|F_USE_BENT_NORMALS|TextureBentNormal|g_flDiffuseNormalBlur|F_INDIRECT_TEXTURES|F_ENABLE_NORMAL_SELF_SHADOW|F_USE_PER_VERTEX_CURVATURE)$", NotApplicable, "Source 2 renderer, lighting or editor setting"),
        Rule("^g_nScaleTexCoord[UV]ByModelScaleAxis$", NoEquivalent, "UVs that stretch with the model's scale"),
        Rule("^(F_DO_NOT_CAST_SHADOWS)$", Translated, "the QC's $donotcastshadows"),
        Rule("^(F_SECONDARY_UV|g_bUseSecondaryUvForAmbientOcclusion)$", NoEquivalent, "Source 1 models have one UV set"),
        Rule("^(F_XEN_GLOW|F_XEN_ANIMATION_TEXTURE|g_flXen.*|g_vXen.*|TextureXenGlowMask|HandInteractionGlow|AnimationTexture|g_bRespondsToXenExcitation|F_ENABLE_PROXIMITY_INTERACTION|F_DISABLE_FLASHLIGHT_INTERACTION)$", NoEquivalent, "Xen and hand-interaction effects driven by Half-Life: Alyx game code"),
        Rule("^(TextureBloodDecal|TextureColorBlood|TextureDecalIDMask|TextureHeightDecal|TextureNormalBlood|TextureSelfIllumMaskBlood|g_flBlood.*|g_vBlood.*|g_bBloodUseUV2|g_flDecal.*|g_nDecalSlots?)$", NoEquivalent, "Alyx's runtime blood and damage decals"),
        Rule("^(g_flMetalness|g_flRoughness)[AB]$", Translated, "each layer's Phong and envmap response, derived from its own roughness and metalness"),
        Rule("^(TextureColorB|TextureNormalB|TextureRoughnessB|TextureAmbientOcclusionB|TextureBlendMask|TextureMask|g_vTexCoordScale2|F_BLEND)$", Approximated, "a second blended layer; brushes port it as WorldVertexTransition, a painted world mesh moves its layer B faces onto a _layer_b material, and other models keep the first layer"),
        Rule("^(F_GLASS|GlassTintColor|g_flGlassFresnelMaxOpacity)$", Approximated, "glass opacity at its Fresnel maximum and tint"),
        Rule("^(F_REFLEX_SIGHT_ACTIVE|F_RETRO_REFLECTIVE|TextureRetroReflectiveMask|F_ANISOTROPIC_GLOSS|F_SPECULAR_CUBE_MAP_ANISOTROPIC_WARP|F_SPECULAR_TEXTURE|TextureSpecular)$", NoEquivalent, "specialised Source 2 shading with no Source 1 counterpart")
    ];

    private static (Regex, string, string) Rule(string pattern, string status, string note) => (new Regex(pattern, RegexOptions.CultureInvariant), status, note);

    /// <summary>Values a key carries when the author left it alone, which therefore need no port.</summary>
    private static readonly Dictionary<string, string[]> Defaults = new(StringComparer.Ordinal)
    {
        ["g_vTexCoordScale"] = ["1 1"], ["g_vTexCoordOffset"] = ["0 0"], ["g_vTexCoordScrollSpeed"] = ["0 0"], ["g_vSelfIllumScrollSpeed"] = ["0 0"], ["g_flOpacityScale"] = ["1"], ["g_flAntiAliasedEdgeStrength"] = ["1"],
        ["g_vColorTint"] = ["1 1 1"], ["g_flModelTintAmount"] = ["1"], ["g_flFadeExponent"] = ["1"],
        ["g_nScaleTexCoordUByModelScaleAxis"] = ["0"], ["g_nScaleTexCoordVByModelScaleAxis"] = ["0"], ["g_flMetalness"] = ["0"]
    };

    [GeneratedRegex(@"-?[0-9]*\.?[0-9]+(?:[eE][-+]?[0-9]+)?")]
    private static partial Regex NumberPattern();

    /// <summary>The numbers in a value, trimmed of trailing zeros, so "[1.000000 1.0 0 0]" compares equal to "1 1".</summary>
    private static string Normal(string value, int count) => string.Join(' ', NumberPattern().Matches(value).Take(count)
        .Select(match => double.TryParse(match.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number.ToString("0.####", CultureInfo.InvariantCulture) : match.Value));

    /// <summary>Whether a key's value has no effect: an unset flag, an empty texture, or a documented default.</summary>
    private static bool Inactive(string key, string value)
    {
        if (key.StartsWith("F_", StringComparison.Ordinal)) return value.Trim() == "0";
        if (value.Trim().Length == 0) return true;
        if (!Defaults.TryGetValue(key, out var defaults)) return false;
        return defaults.Any(item => Normal(value, item.Split(' ').Length) == item);
    }

    /// <summary>The status and note for one key.</summary>
    public static (string Status, string Note) Classify(string key)
    {
        foreach (var (pattern, status, note) in Rules)
            if (pattern.IsMatch(key)) return (status, note);
        return (Unknown, "not in the kit's coverage table");
    }

    /// <summary>Accounts for every active authored key of one material, grouped by status.</summary>
    public static JsonObject Report(VmatEntry entry)
    {
        var groups = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var (key, value) in entry.Authored)
        {
            if (Inactive(key, value)) continue;
            var (status, note) = Classify(key);
            if (!groups.TryGetValue(status, out var group)) groups[status] = group = new JsonObject();
            group[key] = new JsonObject { ["value"] = value, ["note"] = note };
        }
        var report = new JsonObject();
        foreach (var (status, group) in groups) report[status] = group;
        if (entry.Dynamic.Count > 0)
            report["runtime_driven"] = new JsonArray(entry.Dynamic.Order(StringComparer.Ordinal).Select(key => (JsonNode?)key).ToArray());
        return report;
    }

    /// <summary>The active keys this table does not know, which the port must raise.</summary>
    public static IReadOnlyList<string> UnknownKeys(VmatEntry entry) =>
        entry.Authored.Where(pair => !Inactive(pair.Key, pair.Value) && Classify(pair.Key).Status == Unknown).Select(pair => pair.Key).ToList();
}
