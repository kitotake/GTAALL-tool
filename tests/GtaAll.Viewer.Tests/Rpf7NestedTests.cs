using GtaAll.Archives;
using GtaAll.Core.Resources;
using static Rpf7Synth;
using static T;

/// <summary>
/// RPF7 : lecture en place d'une archive imbriquée (fiche P7-6). Archives synthétiques uniquement : ces tests prouvent la
/// cohérence du code, pas la conformité avec les archives du jeu.
/// </summary>
static class Rpf7NestedTests
{
    public static void Run()
    {
        var dir = TempDir("rpf7imbrique");
        var a = "contenu de a.txt"u8.ToArray();
        var b = Enumerable.Range(0, 20_000).Select(i => (byte)(i % 7)).ToArray();
        var res = Enumerable.Range(0, 3000).Select(i => (byte)(i * 31)).ToArray();
        var c = "au fond"u8.ToArray();
        var deeper = Rpf7(new Entry("c.txt", c));
        var inner = Rpf7(new Entry("a.txt", a), new Entry("b.bin", b, Kind.Deflate), new Entry("r.ydr", res, Kind.Resource), new Entry("deeper.rpf", deeper));
        // Entrée qui vise 32 Kio après le début de cette petite archive : hors d'elle, mais encore dans le fichier hôte.
        var leaky = Rpf7(new Entry("fuite.bin", new byte[16]) { Sector = 64 });
        var outer = Rpf7(new Entry("inner.rpf", inner), new Entry("leaky.rpf", leaky), new Entry("remplissage.bin", Enumerable.Repeat((byte)0x5A, 65536).ToArray()),
            new Entry("compresse.rpf", inner, Kind.Deflate), new Entry("pas-une-archive.rpf", "PK pas un RPF"u8.ToArray()));
        var outerPath = Save(dir, "outer.rpf", outer);
        var standalonePath = Save(dir, "inner.rpf", inner);

        var cache = TempDir("rpf7imbrique_cache");
        var ctx = new ContainerOpenContext(cache);
        var provider = new Rpf9ContainerProvider();
        var cacheCopies = Path.Combine(cache, "nested");
        using var host = new Rpf7Container(outerPath);
        using var alone = new Rpf7Container(standalonePath);

        using var nested = provider.Open(host, Item(host, "inner.rpf"), ctx);
        Check(nested is Rpf7Container && !Directory.Exists(cacheCopies), "RPF7 imbriqué stocké : ouvert en place, rien n'est recopié dans le cache");
        Check(Listing(nested) == Listing(alone), "RPF7 imbriqué lu en place : même index (chemins, tailles, décalages) que la même archive seule sur disque");
        Check(Same(Read(nested, "a.txt"), a) && Same(Read(nested, "b.bin"), b) && Same(Read(nested, "r.ydr"), Resource(res)),
            "RPF7 imbriqué : contenus exacts (stocké, Deflate, ressource à taille lue dans son en-tête)");
        using var twice = provider.Open(nested, Item(nested, "deeper.rpf"), ctx);
        Check(Same(Read(twice, "c.txt"), c) && !Directory.Exists(cacheCopies), "RPF7 imbriqué deux fois : les décalages s'additionnent, toujours sans copie");
        Check(nested.DisplayName == "inner.rpf" && nested.SourceDirectory == host.SourceDirectory,
            "RPF7 imbriqué : son nom affiché, et le dossier de l'archive hôte reste interdit aux exports");
        Check(nested.Id != host.Id && twice.Id != nested.Id && nested.Id != alone.Id, "RPF7 imbriqué : identifiant de cache propre à chaque plage");

        using var leak = provider.Open(host, Item(host, "leaky.rpf"), ctx);
        var fuite = Item(leak, "fuite.bin");
        Check(fuite.Unavailable != null && Refused<InvalidDataException>(() => leak.OpenRead(fuite), out var why) && why.Contains("hors du fichier"),
            "RPF7 imbriqué : une entrée qui dépasse l'archive est refusée, les octets de l'hôte ne sont jamais lus");

        var ranges = (IFileRangeSource)host;
        Check(!ranges.TryGetFileRange(Item(host, "compresse.rpf"), out _, out _, out _)
            && !ranges.TryGetFileRange(new ResourceItem("inner.rpf", "inner.rpf", false), out _, out _, out _)
            && !((IFileRangeSource)nested).TryGetFileRange(Item(nested, "r.ydr"), out _, out _, out _),
            "plage en place refusée pour une entrée compressée, une ressource ou un élément étranger à l'archive");
        using var packed = provider.Open(host, Item(host, "compresse.rpf"), ctx);
        Check(Directory.Exists(cacheCopies) && Same(Read(packed, "a.txt"), a), "RPF7 imbriqué compressé : toujours extrait dans le cache, comme avant");
        Check(Refused<InvalidDataException>(() => provider.Open(host, Item(host, "pas-une-archive.rpf"), ctx), out _),
            "entrée .rpf sans signature RPF : refusée avec une erreur prévue");

        var movingPath = Save(dir, "tronquee.rpf", outer);
        using var moving = new Rpf7Container(movingPath);
        using var inside = provider.Open(moving, Item(moving, "inner.rpf"), ctx);
        using (var cut = new FileStream(movingPath, FileMode.Open)) cut.SetLength(600);
        Check(Refused<InvalidDataException>(() => inside.OpenRead(Item(inside, "a.txt")), out _), "archive hôte tronquée après ouverture : lecture imbriquée refusée");

        Check(Refused<InvalidDataException>(() => new Rpf7Container(outerPath, outer.Length - 8, 64, "x", default), out _)
            && Refused<InvalidDataException>(() => new Rpf7Container(outerPath, -1, 32, "x", default), out _),
            "plage demandée hors du fichier : refusée");
    }
}
