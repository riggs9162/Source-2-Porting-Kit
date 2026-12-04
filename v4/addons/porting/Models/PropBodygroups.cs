using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PortingKit.Addons.Porting;

/// <summary>One choice of a ported bodygroup: the Source 2 choice it comes from and the authored meshes it shows.</summary>
public sealed record PropBodygroupChoice(long SourceValue, IReadOnlyList<string> Meshes);

/// <summary>One ported bodygroup, its choices in Source 1 order; the first is what the prop shows by default.</summary>
public sealed record PropBodygroup(string Name, IReadOnlyList<PropBodygroupChoice> Choices, long SourceDefault);

/// <summary>How a prop's Source 2 mesh groups become Source 1 bodygroups.</summary>
/// <param name="Always">Authored meshes every choice keeps: autodefault geometry and single-choice groups shown by default.</param>
public sealed record PropBodygroupPlan(IReadOnlyList<string> Always, IReadOnlyList<PropBodygroup> Groups)
{
    /// <summary>The meshes a still form shows: everything always on and each group's first choice.</summary>
    public IReadOnlySet<string> Shown => Always.Concat(Groups.SelectMany(group => group.Choices[0].Meshes)).ToHashSet(StringComparer.Ordinal);

    /// <summary>Every mesh some bodygroup choice owns that the still form leaves out.</summary>
    public IReadOnlySet<string> Hidden => Groups.SelectMany(group => group.Choices.Skip(1).SelectMany(choice => choice.Meshes)).Except(Shown).ToHashSet(StringComparer.Ordinal);

    /// <summary>The plan as recorded in the conversion report, with each Source 1 choice's Source 2 value.</summary>
    public JsonObject Report() => new()
    {
        ["always"] = new JsonArray(Always.Select(name => (JsonNode?)name).ToArray()),
        ["bodygroups"] = new JsonArray(Groups.Select(group => (JsonNode?)new JsonObject
        {
            ["name"] = group.Name, ["source_default"] = group.SourceDefault,
            ["choices"] = new JsonArray(group.Choices.Select((choice, index) => (JsonNode?)new JsonObject
            {
                ["index"] = index, ["source_value"] = choice.SourceValue, ["meshes"] = new JsonArray(choice.Meshes.Select(name => (JsonNode?)name).ToArray())
            }).ToArray())
        }).ToArray())
    };
}

/// <summary>Plans Source 1 bodygroups from the mesh groups a Source 2 model authors.</summary>
/// <remarks>
/// <para>Source 2 groups such as <c>rack_light1_@0</c> to <c>@2</c> are choices of one bodygroup, decoded by
/// <see cref="RagdollAppearance.AuthoredBodygroups"/>. Without bodygroups every choice renders at once in the same place, so the
/// last one drawn hides the rest and the flashlight pass shows another.</para>
/// <para>Source 1 shows each bodygroup's first choice by default. That is Alyx's own default, except where Alyx starts a
/// group switched off, judged by an <c>off</c> token in its meshes' names: then the highest-numbered choice that is not off
/// comes first, because Alyx's game code turns those on and a prop is placed to be seen working. Where several lit choices
/// exist, such as red and green lamps, the highest-numbered one wins; the data says nothing more.</para>
/// </remarks>
public static partial class PropBodygroups
{
    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex TokenSplit();

    private static bool Off(IEnumerable<string> meshes) =>
        meshes.Any(mesh => TokenSplit().Split(mesh.ToLowerInvariant()).Contains("off", StringComparer.Ordinal));

    /// <summary>Plans the bodygroups, or returns null when the model authors none or a layout Source 1 cannot express.</summary>
    /// <param name="warnings">Receives the reason a layout falls back to one merged body.</param>
    public static PropBodygroupPlan? Plan(JsonObject fidelity, List<string> warnings)
    {
        if (!fidelity.Get("groups").Bool()) return null;
        List<int> automatic;
        List<AuthoredBodygroup> groups;
        try
        {
            (automatic, groups) = RagdollAppearance.AuthoredBodygroups(fidelity);
        }
        catch (Exception error) when (error is InvalidDataException or KeyNotFoundException)
        {
            warnings.Add($"Source bodygroups are combined into one body ({error.Message}); every mesh group choice renders together.");
            return null;
        }
        var names = new Dictionary<int, string>();
        foreach (var mesh in fidelity.Get("meshes").Arr())
            if ((mesh.Get("lod_mask").Lng() & 1) != 0) names[mesh.Get("index").Int()] = mesh.Get("name").Str();
        List<string> Names(IEnumerable<int> meshes) => [.. meshes.Where(names.ContainsKey).Select(index => names[index])];
        var always = Names(automatic);
        var planned = new List<PropBodygroup>();
        foreach (var group in groups)
        {
            var choices = group.Choices.Select(choice => new PropBodygroupChoice(choice.Value, Names(choice.Meshes))).ToList();
            if (choices.Count < 2)
            {
                if (choices.Count == 1 && choices[0].SourceValue == group.Default) always.AddRange(choices[0].Meshes);
                continue;
            }
            var first = choices.First(choice => choice.SourceValue == group.Default);
            if (Off(first.Meshes) && choices.Where(choice => choice.Meshes.Count > 0 && !Off(choice.Meshes)).MaxBy(choice => choice.SourceValue) is { } lit) first = lit;
            planned.Add(new PropBodygroup(group.Name, [first, .. choices.Where(choice => choice != first)], group.Default));
        }
        return planned.Count == 0 ? null : new PropBodygroupPlan(always, planned);
    }

    /// <summary>The authored mesh name of a glTF mesh, without the model-name prefix Source 2 Viewer adds.</summary>
    public static string MeshKey(string glbPath, string meshName)
    {
        var prefix = Path.GetFileNameWithoutExtension(glbPath) + ".";
        return meshName.StartsWith(prefix, StringComparison.Ordinal) ? meshName[prefix.Length..] : meshName;
    }
}
