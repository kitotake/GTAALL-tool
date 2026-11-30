using System.Buffers.Binary;

namespace GtaAll.Imaging;

/// <summary>
/// Décodeur de blocs BC6H (HDR, demi-flottants 16 bits) : 14 modes, 32 partitions à deux sous-ensembles.
/// Algorithme et tables d'après bcdec.h de Sergii « iOrange » Kudlai (domaine public / MIT) ; transcription C# validée sur
/// des blocs aléatoires de chaque mode contre deux décodeurs indépendants (voir docs/TEXTURES-NON-DECODABLES.md).
/// Le DDS exporté conserve les données BC6H d'origine : seul l'aperçu 8 bits est approximatif (Reinhard + gamma 2,2).
/// Variante signée (DXGI 96) : même algorithme, non vérifiée contre un décodeur indépendant.
/// </summary>
internal static class Bc6hDecoder
{
    // lignes : 0 = bits des extrémités principales, 1-3 = bits des deltas R, G, B ; colonnes : 14 modes
    private static readonly int[] ActualBits =
    {
        10, 7, 11, 11, 11, 9, 8, 8, 8, 6, 10, 11, 12, 16,
        5, 6, 5, 4, 4, 5, 6, 5, 5, 6, 10, 9, 8, 4,
        5, 6, 4, 5, 4, 5, 5, 6, 5, 6, 10, 9, 8, 4,
        5, 6, 4, 4, 5, 5, 5, 5, 6, 6, 10, 9, 8, 4
    };

    // 32 partitions x 16 pixels : bit 0 = sous-ensemble, bit 7 = pixel « ancre » (un bit d'indice en moins)
    private static readonly byte[] Partitions =
    {
        128, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 129,
        128, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 129,
        128, 1, 1, 1, 0, 1, 1, 1, 0, 1, 1, 1, 0, 1, 1, 129,
        128, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 1, 1, 129,
        128, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 1, 129,
        128, 0, 1, 1, 0, 1, 1, 1, 0, 1, 1, 1, 1, 1, 1, 129,
        128, 0, 0, 1, 0, 0, 1, 1, 0, 1, 1, 1, 1, 1, 1, 129,
        128, 0, 0, 0, 0, 0, 0, 1, 0, 0, 1, 1, 0, 1, 1, 129,
        128, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 1, 129,
        128, 0, 1, 1, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 129,
        128, 0, 0, 0, 0, 0, 0, 1, 0, 1, 1, 1, 1, 1, 1, 129,
        128, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 1, 1, 129,
        128, 0, 0, 1, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 129,
        128, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 129,
        128, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 129,
        128, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 129,
        128, 0, 0, 0, 1, 0, 0, 0, 1, 1, 1, 0, 1, 1, 1, 129,
        128, 1, 129, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0,
        128, 0, 0, 0, 0, 0, 0, 0, 129, 0, 0, 0, 1, 1, 1, 0,
        128, 1, 129, 1, 0, 0, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0,
        128, 0, 129, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0,
        128, 0, 0, 0, 1, 0, 0, 0, 129, 1, 0, 0, 1, 1, 1, 0,
        128, 0, 0, 0, 0, 0, 0, 0, 129, 0, 0, 0, 1, 1, 0, 0,
        128, 1, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 0, 129,
        128, 0, 129, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 0,
        128, 0, 0, 0, 1, 0, 0, 0, 129, 0, 0, 0, 1, 1, 0, 0,
        128, 1, 129, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0,
        128, 0, 129, 1, 0, 1, 1, 0, 0, 1, 1, 0, 1, 1, 0, 0,
        128, 0, 0, 1, 0, 1, 1, 1, 129, 1, 1, 0, 1, 0, 0, 0,
        128, 0, 0, 0, 1, 1, 1, 1, 129, 1, 1, 1, 0, 0, 0, 0,
        128, 1, 129, 1, 0, 0, 0, 1, 1, 0, 0, 0, 1, 1, 1, 0,
        128, 0, 129, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 1, 0, 0
    };

    private static readonly int[] Weights3 = { 0, 9, 18, 27, 37, 46, 55, 64 };
    private static readonly int[] Weights4 = { 0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64 };

