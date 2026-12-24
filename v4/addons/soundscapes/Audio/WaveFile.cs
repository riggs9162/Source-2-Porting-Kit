using System.Buffers.Binary;
using System.Text;

namespace PortingKit.Addons.Soundscapes;

/// <summary>Uncompressed audio with the format a WAV header describes.</summary>
public sealed record WaveAudio(int SampleRate, int Channels, int BitsPerSample, byte[] Samples)
{
    public int FrameLength => Channels * BitsPerSample / 8;

    public int Frames => FrameLength == 0 ? 0 : Samples.Length / FrameLength;

    /// <summary>Cuts or pads the audio to an exact number of frames.</summary>
    public WaveAudio WithFrames(int frames)
    {
        if (frames <= 0 || frames == Frames) return this;
        var samples = new byte[frames * FrameLength];
        Samples.AsSpan(0, Math.Min(Samples.Length, samples.Length)).CopyTo(samples);
        if (BitsPerSample == 8) samples.AsSpan(Math.Min(Samples.Length, samples.Length)).Fill(0x80);
        return this with { Samples = samples };
    }

    /// <summary>Cuts the audio to a length and fades its last third out, so a sound made to loop ends without a click.</summary>
    /// <param name="milliseconds">The longest the result may play. Shorter audio keeps its length and still fades.</param>
    public WaveAudio OneShot(int milliseconds)
    {
        if (milliseconds <= 0 || Frames == 0 || BitsPerSample is not (8 or 16)) return this;
        var frames = (int)Math.Clamp((long)SampleRate * milliseconds / 1000, 1, Frames);
        var samples = Samples.AsSpan(0, frames * FrameLength).ToArray();
        var fade = Math.Max(1, frames / 3);
        for (var frame = frames - fade; frame < frames; frame++)
        {
            var gain = (frames - 1 - frame) / (double)fade;
            for (var channel = 0; channel < Channels; channel++)
            {
                var at = frame * FrameLength + channel * BitsPerSample / 8;
                if (BitsPerSample == 8) samples[at] = (byte)(128 + (samples[at] - 128) * gain);
                else BinaryPrimitives.WriteInt16LittleEndian(samples.AsSpan(at), (short)(BinaryPrimitives.ReadInt16LittleEndian(samples.AsSpan(at)) * gain));
            }
        }
        return this with { Samples = samples };
    }

    /// <summary>Averages every channel into one.</summary>
    /// <remarks>Source 1 only places a sound in the world when it has a single channel.</remarks>
    public WaveAudio Mono()
    {
        if (Channels < 2 || BitsPerSample is not (8 or 16)) return this;
        var width = BitsPerSample / 8;
        var samples = new byte[Frames * width];
        for (var frame = 0; frame < Frames; frame++)
        {
            var sum = 0;
            for (var channel = 0; channel < Channels; channel++)
            {
                var at = (frame * Channels + channel) * width;
                sum += width == 1 ? Samples[at] : BinaryPrimitives.ReadInt16LittleEndian(Samples.AsSpan(at));
            }
            if (width == 1) samples[frame] = (byte)(sum / Channels);
            else BinaryPrimitives.WriteInt16LittleEndian(samples.AsSpan(frame * width), (short)(sum / Channels));
        }
        return this with { Channels = 1, Samples = samples };
    }
}

/// <summary>Reads and writes PCM WAV files, with the loop markers Source 1 needs.</summary>
public static class WaveFile
{
    private const ushort PcmFormat = 1;
    private const ushort ExtensibleFormat = 0xFFFE;

