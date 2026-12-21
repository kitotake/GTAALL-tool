using GtaAll.Archives;
using GtaAll.Core.Modules;
using GtaAll.Core.Resources;
using GtaAll.Core.Settings;
using GtaAll.Core.Sources;

namespace GtaAll.Core.Formats;

public sealed class Rpf9Module : IResourceModule
{
    private static readonly IContainerProvider[] Providers = { new Rpf9ContainerProvider() };
    public string DisplayName => "Archives RPF7 / RPF9";
    public IReadOnlyList<ResourceTypeInfo> KnownTypes { get; } = new[] { new ResourceTypeInfo(".rpf", "Archive RPF", ResourceCategory.Archive) };
    public IReadOnlyList<IContainerProvider> Containers => Providers;
    public ModuleId Id => ModuleId.Rpf9;
    public IReadOnlyCollection<string> Extensions { get; } = new[] { ".rpf" };

    public SourceClassification Classify(string path, string extension)
    {
        var b = new byte[Rpf7Header.Size];
        try
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            int n = 0;
            while (n < b.Length)
            {
                int read = s.Read(b, n, b.Length - n);
                if (read == 0) break;
                n += read;
            }
            if (n < 4) return new(SourceType.RpfOther, "RPF tronqué ou illisible : non pris en charge");
            if (Rpf9Header.HasMagic(b))
                return new(SourceType.Rpf9, "RPF9 : récupération partielle par flux zlib; noms d'origine indisponibles");
            if (Rpf7Header.HasMagic(b))
            {
                if (n < Rpf7Header.Size) return new(SourceType.RpfOther, "En-tête RPF7 tronqué.");
                var header = Rpf7Header.Parse(b, s.Length);
                return header.CanReadIndex
                    ? new(SourceType.Rpf7, "RPF7 : navigation possible")
                    : new(SourceType.RpfOther, $"Index RPF7 protégé (tag 0x{header.Encryption:X8}); aucun déchiffrement n'est tenté");
            }
            return new(SourceType.RpfOther, $"Signature RPF inconnue ({RpfSignature.Describe(b.AsSpan(0, Math.Min(n, 4)))}) : version non prise en charge");
        }
        catch (IOException) { return new(SourceType.RpfOther, "Illisible"); }
        catch (UnauthorizedAccessException) { return new(SourceType.RpfOther, "Accès refusé"); }
        catch (InvalidDataException ex) { return new(SourceType.RpfOther, $"En-tête RPF7 invalide : {ex.Message}"); }
    }

    /// <summary>L'en-tête et l'index RPF9 passent par <see cref="Rpf9Header"/> / <see cref="Rpf9Indexer"/>, pas par l'inspection générique.</summary>
    public InspectionResult? Inspect(SourceFile file) => null;
}
