using System.Windows;
using GtaAll.Core.Sources;

namespace GtaAll.App.Views;

public partial class FileScanReportWindow : Window
{
    public FileScanReportWindow(FileTypeScanReport report)
    {
        InitializeComponent();
        DataContext = report;
        ThemeManager.Attach(this);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
