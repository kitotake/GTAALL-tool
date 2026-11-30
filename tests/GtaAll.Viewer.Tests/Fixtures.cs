using System.IO.Compression;
using System.Text;
using GtaAll.Core.Formats;
using GtaAll.Textures.Decoding;
using static T;

/// <summary>Construit sur disque un arbre de test : dossiers, ZIP (avec imbrication et chemins hostiles), RPF9 et TTPF synthétiques.</summary>
sealed class Tree
{
    public string Root = "";
    public byte[] RpfXml = Array.Empty<byte>();
    public byte[] TtpfGradient = new byte[64];

    static byte[] Z(byte[] d) { using var ms = new MemoryStream(); using (var z = new ZLibStream(ms, CompressionLevel.SmallestSize, true)) z.Write(d); return ms.ToArray(); }

    public static Tree Build()
    {
        var t = new Tree { Root = TempDir("tree") };
        string P(string rel) { var p = Path.Combine(t.Root, rel.Replace('/', Path.DirectorySeparatorChar)); Directory.CreateDirectory(Path.GetDirectoryName(p)!); return p; }
        File.WriteAllBytes(P("img/a.png"), Bytes("png_rgb8.png"));
        File.WriteAllBytes(P("img/b.dds"), Bytes("dds_argb8.dds"));
        File.WriteAllBytes(P("img/c.bmp"), Bytes("bmp_rgb24.bmp"));
        File.WriteAllBytes(P("snd/s.wav"), Bytes("wav_pcm16_mono.wav"));
        File.WriteAllBytes(P("snd/o.opus"), Bytes("opus_mono.opus"));
        File.WriteAllBytes(P("snd/v.ogg"), Bytes("ogg_vorbis_mono.ogg"));
        File.WriteAllText(P("docs/readme.txt"), "Bonjour\nle monde\n", new UTF8Encoding(false));
        File.WriteAllText(P("docs/data.xml"), "<?xml version=\"1.0\"?><root><a x=\"1\"><b/></a></root>");
        File.WriteAllText(P("docs/conf.json"), "{\"a\":1,\"b\":[1,2,3]}");
        File.WriteAllText(P("docs/noext"), "texte sans extension\n");
        var bin = new byte[300]; new Random(9).NextBytes(bin); bin[0] = 0; File.WriteAllBytes(P("bin/raw.bin"), bin);
        File.WriteAllBytes(P("img/corrupt.png"), Bytes("png_rgb8.png").AsSpan(0, 50).ToArray());
        File.WriteAllText(P("img2/a.png"), "doublon de nom (autre dossier)");

        // ZIP : dossiers, nom exotique, chemin d'évasion, ZIP imbriqué
        using (var ms = new MemoryStream())
        {
            using (var za = new ZipArchive(ms, ZipArchiveMode.Create, true))
            {
                void Add(string name, byte[] data) { var e = za.CreateEntry(name, CompressionLevel.Optimal); using var s = e.Open(); s.Write(data); }
                Add("tex/t1.png", Bytes("png_rgba8.png"));
                Add("tex/deep/t2.tga", Bytes("tga_rgb24.tga"));
                Add("weird:name?.txt", Encoding.UTF8.GetBytes("nom invalide sous Windows"));
                Add("../evil.txt", Encoding.UTF8.GetBytes("évasion"));
                Add("sound.opus", Bytes("opus_mono.opus"));
                za.CreateEntry("emptydir/");
                using var inner = new MemoryStream();
                using (var zi = new ZipArchive(inner, ZipArchiveMode.Create, true)) { var e = zi.CreateEntry("x.bmp"); using var s = e.Open(); s.Write(Bytes("bmp_rgb24.bmp")); }
                Add("inner.zip", inner.ToArray());
            }
            File.WriteAllBytes(P("pack.zip"), ms.ToArray());
        }
        File.WriteAllBytes(P("garbage.zip"), new byte[200]);

        // RPF9 synthétique (3 entrées), comme dans les tests du noyau
        var xml = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><root>" + new string('a', 3000) + "</root>");
        t.RpfXml = xml;
        var pso = new byte[200]; "PSIN"u8.CopyTo(pso); new Random(1).NextBytes(pso.AsSpan(4));
        var rpf = new MemoryStream();
        var hdr = new byte[0x40]; Rpf9Header.Magic.CopyTo(hdr, 0);
        BitConverter.GetBytes(0x1000u).CopyTo(hdr, 4); BitConverter.GetBytes(3u).CopyTo(hdr, 0x24);
        rpf.Write(hdr); var toc = new byte[0x1000 - 0x40]; new Random(3).NextBytes(toc); for (int i = 0; i < toc.Length; i++) if (toc[i] == 0x78) toc[i] = 0; rpf.Write(toc);
        void Align() { while (rpf.Length % 16 != 0) rpf.WriteByte(0); }
        rpf.Write(Z(xml)); Align(); rpf.Write(Z(pso)); Align();
        var big = new byte[65536 + 1000]; for (int i = 0; i < big.Length; i++) big[i] = (byte)((i * 7) % 13 + 0x80); big[0] = 0x3C;
        rpf.Write(Z(big.AsSpan(0, 65536).ToArray())); Align(); rpf.Write(Z(big.AsSpan(65536).ToArray())); Align();
        File.WriteAllBytes(P("test.rpf"), rpf.ToArray());
        File.WriteAllBytes(P("notrpf9.rpf"), new byte[100]);

        // TTPF synthétique : texture 0 = R8 8x8 en bloc zlib (décodable), texture 1 = dans le bloc BCPack (indisponible)
        {
            var t0 = new TtpfTexture(0x11, 8, 8, 61, 2, 1, 1, 0, 0, 0x1000);
            var l0 = TextureLayouts.LayoutFor(t0, 1)!;
            var tiled = new byte[0x4000]; var grad = new byte[64];
            for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++) { grad[y * 8 + x] = (byte)(y * 16 + x); tiled[l0.Addr(0, x, y)] = grad[y * 8 + x]; }
            t.TtpfGradient = grad;
            var c0 = Z(tiled); var c1 = Z(new byte[0x4000].Select((_, i) => (byte)(i & 0xFF)).ToArray());
            var file = new List<byte>(); file.AddRange("RDS5"u8.ToArray()); file.AddRange(BitConverter.GetBytes(4u)); file.AddRange(BitConverter.GetBytes(0x10000u)); file.AddRange(new byte[12]);
            file.AddRange(new byte[0x1000 - file.Count]);
            long off0 = 0x1000; file.AddRange(c0); while (file.Count % 0x100 != 0) file.Add(0);
            long off1 = file.Count; file.AddRange(c1); while (file.Count % 0x100 != 0) file.Add(0);
            long off2 = file.Count; file.AddRange(new byte[0x100]);
            long end = file.Count + 0x100; file.AddRange(new byte[0x100]);
            uint A(uint fl, long o) => (fl << 24) | (uint)(o >> 8);
            var tab = new List<byte>();
            foreach (var (fl, o, vp) in new[] { (0x20u, off0, 0u), (0x20u, off1, 1u), (0x1Cu, off2, 2u), (0x00u, end, 3u) }) { tab.AddRange(BitConverter.GetBytes(A(fl, o))); tab.AddRange(BitConverter.GetBytes(vp)); }
            var arr = file.ToArray(); BitConverter.GetBytes(4u).CopyTo(arr, 4); tab.CopyTo(arr, 0x18);
            long eoff = (0x10L + 8 * 4 + 0xFF) & ~0xFFL;
            "ETPF"u8.CopyTo(arr.AsSpan((int)eoff)); BitConverter.GetBytes(0x27Au).CopyTo(arr, (int)eoff + 4); BitConverter.GetBytes(2u).CopyTo(arr, (int)eoff + 8);
            uint d0 = 7u | (7u << 14), d1 = (61u << 3) | (2u << 20) | (1u << 24);
            BitConverter.GetBytes(d0).CopyTo(arr, (int)eoff + 16); BitConverter.GetBytes(d1).CopyTo(arr, (int)eoff + 20); BitConverter.GetBytes(0UL).CopyTo(arr, (int)eoff + 24);   // adresse en pages de 4 Kio, relative à 0x1000
            BitConverter.GetBytes(d0).CopyTo(arr, (int)eoff + 32); BitConverter.GetBytes(d1).CopyTo(arr, (int)eoff + 36); BitConverter.GetBytes(8UL).CopyTo(arr, (int)eoff + 40);   // en pages de 4 Kio : 0x1000 + 8 × 0x1000 = 0x9000, début du bloc BCPack
            BitConverter.GetBytes(0x11UL).CopyTo(arr, (int)eoff + 48); BitConverter.GetBytes(0x22UL).CopyTo(arr, (int)eoff + 56);
            File.WriteAllBytes(P("synth.ttpf"), arr);
        }
        return t;
    }

    public string Path_(string rel) => Path.Combine(Root, rel.Replace('/', Path.DirectorySeparatorChar));
}
