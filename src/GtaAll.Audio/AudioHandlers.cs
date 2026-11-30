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

/// <summary>Les conteneurs AWC ne sont pas décodés : on montre ce que l'en-tête révèle, sans rien inventer.</summary>
public sealed class AwcInfoHandler : IResourceHandler
{
    public ModuleId Module => ModuleId.Audio;
    public string Name => "Audio AWC (en-tête)";
    public bool CanHandle(ResourceItem item, ReadOnlySpan<byte> head) => item.Extension == ".awc";

    public PreviewContent Preview(PreviewRequest r)
    {
        var head = StreamUtil.ReadHead(r.Content, 4096);
        var res = AudioInspector.Inspect(head, r.Content.Length);
        var props = res.Fields.Select(f => new PropertyEntry(f.Name, f.Value)).ToList();
        props.AddRange(res.Notes.Select(n => new PropertyEntry("Note", n)));
        return new InfoContent("Conteneur AWC : les flux ne sont pas décodés dans cette version. Seul l'en-tête est analysé ; l'export brut reste possible.", props);
    }

    public IReadOnlyList<ExportFormat> ExportFormats(ResourceItem item) => Array.Empty<ExportFormat>();
    public void Export(ExportRequest r) => throw new NotSupportedException("Aucune conversion disponible pour AWC.");
}
