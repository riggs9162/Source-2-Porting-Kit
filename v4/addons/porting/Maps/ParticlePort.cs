using System.Globalization;
using System.Text.Json.Nodes;

namespace PortingKit.Addons.Porting;

/// <summary>Converts Source 2 particle systems (<c>.vpcf</c>) into one Source 1 particle file (<c>.pcf</c>).</summary>
/// <remarks>
/// <para>The two engines share the shape of a particle system, emitters, initializers, operators, forces, constraints,
/// renderers and children, but not their operator sets. Each Source 2 class with a Source 1 counterpart is written with
/// its authored values; the attribute names come from Garry's Mod's own particle files. Disabled elements are skipped
/// as Source 2 skips them. Classes with no counterpart, mostly curl noise, wind, HMD and control-point maths, are left
/// out and listed in the notes.</para>
/// <para>Source 2 parameters are often typed values (<c>PF_TYPE_LITERAL</c>, <c>PF_TYPE_RANDOM_UNIFORM</c>, curves).
/// Source 1 takes plain numbers, so a literal keeps its value, a random range its middle, and anything else its
/// literal or fallback.</para>
/// <para>Sprite sheets come out of Source 2 Viewer as one image per frame. Source 1 needs a sheet resource inside the
/// VTF to animate them, which the kit's writer does not produce, so a sheet becomes its middle frame of the first
/// sequence and the system draws that one frame.</para>
/// </remarks>
public sealed class ParticlePort(string prefix, Func<string, string> material, Func<string, JsonObject?> load, List<string> notes)
{
    private static readonly HashSet<string> NoEffect = ["C_INIT_RandomSequence", "C_INIT_RandomYaw", "C_INIT_NormalOffset", "C_INIT_InitFloat"];
    private readonly DmxDocument document = new("pcf", 1);
    private readonly Dictionary<string, DmxElement> systems = new(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<DmxElement> Systems => systems.Values;

    /// <summary>The Source 1 name a Source 2 effect ports to.</summary>
    public string NameOf(string effect) => prefix + Path.GetFileNameWithoutExtension(effect.Replace('\\', '/'));

    /// <summary>Converts one system and, recursively, its children. Returns the Source 1 name, or null when it could not be read.</summary>
    public string? Convert(string effect)
    {
        var name = NameOf(effect);
        if (systems.ContainsKey(name)) return name;
        var source = load(effect);
        if (source is null)
        {
            notes.Add($"Particle {effect} could not be read");
            return null;
        }
        var system = document.AddElement(name, "DmeParticleSystemDefinition");
        systems[name] = system;
        var renderers = new List<DmxElement?>();
        var operators = new List<DmxElement?>();
        var initializers = new List<DmxElement?>();
        var emitters = new List<DmxElement?>();
        var forces = new List<DmxElement?>();
        var constraints = new List<DmxElement?>();
        var children = new List<DmxElement?>();
        var texture = "";
        foreach (var item in Active(source, "m_Renderers"))
        {
            var (element, used) = Renderer(item, effect);
            if (element is null) continue;
            renderers.Add(element);
            texture = used;
            break;
        }
        foreach (var item in Active(source, "m_Emitters")) Add(emitters, Emitter(item), item, effect);
        foreach (var item in Active(source, "m_Initializers")) Add(initializers, Initializer(item), item, effect);
        foreach (var item in Active(source, "m_Operators")) Add(operators, Operator(item), item, effect);
        foreach (var item in Active(source, "m_ForceGenerators")) Add(forces, Force(item), item, effect);
        foreach (var item in Active(source, "m_Constraints")) Add(constraints, Constraint(item), item, effect);
        foreach (var child in source.Get("m_Children").Arr())
        {
            if (child.Get("m_bDisableChild").Bool()) continue;
            var reference = child.Get("m_ChildRef").Str();
            if (reference.Length == 0 || Convert(reference) is not { } childName) continue;
            if (child.Get("m_bEndCap").Bool())
            {
                notes.Add($"Particle {Path.GetFileName(effect)}: end cap child {childName} is ported as its own system, because a Source 1 child would play at once; start it where the effect is stopped");
                continue;
            }
            children.Add(document.AddElement(childName, "DmeParticleChild").With("child", systems[childName]).With("delay", (float)child.Get("m_flDelay").Dbl()));
        }
        if (renderers.Count == 0) notes.Add($"Particle {effect} has no renderer Source 1 can draw");
        var color = source.Get("m_ConstantColor").Doubles();
        system.With("renderers", renderers).With("operators", operators).With("initializers", initializers).With("emitters", emitters).With("children", children)
            .With("forces", forces).With("constraints", constraints).With("max_particles", (int)Number(source.Get("m_nMaxParticles"), 1000))
            .With("initial_particles", 0).With("material", texture).With("radius", (float)Number(source.Get("m_flConstantRadius"), 5))
            .With("color", color.Length >= 3 ? new DmxColor(Byte(color[0]), Byte(color[1]), Byte(color[2]), Byte(color.Length > 3 ? color[3] : 255)) : new DmxColor(255, 255, 255, 255))
            .With("bounding_box_min", Vector(source.Get("m_BoundingBoxMin"), new V3(-10, -10, -10))).With("bounding_box_max", Vector(source.Get("m_BoundingBoxMax"), new V3(10, 10, 10)))
            .With("maximum draw distance", (float)Number(source.Get("m_flMaxDrawDistance"), 100000)).With("preventNameBasedLookup", false);
        if (!Active(source, "m_Initializers").Any(item => item.Get("_class").Str() == "C_INIT_RandomLifeTime"))
        {
            var lifetime = (float)Number(source.Get("m_flConstantLifespan"), 1);
            initializers.Add(Op("Lifetime Random").With("lifetime_min", lifetime).With("lifetime_max", lifetime));
        }
        return name;
    }

    private void Add(List<DmxElement?> list, DmxElement? element, JsonNode item, string effect)
    {
        if (element is not null) list.Add(element);
        else if (NoEffect.Contains(item.Get("_class").Str())) return;
        else notes.Add($"Particle {Path.GetFileName(effect)}: {item.Get("_class").Str()} has no Source 1 equivalent and was left out");
    }

    private static IEnumerable<JsonNode> Active(JsonObject document, string key) =>
        document.Get(key).Arr().Where(item => item is not null && !item.Get("m_bDisableOperator").Bool()).Select(item => item!);

    private DmxElement Op(string function) => document.AddElement(function, "DmeParticleOperator").With("functionName", function);

    private static byte Byte(double value) => (byte)Math.Clamp(Math.Round(value), 0, 255);

    /// <summary>A plain number from a value that may be a literal, a typed float or missing.</summary>
    private static double Number(JsonNode? node, double fallback)
    {
        if (node is JsonValue value) return value.Dbl(fallback);
        if (node is not JsonObject typed) return fallback;
        var type = typed.Get("m_nType").Str();
        if (type.Contains("RANDOM", StringComparison.Ordinal)) return (typed.Get("m_flRandomMin").Dbl() + typed.Get("m_flRandomMax").Dbl()) / 2;
        return typed.Has("m_flLiteralValue") ? typed.Get("m_flLiteralValue").Dbl() : fallback;
    }

    /// <summary>An emission rate: a random range that dips below zero emits nothing while it is negative, so the
    /// Source 1 rate is the average of the range's positive part.</summary>
    private static double Rate(JsonNode? node, double fallback)
    {
        if (node is not JsonObject typed || !typed.Get("m_nType").Str().Contains("RANDOM", StringComparison.Ordinal)) return Math.Max(0, Number(node, fallback));
        var low = typed.Get("m_flRandomMin").Dbl();
        var high = typed.Get("m_flRandomMax").Dbl();
        if (high <= low) return Math.Max(0, low);
        if (low >= 0) return (low + high) / 2;
        return high <= 0 ? 0 : high * high / (2 * (high - low));
    }

    private static V3 Vector(JsonNode? node, V3 fallback)
    {
        if (node is JsonObject typed) node = typed.Get("m_vLiteralValue");
        var values = node.Doubles();
        return values.Length >= 3 ? new V3(values[0], values[1], values[2]) : fallback;
    }

    private (DmxElement? Element, string Material) Renderer(JsonNode item, string effect)
    {
        var type = item.Get("_class").Str();
        if (type == "C_OP_RenderSprites")
        {
            var texture = item.Get("m_hTexture").Str();
            if (texture.Length == 0) return (null, "");
            var spec = SpriteSpec.From(texture, item);
            var vmt = material(spec.Encode());
            var renderer = Op("render_animated_sprites").With("animation rate", (float)Number(item.Get("m_flAnimationRate"), 0.1)).With("orientation_type", 0)
                .With("animation_fit_lifetime", false);
            return (renderer, vmt);
        }
        if (type == "C_OP_RenderModels")
        {
            var surface = item.Get("m_hOverrideMaterial").Str();
            if (surface.Length == 0)
            {
                notes.Add($"Particle {Path.GetFileName(effect)} renders models with their own materials; Source 1 particle files cannot reliably render models, so it was left out");
                return (null, "");
            }
            notes.Add($"Particle {Path.GetFileName(effect)} rendered Source 2 debris models; it draws them as tumbling sprites of {surface} instead");
            var vmt = material(new SpriteSpec(surface, false, 1, 0, 1).Encode());
            return (Op("render_animated_sprites").With("animation rate", 0f).With("orientation_type", 0), vmt);
        }
        if (type == "C_OP_RenderTrails")
        {
            var texture = item.Get("m_hTexture").Str();
            if (texture.Length == 0) return (null, "");
            var vmt = material(SpriteSpec.From(texture, item).Encode());
            var tint = item.Get("m_vEndTrailTintFactor").Doubles();
            var tail = tint.Length >= 4 ? new DmxVector4(tint[0], tint[1], tint[2], tint[3]) : new DmxVector4(1, 1, 1, Number(item.Get("m_flTailAlphaScale"), 1));
            var renderer = Op("render_sprite_trail").With("animation rate", (float)Number(item.Get("m_flAnimationRate"), 0.1))
                .With("max length", (float)Number(item.Get("m_flMaxLength"), 2000)).With("min length", (float)Number(item.Get("m_flMinLength"), 0))
                .With("length fade in time", (float)Number(item.Get("m_flLengthFadeInTime"), 0)).With("ignore delta time", item.Get("m_bIgnoreDT").Bool())
                .With("constrain radius to length", item.Get("m_bConstrainRadiusToLength").Bool(true)).With("tail color and alpha scale factor", tail);
            return (renderer, vmt);
        }
        if (type == "C_OP_RenderRopes" || type == "C_OP_RenderCables")
        {
            var texture = item.Get("m_hTexture").Str();
            var vmt = texture.Length > 0 ? material(SpriteSpec.From(texture, item).Encode()) : "cable/cable.vmt";
            return (Op("render_rope").With("texel_size", (float)Number(item.Get("m_flTextureVWorldSize"), 32)), vmt);
        }
        return (null, "");
    }

    private DmxElement? Emitter(JsonNode item) => item.Get("_class").Str() switch
    {
        "C_OP_ContinuousEmitter" => Op("emit_continuously").With("emission_rate", (float)Rate(item.Get("m_flEmitRate"), 100))
            .With("emission_duration", (float)Number(item.Get("m_flEmissionDuration"), 0)).With("emission_start_time", (float)Number(item.Get("m_flStartTime"), 0)),
        "C_OP_InstantaneousEmitter" => Op("emit_instantaneously").With("num_to_emit", (int)Number(item.Get("m_nParticlesToEmit"), 100))
            .With("emission_start_time", (float)Number(item.Get("m_flStartTime"), 0)),
        _ => null
    };

    private DmxElement? Initializer(JsonNode item)
    {
        switch (item.Get("_class").Str())
        {
            case "C_INIT_RandomLifeTime":
                return Op("Lifetime Random").With("lifetime_min", (float)Number(item.Get("m_fLifetimeMin"), 0)).With("lifetime_max", (float)Number(item.Get("m_fLifetimeMax"), 0));
            case "C_INIT_RandomRadius":
                return Op("Radius Random").With("radius_min", (float)Number(item.Get("m_flRadiusMin"), 1)).With("radius_max", (float)Number(item.Get("m_flRadiusMax"), 1))
                    .With("radius_random_exponent", (float)Number(item.Get("m_flRadiusRandExponent"), 1));
            case "C_INIT_RandomAlpha":
                var low = (int)Number(item.Get("m_nAlphaMin"), 255);
                var high = (int)Number(item.Get("m_nAlphaMax"), 255);
                return Op("Alpha Random").With("alpha_min", Math.Min(low, high)).With("alpha_max", Math.Max(low, high));
            case "C_INIT_RandomColor":
                var a = item.Get("m_ColorMin").Doubles();
                var b = item.Get("m_ColorMax").Doubles();
                DmxColor C(double[] value) => value.Length >= 3 ? new(Byte(value[0]), Byte(value[1]), Byte(value[2]), 255) : new(255, 255, 255, 255);
                return Op("Color Random").With("color1", C(a)).With("color2", C(b)).With("tint_perc", 0f);
            case "C_INIT_CreateWithinSphere":
                return Op("Position Within Sphere Random").With("distance_min", (float)Number(item.Get("m_fRadiusMin"), 0)).With("distance_max", (float)Number(item.Get("m_fRadiusMax"), 0))
                    .With("distance_bias", Vector(item.Get("m_vecDistanceBias"), new V3(1, 1, 1))).With("speed_min", (float)Number(item.Get("m_fSpeedMin"), 0))
                    .With("speed_max", (float)Number(item.Get("m_fSpeedMax"), 0))
                    .With("speed_in_local_coordinate_system_min", Vector(item.Get("m_LocalCoordinateSystemSpeedMin"), V3.Zero))
                    .With("speed_in_local_coordinate_system_max", Vector(item.Get("m_LocalCoordinateSystemSpeedMax"), V3.Zero))
                    .With("control_point_number", (int)Number(item.Get("m_nControlPointNumber"), 0));
            case "C_INIT_InitialVelocityNoise":
                return Op("Velocity Noise").With("output minimum", Vector(item.Get("m_vecOutputMin"), V3.Zero)).With("output maximum", Vector(item.Get("m_vecOutputMax"), new V3(1, 1, 1)))
                    .With("Spatial Noise Coordinate Scale", (float)Number(item.Get("m_flNoiseScaleLoc"), 0.01)).With("Time Noise Coordinate Scale", (float)Number(item.Get("m_flNoiseScale"), 1))
                    .With("Apply Velocity in Local Space (0/1)", item.Get("m_bLocalSpace").Bool());
            case "C_INIT_RandomRotation":
                var field = item.Get("m_nFieldOutput").Str("4");
                if (field != "4") return null;
                return Op("Rotation Random").With("rotation_offset_min", (float)Number(item.Get("m_flDegreesMin"), 0)).With("rotation_offset_max", (float)Number(item.Get("m_flDegreesMax"), 360))
                    .With("rotation_initial", (float)Number(item.Get("m_flDegrees"), 0)).With("randomly_flip_direction", item.Get("m_bRandomlyFlipDirection").Bool(true));
            case "C_INIT_RandomYawFlip":
                return Op("Rotation Yaw Flip Random").With("Flip Percentage", (float)Number(item.Get("m_flPercent"), 0.5));
            case "C_INIT_PositionOffset":
                return Op("Position Modify Offset Random").With("offset min", Vector(item.Get("m_OffsetMin"), V3.Zero)).With("offset max", Vector(item.Get("m_OffsetMax"), V3.Zero))
                    .With("offset in local space 0/1", item.Get("m_bLocalCoords").Bool());
            case "C_INIT_RandomTrailLength":
                return Op("Trail Length Random").With("length_min", (float)Number(item.Get("m_flMinLength"), 0.1)).With("length_max", (float)Number(item.Get("m_flMaxLength"), 0.1))
                    .With("length_random_exponent", (float)Number(item.Get("m_flLengthRandExponent"), 1));
            case "C_INIT_CreationNoise":
                if (Field(item.Get("m_nFieldOutput"), 3) is not { } noiseField) return null;
                return Op("Initial Scalar Noise").With("output field", noiseField).With("output minimum", (float)Number(item.Get("m_flOutputMin"), 0))
                    .With("output maximum", (float)Number(item.Get("m_flOutputMax"), 1)).With("time noise coordinate scale", (float)Number(item.Get("m_flNoiseScale"), 0.1))
                    .With("spatial noise coordinate scale", (float)Number(item.Get("m_flNoiseScaleLoc"), 0.001)).With("world time noise coordinate scale", (float)Number(item.Get("m_flWorldTimeScale"), 0))
                    .With("time coordinate offset", (float)Number(item.Get("m_flOffset"), 0)).With("spatial coordinate offset", Vector(item.Get("m_vecOffsetLoc"), V3.Zero))
                    .With("absolute value", item.Get("m_bAbsVal").Bool()).With("invert absolute value", item.Get("m_bAbsValInv").Bool());
            case "C_INIT_CreateFromParentParticles":
                return Op("Position From Parent Particles").With("Inherited Velocity Scale", (float)Number(item.Get("m_flVelocityScale"), 0))
                    .With("Random Parent Particle Distribution", item.Get("m_bRandomDistribution").Bool());
            case "C_INIT_NormalAlignToCP":
                return Op("Normal Align to CP");
            case "C_INIT_RemapCPtoScalar":
                return RemapControlPointToScalar(item);
            case "C_INIT_RemapCPtoVector":
                return RemapControlPointToVector(item);
            default:
                return null;
        }
    }

    private DmxElement? Operator(JsonNode item)
    {
        switch (item.Get("_class").Str())
        {
            case "C_OP_BasicMovement":
                return Op("Movement Basic").With("gravity", Vector(item.Get("m_Gravity"), V3.Zero)).With("drag", (float)Number(item.Get("m_fDrag"), 0));
            case "C_OP_Decay":
            case "C_OP_EndCapTimedDecay":
                return Op("Lifespan Decay");
            case "C_OP_FadeIn":
                return Op("Alpha Fade In Random").With("fade in time min", (float)Number(item.Get("m_flFadeInTimeMin"), 0.25)).With("fade in time max", (float)Number(item.Get("m_flFadeInTimeMax"), 0.25))
                    .With("proportional 0/1", item.Get("m_bProportional").Bool(true));
            case "C_OP_FadeOut":
                return Op("Alpha Fade Out Random").With("fade out time min", (float)Number(item.Get("m_flFadeOutTimeMin"), 0.25)).With("fade out time max", (float)Number(item.Get("m_flFadeOutTimeMax"), 0.25))
                    .With("proportional 0/1", item.Get("m_bProportional").Bool(true)).With("ease in and out", item.Get("m_bEaseInAndOut").Bool(true));
            case "C_OP_FadeInSimple":
                var fadeIn = (float)Number(item.Get("m_flFadeInTime"), 0.25);
                return Op("Alpha Fade In Random").With("fade in time min", fadeIn).With("fade in time max", fadeIn).With("proportional 0/1", true);
            case "C_OP_FadeOutSimple":
                var fadeOut = (float)Number(item.Get("m_flFadeOutTime"), 0.25);
                return Op("Alpha Fade Out Random").With("fade out time min", fadeOut).With("fade out time max", fadeOut).With("proportional 0/1", true);
            case "C_OP_InterpolateRadius":
                return Op("Radius Scale").With("start_time", (float)Number(item.Get("m_flStartTime"), 0)).With("end_time", (float)Number(item.Get("m_flEndTime"), 1))
                    .With("radius_start_scale", (float)Number(item.Get("m_flStartScale"), 1)).With("radius_end_scale", (float)Number(item.Get("m_flEndScale"), 1))
                    .With("scale_bias", (float)Number(item.Get("m_flBias"), 0.5)).With("ease_in_and_out", item.Get("m_bEaseInAndOut").Bool());
            case "C_OP_OscillateVector":
                return Op("Oscillate Vector").With("oscillation rate min", Vector(item.Get("m_RateMin"), V3.Zero)).With("oscillation rate max", Vector(item.Get("m_RateMax"), V3.Zero))
                    .With("oscillation frequency min", Vector(item.Get("m_FrequencyMin"), new V3(1, 1, 1))).With("oscillation frequency max", Vector(item.Get("m_FrequencyMax"), new V3(1, 1, 1)))
                    .With("proportional 0/1", item.Get("m_bProportional").Bool(true)).With("oscillation field", int.TryParse(item.Get("m_nField").Str("0"), out var vectorField) ? vectorField : 0);
            case "C_OP_OscillateScalar":
                return Op("Oscillate Scalar").With("oscillation rate min", (float)Number(item.Get("m_RateMin"), 0)).With("oscillation rate max", (float)Number(item.Get("m_RateMax"), 0))
                    .With("oscillation frequency min", (float)Number(item.Get("m_FrequencyMin"), 1)).With("oscillation frequency max", (float)Number(item.Get("m_FrequencyMax"), 1))
                    .With("oscillation field", int.TryParse(item.Get("m_nField").Str("3"), out var scalarField) ? scalarField : 3).With("proportional 0/1", item.Get("m_bProportional").Bool(true));
            case "C_OP_SetFloat" when item.Get("m_nOutputField").Str() == "7":
            case "C_OP_SetFloat" when item.Get("m_nOutputField").Str() == "16":
                return Op("Alpha Fade and Decay").With("start_alpha", 1f).With("end_alpha", 0f).With("start_fade_in_time", 0f).With("end_fade_in_time", 0.25f)
                    .With("start_fade_out_time", 0.5f).With("end_fade_out_time", 1f);
            case "C_OP_RotateVector":
            case "C_OP_SpinUpdate":
            case "C_OP_Spin":
                return Op("Rotation Spin Roll").With("spin_rate_degrees", 360).With("spin_rate_min", 90).With("spin_stop_time", 0f);
            case "C_OP_PositionLock":
                return Op("Movement Lock to Control Point").With("control_point_number", (int)Number(item.Get("m_nControlPointNumber"), 0))
                    .With("start_fadeout_min", (float)Number(item.Get("m_flStartTime_min"), 1)).With("start_fadeout_max", (float)Number(item.Get("m_flStartTime_max"), 1))
                    .With("start_fadeout_exponent", (float)Number(item.Get("m_flStartTime_exp"), 1)).With("end_fadeout_min", (float)Number(item.Get("m_flEndTime_min"), 1))
                    .With("end_fadeout_max", (float)Number(item.Get("m_flEndTime_max"), 1)).With("end_fadeout_exponent", (float)Number(item.Get("m_flEndTime_exp"), 1))
                    .With("distance fade range", (float)Number(item.Get("m_flRange"), 0)).With("lock rotation", item.Get("m_bLockRot").Bool());
            case "C_OP_ColorInterpolate":
                var fade = item.Get("m_ColorFade").Doubles();
                return Op("Color Fade").With("color_fade", fade.Length >= 3 ? new DmxColor(Byte(fade[0]), Byte(fade[1]), Byte(fade[2]), Byte(fade.Length > 3 ? fade[3] : 255)) : new DmxColor(255, 255, 255, 255))
                    .With("fade_start_time", (float)Number(item.Get("m_flFadeStartTime"), 0)).With("fade_end_time", (float)Number(item.Get("m_flFadeEndTime"), 1))
                    .With("ease_in_and_out", item.Get("m_bEaseInOut").Bool(true)).With("output field", 6);
            case "C_OP_RemapCPtoScalar":
                return RemapControlPointToScalar(item);
            case "C_OP_RemapCPtoVector":
                return RemapControlPointToVector(item);
            case "C_OP_DistanceToCP":
                if (Field(item.Get("m_nFieldOutput"), 3) is not { } distanceField) return null;
                return Op("Remap Distance to Control Point to Scalar").With("control point", (int)Number(item.Get("m_nStartCP"), 0))
                    .With("distance minimum", (float)Number(item.Get("m_flInputMin"), 0)).With("distance maximum", (float)Number(item.Get("m_flInputMax"), 128))
                    .With("output field", distanceField).With("output minimum", (float)Number(item.Get("m_flOutputMin"), 0)).With("output maximum", (float)Number(item.Get("m_flOutputMax"), 1))
                    .With("only active within specified distance", item.Get("m_bActiveRange").Bool()).With("output is scalar of initial random range", ScalesInitial(item));
            case "C_OP_MovementRotateParticleAroundAxis":
                return Op("Movement Rotate Particle Around Axis").With("Rotation Axis", Vector(item.Get("m_vecRotAxis"), new V3(0, 0, 1)))
                    .With("Rotation Rate", (float)Number(item.Get("m_flRotRate"), 180)).With("Control Point", (int)Number(item.Get("m_nCPInput"), 0))
                    .With("Use Local Space", item.Get("m_bLocalSpace").Bool());
            case "C_OP_VectorNoise":
                if (Field(item.Get("m_nFieldOutput"), 6) is not { } vectorNoiseField) return null;
                return Op("Noise Vector").With("output field", vectorNoiseField).With("output minimum", Vector(item.Get("m_vecOutputMin"), V3.Zero))
                    .With("output maximum", Vector(item.Get("m_vecOutputMax"), new V3(1, 1, 1))).With("noise coordinate scale", (float)Number(item.Get("m_fl4NoiseScale"), 0.01))
                    .With("additive", item.Get("m_bAdditive").Bool());
            case "C_OP_SetControlPointPositions":
                return Op("Set Control Point Positions").With("First Control Point Number", (int)Number(item.Get("m_nCP1"), 1))
                    .With("Second Control Point Number", (int)Number(item.Get("m_nCP2"), 2)).With("Third Control Point Number", (int)Number(item.Get("m_nCP3"), 3))
                    .With("Fourth Control Point Number", (int)Number(item.Get("m_nCP4"), 4)).With("First Control Point Location", Vector(item.Get("m_vecCP1Pos"), new V3(128, 0, 0)))
                    .With("Second Control Point Location", Vector(item.Get("m_vecCP2Pos"), new V3(0, 128, 0))).With("Third Control Point Location", Vector(item.Get("m_vecCP3Pos"), new V3(-128, 0, 0)))
                    .With("Fourth Control Point Location", Vector(item.Get("m_vecCP4Pos"), new V3(0, -128, 0))).With("First Control Point Parent", (int)Number(item.Get("m_nCP1Parent"), 0))
                    .With("Second Control Point Parent", (int)Number(item.Get("m_nCP2Parent"), 0)).With("Third Control Point Parent", (int)Number(item.Get("m_nCP3Parent"), 0))
                    .With("Fourth Control Point Parent", (int)Number(item.Get("m_nCP4Parent"), 0)).With("Control Point to offset positions from", (int)Number(item.Get("m_nHeadLocation"), 0))
                    .With("Set positions in world space", item.Get("m_bUseWorldLocation").Bool());
            default:
                return null;
        }
    }

    /// <summary>A Source 2 particle attribute that Source 1 also has, or null for the attributes Source 2 added after 16.</summary>
    private static int? Field(JsonNode? node, int fallback)
    {
        var text = node.Str();
        var field = text.Length == 0 ? fallback : int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : -1;
        return field is >= 0 and <= 16 ? field : null;
    }

    /// <summary>Whether a remap scales the value the particle was created with, which is what Source 1's
    /// "output is scalar of initial random range" does.</summary>
    private static bool ScalesInitial(JsonNode item) => item.Get("m_nSetMethod").Str() == "PARTICLE_SET_SCALE_INITIAL_VALUE";

    private DmxElement? RemapControlPointToScalar(JsonNode item)
    {
        if (Field(item.Get("m_nFieldOutput"), 3) is not { } field) return null;
        return Op("Remap Control Point to Scalar").With("input control point number", (int)Number(item.Get("m_nCPInput"), 0))
            .With("input field 0-2 X/Y/Z", (int)Number(item.Get("m_nField"), 0)).With("input minimum", (float)Number(item.Get("m_flInputMin"), 0))
            .With("input maximum", (float)Number(item.Get("m_flInputMax"), 1)).With("output field", field).With("output minimum", (float)Number(item.Get("m_flOutputMin"), 0))
            .With("output maximum", (float)Number(item.Get("m_flOutputMax"), 1)).With("emitter lifetime start time (seconds)", (float)Number(item.Get("m_flStartTime"), -1))
            .With("emitter lifetime end time (seconds)", (float)Number(item.Get("m_flEndTime"), -1)).With("output is scalar of initial random range", ScalesInitial(item));
    }

    private DmxElement? RemapControlPointToVector(JsonNode item)
    {
        if (Field(item.Get("m_nFieldOutput"), 0) is not { } field) return null;
        return Op("Remap Control Point to Vector").With("input control point number", (int)Number(item.Get("m_nCPInput"), 0))
            .With("input minimum", Vector(item.Get("m_vInputMin"), V3.Zero)).With("input maximum", Vector(item.Get("m_vInputMax"), V3.Zero))
            .With("output field", field).With("output minimum", Vector(item.Get("m_vOutputMin"), V3.Zero)).With("output maximum", Vector(item.Get("m_vOutputMax"), V3.Zero))
            .With("offset position", item.Get("m_bOffset").Bool()).With("accelerate position", item.Get("m_bAccelerate").Bool())
            .With("local space CP", (int)Number(item.Get("m_nLocalSpaceCP"), -1)).With("emitter lifetime start time (seconds)", (float)Number(item.Get("m_flStartTime"), -1))
            .With("emitter lifetime end time (seconds)", (float)Number(item.Get("m_flEndTime"), -1)).With("output is scalar of initial random range", ScalesInitial(item));
    }

    private DmxElement? Force(JsonNode item) => item.Get("_class").Str() switch
    {
        "C_OP_RandomForce" => Op("random force").With("min force", Vector(item.Get("m_MinForce"), V3.Zero)).With("max force", Vector(item.Get("m_MaxForce"), V3.Zero)),
        "C_OP_TwistAroundAxis" => Op("twist around axis").With("amount of force", (float)Number(item.Get("m_fForceAmount"), 0)).With("twist axis", Vector(item.Get("m_TwistAxis"), new V3(0, 0, 1))),
        "C_OP_AttractToControlPoint" => Op("Pull towards control point").With("amount of force", (float)Number(item.Get("m_fForceAmount"), 0)).With("control point number", (int)Number(item.Get("m_nControlPointNumber"), 0)),
        _ => null
    };

    private DmxElement? Constraint(JsonNode item) => item.Get("_class").Str() switch
    {
        "C_OP_WorldTraceConstraint" => Op("Collision via traces").With("amount of bounce", (float)Number(item.Get("m_flBounceAmount"), 0)).With("amount of slide", (float)Number(item.Get("m_flSlideAmount"), 0))
            .With("radius scale", (float)Number(item.Get("m_flRadiusScale"), 1)).With("collision group", item.Get("m_CollisionGroupName").Str("DEBRIS"))
            .With("kill particle on collision", item.Get("m_bKillonContact").Bool()),
        "C_OP_ConstrainDistance" => Op("Constrain distance to control point").With("minimum distance", (float)Number(item.Get("m_fMinDistance"), 0))
            .With("maximum distance", (float)Number(item.Get("m_fMaxDistance"), 100)).With("control point number", (int)Number(item.Get("m_nControlPointNumber"), 0))
            .With("offset of center", Vector(item.Get("m_CenterOffset"), V3.Zero)).With("global center point", item.Get("m_bGlobalCenter").Bool()),
        _ => null
    };

    /// <summary>Writes every converted system, children included, as one binary particle file.</summary>
    public void Save(string path)
    {
        document.Root = document.AddElement("untitled").With("particleSystemDefinitions", systems.Values.Select(system => (DmxElement?)system).ToList());
        document.Save(path, "binary", 2);
    }
}

/// <summary>Chains attribute writes on the kit's DMX elements.</summary>
internal static class DmxChain
{
    public static DmxElement With(this DmxElement element, string name, object? value)
    {
        element.Set(name, value);
        return element;
    }
}

/// <summary>What a particle sprite material needs: its source texture and blending.</summary>
public sealed record SpriteSpec(string Texture, bool Additive, double Overbright, double MinSize, double MaxSize)
{
    public static SpriteSpec From(string texture, JsonNode item) => new(texture, item.Get("m_bAdditive").Bool(), item.Get("m_flOverbrightFactor").Dbl(1),
        item.Get("m_flMinSize").Dbl(0), item.Get("m_flMaxSize").Dbl(5000));

    public string Encode() => string.Join('|', Texture, Additive ? "1" : "0", Overbright.ToString(CultureInfo.InvariantCulture), MinSize.ToString(CultureInfo.InvariantCulture), MaxSize.ToString(CultureInfo.InvariantCulture));

    public static SpriteSpec Decode(string text)
    {
        var parts = text.Split('|');
        double D(int at) => double.Parse(parts[at], CultureInfo.InvariantCulture);
        return new(parts[0], parts[1] == "1", D(2), D(3), D(4));
    }
}
