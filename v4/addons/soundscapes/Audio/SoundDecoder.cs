namespace PortingKit.Addons.Soundscapes;

/// <summary>A sound decoded to PCM, with the loop it carries.</summary>
/// <param name="Audio">The decoded samples.</param>
/// <param name="LoopStart">The sample a loop returns to, or -1 when the sound carries no loop.</param>
/// <param name="LoopEnd">The last sample of the loop.</param>
/// <param name="FromHeader">True when the loop and the length come from a compiled Source 2 sound's header.</param>
public sealed record DecodedSound(WaveAudio Audio, int LoopStart, int LoopEnd, bool FromHeader)
{
    public bool Loops => LoopStart >= 0;
}

/// <summary>Decodes compiled Source 2 sounds and loose sound files to PCM.</summary>
/// <remarks>
/// <para>Half-Life: Alyx stores most sounds as MP3. MP3 audio is decoded by ffmpeg and cut to the exact sample count
/// the sound's header gives, so a loop closes on the same sample it does in Source 2. Loop markers come from the header
/// too. Sounds stored as plain samples are read without ffmpeg, and any other compiled storage goes through Source 2
/// Viewer first.</para>
/// <para>A loose WAV keeps the loop its cue point or sampler chunk describes. Those chunks are read before decoding,
/// because ffmpeg drops them.</para>
/// </remarks>
public sealed class SoundDecoder(IProcessRunner processes, Func<string> ffmpeg, Func<string> vrf, string scratch)
{
    private int counter;

    /// <summary>Decodes one sound file.</summary>
    /// <param name="extension">The file's extension in lower case, such as <c>.vsnd_c</c>, <c>.wav</c> or <c>.mp3</c>.</param>
    /// <returns>Null when the sound could not be decoded.</returns>
    public async Task<DecodedSound?> DecodeAsync(byte[] bytes, string extension, CancellationToken cancellationToken)
    {
        var resource = extension == ".vsnd_c" ? SoundResource.Read(bytes) : null;
        WaveAudio? audio;
        if (resource is { Encoding: SoundEncoding.Pcm16 or SoundEncoding.Pcm8 })
            audio = new(resource.SampleRate, resource.Channels, resource.Encoding == SoundEncoding.Pcm16 ? 16 : 8, resource.Audio.ToArray());
        else if (resource is { Encoding: SoundEncoding.Mp3 }) audio = await DecodeBytesAsync(resource.Audio, ".mp3", cancellationToken);
        else if (extension == ".vsnd_c") audio = await DecodeFileAsync(await DecompileAsync(bytes, cancellationToken), cancellationToken);
        else audio = await DecodeBytesAsync(bytes, extension, cancellationToken);
        if (audio is null) return null;
        if (resource is not null) return new(audio.WithFrames(resource.SampleCount), resource.Loops ? resource.LoopStart : -1, resource.LoopEnd, true);
        if (extension == ".wav" && WaveFile.ReadLoop(bytes) is { } loop) return new(audio, loop.Start, loop.End, false);
        return new(audio, -1, 0, false);
    }

    private string Scratch(string extension)
    {
        Directory.CreateDirectory(scratch);
        return Path.Combine(scratch, $"sound{Interlocked.Increment(ref counter)}{extension}");
    }

    private async Task<WaveAudio?> DecodeBytesAsync(ReadOnlyMemory<byte> bytes, string extension, CancellationToken cancellationToken)
    {
        var input = Scratch(extension);
        await File.WriteAllBytesAsync(input, bytes, cancellationToken);
        return await DecodeFileAsync(input, cancellationToken);
    }

    private async Task<WaveAudio?> DecodeFileAsync(string? input, CancellationToken cancellationToken)
    {
        if (input is null) return null;
        try
        {
            if (Path.GetExtension(input).Equals(".wav", StringComparison.OrdinalIgnoreCase) && WaveFile.Read(input) is { BitsPerSample: 16 or 8 } ready) return ready;
            var output = Scratch(".wav");
            var outcome = await processes.RunAsync(new(ffmpeg(), ["-v", "error", "-y", "-i", input, "-vn", "-map_metadata", "-1", "-c:a", "pcm_s16le", "-f", "wav", output],
                Timeout: TimeSpan.FromMinutes(5)), null, cancellationToken);
            try
            {
                return outcome.ExitCode == 0 && File.Exists(output) ? WaveFile.Read(output) : null;
            }
            finally
            {
                File.Delete(output);
            }
        }
        finally
        {
            File.Delete(input);
        }
    }

    /// <summary>Has Source 2 Viewer decode a sound this add-on does not read itself.</summary>
    private async Task<string?> DecompileAsync(byte[] bytes, CancellationToken cancellationToken)
    {
        var folder = Path.Combine(scratch, $"viewer{Interlocked.Increment(ref counter)}");
        Directory.CreateDirectory(folder);
        var input = Path.Combine(folder, "sound.vsnd_c");
        await File.WriteAllBytesAsync(input, bytes, cancellationToken);
        var outcome = await processes.RunAsync(new(vrf(), ["-i", input, "-o", Path.Combine(folder, "out"), "-d"], Timeout: TimeSpan.FromMinutes(5)), null, cancellationToken);
        File.Delete(input);
        if (outcome.ExitCode != 0) return null;
        var decoded = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).FirstOrDefault();
        if (decoded is null) return null;
        var moved = Scratch(Path.GetExtension(decoded));
        File.Move(decoded, moved);
        Directory.Delete(folder, true);
        return moved;
    }
}
