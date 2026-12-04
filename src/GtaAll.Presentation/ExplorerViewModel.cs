using System.Collections.ObjectModel;
using GtaAll.Core.Logging;
using GtaAll.Core.Resources;

namespace GtaAll.Presentation;

/// <summary>Filtre par famille de fichiers.</summary>
public sealed record FilterOption(string Label, Func<ResourceCategory, bool> Accepts)
{
    public static readonly FilterOption All = new("Tout", _ => true);
    public static IReadOnlyList<FilterOption> Defaults { get; } = new[]
    {
        All,
        new FilterOption("Images", c => c == ResourceCategory.Image),
        new FilterOption("Audio", c => c == ResourceCategory.Audio),
        new FilterOption("3D", c => c == ResourceCategory.Model),
        new FilterOption("Archives", c => c == ResourceCategory.Archive),
        new FilterOption("Texte et données", c => c is ResourceCategory.Text or ResourceCategory.Data),
        new FilterOption("Vidéo", c => c == ResourceCategory.Video),
        new FilterOption("Autres", c => c == ResourceCategory.Other)
    };
}

/// <summary>
/// Explorateur : arbre de navigation (dossiers et archives ouvertes comme des dossiers), liste filtrable et triable,
/// recherche récursive, historique. Tout accès disque ou archive se fait hors du thread d'interface.
/// </summary>
public sealed class ExplorerViewModel : ObservableObject, IDisposable
{
    private const int MaxRecursiveResults = 20_000;
    private readonly ViewerServices _s;
    private readonly Stack<NavigationNode> _back = new();
    private readonly Stack<NavigationNode> _forward = new();
    private bool _navigatingHistory;

    private NavigationNode? _current;
    private List<ResourceItemViewModel> _all = new();
    private IReadOnlyList<ResourceItemViewModel> _items = Array.Empty<ResourceItemViewModel>();
    private IReadOnlyList<ResourceItemViewModel> _selected = Array.Empty<ResourceItemViewModel>();
    private string _searchText = "";
    private bool _searchSubfolders;
    private FilterOption _filter = FilterOption.All;
    private string _sortKey = "Name";
    private bool _sortDescending;
    private string? _notice, _error, _summary = "";
    private bool _isBusy, _isListLoading;
    private double? _busyFraction;
    private string _busyText = "";
    private CancellationTokenSource? _busyCts, _listCts;
    private int _searchVersion, _listVersion;
    private string? _pendingSelectName;

    public ExplorerViewModel(ViewerServices services)
    {
        _s = services;
        GoUpCommand = new RelayCommand(GoUp, () => Current?.Parent != null);
        GoBackCommand = new RelayCommand(GoBack, () => _back.Count > 0);
        GoForwardCommand = new RelayCommand(GoForward, () => _forward.Count > 0);
        RefreshCommand = new RelayCommand(() => _ = RefreshAsync(), () => Current != null);
        CancelBusyCommand = new RelayCommand(() => _busyCts?.Cancel(), () => IsBusy);
        OpenItemCommand = new RelayCommand(p => { if (p is ResourceItemViewModel vm) _ = OpenItemAsync(vm); });
        CloseRootCommand = new RelayCommand(p => { if (p is NavigationNode n) CloseRoot(n); });
    }

    // ---- état observable ---------------------------------------------------------------------

    public ObservableCollection<NavigationNode> Roots { get; } = new();
    public IReadOnlyList<FilterOption> Filters => FilterOption.Defaults;

