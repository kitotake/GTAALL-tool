using GtaAll.Core.Media;
using GtaAll.Core.Resources;
using GtaAll.Imaging;

namespace GtaAll.Presentation;

public enum ImageBackground { Checkerboard, Dark, Light }
public sealed record ChannelOption(ChannelMode Mode, string Label);
public sealed record BackgroundOption(ImageBackground Mode, string Label);

/// <summary>Visionneuse d'image : zoom, ajustement à la fenêtre, isolation des canaux, fond.</summary>
public sealed class ImageViewerViewModel : ObservableObject
{
    public const double MinZoom = 0.05, MaxZoom = 32;
    private RasterImage _display;
    private double _zoom = 1, _viewW, _viewH;
    private bool _fit = true;
    private ChannelMode _channel = ChannelMode.Normal;
    private ImageBackground _background = ImageBackground.Checkerboard;

    public ImageViewerViewModel(RasterImage image)
    {
        Source = image; _display = image;
        ZoomInCommand = new RelayCommand(() => ZoomBy(1.25));
        ZoomOutCommand = new RelayCommand(() => ZoomBy(1 / 1.25));
        ActualSizeCommand = new RelayCommand(() => { _fit = false; Zoom = 1; Raise(nameof(FitToWindow)); });
        FitCommand = new RelayCommand(() => FitToWindow = true);
        SetChannelCommand = new RelayCommand(p => { if (p is ChannelMode m) Channel = m; else if (p is string s && Enum.TryParse<ChannelMode>(s, out var mm)) Channel = mm; });
        SetBackgroundCommand = new RelayCommand(p => { if (p is ImageBackground b) Background = b; else if (p is string s && Enum.TryParse<ImageBackground>(s, out var bb)) Background = bb; });
    }

    public static IReadOnlyList<ChannelOption> ChannelOptions { get; } = new[]
    {
        new ChannelOption(ChannelMode.Normal, "RVBA"), new ChannelOption(ChannelMode.Opaque, "RVB (sans alpha)"), new ChannelOption(ChannelMode.Red, "Rouge"),
        new ChannelOption(ChannelMode.Green, "Vert"), new ChannelOption(ChannelMode.Blue, "Bleu"), new ChannelOption(ChannelMode.Alpha, "Alpha")
    };
    public static IReadOnlyList<BackgroundOption> BackgroundOptions { get; } = new[]
    {
        new BackgroundOption(ImageBackground.Checkerboard, "Damier"), new BackgroundOption(ImageBackground.Dark, "Sombre"), new BackgroundOption(ImageBackground.Light, "Clair")
    };
    /// <summary>Choix du canal par liste déroulante (liaison bidirectionnelle).</summary>
    public ChannelOption SelectedChannel { get => ChannelOptions.First(o => o.Mode == _channel); set { if (value != null) Channel = value.Mode; } }
    public BackgroundOption SelectedBackground { get => BackgroundOptions.First(o => o.Mode == _background); set { if (value != null) Background = value.Mode; } }

    public RasterImage Source { get; }
    /// <summary>Image affichée (selon le canal choisi).</summary>
    public RasterImage Display { get => _display; private set { if (Set(ref _display, value)) { Raise(nameof(DisplayWidth)); Raise(nameof(DisplayHeight)); } } }

    public double Zoom
    {
        get => _zoom;
        private set { value = Math.Clamp(value, MinZoom, MaxZoom); if (Set(ref _zoom, value)) { Raise(nameof(ZoomText)); Raise(nameof(DisplayWidth)); Raise(nameof(DisplayHeight)); Raise(nameof(PixelPerfect)); } }
    }

    public double DisplayWidth => Source.Width * Zoom;
    public double DisplayHeight => Source.Height * Zoom;
    public string ZoomText => $"{Zoom * 100:0}%";
    /// <summary>Au-delà de 200 %, on montre les pixels carrés plutôt que lissés (inspection de textures).</summary>
    public bool PixelPerfect => Zoom >= 2;
    public string SizeText => $"{Source.Width} × {Source.Height}";

    public bool FitToWindow
    {
        get => _fit;
        set { if (Set(ref _fit, value) && value) RecomputeFit(); }
    }

    public ChannelMode Channel
    {
        get => _channel;
        private set { if (Set(ref _channel, value)) { Display = ImageChannels.Apply(Source, value); Raise(nameof(ChannelName)); Raise(nameof(SelectedChannel)); } }
    }

    public string ChannelName => Channel switch
    {
        ChannelMode.Normal => "RVBA", ChannelMode.Opaque => "RVB (sans alpha)", ChannelMode.Red => "Rouge", ChannelMode.Green => "Vert",
        ChannelMode.Blue => "Bleu", _ => "Alpha"
    };

    public ImageBackground Background { get => _background; private set { if (Set(ref _background, value)) Raise(nameof(SelectedBackground)); } }

    public System.Windows.Input.ICommand ZoomInCommand { get; }
    public System.Windows.Input.ICommand ZoomOutCommand { get; }
    public System.Windows.Input.ICommand ActualSizeCommand { get; }
    public System.Windows.Input.ICommand FitCommand { get; }
    public System.Windows.Input.ICommand SetChannelCommand { get; }
    public System.Windows.Input.ICommand SetBackgroundCommand { get; }

    /// <summary>Taille de la zone d'affichage, fournie par la vue ; recalcule l'ajustement si actif.</summary>
    public void SetViewport(double width, double height)
    {
        _viewW = width; _viewH = height;
        if (_fit) RecomputeFit();
    }

    public void ZoomBy(double factor)
    {
        _fit = false; Raise(nameof(FitToWindow));
        Zoom *= factor;
    }

