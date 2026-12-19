using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using GtaAll.Archives;
using GtaAll.BuiltIn;
using GtaAll.Core.Formats;
using GtaAll.Core.Resources;
using static T;

/// <summary>
/// Ce que l'index RPF9 v3 dit de chaque entrée : règle de jointure qui l'a formée (fiche P9-4, heuristique rendue visible) et nom interne
/// des ressources (fiches P9-1 et P9-8, d'après une description tierce non confirmée par le jeu). Archives synthétiques uniquement.
/// </summary>
static class Rpf9EntryInfoTests
{
    static byte[] Zlib(byte[] data)
    {
        using var buffer = new MemoryStream();
        using (var z = new ZLibStream(buffer, CompressionLevel.SmallestSize, true)) z.Write(data);
        return buffer.ToArray();
    }

    /// <summary>Archive à en-tête de 0x40 octets (toc_end = 0x1000) ; chaque flux est compressé puis posé à son offset.</summary>
    static string Place(string dir, string name, params (long At, byte[] Inflated)[] streams)
    {
        var compressed = streams.Select(s => (s.At, Data: Zlib(s.Inflated))).ToArray();
        var bytes = new byte[compressed.Max(c => c.At + c.Data.Length)];
        Rpf9Header.Magic.CopyTo(bytes, 0);
        BitConverter.GetBytes(0x1000u).CopyTo(bytes, 4);
        foreach (var (at, data) in compressed) data.CopyTo(bytes, (int)at);
        var path = Path.Combine(dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>Flux posés l'un derrière l'autre dès 0x1000, chacun aligné sur 16 octets (disposition d'une archive ordinaire).</summary>
    static string Seq(string dir, string name, params byte[][] inflated)
    {
        long at = 0x1000;
        var placed = new List<(long, byte[])>();
        foreach (var stream in inflated)
        {
            placed.Add((at, stream));
            at = (at + Zlib(stream).Length + 15) & ~15L;
        }
        return Place(dir, name, placed.ToArray());
    }

    static Rpf9Index Index(string path) => Rpf9Indexer.Build(path, null, default, findRawAwc: false);

    static byte[] Xml(string body = "<root><a/></root>") => Encoding.UTF8.GetBytes(body);

    /// <summary>Exactement 65 536 octets de texte : la taille qui déclenche la règle 1 (le flux suivant est joint quoi qu'il contienne).</summary>
    static byte[] Text65536()
    {
        var line = "ligne de texte\n"u8.ToArray();
        var bytes = new byte[65536];
        for (int i = 0; i < bytes.Length; i++) bytes[i] = line[i % line.Length];
        return bytes;
    }

    static byte[] Noise(int length, int seed) { var b = new byte[length]; new Random(seed).NextBytes(b); return b; }

    /// <summary>Ressource synthétique : « 0DRP » à +0x10 ; si <paramref name="name"/> est donné, pointeur de nom à +0xA8 et chaîne à <paramref name="nameAt"/>.</summary>
    static byte[] Resource(int length, string? name = null, ulong namePointer = 0x500000C0, int nameAt = 0xC0)
    {
        var bytes = new byte[length];
        for (int i = 0; i < length; i++) bytes[i] = (byte)(0x81 + i % 100);        // jamais d'octet nul : aucun pointeur par accident
        "0DRP"u8.CopyTo(bytes.AsSpan(0x10, 4));
        if (name != null && length >= 0xB0)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(0xA8, 8), namePointer);
            if (nameAt + name.Length < length)
            {
                Encoding.ASCII.GetBytes(name).CopyTo(bytes, nameAt);
                bytes[nameAt + name.Length] = 0;
            }
        }
        return bytes;
    }

    public static void Run()
    {
        var dir = TempDir("rpf9info");

        // ---------------- P9-4 : règle de jointure de chaque entrée ----------------
        var r1 = Index(Seq(dir, "rule1.rpf", Text65536(), Xml()));
        Check(r1.Entries.Count == 1 && r1.Entries[0].StreamCount == 2 && r1.Entries[0].JoinRules == 1 && r1.Entries[0].JoinedBy == "règle 1"
              && r1.JoinsByRule.SequenceEqual(new long[] { 1, 0, 0 }), "RPF9 règle 1 : le flux précédent fait 64 Kio -> le suivant est joint même s'il ressemble à un début de fichier");
        var r2 = Index(Seq(dir, "rule2.rpf", Xml(), Noise(300, 5)));
        Check(r2.Entries.Count == 1 && r2.Entries[0].JoinRules == 2 && r2.Entries[0].JoinedBy == "règle 2" && r2.JoinsByRule.SequenceEqual(new long[] { 0, 1, 0 }),
            "RPF9 règle 2 : un flux qui ne ressemble pas à un début de fichier est joint au précédent");
        var r3 = Index(Seq(dir, "rule3.rpf", Xml(), Resource(0x100)));
        Check(r3.Entries.Count == 1 && r3.Entries[0].JoinRules == 4 && r3.Entries[0].JoinedBy == "règle 3" && r3.JoinsByRule.SequenceEqual(new long[] { 0, 0, 1 }),
            "RPF9 règle 3 : une ressource qui n'est pas à « 4 Kio + 0x10 » est jointe au précédent");
        var both = Index(Seq(dir, "rule12.rpf", Text65536(), Noise(300, 6)));
        Check(both.Entries.Count == 1 && both.Entries[0].JoinRules == 3 && both.Entries[0].JoinedBy == "règles 1, 2" && both.JoinsByRule.SequenceEqual(new long[] { 1, 0, 0 }),
            "RPF9 règles 1 et 2 ensemble : l'entrée les cite toutes, le compteur n'en retient qu'une (la jointure compte une fois)");
        var apart = Index(Seq(dir, "apart.rpf", Xml(), Xml("<b/>")));
        Check(apart.Entries.Count == 2 && apart.Entries.All(e => e.JoinRules == 0 && e.JoinedBy == null) && apart.JoinsByRule.All(n => n == 0), "RPF9 : deux fichiers XML distincts restent deux entrées, aucune jointure");
        var aligned = Index(Place(dir, "aligned.rpf", (0x1000, Xml()), (0x2010, Resource(0x100))));
        Check(aligned.Entries.Count == 2 && aligned.Entries[1].Kind == EntryKind.Resource && aligned.Entries[1].JoinRules == 0, "RPF9 : une ressource à « 4 Kio + 0x10 » ouvre sa propre entrée");

        // faux positif voulu : deux fichiers distincts, le second a un début « bruité »
        var falsePositivePath = Seq(dir, "falsepositive.rpf", Xml("<config/>"), Noise(2000, 7));
        var falsePositive = Index(falsePositivePath);
        var container = new Rpf9Container(falsePositivePath, falsePositive);
        var item = container.GetChildren("").Single();
        Check(falsePositive.Entries.Count == 1 && falsePositive.Entries[0].StreamCount == 2 && item.Detail!.Contains("2 flux") && item.Detail.Contains("jointe par règle 2"),
            "RPF9 faux positif documenté : un fichier XML et un binaire distincts fusionnent, mais la jointure est affichée dans le détail de l'entrée");
        Check(container.Notice!.Contains("1 flux joint(s)") && container.Notice.Contains("règle 2, début non reconnaissable : 1") && container.Notice.Contains("peuvent avoir été fusionnés"),
            "RPF9 : le bandeau donne le compteur de jointures par règle");
        Check(!new Rpf9Container(Seq(dir, "nojoin.rpf", Xml(), Xml("<b/>")), apart).Notice!.Contains("flux joint"), "RPF9 : aucun bandeau de jointure quand rien n'a été joint");

        // ---------------- P9-1 / P9-8 : nom interne et type interne ----------------
        var rageObj = Resource(0x100, "mesh_a.#ft");
        rageObj.AsSpan(0x10, 4).Fill(0x90);                                                        // pas de « 0DRP »...
        BinaryPrimitives.WriteUInt64LittleEndian(rageObj.AsSpan(8, 8), 0x50000020);                // ... mais un pointeur système à +8 : RageObj
        var notAResource = Resource(0x100, "prop_box.#dr");
        notAResource.AsSpan(0x10, 4).Fill(0x90);
        notAResource[0] = (byte)'<';                                                               // un XML dont les octets ressemblent à un nom
        var noTerminator = Resource(0x100, "x.#dr");
        Array.Fill(noTerminator, (byte)'a', 0xC0, 0x40);
        var streams = new (long At, byte[] Inflated)[]
        {
            (0x2010, Resource(0x100, "prop_box.#dr")),                                  // 0 : nom valide
            (0x3010, Resource(0x100, "tex_set.#td")),                                   // 1 : autre type interne
            (0x4010, rageObj),                                                          // 2 : RageObj
            (0x5010, Resource(0x100, "prop_box.#dr", namePointer: 0x600000C0)),         // 3 : pointeur graphique
            (0x6010, Resource(0x100, "prop_box.#dr", namePointer: 0x500001FF)),         // 4 : pointeur hors du flux
            (0x7010, noTerminator),                                                     // 5 : pas de terminateur
            (0x8010, Resource(0x100, "ab\u0001c.#dr")),                                 // 6 : octet non imprimable
            (0x9010, Resource(0x100, "prop_box.dr")),                                   // 7 : sans « .# »
            (0xA010, Resource(0x100, "prop.#d")),                                       // 8 : suffixe d'une lettre
            (0xB010, Resource(0x100, "prop.#DR")),                                      // 9 : suffixe en majuscules
            (0xC010, Resource(0x100, ".#dr")),                                          // 10 : nom vide avant « .# »
            (0xD010, Resource(0x100, "x.#drawable")),                                   // 11 : suffixe trop long
            (0xE010, Resource(0xA0)),                                                   // 12 : flux trop court pour un pointeur de nom
            (0xF010, notAResource),                                                     // 13 : entrée XML : pas de lecture de nom
        };
        var namesPath = Place(dir, "names.rpf", streams);
        var names = Index(namesPath);
        var found = names.Entries.Select(e => e.InternalName).ToArray();
        Check(names.Entries.Count == 14 && names.Entries.Take(13).All(e => e.StreamCount == 1) && names.Entries[13].Kind == EntryKind.Xml, "préparation : 14 entrées indépendantes dans l'archive de noms");
        Check(found[0] == "prop_box.#dr" && names.Entries[0].InternalType == "dr", "RPF9 : nom interne « prop_box.#dr » relevé à +0xA8, type interne « dr »");
        Check(found[1] == "tex_set.#td" && names.Entries[1].InternalType == "td", "RPF9 : type interne « td » d'un autre nom");
        Check(names.Entries[2].Kind == EntryKind.RageObj && found[2] == "mesh_a.#ft" && names.Entries[2].InternalType == "ft", "RPF9 : le nom est aussi relevé pour un objet RAGE reconnu par son pointeur à +8");
        Check(found.Skip(3).Take(10).All(n => n == null), "RPF9 : pointeur graphique, hors flux, sans terminateur, non imprimable, mauvaise forme ou flux trop court -> aucun nom (jamais de faux nom)");
        Check(found[13] == null && names.Entries.Where(e => e.InternalName == null).All(e => e.InternalType == null), "RPF9 : le nom n'est lu que pour les ressources, pas pour un XML");

        var namesContainer = new Rpf9Container(namesPath, names);
        var first = namesContainer.GetChildren("")[0];
        Check(first.Detail == "prop_box.#dr · offset 0x2010" && first.Name.EndsWith(".resource.bin") && first.Path == first.Name && first.Name.Contains("0000002010"),
            "RPF9 : le nom interne s'affiche dans le détail ; le nom de l'élément et son chemin gardent l'identifiant par offset (clé stable)");
        Check(namesContainer.GetChildren("")[3].Detail == "offset 0x5010", "RPF9 : une entrée sans nom garde l'ancien détail (offset seul)");

        var joinedNamed = Index(Seq(dir, "joinednamed.rpf", Resource(0x100, "prop_box.#dr"), Noise(300, 8)));
        Check(joinedNamed.Entries.Count == 1 && joinedNamed.Entries[0].StreamCount == 2 && joinedNamed.Entries[0].InternalName == "prop_box.#dr",
            "RPF9 : une ressource à plusieurs flux garde le nom lu dans son premier flux");
        var joinedItem = new Rpf9Container(Path.Combine(dir, "joinednamed.rpf"), joinedNamed).GetChildren("").Single();
        Check(joinedItem.Detail == "prop_box.#dr · 2 flux · jointe par règle 2 · offset 0x1000", "RPF9 : détail complet d'une ressource nommée et jointe");

        // ---------------- index v3 : cache et migration ----------------
        Check(Rpf9Index.CurrentVersion == 3 && names.Version == 3, "RPF9 : index de version 3");
        var cache = TempDir("rpf9v3");
        IndexCache.Save(cache, names);
        var cacheFile = Directory.GetFiles(Path.Combine(cache, "index"), "*.json").Single();
        var json = File.ReadAllText(cacheFile);
        Check(json.Contains("\"InternalName\"") && !json.Contains("\"JoinRules\""), "RPF9 : le cache n'écrit le nom interne que s'il existe et JoinRules que s'il est non nul (index compact)");
        var back = IndexCache.TryLoad(cache, namesPath)!;
        Check(back.Entries[0].InternalName == "prop_box.#dr" && back.Entries[0].InternalType == "dr" && back.Entries[3].InternalName == null && back.JoinsByRule.Length == 3,
            "RPF9 : nom interne conservé par le cache d'index");
        var cache2 = TempDir("rpf9v3b");
        IndexCache.Save(cache2, falsePositive);
        var back2 = IndexCache.TryLoad(cache2, falsePositivePath)!;
        Check(back2.Entries[0].JoinRules == 2 && back2.JoinsByRule.SequenceEqual(new long[] { 0, 1, 0 }), "RPF9 : règles de jointure conservées par le cache d'index");

        var reg = new ResourceRegistry();
        BuiltInModules.RegisterAll(reg);
        using var folder = new FolderContainer(dir);
        var stale = Index(namesPath);
        stale.Version = 2;
        foreach (var entry in stale.Entries) entry.InternalName = null;
        var cache3 = TempDir("rpf9v2");
        IndexCache.Save(cache3, stale);
        var rpfItem = folder.GetChildren("").First(i => i.Name == "names.rpf");
        using (var reopened = reg.FindContainerProvider(rpfItem)!.Open(folder, rpfItem, new ContainerOpenContext(cache3)))
            Check(reopened.GetChildren("")[0].Detail!.StartsWith("prop_box.#dr") && IndexCache.TryLoad(cache3, namesPath)!.Version == 3,
                "RPF9 : un cache de version 2 est refait (le nom interne apparaît) puis réenregistré en version 3");

        try { Directory.Delete(dir, true); } catch (IOException) { }
    }
}
