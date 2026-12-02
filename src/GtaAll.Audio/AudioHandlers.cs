using GtaAll.Audio.Codecs;
using GtaAll.Core.Formats;
using GtaAll.Core.Resources;
using GtaAll.Core.Settings;

namespace GtaAll.Audio;

/// <summary>Aperçu (lecture) et conversion en WAV des fichiers WAV, OGG Vorbis et Opus.</summary>
public sealed class AudioHandler : IResourceHandler
{
    private const long MaxFile = 256L << 20;
    private static readonly string[] Exts = { ".wav", ".ogg", ".oga", ".opus" };
    public ModuleId Module => ModuleId.Audio;
    public string Name => "Audio";

    public bool CanHandle(ResourceItem item, ReadOnlySpan<byte> head) =>
        Exts.Contains(item.Extension) || WavCodec.HasSignature(head) || (OggDemux.HasSignature(head) && !item.Extension.Equals(".awc", StringComparison.OrdinalIgnoreCase));

    public PreviewContent Preview(PreviewRequest r)
    {
        var dec = AudioDecoder.Decode(StreamUtil.ReadAll(r.Content, MaxFile), r.Ct);
        return new AudioContent(dec.Audio, dec.Properties);
    }

    public IReadOnlyList<ExportFormat> ExportFormats(ResourceItem item) =>
        item.Extension == ".wav" ? Array.Empty<ExportFormat>() : new[] { new ExportFormat("wav", "WAV (PCM 16 bits)", "wav") };

    public void Export(ExportRequest r)
    {
        var dec = AudioDecoder.Decode(StreamUtil.ReadAll(r.Content, MaxFile), r.Ct);
        WavCodec.Write(dec.Audio, r.Destination);
    }
}

/// <summary>
/// Aperçu d'un fichier AWC sélectionné : description des flux d'un AWC musique (il s'ouvre ensuite comme un dossier), ou en-tête seulement
/// pour les autres types. Rien n'est décodé ici : la lecture passe par le conteneur (<see cref="Awc.AwcContainer"/>).
/// </summary>
public sealed class AwcInfoHandler : IResourceHandler
{
    public ModuleId Module => ModuleId.Audio;
    public string Name => "Audio AWC";
    public bool CanHandle(ResourceItem item, ReadOnlySpan<byte> head) => item.Extension == ".awc";

    public PreviewContent Preview(PreviewRequest r)
    {
        var head = StreamUtil.ReadHead(r.Content, 4096);
        var res = AudioInspector.Inspect(head, r.Content.Length);
        var props = res.Fields.Select(f => new PropertyEntry(f.Name, f.Value)).ToList();
        try
        {
            var awc = Awc.AwcMusicFile.Open(r.Content);
            props.Add(new("Type", "AWC musique"));
            props.Add(new("Flux", awc.Streams.Count.ToString()));
            props.Add(new("Taille de bloc", StreamUtil.FormatSize(awc.BlockSize)));
            if (awc.Markers.Count > 0) props.Add(new("Repères", awc.Markers.Count.ToString("N0")));
            foreach (var st in awc.Streams)
                props.Add(new($"Flux {st.Index}", st.IsOpus
                    ? $"0x{st.Id:X8} · Opus {st.ChannelsLabel} · {st.SampleRate} Hz · {AudioDecoder.FormatDuration(TimeSpan.FromSeconds(Math.Max(0, st.Seconds)))}"
                    : $"0x{st.Id:X8} · {st.CodecName} (non pris en charge)"));
            if (awc.Truncated) props.Add(new("Note", "Fichier tronqué : lecture partielle."));
            if (awc.Damaged) props.Add(new("Note", "En-tête de bloc incohérent : durées sous-estimées."));
            return new InfoContent("AWC musique : ouvrez-le (double-clic ou Entrée) pour lire et exporter ses flux Opus.", props);
        }
        catch (Awc.AwcNotMusicException ex)
        {
            props.Add(new("Note", ex.Message));
            return new InfoContent("AWC d'un autre type que la musique : seul l'en-tête est analysé ; l'export brut reste possible.", props);
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            props.Add(new("Note", ex.Message));
            return new InfoContent("Conteneur AWC non lisible : seul l'en-tête est analysé ; l'export brut reste possible.", props);
        }
    }

    public IReadOnlyList<ExportFormat> ExportFormats(ResourceItem item) => Array.Empty<ExportFormat>();
    public void Export(ExportRequest r) => throw new NotSupportedException("Aucune conversion disponible pour un fichier AWC entier : ouvrez-le pour exporter ses flux.");
}
