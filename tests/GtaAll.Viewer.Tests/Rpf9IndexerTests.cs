using System.IO.Compression;
using GtaAll.Core.Formats;
using static GtaAll.Core.Formats.ZlibInflater;
using static T;

/// <summary>
/// Régressions de l'indexeur RPF9 et de l'inflateur : statuts d'inflation, flux plus gros que la fenêtre de décodage initiale (256 Kio),
/// et fin de fichier non alignée sur 16 octets (l'ancienne boucle ne se terminait jamais dans ce cas).
/// </summary>
static class Rpf9IndexerTests
{
    static byte[] Zlib(byte[] d) { using var ms = new MemoryStream(); using (var z = new ZLibStream(ms, CompressionLevel.SmallestSize, true)) z.Write(d); return ms.ToArray(); }

    static byte[] Rand(int n, int seed) { var b = new byte[n]; new Random(seed).NextBytes(b); return b; }

    static string Rpf(string dir, string name, params byte[][] parts)
    {
        var ms = new MemoryStream();
        var hdr = new byte[0x40]; Rpf9Header.Magic.CopyTo(hdr, 0);
        BitConverter.GetBytes(0x1000u).CopyTo(hdr, 4); BitConverter.GetBytes(5u).CopyTo(hdr, 0x24);
        ms.Write(hdr); ms.Write(new byte[0x1000 - 0x40]);
        foreach (var p in parts) { while (ms.Length % 16 != 0) ms.WriteByte(0); ms.Write(p); }
        var path = Path.Combine(dir, name); File.WriteAllBytes(path, ms.ToArray()); return path;
    }

    static Rpf9Index? BuildWithin(string path, int ms)
    {
        var t = Task.Run(() => Rpf9Indexer.Build(path, null, default, findRawAwc: false));
        return t.Wait(ms) ? t.Result : null;
    }