    public NavigationNode? Current { get => _current; private set { if (Set(ref _current, value)) { Raise(nameof(CurrentPath)); Raise(nameof(HasLocation)); Raise(nameof(ScanRootPath)); UpdateNavCommands(); } } }
    public string CurrentPath => Current?.DisplayPath ?? "";
    public string? ScanRootPath =>
        Current?.Ancestors().FirstOrDefault(node => node.Kind == NodeKind.FolderRoot)?.Container is FolderContainer folder
            ? folder.RootPath
            : null;
    public bool HasLocation => Current != null;
    public IReadOnlyList<ResourceItemViewModel> Items { get => _items; private set => Set(ref _items, value); }
    public IReadOnlyList<ResourceItemViewModel> SelectedItems => _selected;
    public string? Notice { get => _notice; private set { if (Set(ref _notice, value)) Raise(nameof(HasNotice)); } }
    public bool HasNotice => !string.IsNullOrEmpty(_notice);
    public string? Error { get => _error; private set { if (Set(ref _error, value)) Raise(nameof(HasError)); } }
    public bool HasError => !string.IsNullOrEmpty(_error);
    public string Summary { get => _summary ?? ""; private set => Set(ref _summary, value); }
    public bool IsBusy { get => _isBusy; private set { if (Set(ref _isBusy, value)) ((RelayCommand)CancelBusyCommand).RaiseCanExecuteChanged(); } }
    public double? BusyFraction { get => _busyFraction; private set => Set(ref _busyFraction, value); }
    public string BusyText { get => _busyText; private set => Set(ref _busyText, value); }
    /// <summary>Vrai tant que la liste du dossier courant est en cours de chargement (la liste affichée peut alors être obsolète).</summary>
    public bool IsListLoading { get => _isListLoading; private set { if (Set(ref _isListLoading, value)) Raise(nameof(IsEmpty)); } }
    public bool IsEmpty => Current != null && !IsBusy && !IsListLoading && _items.Count == 0 && !HasError;

    public string SearchText
    {
        get => _searchText;
        set { if (Set(ref _searchText, value)) _ = ScheduleApplyAsync(); }
    }

    public bool SearchSubfolders
    {
        get => _searchSubfolders;
        set { if (Set(ref _searchSubfolders, value) && IsFiltering) _ = ScheduleApplyAsync(); }
    }

    public FilterOption SelectedFilter
    {
        get => _filter;
        set
        {
            if (!Set(ref _filter, value ?? FilterOption.All)) return;
            Raise(nameof(EmptyMessage));
            _ = ScheduleApplyAsync(0);
        }
    }

    public string SortKey => _sortKey;
    public bool SortDescending => _sortDescending;
    public bool IsFiltering => SearchText.Trim().Length > 0 || !ReferenceEquals(SelectedFilter, FilterOption.All);
    public string EmptyMessage => SelectedFilter.Label == "3D"
        ? "Aucun modèle pris en charge ici. Seuls OBJ, STL, PLY, glTF et GLB sont lus ; les formats propriétaires GTA ne le sont pas."
        : "Rien à afficher ici (dossier vide ou aucun résultat pour ce filtre).";

    public System.Windows.Input.ICommand GoUpCommand { get; }
    public System.Windows.Input.ICommand GoBackCommand { get; }
    public System.Windows.Input.ICommand GoForwardCommand { get; }
    public System.Windows.Input.ICommand RefreshCommand { get; }
    public System.Windows.Input.ICommand CancelBusyCommand { get; }
    public System.Windows.Input.ICommand OpenItemCommand { get; }
    public System.Windows.Input.ICommand CloseRootCommand { get; }

    public event EventHandler? SelectionChanged;

    /// <summary>Conteneur du dossier affiché (null tant que rien n'est ouvert).</summary>
    public IResourceContainer? CurrentContainer => Current?.Container;

    // ---- ouverture ---------------------------------------------------------------------------

