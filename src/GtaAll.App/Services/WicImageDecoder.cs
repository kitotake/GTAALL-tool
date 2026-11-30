using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GtaAll.Core.Media;
using GtaAll.Core.Resources;
using GtaAll.Imaging;
using GtaAll.Images;

namespace GtaAll.App.Services;

/// <summary>JPEG, GIF, TIFF, ICO, WebP via le décodeur Windows (WIC). Branché sur le module Images, qui reste indépendant de la plateforme.</summary>
internal sealed class WicImageDecoder : IExtraImageDecoder
{
    public string Name => "Windows (WIC)";
    public IReadOnlyCollection<string> Extensions { get; } = new[] { ".jpg", ".jpeg", ".jpe", ".gif", ".tif", ".tiff", ".ico", ".webp" };

    public DecodedImage Decode(byte[] data, string extension)
    {
        try
        {
            var decoder = BitmapDecoder.Create(new MemoryStream(data), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames[0];
            ImageLimits.CheckRgbaSize(frame.PixelWidth, frame.PixelHeight);   // refuse avant toute allocation
            var conv = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            int w = conv.PixelWidth, h = conv.PixelHeight, stride = w * 4;
            var px = new byte[stride * h];
            conv.CopyPixels(px, stride, 0);
            for (int i = 0; i < px.Length; i += 4) (px[i], px[i + 2]) = (px[i + 2], px[i]);   // BGRA → RGBA
            var props = new List<PropertyEntry>
            {
                new("Format", decoder.CodecInfo.FriendlyName),
                new("Dimensions", $"{w} × {h} px"),
                new("Images dans le fichier", decoder.Frames.Count.ToString())
            };
            return new DecodedImage(new RasterImage(w, h, px), decoder.CodecInfo.FriendlyName, props);
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or InvalidOperationException or ArgumentException)
        {
            throw new InvalidDataException($"Image {extension} illisible ou format non pris en charge par Windows : {ex.Message}", ex);
        }
    }
}
