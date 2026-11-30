using GtaAll.Core.Media;
using GtaAll.Core.Resources;

namespace GtaAll.Audio.Codecs;

/// <summary>Audio décodé avec le nom de son format et ses propriétés lisibles.</summary>
public sealed record DecodedAudio(PcmAudio Audio, string Format, IReadOnlyList<PropertyEntry> Properties);

/// <summary>Reconnaissance par signature (WAV, Ogg Vorbis, Ogg Opus) puis décodage vers PCM 16 bits.</summary>
public static class AudioDecoder
{
    /// <summary>Plafond de mémoire du PCM décodé (≈ 25 minutes de stéréo 44,1 kHz).</summary>
    public const long MaxDecodedBytes = 256L << 20;

    public static DecodedAudio Decode(byte[] data, CancellationToken ct = default)
    {
        var props = new List<PropertyEntry>();
        PcmAudio pcm; string format;
        if (WavCodec.HasSignature(data))
        {
            pcm = WavCodec.Decode(data, MaxDecodedBytes, out var w);
            format = "WAV";
            props.Add(new("Codage", w.FormatName));
        }
        else if (OggDemux.HasSignature(data))
        {
            var ogg = OggDemux.Read(data);
            if (OpusCodec.IsOpus(ogg))
            {
                pcm = OpusCodec.Decode(ogg, MaxDecodedBytes, out var o, ct);
                format = "Opus";
                props.Add(new("Codage", $"Opus, {(o.Channels == 1 ? "mono" : "stéréo")}"));
                if (o.InputRate > 0) props.Add(new("Fréquence d'origine", $"{o.InputRate} Hz"));
                foreach (var key in new[] { "TITLE", "ARTIST", "ALBUM" }) if (o.Tags.TryGetValue(key, out var v)) props.Add(new(Pretty(key), v));
                if (o.Vendor.Length > 0) props.Add(new("Encodeur", o.Vendor));
                if (o.SkippedPackets > 0) props.Add(new("Paquets ignorés", $"{o.SkippedPackets} (corrompus)"));
            }
            else if (VorbisCodec.IsVorbis(ogg))
            {
                pcm = VorbisCodec.Decode(data, MaxDecodedBytes, out var v, ct);
                format = "Ogg Vorbis";
                props.Add(new("Codage", "Vorbis"));
                if (v.NominalBitrate > 0) props.Add(new("Débit nominal", $"{v.NominalBitrate / 1000} kbit/s"));
                if (v.Title != null) props.Add(new("Titre", v.Title));
                if (v.Artist != null) props.Add(new("Artiste", v.Artist));
                if (v.Album != null) props.Add(new("Album", v.Album));
            }
            else throw new NotSupportedException("Flux Ogg d'un codec non pris en charge (seuls Vorbis et Opus le sont).");
        }
        else throw new InvalidDataException("Format audio non reconnu (WAV, OGG Vorbis et Opus sont pris en charge).");

        props.Insert(0, new("Format", format));
        props.Insert(1, new("Durée", FormatDuration(pcm.Duration)));
        props.Insert(2, new("Fréquence", $"{pcm.SampleRate} Hz"));
        props.Insert(3, new("Canaux", pcm.Channels == 1 ? "mono" : pcm.Channels == 2 ? "stéréo" : $"{pcm.Channels}"));
        props.Add(new("Taille décodée", StreamUtil.FormatSize(pcm.ByteCount)));
        return new DecodedAudio(pcm, format, props);
    }

    public static string FormatDuration(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.TotalSeconds < 10 ? $"{t.TotalSeconds:0.00} s" : t.ToString(@"m\:ss");
    private static string Pretty(string k) => k switch { "TITLE" => "Titre", "ARTIST" => "Artiste", "ALBUM" => "Album", _ => k };
}