    /// <summary>Ouvre un dossier (racine de l'arbre) ou un fichier : archive ouvrable → racine ; autre fichier → son dossier, fichier sélectionné.</summary>
    public async Task OpenPathAsync(string path)
    {
        try
        {
            path = Path.GetFullPath(path);
            if (Directory.Exists(path)) { SelectRoot(AddFolderRoot(path)); _s.RememberPath(path); return; }
            if (!File.Exists(path)) { Error = $"Introuvable : {path}"; return; }

            var dir = Path.GetDirectoryName(path)!;
            var fi = new FileInfo(path);
            var item = new ResourceItem(fi.Name, fi.Name, false) { Size = fi.Length, Modified = fi.LastWriteTime };
            _s.Registry.Classify(item);
            if (_s.Registry.CanOpenAsContainer(item))
            {
                var existing = Roots.FirstOrDefault(r => r.Kind == NodeKind.Archive && r.SourceItem?.Name == fi.Name && r.ParentContainerOverride is FolderContainer fc && string.Equals(fc.RootPath, dir, StringComparison.OrdinalIgnoreCase));
                if (existing == null)
                {
                    var parent = new FolderContainer(dir);
                    existing = new NavigationNode(this, null, fi.Name, NodeKind.Archive, "", item) { ParentContainerOverride = parent };
                    existing.Owned.Add(parent);
                    Roots.Add(existing);
                }
                _s.RememberPath(path);
                SelectRoot(existing);
                return;
            }
            // fichier ordinaire : on ouvre son dossier et on le sélectionne dans la liste
            _pendingSelectName = fi.Name;
            SelectRoot(AddFolderRoot(dir));
            _s.RememberPath(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Log.Warn("explorateur", $"ouverture de {path}", ex);
            Error = ex.Message;
        }
        await Task.CompletedTask;
    }

    private NavigationNode AddFolderRoot(string dir)
    {
        var existing = Roots.FirstOrDefault(r => r.Kind == NodeKind.FolderRoot && r.Container is FolderContainer fc && string.Equals(fc.RootPath, dir, StringComparison.OrdinalIgnoreCase));
        if (existing != null) return existing;
        var container = new FolderContainer(dir);
        var name = container.DisplayName;
        var node = new NavigationNode(this, null, name, NodeKind.FolderRoot, "");
        node.SetContainer(container); node.Owned.Add(container);
        Roots.Add(node);
        return node;
    }

    private void SelectRoot(NavigationNode node)
    {
        node.Select();
        node.IsExpanded = true;
    }

    public void CloseRoot(NavigationNode root)
    {
        if (!Roots.Contains(root)) return;
        bool wasInside = Current != null && Current.Ancestors().Contains(root);
        Roots.Remove(root);
        foreach (var d in root.Owned) d.Dispose();
        DisposeOpenedContainers(root);
        _back.Clear(); _forward.Clear();
        if (wasInside)
        {
            Current = null; _all = new(); Items = Array.Empty<ResourceItemViewModel>(); Notice = null; Error = null; Summary = "";
            SetSelection(Array.Empty<ResourceItemViewModel>());
            Raise(nameof(CurrentContainer)); Raise(nameof(IsEmpty));
            if (Roots.Count > 0) SelectRoot(Roots[^1]);
        }
        UpdateNavCommands();
    }

    private static void DisposeOpenedContainers(NavigationNode n)
    {
        foreach (var c in n.Children) if (!c.IsPlaceholder) DisposeOpenedContainers(c);
        if (n.Kind == NodeKind.Archive && n.Container != null) n.Container.Dispose();
    }

    // ---- événements de l'arbre ---------------------------------------------------------------

    internal void NodeExpanded(NavigationNode node) { _ = EnsureChildrenAsync(node); }

    internal void NodeSelected(NavigationNode node)
    {
        if (node.IsPlaceholder) return;
        var previous = _current;
        if (previous != null && !_navigatingHistory && !ReferenceEquals(previous, node)) { _back.Push(previous); _forward.Clear(); }
        if (previous != null && !ReferenceEquals(previous, node)) previous.Deselect();   // le ViewModel ne dépend pas de la vue pour désélectionner
        Current = node;
        _ = LoadCurrentAsync(node);
    }

    // ---- chargement de l'arbre ---------------------------------------------------------------

    /// <summary>Ouvre l'archive d'un nœud si nécessaire. Retourne le conteneur ou null (erreur affichée, annulation). Une ouverture en cours est partagée.</summary>
    private Task<IResourceContainer?> EnsureContainerAsync(NavigationNode node)
    {
        var root = node.ContainerRoot;
        if (root.Container != null) return Task.FromResult<IResourceContainer?>(root.Container);
        if (root.OpenTask is { IsCompleted: false } running) return running;
        return root.OpenTask = OpenRootAsync(root);
    }

    private async Task<IResourceContainer?> OpenRootAsync(NavigationNode root)
    {
        if (root.Kind != NodeKind.Archive || root.SourceItem == null) return null;
        var parentContainer = root.ParentContainerOverride ?? root.Parent?.Container;
        if (parentContainer == null) { root.Error = "Conteneur parent indisponible."; return null; }
        var provider = _s.Registry.FindContainerProvider(root.SourceItem);
        if (provider == null) { root.Error = "Aucun module n'ouvre ce type de fichier."; Error = root.Error; return null; }

        var cts = BeginBusy($"Ouverture de {root.Name}…");
        root.IsLoading = true; root.Error = null;
        try
        {
            var progress = new Progress<OperationProgress>(p => { BusyText = p.Text; BusyFraction = p.Fraction; });
            var ctx = new ContainerOpenContext(_s.CacheDirectory(), progress, cts.Token);
            var item = root.SourceItem;
            var container = await Task.Run(() => provider.Open(parentContainer, item, ctx), cts.Token);
            root.SetContainer(container);
            Error = null;
            return container;
        }
        catch (OperationCanceledException) { root.Error = "Ouverture annulée."; Error = root.Error; return null; }
        catch (Exception ex)
        {
            Log.Warn("explorateur", $"ouverture de {root.Name}", ex);
            root.Error = ex.Message; Error = $"{root.Name} : {ex.Message}";
            return null;
        }
        finally { root.IsLoading = false; EndBusy(cts); }
    }

    /// <summary>Charge les enfants d'un nœud. Un chargement déjà en cours est attendu, jamais relancé ni considéré comme terminé trop tôt.</summary>
    internal Task EnsureChildrenAsync(NavigationNode node)
    {
        if (node.IsPlaceholder || node.ChildrenLoaded) return Task.CompletedTask;
        if (node.ChildrenTask is { IsCompleted: false } running) return running;
        return node.ChildrenTask = LoadChildrenAsync(node);
    }

    private async Task LoadChildrenAsync(NavigationNode node)
    {
        node.IsLoading = true;
        try
        {
            var container = await EnsureContainerAsync(node);
            if (container == null) { node.Children.Clear(); return; }
            var folderPath = node.FolderPath;
            var reg = _s.Registry;
            var found = await Task.Run(() =>
            {
                var kids = container.GetChildren(folderPath);
                var res = new List<(ResourceItem Item, bool Folder)>();
                foreach (var k in kids)
                {
                    if (k.IsFolder) { res.Add((k, true)); continue; }
                    reg.Classify(k);
                    if (k.Category == ResourceCategory.Archive && reg.CanOpenAsContainer(k)) res.Add((k, false));
                }
                return res.OrderBy(r => r.Folder ? 0 : 1).ThenBy(r => r.Item.Name, NaturalComparer.Instance).ToList();
            });
            node.Children.Clear();
            foreach (var (item, folder) in found)
                node.Children.Add(new NavigationNode(this, node, item.Name, folder ? NodeKind.Folder : NodeKind.Archive, folder ? item.Path : "", folder ? null : item));
            node.ChildrenLoaded = true;   // seulement en cas de succès : un échec permet de réessayer
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Warn("explorateur", $"lecture de {node.Name}", ex);
            node.Children.Clear(); node.Error = ex.Message;
            Error = ex.Message;
        }
        finally { node.IsLoading = false; }
    }

    private async Task<NavigationNode?> FindChildAsync(NavigationNode parent, Func<NavigationNode, bool> match)
    {
        await EnsureChildrenAsync(parent);
        return parent.Children.FirstOrDefault(c => !c.IsPlaceholder && match(c));
    }

    // ---- liste -------------------------------------------------------------------------------

    private async Task LoadCurrentAsync(NavigationNode node)
    {
        _listCts?.Cancel();
        var cts = _listCts = new CancellationTokenSource();
        int version = ++_listVersion;
        Error = null;
        IsListLoading = true;
        // archive pas encore ouverte : on retire la liste précédente, pour qu'on ne puisse pas agir sur des éléments périmés
        if (node.Container == null) { _all = new(); Items = Array.Empty<ResourceItemViewModel>(); SetSelection(Array.Empty<ResourceItemViewModel>()); }
        try
        {
            var container = await EnsureContainerAsync(node);
            if (version != _listVersion) return;
            if (container == null)
            {
                _all = new(); Items = Array.Empty<ResourceItemViewModel>(); Notice = null; Summary = ""; Raise(nameof(CurrentContainer)); Raise(nameof(IsEmpty));
                return;
            }
            var path = node.FolderPath; var reg = _s.Registry;
            var items = await Task.Run(() => { var l = container.GetChildren(path); reg.Classify(l); return l; }, cts.Token);
            if (version != _listVersion) return;
            _all = items.Select(i => new ResourceItemViewModel(i)).ToList();
            Notice = container.Notice;
            Raise(nameof(CurrentContainer));
            SetSelection(Array.Empty<ResourceItemViewModel>());
            await ApplyViewAsync(version);
            if (_pendingSelectName != null)
            {
                var vm = _items.FirstOrDefault(i => i.Name.Equals(_pendingSelectName, StringComparison.OrdinalIgnoreCase));
                _pendingSelectName = null;
                if (vm != null) SetSelection(new[] { vm });
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Warn("explorateur", $"liste de {node.Name}", ex);
            Error = ex.Message; _all = new(); Items = Array.Empty<ResourceItemViewModel>();
        }
        finally { if (version == _listVersion) IsListLoading = false; }
        Raise(nameof(IsEmpty));
    }

    public Task RefreshAsync() => Current == null ? Task.CompletedTask : LoadCurrentAsync(Current);

    private async Task ScheduleApplyAsync(int delayMs = 180)
    {
        int v = ++_searchVersion;
        if (delayMs > 0) await Task.Delay(delayMs);
        if (v != _searchVersion) return;
        await ApplyViewAsync(_listVersion);
    }

    /// <summary>Applique filtre, recherche et tri à la liste courante (ou lance la recherche récursive).</summary>
    private async Task ApplyViewAsync(int listVersion)
    {
        var node = Current;
        var terms = SearchText.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var filter = SelectedFilter;
        bool Match(ResourceItemViewModel v)
        {
            if (!filter.Accepts(v.Category)) return false;
            if (terms.Length == 0) return true;
            return terms.All(t => v.Name.Contains(t, StringComparison.OrdinalIgnoreCase)
                               || v.TypeLabel.Contains(t, StringComparison.OrdinalIgnoreCase)
                               || v.Detail.Contains(t, StringComparison.OrdinalIgnoreCase));
        }

        List<ResourceItemViewModel> result;
        if (SearchSubfolders && IsFiltering && node?.Container is { } container)
        {
            var cts = _listCts ??= new CancellationTokenSource();
            var folderPath = node.FolderPath; var reg = _s.Registry; bool truncated = false;
            var cur = BeginBusy("Recherche dans les sous-dossiers…");
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cts.Token, cur.Token);
                result = await Task.Run(() =>
                {
                    var res = new List<ResourceItemViewModel>();
                    foreach (var item in container.EnumerateFiles(folderPath, linked.Token))
                    {
                        reg.Classify(item);
                        var rel = item.Path.Length > folderPath.Length && folderPath.Length > 0 ? item.Path[(folderPath.Length + 1)..] : item.Path;
                        var slash = rel.LastIndexOf('/');
                        var vm = new ResourceItemViewModel(item, slash >= 0 ? rel[..slash] : "");
                        if (!Match(vm)) continue;
                        res.Add(vm);
                        if (res.Count >= MaxRecursiveResults) { truncated = true; break; }
                    }
                    return res;
                }, linked.Token);
            }
            catch (OperationCanceledException) { return; }
            finally { EndBusy(cur); }
            if (listVersion != _listVersion) return;
            Notice = truncated ? $"Seuls les {MaxRecursiveResults:N0} premiers résultats sont affichés : affinez la recherche." : container.Notice;
        }
        else
        {
            result = _all.Where(v => v.IsFolder || Match(v)).ToList();
            if (listVersion == _listVersion) Notice = node?.Container?.Notice;
        }

        result.Sort(Comparer);
        Items = result;
        UpdateSummary();
        Raise(nameof(IsFiltering)); Raise(nameof(IsEmpty));
    }

