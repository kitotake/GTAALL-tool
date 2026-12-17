using System.Globalization;
using GtaAll.Core.Formats;
using GtaAll.Core.Resources;
using GtaAll.Core.Settings;

namespace GtaAll.Archives;

/// <summary>
/// Archive RPF9 vue comme un dossier plat. La table des matières est chiffrée et n'est pas déchiffrée : les entrées sont retrouvées
/// par repérage des flux zlib (voir <see cref="Rpf9Indexer"/>), donc sans nom d'origine. Elles sont nommées « archive_offset.extension ».
/// </summary>
public sealed class Rpf9Container : IResourceContainer
{
    private readonly string _path;
    private readonly List<ResourceItem> _items = new();

    public Rpf9Container(string path, Rpf9Index index)
    {
        _path = Path.GetFullPath(path);
        Id = $"rpf9:{_path}|{index.ArchiveLength}|{index.LastWriteTicks}";
        var stem = Path.GetFileNameWithoutExtension(_path);
        foreach (var e in index.Entries)
        {
            var name = $"{stem}_{e.Id}.{EntryClassifier.Extension(e.Kind)}";
            var (cat, label) = e.Kind switch
            {
                EntryKind.Dds => (ResourceCategory.Image, "DDS"),
                EntryKind.Png => (ResourceCategory.Image, "PNG"),
                EntryKind.Xml => (ResourceCategory.Text, "XML"),
                EntryKind.Text => (ResourceCategory.Text, "Texte"),
                EntryKind.Pso => (ResourceCategory.Data, "PSO"),
                EntryKind.Rbf => (ResourceCategory.Data, "RBF"),
                EntryKind.Resource => (ResourceCategory.Data, "Ressource RAGE"),
                EntryKind.RageObj => (ResourceCategory.Data, "Objet RAGE"),
                EntryKind.Awc => (ResourceCategory.Audio, "AWC"),
                _ => (ResourceCategory.Other, "Binaire")
            };
            // « object » et non « var » : Rpf9RageResourceSource et Rpf9Entry n'ont aucune conversion entre eux, donc l'opérateur ?: n'a pas de type
            // naturel (CS0173). Avec « object » pour cible, chaque branche se convertit en object.
            object tag = e.Kind == EntryKind.RageObj ? new Rpf9RageResourceSource(_path, e) : e;
            _items.Add(new ResourceItem(name, name, false)
            {
                Size = e.InflatedSize, PackedSize = e.CompressedSize,
                Detail = DetailOf(e),
                Tag = tag, Category = cat, TypeLabel = label, IsClassified = true
            });
        }
        int awc = index.Entries.Count(e => e.Kind == EntryKind.Awc);
        // Un toc_end hors du fichier rend l'index vide parce que l'archive est tronquée ou incohérente, pas parce qu'elle serait chiffrée :
        // le message d'en-tête passe en premier.
        long? tocEnd = ReadTocEnd(index);
        bool headerInconsistent = _items.Count == 0 && tocEnd is { } toc && (toc < Rpf9Header.Size || toc > index.ArchiveLength);
        Notice = headerInconsistent
            ? $"toc_end 0x{tocEnd:X} hors du fichier : en-tête incohérent. L'archive est probablement tronquée ou corrompue ; aucune entrée n'a pu être repérée."
            : _items.Count == 0
            ? "Aucune entrée trouvée : l'archive est peut-être entièrement chiffrée (la table des matières n'est pas déchiffrée)."
            : $"{_items.Count:N0} entrée(s) retrouvées par repérage des flux zlib{(awc > 0 ? $" et de {awc:N0} AWC non compressé(s) (signature ADAT)" : "")}. Noms d'origine indisponibles (table des matières chiffrée)."
              + (index.Warnings.Count > 0 ? " " + string.Join(" ", index.Warnings) : "")
              + JoinSummary(index);
    }

    /// <summary>Compteur de jointures par règle : rend visible la part d'heuristique dans le découpage en entrées (fiche P9-4).</summary>
    private static string JoinSummary(Rpf9Index index)
    {
        if (index.JoinsByRule is not { Length: 3 } joins || joins.Sum() == 0) return "";
        return $" {joins.Sum():N0} flux joint(s) à l'entrée précédente par heuristique (règle 1, flux précédent de 64 Kio : {joins[0]:N0} ; "
             + $"règle 2, début non reconnaissable : {joins[1]:N0} ; règle 3, ressource hors « 4 Kio + 0x10 » : {joins[2]:N0}) : deux fichiers distincts peuvent avoir été fusionnés.";
    }

    /// <summary>Nom interne (s'il est connu), nombre de flux, règle de jointure (heuristique visible) puis offset, séparés par « · ».</summary>
    private static string DetailOf(Rpf9Entry e)
    {
        var parts = new List<string>(4);
        if (e.InternalName is { } internalName) parts.Add(internalName);
        if (e.StreamCount > 1) parts.Add($"{e.StreamCount} flux");
        if (e.JoinedBy is { } joinedBy) parts.Add($"jointe par {joinedBy}");
        parts.Add($"offset 0x{e.Offset:X}");
        return string.Join(" · ", parts);
    }