    // mode lu (2 ou 5 bits) -> numéro de mode 0-13, -1 = réservé
    private static readonly sbyte[] ModeId = { 0, 1, 2, 10, -1, -1, 3, 11, -1, -1, 4, 12, -1, -1, 5, 13, -1, -1, 6, -1, -1, -1, 7, -1, -1, -1, 8, -1, -1, -1, 9, -1 };

    // opérations de lecture par mode : 5 entiers chacune = canal (0 R, 1 G, 2 B, 3 partition), index d'extrémité,
    // 1 si les bits sont lus à l'envers, nombre de bits, décalage dans la valeur
    private static readonly int[]?[] ModeOps =
    {
        new[] { 1, 2, 0, 1, 4, 2, 2, 0, 1, 4, 2, 3, 0, 1, 4, 0, 0, 0, 10, 0, 1, 0, 0, 10, 0, 2, 0, 0, 10, 0, 0, 1, 0, 5, 0, 1, 3, 0, 1, 4, 1, 2, 0, 4, 0, 1, 1, 0, 5, 0, 2, 3, 0, 1, 0, 1, 3, 0, 4, 0, 2, 1, 0, 5, 0, 2, 3, 0, 1, 1, 2, 2, 0, 4, 0, 0, 2, 0, 5, 0, 2, 3, 0, 1, 2, 0, 3, 0, 5, 0, 2, 3, 0, 1, 3, 3, 0, 0, 5, 0 },
        new[] { 1, 2, 0, 1, 5, 1, 3, 0, 1, 4, 1, 3, 0, 1, 5, 0, 0, 0, 7, 0, 2, 3, 0, 1, 0, 2, 3, 0, 1, 1, 2, 2, 0, 1, 4, 1, 0, 0, 7, 0, 2, 2, 0, 1, 5, 2, 3, 0, 1, 2, 1, 2, 0, 1, 4, 2, 0, 0, 7, 0, 2, 3, 0, 1, 3, 2, 3, 0, 1, 5, 2, 3, 0, 1, 4, 0, 1, 0, 6, 0, 1, 2, 0, 4, 0, 1, 1, 0, 6, 0, 1, 3, 0, 4, 0, 2, 1, 0, 6, 0, 2, 2, 0, 4, 0, 0, 2, 0, 6, 0, 0, 3, 0, 6, 0, 3, 0, 0, 5, 0 },
        new[] { 0, 0, 0, 10, 0, 1, 0, 0, 10, 0, 2, 0, 0, 10, 0, 0, 1, 0, 5, 0, 0, 0, 0, 1, 10, 1, 2, 0, 4, 0, 1, 1, 0, 4, 0, 1, 0, 0, 1, 10, 2, 3, 0, 1, 0, 1, 3, 0, 4, 0, 2, 1, 0, 4, 0, 2, 0, 0, 1, 10, 2, 3, 0, 1, 1, 2, 2, 0, 4, 0, 0, 2, 0, 5, 0, 2, 3, 0, 1, 2, 0, 3, 0, 5, 0, 2, 3, 0, 1, 3, 3, 0, 0, 5, 0 },
        new[] { 0, 0, 0, 10, 0, 1, 0, 0, 10, 0, 2, 0, 0, 10, 0, 0, 1, 0, 10, 0, 1, 1, 0, 10, 0, 2, 1, 0, 10, 0 },
        null,
        null,
        new[] { 0, 0, 0, 10, 0, 1, 0, 0, 10, 0, 2, 0, 0, 10, 0, 0, 1, 0, 4, 0, 0, 0, 0, 1, 10, 1, 3, 0, 1, 4, 1, 2, 0, 4, 0, 1, 1, 0, 5, 0, 1, 0, 0, 1, 10, 1, 3, 0, 4, 0, 2, 1, 0, 4, 0, 2, 0, 0, 1, 10, 2, 3, 0, 1, 1, 2, 2, 0, 4, 0, 0, 2, 0, 4, 0, 2, 3, 0, 1, 0, 2, 3, 0, 1, 2, 0, 3, 0, 4, 0, 1, 2, 0, 1, 4, 2, 3, 0, 1, 3, 3, 0, 0, 5, 0 },
        new[] { 0, 0, 0, 10, 0, 1, 0, 0, 10, 0, 2, 0, 0, 10, 0, 0, 1, 0, 9, 0, 0, 0, 0, 1, 10, 1, 1, 0, 9, 0, 1, 0, 0, 1, 10, 2, 1, 0, 9, 0, 2, 0, 0, 1, 10 },
        null,
        null,
        new[] { 0, 0, 0, 10, 0, 1, 0, 0, 10, 0, 2, 0, 0, 10, 0, 0, 1, 0, 4, 0, 0, 0, 0, 1, 10, 2, 2, 0, 1, 4, 1, 2, 0, 4, 0, 1, 1, 0, 4, 0, 1, 0, 0, 1, 10, 2, 3, 0, 1, 0, 1, 3, 0, 4, 0, 2, 1, 0, 5, 0, 2, 0, 0, 1, 10, 2, 2, 0, 4, 0, 0, 2, 0, 4, 0, 2, 3, 0, 1, 1, 2, 3, 0, 1, 2, 0, 3, 0, 4, 0, 2, 3, 0, 1, 4, 2, 3, 0, 1, 3, 3, 0, 0, 5, 0 },
        new[] { 0, 0, 0, 10, 0, 1, 0, 0, 10, 0, 2, 0, 0, 10, 0, 0, 1, 0, 8, 0, 0, 0, 1, 2, 10, 1, 1, 0, 8, 0, 1, 0, 1, 2, 10, 2, 1, 0, 8, 0, 2, 0, 1, 2, 10 },
        null,
        null,
        new[] { 0, 0, 0, 9, 0, 2, 2, 0, 1, 4, 1, 0, 0, 9, 0, 1, 2, 0, 1, 4, 2, 0, 0, 9, 0, 2, 3, 0, 1, 4, 0, 1, 0, 5, 0, 1, 3, 0, 1, 4, 1, 2, 0, 4, 0, 1, 1, 0, 5, 0, 2, 3, 0, 1, 0, 1, 3, 0, 4, 0, 2, 1, 0, 5, 0, 2, 3, 0, 1, 1, 2, 2, 0, 4, 0, 0, 2, 0, 5, 0, 2, 3, 0, 1, 2, 0, 3, 0, 5, 0, 2, 3, 0, 1, 3, 3, 0, 0, 5, 0 },
        new[] { 0, 0, 0, 10, 0, 1, 0, 0, 10, 0, 2, 0, 0, 10, 0, 0, 1, 0, 4, 0, 0, 0, 1, 6, 10, 1, 1, 0, 4, 0, 1, 0, 1, 6, 10, 2, 1, 0, 4, 0, 2, 0, 1, 6, 10 },
        null,
        null,
        new[] { 0, 0, 0, 8, 0, 1, 3, 0, 1, 4, 2, 2, 0, 1, 4, 1, 0, 0, 8, 0, 2, 3, 0, 1, 2, 1, 2, 0, 1, 4, 2, 0, 0, 8, 0, 2, 3, 0, 1, 3, 2, 3, 0, 1, 4, 0, 1, 0, 6, 0, 1, 2, 0, 4, 0, 1, 1, 0, 5, 0, 2, 3, 0, 1, 0, 1, 3, 0, 4, 0, 2, 1, 0, 5, 0, 2, 3, 0, 1, 1, 2, 2, 0, 4, 0, 0, 2, 0, 6, 0, 0, 3, 0, 6, 0, 3, 0, 0, 5, 0 },
        null,
        null,
        null,
        new[] { 0, 0, 0, 8, 0, 2, 3, 0, 1, 0, 2, 2, 0, 1, 4, 1, 0, 0, 8, 0, 1, 2, 0, 1, 5, 1, 2, 0, 1, 4, 2, 0, 0, 8, 0, 1, 3, 0, 1, 5, 2, 3, 0, 1, 4, 0, 1, 0, 5, 0, 1, 3, 0, 1, 4, 1, 2, 0, 4, 0, 1, 1, 0, 6, 0, 1, 3, 0, 4, 0, 2, 1, 0, 5, 0, 2, 3, 0, 1, 1, 2, 2, 0, 4, 0, 0, 2, 0, 5, 0, 2, 3, 0, 1, 2, 0, 3, 0, 5, 0, 2, 3, 0, 1, 3, 3, 0, 0, 5, 0 },
        null,
        null,
        null,
        new[] { 0, 0, 0, 8, 0, 2, 3, 0, 1, 1, 2, 2, 0, 1, 4, 1, 0, 0, 8, 0, 2, 2, 0, 1, 5, 1, 2, 0, 1, 4, 2, 0, 0, 8, 0, 2, 3, 0, 1, 5, 2, 3, 0, 1, 4, 0, 1, 0, 5, 0, 1, 3, 0, 1, 4, 1, 2, 0, 4, 0, 1, 1, 0, 5, 0, 2, 3, 0, 1, 0, 1, 3, 0, 4, 0, 2, 1, 0, 6, 0, 2, 2, 0, 4, 0, 0, 2, 0, 5, 0, 2, 3, 0, 1, 2, 0, 3, 0, 5, 0, 2, 3, 0, 1, 3, 3, 0, 0, 5, 0 },
        null,
        null,
        null,
        new[] { 0, 0, 0, 6, 0, 1, 3, 0, 1, 4, 2, 3, 0, 1, 0, 2, 3, 0, 1, 1, 2, 2, 0, 1, 4, 1, 0, 0, 6, 0, 1, 2, 0, 1, 5, 2, 2, 0, 1, 5, 2, 3, 0, 1, 2, 1, 2, 0, 1, 4, 2, 0, 0, 6, 0, 1, 3, 0, 1, 5, 2, 3, 0, 1, 3, 2, 3, 0, 1, 5, 2, 3, 0, 1, 4, 0, 1, 0, 6, 0, 1, 2, 0, 4, 0, 1, 1, 0, 6, 0, 1, 3, 0, 4, 0, 2, 1, 0, 6, 0, 2, 2, 0, 4, 0, 0, 2, 0, 6, 0, 0, 3, 0, 6, 0, 3, 0, 0, 5, 0 },
        null,
    };

