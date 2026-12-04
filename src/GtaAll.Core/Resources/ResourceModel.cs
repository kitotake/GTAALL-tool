namespace GtaAll.Core.Resources;

/// <summary>Grande famille d'une ressource : sert aux icônes, aux filtres de l'explorateur et à l'export en lot.</summary>
public enum ResourceCategory { Folder, Archive, Image, Audio, Video, Text, Data, Other, Model }

/// <summary>Type de fichier connu d'un module : extension (avec point, minuscules), libellé court et famille.</summary>
public sealed record ResourceTypeInfo(string Extension, string Label, ResourceCategory Category);

/// <summary>Une ligne d'information (nom, valeur) affichée dans le panneau « Informations ».</summary>
public sealed record PropertyEntry(string Name, string Value);

/// <summary>
/// Élément listé par un conteneur : dossier ou fichier virtuel. <see cref="Path"/> est le chemin complet dans le conteneur
/// (séparateur « / », vide = racine). <see cref="Tag"/> est réservé au fournisseur qui a créé l'élément.
/// </summary>
public sealed class ResourceItem
{
    public ResourceItem(string name, string path, bool isFolder)
    {
        Name = name; Path = path; IsFolder = isFolder;
        if (isFolder) { Category = ResourceCategory.Folder; TypeLabel = "Dossier"; }
    }

    public string Name { get; }
    public string Path { get; }
    public bool IsFolder { get; }
    /// <summary>Taille décompressée ; -1 si inconnue.</summary>
    public long Size { get; init; } = -1;
    public long PackedSize { get; init; } = -1;
    public DateTime? Modified { get; init; }
    /// <summary>Texte libre complémentaire (dimensions, format…).</summary>
    public string? Detail { get; init; }
    /// <summary>Si non null : l'élément ne peut pas être ouvert, et pourquoi.</summary>
    public string? Unavailable { get; init; }
    public object? Tag { get; init; }

    /// <summary>Renseignés par le fournisseur s'il les connaît ; sinon par <see cref="ResourceRegistry.Classify"/>.</summary>
    public ResourceCategory Category { get; set; } = ResourceCategory.Other;
    public string TypeLabel { get; set; } = "";
    public bool IsClassified { get; set; }

    public string Extension => IsFolder ? "" : System.IO.Path.GetExtension(Name).ToLowerInvariant();
    public override string ToString() => Path;
}