    // ---- tri ---------------------------------------------------------------------------------

    private int Comparer(ResourceItemViewModel a, ResourceItemViewModel b)
    {
        if (a.IsFolder != b.IsFolder) return a.IsFolder ? -1 : 1;   // dossiers toujours en tête
        int c = _sortKey switch
        {
            "Type" => string.Compare(a.TypeLabel, b.TypeLabel, StringComparison.OrdinalIgnoreCase),
            "Size" => a.Size.CompareTo(b.Size),
            "Modified" => Nullable.Compare(a.Item.Modified, b.Item.Modified),
            _ => NaturalComparer.Instance.Compare(a.Name, b.Name)
        };
        if (c == 0 && _sortKey != "Name") c = NaturalComparer.Instance.Compare(a.Name, b.Name);
        return _sortDescending ? -c : c;
    }

    /// <summary>Trie par colonne (« Name », « Type », « Size », « Modified ») ; un second appel sur la même colonne inverse l'ordre.</summary>
    public void SortBy(string key)
    {
        if (_sortKey == key) _sortDescending = !_sortDescending; else { _sortKey = key; _sortDescending = false; }
        Raise(nameof(SortKey)); Raise(nameof(SortDescending));
        var sorted = _items.ToList(); sorted.Sort(Comparer);
        Items = sorted;
    }

