using GtaAll.Core.Media;
using GtaAll.Core.Resources;

namespace GtaAll.Imaging;

/// <summary>Image décodée avec son format d'origine et ses propriétés lisibles.</summary>
public sealed record DecodedImage(RasterImage Image, string Format, IReadOnlyList<PropertyEntry> Properties);

/// <summary>Point d'entrée de décodage pour PNG, DDS, BMP et TGA : reconnaissance par signature, puis par extension (TGA n'a pas de signature).</summary>
public static class ImageDecoding
{
    public static readonly IReadOnlyList<string> NativeExtensions = new[] { ".png", ".dds", ".bmp", ".tga" };

    public static DecodedImage Decode(ReadOnlySpan<byte> data, string extension)
    {
        var props = new List<PropertyEntry>();
        RasterImage img; string format;
        if (PngDecoder.HasSignature(data))
        {
            img = PngDecoder.Decode(data, out var p); format = "PNG";
            props.Add(new("Type de couleur", p.ColorName));
            props.Add(new("Profondeur", $"{p.BitDepth} bits par canal"));
            props.Add(new("Entrelacement", p.Interlaced ? "Adam7" : "aucun"));
        }
        else if (DdsReader.HasSignature(data))
        {
            img = DdsReader.Decode(data, out var d); format = "DDS";
            props.Add(new("Format de pixels", d.FormatName + (d.HasDx10Header ? " (en-tête DX10)" : "")));
            props.Add(new("Mipmaps", d.MipCount.ToString()));
            if (d.IsCubemap) props.Add(new("Type", "cubemap (première face affichée)"));
            else if (d.IsVolume) props.Add(new("Type", "volume (première tranche affichée)"));
            else if (d.ArraySize > 1) props.Add(new("Type", $"tableau de {d.ArraySize} textures (première affichée)"));
        }
        else if (BmpCodec.HasSignature(data)) { img = BmpCodec.Decode(data); format = "BMP"; }
        else if (extension.Equals(".tga", StringComparison.OrdinalIgnoreCase) && TgaCodec.LooksLikeTga(data)) { img = TgaCodec.Decode(data); format = "TGA"; }
        else throw new InvalidDataException("Format d'image non reconnu (signature inconnue).");

        props.Insert(0, new("Format", format));
        props.Insert(1, new("Dimensions", $"{img.Width} × {img.Height} px"));
        props.Add(new("Transparence", img.HasTransparency() ? "oui" : "non"));
        return new DecodedImage(img, format, props);
    }

    /// <summary>Encode en PNG, BMP ou TGA selon l'identifiant de format (« png », « bmp », « tga »).</summary>
    public static byte[] Encode(RasterImage img, string formatId) => formatId switch
    {
        "png" => ImageFiles.PngBytes(img.Rgba, img.Width, img.Height),
        "bmp" => BmpCodec.Encode(img),
        "tga" => TgaCodec.Encode(img),
        _ => throw new NotSupportedException($"Format d'image « {formatId} » non géré.")
    };
}
