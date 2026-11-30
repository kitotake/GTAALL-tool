using System.Buffers.Binary;
using System.IO.Compression;
using GtaAll.Core.Media;

namespace GtaAll.Imaging;

/// <summary>Informations lues dans l'en-tête PNG.</summary>
public sealed record PngInfo(int Width, int Height, int BitDepth, int ColorType, bool Interlaced)
{
    public string ColorName => ColorType switch { 0 => "niveaux de gris", 2 => "RVB", 3 => "palette", 4 => "gris + alpha", 6 => "RVBA", _ => $"type {ColorType}" };
}

/// <summary>
/// Décodeur PNG complet sans dépendance : tous les types de couleur (0, 2, 3, 4, 6), profondeurs 1 à 16 bits,
/// transparence tRNS, entrelacement Adam7. Les sommes de contrôle CRC ne sont pas vérifiées (aperçu seulement).
/// </summary>
public static class PngDecoder
{
    private static readonly byte[] Signature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
    public static bool HasSignature(ReadOnlySpan<byte> d) => d.Length >= 8 && d[..8].SequenceEqual(Signature);

    public static RasterImage Decode(ReadOnlySpan<byte> data, out PngInfo info)
    {
        if (!HasSignature(data)) throw new InvalidDataException("Signature PNG absente.");
        int pos = 8;
        PngInfo? hdr = null; byte[]? palette = null; byte[]? trns = null;
        var idat = new MemoryStream();
        bool end = false;
        while (pos + 12 <= data.Length && !end)
        {
            uint len = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(pos, 4));
            var type = data.Slice(pos + 4, 4);
            if (len > data.Length - pos - 12) throw new InvalidDataException("Bloc PNG tronqué.");
            var body = data.Slice(pos + 8, (int)len);
            if (type.SequenceEqual("IHDR"u8))
            {
                if (len < 13) throw new InvalidDataException("IHDR invalide.");
                int w = (int)BinaryPrimitives.ReadUInt32BigEndian(body), h = (int)BinaryPrimitives.ReadUInt32BigEndian(body[4..]);
                if (body[10] != 0 || body[11] != 0) throw new InvalidDataException("Méthode de compression ou de filtrage PNG inconnue.");
                if (body[12] > 1) throw new InvalidDataException("Méthode d'entrelacement PNG inconnue.");
                hdr = new PngInfo(w, h, body[8], body[9], body[12] == 1);
            }
            else if (type.SequenceEqual("PLTE"u8)) palette = body.ToArray();
            else if (type.SequenceEqual("tRNS"u8)) trns = body.ToArray();
            else if (type.SequenceEqual("IDAT"u8)) idat.Write(body);
            else if (type.SequenceEqual("IEND"u8)) end = true;
            pos += 12 + (int)len;
        }
        if (hdr == null) throw new InvalidDataException("IHDR absent.");
        if (idat.Length == 0) throw new InvalidDataException("Aucune donnée d'image (IDAT).");
        info = hdr;

