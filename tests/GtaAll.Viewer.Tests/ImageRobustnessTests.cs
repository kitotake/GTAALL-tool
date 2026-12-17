using System.Buffers.Binary;
using System.IO.Compression;
using GtaAll.Imaging;
using GtaAll.Core.Formats;
using GtaAll.Textures.Decoding;
using static T;

/// <summary>Fichiers corrompus trouvés par fuzz : BMP, TGA et blocs TTPF. Ils doivent donner une erreur prévue, jamais un plantage.</summary>
static class ImageRobustnessTests
{
    /// <summary>BMP à en-tête de 40 octets (palette noir/blanc en 1 bit).</summary>
    static byte[] Bmp(int width, int height, int bits, byte[] pixels, uint? dataOffset = null, uint headerSize = 40)
    {
        int palette = bits <= 8 ? (1 << bits) * 4 : 0;
        var d = new byte[54 + palette + pixels.Length];
        "BM"u8.CopyTo(d);
        BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(10), dataOffset ?? (uint)(54 + palette));
        BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(14), headerSize);
        BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(22), height);
        BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(28), (ushort)bits);
        pixels.CopyTo(d, 54 + palette);
        return d;
    }

    static byte[] Tga(byte type, byte depth, byte mapBits = 0, byte index = 0, int width = 2, int height = 2)
    {
        bool mapped = mapBits != 0 || type is 1 or 9;
        var d = new byte[18 + (mapped ? 2 * ((mapBits + 7) / 8) : 0) + width * height * ((depth + 7) / 8)];
        d[1] = (byte)(mapped ? 1 : 0); d[2] = type;
        if (mapped) { d[5] = 2; d[7] = mapBits; }
        BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(12), (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(14), (ushort)height);
        d[16] = depth;
        if (mapped) d.AsSpan(d.Length - width * height).Fill(index);
        return d;
    }

    static bool Invalid(Action action)
    {
        try { action(); return false; }
        catch (InvalidDataException) { return true; }
    }

    static byte[] Zlib(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.SmallestSize, true)) z.Write(data);
        return ms.ToArray();
    }

    /// <summary>Magasin réduit à un bloc zlib suivi de la borne de fin.</summary>
    static (MemoryStream Stream, TtpfStore Store) Store(byte[] compressed, long start, long end)
    {
        long next = (compressed.Length + 255L) & ~255L;
        var data = new byte[next];
        compressed.CopyTo(data, 0);
        var chunks = new[] { new TtpfChunk(0, start, 0x20, next - compressed.Length), new TtpfChunk(next, end, 0x00, 0) };
        return (new MemoryStream(data), new TtpfStore(data.Length, 0x100000, chunks, Array.Empty<TtpfTexture>(), 0x27A, Array.Empty<string>()));
    }

    static long Allocated(Action action)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        action();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    public static void Run()
    {
        Bmps();
        Tgas();
        Ttpf();
    }

    static void Bmps()
    {
        var beyond = BmpCodec.Decode(Bmp(8, 8, 1, new byte[32], dataOffset: 0xFFFFFFF0));
        Check(beyond.Rgba.All(v => v == 0), "BMP : données annoncées au-delà du fichier : image transparente, sans plantage");
        Check(Invalid(() => BmpCodec.Decode(Bmp(2, 2, 32, new byte[16], headerSize: 0x7FFFFFFF)))
            && Invalid(() => BmpCodec.Decode(Bmp(2, 2, 32, new byte[16], headerSize: 0xFFFFFFF0)))
            && Invalid(() => BmpCodec.Decode(Bmp(2, int.MinValue, 24, new byte[16]))), "BMP : taille d'en-tête ou hauteur absurdes : refusées");

        // De bas en haut, 2 lignes sur 4 présentes : ce sont les deux du bas de l'image, elles doivent apparaître.
        var rows = Enumerable.Range(0, 24).Select(i => (byte)(i < 12 ? 200 : 100)).ToArray();
        var cut = BmpCodec.Decode(Bmp(4, 4, 24, rows));
        bool Row(int y, byte value, byte alpha) => Enumerable.Range(0, 4).All(x => cut.Rgba[(y * 4 + x) * 4] == value && cut.Rgba[(y * 4 + x) * 4 + 3] == alpha);
        Check(Row(3, 200, 255) && Row(2, 100, 255) && Row(1, 0, 0) && Row(0, 0, 0), "BMP tronqué stocké de bas en haut : les lignes présentes sont affichées");
    }

    static void Tgas()
    {
        Check(Invalid(() => TgaCodec.Decode(Tga(type: 2, depth: 8))) && Invalid(() => TgaCodec.Decode(Tga(type: 3, depth: 24))),
            "TGA : profondeur incompatible avec le type d'image : refusée");
        Check(Invalid(() => TgaCodec.Decode(Tga(type: 1, depth: 8, mapBits: 8, index: 1))) && Invalid(() => TgaCodec.Decode(Tga(type: 1, depth: 8, mapBits: 0, index: 1))),
            "TGA : entrées de palette de 0 ou 1 octet : refusées");
        Check(TgaCodec.Decode(Tga(type: 1, depth: 8, mapBits: 24, index: 1)).Width == 2 && TgaCodec.Decode(Tga(type: 3, depth: 16)).Width == 2,
            "TGA : palette 24 bits et gris avec alpha toujours acceptés");
    }

    static void Ttpf()
    {
        var gradient = Enumerable.Range(0, 64).Select(i => (byte)(i * 4)).ToArray();
        var huge = Store(Zlib(gradient), 0x1000, 0x1000 + 0x3FFF0000);
        byte[] read = Array.Empty<byte>(); long missing = -1;
        long allocated = Allocated(() => read = TtpfImages.ReadVirtual(huge.Stream, huge.Store, 0x1000, 64, out missing));
        Check(missing == 0 && read.SequenceEqual(gradient) && allocated < 16L << 20,
            $"TTPF : bloc annonçant 1 Gio virtuel pour quelques octets : lu exactement, sans le préallouer ({allocated >> 10} Kio)");

        var bomb = Store(Zlib(new byte[64 << 20]), 0x1000, 0x5000);
        allocated = Allocated(() => read = TtpfImages.ReadVirtual(bomb.Stream, bomb.Store, 0x1000, 64, out missing));
        Check(missing == 0 && read.All(v => v == 0) && allocated < 16L << 20,
            $"TTPF : flux de 64 Mio dans un bloc de 16 Kio : décompression arrêtée à la taille du bloc ({allocated >> 10} Kio)");

        var shortChunk = Store(Zlib(gradient), 0x1000, 0x5000);
        read = TtpfImages.ReadVirtual(shortChunk.Stream, shortChunk.Store, 0x1100, 64, out missing);
        Check(missing == 64 && read.All(v => v == 0), "TTPF : lecture au-delà d'un bloc plus court que prévu : comptée manquante, sans plantage");

        var backwards = Store(Zlib(gradient), 0x5000, 0x1000);
        TtpfImages.ReadVirtual(backwards.Stream, backwards.Store, 0x800, 0x5800, out missing);
        Check(missing == 0x5800, "TTPF : table de blocs aux adresses décroissantes : tout est compté manquant, rien n'est inventé");

        var giant = new TtpfTexture(1, 16384, 16384, 28, 2, 0, 1, 0, 0, 0x1000, 1);
        var el = TtpfImages.ReadMipElements(huge.Stream, huge.Store, giant, 0, out var problem);
        Check(el == null && problem?.Contains("volumineuse") == true, $"TTPF : mip de 1 Gio annoncée par une entrée corrompue : refusée ({problem})");
    }
}
