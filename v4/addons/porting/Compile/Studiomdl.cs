using System.Buffers.Binary;
using System.Text.RegularExpressions;

namespace PortingKit.Addons.Porting;

/// <summary>The files a compiled model is made of, and whether they agree.</summary>
/// <remarks>
/// The engine refuses a model whose .vvd or .vtx checksum differs from the .mdl's, reporting
/// "Error Vertex File ... checksum X should be Y" and then "Bad geometry". That happens when a file does not
/// get rewritten, usually because the game had the model loaded. A stale .phy is quieter and worse: the engine
/// loads it whenever it is there, so a recompile without collision keeps the collision from an earlier compile.
/// </remarks>
public sealed class CompiledModel(string path)
{
    public string Path { get; } = path;
    public int? Checksum { get; init; }
    public Dictionary<string, int?> Siblings { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Missing { get; } = [];
    public IEnumerable<string> Stale => Siblings.Where(pair => pair.Value != Checksum).Select(pair => pair.Key);
    public bool Ok => Checksum is not null && Missing.Count == 0 && !Stale.Any();

    /// <summary>One line per defect, in the words the engine would use.</summary>
    public List<string> Problems()
    {
        if (Checksum is null) return [$"{System.IO.Path.GetFileName(Path)} is not a readable .mdl"];
        var stem = System.IO.Path.GetFileNameWithoutExtension(Path);
        var lines = Missing.ConvertAll(suffix => $"{stem}{suffix} is missing");
        foreach (var path in Stale)
        {
            var found = Siblings[path]?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unreadable";
            var name = System.IO.Path.GetFileName(path);
            lines.Add(path.EndsWith(".phy", StringComparison.OrdinalIgnoreCase)
                ? $"{name} checksum {found} should be {Checksum} - it is left over from an earlier compile, and the engine loads it anyway, so the model still has that compile's collision"
                : $"{name} checksum {found} should be {Checksum} - it is left over from an earlier compile");
        }
        return lines;
    }
}

/// <summary>Runs studiomdl and verifies what it left behind.</summary>
/// <remarks>The game argument must be the folder containing gameinfo.txt. For StudioMDL CE that is
/// <c>install/csgo</c>; passing the install root crashes the compiler instead of printing an error.</remarks>
public static partial class Studiomdl
{
    /// <summary>The VTX flavours studiomdl writes. Garry's Mod loads dx90; the others are checked when present.</summary>
    public static readonly string[] VtxSuffixes = [".dx90.vtx", ".dx80.vtx", ".sw.vtx"];

    /// <summary>The compiled files worth shipping beside a model.</summary>
    /// <remarks>Garry's Mod loads only the dx90 mesh strips, so the dx80 and software flavours are dead weight in an addon.
    /// They are kept when no dx90 file was written, so a model never ships without strips.</remarks>
    public static IEnumerable<string> Shipped(IEnumerable<string> siblings)
    {
        var files = siblings.ToList();
        if (!files.Any(file => file.EndsWith(VtxSuffixes[0], StringComparison.OrdinalIgnoreCase))) return files;
        return files.Where(file => !VtxSuffixes.Skip(1).Any(suffix => file.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)));
    }

    private static readonly string[] SdkVariables = ["VPROJECT", "SteamAppId", "SteamGameId"];

    /// <summary>The longest path studiomdl can write. It uses fixed 260-character buffers, terminator included, and
    /// crashes with an access violation after "Error writing" when an output path does not fit.</summary>
    public const int MaxOutputPath = 259;