    private void RecomputeFit()
    {
        if (_viewW <= 8 || _viewH <= 8) return;
        // on réduit pour tout voir ; on agrandit au plus ×4 les petites images
        double z = Math.Min(_viewW / Source.Width, _viewH / Source.Height);
        Zoom = Math.Min(z, 4);
    }
}

/// <summary>Lecteur audio : lecture/pause, arrêt, déplacement, volume, boucle, forme d'onde.</summary>
public sealed class AudioPlayerViewModel : ObservableObject, IDisposable
{
    private readonly PcmAudio _audio;
    private readonly IAudioOutput? _output;
    private bool _updating, _loop, _wasPlaying;
    private double _position;
    private float _volume = 0.8f;

    public AudioPlayerViewModel(PcmAudio audio, IAudioOutputFactory? factory, bool autoPlay = false)
    {
        _audio = audio;
        Duration = audio.Duration.TotalSeconds;
        Peaks = audio.Peaks(900);
        try { _output = factory?.Create(); _output?.Load(audio); if (_output != null) _output.Volume = _volume; }
        catch (Exception ex) { _output?.Dispose(); _output = null; OutputError = "Sortie audio indisponible : " + ex.Message; }
        if (_output == null && OutputError == null) OutputError = "Aucune sortie audio disponible.";
        PlayPauseCommand = new RelayCommand(PlayPause, () => _output != null);
        StopCommand = new RelayCommand(Stop, () => _output != null);
        if (autoPlay && _output != null) PlayPause();
    }

    public float[] Peaks { get; }
    public double Duration { get; }
    public string? OutputError { get; }
    public string Format => $"{_audio.SampleRate} Hz · {(_audio.Channels == 1 ? "mono" : _audio.Channels == 2 ? "stéréo" : _audio.Channels + " canaux")}";
    public bool IsPlaying => _output?.State == PlaybackState.Playing;
    public bool Loop { get => _loop; set => Set(ref _loop, value); }

    public float Volume
    {
        get => _volume;
        set { value = Math.Clamp(value, 0f, 1f); if (Set(ref _volume, value) && _output != null) _output.Volume = value; }
    }

    /// <summary>Position en secondes. L'écrire (curseur) déplace la lecture ; <see cref="Tick"/> la met à jour sans la déplacer.</summary>
    public double Position
    {
        get => _position;
        set
        {
            value = Math.Clamp(value, 0, Duration);
            if (!Set(ref _position, value)) return;
            Raise(nameof(PositionText)); Raise(nameof(Fraction));
            if (!_updating && _output != null) _output.Position = value;
        }
    }

    public double Fraction => Duration > 0 ? _position / Duration : 0;
    public string PositionText => $"{Fmt(_position)} / {Fmt(Duration)}";

    public System.Windows.Input.ICommand PlayPauseCommand { get; }
    public System.Windows.Input.ICommand StopCommand { get; }

    public void PlayPause()
    {
        if (_output == null) return;
        if (_output.State == PlaybackState.Playing) _output.Pause();
        else
        {
            if (_position >= Duration - 0.01) _output.Position = 0;
            _output.Play();
        }
        _wasPlaying = _output.State == PlaybackState.Playing;
        Raise(nameof(IsPlaying));
    }

    public void Stop()
    {
        if (_output == null) return;
        _output.Stop(); _wasPlaying = false;
        SetPositionSilently(0);
        Raise(nameof(IsPlaying));
    }

    /// <summary>Déplacement par fraction (clic sur la forme d'onde).</summary>
    public void SeekFraction(double fraction) => Position = Math.Clamp(fraction, 0, 1) * Duration;

    /// <summary>À appeler régulièrement (≈ 30 fois par seconde) par la vue pendant la lecture.</summary>
    public void Tick()
    {
        if (_output == null) return;
        bool playing = _output.State == PlaybackState.Playing;
        if (playing) SetPositionSilently(_output.Position);
        else if (_wasPlaying)
        {
            // la lecture s'est terminée d'elle-même
            if (_loop) { _output.Position = 0; _output.Play(); SetPositionSilently(0); playing = true; }
            else { _output.Stop(); SetPositionSilently(0); }
        }
        if (_wasPlaying != playing) { _wasPlaying = playing; Raise(nameof(IsPlaying)); }
    }

    private void SetPositionSilently(double seconds) { _updating = true; try { Position = seconds; } finally { _updating = false; } }

    private static string Fmt(double s) { var t = TimeSpan.FromSeconds(s); return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : $"{(int)t.TotalMinutes}:{t.Seconds:00}"; }

    public void Dispose() { try { _output?.Stop(); } catch (Exception) { } _output?.Dispose(); }
}

public sealed class TextViewerViewModel : ObservableObject
{
    private bool _wrap;
    public TextViewerViewModel(TextContent c) { Text = c.Text; Syntax = c.Syntax; Truncated = c.Truncated; }
    public string Text { get; }
    public string Syntax { get; }
    public bool Truncated { get; }
    public bool WordWrap { get => _wrap; set => Set(ref _wrap, value); }
    public string Header => Truncated ? $"{Syntax} · aperçu tronqué à 1 Mo" : Syntax;
}

public sealed class HexViewerViewModel
{
    public HexViewerViewModel(HexContent c)
    {
        Text = StreamUtil.HexDump(c.Data);
        Header = c.TotalLength > c.Data.Length
            ? $"Octets 0 à {c.Data.Length - 1} sur {StreamUtil.FormatSize(c.TotalLength)}"
            : $"{StreamUtil.FormatSize(c.TotalLength)}";
    }
    public string Text { get; }
    public string Header { get; }
}

public sealed class InfoViewModel
{
    public InfoViewModel(string message, bool isError) { Message = message; IsError = isError; }
    public string Message { get; }
    public bool IsError { get; }
}
