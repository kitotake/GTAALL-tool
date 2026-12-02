using System.Globalization;
using System.Text;
using GtaAll.Audio.Codecs;
using GtaAll.Core.Resources;
using GtaAll.Core.Settings;

namespace GtaAll.Audio.Awc;

/// <summary>
/// Un AWC musique vu comme un dossier : chaque flux Opus est un fichier <c>.opus</c> virtuel (Ogg reconstitué, paquets recopiés sans ré-encodage),
/// donc lisible et convertible en WAV par le gestionnaire audio habituel ; les repères (0xBD) forment un fichier texte.
/// Les flux d'un autre codec sont listés en grisé avec la cause. Le fichier source n'est ouvert que le temps de chaque lecture (aucun verrou durable).
/// </summary>
public sealed class AwcContainer : IResourceContainer
{
    public const string MarkersFileName = "markers.txt";

    private readonly string _path;
    private readonly AwcMusicFile _info;
    private readonly List<ResourceItem> _items = new();

    public AwcContainer(string path)
    {
        _path = Path.GetFullPath(path);
        var fi = new FileInfo(_path);
        Id = $"awc:{_path}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
        using (var s = OpenSource()) _info = AwcMusicFile.Open(s);

        int unsupported = 0;
        foreach (var st in _info.Streams)
        {
            if (!st.IsOpus) unsupported++;
            _items.Add(new ResourceItem(st.FileName, st.FileName, false)
            {
                Detail = st.IsOpus
                    ? $"{st.ChannelsLabel} · {st.SampleRate} Hz · {AudioDecoder.FormatDuration(TimeSpan.FromSeconds(Math.Max(0, st.Seconds)))}"
                    : $"{st.CodecName} · {st.SampleRate} Hz",
                Unavailable = st.IsOpus ? null : $"Flux {st.CodecName} (codec 0x{st.Codec:X2}) : non pris en charge, seul Opus est décodé.",
                Tag = st,
                Category = ResourceCategory.Audio,
                TypeLabel = "Opus (flux AWC)",
                IsClassified = true
            });
        }
        if (_info.Markers.Count > 0)
            _items.Add(new ResourceItem(MarkersFileName, MarkersFileName, false)
            {
                Detail = $"{_info.Markers.Count:N0} repère(s)",
                Tag = _info.Markers,
                Category = ResourceCategory.Text,
                TypeLabel = "Repères (AWC)",
                IsClassified = true
            });

        var notes = new List<string>
        {
            $"AWC musique : {_info.Streams.Count} flux{(unsupported > 0 ? $" dont {unsupported} non pris en charge" : "")}. Flux Opus recopiés sans ré-encodage ; format déduit d'échantillons (non confirmé par le code du jeu)."
        };
        if (_info.Truncated) notes.Add("Fichier tronqué : lecture partielle.");
        if (_info.Damaged) notes.Add("En-tête de bloc incohérent : lecture arrêtée à cet endroit, durées sous-estimées.");
        Notice = string.Join(" ", notes);
    }

    public AwcMusicFile Info => _info;
    public string Id { get; }
    public string DisplayName => Path.GetFileName(_path);
    public string? SourceDirectory => Path.GetDirectoryName(_path);
    public string? Notice { get; }

    public IReadOnlyList<ResourceItem> GetChildren(string folderPath) => folderPath.Trim('/').Length == 0 ? _items : Array.Empty<ResourceItem>();

    public IEnumerable<ResourceItem> EnumerateFiles(string folderPath, CancellationToken ct = default) => GetChildren(folderPath);

    public Stream OpenRead(ResourceItem item)
    {
        switch (item.Tag)
        {
            case AwcStreamInfo st:
                if (!st.IsOpus) throw new NotSupportedException(item.Unavailable);
                using (var src = OpenSource()) return _info.ToOggOpus(src, st.Index);
            case IReadOnlyList<AwcMarker> markers:
                return new MemoryStream(Encoding.UTF8.GetBytes(FormatMarkers(markers)), writable: false);
            default:
                throw new InvalidOperationException("Élément inconnu de ce conteneur AWC.");
        }
    }

    public void Dispose() { }

    private FileStream OpenSource() => new(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    /// <summary>Texte tabulé : temps (s), nom (ou 0x identifiant), valeur, drapeaux. Invariant de culture.</summary>
    public static string FormatMarkers(IReadOnlyList<AwcMarker> markers)
    {
        var sb = new StringBuilder();
        sb.Append("# Repères AWC (chunk 0xBD) : temps en secondes à 48 kHz, type, valeur, drapeaux\n");
        sb.Append("# Les noms sont ceux dont le hachage joaat correspond au type ; sinon l'identifiant est donné tel quel.\n");
        sb.Append("temps_s\ttype\tvaleur\tdrapeaux\n");
        var inv = CultureInfo.InvariantCulture;
        foreach (var m in markers)
            sb.Append(m.Seconds.ToString("0.000", inv)).Append('\t').Append(m.Name).Append('\t')
              .Append(m.Value.ToString("0.###", inv)).Append('\t').Append(m.Flags.ToString(inv)).Append('\n');
        return sb.ToString();
    }
}

/// <summary>Ouvre les fichiers <c>.awc</c> comme des dossiers. La vérification du contenu se fait à l'ouverture : un AWC non musique donne un message explicite.</summary>
public sealed class AwcContainerProvider : IContainerProvider
{
    public ModuleId Module => ModuleId.Audio;
    public bool CanOpen(ResourceItem item) => item.Extension == ".awc";

    public IResourceContainer Open(IResourceContainer parent, ResourceItem item, ContainerOpenContext ctx)
    {
        ctx.Progress?.Report(new OperationProgress(null, $"Ouverture de {item.Name}…"));
        var path = ctx.GetPhysicalPath(parent, item);
        try { return new AwcContainer(path); }
        catch (AwcNotMusicException ex) { throw new InvalidDataException($"{item.Name} : {ex.Message}", ex); }
        catch (InvalidDataException ex) { throw new InvalidDataException($"{item.Name} n'est pas un AWC lisible : {ex.Message}", ex); }
    }
}