    // ---- sélection ---------------------------------------------------------------------------

    public void SetSelection(IReadOnlyList<ResourceItemViewModel> selected)
    {
        _selected = selected;
        UpdateSummary();
        Raise(nameof(SelectedItems));
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateSummary()
    {
        int files = _items.Count(i => !i.IsFolder), folders = _items.Count - files;
        var s = $"{_items.Count:N0} élément(s)";
        if (folders > 0 && files > 0) s += $" ({folders:N0} dossier(s), {files:N0} fichier(s))";
        if (_selected.Count > 0)
        {
            long total = _selected.Where(i => !i.IsFolder && i.Size >= 0).Sum(i => i.Size);
            s += $" · {_selected.Count:N0} sélectionné(s)" + (total > 0 ? $" ({StreamUtil.FormatSize(total)})" : "");
        }
        Summary = s;
    }

    // ---- navigation --------------------------------------------------------------------------

    public async Task OpenItemAsync(ResourceItemViewModel vm)
    {
        var node = Current; if (node == null) return;
        var item = vm.Item;
        // chemin relatif à la racine du dossier courant (les résultats récursifs peuvent venir de sous-dossiers)
        var rel = node.FolderPath.Length > 0 && item.Path.StartsWith(node.FolderPath + "/", StringComparison.Ordinal) ? item.Path[(node.FolderPath.Length + 1)..] : item.Path;
        var segments = rel.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0) return;

        var target = node;
        int walk = item.IsFolder || item.Category == ResourceCategory.Archive ? segments.Length : segments.Length - 1;
        for (int i = 0; i < walk; i++)
        {
            var name = segments[i]; bool last = i == segments.Length - 1;
            var child = await FindChildAsync(target, c => c.Name == name && (last && !item.IsFolder ? c.Kind == NodeKind.Archive : c.Kind is NodeKind.Folder or NodeKind.Archive));
            if (child == null) { if (last && item.Category == ResourceCategory.Archive) Error = $"{item.Name} : aucun module n'ouvre ce type de fichier."; return; }
            target = child;
        }
        if (ReferenceEquals(target, node) && (item.IsFolder || item.Category == ResourceCategory.Archive)) return;
        if (!item.IsFolder && item.Category != ResourceCategory.Archive) _pendingSelectName = item.Name;   // fichier d'un sous-dossier trouvé par la recherche
        target.IsExpanded = true;
        target.Select();
    }

