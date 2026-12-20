using GtaAll.Core.Media;
using GtaAll.Core.Settings;

namespace GtaAll.Core.Resources;

/// <summary>Avancement d'une opération longue (ouverture d'archive, indexation…). <see cref="Fraction"/> : 0..1, ou null si indéterminé.</summary>
public sealed record OperationProgress(double? Fraction, string Text);

/// <summary>
/// Source de ressources navigable : dossier, archive ZIP, archive RPF, magasin de textures… Tous les accès sont en lecture seule.
/// Les implémentations doivent être utilisables depuis plusieurs threads (aperçu pendant un export, par exemple).
/// </summary>
public interface IResourceContainer : IDisposable
{
    /// <summary>Identifiant stable, utilisé comme clé de cache ; change si la source physique change (taille, date).</summary>
    string Id { get; }
    string DisplayName { get; }
    /// <summary>Dossier physique qui contient la source ; les exports n'ont pas le droit d'y écrire. Null si aucun.</summary>
    string? SourceDirectory { get; }
    /// <summary>Message à montrer à l'utilisateur (limitation, avertissement) ; null sinon.</summary>
    string? Notice { get; }
    /// <summary>Enfants directs de <paramref name="folderPath"/> (« » = racine), dossiers compris.</summary>
    IReadOnlyList<ResourceItem> GetChildren(string folderPath);
    /// <summary>Tous les fichiers (pas les dossiers) sous <paramref name="folderPath"/>, récursivement.</summary>
    IEnumerable<ResourceItem> EnumerateFiles(string folderPath, CancellationToken ct = default);
    /// <summary>Contenu décompressé. Le flux peut être sans positionnement (non seekable) ; l'appelant le ferme.</summary>
    Stream OpenRead(ResourceItem item);
}

/// <summary>Conteneur qui sait fournir le chemin physique d'un de ses éléments (dossiers du disque).</summary>
public interface IPhysicalPathSource
{
    bool TryGetPhysicalPath(ResourceItem item, out string path);
}

/// <summary>
/// Conteneur dont certains éléments sont stockés tels quels (ni compressés ni chiffrés) dans un fichier du disque :
/// ils peuvent être lus en place, sans être recopiés dans le cache.
/// </summary>
public interface IFileRangeSource
{
    bool TryGetFileRange(ResourceItem item, out string path, out long offset, out long length);
}

/// <summary>Contexte d'ouverture d'un conteneur : dossier de cache, progression, annulation.</summary>
public sealed class ContainerOpenContext
{
    public ContainerOpenContext(string cacheDirectory, IProgress<OperationProgress>? progress = null, CancellationToken ct = default)
    { CacheDirectory = cacheDirectory; Progress = progress; Ct = ct; }

    public string CacheDirectory { get; }
    public IProgress<OperationProgress>? Progress { get; }
    public CancellationToken Ct { get; }

    /// <summary>
    /// Chemin physique d'un élément : direct pour un fichier du disque, sinon copie dans le dossier de cache
    /// (un RPF imbriqué dans un ZIP, par exemple). La copie est réutilisée tant que l'élément n'a pas changé.
    /// </summary>
    public string GetPhysicalPath(IResourceContainer parent, ResourceItem item)
    {
        if (parent is IPhysicalPathSource src && src.TryGetPhysicalPath(item, out var p)) return p;
        var key = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(
            System.Text.Encoding.UTF8.GetBytes($"{parent.Id}|{item.Path}|{item.Size}")))[..16];
        var dir = System.IO.Path.Combine(CacheDirectory, "nested", key);
        var file = System.IO.Path.Combine(dir, FileNames.SanitizeSegment(item.Name));
        if (File.Exists(file) && (item.Size < 0 || new FileInfo(file).Length == item.Size)) return file;
        Directory.CreateDirectory(dir);
        Progress?.Report(new OperationProgress(null, $"Extraction de {item.Name} dans le cache…"));
        var tmp = file + ".tmp";
        using (var s = parent.OpenRead(item))
        using (var o = File.Create(tmp)) s.CopyTo(o);
        File.Move(tmp, file, true);
        return file;
    }
}

/// <summary>Sait ouvrir certains éléments comme des conteneurs (ZIP, RPF, TTPF…).</summary>
public interface IContainerProvider
{
    ModuleId Module { get; }
    bool CanOpen(ResourceItem item);
    /// <summary>Peut être long (indexation) : appelée hors du thread d'interface, avec progression et annulation.</summary>
    IResourceContainer Open(IResourceContainer parent, ResourceItem item, ContainerOpenContext context);
}

/// <summary>Format d'export proposé pour une ressource. L'identifiant « raw » est réservé à l'export du contenu tel quel.</summary>
public sealed record ExportFormat(string Id, string Label, string Extension)
{
    public const string RawId = "raw";
    public bool IsRaw => Id == RawId;
}

