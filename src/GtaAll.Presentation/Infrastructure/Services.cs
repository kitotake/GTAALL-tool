using GtaAll.Core.Media;
using GtaAll.Core.Resources;
using GtaAll.Core.Sources;
using GtaAll.Presentation.Export;

namespace GtaAll.Presentation;

/// <summary>Dialogues et fenêtres : implémentés par l'application (WPF), simulés dans les tests.</summary>
public interface IDialogService
{
    string? PickFolder(string title, string? initialDirectory);
    /// <param name="filter">Filtre au format Windows, ex. « Archives|*.zip;*.rpf|Tous|*.* ».</param>
    string? PickFile(string title, string filter);
    string? PickSaveFile(string title, string suggestedName, string filter);
    void ShowError(string title, string message);
    bool Confirm(string title, string message);
    /// <summary>Affiche la fenêtre modale d'export en lot ; retourne quand elle est fermée.</summary>
    void ShowBatchExport(BatchExportViewModel viewModel);
    /// <summary>Affiche le bilan d'un scan récursif des extensions d'un dossier.</summary>
    void ShowScanReport(FileTypeScanReport report);
    void ShowSettings();
}

/// <summary>Actions du système d'exploitation.</summary>
public interface IShellService
{
    void OpenInFileManager(string path);
}

public enum PlaybackState { Stopped, Playing, Paused }

/// <summary>Sortie audio (carte son). Implémentée par l'application ; le décodage est déjà fait (PCM 16 bits).</summary>
public interface IAudioOutput : IDisposable
{
    void Load(PcmAudio audio);
    PlaybackState State { get; }
    void Play();
    void Pause();
    /// <summary>Arrête et revient au début.</summary>
    void Stop();
    /// <summary>Position de lecture en secondes (lecture et écriture : déplacement).</summary>
    double Position { get; set; }
    /// <summary>0 à 1.</summary>
    float Volume { get; set; }
}

public interface IAudioOutputFactory { IAudioOutput Create(); }

/// <summary>Tout ce dont les ViewModels ont besoin, fourni par la racine de composition (application ou tests).</summary>
public sealed class ViewerServices
{
    public required ResourceRegistry Registry { get; init; }
    public required ResourceCache Cache { get; init; }
    public required IDialogService Dialogs { get; init; }
    public IShellService? Shell { get; init; }
    public IAudioOutputFactory? Audio { get; init; }
    /// <summary>Dossier de cache disque (index d'archives, extractions imbriquées).</summary>
    public required Func<string> CacheDirectory { get; init; }
    /// <summary>Dossier proposé par défaut pour les exports.</summary>
    public required Func<string> ExportDirectory { get; init; }
    public Func<IReadOnlyList<string>> RecentPaths { get; init; } = () => Array.Empty<string>();
    public Action<string> RememberPath { get; init; } = _ => { };
    public Func<bool> AutoPlayAudio { get; init; } = () => false;

    private BatchExporter? _exporter;
    public BatchExporter Exporter => _exporter ??= new BatchExporter(Registry);
}