    private ref struct Bits
    {
        private ulong _low, _high;
        public Bits(ReadOnlySpan<byte> b)
        {
            _low = BinaryPrimitives.ReadUInt64LittleEndian(b);
            _high = BinaryPrimitives.ReadUInt64LittleEndian(b[8..]);
        }
        public int Read(int count)
        {
            if (count == 0) return 0;
            ulong mask = (1UL << count) - 1;
            int v = (int)(_low & mask);
            _low >>= count;
            _low |= (_high & mask) << (64 - count);
            _high >>= count;
            return v;
        }
        public int ReadRev(int count)
        {
            int v = Read(count), r = 0;
            for (; count > 0; count--) { r = (r << 1) | (v & 1); v >>= 1; }
            return r;
        }
    }

    private static int ExtendSign(int v, int bits)
    {
        v &= (1 << bits) - 1;
        return (v & (1 << (bits - 1))) != 0 ? v - (1 << bits) : v;
    }

    private static int TransformInverse(int v, int anchor, int bits, bool signed)
    {
        v = (v + anchor) & ((1 << bits) - 1);
        return signed ? ExtendSign(v, bits) : v;
    }

    private static int Unquantize(int v, int bits, bool signed)
    {
        if (!signed)
        {
            if (bits >= 15) return v;
            if (v == 0) return 0;
            if (v == (1 << bits) - 1) return 0xFFFF;
            return ((v << 16) + 0x8000) >> bits;
        }
        if (bits >= 16) return v;
        bool neg = v < 0;
        if (neg) v = -v;
        int u;
        if (v == 0) u = 0;
        else if (v >= (1 << (bits - 1)) - 1) u = 0x7FFF;
        else u = ((v << 15) + 0x4000) >> (bits - 1);
        return neg ? -u : u;
    }

