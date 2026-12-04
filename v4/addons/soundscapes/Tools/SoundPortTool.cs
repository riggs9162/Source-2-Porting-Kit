using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PortingKit.Addons.Soundscapes;

/// <summary>Ports sounds on their own into a Garry's Mod addon: loops as WAV files with loop points, everything else as
/// Ogg Vorbis.</summary>
/// <remarks>
/// <para>Source 1 loops a sound only when it is a WAV file with a cue point, so a looping sound has to stay PCM. A
/// sound that plays once loses nothing audible as Ogg Vorbis and takes a tenth of the space.</para>
/// <para>A sound loops when its source says so: the loop points in a compiled sound's header, or the cue point and
/// sampler chunk of a WAV file. A loose MP3 or OGG carries no loop, so a name pattern such as <c>*_lp*</c> marks it,
/// and it then loops over the whole file. That loop is reported as approximated.</para>
/// <para>The source may also be an addon's own sound folder, to optimise it where it is. Files that share a path but
/// not an extension are duplicates; the lossless one is ported and the rest are left, or moved out with the
/// originals. Sounds are read one at a time, because packs and addon folders often sit on slow drives.</para>
/// </remarks>
public sealed class SoundPortTool : ITool
{
    private const int LoggedWarnings = 60;
    private static readonly Regex SoundPath = new(@"[A-Za-z0-9_./\\-]+\.(?:wav|mp3|ogg)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public ToolDefinition Definition { get; } = new("Sound port", "Sounds",
        "Ports sounds into a Garry's Mod addon folder: looping sounds as WAV files with their loop points, which Source 1 needs to loop them, and the rest as small Ogg Vorbis files. Also optimises an addon's own sound folder in place.",
        [
            new("source", "Source", ParameterKind.Text, Required: true, Description: "vpk:<pack>_dir.vpk:sounds/ or one sound in it, a pack's _dir.vpk, or a folder of .vsnd_c, .wav, .mp3, .ogg or .flac files, such as an addon's sound folder."),
            new("sounds", "Sounds", ParameterKind.Lines, Description: "Optional. Paths without the extension, one per line, relative to the sounds folder. * matches any run of characters, so ambient/* takes a folder. Empty takes everything."),
            new("output", "Output folder", ParameterKind.Directory, Required: true, Description: "The addon folder. Sounds are written under its sound folder."),
            new("sound_prefix", "Sound folder", ParameterKind.Text, "ports", Description: "Folder inside sound that every sound goes under, for example my_name/hlvr. Leave empty to keep the source's own paths, which is what optimising an addon in place needs."),
            new("format", "Format", ParameterKind.Choice, "auto", Description: "Auto writes looping sounds as WAV with loop points and the rest as Ogg Vorbis. WAV writes everything as WAV. OGG writes everything as Ogg Vorbis, and loops are lost.", Choices: ["auto", "wav", "ogg"]),
            new("loop_names", "Loop names", ParameterKind.Lines, "*_lp*", Description: "File names that loop when their source carries no loop points, one pattern per line. They loop over the whole file. Empty loops only sounds whose source says so."),
            new("ogg_quality", "Ogg Vorbis quality", ParameterKind.Integer, "3", Description: "0 to 10. 3 is about 112 kbit/s for stereo and transparent for game sounds; each step down saves only a few percent.", Minimum: 0, Maximum: 10),
            new("trim_silence", "Trim silent endings", ParameterKind.Boolean, "true", Description: "Cuts the silence a sound ends on, when it is quieter than -55 dB and longer than 50 ms. Looping sounds are never cut, since their length is the loop, and a sound that is already Ogg Vorbis is left alone rather than encoded twice."),
            new("references", "Scripts to update", ParameterKind.Lines, Description: "Optional. Soundscape scripts, sound scripts or Lua files, one path per line. Every path in them to a sound this port wrote is pointed at the file's new extension. A copy of each file as it was goes to the job folder."),
            new("move_originals", "Move replaced originals to the job folder", ParameterKind.Boolean, "false", Description: "For a folder source. Moves each source file that a new file replaces, and each duplicate, into the job's originals folder, so the addon keeps one file per sound."),
            new("ffmpeg", "ffmpeg", ParameterKind.File, Description: "Leave empty to use the tools.ffmpeg setting, then PATH. Decodes and encodes the sounds."),
            new("vrf", "Source2Viewer-CLI", ParameterKind.File, Description: "Leave empty to use the tools.vrf setting, then PATH. Only needed for compiled sounds this add-on does not read itself.")
        ]);

