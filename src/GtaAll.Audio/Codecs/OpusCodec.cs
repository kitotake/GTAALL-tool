using System.Buffers.Binary;
using System.Text;
using Concentus;
using GtaAll.Core.Media;

namespace GtaAll.Audio.Codecs;

/// <summary>Opus dans Ogg : démultiplexage maison (OggDemux) + décodage par Concentus (C# managé). Mono et stéréo (mappage 0) ; sortie à 48 kHz.</summary>
public static class OpusCodec
{
    public const int OutputRate = 48000;
    private const int MaxFrame = 5760;   // 120 ms à 48 kHz

    public sealed record OpusInfo(int Channels, int InputRate, int PreSkip, int GainQ8, string Vendor, IReadOnlyDictionary<string, string> Tags, int SkippedPackets);

    public static bool IsOpus(OggDemux.Stream s) => s.Packets.Count > 0 && s.Packets[0].AsSpan().StartsWith("OpusHead"u8);

    public static PcmAudio Decode(OggDemux.Stream ogg, long maxBytes, out OpusInfo info, CancellationToken ct = default)
    {
        if (!IsOpus(ogg)) throw new InvalidDataException("Flux Ogg sans en-tête OpusHead.");
        var head = ogg.Packets[0];
        if (head.Length < 19) throw new InvalidDataException("En-tête OpusHead tronqué.");
        int channels = head[9], preSkip = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(10, 2));
        int inRate = (int)BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(12, 4));
        int gain = BinaryPrimitives.ReadInt16LittleEndian(head.AsSpan(16, 2)), family = head[18];
        if (family != 0 || channels is < 1 or > 2) throw new NotSupportedException($"Opus {channels} canaux (mappage {family}) : seuls mono et stéréo sont pris en charge.");

        string vendor = ""; var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int first = 1;
        if (ogg.Packets.Count > 1 && ogg.Packets[1].AsSpan().StartsWith("OpusTags"u8)) { ParseTags(ogg.Packets[1], out vendor, tags); first = 2; }

        using var dec = OpusCodecFactory.CreateDecoder(OutputRate, channels);
        dec.Gain = gain;
        var frame = new short[MaxFrame * channels];
        var pcm = new List<short[]>(); long total = 0; int skipped = 0;
        for (int i = first; i < ogg.Packets.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var pkt = ogg.Packets[i];
            if (pkt.Length == 0) continue;
            int n;
            try { n = dec.Decode(pkt, frame, MaxFrame, false); }
            catch (OpusException) { skipped++; continue; }
            if (n <= 0) continue;
            if ((total + n) * channels * 2 > maxBytes) throw new NotSupportedException($"Audio trop long pour l'aperçu (plus de {maxBytes >> 20} Mo décodés).");
            pcm.Add(frame.AsSpan(0, n * channels).ToArray());
            total += n;
        }
        if (total == 0) throw new InvalidDataException("Aucun paquet Opus décodable.");

        // retire le pré-roulement et, si la position finale est connue, le remplissage de fin
        long begin = Math.Min(preSkip, total);
        long end = total;
        if (ogg.LastGranule >= 0) end = Math.Clamp(ogg.LastGranule - preSkip + begin, begin, total);
        var all = new short[(end - begin) * channels];
        long frameIdx = 0, written = 0;
        foreach (var chunk in pcm)
        {
            int frames = chunk.Length / channels;
            for (int f = 0; f < frames; f++, frameIdx++)
            {
                if (frameIdx < begin || frameIdx >= end) continue;
                for (int c = 0; c < channels; c++) all[written * channels + c] = chunk[f * channels + c];
                written++;
            }
        }
        info = new OpusInfo(channels, inRate, preSkip, gain, vendor, tags, skipped);
        return new PcmAudio(OutputRate, channels, all);
    }

    private static void ParseTags(byte[] p, out string vendor, Dictionary<string, string> tags)
    {
        vendor = "";
        try
        {
            int o = 8;
            int vl = (int)BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(o, 4)); o += 4;
            vendor = Encoding.UTF8.GetString(p, o, vl); o += vl;
            int n = (int)BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(o, 4)); o += 4;
            for (int i = 0; i < n && i < 256; i++)
            {
                int l = (int)BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(o, 4)); o += 4;
                var s = Encoding.UTF8.GetString(p, o, l); o += l;
                int eq = s.IndexOf('=');
                if (eq > 0) tags[s[..eq]] = s[(eq + 1)..];
            }
        }
        catch (ArgumentException) { }   // étiquettes tronquées : on garde ce qui a été lu
    }
}
