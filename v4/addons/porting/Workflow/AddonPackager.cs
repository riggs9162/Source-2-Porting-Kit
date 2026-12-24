using System.Text.Json;
using System.Text.Json.Nodes;

namespace PortingKit.Addons.Porting;

/// <summary>Assembles a verified addon, then installs it without touching files the kit does not own.</summary>
public static class AddonPackager
{
    private static string Unique(string parent, string prefix) => Path.Combine(parent, $"{prefix}{DateTime.UtcNow.Ticks}");

    /// <summary>Activates a complete directory, restoring the previous version if the swap fails.</summary>
    private static string? ReplaceDirectory(string staging, string destination, string backupParent)
    {
        string? backup = null;
        if (Directory.Exists(destination))
        {
            backup = Unique(backupParent, Path.GetFileName(destination) + "-previous-");
            Directory.Move(destination, backup);
        }
        try
        {
            Directory.Move(staging, destination);
        }
        catch
        {
            if (backup is not null && Directory.Exists(backup) && !Directory.Exists(destination)) Directory.Move(backup, destination);
            throw;
        }
        return backup;
    }

    /// <summary>Deletes the packages newer ones replaced, which earlier versions kept forever. A package something still
    /// holds open stays, and the next package tries again.</summary>
    private static void DiscardBackups(string project)
    {
        foreach (var backup in Directory.EnumerateDirectories(project, "addon-previous-*"))
        {
            try
            {
                Directory.Delete(backup, true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>Removes only the uniquely named temporary tree this transaction created.</summary>
    private static void DiscardStaging(string path, string parent, string prefix)
    {
        if (!Directory.Exists(path)) return;
        if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFileName(path).StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidDataException($"Refusing to remove unexpected staging directory: {path}");
        Directory.Delete(path, true);
    }

    private static void CopyInto(string source, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target) ?? "");
        File.Copy(source, target, true);
    }

    private static string BuiltKind(WorkflowOptions options, PortAsset asset) =>
        Json.Load(Path.Combine(WorkflowPaths.Sources(options, asset), "build.json")).Get("kind").Str("ragdoll");

    /// <summary>The Lua lines that put one playermodel in Garry's Mod's player list.</summary>
    private static IEnumerable<string> PlayerRegistration(WorkflowOptions options, PortAsset asset)
    {
        var stem = Path.GetFileName(asset.Relative);
        var words = stem.Split('_', StringSplitOptions.RemoveEmptyEntries).Select(word => char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant());
        var display = JsonSerializer.Serialize($"{string.Join(' ', words)} [{options.Namespace}]", Json.Options);
        var model = JsonSerializer.Serialize($"models/{WorkflowPaths.Model(options, asset)}_pm.mdl", Json.Options);
        return [$"player_manager.AddValidModel({display}, {model})", $"list.Set(\"PlayerOptionsModel\", {display}, {model})"];
    }

    /// <summary>Builds the addon completely before replacing the previous package.</summary>
    /// <remarks>Only models whose conversion, materials and compile all succeeded go in, and a static form goes in
    /// only when its own materials and compile succeeded, so a failed static build never costs the regular model. A
    /// skybox form follows the same rule. A model whose regular form was not asked for ships whichever of its other
    /// forms succeeded, and a door or playermodel then brings the regular materials it draws with.
    /// Every file is checked against the hash its stage recorded, so a payload edited after validation cannot ship.</remarks>
    public static IReadOnlyList<string> Package(WorkflowOptions options, IReadOnlyList<PortAsset> assets, WorkflowState state, PortContext context)
    {
        var project = WorkflowPaths.Project(options);
        var addon = Path.Combine(project, "addon");
        bool Done(string kind, PortAsset asset) => state.Tasks.GetValueOrDefault($"{kind}:{asset.Key}")?.Status == "success";
        bool Skipped(string kind, PortAsset asset) => state.Tasks.GetValueOrDefault($"{kind}:{asset.Key}")?.Status == "skipped";
        bool Regular(PortAsset asset) => Done("materials", asset) && Done("compile", asset);
        bool StaticOnly(PortAsset asset) => Skipped("materials", asset) && Skipped("compile", asset) && Static(asset);
        bool Static(PortAsset asset) => Done("static_materials", asset) && Done("static_compile", asset);
        bool Skybox(PortAsset asset) => Done("skybox_materials", asset) && Done("skybox_compile", asset);
        bool Player(PortAsset asset) => Done("materials", asset) && Done("compile_pm", asset);
        bool Door(PortAsset asset) => Done("materials", asset) && Done("door_materials", asset) && Done("door_compile", asset);
        bool Ready(PortAsset asset) => state.FormsOf(asset).Regular ? Regular(asset) || StaticOnly(asset) : Static(asset) || Skybox(asset) || Door(asset) || Player(asset);
        bool Unsuited(PortAsset asset) => Done("native", asset) && !state.FormsOf(asset).Regular && !Ready(asset) &&
            state.Tasks.Where(pair => pair.Key.EndsWith(":" + asset.Key, StringComparison.Ordinal) && pair.Value.Kind is not ("extract" or "native" or "materials")).All(pair => pair.Value.Status == "skipped");
        foreach (var asset in assets.Where(Unsuited))
            context.Warn($"{asset.Relative} built nothing. Static and skybox props need a model with no physics or one rigid body, doors need a two-sided slab with a handle attachment, and playermodels need a humanoid character. Turn on the regular model to port it.");
        var successful = assets.Where(asset => Done("native", asset) && Ready(asset)).ToList();
        if (successful.Count == 0 && assets.All(Unsuited)) throw new InvalidDataException("None of these models can be built as the chosen forms. Turn on the regular model to port them.");
        if (successful.Count == 0) throw new InvalidDataException("No validated model with complete materials is available to package.");
        var staging = Unique(project, "addon-staging-");
        try
        {
            Directory.CreateDirectory(staging);
            var copied = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var written = new List<string>();
            var registrations = new List<string>();
            foreach (var asset in successful)
            {
                context.Check();
                var payload = WorkflowPaths.Payload(options, asset);
                var owned = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var stages = Regular(asset) ? new List<string> { "materials", "compile" } : [];
                if (Static(asset)) stages.AddRange(["static_materials", "static_compile"]);
                if (Skybox(asset)) stages.AddRange(["skybox_materials", "skybox_compile"]);
                if (Door(asset))
                {
                    if (!Regular(asset)) stages.Add("materials");
                    stages.AddRange(["door_materials", "door_compile"]);
                }
                var player = Player(asset);
                if (player)
                {
                    if (!Regular(asset)) stages.Add("materials");
                    stages.Add("compile_pm");
                    registrations.AddRange(PlayerRegistration(options, asset));
                }
                foreach (var kind in stages)
                    foreach (var (name, digest) in state.Tasks[$"{kind}:{asset.Key}"].Outputs)
                    {
                        if (!WorkflowPaths.Within(name, payload)) continue;
                        if (owned.TryGetValue(name, out var existing) && existing != digest) throw new InvalidDataException($"Conflicting validated output hashes: {name}");
                        owned[name] = digest;
                    }
                foreach (var (source, expected) in owned.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    context.Check();
                    var relative = Path.GetRelativePath(payload, source);
                    var digest = Digest.File(source);
                    if (digest != expected) throw new InvalidDataException($"Validated payload changed before packaging: {source}");
                    var name = relative.Replace('\\', '/');
                    if (copied.TryGetValue(name, out var previous))
                    {
                        if (previous != digest) throw new InvalidDataException($"Conflicting addon payload: {relative}");
                        continue;
                    }
                    var target = Path.Combine(staging, relative);
                    SharedFiles.LinkOrCopy(source, target);
                    if (Digest.File(target) != digest) throw new InvalidDataException($"Validated payload changed during packaging: {source}");
                    copied[name] = digest;
                    written.Add(target);
                }
                context.Log($"Packaged {asset.Relative}" + (player ? " and playermodel" : ""));
            }
            if (registrations.Count > 0)
            {
                var identity = Digest.Text(options.Namespace)[..16];
                var script = Path.Combine(staging, "lua", "autorun", $"s2kit_{identity}_playermodels.lua");
                Fmt.WriteText(script, "if ( SERVER ) then\n    AddCSLuaFile()\nend\n\n" + string.Join('\n', registrations) + "\n");
                written.Add(script);
            }
            var kinds = successful.Select(asset => BuiltKind(options, asset)).Distinct().ToList();
            var contents = kinds is ["ragdoll"] ? "ragdolls" : kinds is ["prop"] ? "props" : "models";
            var descriptor = Path.Combine(staging, "addon.json");
            Json.Save(descriptor, new JsonObject
            {
                ["title"] = options.Namespace.Replace('/', ' ') + " " + contents,
                ["type"] = "model",
                ["tags"] = new JsonArray("realism"),
                ["ignore"] = new JsonArray()
            });
            written.Add(descriptor);
            var files = new JsonObject();
            foreach (var path in written) files[Path.GetRelativePath(staging, path).Replace('\\', '/')] = Digest.File(path);
            var manifest = new JsonObject
            {
                ["version"] = 1,
                ["assets"] = new JsonArray(successful.Select(asset => (JsonNode?)new JsonObject
                {
                    ["key"] = asset.Key, ["source"] = asset.Source, ["resource"] = asset.Resource, ["relative"] = asset.Relative, ["material_root"] = asset.MaterialRoot
                }).ToArray()),
                ["files"] = files
            };
            context.Check();
            ReplaceDirectory(staging, addon, project);
            DiscardBackups(project);
            var manifestPath = Path.Combine(project, "addon-manifest.json");
            Json.Save(manifestPath, manifest);
            return [.. written.Select(path => Path.Combine(addon, Path.GetRelativePath(staging, path))), manifestPath];
        }
        finally
        {
            DiscardStaging(staging, project, "addon-staging-");
        }
    }

    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static void CopyTree(string source, string target, PortContext context)
    {
        Directory.CreateDirectory(target);
        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, directory)));
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            context.Check();
            File.Copy(file, Path.Combine(target, Path.GetRelativePath(source, file)), true);
        }
    }

    /// <summary>Installs verified owned files, preserving unrelated files and the previous version.</summary>
    /// <remarks>An existing file is replaced only when it matches the new content or the hash this kit recorded
    /// when it last installed. Anything else is a user's edit or another addon's file, and installation stops.</remarks>
    public static IReadOnlyList<string> Install(WorkflowOptions options, PortContext context)
    {
        if (options.AddonFolder.Length > 0) return InstallInto(options, context);
        var project = WorkflowPaths.Project(options);
        var manifest = Json.Load(Path.Combine(project, "addon-manifest.json"));
        var addons = Path.GetFullPath(options.GmodAddons).TrimEnd(Path.DirectorySeparatorChar);
        var destination = Path.Combine(addons, "s2kit_" + options.Namespace.Replace('/', '_'));
        if (!string.Equals(Path.GetDirectoryName(destination), addons, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Installation addon resolves outside its configured folder: {destination}");
        var ownedPath = Path.Combine(destination, "s2kit-installed.json");
        var previous = File.Exists(ownedPath) ? Json.Load(ownedPath).Get("files").Obj() : [];
        var files = manifest.Get("files").Obj();
        var inputs = new List<(string Relative, string Source, string Digest)>();
        foreach (var (relative, value) in files)
        {
            context.Check();
            var digest = value.Str();
            var path = Resources.Relative(relative);
            var source = Path.Combine(project, "addon", path);
            if (Digest.File(source) != digest) throw new InvalidDataException($"Packaged file changed before installation: {relative}");
            var target = Path.Combine(destination, path);
            if (!WorkflowPaths.Within(target, destination)) throw new InvalidDataException($"Installation target escapes its addon: {target}");
            if (Directory.Exists(target)) throw new InvalidDataException($"Installation would replace an existing directory or linked file: {target}");
            if (File.Exists(target))
            {
                if (IsLink(target)) throw new InvalidDataException($"Installation would replace an existing directory or linked file: {target}");
                var actual = Digest.File(target);
                if (actual != digest && previous.Get(relative).Str() != actual) throw new InvalidDataException($"Installation would overwrite an unowned or modified file: {target}");
            }
            inputs.Add((path, source, digest));
        }
        var parent = Path.GetDirectoryName(addons) ?? addons;
        var staging = Unique(parent, ".s2kit-install-staging-");
        try
        {
            if (Directory.Exists(destination)) CopyTree(destination, staging, context);
            else Directory.CreateDirectory(staging);
            foreach (var (relative, source, digest) in inputs)
            {
                context.Check();
                var target = Path.Combine(staging, relative);
                if (!WorkflowPaths.Within(target, staging)) throw new InvalidDataException($"Installation staging path escapes its addon: {relative}");
                CopyInto(source, target);
                if (Digest.File(target) != digest) throw new InvalidDataException($"Installation verification failed: {target}");
            }
            foreach (var (relative, value) in previous)
            {
                context.Check();
                if (files.ContainsKey(relative)) continue;
                var target = Path.Combine(staging, Resources.Relative(relative));
                if (!WorkflowPaths.Within(target, staging)) throw new InvalidDataException($"Previous installation path escapes its addon: {relative}");
                if (File.Exists(target) && !IsLink(target) && Digest.File(target) == value.Str()) File.Delete(target);
            }
            Json.Save(Path.Combine(staging, "s2kit-installed.json"), new JsonObject { ["version"] = 1, ["files"] = files.DeepClone() });
            context.Check();
            var backup = ReplaceDirectory(staging, destination, parent);
            if (backup is not null) context.Log($"Preserved previous addon under {backup}");
        }
        finally
        {
            DiscardStaging(staging, parent, ".s2kit-install-staging-");
        }
        List<string> written = [.. inputs.Select(input => Path.Combine(destination, input.Relative)), ownedPath];
        context.Log($"Installed and verified {written.Count} files under {destination}", LogLevel.Success);
        return written;
    }

    /// <summary>Removes folders a withdrawn file leaves empty, stopping at the addon folder itself.</summary>
    private static void PruneEmpty(string directory, string root)
    {
        while (WorkflowPaths.Within(directory, root) && !string.Equals(Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar), root, StringComparison.OrdinalIgnoreCase) &&
               Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
        {
            Directory.Delete(directory);
            directory = Path.GetDirectoryName(directory) ?? root;
        }
    }

    /// <summary>Installs the packaged files straight into an existing addon folder, as the folder is laid out.</summary>
    /// <remarks>The folder is never copied or moved aside, so a large addon on a slow or failing drive costs only the
    /// files that changed. Ownership is recorded in the project as <c>addon-install.json</c> rather than in the addon,
    /// which keeps the addon free of kit files. An existing file is replaced only when the last install from this
    /// project wrote exactly that content, or when <see cref="WorkflowOptions.ReplaceExisting"/> allows it; anything
    /// else stops the install before a byte is written. The packaged
    /// <c>addon.json</c> is never installed, so the folder keeps its own. Each file lands through a temporary
    /// sibling and is verified, and files this project installed before but no longer ships are withdrawn.</remarks>
    private static IReadOnlyList<string> InstallInto(WorkflowOptions options, PortContext context)
    {
        var project = WorkflowPaths.Project(options);
        var manifest = Json.Load(Path.Combine(project, "addon-manifest.json"));
        var destination = Path.GetFullPath(options.AddonFolder).TrimEnd(Path.DirectorySeparatorChar);
        if (!Directory.Exists(destination)) throw new InvalidDataException($"The addon folder does not exist: {destination}");
        var recordPath = Path.Combine(project, "addon-install.json");
        var record = File.Exists(recordPath) ? Json.Load(recordPath) : new JsonObject();
        var previous = string.Equals(record.Get("destination").Str(), destination, StringComparison.OrdinalIgnoreCase) ? record.Get("files").Obj() : [];
        var files = new JsonObject();
        var inputs = new List<(string Relative, string Source, string Target, string Digest, bool Current)>();
        foreach (var (relative, value) in manifest.Get("files").Obj())
        {
            context.Check();
            if (relative.Equals("addon.json", StringComparison.OrdinalIgnoreCase)) continue;
            var digest = value.Str();
            var path = Resources.Relative(relative);
            var source = Path.Combine(project, "addon", path);
            if (Digest.File(source) != digest) throw new InvalidDataException($"Packaged file changed before installation: {relative}");
            var target = Path.Combine(destination, path);
            if (!WorkflowPaths.Within(target, destination)) throw new InvalidDataException($"Installation target escapes its addon: {target}");
            if (Directory.Exists(target)) throw new InvalidDataException($"Installation would replace an existing directory or linked file: {target}");
            var current = false;
            if (File.Exists(target))
            {
                if (IsLink(target)) throw new InvalidDataException($"Installation would replace an existing directory or linked file: {target}");
                var actual = Digest.File(target);
                current = actual == digest;
                if (!current && previous.Get(relative).Str() != actual)
                {
                    if (!options.ReplaceExisting) throw new InvalidDataException($"Installation would overwrite a file this project did not install, or one edited since: {target}. Turn on replacing existing files to take it over.");
                    context.Warn($"Replacing a file this project did not install: {target}");
                }
            }
            inputs.Add((relative, source, target, digest, current));
            files[relative] = digest;
        }
        var changed = 0;
        foreach (var (_, source, target, digest, current) in inputs.Where(input => !input.Current))
        {
            context.Check();
            Directory.CreateDirectory(Path.GetDirectoryName(target) ?? destination);
            var temporary = target + ".s2kit-partial";
            File.Copy(source, temporary, true);
            if (Digest.File(temporary) != digest)
            {
                File.Delete(temporary);
                throw new InvalidDataException($"Installation verification failed: {target}");
            }
            File.Move(temporary, target, true);
            changed++;
        }
        var withdrawn = 0;
        foreach (var (relative, value) in previous)
        {
            context.Check();
            if (files.ContainsKey(relative)) continue;
            var target = Path.Combine(destination, Resources.Relative(relative));
            if (!WorkflowPaths.Within(target, destination)) throw new InvalidDataException($"Previous installation path escapes its addon: {relative}");
            if (!File.Exists(target) || IsLink(target) || Digest.File(target) != value.Str()) continue;
            File.Delete(target);
            PruneEmpty(Path.GetDirectoryName(target) ?? destination, destination);
            withdrawn++;
        }
        Json.Save(recordPath, new JsonObject { ["version"] = 1, ["destination"] = destination, ["files"] = files });
        context.Log($"Installed into {destination}: {changed} written, {inputs.Count - changed} already current, {withdrawn} withdrawn", LogLevel.Success);
        return [.. inputs.Select(input => input.Target), recordPath];
    }
}