    [GeneratedRegex(@"^\s*\$(?:body|bodygroup|model)\b", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex GeometryCommand();

    /// <summary>Whether a QC declares any render geometry.</summary>
    public static bool HasGeometry(string qcPath) => GeometryCommand().IsMatch(File.ReadAllText(qcPath));

    private static int? ChecksumOf(string path, int offset)
    {
        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> bytes = stackalloc byte[4];
            stream.Position = offset;
            return stream.ReadAtLeast(bytes, 4, false) == 4 ? BinaryPrimitives.ReadInt32LittleEndian(bytes) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>Reads the checksum out of a model's .mdl, .vvd, .vtx and .phy.</summary>
    /// <remarks>An unwritten .vtx flavour is not reported, and neither is an absent .phy, since collision is
    /// optional. A missing .vvd is, and so is any present file carrying a different compile's checksum.</remarks>
    public static CompiledModel CheckCompiledModel(string mdlPath, bool requireGeometry = true)
    {
        var model = new CompiledModel(mdlPath) { Checksum = ChecksumOf(mdlPath, 8) };
        if (model.Checksum is null) return model;
        var vvd = Path.ChangeExtension(mdlPath, ".vvd");
        if (File.Exists(vvd)) model.Siblings[vvd] = ChecksumOf(vvd, 8);
        else if (requireGeometry) model.Missing.Add(".vvd");
        var phy = Path.ChangeExtension(mdlPath, ".phy");
        if (File.Exists(phy)) model.Siblings[phy] = ChecksumOf(phy, 12);
        var foundVtx = false;
        foreach (var suffix in VtxSuffixes)
        {
            var vtx = Path.ChangeExtension(mdlPath, null) + suffix;
            if (!File.Exists(vtx)) continue;
            foundVtx = true;
            model.Siblings[vtx] = ChecksumOf(vtx, 16);
        }
        if (!foundVtx && requireGeometry) model.Missing.Add(".dx90.vtx");
        return model;
    }

    /// <summary>The longest file name studiomdl writes for a compiled model, its .dx90.vtx.</summary>
    public static string LongestOutput(string mdlPath) => Path.ChangeExtension(Path.GetFullPath(mdlPath), null) + VtxSuffixes[0];

    /// <summary>Where the QC's $modelname lands beneath the game's models folder.</summary>
    public static string? ModelPathFor(string qcPath, string game)
    {
        if (!File.Exists(qcPath)) return null;
        foreach (var line in File.ReadLines(qcPath))
        {
            var text = line.Trim();
            if (!text.StartsWith("$modelname", StringComparison.OrdinalIgnoreCase)) continue;
            var name = text["$modelname".Length..].Trim().Trim('"').Trim();
            if (name.Length == 0) return null;
            var target = Path.Combine(game, "models", name);
            return Path.HasExtension(target) ? target : target + ".mdl";
        }
        return null;
    }

    /// <summary>Finds the folder with gameinfo.txt, accepting a StudioMDL CE install root.</summary>
    public static string? ResolveGameDirectory(string game)
    {
        if (File.Exists(Path.Combine(game, "gameinfo.txt"))) return game;
        var nested = Path.Combine(game, "csgo");
        return File.Exists(Path.Combine(nested, "gameinfo.txt")) ? nested : null;
    }

    /// <summary>Resolves a setting that may name gameinfo.txt itself or a folder.</summary>
    public static string? ResolveGameArgument(string? value)
    {
        var text = value?.Trim() ?? "";
        if (text.Length == 0) return null;
        if (File.Exists(text)) return Path.GetFileName(text).Equals("gameinfo.txt", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(text) : null;
        return Directory.Exists(text) ? ResolveGameDirectory(text) : null;
    }

    /// <summary>How long a compile may run before it counts as hung.</summary>
    /// <remarks>studiomdl can loop forever inside its convex hull builder, and one hung compile holds a slot of the port until
    /// someone ends it. Time grows with the meshes: the slowest real compile measured took 205 seconds for about 30 MB of SMD, so
    /// the limit is one minute plus half a minute for each megabyte of sources beside the QC.</remarks>
    internal static TimeSpan TimeLimit(string qcPath)
    {
        var bytes = Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(qcPath))!)
            .Where(path => Path.GetExtension(path).ToLowerInvariant() is ".smd" or ".dmx" or ".vta").Sum(path => new FileInfo(path).Length);
        return TimeSpan.FromSeconds(60 + 30.0 * bytes / (1 << 20));
    }

    /// <summary>Compiles a QC, true only when studiomdl reports completion and every file agrees.</summary>
    /// <remarks>Exit code 0 is not enough: studiomdl returns it on several failures, so "Completed" must appear
    /// too. Even then a file it could not open keeps its old contents, so checksums are verified afterwards. The
    /// model it last wrote there is deleted first: given one with more sequences, studiomdl stops to ask whether to
    /// delete them and waits on its input forever.</remarks>
    public static async Task<bool> CompileQcAsync(string qcPath, string studiomdl, string game, PortContext context)
    {
        var resolved = ResolveGameArgument(game) ?? ResolveGameDirectory(game);
        if (resolved is null)
        {
            context.Log($"-game is invalid: {game} has no gameinfo.txt (and no csgo subfolder with one) - studiomdl would crash", LogLevel.Error);
            return false;
        }
        using var alias = ShortRoot.Create(CommonRoot(Path.GetDirectoryName(Path.GetFullPath(qcPath))!, Path.GetFullPath(resolved)), context);
        var runQc = alias?.Map(qcPath) ?? qcPath;
        var runGame = alias?.Map(resolved) ?? resolved;
        if (ModelPathFor(runQc, runGame) is { } planned && LongestOutput(planned) is { Length: > MaxOutputPath } longest)
        {
            context.Log($"studiomdl cannot write {longest}: the path is {longest.Length} characters and the compiler stops at {MaxOutputPath}. Use a shorter namespace or model name.", LogLevel.Error);
            return false;
        }
        if (ModelPathFor(qcPath, resolved) is { } previous && File.Exists(previous))
            File.Delete(previous);
        var output = new List<string>();
        void Collect(ProcessLine line)
        {
            var text = alias?.Unmap(line.Text) ?? line.Text;
            output.Add(text);
            var lowered = text.ToLowerInvariant();
            if (lowered.Contains("error", StringComparison.Ordinal)) context.Log(text, LogLevel.Error);
            else if (lowered.Contains("warning", StringComparison.Ordinal)) context.Log(text, LogLevel.Warning);
        }
        context.Log($"compiling: {studiomdl} -game {runGame} -nop4 {runQc}");
        var limit = TimeLimit(qcPath);
        ProcessResult result;
        try
        {
            result = await context.Processes.RunAsync(new(studiomdl, ["-game", runGame, "-nop4", runQc], Path.GetDirectoryName(runQc), limit, SdkVariables), Collect, context.Token);
        }
        catch (TimeoutException)
        {
            context.Log($"studiomdl was still running after {Fmt.Fixed(limit.TotalMinutes, 1)} minutes, so it was stopped as hung", LogLevel.Error);
            return false;
        }
        catch (Exception exception) when (exception is IOException or System.ComponentModel.Win32Exception)
        {
            context.Log($"studiomdl could not be run: {exception.Message}", LogLevel.Error);
            return false;
        }
        foreach (var line in output.TakeLast(3)) context.Log(line);
        var compiled = result.ExitCode == 0 && output.Any(line => line.Contains("Completed", StringComparison.Ordinal));
        if (compiled && ModelPathFor(qcPath, resolved) is { } target && File.Exists(target))
        {
            var model = CheckCompiledModel(target, HasGeometry(qcPath));
            foreach (var problem in model.Problems()) context.Log(problem, LogLevel.Error);
            if (!model.Ok)
            {
                context.Log("studiomdl reported success but left a file from an earlier compile - the engine will refuse this model. Close whatever has it open and compile again.", LogLevel.Error);
                compiled = false;
            }
        }
        context.Log("compile " + (compiled ? "succeeded" : "FAILED"), compiled ? LogLevel.Success : LogLevel.Error);
        return compiled;
    }

    /// <summary>The deepest folder holding both paths, or an empty string when they share none.</summary>
    private static string CommonRoot(string first, string second)
    {
        var a = first.TrimEnd(Path.DirectorySeparatorChar).Split(Path.DirectorySeparatorChar);
        var b = second.TrimEnd(Path.DirectorySeparatorChar).Split(Path.DirectorySeparatorChar);
        var shared = 0;
        while (shared < a.Length && shared < b.Length && a[shared].Equals(b[shared], StringComparison.OrdinalIgnoreCase)) shared++;
        return shared == 0 ? "" : string.Join(Path.DirectorySeparatorChar, a[..shared]) + (shared == 1 ? Path.DirectorySeparatorChar : "");
    }

    /// <summary>A short directory junction standing in for a long folder while studiomdl runs.</summary>
    /// <remarks>studiomdl reads and writes through fixed 260-character buffers, so a deep project folder plus a long model
    /// name can put the QC's own SMDs, the compiled .vtx or the ported .vmt files out of its reach. The compile instead
    /// runs through a junction in the temporary folder, which shortens every path beneath the folder without moving a
    /// file. Each compile makes its own junction and removes it afterwards; removing a junction never touches its target.
    /// Junctions older than a day are left over from a crash and are removed the same way.</remarks>
    private sealed class ShortRoot : IDisposable
    {
        private static readonly string Parent = Path.Combine(Path.GetTempPath(), "s2k");
        private readonly string root;
        private readonly string alias;
        private readonly Regex mention;

        private ShortRoot(string root, string alias)
        {
            this.root = root;
            this.alias = alias;
            mention = new Regex(Regex.Escape(alias), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        public static ShortRoot? Create(string root, PortContext context)
        {
            if (root.Length == 0 || !Directory.Exists(root)) return null;
            Directory.CreateDirectory(Parent);
            RemoveStale();
            var alias = Path.Combine(Parent, Guid.NewGuid().ToString("N")[..8]);
            if (alias.Length >= root.Length) return null;
            try
            {
                var start = new System.Diagnostics.ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var argument in new[] { "/c", "mklink", "/J", alias, root }) start.ArgumentList.Add(argument);
                using var process = System.Diagnostics.Process.Start(start)!;
                process.StandardOutput.ReadToEnd();
                var error = process.StandardError.ReadToEnd();
                process.WaitForExit();
                if (process.ExitCode == 0 && Directory.Exists(alias)) return new ShortRoot(root, alias);
                context.Warn($"could not shorten {root} for studiomdl: {error.Trim()}");
            }
            catch (Exception exception) when (exception is IOException or System.ComponentModel.Win32Exception)
            {
                context.Warn($"could not shorten {root} for studiomdl: {exception.Message}");
            }
            return null;
        }

        private static void RemoveStale()
        {
            foreach (var folder in Directory.EnumerateDirectories(Parent))
            {
                try
                {
                    var info = new DirectoryInfo(folder);
                    if (info.LinkTarget is not null && info.CreationTimeUtc < DateTime.UtcNow.AddDays(-1)) info.Delete();
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }

        /// <summary>The same path seen through the junction.</summary>
        public string Map(string path)
        {
            var full = Path.GetFullPath(path);
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? alias + full[root.Length..] : full;
        }

        /// <summary>Puts the real folder back into a line studiomdl printed.</summary>
        public string Unmap(string text) => mention.Replace(text, root.Replace("$", "$$"));

        public void Dispose()
        {
            try
            {
                new DirectoryInfo(alias).Delete();
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static readonly object GameInfoWrites = new();

    /// <summary>Writes a project-local game so a compile lands in the workflow, not the configured game folder.</summary>
    /// <param name="project">The workflow project folder.</param>
    /// <param name="game">The configured compiler game, mounted read-only for shared resources.</param>
    /// <param name="materialPayload">An addon payload to mount, so the compiler sees the ported materials. Each payload
    /// gets a game of its own, so models compiling side by side never rewrite each other's search paths.</param>
    /// <remarks>Payload games sit in a short <c>cg/&lt;hash&gt;</c> folder, because every compiled file lands at the game
    /// path plus the full model name and studiomdl cannot write past <see cref="MaxOutputPath"/> characters. A payload on
    /// the same drive is mounted relative to the game, so a compile run through a short junction reads its materials
    /// through the junction too.</remarks>
    public static string CompilerGame(string project, string game, string? materialPayload = null)
    {
        var original = ResolveGameArgument(game) ?? throw new InvalidDataException("Set the compiler game folder containing gameinfo.txt.");
        var target = materialPayload is null
            ? Path.Combine(Path.GetFullPath(project), "compiler-game")
            : Path.Combine(Path.GetFullPath(project), "cg", Digest.Text(Path.GetFullPath(materialPayload).ToLowerInvariant())[..12]);
        Directory.CreateDirectory(target);
        var mount = original.Replace('\\', '/');
        var payloadMount = materialPayload is null ? "" : Path.GetFullPath(materialPayload);
        if (payloadMount.Length > 0 && Path.GetPathRoot(payloadMount)!.Equals(Path.GetPathRoot(target), StringComparison.OrdinalIgnoreCase))
            payloadMount = "|gameinfo_path|" + Path.GetRelativePath(target, payloadMount);
        var materials = materialPayload is null ? "" : $"            Game \"{payloadMount.Replace('\\', '/')}\"\n";
        var text = "\"GameInfo\"\n{\n    game \"Source 2 Porting Kit\"\n    FileSystem\n    {\n        SteamAppId 730\n        ToolsAppId 211\n        SearchPaths\n        {\n            Game \"|gameinfo_path|.\"\n" +
            $"{materials}            Game \"{mount}\"\n        }}\n    }}\n}}\n";
        var path = Path.Combine(target, "gameinfo.txt");
        lock (GameInfoWrites)
            if (!File.Exists(path) || File.ReadAllText(path) != text) Fmt.WriteText(path, text);
        return target;
    }
}
