using System.Globalization;

namespace PortingKit.Addons.Porting;

/// <summary>A ported model as the map refers to it: its regular model and, when one was built, its static prop.</summary>
/// <param name="Solid">Whether the regular model compiled with collision.</param>
/// <param name="StaticSolid">Whether the static prop compiled with collision.</param>
public sealed record PortedModel(string Model, string Static, Bounds Local, bool Solid = false, bool StaticSolid = false);

/// <summary>What entity conversion needs from the rest of the port.</summary>
public sealed class MapConversionInputs
{
    public required Func<string, PortedModel?> Model { get; init; }
    public required Func<string, string?> Particle { get; init; }
    public required IReadOnlyDictionary<string, Bounds> BrushBounds { get; init; }
    public string RopeMaterial { get; init; } = "cable/cable.vmt";

    /// <summary>Makes props with collision solid to players and physics; off leaves every prop non-solid.</summary>
    public bool SolidProps { get; init; }

    /// <summary>The fog's colour as <c>r g b</c>, measured from the sky's horizon; empty falls back to the fog texture's name.</summary>
    public string FogColor { get; init; } = "";

    /// <summary>Keeps only what draws or lights the scene: lights, cubemaps, the master fog, ropes and particles. Logic,
    /// sounds, triggers, teleports, fades, player starts and scripted props are left out, and lights lose their names so
    /// VRAD bakes them all into the map's one light style.</summary>
    public bool SceneOnly { get; init; }
    public List<string> Notes { get; } = [];
}

/// <summary>Turns Source 2 entities into their closest Source 1 equivalents.</summary>
/// <remarks>
/// <para>Coordinates carry over unchanged: both engines use the same inches and the same Z-up world. Model angles do
/// not, because studiomdl turns every model a quarter turn about Z as it compiles; <see cref="Basis.CompiledModelYaw"/>
/// puts that back.</para>
/// <para>Lights use the rule worked out for the hlvr_skies backport: the fourth number of <c>_light</c> is the Alyx
/// brightness times 255, so a brightness of 1 is a light of 1.0 in VRAD. Source 2 points spot and ortho lights along
/// their angles' forward axis, while VRAD reads a positive <c>pitch</c> key as pointing up, so the pitch key is the
/// negated forward pitch.</para>
/// <para>Source 2 prefabs prefix their names with <c>[PR#]</c>. The prefix is dropped so names stay valid in Source 1,
/// and the same rewrite runs on connection targets.</para>
/// </remarks>
public static class MapEntities
{
    /// <summary>Calibration against Half-Life: Alyx's own renders of its menu scene, matched region by region in Mallet's
    /// lighting preview and in game: Source 2 Viewer's render with exposure 1 for the lights, and the game's menu for the fog.
    /// Point and spot lights land at twice their converted value and ortho lights at just under half, since the walls they
    /// light read too bright at two thirds. The sky's bounce colour lands at about a third, and the fog, which Source 2 shades
    /// with the sky and then exposes, at 60 percent of the sky's horizon colour, so the menu's dark walls stay dark.</summary>
    private const double PointBrightness = 2;
    private const double OrthoBrightness = 0.45;
    private const double AmbientBrightness = 0.35;
    public const double FogBrightness = 0.6;

    private static readonly HashSet<string> Dropped = new(StringComparer.OrdinalIgnoreCase)
    {
        "env_volumetric_fog_volume", "env_volumetric_fog_controller", "post_processing_volume", "env_spherical_vignette", "save_photogrammetry_anchor",
        "point_hlvr_player_input_modifier", "point_clientui_world_panel", "point_render_attr_curve", "snd_opvar_set_point", "env_sky",
        "point_entity_fader", "worldspawn", "env_combined_light_probe_volume", "env_cubemap_fog"
    };

    public static string Name(string value) => value.Replace("[PR#]", "", StringComparison.Ordinal).Trim();

