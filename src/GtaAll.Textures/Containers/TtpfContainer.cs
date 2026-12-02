using GtaAll.Core.Formats;
using GtaAll.Core.Resources;
using GtaAll.Core.Settings;
using GtaAll.Imaging;
using GtaAll.Textures.Decoding;

namespace GtaAll.Textures.Containers;

/// <summary>
/// Un magasin TTPF vu comme un dossier de textures. Chaque texture est exposée comme un fichier <c>.dds</c> virtuel (mip 0, format d'origine,
/// disposition Gfx10 défaite) : l'aperçu et la conversion passent donc par le module Images. Un cube est exposé en DDS cubemap (6 faces) ;
/// un tableau, par sa première tranche (les autres : export en lot avec toutes les tranches). Les textures qu'on ne sait pas décoder
/// (blocs BCPack, textures 3D…) sont listées mais marquées indisponibles avec la cause précise, jamais affichées fausses.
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
        int bad = 0, approx = 0;
        var rows = TextureCatalog.Build(_store);
        try
        {
            // vérifie pour de bon les textures BCPack décodées de façon approchée : listées grisées si le flux est refusé (au lieu d'échouer à l'ouverture)
            using var fs = File.OpenRead(_path);
            rows = TextureCatalog.VerifyBcPack(fs, _store, rows, _chunks);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        foreach (var row in rows)
        {
            var t = row.Texture;
            var name = TextureExporter.FileName(t);
            if (!used.Add(name)) { name += "_" + row.Index; used.Add(name); }
            var fmt = TextureLayouts.FromDxgi(t.DxgiFormat);
            int bd = TextureLayouts.BlockDim(fmt), bpe = TextureLayouts.BytesPerElement(fmt);
            int faces = TtpfImages.IsCube(t) || TtpfImages.IsVolume(t) ? TtpfImages.SliceCount(t) : 1;
            long raw = bpe == 0 ? -1 : (long)((t.Width + bd - 1) / bd) * ((t.Height + bd - 1) / bd) * bpe * faces;
            string extra = TtpfImages.IsVolume(t) ? $" · volume 3D, profondeur {t.Slices}" : faces > 1 ? $" · cube, {faces} faces" : t.Slices > 1 ? $" · tableau de {t.Slices} (tranche 0)" : "";
            if (row.Reason != null) bad++;
            else if (TtpfImages.UsesApproximateBcPack(_store, t)) { extra += " · BCPack BC1 (rendu approché)"; approx++; }
            _items.Add(new ResourceItem(name + ".dds", name + ".dds", false)
            {
                Size = raw < 0 ? -1 : raw + DdsHeaderSize,
                Detail = $"{t.Width}×{t.Height} · {t.FormatName} · {t.Mips} mip(s)" + extra,
                Unavailable = row.Reason == null ? null : "Texture non décodable : " + row.Reason,
                Tag = row,
                Category = ResourceCategory.Image,
                TypeLabel = "Texture " + t.FormatName,
                IsClassified = true
            });
        }
        Notice = (bad == 0
            ? $"{_items.Count:N0} texture(s). Chaque texture est présentée en DDS (mip 0)."
            : $"{_items.Count:N0} texture(s), dont {bad:N0} non décodable(s) ({TextureCatalog.Summarize(rows)} ; par format : {TextureCatalog.SummarizeByFormat(rows)}) : listées en grisé, la cause est indiquée sur chacune.")
            + (approx == 0 ? "" : $" {approx:N0} texture(s) BCPack BC1 décodée(s) de façon APPROCHÉE (non exacte bit à bit).");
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
        var t = row.Texture;
        bool volume = TtpfImages.IsVolume(t);
        int faces = TtpfImages.IsCube(t) || volume ? TtpfImages.SliceCount(t) : 1;
        var parts = new List<byte[]>(faces);
        lock (_gate)
        {
            using var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
            for (int s = 0; s < faces; s++)
            {
                var el = TtpfImages.ReadMipElements(fs, _store, t, 0, out var problem, _chunks, s);
                if (el == null) throw new NotSupportedException(faces > 1 ? $"{(volume ? "plan" : "face")} {s} : {problem ?? "décodage impossible"}" : problem ?? "décodage impossible");
                parts.Add(el);
            }
        }
        var all = new byte[parts.Sum(p => p.Length)];
        int at = 0;
        foreach (var p in parts) { p.CopyTo(all, at); at += p.Length; }
        return new MemoryStream(volume
            ? ImageFiles.DdsBytesVolume(t.Width, t.Height, faces, t.DxgiFormat, all)
            : ImageFiles.DdsBytes(t.Width, t.Height, t.DxgiFormat, all, faces, cube: faces > 1), writable: false);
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
