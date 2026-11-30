using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace GtaAll.App.Views;

/// <summary>Forme d'onde (paires min/max normalisées) avec tête de lecture ; un clic ou un glissement demande un déplacement.</summary>
public sealed class WaveformControl : FrameworkElement
{
    public static readonly DependencyProperty PeaksProperty = DependencyProperty.Register(nameof(Peaks), typeof(float[]), typeof(WaveformControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FractionProperty = DependencyProperty.Register(nameof(Fraction), typeof(double), typeof(WaveformControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public float[]? Peaks { get => (float[]?)GetValue(PeaksProperty); set => SetValue(PeaksProperty, value); }
    /// <summary>Position de lecture, de 0 à 1.</summary>
    public double Fraction { get => (double)GetValue(FractionProperty); set => SetValue(FractionProperty, value); }

    /// <summary>Déplacement demandé par l'utilisateur, en fraction de 0 à 1.</summary>
    public event Action<double>? SeekRequested;

    private static Brush Res(string key, Brush fallback) => Application.Current?.TryFindResource(key) as Brush ?? fallback;

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 2 || h < 2) return;
        dc.DrawRoundedRectangle(Res("Panel2Brush", Brushes.DimGray), null, new Rect(0, 0, w, h), 4, 4);
        var peaks = Peaks;
        if (peaks == null || peaks.Length < 2) return;

        int n = peaks.Length / 2;
        double mid = h / 2, scale = h / 2 - 3;
        double step = w / n, thick = Math.Max(1, step * 0.8);
        var played = new Pen(Res("AccentBrush", Brushes.SteelBlue), thick);
        var rest = new Pen(Res("MutedBrush", Brushes.Gray), thick);
        double cut = Math.Clamp(Fraction, 0, 1) * w;
        for (int i = 0; i < n; i++)
        {
            double x = (i + 0.5) * step;
            double top = mid - peaks[i * 2 + 1] * scale, bottom = mid - peaks[i * 2] * scale;
            if (bottom - top < 1) bottom = top + 1;   // le silence reste visible comme un trait fin
            dc.DrawLine(x < cut ? played : rest, new Point(x, top), new Point(x, bottom));
        }
        dc.DrawLine(new Pen(Res("TextBrush", Brushes.White), 1.5), new Point(cut, 0), new Point(cut, h));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        CaptureMouse();
        Seek(e.GetPosition(this).X);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (IsMouseCaptured) Seek(e.GetPosition(this).X);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    private void Seek(double x) { if (ActualWidth > 0) SeekRequested?.Invoke(Math.Clamp(x / ActualWidth, 0, 1)); }
}
