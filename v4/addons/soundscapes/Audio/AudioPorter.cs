namespace PortingKit.Addons.Soundscapes;

/// <summary>What happened to one sound.</summary>
/// <param name="Written">True when the WAV file was written.</param>
/// <param name="Looped">True when it carries loop markers.</param>
/// <param name="Problem">Why nothing was written, when nothing was.</param>
public sealed record SoundOutcome(bool Written, bool Looped, string? Problem = null);

/// <summary>Turns Source 2 sounds into the WAV files Source 1 plays.</summary>
/// <remarks>Source 1 only loops a WAV that carries a cue point, so every sound is written as PCM with its loop from the
/// sound's header. <see cref="SoundDecoder"/> describes how each kind of storage is decoded.</remarks>
public sealed class AudioPorter(GameSource source, IProcessRunner processes, Func<string> ffmpeg, Func<string> vrf, string scratch)
{
    private readonly SoundDecoder decoder = new(processes, ffmpeg, vrf, scratch);

    /// <summary>Ports one sound.</summary>
    /// <param name="path">The Source 2 path, such as <c>sounds/ambient/wind.vsnd</c>.</param>
    /// <param name="destination">The WAV file to write.</param>
    /// <param name="allowLoop">False for a sound only random rules use, which must stop on its own.</param>
    /// <param name="mono">Mixes the sound down to one channel, so Source 1 can place it in the world.</param>
    /// <param name="oneShot">Writes a sound that loops as one that plays once, for this many milliseconds. 0 keeps the loop.</param>
    public async Task<SoundOutcome> PortAsync(string path, string destination, bool allowLoop, bool mono, int oneShot, CancellationToken cancellationToken)
    {
        if (source.ReadSound(path) is not var (bytes, extension)) return new(false, false, "the source does not hold this sound");
        var sound = await decoder.DecodeAsync(bytes, extension, cancellationToken);
        if (sound is null) return new(false, false, "the sound could not be decoded");
        var loop = allowLoop && sound.Loops && oneShot <= 0;
        var audio = sound.Loops ? sound.Audio.OneShot(oneShot) : sound.Audio;
        WaveFile.Write(destination, mono ? audio.Mono() : audio, loop ? sound.LoopStart : -1, loop ? sound.LoopEnd : 0);
        return new(true, loop);
    }

    /// <summary>Writes a sound in a form a media player opens, without converting it.</summary>
    /// <returns>The written file, or null when the sound is missing or needs a full port to be heard.</returns>
    public static string? WritePreview(GameSource source, string path, string folder)
    {
        if (source.ReadSound(path) is not var (bytes, extension)) return null;
        Directory.CreateDirectory(folder);
        var stem = Path.Combine(folder, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(source.Identity + "|" + path)))[..24]);
        if (extension != ".vsnd_c")
        {
            if (!File.Exists(stem + extension)) File.WriteAllBytes(stem + extension, bytes);
            return stem + extension;
        }
        var resource = SoundResource.Read(bytes);
        if (resource is { Encoding: SoundEncoding.Mp3 })
        {
            if (!File.Exists(stem + ".mp3")) File.WriteAllBytes(stem + ".mp3", resource.Audio.ToArray());
            return stem + ".mp3";
        }
        if (resource is not { Encoding: SoundEncoding.Pcm16 or SoundEncoding.Pcm8 }) return null;
        if (!File.Exists(stem + ".wav")) WaveFile.Write(stem + ".wav", new(resource.SampleRate, resource.Channels, resource.Encoding == SoundEncoding.Pcm16 ? 16 : 8, resource.Audio.ToArray()));
        return stem + ".wav";
    }
}
