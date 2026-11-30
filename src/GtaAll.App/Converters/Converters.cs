using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GtaAll.Core.Media;

namespace GtaAll.App.Converters;

/// <summary>RasterImage (RGBA) → BitmapSource WPF (BGRA, non prémultiplié, figé). Garde la dernière conversion : un re-rendu ne reconvertit pas.</summary>
public sealed class RasterToBitmapConverter : IValueConverter
{
    private RasterImage? _lastSource;
    private BitmapSource? _lastBitmap;

    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not RasterImage img) return null;
        if (ReferenceEquals(img, _lastSource)) return _lastBitmap;
        var bgra = new byte[img.Rgba.Length];
        var s = img.Rgba;
        for (int i = 0; i < s.Length; i += 4) { bgra[i] = s[i + 2]; bgra[i + 1] = s[i + 1]; bgra[i + 2] = s[i]; bgra[i + 3] = s[i + 3]; }
        var bmp = BitmapSource.Create(img.Width, img.Height, 96, 96, PixelFormats.Bgra32, null, bgra, img.Width * 4);
        bmp.Freeze();
        _lastSource = img; _lastBitmap = bmp;
        return bmp;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Clé d'icône (« folder », « image »…) → géométrie de la ressource « Icon.clé ».</summary>
public sealed class IconKeyToGeometryConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var key = value as string ?? "file";
        return Application.Current.TryFindResource("Icon." + key) as Geometry ?? Application.Current.TryFindResource("Icon.file") as Geometry;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class BoolToWrapConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is true ? TextWrapping.Wrap : TextWrapping.NoWrap;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is TextWrapping.Wrap;
}

/// <summary>Chaîne vide ou nulle → Visible (texte indicatif d'un champ de saisie). Avec le paramètre « invert » : chaîne non vide → Visible.</summary>
public sealed class EmptyToVisibleConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool empty = string.IsNullOrEmpty(value as string);
        bool invert = parameter as string == "invert";
        return empty != invert ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Progression nulle (inconnue) → barre indéterminée.</summary>
public sealed class NullToIndeterminateConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value == null;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is true ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Nombre égal à zéro → Visible (message « rien à afficher »).</summary>
public sealed class ZeroToVisibleConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is int n && n == 0 ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
