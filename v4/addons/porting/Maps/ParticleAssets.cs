using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PortingKit.Addons.Porting;

/// <summary>Exports particle systems and their textures, converts them and writes the addon files that load them.</summary>
/// <remarks>Systems are exported with every child they name, a level at a time. The finished addon gets one
/// <c>particles/&lt;name&gt;.pcf</c>, for a map the per-map manifest <c>maps/&lt;map&gt;_particles.txt</c> the engine reads
/// when the map loads, and a shared Lua file that registers and precaches the systems, so they also work in any map. The
/// Lua registers them again once the map has spawned its entities, because the map's own particle manifest replaces the
/// particle files registered before it.</remarks>
public static partial class ParticleAssets
{
    [GeneratedRegex(@"m_ChildRef\s*=\s*resource:""([^""]+)""")]
    private static partial Regex ChildReference();

    [GeneratedRegex(@"(?:m_hTexture|m_hOverrideMaterial)\s*=\s*resource:""([^""]+)""")]
    private static partial Regex TextureReference();

    [GeneratedRegex(@"""(TextureColor|TextureTranslucency)""\s*""([^""]+)""")]
    private static partial Regex VmatTexture();

    public static async Task<Dictionary<string, string>> PortAsync(string vrf, IReadOnlyList<string> packs, IReadOnlyCollection<string> effects, string mapName,
        string space, int maxSize, string work, string addon, List<string> notes, PortContext context, string? prefix = null, bool mapManifest = true)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (effects.Count == 0) return names;
        var folder = Path.Combine(work, "particles");
        var listings = packs.Where(File.Exists).ToDictionary(pack => pack, pack => new HashSet<string>(VpkListing.Files(pack), StringComparer.OrdinalIgnoreCase));
        async Task ExportAsync(IEnumerable<string> resources)
        {
            foreach (var group in resources.Select(resource => resource + "_c").Distinct(StringComparer.OrdinalIgnoreCase)
                         .GroupBy(file => listings.FirstOrDefault(pair => pair.Value.Contains(file)).Key ?? ""))
            {
                if (group.Key.Length == 0)
                {
                    foreach (var file in group) notes.Add($"{file} is in none of the game's packs");
                    continue;
                }
                var result = await PackReads.RunAsync(() => context.Processes.RunAsync(
                    new ProcessRequest(vrf, ["-i", group.Key, "-f", string.Join(',', group), "-d", "-o", folder]), line => { }, context.Token), context.Token);
                if (result.ExitCode != 0) notes.Add($"Source 2 Viewer could not export particles from {Path.GetFileName(group.Key)} (exit {result.ExitCode})");
            }
        }
        string Local(string resource) => Path.Combine(folder, resource.Replace('/', Path.DirectorySeparatorChar));
        var pending = effects.Select(Resources.Relative).ToList();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var depth = 0; depth < 6 && pending.Count > 0; depth++)
        {
            await ExportAsync(pending.Where(seen.Add));
            pending = pending.Where(path => File.Exists(Local(path))).SelectMany(path => ChildReference().Matches(File.ReadAllText(Local(path))).Select(match => match.Groups[1].Value))
                .Where(path => !seen.Contains(path)).ToList();
        }
        var textures = seen.Where(path => File.Exists(Local(path))).SelectMany(path => TextureReference().Matches(File.ReadAllText(Local(path))).Select(match => match.Groups[1].Value)).ToList();
        await ExportAsync(textures);
        var vmatTextures = textures.Where(path => path.EndsWith(".vmat", StringComparison.OrdinalIgnoreCase) && File.Exists(Local(path)))
            .SelectMany(path => VmatTexture().Matches(File.ReadAllText(Local(path))).Select(match => match.Groups[2].Value)).ToList();
        if (vmatTextures.Count > 0) context.Log($"Particle materials use {vmatTextures.Count} texture(s), decoded beside them");

        JsonObject? Load(string effect)
        {
            var path = Local(Resources.Relative(effect));
            return File.Exists(path) ? Kv3.ParseDocuments(File.ReadAllText(path)).FirstOrDefault() : null;
        }
        var materials = new Dictionary<string, string>(StringComparer.Ordinal);
        string Material(string encoded)
        {
            if (materials.TryGetValue(encoded, out var known)) return known;
            var spec = SpriteSpec.Decode(encoded);
            var stem = Path.GetFileNameWithoutExtension(spec.Texture) + (spec.Additive ? "_add" : "");
            var relative = $"particle/{space}/{mapName}/{stem}";
            var image = SpriteImage(Local(spec.Texture), notes);
            if (image is null)
            {
                notes.Add($"Particle texture {spec.Texture} could not be decoded; the system draws Source 1's error texture");
                return materials[encoded] = relative + ".vmt";
            }
            WriteTexture(image, Path.Combine(addon, "materials", relative + ".vtf"), maxSize);
            var vmt = new StringBuilder("\"SpriteCard\"\n{\n");
            vmt.Append($"\t\"$basetexture\" \"{relative}\"\n\t\"$vertexcolor\" \"1\"\n\t\"$vertexalpha\" \"1\"\n");
            vmt.Append(spec.Additive ? "\t\"$additive\" \"1\"\n" : "\t\"$translucent\" \"1\"\n");
            if (Math.Abs(spec.Overbright - 1) > 0.001) vmt.Append($"\t\"$overbrightfactor\" \"{Vmf.Number(spec.Overbright)}\"\n");
            if (spec.MinSize > 0) vmt.Append($"\t\"$minsize\" \"{Vmf.Number(spec.MinSize)}\"\n");
            if (spec.MaxSize is > 0 and < 1000) vmt.Append($"\t\"$maxsize\" \"{Vmf.Number(spec.MaxSize)}\"\n");
            vmt.Append("}\n");
            Fmt.WriteText(Path.Combine(addon, "materials", relative + ".vmt"), vmt.ToString());
            return materials[encoded] = relative + ".vmt";
        }

        var port = new ParticlePort(prefix ?? mapName + "_", Material, Load, notes);
        foreach (var effect in effects)
            if (port.Convert(effect) is { } name) names[effect] = name;
        if (names.Count == 0) return names;
        var pcf = $"particles/{mapName}.pcf";
        port.Save(Path.Combine(addon, pcf.Replace('/', Path.DirectorySeparatorChar)));
        if (mapManifest) Fmt.WriteText(Path.Combine(addon, "maps", $"{mapName}_particles.txt"), $"particles_manifest\n{{\n\t\"file\" \"{pcf}\"\n}}\n");
        var lua = new StringBuilder();
        lua.Append($"--- Registers and precaches the particle systems in {pcf}, now and again once the map has spawned its entities, because the map's own particle manifest replaces what was registered before it.\n");
        lua.Append("local function register()\n");
        lua.Append($"    game.AddParticles(\"{pcf}\")\n\n");
        foreach (var name in port.Systems.Select(system => system.Name).Distinct().Order(StringComparer.Ordinal)) lua.Append($"    PrecacheParticleSystem(\"{name}\")\n");
        lua.Append("end\n\nregister()\n");
        lua.Append($"hook.Add(\"InitPostEntity\", \"{mapName}.particles\", register)\n");
        Fmt.WriteText(Path.Combine(addon, "lua", "autorun", $"{mapName}_particles.lua"), lua.ToString());
        context.Log($"Ported {names.Count} particle effect(s) into {pcf}");
        return names;
    }

    /// <summary>The image a sprite draws: the decoded texture, or the middle frame of a sheet's first sequence.</summary>
    /// <remarks>A material reference uses its colour map, with the translucency map as alpha when there is one.</remarks>
    private static ByteImage? SpriteImage(string resource, List<string> notes)
    {
        var folder = Path.GetDirectoryName(resource) ?? "";
        var stem = Path.GetFileNameWithoutExtension(resource);
        if (!Directory.Exists(folder)) return null;
        if (resource.EndsWith(".vmat", StringComparison.OrdinalIgnoreCase))
        {
            if (!File.Exists(resource)) return null;
            var text = File.ReadAllText(resource);
            string? Find(string key) => VmatTexture().Matches(text).Where(match => match.Groups[1].Value == key)
                .Select(match => Directory.GetFiles(folder, Path.GetFileName(match.Groups[2].Value)).FirstOrDefault()).FirstOrDefault(path => path is not null);
            var color = Open(Find("TextureColor"));
            if (color is null) return null;
            var alpha = Open(Find("TextureTranslucency"));
            if (alpha is not null && alpha.Width == color.Width && alpha.Height == color.Height)
                for (var at = 0; at < color.Width * color.Height; at++) color.Data[at * 4 + 3] = alpha.Data[at * 4];
            return color;
        }
        var single = Path.Combine(folder, stem + ".png");
        if (File.Exists(single)) return Open(single);
        var frames = Directory.GetFiles(folder, stem + "_seq0*.png").Order(StringComparer.Ordinal).ToList();
        var animated = frames.Where(path => Path.GetFileNameWithoutExtension(path).StartsWith(stem + "_seq0_", StringComparison.Ordinal))
            .OrderBy(path => int.TryParse(Path.GetFileNameWithoutExtension(path)[(stem.Length + 6)..], out var number) ? number : 0).ToList();
        var pick = animated.Count > 0 ? animated[animated.Count / 2] : frames.FirstOrDefault(path => Path.GetFileNameWithoutExtension(path) == stem + "_seq0");
        if (pick is null) return null;
        notes.Add($"{Path.GetFileName(resource)} is a sprite sheet; Source 1 draws its frame {Path.GetFileNameWithoutExtension(pick)[stem.Length..].TrimStart('_')} only");
        return Open(pick);
    }

    private static ByteImage? Open(string? path) => path is not null && SourceImage.Open(path) is { } image ? image.ToRgba() : null;

    private static void WriteTexture(ByteImage image, string path, int maxSize)
    {
        static int Pow2(int value, int cap)
        {
            var size = 1;
            while (size < value && size < cap) size <<= 1;
            return Math.Max(4, Math.Min(size, cap));
        }
        var width = Pow2(image.Width, maxSize);
        var height = Pow2(image.Height, maxSize);
        var sized = image.Width == width && image.Height == height ? image : Resampler.Resize(image, width, height, Resampler.Filter.Lanczos);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var format = Textures.CompressedFormat(sized, VtfFormat.DXT5);
        Vtf.Create(sized.Data, width, height, format, format == VtfFormat.DXT5 ? Vtf.FlagEightBitAlpha : 0, true).Save(path);
    }
}
