using System.Buffers.Binary;

namespace PortingKit.Addons.Soundscapes;

/// <summary>Cuts the silence a sound ends on.</summary>
/// <remarks>
/// <para>A tail counts as silent while every sample in it stays under -55 dBFS, and it is cut only when it lasts longer
/// than 50 milliseconds. Both figures are the ones gm_content_optimizer trims with.</para>
/// <para>That tool fades the last 200 milliseconds of what it keeps, which changes how a sound audibly ends. Here a
/// short stretch of the silent tail is kept instead and the fade runs inside it, so everything above the threshold
/// plays exactly as it did and the cut cannot click.</para>
/// <para>The start of a sound is never touched, because a script may time other things against it, and a sound that is
/// silent throughout is left as it is.</para>
/// </remarks>
public static class SilenceTrim
{
    private const double ThresholdDecibels = -55;
    private const double MinimumSilenceSeconds = 0.05;
    private const double KeptTailSeconds = 0.02;

    /// <summary>Returns the audio without its silent ending, or the same audio when there is nothing worth cutting.</summary>
    public static WaveAudio Tail(WaveAudio audio)
    {
        if (audio.BitsPerSample is not (8 or 16) || audio.Frames == 0) return audio;
        var last = LastLoudFrame(audio);
        if (last < 0) return audio;
        var tail = (int)Math.Round(audio.SampleRate * KeptTailSeconds);
        var frames = Math.Min(audio.Frames, last + 1 + tail);
        if (audio.Frames - frames <= audio.SampleRate * MinimumSilenceSeconds) return audio;
        var samples = audio.Samples.AsSpan(0, frames * audio.FrameLength).ToArray();
        Fade(samples, audio, last + 1, frames);
        return audio with { Samples = samples };
    }

    private static int LastLoudFrame(WaveAudio audio)
    {
        var scale = Math.Pow(10, ThresholdDecibels / 20);
        var wide = audio.BitsPerSample == 16;
        var threshold = (wide ? 32768 : 128) * scale;
        var width = wide ? 2 : 1;
        var samples = audio.Samples.AsSpan(0, audio.Frames * audio.FrameLength);
        for (var offset = samples.Length - width; offset >= 0; offset -= width)
        {
            var level = wide ? Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(samples[offset..])) : Math.Abs(samples[offset] - 128);
            if (level > threshold) return offset / audio.FrameLength;
        }
        return -1;
    }

    private static void Fade(byte[] samples, WaveAudio audio, int from, int frames)
    {
        var length = frames - from;
        for (var frame = from; frame < frames; frame++)
        {
            var gain = 1.0 - (double)(frame - from + 1) / length;
            for (var channel = 0; channel < audio.Channels; channel++)
            {
                var offset = frame * audio.FrameLength + channel * audio.BitsPerSample / 8;
                if (audio.BitsPerSample == 16)
                    BinaryPrimitives.WriteInt16LittleEndian(samples.AsSpan(offset), (short)Math.Round(BinaryPrimitives.ReadInt16LittleEndian(samples.AsSpan(offset)) * gain));
                else samples[offset] = (byte)Math.Round(128 + (samples[offset] - 128) * gain);
            }
        }
    }
}