    /// <summary>Reads a PCM WAV file.</summary>
    /// <returns>Null when the file is not uncompressed PCM.</returns>
    public static WaveAudio? Read(string path)
    {
        var file = File.ReadAllBytes(path);
        var span = file.AsSpan();
        if (file.Length < 12 || !span[..4].SequenceEqual("RIFF"u8) || !span.Slice(8, 4).SequenceEqual("WAVE"u8)) return null;
        int rate = 0, channels = 0, bits = 0;
        var position = 12;
        while (position + 8 <= file.Length)
        {
            var size = (long)BinaryPrimitives.ReadUInt32LittleEndian(span[(position + 4)..]);
            var body = position + 8;
            if (span.Slice(position, 4).SequenceEqual("fmt "u8) && body + 16 <= file.Length)
            {
                var format = BinaryPrimitives.ReadUInt16LittleEndian(span[body..]);
                if (format is not (PcmFormat or ExtensibleFormat)) return null;
                channels = BinaryPrimitives.ReadUInt16LittleEndian(span[(body + 2)..]);
                rate = BinaryPrimitives.ReadInt32LittleEndian(span[(body + 4)..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(span[(body + 14)..]);
            }
            else if (span.Slice(position, 4).SequenceEqual("data"u8))
            {
                if (channels == 0) return null;
                var length = (int)Math.Min(size, file.Length - body);
                return new(rate, channels, bits, span.Slice(body, length).ToArray());
            }
            position = (int)Math.Min(int.MaxValue, body + size + (size & 1));
        }
        return null;
    }

    /// <summary>Reads the loop a WAV file's markers describe.</summary>
    /// <remarks>A sampler chunk gives both ends of its first loop. Without one, the first cue point starts a loop that
    /// runs to the end of the file, which is how Source 1 reads a cue point on its own.</remarks>
    /// <returns>The first and last sample of the loop, or null when the file carries no loop.</returns>
    public static (int Start, int End)? ReadLoop(ReadOnlySpan<byte> file)
    {
        if (file.Length < 12 || !file[..4].SequenceEqual("RIFF"u8) || !file.Slice(8, 4).SequenceEqual("WAVE"u8)) return null;
        (int Start, int End)? cue = null;
        var position = 12;
        while (position + 8 <= file.Length)
        {
            var size = (long)BinaryPrimitives.ReadUInt32LittleEndian(file[(position + 4)..]);
            var body = position + 8;
            var chunk = file.Slice(body, (int)Math.Max(0, Math.Min(size, file.Length - body)));
            if (file.Slice(position, 4).SequenceEqual("smpl"u8) && chunk.Length >= 36 + 24 && BinaryPrimitives.ReadInt32LittleEndian(chunk[28..]) > 0)
                return (BinaryPrimitives.ReadInt32LittleEndian(chunk[44..]), BinaryPrimitives.ReadInt32LittleEndian(chunk[48..]));
            if (file.Slice(position, 4).SequenceEqual("cue "u8) && chunk.Length >= 4 + 24 && BinaryPrimitives.ReadInt32LittleEndian(chunk) > 0)
                cue = (BinaryPrimitives.ReadInt32LittleEndian(chunk[24..]), 0);
            position = (int)Math.Min(int.MaxValue, body + size + (size & 1));
        }
        return cue;
    }

    /// <summary>Writes a PCM WAV file, with a loop when one is given.</summary>
    /// <remarks>Source 1 loops a sound only when its file carries a cue point, and reads the loop's end from a sampler
    /// chunk. Both are written, from the loop's exact sample positions.</remarks>
    /// <param name="loopStart">First sample of the loop, or a negative number for a sound that plays once.</param>
    /// <param name="loopEnd">Last sample of the loop. A value that is not after the start loops to the end of the file.</param>
    public static void Write(string path, WaveAudio audio, int loopStart = -1, int loopEnd = 0)
    {
        var loops = loopStart >= 0 && loopStart < audio.Frames;
        if (loopEnd <= loopStart || loopEnd >= audio.Frames) loopEnd = audio.Frames - 1;
        var padding = audio.Samples.Length & 1;
        var extra = loops ? 8 + 28 + 8 + 60 : 0;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream, Encoding.ASCII);
        writer.Write("RIFF"u8);
        writer.Write(4 + 8 + 16 + 8 + audio.Samples.Length + padding + extra);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write(PcmFormat);
        writer.Write((ushort)audio.Channels);
        writer.Write(audio.SampleRate);
        writer.Write(audio.SampleRate * audio.FrameLength);
        writer.Write((ushort)audio.FrameLength);
        writer.Write((ushort)audio.BitsPerSample);
        writer.Write("data"u8);
        writer.Write(audio.Samples.Length);
        writer.Write(audio.Samples);
        if (padding == 1) writer.Write((byte)0);
        if (!loops) return;
        writer.Write("cue "u8);
        writer.Write(28);
        writer.Write(1);
        writer.Write(1);
        writer.Write(loopStart);
        writer.Write("data"u8);
        writer.Write(0);
        writer.Write(0);
        writer.Write(loopStart);
        writer.Write("smpl"u8);
        writer.Write(60);
        writer.Write(0);
        writer.Write(0);
        writer.Write(audio.SampleRate > 0 ? 1_000_000_000 / audio.SampleRate : 0);
        writer.Write(60);
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);
        writer.Write(1);
        writer.Write(0);
        writer.Write(1);
        writer.Write(0);
        writer.Write(loopStart);
        writer.Write(loopEnd);
        writer.Write(0);
        writer.Write(0);
    }
}
