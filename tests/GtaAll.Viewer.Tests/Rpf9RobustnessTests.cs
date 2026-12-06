using System.IO.Compression;
using System.Text.Json;
using GtaAll.BuiltIn;
using GtaAll.Core.Formats;
using GtaAll.Core.Resources;
using static T;

/// <summary>
/// Robustesse RPF9 : le cache d'index ne doit jamais empêcher d'ouvrir une archive (fiche P9-7), une archive tronquée doit être
/// annoncée comme telle plutôt que comme « peut-être chiffrée » (fiche P9-9), et l'indexeur signale ce qu'il ne couvre pas :
/// octets hors de tout flux 78 DA (P9-3) et signatures de sous-archives (P9-5). Archives synthétiques uniquement.
/// </summary>
static class Rpf9RobustnessTests
{
    static byte[] Zlib(byte[] data)
    {
        using var buffer = new MemoryStream();
        using (var z = new ZLibStream(buffer, CompressionLevel.SmallestSize, true)) z.Write(data);
        return buffer.ToArray();
    }

    /// <summary>En-tête de 0x40 octets avec le toc_end demandé, complété par des zéros jusqu'à <paramref name="length"/>, puis éventuellement un flux zlib à 0x1000.</summary>
    static string Rpf(string dir, string name, uint tocEnd, int length, byte[]? streamAt0x1000 = null)
    {
        var bytes = new byte[Math.Max(length, streamAt0x1000 == null ? 0 : 0x1000 + streamAt0x1000.Length)];
        Rpf9Header.Magic.CopyTo(bytes, 0);
        BitConverter.GetBytes(tocEnd).CopyTo(bytes, 4);
        streamAt0x1000?.CopyTo(bytes, 0x1000);
        var path = Path.Combine(dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    static byte[] ZlibLevel(byte[] data, CompressionLevel level)
    {
        using var buffer = new MemoryStream();
        using (var z = new ZLibStream(buffer, level, true)) z.Write(data);
        return buffer.ToArray();
    }

    static byte[] Rand(int length, int seed) { var b = new byte[length]; new Random(seed).NextBytes(b); return b; }

    /// <summary>Archive à en-tête de 0x40 octets (toc_end donné) puis des pièces posées à des offsets précis ; le reste est à zéro.</summary>
    static string Layout(string dir, string name, uint tocEnd, params (long At, byte[] Data)[] pieces)
    {
        var bytes = new byte[pieces.Max(p => p.At + p.Data.Length)];
        Rpf9Header.Magic.CopyTo(bytes, 0);
        BitConverter.GetBytes(tocEnd).CopyTo(bytes, 4);
        foreach (var (at, data) in pieces) data.CopyTo(bytes, at);
        var path = Path.Combine(dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    static byte[] Magic9() { var b = new byte[0x40]; Rpf9Header.Magic.CopyTo(b, 0); BitConverter.GetBytes(0x1100u).CopyTo(b, 4); return b; }

    static IResourceContainer Open(ResourceRegistry registry, FolderContainer folder, string name, string cacheDir)
    {
        var item = folder.GetChildren("").First(i => i.Name == name);
        return registry.FindContainerProvider(item)!.Open(folder, item, new ContainerOpenContext(cacheDir));
    }

    public static void Run()
    {
        var dir = TempDir("rpf9rob");
        var reg = new ResourceRegistry();
        BuiltInModules.RegisterAll(reg);
        var good = Rpf(dir, "ok.rpf", 0x1000, 0, Zlib("hello rpf9 cache\n"u8.ToArray()));
        var truncated = Rpf(dir, "truncated.rpf", 0x1000, 0x80);
        var tiny = Rpf(dir, "tiny_toc.rpf", 0x10, 0x100);
        var empty = Rpf(dir, "empty_but_sound.rpf", 0x1000, 0x1000);
        using var folder = new FolderContainer(dir);

        // ---------------- P9-7 : le cache n'empêche jamais d'ouvrir l'archive ----------------
        var cacheDir = TempDir("rpf9cache");
        var index = Rpf9Indexer.Build(good, null, default, findRawAwc: false);
        IndexCache.Save(cacheDir, index);
        var cacheFile = Directory.GetFiles(Path.Combine(cacheDir, "index"), "*.rpf9index.json").Single();
        Check(IndexCache.TryLoad(cacheDir, good) is { } loaded && loaded.Entries.Count == 1, "cache d'index : un cache sain est relu (référence)");

        using (new FileStream(cacheFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Check(IndexCache.TryLoad(cacheDir, good) == null, "cache d'index verrouillé : TryLoad renvoie null au lieu de lever une IOException");
            using var whileLocked = Open(reg, folder, "ok.rpf", cacheDir);
            Check(whileLocked.GetChildren("").Count == 1, "cache d'index verrouillé : l'archive s'ouvre quand même (index refait)");
        }

        var fileInfo = new FileInfo(good);
        Rpf9Index Matching(Action<Rpf9Index> corrupt)
        {
            var copy = new Rpf9Index { Version = Rpf9Index.CurrentVersion, ArchiveLength = fileInfo.Length, LastWriteTicks = fileInfo.LastWriteTimeUtc.Ticks, ArchivePath = fileInfo.FullName };
            corrupt(copy);
            return copy;
        }
        foreach (var (label, corrupt) in new (string, Action<Rpf9Index>)[]
        {
            ("Entries = null", i => i.Entries = null!),
            ("une entrée null", i => i.Entries = new List<Rpf9Entry> { null! }),
            ("une entrée sans Head", i => i.Entries = new List<Rpf9Entry> { new() { Offset = 0x1000, EndOffset = 0x1010, Head = null! } }),
            ("HeaderFields = null", i => i.HeaderFields = null!),
            ("Warnings = null", i => i.Warnings = null!),
            ("JoinsByRule = null", i => i.JoinsByRule = null!),
            ("JoinsByRule de longueur 1", i => i.JoinsByRule = new long[1]),
        })
        {
            IndexCache.Save(cacheDir, Matching(corrupt));
            Check(IndexCache.TryLoad(cacheDir, good) == null, $"cache d'index valide mais incohérent ({label}) : ignoré, pas d'exception plus tard");
            using var healed = Open(reg, folder, "ok.rpf", cacheDir);
            Check(healed.GetChildren("").Count == 1 && IndexCache.TryLoad(cacheDir, good) is { Entries.Count: 1 },
                $"cache d'index incohérent ({label}) : l'archive s'ouvre, l'index est refait puis réenregistré sain");
        }

        File.WriteAllText(cacheFile, "ceci n'est pas du JSON");
        Check(IndexCache.TryLoad(cacheDir, good) == null, "cache d'index illisible (texte quelconque) : null, comme avant");
        File.WriteAllText(cacheFile, "null");
        Check(IndexCache.TryLoad(cacheDir, good) == null, "cache d'index « null » : ignoré");

        // ---------------- P9-9 : archive tronquée ou en-tête incohérent ----------------
        var idxTruncated = Rpf9Indexer.Build(truncated, null, default, findRawAwc: false);
        Check(idxTruncated.Entries.Count == 0 && idxTruncated.Warnings.Any(w => w.Contains("toc_end 0x1000 hors du fichier")), "RPF9 tronqué avant toc_end : index vide, avertissement d'en-tête conservé");
        using (var rc = Open(reg, folder, "truncated.rpf", TempDir("rpf9c1")))
            Check(rc.Notice!.StartsWith("toc_end 0x1000 hors du fichier : en-tête incohérent.") && rc.Notice.Contains("tronquée") && !rc.Notice.Contains("entièrement chiffrée"),
                "RPF9 tronqué : le bandeau annonce l'en-tête incohérent en premier, sans prétendre que l'archive est chiffrée");
        using (var rc = Open(reg, folder, "tiny_toc.rpf", TempDir("rpf9c2")))
            Check(rc.Notice!.StartsWith("toc_end 0x10 hors du fichier") && !rc.Notice.Contains("entièrement chiffrée"), "RPF9 avec toc_end < 0x40 : même message d'en-tête incohérent");
        using (var rc = Open(reg, folder, "empty_but_sound.rpf", TempDir("rpf9c3")))
            Check(rc.GetChildren("").Count == 0 && rc.Notice!.Contains("peut-être entièrement chiffrée") && !rc.Notice.Contains("en-tête incohérent"),
                "RPF9 à en-tête cohérent mais sans entrée : message habituel conservé (pas de faux diagnostic de troncature)");
        using (var rc = Open(reg, folder, "ok.rpf", TempDir("rpf9c4")))
            Check(rc.GetChildren("").Count == 1 && !rc.Notice!.Contains("incohérent"), "RPF9 sain : aucun message d'incohérence");

        // ---------------- P9-5 : sous-archives (signature 9FPR aux frontières de 4 Kio) ----------------
        var xml = Zlib("<root><item/></root>"u8.ToArray());
        var nested = Rpf9Indexer.Build(Layout(dir, "nested.rpf", 0x100, (0x1000, Magic9()), (0x2000, xml)), null, default, findRawAwc: false);
        Check(nested.Warnings.Any(w => w.Contains("1 signature(s) 9FPR") && w.Contains("0x1000") && w.Contains("non explorée")) && nested.Entries.Count == 1,
            "RPF9 : second en-tête à 0x1000 signalé comme sous-archive possible, le flux zlib voisin reste indexé");
        var two = Rpf9Indexer.Build(Layout(dir, "nested2.rpf", 0x100, (0x1000, Magic9()), (0x3000, Magic9()), (0x4000, xml)), null, default, findRawAwc: false);
        Check(two.Warnings.Any(w => w.Contains("2 signature(s) 9FPR") && w.Contains("0x1000") && w.Contains("0x3000")), "RPF9 : deux sous-archives possibles, offsets listés");
        var inToc = Rpf9Indexer.Build(Layout(dir, "nested_toc.rpf", 0x2000, (0x1000, Magic9()), (0x2000, xml)), null, default, findRawAwc: false);
        Check(!inToc.Warnings.Any(w => w.Contains("9FPR")), "RPF9 : octets 9FPR à l'intérieur de la table des matières ignorés (zone chiffrée)");
        var offGrid = Rpf9Indexer.Build(Layout(dir, "nested_grid.rpf", 0x100, (0x1010, Magic9()), (0x2000, xml)), null, default, findRawAwc: false);
        Check(!offGrid.Warnings.Any(w => w.Contains("9FPR")), "RPF9 : 9FPR hors frontière de 4 Kio (0x1010) non signalé : la règle ne vise que les frontières de 4 Kio");
        var noStream = Rpf9Indexer.Build(Layout(dir, "nested_nostream.rpf", 0x100, (0x1000, Magic9()), (0x8000, new byte[16])), null, default, findRawAwc: false);
        Check(noStream.Entries.Count == 0 && noStream.Warnings.Any(w => w.Contains("sans compression zlib")) && noStream.Warnings.Any(w => w.Contains("9FPR")),
            "RPF9 : sans aucun flux zlib, l'avertissement habituel et celui des sous-archives coexistent");
        Check(!Rpf9Indexer.Build(good, null, default, findRawAwc: false).Warnings.Any(w => w.Contains("9FPR")), "RPF9 sain : aucune signature de sous-archive signalée");

        // ---------------- P9-3 : octets couverts par aucun flux 78 DA ----------------
        var small = Zlib("petit flux 78 DA\n"u8.ToArray());
        var otherLevel = ZlibLevel(Rand(100_000, 11), CompressionLevel.Optimal);          // en-tête 78 9C : jamais repéré par l'indexeur
        Check(otherLevel[0] == 0x78 && otherLevel[1] == 0x9C, "préparation : flux zlib de niveau par défaut, en-tête 78 9C");
        var partial = Rpf9Indexer.Build(Layout(dir, "partial.rpf", 0x1000, (0x1000, small), (0x1100, otherLevel)), null, default, findRawAwc: false);
        Check(partial.Entries.Count == 1 && partial.Warnings.Any(w => w.Contains("ne sont couverts par aucun flux zlib 78 DA") && w.Contains("78 9C")),
            "RPF9 : un gros flux 78 9C n'est pas indexé et l'avertissement de couverture le dit (autres niveaux de compression)");
        var allDa = ZlibLevel(Rand(100_000, 12), CompressionLevel.SmallestSize);
        var full = Rpf9Indexer.Build(Layout(dir, "full.rpf", 0x1000, (0x1000, allDa)), null, default, findRawAwc: false);
        Check(full.Entries.Count == 1 && !full.Warnings.Any(w => w.Contains("ne sont couverts")), "RPF9 : archive entièrement couverte par des flux 78 DA, pas d'avertissement de couverture");
        var mostly = Rpf9Indexer.Build(Layout(dir, "mostly.rpf", 0x1000, (0x1000, allDa), (0x1000 + ((allDa.Length + 15) & ~15) + 0x10, ZlibLevel(Rand(8_000, 13), CompressionLevel.Optimal))), null, default, findRawAwc: false);
        Check(mostly.Entries.Count == 1 && !mostly.Warnings.Any(w => w.Contains("ne sont couverts")), "RPF9 : moins de 25 % d'octets hors flux -> pas d'avertissement (seuil)");
        var tinyPartial = Rpf9Indexer.Build(Layout(dir, "tiny_partial.rpf", 0x1000, (0x1000, small), (0x1100, ZlibLevel(Rand(5_000, 14), CompressionLevel.Optimal))), null, default, findRawAwc: false);
        Check(tinyPartial.Entries.Count == 1 && !tinyPartial.Warnings.Any(w => w.Contains("ne sont couverts")), "RPF9 : moins de 64 Kio de données -> pas d'avertissement de couverture (l'alignement suffit à l'expliquer)");

        try { Directory.Delete(dir, true); Directory.Delete(cacheDir, true); } catch (IOException) { }
    }
}
