using GtaAll.Core.Resources;

namespace GtaAll.Presentation;

/// <summary>Ligne de la liste de fichiers.</summary>
public sealed class ResourceItemViewModel
{
    public ResourceItemViewModel(ResourceItem item, string location = "")
    {
        Item = item; Location = location;
    }

    public ResourceItem Item { get; }
    public string Name => Item.Name;
    public bool IsFolder => Item.IsFolder;
    public ResourceCategory Category => Item.Category;
    public string TypeLabel => Item.TypeLabel;
    public long Size => Item.IsFolder ? -1 : Item.Size;
    public string SizeText => Item.IsFolder ? "" : StreamUtil.FormatSize(Item.Size);
    public string Detail => Item.Detail ?? "";
    public string ModifiedText => Item.Modified?.ToString("g") ?? "";
    /// <summary>Dossier d'origine, renseigné seulement dans les résultats d'une recherche récursive.</summary>
    public string Location { get; }
    public bool HasLocation => Location.Length > 0;
    public bool IsUnavailable => Item.Unavailable != null;
    public string? ToolTip => Item.Unavailable ?? (Location.Length > 0 ? Item.Path : null);

    /// <summary>Clé d'icône (la vue la traduit en dessin).</summary>
    public string IconKey => Item.Category switch
    {
        ResourceCategory.Folder => "folder", ResourceCategory.Archive => "archive", ResourceCategory.Image => "image",
        ResourceCategory.Audio => "audio", ResourceCategory.Video => "video", ResourceCategory.Text => "text",
        ResourceCategory.Data => "data", ResourceCategory.Model => "model", _ => "file"
    };
}