    /// <summary>toc_end relevé dans l'en-tête de l'index, ou null s'il est absent ou illisible.</summary>
    private static long? ReadTocEnd(Rpf9Index index)
    {
        var field = index.HeaderFields.FirstOrDefault(f => f.Name == "toc_end");
        return field is { Value: { } value } && value.StartsWith("0x", StringComparison.Ordinal)
            && long.TryParse(value.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var toc) ? toc : null;
    }

    public string Id { get; }
    public string DisplayName => Path.GetFileName(_path);
    public string? SourceDirectory => Path.GetDirectoryName(_path);
    public string? Notice { get; }

    public IReadOnlyList<ResourceItem> GetChildren(string folderPath) => folderPath.Length == 0 ? _items : Array.Empty<ResourceItem>();
    public IEnumerable<ResourceItem> EnumerateFiles(string folderPath, CancellationToken ct = default) => folderPath.Length == 0 ? _items : Array.Empty<ResourceItem>();

    public Stream OpenRead(ResourceItem item)
    {
        if (item.Tag is Rpf9RageResourceSource rageSource) return rageSource.OpenRaw();
        if (item.Tag is not Rpf9Entry e) throw new InvalidOperationException("Élément inconnu de cette archive.");
        // entrée non compressée : vue directe sur la plage du fichier, sans copie en mémoire
        if (e.Kind == EntryKind.Awc && e.StreamCount == 0) return new RangeStream(_path, e.Offset, e.InflatedSize);
        if (e.InflatedSize > int.MaxValue) throw new NotSupportedException("Entrée trop volumineuse.");
        var ms = new MemoryStream((int)Math.Max(0, e.InflatedSize));
        Rpf9Exporter.CopyEntryTo(_path, e, ms, default);
        ms.Position = 0;
        return ms;
    }

    public void Dispose() { }
}

public sealed class Rpf9ContainerProvider : IContainerProvider
{
    public ModuleId Module => ModuleId.Rpf9;
    public bool CanOpen(ResourceItem item) => item.Extension == ".rpf";

    public IResourceContainer Open(IResourceContainer parent, ResourceItem item, ContainerOpenContext ctx)
    {
        // Archive RPF7 stockée telle quelle dans une autre : lue en place, sans la recopier dans le cache (fiche P7-6).
        if (parent is IFileRangeSource source && source.TryGetFileRange(item, out var host, out long offset, out long length))
        {
            var magic = new byte[4];
            using (var stream = new FileStream(host, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                stream.Position = offset;
                stream.ReadAtLeast(magic, magic.Length, throwOnEndOfStream: false);
            }
            if (Rpf7Header.HasMagic(magic))
            {
                ctx.Progress?.Report(new OperationProgress(null, $"Ouverture de {item.Name}…"));
                return new Rpf7Container(host, offset, length, FileNames.SanitizeSegment(item.Name), ctx.Ct);
            }
        }
        var path = ctx.GetPhysicalPath(parent, item);
        ctx.Progress?.Report(new OperationProgress(null, $"Ouverture de {item.Name}…"));
        var head = new byte[4];
        using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            if (s.Read(head, 0, 4) < 4)
                throw new InvalidDataException("Archive RPF tronquée ou illisible.");

        if (Rpf7Header.HasMagic(head)) return new Rpf7Container(path, ctx.Ct);
        if (!Rpf9Header.HasMagic(head))
            throw new InvalidDataException("Version RPF non prise en charge : seules les archives RPF7 et RPF9 sont reconnues.");

        var fi = new FileInfo(path);
        var idx = IndexCache.TryLoad(ctx.CacheDirectory, path);
        if (idx == null || idx.Version != Rpf9Index.CurrentVersion || idx.ArchiveLength != fi.Length || idx.LastWriteTicks != fi.LastWriteTimeUtc.Ticks)
        {
            var progress = ctx.Progress == null ? null : new Progress<IndexProgress>(p =>
                ctx.Progress.Report(new OperationProgress(p.Length > 0 ? (double)p.Position / p.Length : null, $"{p.Phase ?? "Indexation"} de {item.Name} : {p.Entries:N0} entrée(s)…")));
            idx = Rpf9Indexer.Build(path, progress, ctx.Ct);
            try { IndexCache.Save(ctx.CacheDirectory, idx); }
            catch (IOException ex) { Core.Logging.Log.Warn("cache", "écriture de l'index impossible", ex); }
            catch (UnauthorizedAccessException ex) { Core.Logging.Log.Warn("cache", "écriture de l'index impossible", ex); }
        }
        else ctx.Progress?.Report(new OperationProgress(1, "Index chargé depuis le cache."));
        return new Rpf9Container(path, idx);
    }
}
