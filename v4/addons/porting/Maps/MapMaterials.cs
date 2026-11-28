namespace PortingKit.Addons.Porting;

/// <summary>Gathers every material a map's models draw with into one material source folder for the Model port.</summary>
/// <remarks>A map's baked world meshes live in the map's own pack, but their materials live in the game's shared pack,
/// so the Model port's per-model export cannot find them. This exports each referenced VMAT and its textures from
/// whichever pack holds them, then lays them out the way the Model port's <c>material_source</c> reads them: the
/// contents of <c>materials/</c> at the root, and materials stored under <c>models/</c> kept in a <c>models</c> folder.
/// The list of exported materials is kept beside the folder, so a rerun that needs the same materials reads no pack.</remarks>
public static class MapMaterials
{
    private static readonly string[] ToolPrefixes = ["materials/tools/"];

    public static async Task<string> ExportAsync(string vrf, IReadOnlyList<string> packs, IReadOnlyCollection<string> materials, string work, PortContext context)
    {
        var wanted = materials.Where(path => !ToolPrefixes.Any(prefix => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            .Select(path => path + "_c").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var staging = Path.Combine(work, "material-export");
        var root = Path.Combine(work, "materialsrc");
        var manifest = Path.Combine(work, "materialsrc.txt");
        var exported = string.Join(Environment.NewLine, wanted.Order(StringComparer.OrdinalIgnoreCase));
        if (Directory.Exists(root) && File.Exists(manifest) && File.ReadAllText(manifest) == exported)
        {
            context.Log($"Reusing the {wanted.Count} material(s) already exported to {root}");
            return root;
        }
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        if (Directory.Exists(root)) Directory.Delete(root, true);
        Directory.CreateDirectory(root);
        var remaining = new HashSet<string>(wanted, StringComparer.OrdinalIgnoreCase);
        foreach (var pack in packs.Where(File.Exists))
        {
            context.Check();
            var listing = new HashSet<string>(VpkListing.Files(pack), StringComparer.OrdinalIgnoreCase);
            var here = remaining.Where(listing.Contains).ToList();
            if (here.Count == 0) continue;
            var textures = await PackReads.RunAsync(() => VrfExporter.DumpRerlAsync(vrf, pack, string.Join(',', here), "vmat_c", context), context.Token);
            var files = here.Concat(textures.Where(path => path.EndsWith(".vtex", StringComparison.OrdinalIgnoreCase)).Select(path => path + "_c").Where(listing.Contains))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var chunk in files.Chunk(150))
            {
                var result = await PackReads.RunAsync(() => context.Processes.RunAsync(
                    new ProcessRequest(vrf, ["-i", pack, "-f", string.Join(',', chunk), "-d", "-o", staging]), line => { }, context.Token), context.Token);
                if (result.ExitCode != 0) throw new InvalidDataException($"Source 2 Viewer could not export materials from {pack} (exit {result.ExitCode})");
            }
            remaining.ExceptWith(here);
            context.Log($"Exported {here.Count} material(s) and their textures from {Path.GetFileName(pack)}");
        }
        foreach (var missing in remaining) context.Warn($"Material {missing} is in none of the map's packs");
        Merge(Path.Combine(staging, "materials"), root);
        Merge(Path.Combine(staging, "models"), Path.Combine(root, "models"));
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        Fmt.WriteText(manifest, exported);
        return root;
    }

    private static void Merge(string from, string to)
    {
        if (!Directory.Exists(from)) return;
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (!File.Exists(target)) File.Move(file, target);
        }
    }
}