    private static int FinishUnquantize(int v, bool signed)
    {
        if (!signed) return ((v * 31) >> 6) & 0xFFFF;
        v = v < 0 ? -(((-v) * 31) >> 5) : (v * 31) >> 5;
        int sign = 0;
        if (v < 0) { sign = 0x8000; v = -v; }
        return (sign | v) & 0xFFFF;
    }

    private static int Interp(int a, int b, int[] w, int i) => (a * (64 - w[i]) + b * w[i] + 32) >> 6;

    /// <summary>Décode un bloc de 16 octets en 16 pixels RGB de demi-flottants (48 valeurs : R, G, B par pixel). Bloc réservé : zéros.</summary>
    public static void DecodeHalf(ReadOnlySpan<byte> blk, bool signed, Span<ushort> rgb)
    {
        var br = new Bits(blk);
        int key = br.Read(2);
        if (key > 1) key |= br.Read(3) << 2;
        int mode = ModeId[key];
        if (mode < 0) { rgb[..48].Clear(); return; }
        Span<int> r = stackalloc int[4], g = stackalloc int[4], b = stackalloc int[4];
        r.Clear(); g.Clear(); b.Clear();
        int part = 0;
        var ops = ModeOps[key]!;
        for (int i = 0; i + 4 < ops.Length; i += 5)
        {
            int c = ops[i], idx = ops[i + 1], count = ops[i + 3], shift = ops[i + 4];
            if (c == 3) { part = br.Read(count); continue; }
            int v = ops[i + 2] != 0 ? br.ReadRev(count) : br.Read(count);
            if (c == 0) r[idx] |= v << shift;
            else if (c == 1) g[idx] |= v << shift;
            else b[idx] |= v << shift;
        }
        int np = mode >= 10 ? 0 : 1;
        int eb = ActualBits[mode];
        if (signed) { r[0] = ExtendSign(r[0], eb); g[0] = ExtendSign(g[0], eb); b[0] = ExtendSign(b[0], eb); }
        if ((mode != 9 && mode != 10) || signed)
            for (int i = 1; i < (np + 1) * 2; i++)
            {
                r[i] = ExtendSign(r[i], ActualBits[14 + mode]);
                g[i] = ExtendSign(g[i], ActualBits[28 + mode]);
                b[i] = ExtendSign(b[i], ActualBits[42 + mode]);
            }
        if (mode != 9 && mode != 10)
            for (int i = 1; i < (np + 1) * 2; i++)
            {
                r[i] = TransformInverse(r[i], r[0], eb, signed);
                g[i] = TransformInverse(g[i], g[0], eb, signed);
                b[i] = TransformInverse(b[i], b[0], eb, signed);
            }
        for (int i = 0; i < (np + 1) * 2; i++)
        {
            r[i] = Unquantize(r[i], eb, signed);
            g[i] = Unquantize(g[i], eb, signed);
            b[i] = Unquantize(b[i], eb, signed);
        }
        var w = mode >= 10 ? Weights4 : Weights3;
        for (int y = 0; y < 4; y++)
            for (int x = 0; x < 4; x++)
            {
                int marker = mode >= 10 ? ((x | y) == 0 ? 128 : 0) : Partitions[part * 16 + y * 4 + x];
                int bits = mode >= 10 ? 4 : 3;
                if ((marker & 0x80) != 0) bits--;
                int an = (marker & 1) * 2;
                int index = br.Read(bits);
                int o = (y * 4 + x) * 3;
                rgb[o] = (ushort)FinishUnquantize(Interp(r[an], r[an + 1], w, index), signed);
                rgb[o + 1] = (ushort)FinishUnquantize(Interp(g[an], g[an + 1], w, index), signed);
                rgb[o + 2] = (ushort)FinishUnquantize(Interp(b[an], b[an + 1], w, index), signed);
            }
    }

