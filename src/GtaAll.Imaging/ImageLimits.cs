namespace GtaAll.Imaging;

/// <summary>Garde-fous communs : un fichier malveillant ou corrompu ne doit pas faire allouer des gigaoctets.</summary>
public static class ImageLimits
{
    public const int MaxDimension = 32768;
    public const long MaxRgbaBytes = 768L << 20;

    /// <summary>Vérifie les dimensions avant toute allocation et renvoie la taille RGBA.</summary>
    public static int CheckRgbaSize(long width, long height)
    {
        if (width <= 0 || height <= 0 || width > MaxDimension || height > MaxDimension)
            throw new InvalidDataException($"Dimensions d'image invalides ({width}×{height}).");
        long bytes = width * height * 4;
        if (bytes > MaxRgbaBytes)
            throw new NotSupportedException($"Image trop grande pour l'aperçu ({width}×{height}, {bytes >> 20} Mo décodés).");
        return (int)bytes;
    }
}
