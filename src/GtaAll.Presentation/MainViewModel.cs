using GtaAll.Core.Resources;
using GtaAll.Core.Sources;
using GtaAll.Presentation.Export;

namespace GtaAll.Presentation;

/// <summary>ViewModel de la fenêtre principale : explorateur + aperçu + export + cache.</summary>
public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly ViewerServices _s;
    private string _cacheText = "";
    private string _scanStatus = "";
    private bool _showInfoPanel = true;
    private bool _isScanning;
    private CancellationTokenSource? _scanCts;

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
        ScanProjectCommand = new RelayCommand(() => _ = ScanProjectAsync(), () => !IsScanning);
        CancelScanCommand = new RelayCommand(() => _scanCts?.Cancel(), () => IsScanning);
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
    public bool IsScanning
    {
        get => _isScanning;
        private set
        {
            if (!Set(ref _isScanning, value)) return;
            ((RelayCommand)ScanProjectCommand).RaiseCanExecuteChanged();
            ((RelayCommand)CancelScanCommand).RaiseCanExecuteChanged();
        }
    }
    public string ScanStatus { get => _scanStatus; private set => Set(ref _scanStatus, value); }
    public bool ShowInfoPanel { get => _showInfoPanel; set => Set(ref _showInfoPanel, value); }

    public System.Windows.Input.ICommand OpenFolderCommand { get; }
    public System.Windows.Input.ICommand OpenFileCommand { get; }
    public System.Windows.Input.ICommand OpenRecentCommand { get; }
    public System.Windows.Input.ICommand ExportSelectionCommand { get; }
    public System.Windows.Input.ICommand ExportViewCommand { get; }
    public System.Windows.Input.ICommand ScanProjectCommand { get; }
    public System.Windows.Input.ICommand CancelScanCommand { get; }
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
            "Ressources et archives|*.zip;*.rpf;*.ttpf;*.png;*.dds;*.bmp;*.tga;*.wav;*.ogg;*.opus;*.obj;*.stl;*.ply;*.gltf;*.glb;*.xml;*.txt|Tous les fichiers|*.*");
        if (f != null) _ = OpenPathsAsync(new[] { f });
    }

    private async Task ScanProjectAsync()
    {
        var root = Explorer.ScanRootPath ?? _s.Dialogs.PickFolder("Choisir le dossier du jeu ou du projet à analyser", null);
        if (string.IsNullOrWhiteSpace(root)) return;

        var cts = new CancellationTokenSource();
        _scanCts = cts;
        IsScanning = true;
        ScanStatus = "Démarrage de l'analyse…";
        var progress = new Progress<FileTypeScanProgress>(p =>
            ScanStatus = $"{p.FilesScanned:N0} fichier(s) analysé(s) — {p.CurrentDirectory}");
        try
        {
            var report = await Task.Run(
                () => SourceScanner.ScanAllTypes(root, _s.Registry, cts.Token, progress),
                cts.Token);
            _s.Dialogs.ShowScanReport(report);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            ScanStatus = "Analyse annulée.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _s.Dialogs.ShowError("Analyse du dossier", ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_scanCts, cts)) _scanCts = null;
            cts.Dispose();
            IsScanning = false;
        }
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

    public void Dispose() { _scanCts?.Cancel(); Preview.Dispose(); Explorer.Dispose(); }
}
