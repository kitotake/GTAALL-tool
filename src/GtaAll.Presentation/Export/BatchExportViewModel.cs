using GtaAll.Core.Resources;

namespace GtaAll.Presentation.Export;

/// <summary>Choix du format d'export pour une famille de fichiers (ex. Images : Original / PNG / BMP / TGA).</summary>
public sealed class CategoryChoice : ObservableObject
{
    private ExportFormat _selected;
    public CategoryChoice(ResourceCategory category, string label, IReadOnlyList<ExportFormat> formats, int count)
    { Category = category; Label = label; Formats = formats; Count = count; _selected = formats[0]; }
    public ResourceCategory Category { get; }
    public string Label { get; }
    public IReadOnlyList<ExportFormat> Formats { get; }
    public int Count { get; }
    public string CountText => $"{Count:N0} fichier(s)";
    public ExportFormat Selected { get => _selected; set => Set(ref _selected, value ?? Formats[0]); }
}

public sealed record ConflictOption(string Label, ConflictPolicy Policy);

public enum ExportState { Ready, Running, Done }

/// <summary>Boîte de dialogue d'export : individuel ou en lot, avec conversion, structure, conflits, progression et annulation.</summary>
public sealed class BatchExportViewModel : ObservableObject
{
    private readonly ViewerServices _s;
    private readonly IResourceContainer _container;
    private readonly IReadOnlyList<ResourceItem> _items;
    private CancellationTokenSource? _cts;
    private string _outputDirectory;
    private bool _keepStructure = true;
    private ConflictOption _conflict;
    private ExportState _state = ExportState.Ready;
    private double _progress;
    private string _progressText = "", _resultText = "";
    private IReadOnlyList<string> _failures = Array.Empty<string>();
    private string? _lastOutput;

    public BatchExportViewModel(ViewerServices services, IResourceContainer container, IReadOnlyList<ResourceItem> items, string? title = null)
    {
        _s = services; _container = container; _items = items;
        Conflicts = new[]
        {
            new ConflictOption("Renommer (nom (2), nom (3)…)", ConflictPolicy.Rename),
            new ConflictOption("Ignorer les fichiers existants", ConflictPolicy.Skip),
            new ConflictOption("Écraser les fichiers existants", ConflictPolicy.Overwrite)
        };
        _conflict = Conflicts[0];

        // familles présentes et conversions possibles : échantillon de 300 fichiers au plus par dossier sélectionné
        var sample = new List<ResourceItem>();
        int files = 0, folders = 0;
        foreach (var it in items)
        {
            if (it.IsFolder) { folders++; sample.AddRange(container.EnumerateFiles(it.Path).Take(300)); }
            else { files++; sample.Add(it); }
        }
        foreach (var it in sample) _s.Registry.Classify(it);
        var choices = new List<CategoryChoice>();
        foreach (var g in sample.GroupBy(i => i.Category).OrderBy(g => g.Key))
        {
            var formats = new List<ExportFormat> { new(ExportFormat.RawId, "Original (sans conversion)", "") };
            foreach (var f in g.SelectMany(i => _s.Registry.ExportFormats(i)).Where(f => !f.IsRaw))
                if (formats.All(x => x.Id != f.Id)) formats.Add(f);
            if (formats.Count > 1) choices.Add(new CategoryChoice(g.Key, CategoryLabel(g.Key), formats, g.Count()));
        }
        CategoryChoices = choices;

        Title = title ?? "Exporter";
        var what = new List<string>();
        if (files > 0) what.Add($"{files:N0} fichier(s)");
        if (folders > 0) what.Add($"{folders:N0} dossier(s) (contenu inclus)");
        SummaryText = $"{string.Join(" et ", what)} depuis « {container.DisplayName} »";
        var baseName = Path.GetFileNameWithoutExtension(container.DisplayName);
        _outputDirectory = Path.Combine(_s.ExportDirectory(), string.IsNullOrWhiteSpace(baseName) ? "export" : baseName);

        BrowseCommand = new RelayCommand(Browse, () => State != ExportState.Running);
        StartCommand = new RelayCommand(() => _ = StartAsync(), () => State != ExportState.Running && OutputDirectory.Trim().Length > 0);
        CancelCommand = new RelayCommand(CancelOrClose);
        OpenOutputCommand = new RelayCommand(() => { if (_lastOutput != null) _s.Shell?.OpenInFileManager(_lastOutput); }, () => _lastOutput != null);
    }

