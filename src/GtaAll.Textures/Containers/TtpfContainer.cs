using GtaAll.Core.Formats;
using GtaAll.Core.Resources;
using GtaAll.Core.Settings;
using GtaAll.Imaging;
using GtaAll.Textures.Decoding;

namespace GtaAll.Textures.Containers;

/// <summary>
/// Un magasin TTPF vu comme un dossier de textures. Chaque texture est exposée comme un fichier <c>.dds</c> virtuel (mip 0, format d'origine,
/// disposition Gfx10 défaite) : l'aperçu et la conversion passent donc par le module Images. Les textures qu'on ne sait pas décoder
/// (blocs BCPack, cubes…) sont listées mais marquées indisponibles, jamais affichées fausses.
/// </summary>
public sealed class TtpfContainer : IResourceContainer
{
    private const int DdsHeaderSize = 148;
    private readonly string _path;
    private readonly TtpfStore _store;
    private readonly List<ResourceItem> _items = new();
    private readonly TtpfChunkCache _chunks = new(256L << 20);
    private readonly object _gate = new();   // TtpfChunkCache n'est pas prévu pour plusieurs threads

    public TtpfContainer(string path)
    {
        _path = Path.GetFullPath(path);
        var fi = new FileInfo(_path);
        Id = $"ttpf:{_path}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
        _store = TtpfInspector.Read(_path);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int bad = 0;
        foreach (var row in TextureCatalog.Build(_store))
        {
            var t = row.Texture;
            var name = TextureExporter.FileName(t);
            if (!used.Add(name)) { name += "_" + row.Index; used.Add(name); }
            var fmt = TextureLayouts.FromDxgi(t.DxgiFormat);
            int bd = TextureLayouts.BlockDim(fmt), bpe = TextureLayouts.BytesPerElement(fmt);
            long raw = bpe == 0 ? -1 : (long)((t.Width + bd - 1) / bd) * ((t.Height + bd - 1) / bd) * bpe;
            if (row.Reason != null) bad++;
            _items.Add(new ResourceItem(name + ".dds", name + ".dds", false)
            {
                Size = raw < 0 ? -1 : raw + DdsHeaderSize,
                Detail = $"{t.Width}×{t.Height} · {t.FormatName} · {t.Mips} mip(s)",
                Unavailable = row.Reason == null ? null : "Texture non décodable : " + row.Reason,
                Tag = row,
                Category = ResourceCategory.Image,
                TypeLabel = "Texture " + t.FormatName,
                IsClassified = true
            });
        }
        Notice = bad == 0
            ? $"{_items.Count:N0} texture(s). Chaque texture est présentée en DDS (mip 0)."
            : $"{_items.Count:N0} texture(s), dont {bad:N0} non décodable(s) (blocs BCPack, cubes, formats non gérés) : listées en grisé.";
    }

    public string Id { get; }
    public string DisplayName => Path.GetFileName(_path);
    public string? SourceDirectory => Path.GetDirectoryName(_path);
    public string? Notice { get; }

    public IReadOnlyList<ResourceItem> GetChildren(string folderPath) => folderPath.Length == 0 ? _items : Array.Empty<ResourceItem>();
    public IEnumerable<ResourceItem> EnumerateFiles(string folderPath, CancellationToken ct = default) => folderPath.Length == 0 ? _items : Array.Empty<ResourceItem>();

    public Stream OpenRead(ResourceItem item)
    {
        if (item.Tag is not TextureRow row) throw new InvalidOperationException("Élément inconnu de ce magasin.");
        if (item.Unavailable != null) throw new NotSupportedException(item.Unavailable);
        byte[]? el; string? problem;
        lock (_gate)
        {
            using var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
            el = TtpfImages.ReadMipElements(fs, _store, row.Texture, 0, out problem, _chunks);
        }
        if (el == null) throw new NotSupportedException(problem ?? "décodage impossible");
        var t = row.Texture;
        return new MemoryStream(ImageFiles.DdsBytes(t.Width, t.Height, t.DxgiFormat, el), writable: false);
    }

    public void Dispose() { }
}

public sealed class TtpfContainerProvider : IContainerProvider
{
    public ModuleId Module => ModuleId.Ttpf;
    public bool CanOpen(ResourceItem item) => item.Extension == ".ttpf";

    public IResourceContainer Open(IResourceContainer parent, ResourceItem item, ContainerOpenContext ctx)
    {
        ctx.Progress?.Report(new OperationProgress(null, $"Lecture de l'index de {item.Name}…"));
        return new TtpfContainer(ctx.GetPhysicalPath(parent, item));
    }
}