        int channels = hdr.ColorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => throw new InvalidDataException($"Type de couleur PNG {hdr.ColorType} inconnu.") };
        bool depthOk = hdr.ColorType switch
        {
            0 => hdr.BitDepth is 1 or 2 or 4 or 8 or 16,
            3 => hdr.BitDepth is 1 or 2 or 4 or 8,
            _ => hdr.BitDepth is 8 or 16
        };
        if (!depthOk) throw new InvalidDataException($"Profondeur {hdr.BitDepth} bits invalide pour le type de couleur {hdr.ColorType}.");
        if (hdr.ColorType == 3 && palette == null) throw new InvalidDataException("Palette PNG absente.");

        int total = ImageLimits.CheckRgbaSize(hdr.Width, hdr.Height);
        var rgba = new byte[total];
        idat.Position = 0;
        using var z = new ZLibStream(idat, CompressionMode.Decompress);
        int bitsPerPixel = channels * hdr.BitDepth;
        int bpp = Math.Max(1, bitsPerPixel / 8);

        var passes = hdr.Interlaced
            ? new (int x0, int y0, int dx, int dy)[] { (0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2) }
            : new (int, int, int, int)[] { (0, 0, 1, 1) };
        foreach (var (x0, y0, dx, dy) in passes)
        {
            int pw = (hdr.Width - x0 + dx - 1) / dx, ph = (hdr.Height - y0 + dy - 1) / dy;
            if (pw <= 0 || ph <= 0) continue;
            int rowBytes = (pw * bitsPerPixel + 7) / 8;
            var prev = new byte[rowBytes]; var cur = new byte[rowBytes];
            for (int row = 0; row < ph; row++)
            {
                int ft = z.ReadByte();
                if (ft < 0) throw new InvalidDataException("Données PNG tronquées.");
                z.ReadExactly(cur, 0, rowBytes);
                Unfilter(ft, cur, prev, bpp);
                int y = y0 + row * dy;
                for (int i = 0; i < pw; i++)
                {
                    int x = x0 + i * dx;
                    WritePixel(hdr, channels, cur, i, palette, trns, rgba, (y * hdr.Width + x) * 4);
                }
                (prev, cur) = (cur, prev);
            }
        }
        return new RasterImage(hdr.Width, hdr.Height, rgba);
    }

    private static void Unfilter(int type, byte[] cur, byte[] prev, int bpp)
    {
        int n = cur.Length;
        switch (type)
        {
            case 0: break;
            case 1: for (int i = bpp; i < n; i++) cur[i] = (byte)(cur[i] + cur[i - bpp]); break;
            case 2: for (int i = 0; i < n; i++) cur[i] = (byte)(cur[i] + prev[i]); break;
            case 3:
                for (int i = 0; i < n; i++) { int left = i >= bpp ? cur[i - bpp] : 0; cur[i] = (byte)(cur[i] + ((left + prev[i]) >> 1)); }
                break;
            case 4:
                for (int i = 0; i < n; i++)
                {
                    int a = i >= bpp ? cur[i - bpp] : 0, b = prev[i], c = i >= bpp ? prev[i - bpp] : 0;
                    int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                    cur[i] = (byte)(cur[i] + (pa <= pb && pa <= pc ? a : pb <= pc ? b : c));
                }
                break;
            default: throw new InvalidDataException($"Filtre PNG {type} inconnu.");
        }
    }

    private static int Sample(byte[] row, int index, int depth)
    {
        switch (depth)
        {
            case 8: return row[index];
            case 16: return row[index * 2] << 8 | row[index * 2 + 1];
            default:
                int perByte = 8 / depth, b = row[index / perByte];
                int shift = 8 - depth * (index % perByte + 1);
                return (b >> shift) & ((1 << depth) - 1);
        }
    }

    private static void WritePixel(PngInfo h, int ch, byte[] row, int i, byte[]? pal, byte[]? trns, byte[] rgba, int o)
    {
        int depth = h.BitDepth, max = (1 << depth) - 1;
        int To8(int v) => depth == 8 ? v : depth == 16 ? v >> 8 : v * 255 / max;
        switch (h.ColorType)
        {
            case 0:
                {
                    int v = Sample(row, i, depth);
                    byte g = (byte)To8(v);
                    rgba[o] = rgba[o + 1] = rgba[o + 2] = g;
                    rgba[o + 3] = trns is { Length: >= 2 } && (trns[0] << 8 | trns[1]) == v ? (byte)0 : (byte)255;
                    break;
                }
            case 2:
                {
                    int r = Sample(row, i * 3, depth), g = Sample(row, i * 3 + 1, depth), b = Sample(row, i * 3 + 2, depth);
                    rgba[o] = (byte)To8(r); rgba[o + 1] = (byte)To8(g); rgba[o + 2] = (byte)To8(b);
                    bool key = trns is { Length: >= 6 } && (trns[0] << 8 | trns[1]) == r && (trns[2] << 8 | trns[3]) == g && (trns[4] << 8 | trns[5]) == b;
                    rgba[o + 3] = key ? (byte)0 : (byte)255;
                    break;
                }
            case 3:
                {
                    int idx = Sample(row, i, depth);
                    if (idx * 3 + 2 < pal!.Length) { rgba[o] = pal[idx * 3]; rgba[o + 1] = pal[idx * 3 + 1]; rgba[o + 2] = pal[idx * 3 + 2]; }
                    rgba[o + 3] = trns != null && idx < trns.Length ? trns[idx] : (byte)255;
                    break;
                }
            case 4:
                {
                    byte g = (byte)To8(Sample(row, i * 2, depth));
                    rgba[o] = rgba[o + 1] = rgba[o + 2] = g; rgba[o + 3] = (byte)To8(Sample(row, i * 2 + 1, depth));
                    break;
                }
            default:
                rgba[o] = (byte)To8(Sample(row, i * 4, depth)); rgba[o + 1] = (byte)To8(Sample(row, i * 4 + 1, depth));
                rgba[o + 2] = (byte)To8(Sample(row, i * 4 + 2, depth)); rgba[o + 3] = (byte)To8(Sample(row, i * 4 + 3, depth));
                break;
        }
    }
}
