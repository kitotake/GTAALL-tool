using System.Collections.ObjectModel;
using GtaAll.Core.Resources;

namespace GtaAll.Presentation;

public enum NodeKind
{
    /// <summary>Dossier du disque ouvert comme racine.</summary>
    FolderRoot,
    /// <summary>Archive ou magasin (ZIP, RPF, TTPF…), ouvert à la demande.</summary>
    Archive,
    /// <summary>Dossier à l'intérieur d'un conteneur.</summary>
    Folder,
    /// <summary>Ligne factice qui fait apparaître la flèche d'expansion avant le chargement.</summary>
    Placeholder
}

/// <summary>Nœud de l'arbre de navigation. Les enfants sont chargés à l'expansion.</summary>
public sealed class NavigationNode : ObservableObject
{
    private readonly ExplorerViewModel? _owner;
    private bool _isExpanded, _isSelected, _isLoading;
    private string? _error;
    private IResourceContainer? _container;

    internal NavigationNode(ExplorerViewModel? owner, NavigationNode? parent, string name, NodeKind kind, string folderPath, ResourceItem? sourceItem = null)
    {
        _owner = owner; Parent = parent; Name = name; Kind = kind; FolderPath = folderPath; SourceItem = sourceItem;
        if (kind != NodeKind.Placeholder) Children.Add(Placeholder());
    }

    internal static NavigationNode Placeholder() => new(null, null, "…", NodeKind.Placeholder, "");

    public string Name { get; }
    public NodeKind Kind { get; }
    /// <summary>Chemin du dossier dans le conteneur (« » = racine du conteneur).</summary>
    public string FolderPath { get; }
    public NavigationNode? Parent { get; }
    /// <summary>Pour une archive : l'élément qui la représente dans le conteneur parent.</summary>
    public ResourceItem? SourceItem { get; }
    public ObservableCollection<NavigationNode> Children { get; } = new();
    internal bool ChildrenLoaded { get; set; }
    /// <summary>Chargement des enfants en cours : partagé par tous ceux qui l'attendent (expansion, double-clic…).</summary>
    internal Task? ChildrenTask { get; set; }
    /// <summary>Ouverture en cours de cette archive : partagée par l'arbre et la liste, jamais lancée deux fois.</summary>
    internal Task<IResourceContainer?>? OpenTask { get; set; }
    /// <summary>Conteneur dans lequel s'ouvre une archive racine ouverte directement depuis un fichier (aucun parent dans l'arbre).</summary>
    internal IResourceContainer? ParentContainerOverride { get; set; }
    /// <summary>Conteneurs à fermer avec ce nœud racine.</summary>
    internal List<IDisposable> Owned { get; } = new();

    public bool IsPlaceholder => Kind == NodeKind.Placeholder;
    /// <summary>Racine de l'arbre (dossier ou archive ouvert directement) : peut être fermée.</summary>
    public bool IsRoot => Parent == null && Kind != NodeKind.Placeholder;
    public string IconKey => Kind switch { NodeKind.Archive => "archive", NodeKind.Placeholder => "file", _ => "folder" };

    /// <summary>Racine du conteneur auquel appartient ce nœud (lui-même pour une archive ou un dossier racine).</summary>
    public NavigationNode ContainerRoot => Kind == NodeKind.Folder ? Parent!.ContainerRoot : this;

    /// <summary>Conteneur dont dépend ce nœud ; null tant qu'une archive n'est pas ouverte.</summary>
    public IResourceContainer? Container => Kind == NodeKind.Folder ? Parent!.Container : _container;
    internal void SetContainer(IResourceContainer c) { _container = c; Raise(nameof(Container)); }

    public bool IsLoading { get => _isLoading; internal set => Set(ref _isLoading, value); }
    public string? Error { get => _error; internal set => Set(ref _error, value); }

    public bool IsExpanded
    {
        get => _isExpanded;
        set { if (Set(ref _isExpanded, value) && value) _owner?.NodeExpanded(this); }
    }

    /// <summary>Sélectionne ce nœud en forçant la notification, même si l'indicateur était resté vrai (état obsolète).</summary>
    internal void Select() { if (_isSelected) { _isSelected = false; Raise(nameof(IsSelected)); } IsSelected = true; }
    internal void Deselect() { if (_isSelected) { _isSelected = false; Raise(nameof(IsSelected)); } }

    public bool IsSelected
    {
        get => _isSelected;
        set { if (Set(ref _isSelected, value) && value) _owner?.NodeSelected(this); }
    }

    /// <summary>Chemin lisible : « Dossier › archive.zip › sous-dossier ».</summary>
    public string DisplayPath
    {
        get
        {
            var parts = new List<string>();
            for (var n = this; n != null; n = n.Parent) parts.Add(n.Name);
            parts.Reverse();
            return string.Join("  ›  ", parts);
        }
    }

    public IEnumerable<NavigationNode> Ancestors()
    {
        var chain = new List<NavigationNode>();
        for (var n = this; n != null; n = n.Parent) chain.Add(n);
        chain.Reverse();
        return chain;
    }

    public override string ToString() => Name;
}
