using GtaAll.Core.Logging;
using GtaAll.Core.Resources;

namespace GtaAll.Presentation;

public enum PreviewState { Idle, Loading, Ready }

/// <summary>Transforme un contenu d'aperçu en ViewModel de visionneuse. Un module qui ajoute un nouveau type de contenu y enregistre son visionneur.</summary>
public sealed class PreviewViewModelFactory
{
    private readonly List<(Type Content, Func<PreviewContent, object?> Create)> _map = new();

    public void Register<TContent>(Func<TContent, object?> create) where TContent : PreviewContent =>
        _map.Insert(0, (typeof(TContent), c => create((TContent)c)));   // le dernier enregistré l'emporte

    public object? Create(PreviewContent content)
    {
        foreach (var (type, create) in _map) if (type.IsInstanceOfType(content)) return create(content);
        return null;
    }

    public static PreviewViewModelFactory CreateDefault(ViewerServices s)
    {
        var f = new PreviewViewModelFactory();
        f.Register<ImageContent>(c => new ImageViewerViewModel(c.Image));
        f.Register<AudioContent>(c => new AudioPlayerViewModel(c.Audio, s.Audio, s.AutoPlayAudio()));
        f.Register<ModelContent>(c => new ModelViewerViewModel(c));
        f.Register<TextContent>(c => new TextViewerViewModel(c));
        f.Register<HexContent>(c => new HexViewerViewModel(c));
        f.Register<InfoContent>(c => new InfoViewModel(c.Message, c.IsError));
        return f;
    }
}

/// <summary>Panneau d'aperçu : charge l'élément sélectionné hors du thread d'interface, annule le chargement précédent, expose le visionneur et les informations.</summary>
public sealed class PreviewHostViewModel : ObservableObject, IDisposable
{
    private readonly ViewerServices _s;
    private readonly PreviewViewModelFactory _factory;
    private CancellationTokenSource? _cts;
    private int _version;
    private PreviewState _state = PreviewState.Idle;
    private string _title = "", _subtitle = "";
    private object? _viewer;
    private IReadOnlyList<PropertyEntry> _properties = Array.Empty<PropertyEntry>();

    public PreviewHostViewModel(ViewerServices services, PreviewViewModelFactory? factory = null)
    {
        _s = services; _factory = factory ?? PreviewViewModelFactory.CreateDefault(services);
    }

    public PreviewState State { get => _state; private set { if (Set(ref _state, value)) { Raise(nameof(IsLoading)); Raise(nameof(IsIdle)); } } }
    public bool IsLoading => State == PreviewState.Loading;
    public bool IsIdle => State == PreviewState.Idle;
    public string Title { get => _title; private set => Set(ref _title, value); }
    public string Subtitle { get => _subtitle; private set => Set(ref _subtitle, value); }
    /// <summary>ViewModel de la visionneuse courante (image, audio, texte, hexadécimal, information) ; null si rien n'est affiché.</summary>
    public object? Viewer { get => _viewer; private set => Set(ref _viewer, value); }
    public IReadOnlyList<PropertyEntry> Properties { get => _properties; private set => Set(ref _properties, value); }

    public event EventHandler? Loaded;

    public void Clear(string message = "Sélectionnez un fichier pour l'afficher.")
    {
        Cancel();
        ReplaceViewer(null);
        Title = ""; Subtitle = message; Properties = Array.Empty<PropertyEntry>();
        State = PreviewState.Idle;
    }

    public void ShowSelectionSummary(int count, long totalBytes)
    {
        Cancel(); ReplaceViewer(null);
        Title = $"{count:N0} éléments sélectionnés";
        Subtitle = totalBytes > 0 ? $"Taille cumulée : {StreamUtil.FormatSize(totalBytes)}. Utilisez « Exporter » pour les enregistrer." : "Utilisez « Exporter » pour les enregistrer.";
        Properties = Array.Empty<PropertyEntry>();
        State = PreviewState.Idle;
    }

    public async Task ShowAsync(IResourceContainer container, ResourceItem item)
    {
        Cancel();
        var cts = _cts = new CancellationTokenSource();
        int version = ++_version;
        Title = item.Name; Subtitle = item.TypeLabel;
        State = PreviewState.Loading;
        try
        {
            var content = await Task.Run(() => _s.Registry.LoadPreview(container, item, _s.Cache, cts.Token), cts.Token);
            if (version != _version) return;   // une sélection plus récente a pris le relais
            var viewer = _factory.Create(content) ?? new InfoViewModel("Aucune visionneuse pour ce contenu.", false);
            ReplaceViewer(viewer);
            Properties = BuildProperties(container, item, content);
            Subtitle = BuildSubtitle(item);
            State = PreviewState.Ready;
            Loaded?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (version != _version) return;
            Log.Warn("apercu", $"{item.Path}", ex);
            ReplaceViewer(new InfoViewModel(ex.Message, true));
            Properties = BuildProperties(container, item, null);
            State = PreviewState.Ready;
        }
    }

    private static string BuildSubtitle(ResourceItem item)
    {
        var parts = new List<string> { item.TypeLabel };
        if (item.Size >= 0) parts.Add(StreamUtil.FormatSize(item.Size));
        return string.Join(" · ", parts.Where(p => p.Length > 0));
    }

    private static IReadOnlyList<PropertyEntry> BuildProperties(IResourceContainer c, ResourceItem item, PreviewContent? content)
    {
        var list = new List<PropertyEntry> { new("Nom", item.Name), new("Type", item.TypeLabel) };
        if (item.Size >= 0) list.Add(new("Taille", StreamUtil.FormatSize(item.Size) + (item.Size >= 1024 ? $" ({item.Size:N0} octets)" : "")));
        if (item.PackedSize >= 0 && item.Size > 0) list.Add(new("Taille compressée", $"{StreamUtil.FormatSize(item.PackedSize)} ({(double)item.PackedSize / item.Size:P0})"));
        if (item.Modified != null) list.Add(new("Modifié", item.Modified.Value.ToString("g")));
        if (!string.IsNullOrEmpty(item.Detail)) list.Add(new("Détail", item.Detail));
        list.Add(new("Source", c.DisplayName));
        if (item.Path != item.Name) list.Add(new("Chemin", item.Path));
        if (content != null) list.AddRange(content.Properties);
        return list;
    }

    private void ReplaceViewer(object? next)
    {
        var old = _viewer;
        Viewer = next;
        if (old is IDisposable d) { try { d.Dispose(); } catch (Exception ex) { Log.Warn("apercu", "fermeture du visionneur", ex); } }   // arrête l'audio en cours
    }

    private void Cancel() { _cts?.Cancel(); _cts = null; _version++; }

    public void Dispose() { Cancel(); ReplaceViewer(null); }
}
