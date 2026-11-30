using GtaAll.Core.Formats;
using GtaAll.Core.Media;
using GtaAll.Core.Modules;
using GtaAll.Core.Resources;
using GtaAll.Core.Settings;
using GtaAll.Core.Sources;
using GtaAll.Imaging;

namespace GtaAll.Images;

/// <summary>
/// Décodeur d'images supplémentaire fourni par l'hôte (par exemple WIC sous Windows pour JPEG, GIF, TIFF).
/// Le module reste ainsi indépendant de toute plateforme.
/// </summary>
public interface IExtraImageDecoder
{
    string Name { get; }
    /// <summary>Extensions prises en charge, avec point, en minuscules.</summary>
    IReadOnlyCollection<string> Extensions { get; }
    DecodedImage Decode(byte[] data, string extension);
}

/// <summary>Module Images : PNG, DDS, BMP, TGA (décodeurs intégrés) + décodeurs fournis par l'hôte. Aperçu, canaux, conversion PNG/BMP/TGA.</summary>
public sealed class ImagesModule : IResourceModule
{
    private readonly IReadOnlyList<ResourceTypeInfo> _types;
    private readonly ImageHandler _handler;

    public ImagesModule(IEnumerable<IExtraImageDecoder>? extraDecoders = null)
    {
        var extras = (extraDecoders ?? Array.Empty<IExtraImageDecoder>()).ToList();
        var types = new List<ResourceTypeInfo>
        {
            new(".png", "PNG", ResourceCategory.Image), new(".dds", "DDS", ResourceCategory.Image),
            new(".bmp", "BMP", ResourceCategory.Image), new(".tga", "TGA", ResourceCategory.Image)
        };
        foreach (var d in extras)
            foreach (var e in d.Extensions)
                if (types.All(t => t.Extension != e)) types.Add(new(e, e[1..].ToUpperInvariant(), ResourceCategory.Image));
        _types = types;
        _handler = new ImageHandler(extras);
    }

    public ModuleId Id => ModuleId.Images;
    public string DisplayName => "Images";
    public IReadOnlyCollection<string> Extensions => _types.Select(t => t.Extension).ToArray();
    public IReadOnlyList<ResourceTypeInfo> KnownTypes => _types;
    public IReadOnlyList<IResourceHandler> Handlers => new IResourceHandler[] { _handler };

    public SourceClassification Classify(string path, string extension) => new(SourceType.Image, "Image : aperçu et conversion disponibles");
    public InspectionResult? Inspect(SourceFile file) => null;
}

internal sealed class ImageHandler : IResourceHandler
{
    private const long MaxFile = 256L << 20;
    private readonly Dictionary<string, IExtraImageDecoder> _extra = new(StringComparer.OrdinalIgnoreCase);

    public ImageHandler(IEnumerable<IExtraImageDecoder> extras)
    {
        foreach (var d in extras) foreach (var e in d.Extensions) _extra.TryAdd(e, d);
    }

    public ModuleId Module => ModuleId.Images;
    public string Name => "Images";

    public bool CanHandle(ResourceItem item, ReadOnlySpan<byte> head)
    {
        var ext = item.Extension;
        if (ImageDecoding.NativeExtensions.Contains(ext) || _extra.ContainsKey(ext)) return true;
        return PngDecoder.HasSignature(head) || DdsReader.HasSignature(head) || BmpCodec.HasSignature(head);
    }

    private DecodedImage DecodeAny(ResourceItem item, byte[] data)
    {
        var ext = item.Extension;
        if (_extra.TryGetValue(ext, out var d) && !PngDecoder.HasSignature(data) && !DdsReader.HasSignature(data) && !BmpCodec.HasSignature(data))
            return d.Decode(data, ext);
        return ImageDecoding.Decode(data, ext);
    }

    public PreviewContent Preview(PreviewRequest r)
    {
        var data = StreamUtil.ReadAll(r.Content, MaxFile);
        var dec = DecodeAny(r.Item, data);
        var props = new List<PropertyEntry>(dec.Properties) { new("Taille décodée", StreamUtil.FormatSize(dec.Image.ByteCount)) };
        return new ImageContent(dec.Image, props);
    }

    public IReadOnlyList<ExportFormat> ExportFormats(ResourceItem item) => new ExportFormat[]
    {
        new("png", "PNG", "png"), new("bmp", "BMP", "bmp"), new("tga", "TGA", "tga")
    }.Where(f => !item.Extension.Equals("." + f.Extension, StringComparison.OrdinalIgnoreCase)).ToArray();

    public void Export(ExportRequest r)
    {
        var data = StreamUtil.ReadAll(r.Content, MaxFile);
        var dec = DecodeAny(r.Item, data);
        r.Ct.ThrowIfCancellationRequested();
        r.Destination.Write(ImageDecoding.Encode(dec.Image, r.Format.Id));
    }
}
