using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using GtaAll.Core.Formats;
using GtaAll.Rage.Resources;
using static T;

// =====================================================================================================================
// STATUT : compilé et exécuté (SDK .NET 10.0.115, Linux, NVorbis/Concentus construits par tools/sandbox-setup.sh).
// Écrit d'abord sans dépôt ni compilateur, d'après les signatures de rage-series.mbox ; vérifié ensuite sur le dépôt réel :
//   - contre le code des patchs 1 à 5 (constantes MaxChainedStreams, MaxTrackedPointers et MaxTotalBytes remplacées par leurs valeurs
//     pour que le fichier compile) : 7 échecs, tous dans les sections « durcissement » et « correction » (note d'ambiguïté, ToRaw,
//     faux pointeur défait, chaîne limitée, pointeurs en surnombre, StreamCount = int.MaxValue -> OutOfMemoryException) ;
//     avec GTAALL_HEAVY_TESTS=1, un flux de 70 Mio compressés était rejeté comme « invalide » : 2 échecs de plus sur les cas lourds
//     en ne remplaçant que Rpf9EntryStreams ;
//   - contre le code du patch 6 : 0 échec (816 vérifications, 821 avec les cas lourds).
//
// PORTÉE : toutes les données sont SYNTHÉTIQUES. Ces tests vérifient la robustesse et le comportement du code face à des
// entrées pièges ; ils ne prouvent AUCUNE compatibilité avec les archives de GTA VI.
//
// Conventions :
//   Check(...)  = invariant qui doit tenir : un échec casse la suite.
//   Known(...)  = limite connue ou mesure de temps, informative : affiche [OK] ou [LIMITE CONNUE], ne casse pas la suite.
//                 Les mesures de temps y restent (une machine chargée ne doit pas casser la suite) ; la lecture quadratique est
//                 gardée par un Check à échelle plus grande (16 000 flux, borne de 3 s).
//   Les cas qui allouent des centaines de Mio ne tournent que si GTAALL_HEAVY_TESTS=1.
//
// Enregistrement dans tests/GtaAll.Viewer.Tests/Program.cs, à la suite de RageResourceTests :
//   Console.WriteLine("== Ressources RAGE (durcissement) =="); RageHardeningTests.Run();
// =====================================================================================================================
static class RageHardeningTests
{
    static bool Heavy => Environment.GetEnvironmentVariable("GTAALL_HEAVY_TESTS") == "1";

    static void Known(bool desired, string label) =>
        Console.WriteLine(desired ? $"  [OK ] {label}" : $"  [LIMITE CONNUE] {label}");

    // ---------------------------------------------------------------- aides (même esprit que RageResourceTests)

    static byte[] Zlib(byte[] data, CompressionLevel level = CompressionLevel.SmallestSize)
    {
        using var buffer = new MemoryStream();
        using (var z = new ZLibStream(buffer, level, true)) z.Write(data);
        return buffer.ToArray();
    }

