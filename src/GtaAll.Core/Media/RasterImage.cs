namespace GtaAll.Core.Media;

/// <summary>Image décodée : pixels RGBA 8 bits, ligne par ligne, du haut vers le bas (alpha non prémultiplié).</summary>
public sealed class RasterImage
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Rgba { get; }

    public RasterImage(int width, int height, byte[] rgba)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "Dimensions invalides.");
        if ((long)width * height * 4 != rgba.Length) throw new ArgumentException("Taille de tampon incohérente avec les dimensions.", nameof(rgba));
        Width = width; Height = height; Rgba = rgba;
    }

    public long ByteCount => Rgba.Length;

    /// <summary>Vrai si au moins un pixel n'est pas totalement opaque.</summary>
    public bool HasTransparency()
    {
        for (int i = 3; i < Rgba.Length; i += 4) if (Rgba[i] != 255) return true;
        return false;
    }
}
