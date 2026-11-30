using GtaAll.Core.Modules;
using GtaAll.Core.Resources;
using GtaAll.Core.Settings;
using GtaAll.Core.Sources;

namespace GtaAll.Core.Formats;

/// <summary>Vidéo Bink (.bik, .bk2) : en-tête analysé, pas de lecture. L'export brut reste disponible.</summary>
public sealed class VideoModule : IResourceModule
{
    private static readonly IResourceHandler[] HandlerList = { new VideoInfoHandler() };
    public ModuleId Id => ModuleId.Video;
    public string DisplayName => "Vidéo";
    public IReadOnlyCollection<string> Extensions { get; } = new[] { ".bik", ".bk2" };
    public IReadOnlyList<ResourceTypeInfo> KnownTypes { get; } = new[]
    {
        new ResourceTypeInfo(".bik", "Vidéo Bink", ResourceCategory.Video), new ResourceTypeInfo(".bk2", "Vidéo Bink 2", ResourceCategory.Video)
    };
    public IReadOnlyList<IResourceHandler> Handlers => HandlerList;
    public SourceClassification Classify(string path, string extension) => new(SourceType.Video, "Vidéo : inspection de l'en-tête disponible (pas de lecture)");
    public InspectionResult? Inspect(SourceFile file)
    {
        var head = ByteReader.Head(file.Path, 4096);
        if (BinkInspector.IsBink(head)) return BinkInspector.Inspect(head, file.Size);
        return new(new[] { new HeaderField(0, Math.Min(4, head.Length), "premiers octets", Convert.ToHexString(head.AsSpan(0, Math.Min(4, head.Length))), Confidence.Unknown) },
                   new[] { "Vidéo non Bink : non analysée." });
    }
}

/// <summary>Affiche l'en-tête d'une vidéo Bink (format, dimensions, images, durée si lisibles). Aucune lecture vidéo.</summary>
public sealed class VideoInfoHandler : IResourceHandler
{
    public ModuleId Module => ModuleId.Video;
    public string Name => "Vidéo (en-tête)";
    public bool CanHandle(ResourceItem item, ReadOnlySpan<byte> head) => item.Extension is ".bik" or ".bk2";

    public PreviewContent Preview(PreviewRequest r)
    {
        var head = StreamUtil.ReadHead(r.Content, 4096);
        if (!BinkInspector.IsBink(head))
            return new InfoContent("Vidéo non Bink : non analysée.", new[] { new PropertyEntry("Taille", StreamUtil.FormatSize(r.Content.Length)) });
        var res = BinkInspector.Inspect(head, r.Content.Length);
        var props = res.Fields.Select(f => new PropertyEntry(f.Name, f.Value)).ToList();
        props.AddRange(res.Notes.Select(n => new PropertyEntry("Note", n)));
        return new InfoContent("Vidéo Bink : la lecture n'est pas disponible dans cette version. L'en-tête est analysé ; l'export brut reste possible.", props);
    }

    public IReadOnlyList<ExportFormat> ExportFormats(ResourceItem item) => Array.Empty<ExportFormat>();
    public void Export(ExportRequest r) => throw new NotSupportedException("Aucune conversion disponible pour les vidéos.");
}
