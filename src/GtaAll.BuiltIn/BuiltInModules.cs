using GtaAll.Core.Formats;
using GtaAll.Core.Modules;
using GtaAll.Core.Resources;
using GtaAll.Archives;
using GtaAll.Images;
using GtaAll.Models;

namespace GtaAll.BuiltIn;

/// <summary>
/// Racine de composition : la seule liste des modules livrés avec le logiciel.
/// Pour ajouter un module : créer son projet (il implémente <see cref="IResourceModule"/>), le référencer ici, ajouter une ligne dans <see cref="Create"/>.
/// </summary>
public static class BuiltInModules
{
    public static IReadOnlyList<IResourceModule> Create(IEnumerable<IExtraImageDecoder>? extraImageDecoders = null) => new IResourceModule[]
    {
        new ImagesModule(extraImageDecoders),
        new ModelsModule(),
        new Rpf9Module(),
        new ZipModule(),
        new TtpfModule(),
        new AudioModule(),
        new VideoModule(),
        new StructuredDataModule(),
    };

    /// <summary>Enregistre tous les modules dans le registre de ressources et dans le registre de reconnaissance de fichiers.</summary>
    public static void RegisterAll(ResourceRegistry registry, ModuleRegistry? formats = null, IEnumerable<IExtraImageDecoder>? extraImageDecoders = null)
    {
        foreach (var m in Create(extraImageDecoders))
        {
            registry.Register(m);
            formats?.Register(m);
        }
    }
}
