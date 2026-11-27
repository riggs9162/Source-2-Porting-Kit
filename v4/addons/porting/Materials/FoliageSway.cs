using System.Globalization;

namespace PortingKit.Addons.Porting;

/// <summary>Half-Life: Alyx's foliage wind, read from a vr_complex material and rewritten as Source 1 <c>$treesway</c>.</summary>
/// <remarks>
/// <para>Alyx bends foliage in three bands, each a deflection with a start and end distance in model units: the trunk by height,
/// branches by distance from the trunk, and fronds (single leaves and cards) as a flutter at their tips. Source 1's tree sway in
/// tree_sway.h has the same shape with fewer knobs: a trunk term scaled by <c>saturate((z - H * startheight) / ((1 - startheight) * H))</c>,
/// a branch term scaled by the same expression over the radius from the model's Z axis, both multiplied by one shared strength, and a
/// small "scrumble" jitter on top. The bands therefore map one to one onto height, radius and scrumble, and only the shared strength
/// needs reconciling.</para>
/// <para>Alyx's deflection is a bend per unit of distance, so the band's peak displacement in units is the deflection times the length
/// of the band. The strongest band sets <c>$treeswaystrength</c>, and a weaker branch band is reproduced by stretching the radius so
/// that the branch scale reaches only its share of the strength at the authored end. A material with no trunk motion, such as grass
/// or a fern, bends from its root instead, using its strongest band as the height. The peak is divided by the shader's own gain, the
/// static wind length times the 1.1 peak of its slow sine, so the authored peak is what moves.</para>
/// <para><c>$treeswaystatic</c> is always on, because almost no Garry's Mod map has an env_wind. The values are approximations of a
/// different animation system and are worth checking by eye, but they keep every material of one tree moving together, since Alyx
/// authors the same bands on its bark and its leaves.</para>
/// </remarks>
public sealed record FoliageSway
{
    /// <summary>The length of the wind vector Source's static tree sway uses, <c>[0.5 0.5]</c>.</summary>
    private const double StaticWind = 0.70710678;

    /// <summary>The peak of the shader's slow trunk sine, <c>sin + 0.1</c>.</summary>
    private const double TrunkPeak = 1.1;

    /// <summary>The furthest a weaker branch band may stretch the radius, so the branch term never vanishes entirely.</summary>
    private const double MaximumRadiusStretch = 8.0;

    /// <summary>The value of F_FOLIAGE_ANIMATION: 1 canopies and bark, 2 the hand-interactive palm, 3 shrubs and ferns, 4 grass cards.</summary>
    public int Mode { get; init; }

    public double Height { get; init; }
    public double StartHeight { get; init; }
    public double Radius { get; init; }
    public double StartRadius { get; init; }
    public double Strength { get; init; }
    public double ScrumbleStrength { get; init; }
    public double ScrumbleFrequency { get; init; }
    public double ScrumbleSpeed { get; init; }

    /// <summary>Reads the wind bands, or returns null when the material does not animate.</summary>
    /// <param name="mode">The F_FOLIAGE_ANIMATION value.</param>
    /// <param name="scalar">Looks up one authored g_fl value.</param>
    public static FoliageSway? From(int mode, Func<string, double?> scalar)
    {
        if (mode <= 0) return null;
        var trunk = Band(scalar, "Trunk");
        var branch = Band(scalar, "Branch");
        var frond = Band(scalar, "Frond", scalar("g_flFrondFlutter") ?? 0.0);
        var bending = trunk.Peak > 0 ? trunk : new[] { branch, frond }.MaxBy(band => band.Peak)!;
        var reach = Math.Max(bending.Peak, branch.Peak);
        if (reach <= 0 && frond.Deflection <= 0) return null;
        var strength = reach / (StaticWind * TrunkPeak);
        var stretch = branch.Peak > 0 ? Math.Clamp(reach / branch.Peak, 1.0, MaximumRadiusStretch) : MaximumRadiusStretch;
        var radiusEnd = branch.End > 0 ? branch.End : Math.Max(bending.End, 1.0);
        var incoherence = Math.Max(scalar("g_flFrondSpatialIncoherence") ?? 0.0, scalar("g_flSpatialIncoherence") ?? 0.0);
        return new FoliageSway
        {
            Mode = mode,
            Height = Math.Max(bending.End, 1.0),
            StartHeight = bending.StartFraction,
            Radius = radiusEnd * stretch,
            StartRadius = branch.End > 0 ? branch.StartFraction / stretch : 0.0,
            Strength = strength,
            ScrumbleStrength = Math.Clamp(frond.Deflection * 0.5, 0.0, 2.0),
            ScrumbleFrequency = 10.0 * (1.0 + incoherence),
            ScrumbleSpeed = 3.0
        };
    }

    /// <summary>One authored band: its deflection, end distance and start as a fraction of the end.</summary>
    private sealed record WindBand(double Deflection, double End, double StartFraction)
    {
        public double Peak => Deflection * End * (1.0 - StartFraction);
    }

    private static WindBand Band(Func<string, double?> scalar, string name, double? deflection = null)
    {
        var amount = Math.Max(deflection ?? scalar($"g_fl{name}Deflection") ?? 0.0, 0.0);
        var start = Math.Max(scalar($"g_fl{name}DeflectionStart") ?? 0.0, 0.0);
        var end = Math.Max(scalar($"g_fl{name}DeflectionEnd") ?? 0.0, 0.0);
        var fraction = end > 0 ? Math.Clamp(start / end, 0.0, 0.95) : 0.0;
        return new WindBand(amount, end, fraction);
    }

    /// <summary>The VMT keys, all of them: the shader reads every subparameter and its defaults suit a 1000-unit tree, not this one.</summary>
    public OrderedDictionary<string, string> Parameters() => new()
    {
        ["$treesway"] = "1",
        ["$treeswaystatic"] = "1",
        ["$treeswayheight"] = Number(Height),
        ["$treeswaystartheight"] = Number(StartHeight),
        ["$treeswayradius"] = Number(Radius),
        ["$treeswaystartradius"] = Number(StartRadius),
        ["$treeswayspeed"] = "1",
        ["$treeswaystrength"] = Number(Strength),
        ["$treeswayscrumblespeed"] = Number(ScrumbleSpeed),
        ["$treeswayscrumblestrength"] = Number(ScrumbleStrength),
        ["$treeswayscrumblefrequency"] = Number(ScrumbleFrequency),
        ["$treeswayfalloffexp"] = "1.5",
        ["$treeswayscrumblefalloffexp"] = "1",
        ["$treeswayspeedhighwindmultiplier"] = "2",
        ["$treeswayspeedlerpstart"] = "3",
        ["$treeswayspeedlerpend"] = "6"
    };

    private static string Number(double value) => Math.Round(value, 4).ToString("0.####", CultureInfo.InvariantCulture);
}