    public static void Run()
    {
        // ---- statuts de l'inflateur ----
        var payload = Enumerable.Range(0, 5000).Select(i => (byte)(i % 251)).ToArray();
        var z = Zlib(payload);
        Check(Inflate(z, 0, z.Length, 1 << 20, out var o, out int n, out int used) == InflateStatus.Ok && n == payload.Length && used == z.Length && o.AsSpan(0, n).SequenceEqual(payload), "inflateur : flux complet → Ok, taille et contenu exacts");
        Check(Inflate(z, 0, z.Length / 2, 1 << 20, out _, out _, out _) == InflateStatus.NeedMoreInput, "inflateur : flux coupé en deux → NeedMoreInput (une fenêtre plus grande peut suffire)");
        Check(Inflate(z, 0, z.Length - 2, 1 << 20, out _, out _, out _) == InflateStatus.NeedMoreInput, "inflateur : flux privé de la fin de son Adler-32 → NeedMoreInput");
        Check(Inflate(z, 0, 4, 1 << 20, out _, out _, out _) == InflateStatus.NeedMoreInput, "inflateur : moins de 6 octets → NeedMoreInput");
        var badAdler = (byte[])z.Clone(); badAdler[^1] ^= 1;
        Check(Inflate(badAdler, 0, badAdler.Length, 1 << 20, out _, out _, out _) == InflateStatus.Invalid, "inflateur : Adler-32 faux → Invalid (plus de données n'y changeront rien)");
        var badHdr = (byte[])z.Clone(); badHdr[1] ^= 0xFF;
        Check(Inflate(badHdr, 0, badHdr.Length, 1 << 20, out _, out _, out _) == InflateStatus.Invalid, "inflateur : en-tête zlib faux → Invalid");
        var junk = new byte[400]; junk[0] = 0x78; junk[1] = 0xDA; new Random(9).NextBytes(junk.AsSpan(2));
        Check(Inflate(junk, 0, junk.Length, 1 << 20, out _, out _, out _) != InflateStatus.Ok, "inflateur : octets aléatoires derrière 78 DA → jamais Ok");
        Check(Inflate(z, 0, z.Length, 100, out _, out _, out _) == InflateStatus.Invalid, "inflateur : sortie au-delà du plafond demandé → Invalid");
        Check(TryInflate(z, 0, z.Length, 1 << 20, out _, out _, out _) && !TryInflate(badAdler, 0, badAdler.Length, 1 << 20, out _, out _, out _), "TryInflate : toujours disponible, même résultat qu'avant (vrai/faux)");

        // ---- flux plus gros que la fenêtre de décodage initiale ----
        var dir = TempDir("idxreg");
        var small = Zlib(Rand(30_000, 1));
        var big600k = Zlib(Rand(600_000, 2));          // ≈ 600 Kio compressés : dépasse la fenêtre initiale de 256 Kio
        var big3m = Zlib(Rand(3_000_000, 3));          // ≈ 3 Mio : dépasse aussi la seconde fenêtre (2 Mio)
        Check(big600k.Length > 256 << 10 && big3m.Length > 2 << 20 && big600k[1] == 0xDA, $"préparation : flux de {big600k.Length / 1024} Kio et {big3m.Length / 1024} Kio compressés, en-tête 78 DA");
        var idx = BuildWithin(Rpf(dir, "big.rpf", small, big600k, small, big3m, small), 60000);
        Check(idx != null && idx.StreamCount == 5, $"indexeur : les 5 flux sont trouvés, dont ceux plus gros que la fenêtre initiale ({idx?.StreamCount})");
        long expectTotal = 30_000L * 3 + 600_000 + 3_000_000;
        Check(idx != null && idx.Entries.Sum(e => e.InflatedSize) == expectTotal, $"indexeur : tailles décompressées exactes ({expectTotal:N0} octets), aucune perte avec la fenêtre progressive");
        Check(idx != null && idx.CoveredBytes == small.Length * 3L + big600k.Length + big3m.Length, "indexeur : octets couverts = somme exacte des flux compressés");

        // ---- queue de fichier non alignée : l'indexation doit se terminer ----
        int done = 0;
        foreach (int tail in new[] { 0, 1, 2, 3, 7, 10, 15, 16, 17, 31 })
        {
            var ms = new MemoryStream(); ms.Write(File.ReadAllBytes(Rpf(dir, "t.rpf", small))); ms.Write(new byte[tail]);
            // la queue s'ajoute après un flux déjà aligné ; la longueur finale n'est un multiple de 16 que pour certaines valeurs
            var p = Path.Combine(dir, $"tail{tail}.rpf"); File.WriteAllBytes(p, ms.ToArray());
            var r = BuildWithin(p, 15000);
            if (r != null && r.StreamCount == 1) done++;
            else Console.WriteLine($"   queue de {tail} octets : {(r == null ? "BLOQUÉ" : "flux = " + r.StreamCount)}");
        }
        Check(done == 10, $"indexeur : fin de fichier de 0 à 31 octets après le dernier flux, toujours terminé avec le flux trouvé ({done}/10)");

        // données seules, sans aucun flux, longueur ≡ 2..15 mod 16 (le cas qui bloquait)
        int done2 = 0;
        foreach (int tail in new[] { 2, 5, 9, 15 })
        {
            var ms = new MemoryStream(); var hdr = new byte[0x40]; Rpf9Header.Magic.CopyTo(hdr, 0);
            BitConverter.GetBytes(0x1000u).CopyTo(hdr, 4); BitConverter.GetBytes(5u).CopyTo(hdr, 0x24);
            ms.Write(hdr); ms.Write(new byte[0x1000 - 0x40]); ms.Write(Rand(4096 + tail, tail));
            var p = Path.Combine(dir, $"nz{tail}.rpf"); File.WriteAllBytes(p, ms.ToArray());
            if (BuildWithin(p, 15000) != null) done2++;
        }
        Check(done2 == 4, $"indexeur : zone de données sans flux et de longueur ≡ 2…15 (mod 16) : plus de blocage infini ({done2}/4)");

        // des faux candidats « 78 DA » dans du bruit ne font ni échouer ni ralentir l'indexation, et le flux valide qui suit est trouvé
        var noise = new byte[2_000_000]; new Random(4).NextBytes(noise);
        for (int i = 0; i + 2 < noise.Length; i += 4096) { noise[i] = 0x78; noise[i + 1] = 0xDA; }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var idxNoise = BuildWithin(Rpf(dir, "noise.rpf", noise, small), 60000);
        sw.Stop();
        Check(idxNoise != null && idxNoise.StreamCount == 1 && sw.Elapsed.TotalSeconds < 20, $"indexeur : ≈ 490 faux candidats 78 DA dans 2 Mo de bruit : 1 seul flux trouvé, en {sw.Elapsed.TotalSeconds:0.00} s");

        try { Directory.Delete(dir, true); } catch (IOException) { }
    }
}