/// <param name="ReadSibling">Lecture d'un fichier voisin par référence relative (null si absent) ; lève <see cref="InvalidDataException"/> si la référence est dangereuse. Null quand le contexte n'en offre pas.</param>
public sealed record PreviewRequest(ResourceItem Item, Stream Content, CancellationToken Ct, Func<string, byte[]?>? ReadSibling = null);
/// <summary>
/// Fichiers voisins qu'un export peut écrire à côté du fichier principal : le .mtl d'un OBJ, par exemple. L'hôte en choisit le nom, qui suit celui
/// du fichier principal sans espace (une référence comme mtllib sépare ses noms par des espaces), sans jamais remplacer un fichier qui n'est pas le
/// sien ni un fichier réservé par le lot en cours. Ces fichiers n'existent qu'à la réussite de l'export entier : un échec ne laisse rien derrière lui.
/// </summary>
public interface IExportCompanions
{
    /// <summary>
    /// Crée le fichier voisin portant le nom du fichier principal avec <paramref name="extension"/> (« .mtl »). Retourne le flux à remplir, que
    /// l'appelant ferme avant de rendre la main ; <paramref name="fileName"/> est le nom définitif, sans dossier : celui que le fichier principal doit citer.
    /// </summary>
    Stream Create(string extension, out string fileName);
}

/// <param name="Companions">Fichiers voisins que l'export peut écrire (null quand l'hôte n'en offre pas : le format se contente alors d'un seul fichier).</param>
public sealed record ExportRequest(ResourceItem Item, Stream Content, ExportFormat Format, Stream Destination, CancellationToken Ct, Func<string, byte[]?>? ReadSibling = null,
                                   IExportCompanions? Companions = null);

/// <summary>Sait afficher (aperçu) et convertir (export) un ou plusieurs types de ressources.</summary>
public interface IResourceHandler
{
    ModuleId Module { get; }
    string Name { get; }
    /// <param name="head">Premiers octets du contenu (jusqu'à 4 Kio), pour reconnaître par signature.</param>
    bool CanHandle(ResourceItem item, ReadOnlySpan<byte> head);
    /// <summary>Appelée hors du thread d'interface. Le flux est positionnable et placé au début.</summary>
    PreviewContent Preview(PreviewRequest request);
    /// <summary>Conversions possibles en plus de l'export brut (qui est toujours proposé par l'hôte).</summary>
    IReadOnlyList<ExportFormat> ExportFormats(ResourceItem item);
    void Export(ExportRequest request);
}

/// <summary>Un module complet : reconnaissance de fichiers (<see cref="Formats.IFormatModule"/>) + conteneurs + gestionnaires.</summary>
public interface IResourceModule : Modules.IFormatModule
{
    string DisplayName => Id.ToString();
    /// <summary>Types de fichiers que ce module sait nommer et classer dans l'explorateur.</summary>
    IReadOnlyList<ResourceTypeInfo> KnownTypes { get; }
    IReadOnlyList<IContainerProvider> Containers => Array.Empty<IContainerProvider>();
    IReadOnlyList<IResourceHandler> Handlers => Array.Empty<IResourceHandler>();
}

/// <summary>Contenu d'aperçu produit par un gestionnaire. Un nouveau module peut ajouter ses propres sous-classes.</summary>
public abstract record PreviewContent(IReadOnlyList<PropertyEntry> Properties)
{
    /// <summary>Estimation de la mémoire occupée, pour le budget du cache.</summary>
    public abstract long EstimatedBytes { get; }
}

public sealed record ImageContent(RasterImage Image, IReadOnlyList<PropertyEntry> Properties) : PreviewContent(Properties)
{
    public override long EstimatedBytes => Image.ByteCount + 256;
}

public sealed record AudioContent(PcmAudio Audio, IReadOnlyList<PropertyEntry> Properties) : PreviewContent(Properties)
{
    public override long EstimatedBytes => Audio.ByteCount + 256;
}

/// <summary>Modèle 3D. <paramref name="ZUp"/> : l'axe vertical probable est Z (STL, PLY) plutôt que Y (glTF, OBJ) ; l'utilisateur peut le changer.</summary>
public sealed record ModelContent(MeshData Mesh, bool ZUp, IReadOnlyList<PropertyEntry> Properties) : PreviewContent(Properties)
{
    public override long EstimatedBytes => Mesh.ByteCount + 512;
}

public sealed record TextContent(string Text, string Syntax, bool Truncated, IReadOnlyList<PropertyEntry> Properties) : PreviewContent(Properties)
{
    public override long EstimatedBytes => (long)Text.Length * 2 + 256;
}

public sealed record HexContent(byte[] Data, long TotalLength, IReadOnlyList<PropertyEntry> Properties) : PreviewContent(Properties)
{
    public override long EstimatedBytes => Data.Length + 256;
}

/// <summary>Aucun aperçu visuel : un message (format non géré, élément indisponible) et des informations.</summary>
public sealed record InfoContent(string Message, IReadOnlyList<PropertyEntry> Properties, bool IsError = false) : PreviewContent(Properties)
{
    public override long EstimatedBytes => 512;
}
