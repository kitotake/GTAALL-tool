using GtaAll.Core.Resources;
using GtaAll.Presentation.Export;

namespace GtaAll.Presentation;

/// <summary>ViewModel de la fenêtre principale : explorateur + aperçu + export + cache.</summary>
public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly ViewerServices _s;
    private string _cacheText = "";
    private bool _showInfoPanel = true;

    public MainViewModel(ViewerServices services)
    {
        _s = services;
        Explorer = new ExplorerViewModel(services);
        Preview = new PreviewHostViewModel(services);
        Preview.Clear();
        Explorer.SelectionChanged += (_, _) => OnSelectionChanged();
        Preview.Loaded += (_, _) => RefreshCacheText();

        OpenFolderCommand = new RelayCommand(OpenFolder);
        OpenFileCommand = new RelayCommand(OpenFile);
        OpenRecentCommand = new RelayCommand(p => { if (p is string s) _ = Explorer.OpenPathAsync(s); });
        ExportSelectionCommand = new RelayCommand(ExportSelection, () => Explorer.SelectedItems.Count > 0);
        ExportViewCommand = new RelayCommand(ExportView, () => Explorer.Items.Count > 0);
        ClearCacheCommand = new RelayCommand(ClearCache);
        SettingsCommand = new RelayCommand(() => _s.Dialogs.ShowSettings());
        Explorer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ExplorerViewModel.Items)) ((RelayCommand)ExportViewCommand).RaiseCanExecuteChanged();
        };
        RefreshCacheText();
    }

    public ExplorerViewModel Explorer { get; }
    public PreviewHostViewModel Preview { get; }
    public IReadOnlyList<string> RecentPaths => _s.RecentPaths();
    public string CacheText { get => _cacheText; private set => Set(ref _cacheText, value); }
    public bool ShowInfoPanel { get => _showInfoPanel; set => Set(ref _showInfoPanel, value); }

    public System.Windows.Input.ICommand OpenFolderCommand { get; }
    public System.Windows.Input.ICommand OpenFileCommand { get; }
    public System.Windows.Input.ICommand OpenRecentCommand { get; }
    public System.Windows.Input.ICommand ExportSelectionCommand { get; }
    public System.Windows.Input.ICommand ExportViewCommand { get; }
    public System.Windows.Input.ICommand ClearCacheCommand { get; }
    public System.Windows.Input.ICommand SettingsCommand { get; }

    /// <summary>Ouvre des dossiers ou fichiers (glisser-déposer, ligne de commande, « Ouvrir »).</summary>
    public async Task OpenPathsAsync(IEnumerable<string> paths)
    {
        foreach (var p in paths) await Explorer.OpenPathAsync(p);
        Raise(nameof(RecentPaths));
    }

    private void OpenFolder()
    {
        var dir = _s.Dialogs.PickFolder("Ouvrir un dossier", null);
        if (dir != null) _ = OpenPathsAsync(new[] { dir });
    }

    private void OpenFile()
    {
        var f = _s.Dialogs.PickFile("Ouvrir un fichier ou une archive",
            "Ressources et archives|*.zip;*.rpf;*.ttpf;*.png;*.dds;*.bmp;*.tga;*.wav;*.ogg;*.opus;*.xml;*.txt|Tous les fichiers|*.*");
        if (f != null) _ = OpenPathsAsync(new[] { f });
    }

    private void OnSelectionChanged()
    {
        var sel = Explorer.SelectedItems;
        ((RelayCommand)ExportSelectionCommand).RaiseCanExecuteChanged();
        var container = Explorer.CurrentContainer;
        if (sel.Count == 0 || container == null) { Preview.Clear(); return; }
        if (sel.Count > 1) { Preview.ShowSelectionSummary(sel.Count, sel.Where(i => !i.IsFolder && i.Size > 0).Sum(i => i.Size)); return; }
        var one = sel[0];
        if (one.IsFolder) { Preview.Clear($"Dossier « {one.Name} » — double-cliquez pour l'ouvrir."); return; }
        _ = Preview.ShowAsync(container, one.Item);
    }

    private void ExportSelection()
    {
        var c = Explorer.CurrentContainer; if (c == null || Explorer.SelectedItems.Count == 0) return;
        Export(c, Explorer.SelectedItems.Select(i => i.Item).ToList(),
               Explorer.SelectedItems.Count == 1 ? $"Exporter « {Explorer.SelectedItems[0].Name} »" : $"Exporter {Explorer.SelectedItems.Count} éléments");
    }

    private void ExportView()
    {
        var c = Explorer.CurrentContainer; if (c == null || Explorer.Items.Count == 0) return;
        Export(c, Explorer.Items.Select(i => i.Item).ToList(), Explorer.IsFiltering ? "Exporter les résultats affichés" : "Exporter tout le dossier");
    }

    private void Export(IResourceContainer container, IReadOnlyList<ResourceItem> items, string title)
    {
        BatchExportViewModel vm;
        try { vm = new BatchExportViewModel(_s, container, items, title); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _s.Dialogs.ShowError("Export", ex.Message); return;
        }
        _s.Dialogs.ShowBatchExport(vm);
        RefreshCacheText();
    }

    private void ClearCache()
    {
        _s.Cache.Clear();
        RefreshCacheText();
    }

    public void RefreshCacheText()
    {
        var st = _s.Cache.Stats;
        CacheText = st.Entries == 0 ? "Cache vide" : $"Cache : {st.Entries:N0} élément(s) · {StreamUtil.FormatSize(st.Bytes)} sur {StreamUtil.FormatSize(st.Budget)}"
            + (st.Hits + st.Misses > 0 ? $" · {st.HitRate:P0} de succès" : "");
    }

    public void Dispose() { Preview.Dispose(); Explorer.Dispose(); }
}