    private static string CategoryLabel(ResourceCategory c) => c switch
    {
        ResourceCategory.Image => "Images", ResourceCategory.Audio => "Audio", ResourceCategory.Video => "Vidéos", ResourceCategory.Text => "Texte",
        ResourceCategory.Data => "Données", ResourceCategory.Archive => "Archives", ResourceCategory.Model => "Modèles 3D", _ => "Autres"
    };

    public string Title { get; }
    public string SummaryText { get; }
    public IReadOnlyList<ConflictOption> Conflicts { get; }
    public IReadOnlyList<CategoryChoice> CategoryChoices { get; }
    public bool HasConversions => CategoryChoices.Count > 0;

    public string OutputDirectory
    {
        get => _outputDirectory;
        set { if (Set(ref _outputDirectory, value ?? "")) ((RelayCommand)StartCommand).RaiseCanExecuteChanged(); }
    }

    public bool KeepStructure { get => _keepStructure; set => Set(ref _keepStructure, value); }
    public ConflictOption Conflict { get => _conflict; set => Set(ref _conflict, value ?? Conflicts[0]); }
    public ExportState State
    {
        get => _state;
        private set { if (Set(ref _state, value)) { Raise(nameof(IsRunning)); Raise(nameof(IsDone)); Raise(nameof(CanEdit)); ((RelayCommand)StartCommand).RaiseCanExecuteChanged(); ((RelayCommand)BrowseCommand).RaiseCanExecuteChanged(); } }
    }
    public bool IsRunning => State == ExportState.Running;
    public bool IsDone => State == ExportState.Done;
    public bool CanEdit => State != ExportState.Running;
    /// <summary>0 à 1.</summary>
    public double Progress { get => _progress; private set => Set(ref _progress, value); }
    public string ProgressText { get => _progressText; private set => Set(ref _progressText, value); }
    public string ResultText { get => _resultText; private set => Set(ref _resultText, value); }
    public IReadOnlyList<string> Failures { get => _failures; private set { if (Set(ref _failures, value)) Raise(nameof(HasFailures)); } }
    public bool HasFailures => _failures.Count > 0;
    public BatchResult? Result { get; private set; }

    public System.Windows.Input.ICommand BrowseCommand { get; }
    public System.Windows.Input.ICommand StartCommand { get; }
    public System.Windows.Input.ICommand CancelCommand { get; }
    public System.Windows.Input.ICommand OpenOutputCommand { get; }

    /// <summary>Demande à la vue de se fermer.</summary>
    public event EventHandler? CloseRequested;

    private void Browse()
    {
        var picked = _s.Dialogs.PickFolder("Dossier de destination de l'export", Directory.Exists(OutputDirectory) ? OutputDirectory : null);
        if (picked != null) OutputDirectory = picked;
    }

    private void CancelOrClose()
    {
        if (State == ExportState.Running) { _cts?.Cancel(); ProgressText = "Annulation…"; }
        else CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    public async Task StartAsync()
    {
        if (State == ExportState.Running) return;
        var cts = _cts = new CancellationTokenSource();
        State = ExportState.Running; Progress = 0; ResultText = ""; Failures = Array.Empty<string>(); ProgressText = "Préparation…";
        var options = new BatchExportOptions(OutputDirectory.Trim(),
            CategoryChoices.ToDictionary(c => c.Category, c => c.Selected.Id), KeepStructure, Conflict.Policy);
        var progress = new Progress<BatchProgress>(p =>
        {
            Progress = p.Total > 0 ? (double)p.Done / p.Total : 0;
            ProgressText = p.Current.Length > 0 ? $"{p.Done:N0} / {p.Total:N0} — {p.Current}" : $"{p.Done:N0} / {p.Total:N0}";
        });
        try
        {
            var res = await Task.Run(() => _s.Exporter.Run(_container, _items, options, progress, cts.Token));
            Result = res; _lastOutput = res.OutputDirectory;
            Progress = res.Cancelled ? Progress : 1;
            var parts = new List<string> { $"{res.Succeeded:N0} exporté(s)" };
            if (res.Skipped > 0) parts.Add($"{res.Skipped:N0} ignoré(s)");
            if (res.Failed > 0) parts.Add($"{res.Failed:N0} en échec");
            ResultText = (res.Cancelled ? "Export annulé : " : "Terminé : ") + string.Join(", ", parts) + ".";
            Failures = res.Failures.Select(f => $"{f.Path} — {f.Reason}").ToList();
            ProgressText = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            // dossier de sortie refusé (dans la source, inaccessible, nom invalide…)
            ResultText = "Export impossible : " + ex.Message; ProgressText = "";
        }
        finally
        {
            State = ExportState.Done;
            ((RelayCommand)OpenOutputCommand).RaiseCanExecuteChanged();
        }
    }
}
