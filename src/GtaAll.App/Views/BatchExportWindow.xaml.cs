using System.ComponentModel;
using System.Windows;
using GtaAll.Presentation.Export;

namespace GtaAll.App.Views;

public partial class BatchExportWindow : Window
{
    private readonly BatchExportViewModel _vm;

    public BatchExportWindow(BatchExportViewModel vm)
    {
        InitializeComponent();
        _vm = vm; DataContext = vm;
        ThemeManager.Attach(this);
        vm.CloseRequested += (_, _) => Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // fermer pendant un export l'annule d'abord (la fenêtre se ferme ensuite via « Fermer ») : jamais d'export orphelin
        if (_vm.IsRunning) { e.Cancel = true; _vm.CancelCommand.Execute(null); }
        base.OnClosing(e);
    }
}
