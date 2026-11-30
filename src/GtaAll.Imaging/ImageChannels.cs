using GtaAll.Core.Media;

namespace GtaAll.Imaging;

/// <summary>Mode d'affichage des canaux : utile pour inspecter normales, masques, alpha…</summary>
public enum ChannelMode { Normal, Opaque, Red, Green, Blue, Alpha }

public static class ImageChannels
{
    /// <summary>Retourne l'image elle-même pour <see cref="ChannelMode.Normal"/>, sinon une nouvelle image (la source n'est jamais modifiée).</summary>
    public static RasterImage Apply(RasterImage src, ChannelMode mode)
    {
        if (mode == ChannelMode.Normal) return src;
        var o = new byte[src.Rgba.Length];
        var s = src.Rgba;
        for (int i = 0; i < s.Length; i += 4)
        {
            switch (mode)
            {
                case ChannelMode.Opaque: o[i] = s[i]; o[i + 1] = s[i + 1]; o[i + 2] = s[i + 2]; break;
                case ChannelMode.Red: o[i] = o[i + 1] = o[i + 2] = s[i]; break;
                case ChannelMode.Green: o[i] = o[i + 1] = o[i + 2] = s[i + 1]; break;
                case ChannelMode.Blue: o[i] = o[i + 1] = o[i + 2] = s[i + 2]; break;
                case ChannelMode.Alpha: o[i] = o[i + 1] = o[i + 2] = s[i + 3]; break;
            }
            o[i + 3] = 255;
        }
        return new RasterImage(src.Width, src.Height, o);
    }
}
