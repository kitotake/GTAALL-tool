using System.IO.Compression;
using System.Text.Json;
using GtaAll.BuiltIn;
using GtaAll.Core.Formats;
using GtaAll.Core.Resources;
using static T;

/// <summary>
/// Robustesse RPF9 : le cache d'index ne doit jamais empêcher d'ouvrir une archive (fiche P9-7), et une archive tronquée doit être
/// annoncée comme telle plutôt que comme « peut-être chiffrée » (fiche P9-9). Archives synthétiques uniquement.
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

        try { Directory.Delete(dir, true); Directory.Delete(cacheDir, true); } catch (IOException) { }
    }
}
