namespace PortingKit.Addons.Soundscapes;

/// <summary>Fits decoded audio to what Source 1 plays and writes it as a looped WAV or an Ogg Vorbis file.</summary>
/// <remarks>
/// <para>Source 1 plays sounds at 11025, 22050 or 44100 Hz only, and in mono or stereo. Any other rate is resampled to
/// 44100 Hz, with the loop scaled to match, and a surround sound keeps its front pair, as the soundscape port does.</para>
/// <para>Files are written beside their destination first and moved over it once complete, so a port that writes into
/// the folder it reads from never leaves a half-written sound.</para>
/// </remarks>
public sealed class SoundEncoder(IProcessRunner processes, Func<string> ffmpeg, string scratch)
{
    private int counter;

    /// <summary>True when Source 1 plays the audio's rate and channel count as they are.</summary>
    public static bool Playable(WaveAudio audio) => audio.SampleRate is 11025 or 22050 or 44100 && audio.Channels is 1 or 2;

    /// <summary>Resamples and folds the audio when Source 1 cannot play it as it is.</summary>
    /// <returns>The audio and its loop, unchanged when it is already playable.</returns>
    public async Task<DecodedSound?> FitAsync(DecodedSound sound, CancellationToken cancellationToken)
    {
        if (Playable(sound.Audio)) return sound;
        var input = Scratch(".wav");
        var output = Scratch(".wav");
        try
        {
            WaveFile.Write(input, sound.Audio);
            var arguments = new List<string> { "-v", "error", "-y", "-i", input, "-vn", "-map_metadata", "-1" };
            if (sound.Audio.Channels > 2) arguments.AddRange(["-af", "pan=stereo|c0=c0|c1=c1"]);
            var rate = sound.Audio.SampleRate is 11025 or 22050 or 44100 ? sound.Audio.SampleRate : 44100;
            if (rate != sound.Audio.SampleRate) arguments.AddRange(["-ar", "44100"]);
            arguments.AddRange(["-c:a", "pcm_s16le", "-f", "wav", output]);
            var outcome = await processes.RunAsync(new(ffmpeg(), arguments, Timeout: TimeSpan.FromMinutes(5)), null, cancellationToken);
            if (outcome.ExitCode != 0 || WaveFile.Read(output) is not { } fitted) return null;
            var ratio = (double)rate / sound.Audio.SampleRate;
            fitted = fitted.WithFrames((int)Math.Round(sound.Audio.Frames * ratio));
            if (!sound.Loops) return sound with { Audio = fitted };
            var start = Math.Clamp((int)Math.Round(sound.LoopStart * ratio), 0, fitted.Frames - 1);
            var end = sound.LoopEnd > sound.LoopStart ? Math.Clamp((int)Math.Round(sound.LoopEnd * ratio), start, fitted.Frames - 1) : 0;
            return sound with { Audio = fitted, LoopStart = start, LoopEnd = end };
        }
        finally
        {
            File.Delete(input);
            File.Delete(output);
        }
    }

    /// <summary>Writes a 16-bit or 8-bit PCM WAV file, with the sound's loop when it has one and it is wanted.</summary>
    public static void WriteWave(string destination, DecodedSound sound, bool loop)
    {
        var temporary = destination + ".partial";
        WaveFile.Write(temporary, sound.Audio, loop && sound.Loops ? sound.LoopStart : -1, loop && sound.Loops ? sound.LoopEnd : 0);
        File.Move(temporary, destination, true);
    }

    /// <summary>Encodes the audio as Ogg Vorbis at a quality from 0 to 10, without tags.</summary>
    /// <returns>Null on success, or ffmpeg's last lines.</returns>
    public async Task<string?> WriteOggAsync(string destination, WaveAudio audio, int quality, CancellationToken cancellationToken)
    {
        var input = Scratch(".wav");
        var temporary = destination + ".partial";
        try
        {
            WaveFile.Write(input, audio);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
            var outcome = await processes.RunAsync(new(ffmpeg(),
                ["-v", "error", "-y", "-i", input, "-map", "0:a:0", "-vn", "-map_metadata", "-1", "-map_chapters", "-1", "-bitexact",
                 "-c:a", "libvorbis", "-q:a", quality.ToString(System.Globalization.CultureInfo.InvariantCulture), "-f", "ogg", temporary],
                Timeout: TimeSpan.FromMinutes(5)), null, cancellationToken);
            if (outcome.ExitCode != 0 || !File.Exists(temporary)) return string.Join(" ", outcome.Tail.TakeLast(3)) is { Length: > 0 } tail ? tail : $"ffmpeg exit code {outcome.ExitCode}";
            File.Move(temporary, destination, true);
            return null;
        }
        finally
        {
            File.Delete(input);
            File.Delete(temporary);
        }
    }

    private string Scratch(string extension)
    {
        Directory.CreateDirectory(scratch);
        return Path.Combine(scratch, $"encode{Interlocked.Increment(ref counter)}{extension}");
    }
}