    /// <summary>Motif croissant : jamais quatre octets nuls de suite, donc aucun pointeur par accident.</summary>
    static byte[] Make(int length, byte pattern, params (int At, ulong Value)[] u64)
    {
        var bytes = new byte[length];
        for (int i = 0; i < length; i++) bytes[i] = (byte)(pattern + i);
        foreach (var (at, value) in u64) BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(at, 8), value);
        return bytes;
    }

    static byte[] Head(int length, byte pattern, params (int At, ulong Value)[] u64)
    {
        var bytes = Make(length, pattern, u64);
        "0DRP"u8.CopyTo(bytes.AsSpan(0x10, 4));
        return bytes;
    }

    static bool Same(ReadOnlySpan<byte> actual, params byte[][] expected) =>
        actual.SequenceEqual(expected.SelectMany(part => part).ToArray());

    static bool Throws<TEx>(Action action) where TEx : Exception
    {
        try { action(); return false; }
        catch (TEx) { return true; }
    }

    static string Describe(Action action)
    {
        try { action(); return "aucune exception"; }
        catch (Exception e) { return e.GetType().Name + " : " + e.Message; }
    }

    /// <summary>Archive RPF9 synthétique, identique à celle de RageResourceTests (en-tête 0x40, données dès 0x1000, ressources à 4 Kio + 0x10).</summary>
    static string Archive(string path, (byte[][] Streams, bool Resource)[] entries)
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

    /// <summary>Écrit des flux zlib déjà compressés l'un après l'autre (alignés sur 16 octets) et renvoie une entrée construite à la main,
    /// sans passer par l'indexeur : on teste Rpf9EntryStreams seul, indépendamment des heuristiques et des fenêtres de l'indexeur.</summary>
    static Rpf9Entry WriteRaw(string path, byte[][] compressedStreams, int inflatedTotal)
    {
        using var file = File.Create(path);
        file.Write(new byte[0x1000]);
        long first = file.Position, last = first;
        foreach (var stream in compressedStreams)
        {
            while (file.Position % 16 != 0) file.WriteByte(0);
            file.Write(stream);
            last = file.Position;
        }
        return new Rpf9Entry { Offset = first, EndOffset = last, InflatedSize = inflatedTotal, StreamCount = compressedStreams.Length, Kind = EntryKind.Resource };
    }

    // ---------------------------------------------------------------- point d'entrée

    public static void Run()
    {
        PointerLookalikeData();
        MisSplit();
        ManyStreams();
        NoGraphicsPage();
        InvalidAndExtreme();
        Fuzz();
        StaleIndexAndCorruption();
        EntryStreamsCost();
        CorrectionsRegression();
        if (Heavy) HeavyCases();
        else Console.WriteLine("  [IGNORÉ] cas lourds (allocations de centaines de Mio) : définir GTAALL_HEAVY_TESTS=1 pour les lancer");
    }

    // ---------------------------------------------------------------- 1. données qui ressemblent à des pointeurs

    static void PointerLookalikeData()
    {
        // Zone du flux 1 = [0x40, 0x70). Un « hash » 0x50000050 suivi de 4 octets nuls (remplissage) posé en 0x28 est
        // octet pour octet identique à un vrai pointeur système : aucune règle locale ne peut les distinguer.
        byte[] hashy = Head(0x40, 0x00, (0x08, 0x50000020), (0x28, 0x0000000050000050UL));
        var absorbed = RageResourceSplitter.Split(new[] { hashy, Make(0x30, 0xA0), Make(0x30, 0x10) });
        Check(absorbed.SystemStreamCount == 2,
            "RAGE durcissement : CARACTÉRISATION : une donnée 0x50000050 + mot nul est prise pour un pointeur, le flux graphique est absorbé " +
            "à tort (limite connue de la règle ; inverser l'assertion une fois la règle durcie)");

        // Mot haut non nul : 0x00000001_50000050 n'est pas un pointeur 32 bits utile -> ne doit jamais compter.
        byte[] highSet = Head(0x40, 0x00, (0x08, 0x50000020), (0x28, 0x0000000150000050UL));
        Check(RageResourceSplitter.Split(new[] { highSet, Make(0x30, 0xA0), Make(0x30, 0x10) }).SystemStreamCount == 1,
            "RAGE durcissement : valeur 64 bits au mot haut non nul ignorée");

        // Offset maximal sur 28 bits : visé hors de toute page -> pas d'absorption, mais signalé.
        byte[] far = Head(0x40, 0x00, (0x08, 0x50000020), (0x28, 0x000000005FFFFFF0UL));
        var farPages = RageResourceSplitter.Split(new[] { far, Make(0x30, 0xA0), Make(0x30, 0x10) });
        Check(farPages.SystemStreamCount == 1 && farPages.Notes.Any(n => n.Contains("au-delà de la page système")),
            "RAGE durcissement : pointeur 0x5FFFFFF0 -> aucune absorption, noté hors page");

        // Fenêtre de 64 Kio (taille d'un bloc compressé quand l'indexeur joint par la règle 1) : un seul faux pointeur suffit déjà.
        var big = new byte[0x10000];
        for (int i = 0; i < big.Length; i++) big[i] = (byte)(0x11 + i);
        BinaryPrimitives.WriteUInt64LittleEndian(big.AsSpan(0x08, 8), 0x50000020);
        BinaryPrimitives.WriteUInt64LittleEndian(big.AsSpan(0x100, 8), 0x0000000050000000UL + 0x10000 + 0x8000);   // donnée, au milieu du bloc suivant
        var chunks = RageResourceSplitter.Split(new[] { big, Make(0x10000, 0x33), Make(0x10000, 0x44) });
        Known(chunks.SystemStreamCount == 1,
            "RAGE durcissement : un faux pointeur dans un bloc de 64 Kio n'absorbe pas le bloc suivant (seuil actuel : 1 pointeur suffit)");
    }

    // ---------------------------------------------------------------- 2. pages mal découpées

    static void MisSplit()
    {
        // Vrai découpage : système = flux 0 (0x40), graphique = flux 1 + flux 2 (0x60). Le pointeur graphique 0x60000040 est valide.
        // Le pointeur 0x50000050 dans le flux 0 est un faux positif : il fait absorber le flux 1.
        byte[] s0 = Head(0x40, 0x00, (0x08, 0x50000020), (0x18, 0x50000050), (0x20, 0x60000040));
        byte[] s1 = Make(0x30, 0xA0), s2 = Make(0x30, 0x10);

        var heuristic = RageResourceSplitter.Split(new[] { s0, s1, s2 });
        Check(heuristic.SystemStreamCount == 2 && heuristic.Notes.Any(n => n.Contains("au-delà de la page graphique")),
            "RAGE durcissement : un découpage faux est au moins DÉTECTÉ (le pointeur graphique 0x60000040 sort de la page graphique réduite)");

        // Échoue avant le patch 6 : aucune note d'ambiguïté n'existait.
        Check(heuristic.Notes.Any(n => n.Contains("ambigu")),
            "RAGE durcissement : quand le recoupement ne tranche pas (1 pointeur hors page dans chaque découpage), l'ambiguïté est signalée");

        var forced = RageResourceSplitter.Split(new[] { s0, s1, s2 }, 1);
        Check(forced.Mode == RageSplitMode.Explicit && forced.SystemStreamCount == 1 && Same(forced.GraphicsPage.Span, s1, s2)
              && !forced.Notes.Any(n => n.Contains("au-delà de la page graphique")),
            "RAGE durcissement : le découpage imposé corrige le cas et le pointeur graphique redevient valide");
        Check(forced.TryRead(0x60000040, 4, out var viaForced) && Same(viaForced.Span, s2[0x10..0x14]),
            "RAGE durcissement : après correction, 0x60000040 lit bien dans le flux 2");
    }

    // ---------------------------------------------------------------- 3. plusieurs flux système et graphiques

    static void ManyStreams()
    {
        // Chaîne de 4 flux système (zones : s1 [0x40,0x70), s2 [0x70,0xA0), s3 [0xA0,0xD0), g0 [0xD0,0x100)) puis 3 flux graphiques.
        byte[] s0 = Head(0x40, 0x00, (0x08, 0x50000020), (0x18, 0x50000048));
        byte[] s1 = Make(0x30, 0xA0, (0x08, 0x50000078));
        byte[] s2 = Make(0x30, 0x20, (0x08, 0x500000A8));
        byte[] s3 = Make(0x30, 0x30);
        byte[] g0 = Make(0x30, 0x40), g1 = Make(0x30, 0x50), g2 = Make(0x30, 0x60);
        var streams = new[] { s0, s1, s2, s3, g0, g1, g2 };

        var pages = RageResourceSplitter.Split(streams);
        Check(pages.SystemStreamCount == 4 && pages.GraphicsStreamCount == 3 && Same(pages.SystemPage.Span, s0, s1, s2, s3)
              && Same(pages.GraphicsPage.Span, g0, g1, g2) && pages.Streams.Count == 7,
            "RAGE durcissement : 4 flux système chaînés + 3 flux graphiques, pages assemblées dans l'ordre");
        Check(pages.Streams.Take(4).All(r => r.Page == RagePage.System) && pages.Streams.Skip(4).All(r => r.Page == RagePage.Graphics)
              && pages.Streams[1].ReachingPointers >= 1 && pages.Streams[3].ReachingPointers >= 1,
            "RAGE durcissement : rôles et pointeurs d'accès de la chaîne");

        var explicitPages = RageResourceSplitter.Split(streams, 4);
        Check(Same(explicitPages.SystemPage.Span, s0, s1, s2, s3) && Same(explicitPages.GraphicsPage.Span, g0, g1, g2) && explicitPages.Notes.Count == 0,
            "RAGE durcissement : le découpage imposé à 4 donne les mêmes pages que la règle sur ce cas");

        // Rupture de chaîne : s2 ne vise plus s3 -> s3 devient graphique.
        byte[] s2Broken = Make(0x30, 0x20);
        var broken = RageResourceSplitter.Split(new[] { s0, s1, s2Broken, s3, g0, g1, g2 });
        Check(broken.SystemStreamCount == 3 && broken.GraphicsStreamCount == 4,
            "RAGE durcissement : la chaîne s'arrête au premier flux qu'aucun pointeur n'atteint");
    }

    // ---------------------------------------------------------------- 4. sans page graphique

    static void NoGraphicsPage()
    {
        var single = RageResourceSplitter.Split(new[] { Head(0x40, 0x00, (0x08, 0x50000020)) });
        Check(single.GraphicsPage.Length == 0 && single.GraphicsStreamCount == 0 && single.SystemStreamCount == 1,
            "RAGE durcissement : un seul flux -> page graphique vide");
        Check(!single.TryRead(0x60000000, 1, out _) && single.TryRead(0x60000000, 0, out _),
            "RAGE durcissement : page graphique vide -> lecture de 1 octet refusée, de 0 octet acceptée, sans exception");

        // Tous les flux sont atteints par la chaîne : rien ne reste pour la page graphique.
        byte[] a = Head(0x40, 0x00, (0x08, 0x50000020), (0x18, 0x50000048));
        byte[] b = Make(0x30, 0xA0);
        var allSystem = RageResourceSplitter.Split(new[] { a, b });
        Check(allSystem.SystemStreamCount == 2 && allSystem.GraphicsPage.Length == 0 && allSystem.GraphicsStreamCount == 0,
            "RAGE durcissement : chaîne couvrant tous les flux -> page graphique vide");

        var allExplicit = RageResourceSplitter.Split(new[] { a, b }, 2);
        Check(allExplicit.GraphicsPage.Length == 0 && allExplicit.SystemStreamCount == 2,
            "RAGE durcissement : découpage imposé à N flux -> page graphique vide");
    }

    // ---------------------------------------------------------------- 5. données invalides et tailles extrêmes

    static void InvalidAndExtreme()
    {
        Check(Throws<InvalidDataException>(() => RageResourceSplitter.Split(new List<byte[]>())), "RAGE durcissement : liste de flux vide refusée");
        Check(Throws<ArgumentNullException>(() => RageResourceSplitter.Split(null!)), "RAGE durcissement : liste null refusée");
        Check(Throws<ArgumentException>(() => RageResourceSplitter.Split(new byte[][] { Make(8, 0), null! })), "RAGE durcissement : flux null refusé");
        var two = new[] { Make(0x40, 0), Make(0x40, 1) };
        Check(Throws<ArgumentOutOfRangeException>(() => RageResourceSplitter.Split(two, 0))
              && Throws<ArgumentOutOfRangeException>(() => RageResourceSplitter.Split(two, 3)),
            "RAGE durcissement : découpage imposé hors de [1 ; nombre de flux] refusé");

        var tiny = RageResourceSplitter.Split(new[] { Make(0x0F, 0) });
        Check(tiny.PageMapOffset == null && tiny.Notes.Any(n => n.Contains("trop courte")), "RAGE durcissement : page système de 15 octets -> note, pas d'exception");
        var empty = RageResourceSplitter.Split(new[] { Array.Empty<byte>() });
        Check(empty.SystemPage.Length == 0 && empty.PageMapOffset == null, "RAGE durcissement : flux de 0 octet toléré");

        var atEnd = RageResourceSplitter.Split(new[] { Head(0x40, 0, (0x08, 0x50000040)) });
        Check(atEnd.PageMapOffset == null && atEnd.Notes.Any(n => n.Contains("carte de pages")),
            "RAGE durcissement : pointeur de carte de pages égal à la longueur de la page (hors page) refusé");

        var page = RageResourceSplitter.Split(new[] { Head(0x40, 0, (0x08, 0x50000020)) });
        Check(!page.TryRead(0x5FFFFFFF, int.MaxValue, out _) && !page.TryRead(new RagePointer(RagePage.System, -1), 1, out _)
              && !page.TryRead(0x50000000, -1, out _), "RAGE durcissement : TryRead sans débordement ni exception (longueur extrême, offset négatif)");

        // Échoue avant le patch 6 : ToRaw renvoyait 0x70000000|… sans contrôle (0x50000000 | 0x20000000 = 0x70000000, plus un pointeur).
        Check(Throws<InvalidOperationException>(() => new RagePointer(RagePage.System, 0x20000000).ToRaw())
              && Throws<InvalidOperationException>(() => new RagePointer(RagePage.Graphics, -1).ToRaw())
              && new RagePointer(RagePage.System, 0x0FFFFFFF).ToRaw() == 0x5FFFFFFF
              && new RagePointer(RagePage.System, -1).ToString().Contains("hors"),
            "RAGE durcissement : RagePointer.ToRaw refuse un offset hors des 28 bits, ToString ne lève jamais");
    }

    static void Fuzz()
    {
        var rnd = new Random(0xBEEF);
        int failures = 0;
        for (int iteration = 0; iteration < 400; iteration++)
        {
            int n = rnd.Next(1, 7);
            var streams = new byte[n][];
            long total = 0;
            for (int i = 0; i < n; i++)
            {
                streams[i] = new byte[rnd.Next(0, 2049)];
                rnd.NextBytes(streams[i]);
                total += streams[i].Length;
                if (streams[i].Length >= 16 && rnd.Next(3) == 0)   // pose volontairement des pointeurs plausibles
                    BinaryPrimitives.WriteUInt64LittleEndian(streams[i].AsSpan(rnd.Next(0, streams[i].Length / 8) * 8, 8),
                        (rnd.Next(2) == 0 ? 0x50000000UL : 0x60000000UL) | (uint)rnd.Next(0, 0x1000));
            }
            try
            {
                var heuristic = RageResourceSplitter.Split(streams);
                var forced = RageResourceSplitter.Split(streams, rnd.Next(1, n + 1));
                foreach (var pages in new[] { heuristic, forced })
                    if (pages.SystemPage.Length + pages.GraphicsPage.Length != total || pages.Streams.Count != n
                        || pages.SystemStreamCount < 1 || pages.SystemStreamCount > n || pages.Notes == null) failures++;
            }
            catch (Exception) { failures++; }
        }
        Check(failures == 0, $"RAGE durcissement : 400 ressources aléatoires (graine fixe) -> aucune exception, longueurs conservées, rôles cohérents ({failures} échec(s))");
    }

    // ---------------------------------------------------------------- 6. index périmé, archive tronquée ou corrompue

    static void StaleIndexAndCorruption()
    {
        string dir = TempDir("ragehard");
        try
        {
            byte[] a0 = Head(0x40, 0x00, (0x08, 0x50000020), (0x18, 0x50000048));
            byte[] a1 = Make(0x30, 0xA0), a2 = Make(0x30, 0x10);
            string path = Path.Combine(dir, "a.rpf");
            Archive(path, new[] { (new[] { a0, a1, a2 }, true) });
            byte[] original = File.ReadAllBytes(path);

            var index = Rpf9Indexer.Build(path, null, default, findRawAwc: false);
            if (index.Entries.Count != 1 || index.Entries[0].StreamCount != 3)
            {
                Check(false, "RAGE durcissement : préconditions (l'indexeur doit voir 1 entrée de 3 flux sur l'archive synthétique) non remplies");
                return;
            }
            var entry = index.Entries[0];

            var baseline = Rpf9EntryStreams.Read(path, entry);
            Check(baseline.Count == 3 && Same(baseline[0], a0) && Same(baseline[1], a1) && Same(baseline[2], a2),
                "RAGE durcissement : lecture de référence flux par flux identique aux flux d'origine");

            // Archive modifiée après indexation : un flux a changé de taille.
            Archive(path, new[] { (new[] { a0, Make(0x50, 0xA0), a2 }, true) });
            Check(Throws<InvalidDataException>(() => Rpf9EntryStreams.Read(path, entry)),
                "RAGE durcissement : archive modifiée (taille d'un flux changée) après indexation -> InvalidDataException (index périmé)");

            // Archive modifiée à tailles égales : non détectable par Rpf9EntryStreams seul.
            Archive(path, new[] { (new[] { a0, Make(0x30, 0xB0), a2 }, true) });
            Known(Throws<InvalidDataException>(() => Rpf9EntryStreams.Read(path, entry)),
                "RAGE durcissement : modification à tailles égales détectée (sinon l'appelant doit comparer ArchiveLength/LastWriteTicks de l'index)");

            // Archive tronquée en plein dernier flux.
            File.WriteAllBytes(path, original.AsSpan(0, (int)entry.EndOffset - 5).ToArray());
            Check(Throws<InvalidDataException>(() => Rpf9EntryStreams.Read(path, entry)),
                "RAGE durcissement : archive tronquée après indexation -> InvalidDataException, pas d'IndexOutOfRange");

            // Données corrompues au milieu du deuxième flux.
            var corrupted = (byte[])original.Clone();
            long middle = entry.Offset + (entry.EndOffset - entry.Offset) / 2;
            for (int i = 0; i < 8; i++) corrupted[middle + i] ^= 0xFF;
            File.WriteAllBytes(path, corrupted);
            Check(Throws<InvalidDataException>(() => Rpf9EntryStreams.Read(path, entry)),
                "RAGE durcissement : flux zlib corrompu détecté (" + Describe(() => Rpf9EntryStreams.Read(path, entry)) + ")");

            // Entrées d'index aberrantes.
            File.WriteAllBytes(path, original);
            Check(Throws<InvalidDataException>(() => Rpf9EntryStreams.Read(path, new Rpf9Entry { Offset = -16, EndOffset = 64, StreamCount = 1 })),
                "RAGE durcissement : offset négatif refusé");
            Check(Throws<InvalidDataException>(() => Rpf9EntryStreams.Read(path, new Rpf9Entry { Offset = 0x2000, EndOffset = 0x2000, StreamCount = 1 })),
                "RAGE durcissement : entrée vide (EndOffset == Offset) refusée");
            Check(Throws<InvalidDataException>(() => Rpf9EntryStreams.Read(path, new Rpf9Entry { Offset = entry.Offset, EndOffset = original.Length + 1, StreamCount = 3 })),
                "RAGE durcissement : EndOffset au-delà du fichier refusé");
            Check(Throws<NotSupportedException>(() => Rpf9EntryStreams.Read(path, new Rpf9Entry { Offset = entry.Offset, EndOffset = entry.EndOffset, StreamCount = 0 })),
                "RAGE durcissement : entrée sans flux zlib (AWC) -> NotSupportedException");
            Check(Throws<ArgumentNullException>(() => Rpf9EntryStreams.Read(null!, entry)) && Throws<ArgumentNullException>(() => Rpf9EntryStreams.Read(path, null!)),
                "RAGE durcissement : arguments null refusés");
            Check(Throws<OperationCanceledException>(() => Rpf9EntryStreams.Read(path, entry, new CancellationToken(true))),
                "RAGE durcissement : annulation respectée");

            var wrongInflated = new Rpf9Entry { Offset = entry.Offset, EndOffset = entry.EndOffset, StreamCount = 3, InflatedSize = entry.InflatedSize + 1 };
            Check(Throws<InvalidDataException>(() => Rpf9EntryStreams.Read(path, wrongInflated)),
                "RAGE durcissement : taille décompressée de l'index différente de celle relue -> InvalidDataException");

            File.Delete(path);
            Check(Throws<FileNotFoundException>(() => Rpf9EntryStreams.Read(path, entry)),
                "RAGE durcissement : archive supprimée après indexation -> FileNotFoundException (distincte de « index périmé »)");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    // ---------------------------------------------------------------- 7. coût de relecture d'une entrée très fragmentée

    static void EntryStreamsCost()
    {
        string dir = TempDir("ragehard");
        try
        {
            // 1 500 flux de 1 Kio incompressibles dans UNE entrée. Rpf9EntryStreams relit, à chaque flux, jusqu'à « octets restants + 16 »
            // (plafonné à 64 Mio) : lecture quadratique en nombre de flux.
            var rnd = new Random(7);
            var compressed = new byte[1500][];
            for (int i = 0; i < compressed.Length; i++)
            {
                var data = new byte[1024];
                rnd.NextBytes(data);
                compressed[i] = Zlib(data);
            }
            string path = Path.Combine(dir, "many.rpf");
            var entry = WriteRaw(path, compressed, 1500 * 1024);

            var timer = Stopwatch.StartNew();
            var streams = Rpf9EntryStreams.Read(path, entry);
            timer.Stop();
            Check(streams.Count == 1500, "RAGE durcissement : 1 500 flux relus un à un");
            Console.WriteLine($"  [INFO] relecture de 1 500 flux : {timer.Elapsed.TotalMilliseconds:N0} ms");
            Known(timer.Elapsed < TimeSpan.FromSeconds(2), "relecture de 1 500 flux de 1 Kio en moins de 2 s (lecture en O(n²) si le tampon couvre toute l'entrée)");

            // Garde du coût à une échelle où la lecture quadratique se voit : 16 000 flux de 1 Kio (16 Mo). Avec un tampon couvrant tout le reste
            // de l'entrée à chaque flux, l'ancien lecteur relisait environ 130 Go (mesuré : 123 ms pour 1 500 flux, 2,9 s pour 8 000, plus de 10 s
            // pour 16 000) ; la fenêtre adaptative lit quelques Mo (mesuré : 208 ms pour 8 000 flux).
            {
                var many = new byte[16000][];
                var generator = new Random(11);
                for (int i = 0; i < many.Length; i++)
                {
                    var data = new byte[1024];
                    generator.NextBytes(data);
                    many[i] = Zlib(data);
                }
                string manyPath = Path.Combine(dir, "many16000.rpf");
                var manyEntry = WriteRaw(manyPath, many, 16000 * 1024);
                var scale = Stopwatch.StartNew();
                var read = Rpf9EntryStreams.Read(manyPath, manyEntry);
                scale.Stop();
                Console.WriteLine($"  [INFO] relecture de 16 000 flux : {scale.Elapsed.TotalMilliseconds:N0} ms");
                Check(read.Count == 16000 && scale.Elapsed < TimeSpan.FromSeconds(3),
                    "RAGE durcissement : 16 000 flux relus en moins de 3 s (coût proportionnel à la taille de chaque flux, pas à celle du reste de l'entrée)");

                // Le même parcours sert l'export brut (Rpf9Exporter.CopyEntryTo) et la source de pages RAGE : il doit être linéaire pour eux aussi.
                var export = Stopwatch.StartNew();
                Rpf9Exporter.CopyEntryTo(manyPath, manyEntry, Stream.Null, default);
                export.Stop();
                Console.WriteLine($"  [INFO] export brut de 16 000 flux : {export.Elapsed.TotalMilliseconds:N0} ms");
                Check(export.Elapsed < TimeSpan.FromSeconds(3), "RPF9 export brut (Rpf9Exporter.CopyEntryTo) : 16 000 flux exportés en moins de 3 s (même parcours linéaire)");
            }

            // L'index annonce 10 flux, le fichier en contient 1 500 : refus attendu, idéalement dès le 11e flux.
            var lying = new Rpf9Entry { Offset = entry.Offset, EndOffset = entry.EndOffset, StreamCount = 10, InflatedSize = entry.InflatedSize };
            timer.Restart();
            bool refused = Throws<InvalidDataException>(() => Rpf9EntryStreams.Read(path, lying));
            timer.Stop();
            Check(refused, "RAGE durcissement : nombre de flux supérieur à l'index -> InvalidDataException");
            Known(timer.Elapsed < TimeSpan.FromMilliseconds(100), $"refus anticipé dès que le nombre de flux dépasse l'index ({timer.Elapsed.TotalMilliseconds:N0} ms ; la vérification n'a lieu qu'après la boucle)");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }


    // ---------------------------------------------------------------- 9. corrections du patch 6 (doivent échouer avant, réussir après)

    static void CorrectionsRegression()
    {
        // 9.1 Le recoupement défait un flux « système » quand les pointeurs graphiques le contredisent.
        // Faux pointeur 0x50000050 dans la zone du flux 1, mais deux VRAIS pointeurs graphiques (0x40 et 0x48) ne tiennent que si le flux 1 est graphique.
        byte[] s0 = Head(0x40, 0x00, (0x08, 0x50000020), (0x18, 0x50000050), (0x20, 0x60000040), (0x28, 0x60000048));
        byte[] s1 = Make(0x30, 0xA0), s2 = Make(0x30, 0x10);
        var undone = RageResourceSplitter.Split(new[] { s0, s1, s2 });
        Check(undone.SystemStreamCount == 1 && Same(undone.GraphicsPage.Span, s1, s2) && undone.Notes.Any(n => n.Contains("écarté"))
              && !undone.Notes.Any(n => n.Contains("au-delà de la page graphique")),
            "RAGE correction : un flux système ajouté sur la foi d'un faux pointeur est défait quand il met deux pointeurs graphiques hors page " +
            "(avant : SystemStreamCount == 2)");
        Check(undone.TryRead(0x60000040, 4, out var viaGfx) && Same(viaGfx.Span, s2[0x10..0x14]),
            "RAGE correction : après recoupement, 0x60000040 lit dans le flux 2");

        // 9.2 Chaîne plus longue que MaxChainedStreams : arrêt borné et signalé.
        int n = RageResourceSplitter.MaxChainedStreams + 44;
        var chain = new byte[n][];
        for (int i = 0; i < n; i++)
            chain[i] = Make(0x20, (byte)i, (0x08, 0x50000000UL + (ulong)((i + 1) * 0x20 + 8)));   // chaque flux vise la zone du suivant
        var capped = RageResourceSplitter.Split(chain);
        Check(capped.SystemStreamCount == RageResourceSplitter.MaxChainedStreams && capped.Notes.Any(note => note.Contains("flux système chaînés")),
            "RAGE correction : chaîne de " + n + " flux limitée à MaxChainedStreams avec une note (avant : " + n + " flux système)");

        // 9.3 Pointeurs candidats en surnombre : retenus jusqu'à MaxTrackedPointers, le reste compté et signalé.
        int candidates = RageResourceSplitter.MaxTrackedPointers + 1000;
        var flood = new byte[candidates * 8];
        for (int i = 0; i < candidates; i++) BinaryPrimitives.WriteUInt64LittleEndian(flood.AsSpan(i * 8, 8), 0x50000010);
        var saturated = RageResourceSplitter.Split(new[] { flood });
        Check(saturated.Notes.Any(note => note.Contains("ignoré(s)")),
            "RAGE correction : plus de MaxTrackedPointers pointeurs candidats -> les surnuméraires sont signalés (avant : listes non bornées, aucune note)");

        // 9.4 Index qui annonce un nombre de flux absurde : refus propre, pas de liste de plusieurs Gio.
        string dir = TempDir("ragehard-fix");
        try
        {
            var compressed = new[] { Zlib(Make(0x40, 1)), Zlib(Make(0x40, 2)), Zlib(Make(0x40, 3)) };
            string path = Path.Combine(dir, "x.rpf");
            var real = WriteRaw(path, compressed, 0xC0);
            var absurd = new Rpf9Entry { Offset = real.Offset, EndOffset = real.EndOffset, StreamCount = int.MaxValue, InflatedSize = 0, Kind = EntryKind.Resource };
            string outcome = Describe(() => Rpf9EntryStreams.Read(path, absurd));
            Check(outcome.StartsWith("InvalidDataException"),
                "RAGE correction : StreamCount = int.MaxValue -> InvalidDataException (avant, attendu : une autre exception, à la réservation d'une liste de 2 milliards d'éléments) ; obtenu : " + outcome);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    // ---------------------------------------------------------------- 8. cas lourds (GTAALL_HEAVY_TESTS=1)

    static void HeavyCases()
    {
        string dir = TempDir("ragehard");
        try
        {
            // 8.1 Un flux de 70 Mio incompressible : > 64 Mio compressés. Le tampon de Rpf9EntryStreams est plafonné à 64 Mio.
            {
                var data = new byte[70 << 20];
                new Random(1).NextBytes(data);
                var packed = Zlib(data);   // SmallestSize : en-tête 78 DA ; sur des octets aléatoires, ≈ taille d'origine
                string path = Path.Combine(dir, "big.rpf");
                var entry = WriteRaw(path, new[] { packed }, data.Length);
                Console.WriteLine($"  [INFO] flux compressé : {packed.Length / (1 << 20):N1} Mio pour {data.Length >> 20} Mio décompressés");
                Check(packed.Length > (64 << 20), "précondition : le flux compressé dépasse 64 Mio");
                try
                {
                    var read = Rpf9EntryStreams.Read(path, entry);
                    // Échoue avant le patch 6 : tampon plafonné à 64 Mio -> « Flux zlib invalide ».
                    Check(read.Count == 1 && read[0].AsSpan().SequenceEqual(data), "RAGE durcissement : flux compressé > 64 Mio relu intégralement");
                }
                catch (Exception e) { Check(false, "RAGE durcissement : flux compressé > 64 Mio relu intégralement (exception : " + e.GetType().Name + " : " + e.Message + ")"); }
                try
                {
                    using var exported = new MemoryStream(data.Length);
                    Rpf9Exporter.CopyEntryTo(path, entry, exported, default);
                    Check(exported.Length == data.Length && exported.GetBuffer().AsSpan(0, data.Length).SequenceEqual(data),
                        "RPF9 export brut : flux compressé > 64 Mio exporté intégralement (l'export partageait le plafond de 64 Mio)");
                }
                catch (Exception e) { Check(false, "RPF9 export brut : flux compressé > 64 Mio exporté intégralement (exception : " + e.GetType().Name + " : " + e.Message + ")"); }
            }

            // 8.2 Un flux qui se décompresse en plus de 256 Mio (bombe de zéros) : refus propre, jamais d'OutOfMemoryException.
            {
                var packed = Zlib(new byte[(256 << 20) + 1]);
                string path = Path.Combine(dir, "bomb.rpf");
                var entry = WriteRaw(path, new[] { packed }, (256 << 20) + 1);
                Check(Throws<InvalidDataException>(() => Rpf9EntryStreams.Read(path, entry)),
                    "RAGE durcissement : flux décompressé > 256 Mio refusé par InvalidDataException (" + Describe(() => Rpf9EntryStreams.Read(path, entry)) + ")");
            }

            // 8.3 Page système plus grande que ce qu'adressent 28 bits (256 Mio) : signalé.
            {
                var pages = RageResourceSplitter.Split(new[] { new byte[(1 << 28) + 16] });
                Check(pages.Notes.Any(n => n.Contains("28 bits")), "RAGE durcissement : page système > 256 Mio -> note sur l'adressage 28 bits");
            }

            // 8.4 Plafond cumulé MaxTotalBytes : refus AVANT tout assemblage (avant le patch 6, un tampon de 1 Gio était alloué d'abord).
            {
                Check(Throws<InvalidDataException>(() => RageResourceSplitter.Split(new[] { new byte[RageResourceSplitter.MaxTotalBytes], new byte[1] }, 1)),
                    "RAGE durcissement : ressource de plus de MaxTotalBytes refusée par InvalidDataException, même en découpage imposé");
            }
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