    public static List<VmfEntity> Convert(IReadOnlyList<MapEntity> entities, MapConversionInputs inputs)
    {
        var result = new List<VmfEntity>();
        var byName = entities.Where(entity => entity.Get("targetname").Length > 0).GroupBy(entity => Name(entity.Get("targetname")), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var faded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entity in entities)
        {
            var noted = inputs.Notes.Count;
            var converted = ConvertOne(entity, inputs);
            if (converted.Count == 0)
            {
                if (!Dropped.Contains(entity.ClassName) && inputs.Notes.Count == noted) inputs.Notes.Add($"Dropped {entity.ClassName} {Name(entity.Get("targetname"))}: no Source 1 equivalent");
                continue;
            }
            foreach (var output in entity.Outputs)
                foreach (var (name, value) in Connection(output, byName, faded, inputs)) converted[0].Outputs.Add(new(name, value));
            result.AddRange(converted);
        }
        foreach (var entity in result.Where(entity => faded.Contains(entity.Get("targetname")))) entity.Set("rendermode", "1");
        result.AddRange(Cubemaps(entities));
        result.AddRange(Fog(entities, inputs.FogColor));
        return [.. inputs.SceneOnly ? Scene(result, inputs) : result, .. Tonemap()];
    }

    private static readonly HashSet<string> SceneClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "light", "light_spot", "light_environment", "env_cubemap", "env_fog_controller", "move_rope", "keyframe_rope", "info_particle_system"
    };

    private static readonly HashSet<string> LightClasses = new(StringComparer.OrdinalIgnoreCase) { "light", "light_spot", "light_environment" };

    private static List<VmfEntity> Scene(List<VmfEntity> entities, MapConversionInputs inputs)
    {
        var kept = entities.Where(entity => SceneClasses.Contains(entity.ClassName))
            .Where(entity => entity.ClassName != "env_fog_controller" || entity.Get("fogenable") == "1").ToList();
        foreach (var entity in kept)
        {
            entity.Outputs.Clear();
            if (LightClasses.Contains(entity.ClassName) || entity.ClassName is "env_fog_controller" or "info_particle_system")
                entity.Keys.RemoveAll(pair => pair.Key.Equals("targetname", StringComparison.OrdinalIgnoreCase));
            if (LightClasses.Contains(entity.ClassName)) entity.Keys.RemoveAll(pair => pair.Key.Equals("spawnflags", StringComparison.OrdinalIgnoreCase));
        }
        inputs.Notes.Add($"Scene only: kept {kept.Count} of {entities.Count} converted entities (lights, cubemaps, fog, ropes and particles)");
        return kept;
    }

    private static List<VmfEntity> ConvertOne(MapEntity entity, MapConversionInputs inputs)
    {
        var origin = entity.Vector("origin");
        var angles = entity.Vector("angles");
        var name = Name(entity.Get("targetname"));
        VmfEntity Make(string className)
        {
            var made = new VmfEntity(className);
            if (name.Length > 0) made.Set("targetname", name);
            return made.Set("origin", origin);
        }
        switch (entity.ClassName.ToLowerInvariant())
        {
            case "light_omni":
                return [Light(Make("light"), entity, inputs)];
            case "light_spot":
            case "light_ortho":
                return [Spot(Make("light_spot"), entity, inputs)];
            case "light_environment":
                return [Sun(Make("light_environment"), entity)];
            case "info_player_start":
                return [Make("info_player_start").Set("angles", new V3(0, angles.Y, 0))];
            case "info_target":
                return [Make("info_target").Set("angles", angles)];
            case "point_teleport":
                return [Make("point_teleport").Set("angles", angles).Set("target", Name(entity.Get("target"))).Set("spawnflags", "0")];
            case "logic_relay":
                return [Make("logic_relay").Set("spawnflags", entity.Flag("TriggerOnce") ? "1" : "0").Set("StartDisabled", entity.Flag("StartDisabled") ? "1" : "0")];
            case "logic_auto":
                return [Make("logic_auto").Set("spawnflags", "1")];
            case "env_fade":
                return [Make("env_fade").Set("duration", entity.Number("duration")).Set("holdtime", entity.Number("holdtime")).Set("renderamt", entity.Number("renderamt", 255))
                    .Set("rendercolor", Rgb(entity.Color("rendercolor", [0, 0, 0]))).Set("spawnflags", entity.Get("spawnflags", "0"))];
            case "env_soundscape":
                return [Make("env_soundscape").Set("soundscape", entity.Get("soundscape")).Set("radius", "-1").Set("StartDisabled", "0")];
            case "point_soundevent":
            case "snd_event_point":
                return [Make("ambient_generic").Set("message", entity.Get("soundName")).Set("health", "10").Set("pitch", "100").Set("pitchstart", "100")
                    .Set("radius", "10000").Set("spawnflags", entity.Flag("startOnSpawn") ? "1" : "17")];
            case "info_particle_system":
                return Particle(Make("info_particle_system"), entity, angles, inputs);
            case "path_particle_rope":
                return Rope(entity, name, inputs);
            case "prop_dynamic":
            case "prop_dynamic_override":
            case "prop_physics":
            case "prop_physics_override":
                return Prop(Make("prop_dynamic"), entity, angles, inputs);
            case "trigger_teleport":
                return Brush(Make("trigger_teleport").Set("target", Name(entity.Get("target"))).Set("landmark", "").Set("spawnflags", "1")
                    .Set("StartDisabled", entity.Flag("StartDisabled") ? "1" : "0"), entity, "tools/toolstrigger", inputs);
            case "func_movelinear":
                return Brush(Make("func_movelinear").Set("movedir", new V3(0, angles.Y, 0)).Set("speed", "100").Set("movedistance", entity.Get("movedistance", "100"))
                    .Set("rendermode", "10"), entity, "tools/toolsnodraw", inputs);
            default:
                return [];
        }
    }

    private static string Rgb(double[] color) => string.Join(' ', color.Take(3).Select(value => Math.Round(value).ToString(CultureInfo.InvariantCulture)));

    /// <summary>The <c>_light</c> value: colour, and the Alyx brightness times 255.</summary>
    /// <remarks>VRAD rescales an attenuated light so its value is the brightness 100 units away, multiplying by the
    /// attenuation there. Source 2 applies the raw falloff, so an attenuated light's brightness is divided by that same
    /// attenuation, 100 for a linear light and 10000 for a quadratic one, to land on the same radiance.</remarks>
    private static string LightValue(MapEntity entity, bool attenuated)
    {
        var color = entity.Color("color", [255, 255, 255]);
        var brightness = Math.Max(0, entity.Number("brightness", 1)) * 255;
        if (entity.ClassName.Equals("light_ortho", StringComparison.OrdinalIgnoreCase)) brightness *= OrthoBrightness;
        if (attenuated)
        {
            var (constant, linear, quadratic) = Attenuation(entity);
            brightness *= PointBrightness / Math.Max(1, constant + linear * 100 + quadratic * 10000);
        }
        return $"{Rgb(color)} {Vmf.Number(brightness)}";
    }

    private static (double Constant, double Linear, double Quadratic) Attenuation(MapEntity entity)
    {
        var linear = entity.Number("attenuation1", 0);
        var quadratic = entity.Number("attenuation2", 0);
        return (linear == 0 && quadratic == 0 ? 1 : entity.Number("attenuation0", 0), linear, quadratic);
    }

    /// <summary>Copies the falloff: Alyx's constant, linear and quadratic weights and its range, which VRAD reads as a hard cut-off.</summary>
    private static VmfEntity Falloff(VmfEntity light, MapEntity entity)
    {
        var (constant, linear, quadratic) = Attenuation(entity);
        light.Set("_constant_attn", constant).Set("_linear_attn", linear).Set("_quadratic_attn", quadratic);
        light.Set("_fifty_percent_distance", "0").Set("_zero_percent_distance", "0");
        if (entity.Number("range") > 0) light.Set("_distance", entity.Number("range"));
        return light;
    }

    private static VmfEntity Light(VmfEntity light, MapEntity entity, MapConversionInputs inputs)
    {
        light.Set("_light", LightValue(entity, true)).Set("_lightHDR", "-1 -1 -1 1").Set("_lightscaleHDR", "1").Set("style", "0");
        if (!entity.Flag("enabled", true)) light.Set("spawnflags", "1");
        return Falloff(light, entity);
    }

    private static VmfEntity Spot(VmfEntity light, MapEntity entity, MapConversionInputs inputs)
    {
        var precomputed = EntityLump.Numbers(entity.Get("precomputedirection"));
        var forward = precomputed.Length == 3 ? new V3(precomputed[0], precomputed[1], precomputed[2]).Normalized() : Basis.FromAngles(entity.Vector("angles")).Forward;
        var pitch = Fmt.Degrees(Math.Atan2(-forward.Z, Math.Sqrt(forward.X * forward.X + forward.Y * forward.Y)));
        var yaw = Fmt.Degrees(Math.Atan2(forward.Y, forward.X));
        light.Set("angles", new V3(pitch, yaw, 0)).Set("pitch", -pitch);
        var ortho = entity.ClassName.Equals("light_ortho", StringComparison.OrdinalIgnoreCase);
        light.Set("_light", LightValue(entity, !ortho)).Set("_lightHDR", "-1 -1 -1 1").Set("_lightscaleHDR", "1").Set("style", "0");
        if (ortho)
        {
            inputs.Notes.Add($"light_ortho at {Vmf.Vector(entity.Vector("origin"))} became a narrow spot light drawn back along its beam, so it lands nearly parallel on its box: Source 1 has no boxed directional light");
            var (outer, inner) = OrthoCone(entity);
            light.Set("origin", entity.Vector("origin") - forward * OrthoSetBack);
            light.Set("_inner_cone", Math.Round(inner, 1)).Set("_cone", Math.Round(outer, 1)).Set("_exponent", "0");
            light.Set("_constant_attn", "1").Set("_linear_attn", "0").Set("_quadratic_attn", "0");
            if (entity.Number("range") > 0) light.Set("_distance", entity.Number("range") + OrthoSetBack);
        }
        else
        {
            light.Set("_inner_cone", entity.Number("innerconeangle", 30)).Set("_cone", entity.Number("outerconeangle", 45)).Set("_exponent", "1");
            Falloff(light, entity);
        }
        if (!entity.Flag("enabled", true)) light.Set("spawnflags", "1");
        return light;
    }

    /// <summary>How far an ortho light's stand-in spot sits behind it along the beam. An ortho light's rays are parallel,
    /// a spot's spread from a point, so moving the point back narrows the spread until the beam lands on the box's area
    /// instead of everything below the light. 1024 keeps the spot inside a map of usual height.</summary>
    private const double OrthoSetBack = 1024;

    /// <summary>The spot cone of an ortho light's bright core where it lands, seen from the set-back point: a quarter of
    /// the box's larger side, since its soft cookie fades the outer half, over the distance to the middle of the range it was baked for, with a soft inner cone like the
    /// box's soft cookie.</summary>
    private static (double Outer, double Inner) OrthoCone(MapEntity entity)
    {
        var half = Math.Max(entity.Number("ortholightwidth", 512), entity.Number("ortholightheight", 512)) / 4;
        var near = entity.Number("precomputedminrange", 0);
        var far = entity.Number("precomputedmaxrange", entity.Number("range", 1000));
        var outer = Math.Clamp(Fmt.Degrees(Math.Atan2(half, OrthoSetBack + Math.Max(1, (near + far) / 2))), 2, 85);
        return (outer, outer * 0.7);
    }

    private static VmfEntity Sun(VmfEntity sun, MapEntity entity)
    {
        var forward = Basis.FromAngles(entity.Vector("angles")).Forward;
        var pitch = Fmt.Degrees(Math.Atan2(-forward.Z, Math.Sqrt(forward.X * forward.X + forward.Y * forward.Y)));
        var yaw = Fmt.Degrees(Math.Atan2(forward.Y, forward.X));
        var ambient = entity.Color("skyambientbounce", [0, 0, 0]);
        return sun.Set("angles", new V3(0, yaw, 0)).Set("pitch", -pitch).Set("_light", LightValue(entity, false)).Set("_ambient", $"{Rgb(ambient)} {Vmf.Number(255 * entity.Number("bouncescale", 1) * AmbientBrightness)}")
            .Set("_lightHDR", "-1 -1 -1 1").Set("_ambientHDR", "-1 -1 -1 1").Set("_lightscaleHDR", "1").Set("_AmbientScaleHDR", "1").Set("SunSpreadAngle", "0");
    }

    private static List<VmfEntity> Particle(VmfEntity system, MapEntity entity, V3 angles, MapConversionInputs inputs)
    {
        var effect = entity.Get("effect_name");
        var name = inputs.Particle(effect);
        if (name is null)
        {
            inputs.Notes.Add($"Dropped particle {effect}: it was not ported");
            return [];
        }
        return [system.Set("angles", angles).Set("effect_name", name).Set("start_active", entity.Flag("start_active", true) ? "1" : "0")];
    }

    /// <summary>A prop's <c>solid</c> keyvalue: 6 collides through its <c>.phy</c>, 0 collides with nothing.</summary>
    public static string Solid(bool solid) => solid ? "6" : "0";

    private static List<VmfEntity> Prop(VmfEntity prop, MapEntity entity, V3 angles, MapConversionInputs inputs)
    {
        var resource = Resources.Relative(entity.Get("model").Replace("\\\\", "/"));
        var model = inputs.Model(resource);
        if (model is null)
        {
            inputs.Notes.Add($"Dropped {entity.ClassName} {Name(entity.Get("targetname"))}: {resource} was not ported");
            return [];
        }
        var rotation = Basis.FromAngles(angles).Then(Basis.CompiledModelYaw);
        prop.Set("angles", rotation.ToAngles()).Set("model", model.Model).Set("solid", Solid(inputs.SolidProps && model.Solid)).Set("DisableBoneFollowers", "1");
        var animation = entity.Get("DefaultAnim");
        if (animation.Length > 0) prop.Set("DefaultAnim", animation);
        var skin = entity.Get("skin");
        if (skin.Length > 0 && int.TryParse(skin, out _)) prop.Set("skin", skin);
        prop.Set("renderamt", entity.Number("renderamt", 255)).Set("rendercolor", Rgb(entity.Color("rendercolor", [255, 255, 255])));
        if (entity.Number("renderamt", 255) < 255) prop.Set("rendermode", "1");
        return [prop];
    }

    private static List<VmfEntity> Brush(VmfEntity brush, MapEntity entity, string material, MapConversionInputs inputs)
    {
        var resource = Resources.Relative(entity.Get("model").Replace("\\\\", "/"));
        var key = Path.ChangeExtension(resource, null);
        if (!inputs.BrushBounds.TryGetValue(key, out var local) || local.Empty)
        {
            inputs.Notes.Add($"Dropped {entity.ClassName} {Name(entity.Get("targetname"))}: no collision bounds for {resource}");
            return [];
        }
        var placed = VvdBounds.Transform(local, Basis.FromAngles(entity.Vector("angles")), entity.Vector("origin"));
        brush.Brushes.Add(new VmfBox(Snap(placed.Min, Math.Floor), Snap(placed.Max, Math.Ceiling), material));
        return [brush];
    }

    private static V3 Snap(V3 value, Func<double, double> round) => new(round(value.X), round(value.Y), round(value.Z));

    /// <summary>A Source 2 particle rope becomes a chain of Source 1 rope keyframes, one per path node.</summary>
    /// <remarks>Each node holds nine numbers: its position, then its incoming and outgoing tangents, in the entity's
    /// space. The sag Source 1 needs is the extra length of the Bezier curve the tangents shape over the straight line
    /// between the nodes.</remarks>
    private static List<VmfEntity> Rope(MapEntity entity, string name, MapConversionInputs inputs)
    {
        var numbers = EntityLump.Numbers(entity.Get("pathNodes"));
        var count = numbers.Length / 9;
        if (count < 2)
        {
            inputs.Notes.Add($"Dropped path_particle_rope at {Vmf.Vector(entity.Vector("origin"))}: fewer than two path nodes");
            return [];
        }
        var basis = Basis.FromAngles(entity.Vector("angles"));
        var origin = entity.Vector("origin");
        var nodes = Enumerable.Range(0, count).Select(index => (
            Position: origin + basis.Apply(new V3(numbers[index * 9], numbers[index * 9 + 1], numbers[index * 9 + 2])),
            In: basis.Apply(new V3(numbers[index * 9 + 3], numbers[index * 9 + 4], numbers[index * 9 + 5])),
            Out: basis.Apply(new V3(numbers[index * 9 + 6], numbers[index * 9 + 7], numbers[index * 9 + 8])))).ToList();
        var prefix = name.Length > 0 ? name : $"rope_{Math.Abs((int)origin.X)}_{Math.Abs((int)origin.Y)}_{Math.Abs((int)origin.Z)}";
        var width = Math.Max(0.5, entity.Number("radius", 2));
        var ropes = new List<VmfEntity>();
        for (var index = 0; index < count; index++)
        {
            var rope = new VmfEntity(index == 0 ? "move_rope" : "keyframe_rope").Set("targetname", $"{prefix}_{index}").Set("origin", nodes[index].Position);
            if (index + 1 < count)
            {
                var slack = Math.Max(0, CurveLength(nodes[index].Position, nodes[index].Position + nodes[index].Out, nodes[index + 1].Position + nodes[index + 1].In, nodes[index + 1].Position)
                    - (nodes[index + 1].Position - nodes[index].Position).Length);
                rope.Set("NextKey", $"{prefix}_{index + 1}").Set("Slack", Math.Round(slack));
            }
            rope.Set("Width", width).Set("Subdiv", "4").Set("RopeMaterial", inputs.RopeMaterial).Set("TextureScale", "1").Set("Type", "0").Set("Collide", "0")
                .Set("Dangling", "0").Set("Breakable", "0").Set("Barbed", "0").Set("MoveSpeed", "64").Set("spawnflags", "1");
            ropes.Add(rope);
        }
        return ropes;
    }

    private static double CurveLength(V3 a, V3 b, V3 c, V3 d)
    {
        var length = 0.0;
        var previous = a;
        for (var step = 1; step <= 64; step++)
        {
            var t = step / 64.0;
            var u = 1 - t;
            var point = a * (u * u * u) + b * (3 * u * u * t) + c * (3 * u * t * t) + d * (t * t * t);
            length += (point - previous).Length;
            previous = point;
        }
        return length;
    }

    /// <summary>Each Alyx light probe volume bakes a cubemap at its origin, so each becomes an <c>env_cubemap</c> there.</summary>
    private static IEnumerable<VmfEntity> Cubemaps(IReadOnlyList<MapEntity> entities) =>
        entities.Where(entity => entity.ClassName is "env_combined_light_probe_volume" or "env_cubemap" or "env_cubemap_box" or "env_light_probe_volume")
            .Select(entity => new VmfEntity("env_cubemap").Set("origin", entity.Vector("origin")).Set("cubemapsize", "0"));

    /// <summary>Alyx's cubemap fog becomes a Source 1 fog controller with the same start and end distances.</summary>
    /// <remarks>Source 2 colours cubemap fog with a sky cube texture, so the colour is the sky's horizon when the sky's
    /// faces could be read, and otherwise white for the menu's white sky. Source 2's height falloff keeps fog off the
    /// nearest ground, so the fog starts no closer than a tenth of its end distance. The first enabled
    /// fog is the map's master, and named fogs stay switchable through the TurnOn and TurnOff inputs their relays send.</remarks>
    private static IEnumerable<VmfEntity> Fog(IReadOnlyList<MapEntity> entities, string measured)
    {
        var fogs = entities.Where(entity => entity.ClassName == "env_cubemap_fog").ToList();
        var master = fogs.FirstOrDefault(entity => !entity.Flag("StartDisabled")) ?? fogs.FirstOrDefault(entity => Name(entity.Get("targetname")).Contains("startup")) ?? fogs.FirstOrDefault();
        foreach (var fog in fogs)
        {
            var color = measured.Length > 0 ? measured : fog.Get("cubemapfogtexture").Contains("white", StringComparison.OrdinalIgnoreCase) ? "255 255 255" : "128 128 128";
            yield return new VmfEntity("env_fog_controller").Set("targetname", Name(fog.Get("targetname"))).Set("origin", fog.Vector("origin"))
                .Set("fogenable", fog == master ? "1" : "0").Set("fogblend", "0").Set("fogcolor", color).Set("fogcolor2", color)
                .Set("fogstart", Math.Max(fog.Number("cubemapfogstartdistance", 0), fog.Number("cubemapfogenddistance", 4000) / 10))
                .Set("fogend", fog.Number("cubemapfogenddistance", 4000)).Set("fogmaxdensity", "1")
                .Set("farz", "-1").Set("foglerptime", "1").Set("spawnflags", fog == master ? "1" : "0");
        }
    }

    /// <summary>A tonemap controller held at exposure 1, which a logic_auto sets when the map spawns.</summary>
    /// <remarks>The light calibration matches Source 2 Viewer's render at exposure 1. Source 1's HDR auto exposure would
    /// otherwise brighten the dark scene by up to twice, lifting its walls and blowing out its lit ground. Bloom is kept
    /// low, since the white sky would otherwise bloom over the gate.</remarks>
    private static IEnumerable<VmfEntity> Tonemap()
    {
        yield return new VmfEntity("env_tonemap_controller").Set("targetname", "map_tonemap").Set("origin", "0 0 0");
        var auto = new VmfEntity("logic_auto").Set("spawnflags", "0").Set("origin", "0 0 16");
        foreach (var (input, value) in new[] { ("SetAutoExposureMin", "1"), ("SetAutoExposureMax", "1"), ("SetBloomScale", "0.2") })
            auto.Outputs.Add(new("OnMapSpawn", $"map_tonemap,{input},{value},0,-1"));
        yield return auto;
    }

    /// <summary>Rewrites one connection for Source 1, or drops it when its target or input has no equivalent.</summary>
    /// <remarks>Alyx fades the title logo with <c>point_entity_fader</c>, which Source 1 lacks. Its Start input becomes a
    /// short ramp of Alpha inputs on the faded prop over the fader's curve length, the curve's end value deciding whether
    /// it fades in or out.</remarks>
    private static IEnumerable<(string, string)> Connection(MapOutput output, IReadOnlyDictionary<string, MapEntity> byName, HashSet<string> faded, MapConversionInputs inputs)
    {
        var target = Name(output.Target);
        var times = output.Times <= 0 ? "-1" : output.Times.ToString(CultureInfo.InvariantCulture);
        string Line(string input, string parameter, double delay) => $"{target},{input},{parameter},{Vmf.Number(delay)},{times}";
        if (!byName.TryGetValue(target, out var receiver))
        {
            if (target.StartsWith('!')) yield return (output.Output, Line(output.Input, output.Parameter, output.Delay));
            else inputs.Notes.Add($"Dropped connection {output.Output} -> {target}.{output.Input}: no such entity");
            yield break;
        }
        switch (receiver.ClassName.ToLowerInvariant(), output.Input.ToLowerInvariant())
        {
            case ("point_soundevent" or "snd_event_point", "startsound"):
                yield return (output.Output, Line("PlaySound", "", output.Delay));
                break;
            case ("point_soundevent" or "snd_event_point", "stopsound"):
                yield return (output.Output, Line("StopSound", "", output.Delay));
                break;
            case ("env_cubemap_fog", "enable"):
                yield return (output.Output, Line("TurnOn", "", output.Delay));
                break;
            case ("env_cubemap_fog", "disable"):
                yield return (output.Output, Line("TurnOff", "", output.Delay));
                break;
            case ("point_entity_fader", "start"):
                var prop = Name(receiver.Get("target"));
                var numbers = EntityLump.Numbers(receiver.Get("m_vDomainMaxs"));
                var duration = numbers.Length > 0 ? numbers[0] : 1.0;
                var end = EntityLump.Numbers(receiver.Get("y")).FirstOrDefault(1.0);
                faded.Add(prop);
                for (var step = 0; step <= 4; step++)
                {
                    var fraction = step / 4.0;
                    var alpha = end >= 0.5 ? fraction : 1 - fraction;
                    yield return (output.Output, $"{prop},Alpha,{Math.Round(alpha * 255)},{Vmf.Number(output.Delay + duration * fraction)},{times}");
                }
                break;
            case ("env_sky" or "env_spherical_vignette" or "point_render_attr_curve", _):
                inputs.Notes.Add($"Dropped connection {output.Output} -> {target}.{output.Input}: {receiver.ClassName} has no Source 1 equivalent");
                break;
            default:
                yield return (output.Output, Line(output.Input, output.Parameter, output.Delay));
                break;
        }
    }
}