    private static byte[]? _tone;
    private static byte[] Tone => _tone ??= BuildTone();

    /// <summary>Demi-flottant -> octet d'aperçu : négatifs et NaN à 0, Reinhard x/(1+x), puis gamma 1/2,2.</summary>
    private static byte[] BuildTone()
    {
        var t = new byte[65536];
        for (int i = 0; i < t.Length; i++)
        {
            float f = (float)BitConverter.UInt16BitsToHalf((ushort)i);
            if (float.IsNaN(f) || f <= 0f) continue;
            double mapped = float.IsPositiveInfinity(f) ? 1.0 : f / (1.0 + f);
            t[i] = (byte)(Math.Pow(Math.Clamp(mapped, 0.0, 1.0), 1.0 / 2.2) * 255.0 + 0.5);
        }
        return t;
    }

    /// <summary>Décode un bloc vers 16 pixels RGBA 8 bits (64 octets), alpha 255 : aperçu tonemappé.</summary>
    public static void DecodeRgba(ReadOnlySpan<byte> blk, bool signed, Span<byte> rgba)
    {
        Span<ushort> half = stackalloc ushort[48];
        DecodeHalf(blk, signed, half);
        var tone = Tone;
        for (int i = 0; i < 16; i++)
        {
            rgba[i * 4] = tone[half[i * 3]];
            rgba[i * 4 + 1] = tone[half[i * 3 + 1]];
            rgba[i * 4 + 2] = tone[half[i * 3 + 2]];
            rgba[i * 4 + 3] = 255;
        }
    }
}
