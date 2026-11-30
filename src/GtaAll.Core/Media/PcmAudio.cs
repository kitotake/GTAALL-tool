namespace GtaAll.Core.Media;

/// <summary>Audio décodé : PCM 16 bits entrelacé, entièrement en mémoire.</summary>
public sealed class PcmAudio
{
    public int SampleRate { get; }
    public int Channels { get; }
    public short[] Samples { get; }

    public PcmAudio(int sampleRate, int channels, short[] samples)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (channels is < 1 or > 8) throw new ArgumentOutOfRangeException(nameof(channels));
        SampleRate = sampleRate; Channels = channels;
        Samples = samples.Length % channels == 0 ? samples : samples.AsSpan(0, samples.Length - samples.Length % channels).ToArray();
    }

    public int FrameCount => Samples.Length / Channels;
    public TimeSpan Duration => TimeSpan.FromSeconds((double)FrameCount / SampleRate);
    public long ByteCount => (long)Samples.Length * sizeof(short);

    /// <summary>Enveloppe de la forme d'onde : <paramref name="buckets"/> paires (min, max) normalisées dans [-1, 1], canaux mélangés.</summary>
    public float[] Peaks(int buckets)
    {
        buckets = Math.Max(1, buckets);
        var res = new float[buckets * 2];
        int frames = FrameCount;
        if (frames == 0) return res;
        for (int b = 0; b < buckets; b++)
        {
            long from = (long)b * frames / buckets, to = Math.Max(from + 1, (long)(b + 1) * frames / buckets);
            to = Math.Min(to, frames);
            float min = 1f, max = -1f;
            for (long f = from; f < to; f++)
            {
                int sum = 0;
                for (int c = 0; c < Channels; c++) sum += Samples[f * Channels + c];
                float v = sum / (float)Channels / 32768f;
                if (v < min) min = v;
                if (v > max) max = v;
            }
            if (min > max) { min = 0; max = 0; }
            res[b * 2] = min; res[b * 2 + 1] = max;
        }
        return res;
    }
}
