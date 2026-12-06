using System.Buffers.Binary;
using System.IO.Compression;
using GtaAll.Core.Formats;
using GtaAll.Rage.Resources;
using static T;

/// <summary>
/// Ressources RAGE en deux pages (fiche P9-2) : pointeurs 0x5…/0x6…, règle du flux système supplémentaire, lecture flux par flux d'une
/// entrée RPF9 et découpage de bout en bout sur une archive synthétique. Données synthétiques seulement : ces tests prouvent la cohérence
/// du code avec la description tierce, pas la conformité avec les archives du jeu (voir RageResourceSplitter.SpecificationStatus).
/// </summary>
static class RageResourceTests
{
    internal static byte[] Zlib(byte[] data)
    {
        using var buffer = new MemoryStream();
        using (var z = new ZLibStream(buffer, CompressionLevel.SmallestSize, true)) z.Write(data);
        return buffer.ToArray();
    }

    /// <summary>Flux de motif croissant (aucun pointeur par accident : jamais quatre octets nuls de suite), avec des u64 posés où l'on veut.</summary>
    internal static byte[] Make(int length, byte pattern, params (int At, ulong Value)[] u64)
    {
        var bytes = new byte[length];
        for (int i = 0; i < length; i++) bytes[i] = (byte)(pattern + i);
        foreach (var (at, value) in u64) BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(at, 8), value);
        return bytes;
    }

    /// <summary>Premier flux d'une ressource : repère « 0DRP » à +0x10 (écrit « PRD0 » sur disque), pointeur de carte de pages à +0x08.</summary>
    internal static byte[] Head(int length, byte pattern, params (int At, ulong Value)[] u64)
    {
        var bytes = Make(length, pattern, u64);
        "0DRP"u8.CopyTo(bytes.AsSpan(0x10, 4));
        return bytes;
    }

    static bool Same(ReadOnlySpan<byte> actual, params byte[][] expected) => actual.SequenceEqual(expected.SelectMany(part => part).ToArray());

    static bool Throws<TEx>(Action action) where TEx : Exception
    {
        try { action(); return false; }
        catch (TEx) { return true; }
    }

    /// <summary>Archive RPF9 synthétique : en-tête de 0x40 octets, données dès 0x1000, flux zlib alignés sur 16 octets, ressources à « 4 Kio + 0x10 ».</summary>
    internal static string Archive(string path, (byte[][] Streams, bool Resource)[] entries)
    {
        var archive = new MemoryStream();
        var header = new byte[0x40];
        Rpf9Header.Magic.CopyTo(header, 0);
        BitConverter.GetBytes(0x1000u).CopyTo(header, 4);
        archive.Write(header);
        archive.Write(new byte[0x1000 - 0x40]);
        foreach (var (streams, resource) in entries)
        {
            if (resource) while (archive.Length % 0x1000 != 0x10) archive.WriteByte(0);
            foreach (var stream in streams)
            {
                while (archive.Length % 16 != 0) archive.WriteByte(0);
                archive.Write(Zlib(stream));
            }
        }
        File.WriteAllBytes(path, archive.ToArray());
        return path;
    }

    public static void Run()
    {
        // ---------------- pointeurs ----------------
        Check(RagePointer.TryParse(0x50000010, out var sys) && sys == new RagePointer(RagePage.System, 0x10) && sys.ToRaw() == 0x50000010,
            "RAGE : 0x50000010 -> page système, offset 0x10 (aller-retour exact)");
        Check(RagePointer.TryParse(0x6FFFFFFF, out var gfx) && gfx == new RagePointer(RagePage.Graphics, 0x0FFFFFFF),
            "RAGE : 0x6FFFFFFF -> page graphique, offset maximal sur 28 bits");
        Check(!RagePointer.TryParse(0, out _) && !RagePointer.TryParse(0x40000000, out _) && !RagePointer.TryParse(0x70000000, out _)
              && !RagePointer.TryParse(0x1_5000_0010, out _), "RAGE : 0, 0x4…, 0x7… et une valeur au-delà de 32 bits ne sont pas des pointeurs");

        // ---------------- trois flux dont un système supplémentaire ----------------
        byte[] s0 = Head(0x40, 0x00, (0x08, 0x50000020), (0x18, 0x50000048), (0x20, 0x60000010));   // 0x48 = flux 1 + 8 octets
        byte[] s1 = Make(0x30, 0xA0, (0x08, 0x60000020));
        byte[] s2 = Make(0x30, 0x10);
        var pages = RageResourceSplitter.Split(new[] { s0, s1, s2 });
        Check(pages.SystemPage.Length == 0x70 && Same(pages.SystemPage.Span, s0, s1) && Same(pages.GraphicsPage.Span, s2),
            "RAGE : trois flux -> page système = flux 0 + flux 1, page graphique = flux 2, dans l'ordre");
        Check(pages.SystemStreamCount == 2 && pages.GraphicsStreamCount == 1 && pages.Mode == RageSplitMode.Heuristic
              && pages.Streams[1].Page == RagePage.System && pages.Streams[1].ReachingPointers == 1 && pages.Streams[2].Page == RagePage.Graphics,
            "RAGE : rôles des flux (le flux 1 est ajouté sur la foi d'un pointeur qui l'atteint)");
        Check(pages.PageMapOffset == 0x20 && pages.Notes.Count == 0, "RAGE : offset de la carte de pages repéré (u64 à +0x08), aucune incohérence signalée");
        Check(pages.TryRead(0x60000010, 4, out var g) && Same(g.Span, s2[0x10..0x14]) && pages.TryRead(0x50000048, 4, out var e) && Same(e.Span, s1[8..12]),
            "RAGE : pointeurs résolus dans la bonne page (graphique : flux 2 ; système : flux 1 à la suite du flux 0)");
        Check(!pages.TryRead(0x60000030, 1, out _) && pages.TryRead(0x60000030, 0, out _) && !pages.TryRead(0x70000000, 1, out _) && !pages.TryRead(0x60000000, -1, out _),
            "RAGE : lecture hors page ou via une valeur qui n'est pas un pointeur refusée, jamais d'exception");

        // ---------------- sans flux système supplémentaire ----------------
        var plain = RageResourceSplitter.Split(new[] { Head(0x40, 0x00, (0x08, 0x50000020), (0x20, 0x60000044)), s1, s2 });
        Check(plain.SystemStreamCount == 1 && plain.GraphicsStreamCount == 2 && plain.GraphicsPage.Length == 0x60 && Same(plain.GraphicsPage.Span, s1, s2) && plain.Notes.Count == 0,
            "RAGE : aucun pointeur n'atteint le flux 1 -> il ouvre la page graphique avec le flux 2");
        var onlyGraphics = RageResourceSplitter.Split(new[] { Head(0x40, 0x00, (0x08, 0x50000020), (0x18, 0x60000048)), s1, s2 });
        Check(onlyGraphics.SystemStreamCount == 1, "RAGE : un pointeur 0x6… vers cette zone ne compte pas comme pointeur système");

        // ---------------- pointeur qui dépasse le flux suivant, pointeur non aligné ----------------
        var beyond = RageResourceSplitter.Split(new[] { Head(0x40, 0x00, (0x08, 0x50000020), (0x18, 0x50000000 + 0x40 + 0x30 + 5)), s1, s2 });
        Check(beyond.SystemStreamCount == 1 && beyond.Notes.Count == 1 && beyond.Notes[0].Contains("au-delà de la page système"),
            "RAGE : pointeur au-delà du flux suivant -> pas de flux supplémentaire, mais signalé comme hors page");
        var unaligned = RageResourceSplitter.Split(new[] { Head(0x40, 0x00, (0x08, 0x50000020), (0x1A, 0x50000048)), s1, s2 });
        Check(unaligned.SystemStreamCount == 1 && unaligned.Streams[1].Page == RagePage.Graphics,
            "RAGE : pointeur non aligné sur 4 octets ignoré (règle de la description tierce)");

        // ---------------- chaîne de deux flux système supplémentaires ----------------
        byte[] c0 = Head(0x40, 0x00, (0x08, 0x50000020), (0x18, 0x50000044));
        byte[] c1 = Make(0x30, 0xA0, (0x10, 0x50000078));          // 0x78 = flux 2 (qui commencerait à 0x70) + 8
        byte[] c2 = Make(0x20, 0x40);
        byte[] c3 = Make(0x20, 0x90);
        var chain = RageResourceSplitter.Split(new[] { c0, c1, c2, c3 });
        Check(chain.SystemStreamCount == 3 && Same(chain.SystemPage.Span, c0, c1, c2) && Same(chain.GraphicsPage.Span, c3) && chain.Streams[2].ReachingPointers == 1,
            "RAGE : un flux système supplémentaire peut en appeler un autre (pointeur du flux 1 vers le flux 2)");

        // ---------------- découpage imposé ----------------
        var forced = RageResourceSplitter.Split(new[] { s0, s1, s2 }, 1);
        Check(forced.Mode == RageSplitMode.Explicit && forced.SystemStreamCount == 1 && Same(forced.GraphicsPage.Span, s1, s2)
              && forced.Notes.Count == 1 && forced.Notes[0].Contains("au-delà de la page système"),
            "RAGE : découpage imposé à 1 flux système, et l'incohérence avec les pointeurs est signalée");
        var allSystem = RageResourceSplitter.Split(new[] { s0, s1, s2 }, 3);
        Check(allSystem.GraphicsPage.Length == 0 && allSystem.Notes.Any(n => n.Contains("graphique")), "RAGE : tout en système -> pointeurs graphiques signalés sans page graphique");
        Check(Throws<ArgumentOutOfRangeException>(() => RageResourceSplitter.Split(new[] { s0, s1, s2 }, 0))
              && Throws<ArgumentOutOfRangeException>(() => RageResourceSplitter.Split(new[] { s0, s1, s2 }, 4)), "RAGE : nombre de flux système imposé hors limites refusé");

        // ---------------- cas limites ----------------
        var single = RageResourceSplitter.Split(new[] { Head(0x20, 0x00, (0x08, 0x50000010)) });
        Check(single.SystemStreamCount == 1 && single.GraphicsPage.Length == 0 && single.Notes.Count == 0 && single.PageMapOffset == 0x10, "RAGE : un seul flux -> page système seule, page graphique vide");
        Check(Throws<InvalidDataException>(() => RageResourceSplitter.Split(new List<byte[]>())), "RAGE : ressource sans flux -> InvalidDataException");
        var tiny = RageResourceSplitter.Split(new[] { new byte[8] });
        Check(tiny.PageMapOffset == null && tiny.Notes.Count == 1 && tiny.Notes[0].Contains("trop courte"), "RAGE : flux de 8 octets -> aucune exception, note « trop courte »");
        var badMap = RageResourceSplitter.Split(new[] { Head(0x20, 0x00, (0x08, 0x70000000)) });
        var farMap = RageResourceSplitter.Split(new[] { Head(0x20, 0x00, (0x08, 0x50001000)) });
        Check(badMap.PageMapOffset == null && badMap.Notes.Any(n => n.Contains("carte de pages")) && farMap.PageMapOffset == null && farMap.Notes.Any(n => n.Contains("carte de pages")),
            "RAGE : pointeur de carte de pages invalide ou hors page -> non repéré, avec une note");

        // ---------------- de bout en bout : archive RPF9 -> index -> flux -> pages ----------------
        string dir = TempDir("rage");
        byte[] b0 = Head(0x30, 0x00, (0x08, 0x50000010));
        byte[] b1 = Make(0x20, 0x90);
        byte[] text = "hello rage\n"u8.ToArray();
        string archivePath = Archive(Path.Combine(dir, "pages.rpf"), new[] { (new[] { s0, s1, s2 }, true), (new[] { b0, b1 }, true), (new[] { text }, false) });
        var zs0 = Zlib(s0);
        Check(zs0[0] == 0x78 && zs0[1] == 0xDA, "préparation : flux zlib en-tête 78 DA, repérés par l'indexeur");
        var index = Rpf9Indexer.Build(archivePath, null, default, findRawAwc: false);
        Check(index.Entries.Count == 3 && index.Entries[0].Kind == EntryKind.Resource && index.Entries[0].StreamCount == 3
              && index.Entries[1].Kind == EntryKind.Resource && index.Entries[1].StreamCount == 2 && index.Entries[2].Kind == EntryKind.Text,
            "RPF9 synthétique : l'indexeur joint les 3 flux de la première ressource et les 2 de la seconde");
        var entryA = index.Entries[0];
        var streamsA = Rpf9EntryStreams.Read(archivePath, entryA);
        Check(streamsA.Count == 3 && streamsA[0].AsSpan().SequenceEqual(s0) && streamsA[1].AsSpan().SequenceEqual(s1) && streamsA[2].AsSpan().SequenceEqual(s2),
            "RPF9 : les trois flux de l'entrée sont relus séparément, dans l'ordre, octet pour octet");
        using (var exported = new MemoryStream())
        {
            Rpf9Exporter.CopyEntryTo(archivePath, entryA, exported, default);
            Check(Same(exported.ToArray(), streamsA.ToArray()), "RPF9 : la concaténation des flux relus égale l'export brut existant (exporteur inchangé)");
        }
        var pagesA = RageResourceSplitter.Split(streamsA);
        Check(pagesA.SystemStreamCount == 2 && Same(pagesA.SystemPage.Span, s0, s1) && Same(pagesA.GraphicsPage.Span, s2) && pagesA.PageMapOffset == 0x20,
            "RPF9 -> RAGE : la ressource à trois flux est reconstituée dans le bon ordre, avec ses deux pages");
        var pagesB = RageResourceSplitter.Split(Rpf9EntryStreams.Read(archivePath, index.Entries[1]));
        Check(pagesB.SystemStreamCount == 1 && Same(pagesB.SystemPage.Span, b0) && Same(pagesB.GraphicsPage.Span, b1),
            "RPF9 -> RAGE : la seconde ressource garde son flux graphique séparé (aucune fusion avec la première)");
        Check(Rpf9EntryStreams.Read(archivePath, index.Entries[2]).Single().AsSpan().SequenceEqual(text), "RPF9 : une entrée à un seul flux se relit aussi");

        // ---------------- lecteur : erreurs ----------------
        Check(Throws<NotSupportedException>(() => Rpf9EntryStreams.Read(archivePath, new Rpf9Entry { Kind = EntryKind.Awc, Offset = 0x2000, EndOffset = 0x2100 })),
            "RPF9 : entrée AWC sans flux zlib -> NotSupportedException");
        var staleCount = new Rpf9Entry { Offset = entryA.Offset, EndOffset = entryA.EndOffset, InflatedSize = entryA.InflatedSize, StreamCount = 2, Kind = entryA.Kind };
        var staleSize = new Rpf9Entry { Offset = entryA.Offset, EndOffset = entryA.EndOffset, InflatedSize = entryA.InflatedSize + 1, StreamCount = 3, Kind = entryA.Kind };
        Check(Throws<InvalidDataException>(() => Rpf9EntryStreams.Read(archivePath, staleCount)) && Throws<InvalidDataException>(() => Rpf9EntryStreams.Read(archivePath, staleSize)),
            "RPF9 : nombre de flux ou taille différents de l'index -> InvalidDataException (index périmé)");
        Check(Throws<InvalidDataException>(() => Rpf9EntryStreams.Read(archivePath, new Rpf9Entry { Offset = 0x1000, EndOffset = 1L << 40, StreamCount = 1 })),
            "RPF9 : entrée hors de l'archive -> InvalidDataException");
        var corrupted = File.ReadAllBytes(archivePath);
        corrupted[entryA.Offset + 0x10 + 10] ^= 0xFF;
        string corruptedPath = Path.Combine(dir, "corrupted.rpf");
        File.WriteAllBytes(corruptedPath, corrupted);
        Check(Throws<InvalidDataException>(() => Rpf9EntryStreams.Read(corruptedPath, entryA)), "RPF9 : flux zlib altéré -> InvalidDataException, pas de page à moitié lue");
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            Check(Throws<OperationCanceledException>(() => Rpf9EntryStreams.Read(archivePath, entryA, cancelled.Token)), "RPF9 : lecture annulable");
        }

        try { Directory.Delete(dir, true); } catch { }
    }
}
