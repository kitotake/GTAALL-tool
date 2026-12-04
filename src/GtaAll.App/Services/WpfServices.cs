using System.Diagnostics;
using System.IO;
using System.Windows;
using GtaAll.App.Views;
using GtaAll.Core.Sources;
using GtaAll.Presentation;
using GtaAll.Presentation.Export;
using Microsoft.Win32;

namespace GtaAll.App.Services;

/// <summary>Dialogues Windows : sélecteurs de dossier/fichier, messages, fenêtre d'export, paramètres et assistant.</summary>
public sealed class WpfDialogService : IDialogService
{
    public Window? Owner { get; set; }
    /// <summary>Appelé après la fermeture des paramètres ou de l'assistant (les préférences ont pu changer).</summary>
    public Action? SettingsChanged { get; set; }

    // Avec ou sans fenêtre propriétaire (aucune n'existe pendant les tout premiers instants du démarrage).
    private bool Show(Func<bool?> withoutOwner, Func<Window, bool?> withOwner) => (Owner == null ? withoutOwner() : withOwner(Owner)) == true;

    public string? PickFolder(string title, string? initialDirectory)
    {
        var dlg = new OpenFolderDialog { Title = title };
        if (!string.IsNullOrEmpty(initialDirectory) && Directory.Exists(initialDirectory)) dlg.InitialDirectory = initialDirectory;
        return Show(dlg.ShowDialog, dlg.ShowDialog) ? dlg.FolderName : null;
    }

    public string? PickFile(string title, string filter)
    {
        var dlg = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        return Show(dlg.ShowDialog, dlg.ShowDialog) ? dlg.FileName : null;
    }

    public string? PickSaveFile(string title, string suggestedName, string filter)
    {
        var dlg = new SaveFileDialog { Title = title, FileName = suggestedName, Filter = filter, OverwritePrompt = true };
        return Show(dlg.ShowDialog, dlg.ShowDialog) ? dlg.FileName : null;
    }

    public void ShowError(string title, string message)
    {
        if (Owner == null) MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
        else MessageBox.Show(Owner, message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    public bool Confirm(string title, string message) =>
        (Owner == null ? MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question)
                       : MessageBox.Show(Owner, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question)) == MessageBoxResult.Yes;

    public void ShowBatchExport(BatchExportViewModel viewModel) => new BatchExportWindow(viewModel) { Owner = Owner }.ShowDialog();

    public void ShowScanReport(FileTypeScanReport report) => new FileScanReportWindow(report) { Owner = Owner }.ShowDialog();

    public void ShowSettings()
    {
        var w = new SettingsWindow(AppState.Settings, AppState.Store) { Owner = Owner };
        w.ShowDialog();
        if (w.RelaunchWizard) ShowWelcome();
        SettingsChanged?.Invoke();
    }

    public void ShowWelcome()
    {
        new WelcomeWindow(AppState.Settings, AppState.Store) { Owner = Owner }.ShowDialog();
        SettingsChanged?.Invoke();
    }
}

internal sealed class ShellService : IShellService
{
    public void OpenInFileManager(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            GtaAll.Core.Logging.Log.Warn("shell", $"ouverture de {path}", ex);
        }
    }
}