    private void GoUp() { Current?.Parent?.Select(); }

    private void GoBack()
    {
        if (_back.Count == 0 || Current == null) return;
        _forward.Push(Current); _navigatingHistory = true;
        try { _back.Pop().Select(); } finally { _navigatingHistory = false; }
        UpdateNavCommands();
    }

    private void GoForward()
    {
        if (_forward.Count == 0 || Current == null) return;
        _back.Push(Current); _navigatingHistory = true;
        try { _forward.Pop().Select(); } finally { _navigatingHistory = false; }
        UpdateNavCommands();
    }

    private void UpdateNavCommands()
    {
        ((RelayCommand)GoUpCommand).RaiseCanExecuteChanged();
        ((RelayCommand)GoBackCommand).RaiseCanExecuteChanged();
        ((RelayCommand)GoForwardCommand).RaiseCanExecuteChanged();
        ((RelayCommand)RefreshCommand).RaiseCanExecuteChanged();
    }

    // ---- occupation --------------------------------------------------------------------------

    private CancellationTokenSource BeginBusy(string text)
    {
        _busyCts?.Cancel();
        var cts = _busyCts = new CancellationTokenSource();
        IsBusy = true; BusyText = text; BusyFraction = null;
        return cts;
    }

    private void EndBusy(CancellationTokenSource cts)
    {
        if (!ReferenceEquals(_busyCts, cts)) return;   // une opération plus récente a pris le relais
        IsBusy = false; BusyText = ""; BusyFraction = null; _busyCts = null;
        Raise(nameof(IsEmpty));
    }

