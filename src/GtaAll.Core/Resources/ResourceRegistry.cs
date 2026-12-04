using GtaAll.Core.Logging;
using GtaAll.Core.Settings;

namespace GtaAll.Core.Resources;

/// <summary>
/// Registre des modules de ressources. Core ne connaît aucun module : l'application les enregistre au démarrage.
/// Un module désactivé (paramètres) est ignoré à chaque recherche : l'activation prend effet sans redémarrage.
/// </summary>
public sealed class ResourceRegistry
{
    /// <summary>Taille maximale lue en mémoire pour un aperçu dont le contenu n'est pas positionnable.</summary>
    public const long MaxPreviewBuffer = 512L << 20;
    public const int HeadSize = 4096;
    public const int MaxHexBytes = 64 * 1024;
    public const int MaxTextBytes = 1024 * 1024;

    private readonly object _lock = new();
    private readonly List<IResourceModule> _modules = new();
    private readonly Dictionary<string, (IResourceModule Module, ResourceTypeInfo Info)> _types = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<ModuleId, bool> _isEnabled;

    public ResourceRegistry(Func<ModuleId, bool>? isEnabled = null) => _isEnabled = isEnabled ?? (_ => true);

    public IReadOnlyList<IResourceModule> Modules { get { lock (_lock) return _modules.ToArray(); } }

    /// <summary>Enregistre un module (idempotent par identifiant). Deux modules ne peuvent pas déclarer la même extension.</summary>
    public void Register(IResourceModule module)
    {
        lock (_lock)
        {
            if (_modules.Any(m => m.Id == module.Id)) return;
            foreach (var t in module.KnownTypes)
                if (_types.TryGetValue(t.Extension, out var other))
                    throw new InvalidOperationException($"Extension {t.Extension} déjà déclarée par le module {other.Module.Id}.");
            _modules.Add(module);
            foreach (var t in module.KnownTypes) _types[t.Extension] = (module, t);
        }
    }

    private IEnumerable<IResourceModule> Enabled() { lock (_lock) return _modules.Where(m => _isEnabled(m.Id)).ToArray(); }

    public bool IsModuleEnabled(ModuleId id) => _isEnabled(id);

    /// <summary>Type connu pour une extension (« .png »), ou null si inconnu ou si son module est désactivé.</summary>
    public ResourceTypeInfo? TypeOf(string extension)
    {
        lock (_lock) return _types.TryGetValue(extension, out var t) && _isEnabled(t.Module.Id) ? t.Info : null;
    }

    /// <summary>Renseigne famille et libellé d'un élément qui ne les a pas encore. Idempotent.</summary>
    public void Classify(ResourceItem item)
    {
        if (item.IsClassified) return;
        item.IsClassified = true;
        if (item.IsFolder) return;
        var info = TypeOf(item.Extension);
        if (item.TypeLabel.Length == 0)
        {
            if (info != null) { item.TypeLabel = info.Label; item.Category = info.Category; }
            else { item.TypeLabel = item.Extension.Length > 1 ? item.Extension[1..].ToUpperInvariant() : "Fichier"; item.Category = ResourceCategory.Other; }
        }
    }

    public void Classify(IEnumerable<ResourceItem> items) { foreach (var i in items) Classify(i); }

    public IContainerProvider? FindContainerProvider(ResourceItem item)
    {
        if (item.IsFolder || item.Unavailable != null) return null;
        foreach (var m in Enabled())
            foreach (var p in m.Containers)
                if (p.CanOpen(item)) return p;
        return null;
    }

    public bool CanOpenAsContainer(ResourceItem item) => FindContainerProvider(item) != null;

    /// <summary>Gestionnaire d'un élément. <paramref name="head"/> peut être vide : la décision se fait alors sur l'extension.</summary>
    public IResourceHandler? FindHandler(ResourceItem item, ReadOnlySpan<byte> head)
    {
        if (item.IsFolder) return null;
        foreach (var m in Enabled())
            foreach (var h in m.Handlers)
                if (h.CanHandle(item, head)) return h;
        return null;
    }

    /// <summary>Formats d'export : « Original » toujours en premier, puis les conversions du gestionnaire.</summary>
    public IReadOnlyList<ExportFormat> ExportFormats(ResourceItem item)
    {
        var ext = item.Extension.Length > 1 ? item.Extension[1..] : "bin";
        var list = new List<ExportFormat> { new(ExportFormat.RawId, "Original", ext) };
        if (item.Unavailable == null && FindHandler(item, ReadOnlySpan<byte>.Empty) is { } h)
            foreach (var f in h.ExportFormats(item))
                if (!f.IsRaw && list.All(x => x.Id != f.Id)) list.Add(f);
        return list;
    }

    // ---- Aperçu -----------------------------------------------------------------------------

    /// <summary>
    /// Produit l'aperçu d'un élément : cache, ouverture, reconnaissance, gestionnaire, repli texte/hexadécimal.
    /// Ne lève que <see cref="OperationCanceledException"/> : toute autre erreur devient un <see cref="InfoContent"/> d'erreur
    /// (les décodeurs lisent des données externes et peuvent échouer de façons variées).
    /// </summary>
    public PreviewContent LoadPreview(IResourceContainer container, ResourceItem item, ResourceCache? cache, CancellationToken ct)
    {
        var props = new List<PropertyEntry>();
        if (item.Unavailable != null) return new InfoContent(item.Unavailable, props);
        var key = $"preview|{container.Id}|{item.Path}|{item.Size}";
        if (cache != null && cache.TryGet<PreviewContent>(key, out var cached)) return cached;
        try
        {
            ct.ThrowIfCancellationRequested();
            using var content = StreamUtil.EnsureSeekable(container.OpenRead(item), MaxPreviewBuffer);
            var head = StreamUtil.ReadHead(content, HeadSize);
            ct.ThrowIfCancellationRequested();
            var handler = FindHandler(item, head);
            var result = handler != null
                ? handler.Preview(new PreviewRequest(item, content, ct, SiblingFiles.CreateReader(container, item)))
                : Fallback(item, content, head);
            ct.ThrowIfCancellationRequested();
            cache?.Put(key, result, result.EstimatedBytes);
            return result;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Warn("apercu", $"{item.Path} : aperçu impossible", ex);
            return new InfoContent(ex.Message, props, IsError: true);
        }
    }

    private static PreviewContent Fallback(ResourceItem item, Stream content, byte[] head)
    {
        var props = new List<PropertyEntry>();
        if (StreamUtil.LooksLikeText(head))
        {
            var data = StreamUtil.ReadHead(content, MaxTextBytes + 1);
            bool truncated = data.Length > MaxTextBytes;
            if (truncated) data = data.AsSpan(0, MaxTextBytes).ToArray();
            var text = StreamUtil.DecodeText(data, out var enc);
            props.Add(new("Encodage", enc));
            props.Add(new("Lignes", text.Count(c => c == '\n') + 1 + (truncated ? "+" : "")));
            return new TextContent(text, "texte", truncated, props);
        }
        var bytes = StreamUtil.ReadHead(content, MaxHexBytes);
        long total = content.CanSeek ? content.Length : Math.Max(item.Size, bytes.Length);
        return new HexContent(bytes, total, props);
    }
}
