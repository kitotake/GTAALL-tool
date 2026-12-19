using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using GtaAll.Core.Formats;
using static GtaAll.Core.Formats.ZlibInflater;
using static T;

/// <summary>
/// Indexeur RPF9 à grande échelle (fiche P9-6) : fenêtre de lecture et tampon de sortie réutilisés d'un flux à l'autre.
/// Les résultats doivent être les mêmes qu'avec une lecture et une allocation par flux. Archives synthétiques uniquement.
/// </summary>
static class Rpf9ScaleTests
{
    static byte[] Zlib(byte[] d) { using var ms = new MemoryStream(); using (var z = new ZLibStream(ms, CompressionLevel.SmallestSize, true)) z.Write(d); return ms.ToArray(); }

    /// <summary>Charge utile reconnaissable (« DDS » : une entrée par flux, jamais jointe à la précédente).</summary>
    static byte[] Payload(int number, int size)
    {
        var data = new byte[size];
        new Random(number).NextBytes(data);
        "DDS "u8.CopyTo(data);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), number);
        return data;
    }

    /// <summary>En-tête RPF9, table des matières vide jusqu'à 0x1000, puis les blocs aux positions demandées (null : alignée sur 16).</summary>
    static (string Path, long[] Offsets) Rpf(string dir, string name, params (long? At, byte[] Bytes)[] parts)
    {
        using var ms = new MemoryStream();
        var header = new byte[0x40];
        Rpf9Header.Magic.CopyTo(header, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), 0x1000);
        ms.Write(header);
        ms.Write(new byte[0x1000 - 0x40]);
        var offsets = new long[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            long at = parts[i].At ?? (ms.Length + 15 & ~15L);
            ms.Write(new byte[at - ms.Length]);
            offsets[i] = at;
            ms.Write(parts[i].Bytes);
        }
        var path = System.IO.Path.Combine(dir, name);
        File.WriteAllBytes(path, ms.ToArray());
        return (path, offsets);
    }

    public static void Run()
    {
        Buffers();
        Windows();
    }

    static void Buffers()
    {
        // Répétitions de période 1 à 40 : la recopie chevauchante par blocs doit égaler l'inflateur de référence, octet par octet.
        int agree = 0;
        var reused = new byte[64];
        Array.Fill(reused, (byte)0xAA);
        bool reusedAgree = true;
        for (int period = 1; period <= 40; period++)
        {
            var data = new byte[100 + 900 + period * 37];
            new Random(period).NextBytes(data.AsSpan(0, 100));
            for (int i = 100; i < data.Length; i++) data[i] = i < 100 + period ? (byte)(i * 13 + period) : data[i - period];
            var z = Zlib(data);
            bool fresh = Inflate(z, 0, z.Length, 1 << 20, out var o, out int n, out int used) == InflateStatus.Ok
                && ZlibInflaterReference.Inflate(z, 0, z.Length, 1 << 20, out var r, out int m, out int refUsed) == ZlibInflaterReference.InflateStatus.Ok
                && n == m && used == refUsed && o.AsSpan(0, n).SequenceEqual(r.AsSpan(0, m)) && o.AsSpan(0, n).SequenceEqual(data);
            if (fresh) agree++;
            reusedAgree &= InflateInto(z, 0, z.Length, 1 << 20, ref reused, out int length, out _) == InflateStatus.Ok
                && length == data.Length && reused.AsSpan(0, length).SequenceEqual(data);
        }
        Check(agree == 40, $"inflateur : répétitions de période 1 à 40 identiques à la référence ({agree}/40)");
        Check(reusedAgree && reused.Length >= 1500, "inflateur : un tampon réutilisé et non vierge donne les mêmes contenus (agrandi au besoin)");
        var big = new byte[1 << 20];
        var small = Zlib(Payload(1, 5000));
        Check(InflateInto(small, 0, small.Length, 1000, ref big, out _, out _) == InflateStatus.Invalid,
            "inflateur : le plafond de sortie s'applique même si le tampon réutilisé est plus grand");

        // Trois ressources : la deuxième s'arrête au milieu d'un nom ; le tampon contient encore, plus loin, un octet nul de la première.
        static byte[] Resource(int size, int namePointer)
        {
            var data = new byte[size];
            BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(8), 0x50000000);
            if (namePointer > 0)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(0xA8), 0x50000000u + (uint)namePointer);
                Encoding.ASCII.GetBytes("xyab.#dr").CopyTo(data, namePointer);
            }
            return data;
        }
        var dir = TempDir("rpf9tampon");
        var (path, _) = Rpf(dir, "noms.rpf", (0x1010, Zlib(Resource(0x300, 0))), (0x2010, Zlib(Resource(0x200, 0x1F8))), (0x3010, Zlib(Resource(0x201, 0x1F8))));
        var names = Rpf9Indexer.Build(path, null, default).Entries;
        Check(names.Count == 3 && names[1].InternalName == null && names[2].InternalName == "xyab.#dr",
            $"indexeur : un nom interne n'est jamais lu au-delà du flux, dans les restes du précédent ({string.Join(" / ", names.Select(e => e.InternalName ?? "-"))})");
    }

    static void Windows()
    {
        var dir = TempDir("rpf9fenetre");
        // Flux de tailles très diverses : petits, plus grands que la fenêtre initiale (256 Kio) et que la lecture anticipée (4 Mio),
        // entrecoupés de faux départs « 78 DA » qui ne sont pas des flux.
        var sizes = new List<int>();
        var random = new Random(5);
        for (int i = 0; i < 120; i++) sizes.Add(random.Next(100, 90_000));
        sizes[10] = 600_000; sizes[30] = 3_000_000; sizes[60] = 5_000_000; sizes[61] = 200; sizes[119] = 4_200_000;
        var junk = new byte[48]; junk[0] = 0x78; junk[1] = 0xDA; new Random(8).NextBytes(junk.AsSpan(2));
        var payloads = sizes.Select((size, i) => Payload(i, size == 65536 ? 65535 : size)).ToList();
        var streams = payloads.Select(Zlib).ToList();
        var parts = new List<(long?, byte[])>();
        var streamPart = new List<int>();
        for (int i = 0; i < streams.Count; i++)
        {
            if (i % 9 == 4) parts.Add((null, junk));
            streamPart.Add(parts.Count);
            parts.Add((null, streams[i]));
        }
        var (path, offsets) = Rpf(dir, "melange.rpf", parts.ToArray());
        var index = Rpf9Indexer.Build(path, null, default);
        bool exact = index.Entries.Count == streams.Count && index.StreamCount == streams.Count;
        for (int i = 0; exact && i < streams.Count; i++)
        {
            var e = index.Entries[i];
            exact = e.Offset == offsets[streamPart[i]] && e.EndOffset == e.Offset + streams[i].Length && e.InflatedSize == payloads[i].Length
                && e.Head.AsSpan().SequenceEqual(payloads[i].AsSpan(0, 32));
        }
        Check(exact, $"indexeur : {streams.Count} flux de 100 octets à 5 Mio ({new FileInfo(path).Length >> 20} Mio) : positions, tailles et débuts exacts ({index.Entries.Count} entrées)");

        // Un tampon de 64 Kio alloué par flux coûterait ici près de 200 Mio ; réutilisé, l'index entier tient dans 60.
        var (many, _) = Rpf(dir, "nombreux.rpf", Enumerable.Range(0, 3000).Select(i => ((long?)null, Zlib(Payload(i, 200)))).ToArray());
        long before = GC.GetAllocatedBytesForCurrentThread();
        var small = Rpf9Indexer.Build(many, null, default);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(small.Entries.Count == 3000 && allocated < 60L << 20, $"indexeur : 3 000 flux indexés avec {allocated >> 20} Mio alloués (moins de 60)");
    }
}
