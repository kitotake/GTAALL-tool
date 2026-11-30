using GtaAll.Core.Media;
using NVorbis;

namespace GtaAll.Audio.Codecs;

/// <summary>Ogg Vorbis : décodage par NVorbis (C# managé), conversion en PCM 16 bits.</summary>
public static class VorbisCodec
{
    public sealed record VorbisInfo(int Channels, int SampleRate, int NominalBitrate, string? Title, string? Artist, string? Album);

    public static bool IsVorbis(OggDemux.Stream s) => s.Packets.Count > 0 && s.Packets[0].Length >= 7 && s.Packets[0][0] == 1 && s.Packets[0].AsSpan(1, 6).SequenceEqual("vorbis"u8);

    public static PcmAudio Decode(byte[] data, long maxBytes, out VorbisInfo info, CancellationToken ct = default)
    {
        using var ms = new MemoryStream(data, writable: false);
        // NVorbis signale un flux illisible par ArgumentException (conteneur ou en-têtes) : on la ramène à l'erreur de données habituelle
        try { return DecodeCore(ms, data, maxBytes, out info, ct); }
        catch (ArgumentException ex) { throw new InvalidDataException("Flux Ogg Vorbis illisible : " + ex.Message, ex); }
        catch (EndOfStreamException ex) { throw new InvalidDataException("Flux Ogg Vorbis tronqué.", ex); }
    }

    private static PcmAudio DecodeCore(MemoryStream ms, byte[] data, long maxBytes, out VorbisInfo info, CancellationToken ct)
    {
        using var vr = new VorbisReader(ms, false);
        int ch = vr.Channels, rate = vr.SampleRate;
        if (ch is < 1 or > 8) throw new NotSupportedException($"{ch} canaux : non pris en charge (1 à 8).");
        long expected = vr.TotalSamples * ch * 2;
        if (expected > maxBytes) throw new NotSupportedException($"Audio trop long pour l'aperçu (plus de {maxBytes >> 20} Mo décodés).");

        var all = new List<short[]>(); long count = 0;
        var buf = new float[4096 * ch];
        int n;
        while ((n = vr.ReadSamples(buf, 0, buf.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            if ((count + n) * 2 > maxBytes) throw new NotSupportedException($"Audio trop long pour l'aperçu (plus de {maxBytes >> 20} Mo décodés).");
            var chunk = new short[n];
            for (int i = 0; i < n; i++) chunk[i] = WavCodec.FloatToShort(buf[i]);
            all.Add(chunk); count += n;
        }
        if (count == 0) throw new InvalidDataException("Aucun échantillon Vorbis décodable.");
        var pcm = new short[count]; long p = 0;
        foreach (var c in all) { c.CopyTo(pcm, p); p += c.Length; }
        string? T(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
        info = new VorbisInfo(ch, rate, vr.NominalBitrate, T(vr.Tags.Title), T(vr.Tags.Artist), T(vr.Tags.Album));
        return new PcmAudio(rate, ch, pcm);
    }
}
