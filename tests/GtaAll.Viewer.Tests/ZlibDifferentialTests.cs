using System.Diagnostics;
using System.IO.Compression;
using GtaAll.Core.Formats;
using static T;

/// <summary>
/// Test différentiel de <see cref="ZlibInflater"/> (décodeur optimisé : table de recherche, tampon de bits 64 bits) contre
/// <see cref="ZlibInflaterReference"/>, copie figée de l'implémentation bit par bit d'origine : mêmes statuts, mêmes tailles de sortie,
/// mêmes octets consommés et mêmes contenus sur des flux valides, tronqués, corrompus, suivis d'octets parasites, décalés dans un tampon, ou limités en sortie.
/// </summary>
static class ZlibDifferentialTests
{
    static byte[] Compress(byte[] d, CompressionLevel level)
    {
        if (d.Length == 0) return new byte[] { 0x78, 0x9C, 0x03, 0x00, 0x00, 0x00, 0x00, 0x01 };
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, level, true)) z.Write(d);
        return ms.ToArray();
    }

    static byte[] Rand(int n, int seed) { var b = new byte[n]; new Random(seed).NextBytes(b); return b; }

    static byte[] TextLike(int n, int seed)
    {
        var r = new Random(seed); var words = Enumerable.Range(0, 300).Select(_ => new string(Enumerable.Range(0, r.Next(2, 10)).Select(_ => (char)('a' + r.Next(26))).ToArray())).ToArray();
        var sb = new System.Text.StringBuilder(); while (sb.Length < n) sb.Append(words[r.Next(words.Length)]).Append(r.Next(8) == 0 ? '\n' : ' ');
        return System.Text.Encoding.ASCII.GetBytes(sb.ToString(0, n));
    }

    static List<(string Name, byte[] Data)> Corpus()
    {
        var mixed = TextLike(100_000, 5).Concat(Rand(50_000, 6)).Concat(new byte[100_000]).Concat(TextLike(50_000, 7)).ToArray();
        var gradient = Enumerable.Range(0, 1_000_000).Select(i => (byte)((i * 7 + (i >> 8)) & 0xFF)).ToArray();
        var smallAlphabet = Enumerable.Range(0, 200_000).Select(i => (byte)("ACGT"[new Random(i / 3).Next(4)])).ToArray();
        return new()
        {
            ("vide", Array.Empty<byte>()), ("1 octet", new byte[] { 42 }), ("court", "hello hello hello"u8.ToArray()), ("100 zéros", new byte[100]),
            ("70000 zéros", new byte[70000]), ("motif abc (copies chevauchantes)", Enumerable.Range(0, 5000).Select(i => (byte)("abc"[i % 3])).ToArray()),
            ("aléatoire 1 Kio", Rand(1024, 1)), ("aléatoire 100 Kio", Rand(100_000, 2)), ("texte 200 Kio", TextLike(200_000, 3)), ("mélange 300 Kio", mixed),
            ("dégradé 1 Mio", gradient), ("alphabet ACGT", smallAlphabet), ("texte 5 Kio", TextLike(5000, 4)),
        };
    }

    static (int Status, int OutLen, int Used, byte[]? Data) New(byte[] b, int start, int end, int max)
    {
        var s = ZlibInflater.Inflate(b, start, end, max, out var o, out int n, out int u);
        return ((int)s, n, u, s == ZlibInflater.InflateStatus.Ok ? o.AsSpan(0, n).ToArray() : null);
    }

    static (int Status, int OutLen, int Used, byte[]? Data) Ref(byte[] b, int start, int end, int max)
    {
        var s = ZlibInflaterReference.Inflate(b, start, end, max, out var o, out int n, out int u);
        return ((int)s, n, u, s == ZlibInflaterReference.InflateStatus.Ok ? o.AsSpan(0, n).ToArray() : null);
    }

    static int total, bad;

    static void Same(byte[] b, int start, int end, int max, string what)
    {
        var a = New(b, start, end, max); var r = Ref(b, start, end, max);
        total++;
        bool eq = a.Status == r.Status && a.OutLen == r.OutLen && a.Used == r.Used && (a.Data == null ? r.Data == null : r.Data != null && a.Data.AsSpan().SequenceEqual(r.Data));
        if (!eq && bad++ < 8) Console.WriteLine($"   ÉCART ({what}) : nouveau statut {a.Status} sortie {a.OutLen} consommés {a.Used} ; référence statut {r.Status} sortie {r.OutLen} consommés {r.Used}");
    }

    public static void Run()
    {
        total = 0; bad = 0;
        var rnd = new Random(31337);
        int streams = 0, valid = 0;
        long bytesIn = 0;
        foreach (var (name, data) in Corpus())
            foreach (var level in new[] { CompressionLevel.Optimal, CompressionLevel.Fastest, CompressionLevel.SmallestSize, CompressionLevel.NoCompression })
            {
                var z = Compress(data, level); streams++; bytesIn += z.Length;
                bool big = z.Length > 100_000;

                // flux complet, plusieurs plafonds de sortie
                Same(z, 0, z.Length, 1 << 28, $"{name}/{level} complet");
                foreach (var max in new[] { data.Length - 1, data.Length, data.Length + 1, 1 }) if (max >= 0) Same(z, 0, z.Length, max, $"{name}/{level} max {max}");
                if (Ref(z, 0, z.Length, 1 << 28).Status == 0) valid++;

                // décalé dans un tampon et suivi d'octets parasites : les octets consommés doivent rester ceux du flux seul
                var embedded = new byte[13 + z.Length + 50]; Rand(13, 8).CopyTo(embedded, 0); z.CopyTo(embedded, 13); Rand(50, 9).CopyTo(embedded, 13 + z.Length);
                Same(embedded, 13, embedded.Length, 1 << 28, $"{name}/{level} décalé + parasites");

                // troncatures : tous les préfixes pour les petits flux, sinon des points choisis
                var cuts = z.Length <= 700 ? Enumerable.Range(0, z.Length).ToList()
                    : new[] { 0, 1, 2, 5, 6, 7, 20, z.Length - 1, z.Length - 2, z.Length - 4, z.Length - 5, z.Length / 2 }.Concat(Enumerable.Range(0, big ? 15 : 80).Select(_ => rnd.Next(0, z.Length))).Where(c => c >= 0 && c < z.Length).ToList();
                foreach (var c in cuts) Same(z, 0, c, 1 << 28, $"{name}/{level} préfixe {c}/{z.Length}");

                // corruptions d'octets
                for (int k = 0; k < (big ? 10 : 60); k++)
                {
                    var c = (byte[])z.Clone();
                    for (int j = 0; j < 1 + k % 3; j++) c[k % 2 == 0 ? rnd.Next(Math.Min(c.Length, 64)) : rnd.Next(c.Length)] ^= (byte)(1 << rnd.Next(8));
                    Same(c, 0, c.Length, 1 << 28, $"{name}/{level} corruption {k}");
                }
            }

        // octets aléatoires derrière un en-tête 78 DA : ce que l'indexeur rencontre sans cesse
        for (int k = 0; k < 3000; k++)
        {
            var g = Rand(rnd.Next(2, 300), 1000 + k); g[0] = 0x78; g[1] = 0xDA;
            Same(g, 0, g.Length, 1 << 20, $"aléatoire {k}");
        }
        Check(bad == 0, $"inflateur optimisé = référence bit par bit : {total:N0} comparaisons identiques (statut, taille, octets consommés, contenu) sur {streams} flux ({valid} valides, {bytesIn / 1024:N0} Kio) {(bad == 0 ? "" : $" — {bad} ÉCARTS")}");

        // débit comparé (information ; le test ne dépend pas du résultat)
        var sample = Compress(TextLike(2_000_000, 11), CompressionLevel.SmallestSize);
        Stopwatch sw = Stopwatch.StartNew(); int rounds = 4;
        for (int i = 0; i < rounds; i++) ZlibInflaterReference.TryInflate(sample, 0, sample.Length, 1 << 28, out _, out _, out _);
        double tRef = sw.Elapsed.TotalSeconds; sw.Restart();
        for (int i = 0; i < rounds; i++) ZlibInflater.TryInflate(sample, 0, sample.Length, 1 << 28, out _, out _, out _);
        double tNew = sw.Elapsed.TotalSeconds;
        Console.WriteLine($"   débit (2 Mo de texte, {rounds} passes) : référence {2.0 * rounds / tRef:0} Mo/s, optimisé {2.0 * rounds / tNew:0} Mo/s, rapport ×{tRef / tNew:0.0}");
        Check(tNew < tRef, "inflateur optimisé : plus rapide que la référence sur du texte");
    }
}