    private sealed record Ported(string Relative, string Extension);

    public async Task<ToolResult> RunAsync(ToolContext context, ToolArguments arguments, CancellationToken cancellationToken)
    {
        var prefix = arguments.Text("sound_prefix").Replace('\\', '/').Trim('/');
        if (prefix.Length > 0) SoundscapePortTool.RequireRelative(prefix, "The sound folder");
        var output = Path.GetFullPath(arguments.Text("output"));
        var format = arguments.Text("format") is { Length: > 0 } chosen ? chosen.ToLowerInvariant() : "auto";
        if (format is not ("auto" or "wav" or "ogg")) throw new InvalidDataException("The format must be auto, wav or ogg.");
        var quality = arguments.Text("ogg_quality").Length > 0 ? arguments.Integer("ogg_quality") : 3;
        if (quality is < 0 or > 10) throw new InvalidDataException("The Ogg Vorbis quality must be from 0 to 10.");
        var loopNames = SoundscapePortTool.Lines(arguments.Text("loop_names"))
            .Select(pattern => new Regex("^" + Regex.Escape(pattern).Replace("\\*", ".*") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)).ToList();
        var references = SoundscapePortTool.Lines(arguments.Text("references")).Select(path => Path.GetFullPath(path.Trim('"'))).ToList();
        foreach (var reference in references.Where(path => !File.Exists(path))) throw new FileNotFoundException($"The script to update does not exist: {reference}");
        var moveOriginals = arguments.Boolean("move_originals");
        var trimSilence = arguments.Text("trim_silence").Length == 0 || arguments.Boolean("trim_silence");
        var settings = context.Host.Settings;
        string Ffmpeg() => ExternalTools.Locate(arguments.Text("ffmpeg"), settings, "tools.ffmpeg", "ffmpeg.exe", "decode and encode sounds");
        string Vrf() => ExternalTools.Locate(arguments.Text("vrf"), settings, "tools.vrf", "Source2Viewer-CLI.exe", "decode compiled sounds");

        context.Report(0, "Listing sounds");
        var source = SoundSource.Open(arguments.Text("source"));
        var files = source.List();
        var unknown = new List<string>();
        var filters = SoundscapePortTool.Lines(arguments.Text("sounds")).ToList();
        var stems = files.Select(file => file.Relative).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var picked = new HashSet<string>(filters.Count == 0 ? stems : Wildcards.Match(stems, filters, unknown), StringComparer.OrdinalIgnoreCase);
        if (unknown.Count > 0) throw new InvalidDataException($"No sound matches: {string.Join(", ", unknown)}");
        var groups = files.Where(file => picked.Contains(file.Relative)).GroupBy(file => file.Relative, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderBy(file => Array.IndexOf(SoundSource.Extensions, file.Extension)).ToList()).ToList();
        if (groups.Count == 0) throw new InvalidDataException($"{source.Display} holds no sounds to port.");
        context.Log($"{groups.Count} sounds to port, {files.Count} files read");

        var scratch = Path.Combine(context.OutputDirectory, "scratch");
        var decoder = new SoundDecoder(context.Host.Processes, Ffmpeg, Vrf, scratch);
        var encoder = new SoundEncoder(context.Host.Processes, Ffmpeg, scratch);
        var originals = Path.Combine(context.OutputDirectory, "originals");
        var soundRoot = Path.Combine(output, "sound");
        var warnings = new List<string>();
        var report = new List<object>();
        var ported = new Dictionary<string, Ported>(StringComparer.OrdinalIgnoreCase);
        int waves = 0, oggs = 0, looped = 0, approximated = 0, unchanged = 0, duplicates = 0, moved = 0, failed = 0, trimmed = 0;
        long before = 0, after = 0;

        for (var index = 0; index < groups.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var group = groups[index];
            var file = group[0];
            var relative = prefix.Length > 0 ? $"{prefix}/{file.Relative}" : file.Relative;
            context.Report(0.02 + 0.93 * index / groups.Count, $"Porting sound {index + 1} of {groups.Count}");
            try
            {
                var bytes = source.Read(file);
                var sound = await decoder.DecodeAsync(bytes, file.Extension, cancellationToken);
                if (sound is null) throw new InvalidDataException("the sound could not be decoded");
                var origin = sound.Loops ? (sound.FromHeader ? "header" : "file") : "none";
                if (!sound.Loops && loopNames.Any(pattern => pattern.IsMatch(file.Name)))
                {
                    sound = sound with { LoopStart = 0, LoopEnd = 0 };
                    origin = "name";
                }
                var wave = format == "wav" || (format == "auto" && sound.Loops);
                if (format == "ogg" && sound.Loops) warnings.Add($"{relative}: loops, and Source 1 cannot loop an Ogg Vorbis file, so it plays once");
                var extension = wave ? ".wav" : ".ogg";
                var destination = Path.Combine(soundRoot, (relative + extension).Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                var same = file.Loose && SamePath(file.Key, destination);
                var keep = file.Extension == extension && SoundEncoder.Playable(sound.Audio) && (wave
                    ? (WaveFile.ReadLoop(bytes) is not null) == sound.Loops && origin != "name" && IsPlainPcm(bytes)
                    : true);
                var cut = 0.0;
                if (trimSilence && !sound.Loops && !(keep && !wave) && SilenceTrim.Tail(sound.Audio) is var shorter && shorter.Frames < sound.Audio.Frames)
                {
                    cut = (double)(sound.Audio.Frames - shorter.Frames) / sound.Audio.SampleRate;
                    sound = sound with { Audio = shorter };
                    keep = false;
                    trimmed++;
                }
                if (keep)
                {
                    if (!same) await File.WriteAllBytesAsync(destination, bytes, cancellationToken);
                    unchanged++;
                }
                else
                {
                    var fitted = await encoder.FitAsync(sound, cancellationToken) ?? throw new InvalidDataException("the sound could not be resampled");
                    if (!ReferenceEquals(fitted, sound))
                        warnings.Add($"{relative}: {sound.Audio.SampleRate} Hz, {sound.Audio.Channels} channels became {fitted.Audio.SampleRate} Hz, {fitted.Audio.Channels} channels, which Source 1 plays");
                    if (wave) SoundEncoder.WriteWave(destination, fitted, true);
                    else if (await encoder.WriteOggAsync(destination, fitted.Audio, quality, cancellationToken) is { } problem) throw new InvalidDataException($"ffmpeg could not encode it: {problem}");
                    sound = fitted;
                }
                if (wave) waves++;
                else oggs++;
                var loops = wave && sound.Loops;
                if (loops) looped++;
                if (loops && origin == "name") approximated++;
                before += group.Sum(member => member.Loose ? new FileInfo(member.Key).Length : 0);
                after += new FileInfo(destination).Length;
                ported[relative] = new(relative, extension);
                duplicates += group.Count - 1;
                var replaced = new List<string>();
                if (moveOriginals)
                {
                    foreach (var member in group.Where(member => member.Loose && !SamePath(member.Key, destination)))
                    {
                        var target = Path.Combine(originals, (member.Relative + member.Extension).Replace('/', Path.DirectorySeparatorChar));
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        File.Move(member.Key, target, true);
                        replaced.Add(member.Key);
                        moved++;
                    }
                }
                report.Add(new
                {
                    sound = relative, source = file.Key, output = destination, format = extension[1..], looped = loops, loop = loops ? origin : "none",
                    approximated = loops && origin == "name", unchanged = keep, trimmed_seconds = Math.Round(cut, 3), rate = sound.Audio.SampleRate, channels = sound.Audio.Channels,
                    duplicates = group.Skip(1).Select(member => member.Key), moved = replaced
                });
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                failed++;
                warnings.Add($"{relative}: {exception.Message}");
                report.Add(new { sound = relative, source = file.Key, problem = exception.Message });
            }
        }
        if (Directory.Exists(scratch)) Directory.Delete(scratch, true);

        context.Report(0.96, "Updating scripts");
        var updated = new List<object>();
        var artifacts = new List<Artifact>();
        for (var index = 0; index < references.Count; index++)
        {
            var path = references[index];
            var backup = Path.Combine(context.OutputDirectory, "scripts-before", $"{index + 1}_{Path.GetFileName(path)}");
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            File.Copy(path, backup, true);
            var (changes, kept) = Retarget(path, ported);
            updated.Add(new { file = path, changed = changes, before = backup, unmatched = kept });
            context.Log($"{Path.GetFileName(path)}: {changes} paths updated");
            if (changes > 0) artifacts.Add(new(path, "Updated script"));
        }

        foreach (var warning in warnings.Take(LoggedWarnings)) context.Log(warning, LogLevel.Warning);
        if (warnings.Count > LoggedWarnings) context.Log($"{warnings.Count - LoggedWarnings} more notes are in the report.", LogLevel.Warning);
        var reportPath = Path.Combine(context.OutputDirectory, "sound-report.json");
        File.WriteAllText(reportPath, JsonSerializer.Serialize(new { source = source.Display, output, sounds = report, scripts = updated, warnings }, SoundscapePortTool.Indented));
        artifacts.Insert(0, new(reportPath, "Port report"));
        var folder = Path.Combine(soundRoot, prefix.Replace('/', Path.DirectorySeparatorChar));
        if (waves + oggs > 0) artifacts.Add(new(folder, "Sounds folder", "directory"));
        if (moved > 0) artifacts.Add(new(originals, "Replaced originals", "directory"));
        context.Report(1, "Done");

        var summary = $"{waves + oggs} of {groups.Count} sounds written: {looped} looping WAV, {waves - looped} other WAV, {oggs} Ogg Vorbis";
        if (approximated > 0) summary += $"; {approximated} loops taken from the name";
        if (trimmed > 0) summary += $"; {trimmed} silent endings trimmed";
        if (failed > 0 && failed == groups.Count) throw new InvalidDataException("No sound could be ported. " + summary);
        return new(summary, artifacts, JsonSerializer.SerializeToElement(new
        {
            sounds = groups.Count, written = waves + oggs, wav = waves, ogg = oggs, looped, approximated, unchanged, duplicates, moved, failed, trimmed,
            bytes_before = before, bytes_after = after, scripts = updated.Count, warnings = warnings.Count
        }));
    }

    /// <summary>Points every path in a script at the extension its sound now has.</summary>
    /// <remarks>Paths match by their location without the extension, so a script that named a sound by the wrong
    /// extension is mended too. Paths to sounds this port did not write, such as stock ones, are left alone. The file is
    /// read and written byte for byte, so its encoding and line endings survive.</remarks>
    /// <returns>How many paths changed, and the paths that matched no ported sound.</returns>
    private static (int Changed, List<string> Unmatched) Retarget(string path, IReadOnlyDictionary<string, Ported> ported)
    {
        var text = Encoding.Latin1.GetString(File.ReadAllBytes(path));
        var changed = 0;
        var unmatched = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = SoundPath.Replace(text, match =>
        {
            var value = match.Value;
            var dot = value.LastIndexOf('.');
            var stem = value[..dot].Replace('\\', '/').TrimStart('/');
            if (stem.StartsWith("sound/", StringComparison.OrdinalIgnoreCase)) stem = stem["sound/".Length..];
            if (!ported.TryGetValue(stem, out var sound))
            {
                unmatched.Add(value);
                return value;
            }
            if (value[dot..].Equals(sound.Extension, StringComparison.OrdinalIgnoreCase)) return value;
            changed++;
            return value[..dot] + sound.Extension;
        });
        if (changed > 0) File.WriteAllBytes(path, Encoding.Latin1.GetBytes(result));
        return (changed, [.. unmatched]);
    }

    private static bool SamePath(string first, string second) =>
        string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase);

    /// <summary>True for an uncompressed 8-bit or 16-bit WAV, which Source 1 plays as it is.</summary>
    private static bool IsPlainPcm(byte[] bytes)
    {
        var span = bytes.AsSpan();
        if (bytes.Length < 36 || !span[..4].SequenceEqual("RIFF"u8) || !span.Slice(12, 4).SequenceEqual("fmt "u8)) return false;
        var format = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(span[20..]);
        var bits = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(span[34..]);
        return format == 1 && bits is 8 or 16;
    }
}
