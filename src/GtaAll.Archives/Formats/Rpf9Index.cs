using System.Text.Json;
using System.Text.Json.Serialization;

namespace GtaAll.Core.Formats;

/// <summary>Une entrée « carvée » : un ou plusieurs flux zlib contigus, ou (Kind = Awc, StreamCount = 0) un AWC stocké sans compression. Pas de nom (TOC chiffrée).</summary>
public sealed class Rpf9Entry
{
    public long Offset { get; set; }
    public long EndOffset { get; set; }
    public long InflatedSize { get; set; }
    public int StreamCount { get; set; }
    public EntryKind Kind { get; set; }
    public byte[] Head { get; set; } = Array.Empty<byte>();

    /// <summary>
    /// Règles de jointure qui ont rattaché des flux à cette entrée (fiche P9-4), en bits : 1 = le flux précédent donnait exactement 64 Kio,
    /// 2 = le flux joint ne ressemble pas à un début de fichier, 4 = il ressemble à une ressource mais n'est pas à « 4 Kio + 0x10 ».
    /// 0 = aucun flux joint. C'est une heuristique : deux fichiers distincts peuvent avoir été fusionnés.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int JoinRules { get; set; }

    /// <summary>
    /// Nom interne d'une ressource (« nom.#dr »), relevé dans son premier flux (fiche P9-1). Description tierce non confirmée par le code
    /// du jeu : non vérifié sur échantillon réel. Null si absent, illisible ou situé dans un flux système supplémentaire.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? InternalName { get; set; }

    /// <summary>Type interne tiré du suffixe du nom (« dr » pour « nom.#dr », « td », « ft »…), ou null (fiche P9-8).</summary>
    [JsonIgnore]
    public string? InternalType
    {
        get
        {
            int hash = InternalName?.LastIndexOf(".#", StringComparison.Ordinal) ?? -1;
            return hash >= 0 ? InternalName![(hash + 2)..] : null;
        }
    }

    /// <summary>« règle 2 », « règles 1, 3 »… ou null si aucun flux n'a été joint.</summary>
    [JsonIgnore]
    public string? JoinedBy
    {
        get
        {
            var rules = new List<int>(3);
            for (int rule = 1; rule <= 3; rule++)
                if ((JoinRules & (1 << (rule - 1))) != 0) rules.Add(rule);
            return rules.Count == 0 ? null : rules.Count == 1 ? $"règle {rules[0]}" : $"règles {string.Join(", ", rules)}";
        }
    }

    [JsonIgnore] public long CompressedSize => EndOffset - Offset;
    [JsonIgnore] public string Id => $"{Offset:X10}";
}

public sealed class Rpf9Index
{
    /// <summary>
    /// Version du contenu de l'index : un cache d'une version antérieure est refait
    /// (2 : ajout des AWC non compressés ; 3 : règles de jointure des flux et nom interne des ressources).
    /// </summary>
    public const int CurrentVersion = 3;
    public int Version { get; set; }
    public string ArchivePath { get; set; } = "";
    public long ArchiveLength { get; set; }
    public long LastWriteTicks { get; set; }
    public long StreamCount { get; set; }
    public long CoveredBytes { get; set; }

    /// <summary>
    /// Flux joints à l'entrée précédente, comptés par règle principale (la première qui s'applique) : indice 0 = règle 1 (flux précédent de
    /// 64 Kio), 1 = règle 2 (début non reconnaissable), 2 = règle 3 (ressource hors « 4 Kio + 0x10 ») ; la somme est le nombre de jointures.
    /// </summary>
    public long[] JoinsByRule { get; set; } = new long[3];

    public List<Rpf9Entry> Entries { get; set; } = new();
    public List<HeaderFieldDto> HeaderFields { get; set; } = new();
    public List<string> Warnings { get; set; } = new();

    public sealed record HeaderFieldDto(int Offset, int Size, string Name, string Value, Confidence Confidence);
}

/// <summary>Cache JSON dans un dossier choisi par l'utilisateur (jamais à côté des sources).</summary>
public static class IndexCache
{
    private static string FileFor(string cacheDir, string archivePath)
    {
        var fi = new FileInfo(archivePath);
        var key = $"{fi.FullName.ToLowerInvariant()}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(key)))[..16];
        return Path.Combine(cacheDir, "index", $"{Path.GetFileNameWithoutExtension(fi.Name)}_{hash}.rpf9index.json");
    }

    public static Rpf9Index? TryLoad(string cacheDir, string archivePath)
    {
        var f = FileFor(cacheDir, archivePath);
        if (!File.Exists(f)) return null;
        // Une erreur de cache ne doit jamais empêcher d'ouvrir l'archive : fichier verrouillé ou inaccessible, JSON corrompu, ou JSON
        // valide mais vide de ce que le code suppose présent. Dans tous ces cas on renvoie null et l'appelant refait l'index.
        try
        {
            using var s = File.OpenRead(f);
            var idx = JsonSerializer.Deserialize<Rpf9Index>(s);
            return idx is { Entries: not null, HeaderFields: not null, Warnings: not null, JoinsByRule.Length: 3 }
                && !idx.Entries.Any(e => e is null || e.Head is null) && !idx.HeaderFields.Any(field => field is null)
                ? idx : null;
        }
        catch (JsonException) { return null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (NotSupportedException) { return null; }
    }

    public static void Save(string cacheDir, Rpf9Index idx)
    {
        var f = FileFor(cacheDir, idx.ArchivePath);
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        var tmp = f + ".tmp";
        using (var s = File.Create(tmp)) JsonSerializer.Serialize(s, idx);
        File.Move(tmp, f, true);
    }
}
