using GtaAll.Core.Modules;
using GtaAll.Core.Resources;
using GtaAll.Core.Settings;
using GtaAll.Core.Sources;
using GtaAll.Textures.Containers;

namespace GtaAll.Core.Formats;

/// <summary>Magasins de textures TTPF/RDS5. Les fichiers .dds appartiennent au module Images.</summary>
public sealed class TtpfModule : IResourceModule
{
    private static readonly IContainerProvider[] Providers = { new TtpfContainerProvider() };
    public ModuleId Id => ModuleId.Ttpf;
    public string DisplayName => "Textures TTPF";
    public IReadOnlyCollection<string> Extensions { get; } = new[] { ".ttpf" };
    public IReadOnlyList<ResourceTypeInfo> KnownTypes { get; } = new[] { new ResourceTypeInfo(".ttpf", "Magasin TTPF", ResourceCategory.Archive) };
    public IReadOnlyList<IContainerProvider> Containers => Providers;
    public SourceClassification Classify(string path, string extension) => new(SourceType.Ttpf, "TTPF : s'ouvre comme un dossier de textures (aperçu et export DDS/PNG)");
    public InspectionResult? Inspect(SourceFile file) => TtpfInspector.Inspect(file.Path, file.Size);
}
