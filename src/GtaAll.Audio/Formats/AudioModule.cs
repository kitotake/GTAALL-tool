using GtaAll.Audio;
using GtaAll.Audio.Awc;
using GtaAll.Core.Modules;
using GtaAll.Core.Resources;
using GtaAll.Core.Settings;
using GtaAll.Core.Sources;

namespace GtaAll.Core.Formats;

/// <summary>Audio : lecture et export WAV de WAV, OGG (Vorbis) et Opus. Les AWC « musique » s'ouvrent comme un dossier de flux Opus ; les autres types d'AWC sont reconnus par leur en-tête seulement.</summary>
public sealed class AudioModule : IResourceModule
{
    private static readonly IResourceHandler[] HandlerList = { new AudioHandler(), new AwcInfoHandler() };
    private static readonly IContainerProvider[] ContainerList = { new AwcContainerProvider() };
    public ModuleId Id => ModuleId.Audio;
    public string DisplayName => "Audio";
    public IReadOnlyCollection<string> Extensions { get; } = new[] { ".awc", ".wav", ".ogg", ".oga", ".opus" };
    public IReadOnlyList<ResourceTypeInfo> KnownTypes { get; } = new[]
    {
        new ResourceTypeInfo(".wav", "WAV", ResourceCategory.Audio), new ResourceTypeInfo(".ogg", "OGG", ResourceCategory.Audio),
        new ResourceTypeInfo(".oga", "OGG", ResourceCategory.Audio), new ResourceTypeInfo(".opus", "Opus", ResourceCategory.Audio),
        new ResourceTypeInfo(".awc", "AWC", ResourceCategory.Audio)
    };
    public IReadOnlyList<IResourceHandler> Handlers => HandlerList;
    public IReadOnlyList<IContainerProvider> Containers => ContainerList;
    public SourceClassification Classify(string path, string extension) => new(SourceType.Audio,
        extension == ".awc" ? "Audio AWC : s'ouvre comme un dossier s'il est de type musique (flux Opus) ; sinon en-tête seulement" : "Audio : lecture et export WAV");
    public InspectionResult? Inspect(SourceFile file) => AudioInspector.Inspect(ByteReader.Head(file.Path, 4096), file.Size);
}
