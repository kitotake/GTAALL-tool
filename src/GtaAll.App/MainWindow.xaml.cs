using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GtaAll.App.Services;
using GtaAll.Presentation;

namespace GtaAll.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly WpfDialogService _dialogs;
    private bool _syncingSelection;

    public MainWindow(MainViewModel vm, WpfDialogService dialogs)
    {
        InitializeComponent();
        _vm = vm; _dialogs = dialogs;
        DataContext = vm;
        ThemeManager.Attach(this);
        vm.Explorer.SelectionChanged += Explorer_SelectionChanged;
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var s = AppState.Settings;
        if (!s.FirstRunCompleted) _dialogs.ShowWelcome();
        if (s.StartupNotices.Count > 0) MessageBox.Show(this, string.Join("\n", s.StartupNotices), "GTAALL-tool");
    }

    // ---- Glisser-déposer ---------------------------------------------------------------------

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0) await _vm.OpenPathsAsync(paths);
    }

    // ---- Clavier -----------------------------------------------------------------------------

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true;
        }
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { _vm.Explorer.SearchText = ""; FileGrid.Focus(); e.Handled = true; }
    }

    private void FileGrid_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && FileGrid.SelectedItem is ResourceItemViewModel vm) { _vm.Explorer.OpenItemCommand.Execute(vm); e.Handled = true; }
    }

    // ---- Liste de fichiers -------------------------------------------------------------------

    private void FileGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection) return;
        _vm.Explorer.SetSelection(FileGrid.SelectedItems.OfType<ResourceItemViewModel>().ToList());
    }

    /// <summary>Le ViewModel a changé la sélection (ex. fichier trouvé par la recherche) : on la reporte dans la grille.</summary>
    private void Explorer_SelectionChanged(object? sender, EventArgs e)
    {
        if (_syncingSelection) return;
        var want = _vm.Explorer.SelectedItems;
        if (FileGrid.SelectedItems.Count == want.Count && want.All(w => FileGrid.SelectedItems.Contains(w))) return;
        _syncingSelection = true;
        try
        {
            FileGrid.SelectedItems.Clear();
            foreach (var item in want) FileGrid.SelectedItems.Add(item);
            if (want.Count > 0) FileGrid.ScrollIntoView(want[0]);
        }
        finally { _syncingSelection = false; }
    }

    private void FileGrid_Sorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;   // le tri est fait par le ViewModel (dossiers toujours en tête, ordre naturel)
        var key = e.Column.SortMemberPath;
        if (string.IsNullOrEmpty(key)) return;
        _vm.Explorer.SortBy(key);
        foreach (var c in FileGrid.Columns) c.SortDirection = null;
        e.Column.SortDirection = _vm.Explorer.SortDescending ? ListSortDirection.Descending : ListSortDirection.Ascending;
    }

    private void Row_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is DataGridRow { Item: ResourceItemViewModel vm }) { _vm.Explorer.OpenItemCommand.Execute(vm); e.Handled = true; }
    }

    private void OpenSelected_Click(object sender, RoutedEventArgs e)
    {
        if (FileGrid.SelectedItem is ResourceItemViewModel vm) _vm.Explorer.OpenItemCommand.Execute(vm);
    }

    // ---- Arbre et récents --------------------------------------------------------------------

    private void CloseSource_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: NavigationNode { IsRoot: true } node }) _vm.Explorer.CloseRoot(node);
    }

    private void Recent_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = RecentButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var recents = _vm.RecentPaths;
        if (recents.Count == 0) menu.Items.Add(new MenuItem { Header = "Aucun élément récent", IsEnabled = false });
        foreach (var p in recents)
            menu.Items.Add(new MenuItem { Header = p.Replace("_", "__"), Command = _vm.OpenRecentCommand, CommandParameter = p, ToolTip = p });   // « __ » : un seul « _ » serait une touche d'accès
        menu.IsOpen = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        _vm.Dispose();
        base.OnClosed(e);
    }
}
