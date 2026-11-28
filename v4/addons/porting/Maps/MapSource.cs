using System.Text.Json.Nodes;

namespace PortingKit.Addons.Porting;

/// <summary>One object a Source 2 world node draws: a model with a transform.</summary>
public sealed record SceneObject(string Model, Basis Rotation, V3 Origin, string Skin, double[] Tint, int Flags);

/// <summary>A compiled Source 2 map and the packs its content comes from.</summary>
/// <remarks>Alyx keeps each map in its own single-file pack, <c>game/hlvr/maps/&lt;map&gt;.vpk</c>, holding the
/// <c>.vmap_c</c>, its entity lumps, world nodes and baked world meshes. Everything a map shares with other maps, its
/// props, materials, particles and sounds, sits in the game's <c>pak01_dir.vpk</c> beside the <c>maps</c> folder, and a
/// few engine particles sit in <c>core/pak01_dir.vpk</c>.</remarks>
public sealed class MapSource
{
    public required string Pack { get; init; }
    public required string Resource { get; init; }
    public required string Name { get; init; }
    public required string GamePack { get; init; }
    public string CorePack { get; init; } = "";

    /// <summary>The folder inside the pack holding the map's lumps, such as <c>maps/startup/</c>.</summary>
    public string Folder => $"maps/{Name}/";

    public static MapSource Resolve(string link)
    {
        var text = link.Trim();
        string pack;
        string resource;
        if (VpkUrl.Parse(text) is { } parsed) (pack, resource) = parsed;
        else throw new InvalidDataException($"Give the map as a pack link such as vpk:steam:546560/game/hlvr/maps/startup.vpk:maps/startup.vmap_c, not {text}");
        if (!File.Exists(pack)) throw new InvalidDataException($"The map's pack does not exist: {pack}");
        if (!resource.EndsWith(".vmap_c", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"The link must name a compiled map (.vmap_c): {resource}");
        var name = Path.GetFileNameWithoutExtension(resource);
        var game = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(pack))) ?? "";
        var gamePack = Path.Combine(game, "pak01_dir.vpk");
        var corePack = Path.Combine(Path.GetDirectoryName(game) ?? "", "core", "pak01_dir.vpk");
        return new MapSource
        {
            Pack = Path.GetFullPath(pack), Resource = resource, Name = name, GamePack = File.Exists(gamePack) ? gamePack : "",
            CorePack = File.Exists(corePack) ? corePack : ""
        };
    }

    /// <summary>The pack's files under the map's folder with an extension, read from the pack directory without Source 2 Viewer.</summary>
    public IReadOnlyList<string> Files(string subfolder, string extension) => VpkListing.Under(Pack, Folder + subfolder, extension);

    /// <summary>Decompiles every entity lump of the map and reads its entities.</summary>
    public async Task<List<MapEntity>> ReadEntitiesAsync(string vrf, string work, PortContext context)
    {
        var lumps = Files("entities/", ".vents_c");
        if (lumps.Count == 0) throw new InvalidDataException($"The map has no entity lumps under {Folder}entities/");
        var output = Path.Combine(work, "entities");
        if (Directory.Exists(output)) Directory.Delete(output, true);
        var result = await PackReads.RunAsync(() => context.Processes.RunAsync(
            new ProcessRequest(vrf, ["-i", Pack, "-f", string.Join(',', lumps), "-d", "-o", output]), line => { }, context.Token), context.Token);
        if (result.ExitCode != 0) throw new InvalidDataException($"Source 2 Viewer could not decompile the entity lumps (exit {result.ExitCode})");
        var entities = new List<MapEntity>();
        foreach (var path in Directory.GetFiles(output, "*.vents", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            entities.AddRange(EntityLump.Parse(File.ReadAllText(path)));
        context.Log($"Read {entities.Count} entities from {lumps.Count} entity lump(s)");
        return entities;
    }

    /// <summary>Reads every scene object of every world node.</summary>
    public async Task<List<SceneObject>> ReadSceneObjectsAsync(string vrf, PortContext context)
    {
        var nodes = Files("worldnodes/", ".vwnod_c");
        var dump = await PackReads.RunAsync(() => VrfExporter.RunBlockDumpAsync(vrf, Pack, string.Join(',', nodes), "vwnod_c", "DATA", context), context.Token)
            ?? throw new InvalidDataException("Source 2 Viewer could not read the map's world nodes");
        var objects = new List<SceneObject>();
        foreach (var document in Kv3.ParseDocuments(dump))
            foreach (var item in document.Get("m_sceneObjects").Arr())
                if (Read(item) is { } scene) objects.Add(scene);
        context.Log($"Read {objects.Count} scene objects from {nodes.Count} world node(s)");
        return objects;
    }

    private static SceneObject? Read(JsonNode? item)
    {
        var model = item.Get("m_renderableModel").Str();
        if (model.Length == 0) return null;
        var rows = item.Get("m_vTransform").Arr().Select(row => row.Doubles()).ToArray();
        if (rows.Length != 3 || rows.Any(row => row.Length != 4)) return null;
        var rotation = new Basis(new(rows[0][0], rows[1][0], rows[2][0]), new(rows[0][1], rows[1][1], rows[2][1]), new(rows[0][2], rows[1][2], rows[2][2]));
        var flags = item.Get("m_nObjectTypeFlags") is JsonValue value && value.TryGetValue<long>(out var number) ? (int)number : 0;
        return new SceneObject(Resources.Relative(model), rotation, new(rows[0][3], rows[1][3], rows[2][3]), item.Get("m_skin").Str(), item.Get("m_vTintColor").Doubles(), flags);
    }

    /// <summary>Lists the materials a set of compiled models and meshes reference.</summary>
    public static async Task<List<string>> MaterialsOfAsync(string vrf, string pack, IReadOnlyCollection<string> models, PortContext context)
    {
        if (models.Count == 0) return [];
        var meshes = new HashSet<string>(models, StringComparer.OrdinalIgnoreCase);
        var first = await PackReads.RunAsync(() => VrfExporter.DumpRerlAsync(vrf, pack, string.Join(',', models), "vmdl_c", context), context.Token);
        foreach (var mesh in first.Where(path => path.EndsWith(".vmesh", StringComparison.OrdinalIgnoreCase))) meshes.Add(mesh + "_c");
        var second = await PackReads.RunAsync(() => VrfExporter.DumpRerlAsync(vrf, pack, string.Join(',', meshes), "vmdl_c,vmesh_c", context), context.Token);
        return first.Concat(second).Where(path => path.EndsWith(".vmat", StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToList();
    }
}