    public void Dispose()
    {
        _busyCts?.Cancel(); _listCts?.Cancel();
        foreach (var r in Roots.ToList()) { foreach (var d in r.Owned) d.Dispose(); DisposeOpenedContainers(r); }
        Roots.Clear();
    }
}

/// <summary>Ordre « naturel » : file2 avant file10, sans tenir compte de la casse.</summary>
public sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x == null) return -1; if (y == null) return 1;
        int i = 0, j = 0;
        while (i < x.Length && j < y.Length)
        {
            if (char.IsDigit(x[i]) && char.IsDigit(y[j]))
            {
                int si = i, sj = j;
                while (si < x.Length && x[si] == '0') si++;
                while (sj < y.Length && y[sj] == '0') sj++;
                int ei = si, ej = sj;
                while (ei < x.Length && char.IsDigit(x[ei])) ei++;
                while (ej < y.Length && char.IsDigit(y[ej])) ej++;
                int len = (ei - si).CompareTo(ej - sj);
                if (len != 0) return len;
                int c = string.CompareOrdinal(x, si, y, sj, ei - si);
                if (c != 0) return c;
                i = ei; j = ej;
            }
            else
            {
                int c = char.ToUpperInvariant(x[i]).CompareTo(char.ToUpperInvariant(y[j]));
                if (c != 0) return c;
                i++; j++;
            }
        }
        return (x.Length - i).CompareTo(y.Length - j);
    }
}
