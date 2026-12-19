using System.Buffers.Binary;
using GtaAll.Core.Media;

namespace GtaAll.Imaging;

/// <summary>BMP : lecture (1, 4, 8, 16, 24, 32 bits, masques, palette, sens haut/bas) et écriture (24 bits, ou 32 bits avec alpha).</summary>
public static class BmpCodec
{
    public static bool HasSignature(ReadOnlySpan<byte> d) => d.Length >= 2 && d[0] == 'B' && d[1] == 'M';

        private static uint U32(ReadOnlySpan<byte> d, int o) => BinaryPrimitives.ReadUInt32LittleEndian(d.Slice(o, 4));
    private static int I32(ReadOnlySpan<byte> d, int o) => BinaryPrimitives.ReadInt32LittleEndian(d.Slice(o, 4));
    private static ushort U16(ReadOnlySpan<byte> d, int o) => BinaryPrimitives.ReadUInt16LittleEndian(d.Slice(o, 2));

public static RasterImage Decode(ReadOnlySpan<byte> d)
    {
        if (!HasSignature(d) || d.Length < 26) throw new InvalidDataException("Signature BMP absente.");
        long dataOff = U32(d, 10);   // au-delà du fichier : aucune ligne n'est lue
        uint declaredHdr = U32(d, 14);
        if (declaredHdr != 12 && (declaredHdr < 40 || declaredHdr > d.Length - 14)) throw new InvalidDataException("En-tête BMP non pris en charge.");
        int hdrSize = (int)declaredHdr;
        int w, h, bits, comp = 0, colors = 0; bool core = hdrSize == 12;
        if (core) { w = U16(d, 18); h = U16(d, 20); bits = U16(d, 24); }
        else
        {
            w = I32(d, 18); h = I32(d, 22); bits = U16(d, 28); comp = (int)U32(d, 30); colors = (int)U32(d, 46);
        }
        bool topDown = h < 0;
        if (h == int.MinValue) throw new InvalidDataException("Hauteur BMP invalide.");
        h = Math.Abs(h);
        if (comp is not (0 or 3)) throw new NotSupportedException("BMP compressé (RLE) non pris en charge.");
        if (bits is not (1 or 4 or 8 or 16 or 24 or 32)) throw new InvalidDataException($"BMP {bits} bits non pris en charge.");
        int total = ImageLimits.CheckRgbaSize(w, h);

        uint rm = 0, gm = 0, bm = 0, am = 0;
        int palOff = 14 + hdrSize;
        if (bits >= 16)
        {
            if (comp == 3)
            {
                int mo = hdrSize >= 52 ? 54 : 14 + hdrSize;   // masques dans l'en-tête (V2+) ou juste après
                if (mo + 12 > d.Length) throw new InvalidDataException("Masques BMP tronqués.");
                rm = U32(d, mo); gm = U32(d, mo + 4); bm = U32(d, mo + 8);
                if (hdrSize >= 56) am = U32(d, 66);
                if (hdrSize < 52) palOff += 12;
            }
            else if (bits == 16) { rm = 0x7C00; gm = 0x03E0; bm = 0x001F; }
            else { rm = 0xFF0000; gm = 0xFF00; bm = 0xFF; }
        }
        int palCount = bits <= 8 ? (colors != 0 ? colors : 1 << bits) : 0, palEntry = core ? 3 : 4;
        var rgba = new byte[total];
        int stride = (w * bits + 31) / 32 * 4;
        bool anyAlpha = false;
        for (int y = 0; y < h; y++)
        {
            long rowStart = dataOff + (long)(topDown ? y : h - 1 - y) * stride;
            if (rowStart + (w * bits + 7) / 8 > d.Length) continue;   // ligne absente (fichier tronqué) : elle reste transparente
            int srcRow = (int)rowStart;
            for (int x = 0; x < w; x++)
            {
                int o = (y * w + x) * 4;
                switch (bits)
                {
                    case 1: case 4: case 8:
                        {
                            int idx;
                            if (bits == 8) idx = d[srcRow + x];
                            else { int per = 8 / bits, b = d[srcRow + x / per]; idx = (b >> (8 - bits * (x % per + 1))) & ((1 << bits) - 1); }
                            int po = palOff + idx * palEntry;
                            if (idx < palCount && po + 3 <= d.Length) { rgba[o] = d[po + 2]; rgba[o + 1] = d[po + 1]; rgba[o + 2] = d[po]; }
                            rgba[o + 3] = 255;
                            break;
                        }
                    case 24: rgba[o] = d[srcRow + x * 3 + 2]; rgba[o + 1] = d[srcRow + x * 3 + 1]; rgba[o + 2] = d[srcRow + x * 3]; rgba[o + 3] = 255; break;
                    default:
                        {
                            uint v = bits == 16 ? U16(d, srcRow + x * 2) : U32(d, srcRow + x * 4);
                            rgba[o] = Channel(v, rm); rgba[o + 1] = Channel(v, gm); rgba[o + 2] = Channel(v, bm);
                            // alpha seulement via un masque explicite (en-têtes V4/V5) : le 4e octet d'un BI_RGB 32 bits est « réservé »
                            rgba[o + 3] = am != 0 ? Channel(v, am) : (byte)255;
                            if (rgba[o + 3] != 0) anyAlpha = true;
                            break;
                        }
                }
            }
        }
        // masque alpha présent mais entièrement nul (cas courant d'écrivains maladroits) : image affichée opaque
        if (am != 0 && !anyAlpha) for (int i = 3; i < rgba.Length; i += 4) rgba[i] = 255;
        return new RasterImage(w, h, rgba);
    }

    private static byte Channel(uint v, uint mask)
    {
        if (mask == 0) return 0;
        int shift = System.Numerics.BitOperations.TrailingZeroCount(mask);
        uint max = mask >> shift;
        return (byte)(((v & mask) >> shift) * 255 / max);
    }

    public static byte[] Encode(RasterImage img)
    {
        bool alpha = img.HasTransparency();
        int bpp = alpha ? 4 : 3, stride = (img.Width * bpp + 3) / 4 * 4, hdr = alpha ? 108 : 40;
        int dataOff = 14 + hdr, size = dataOff + stride * img.Height;
        var o = new byte[size];
        o[0] = (byte)'B'; o[1] = (byte)'M';
        BinaryPrimitives.WriteUInt32LittleEndian(o.AsSpan(2), (uint)size);
        BinaryPrimitives.WriteUInt32LittleEndian(o.AsSpan(10), (uint)dataOff);
        BinaryPrimitives.WriteUInt32LittleEndian(o.AsSpan(14), (uint)hdr);
        BinaryPrimitives.WriteInt32LittleEndian(o.AsSpan(18), img.Width);
        BinaryPrimitives.WriteInt32LittleEndian(o.AsSpan(22), img.Height);
        BinaryPrimitives.WriteUInt16LittleEndian(o.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(o.AsSpan(28), (ushort)(bpp * 8));
        if (alpha)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(o.AsSpan(30), 3);   // BI_BITFIELDS
            BinaryPrimitives.WriteUInt32LittleEndian(o.AsSpan(54), 0x00FF0000);
            BinaryPrimitives.WriteUInt32LittleEndian(o.AsSpan(58), 0x0000FF00);
            BinaryPrimitives.WriteUInt32LittleEndian(o.AsSpan(62), 0x000000FF);
            BinaryPrimitives.WriteUInt32LittleEndian(o.AsSpan(66), 0xFF000000);
            BinaryPrimitives.WriteUInt32LittleEndian(o.AsSpan(70), 0x73524742);   // « sRGB »
        }
        for (int y = 0; y < img.Height; y++)
        {
            int src = (img.Height - 1 - y) * img.Width * 4, dst = dataOff + y * stride;
            for (int x = 0; x < img.Width; x++)
            {
                o[dst + x * bpp] = img.Rgba[src + x * 4 + 2]; o[dst + x * bpp + 1] = img.Rgba[src + x * 4 + 1]; o[dst + x * bpp + 2] = img.Rgba[src + x * 4];
                if (alpha) o[dst + x * bpp + 3] = img.Rgba[src + x * 4 + 3];
            }
        }
        return o;
    }
}

/// <summary>TGA : lecture (palette, couleurs vraies, niveaux de gris, avec ou sans RLE, 8/15/16/24/32 bits) et écriture 32 bits non compressée.</summary>
public static class TgaCodec
{
    /// <summary>Le TGA n'a pas de signature de début : on vérifie que l'en-tête est plausible.</summary>
    public static bool LooksLikeTga(ReadOnlySpan<byte> d)
    {
        if (d.Length < 18) return false;
        int cmType = d[1], type = d[2], depth = d[16];
        if (cmType > 1 || type is not (1 or 2 or 3 or 9 or 10 or 11)) return false;
        if (depth is not (8 or 15 or 16 or 24 or 32)) return false;
        int w = d[12] | d[13] << 8, h = d[14] | d[15] << 8;
        return w > 0 && h > 0;
    }

    public static RasterImage Decode(ReadOnlySpan<byte> d)
    {
        if (!LooksLikeTga(d)) throw new InvalidDataException("En-tête TGA invalide.");
        int idLen = d[0], cmType = d[1], type = d[2];
        int cmFirst = d[3] | d[4] << 8, cmLen = d[5] | d[6] << 8, cmBits = d[7];
        int w = d[12] | d[13] << 8, h = d[14] | d[15] << 8, depth = d[16], desc = d[17];
        bool rle = type >= 9, gray = type is 3 or 11, mapped = type is 1 or 9;
        int total = ImageLimits.CheckRgbaSize(w, h);
        int pos = 18 + idLen;
        byte[] pal = Array.Empty<byte>(); int palBytes = (cmBits + 7) / 8;
        if (cmType == 1)
        {
            int size = cmLen * palBytes;
            if (pos + size > d.Length) throw new InvalidDataException("Palette TGA tronquée.");
            pal = d.Slice(pos, size).ToArray(); pos += size;
        }
        if (mapped && cmType != 1) throw new InvalidDataException("TGA indexé sans palette.");
        if (mapped && cmBits is not (15 or 16 or 24 or 32)) throw new InvalidDataException($"Palette TGA de {cmBits} bits non prise en charge.");
        if (mapped || gray ? depth is not (8 or 16) : depth == 8) throw new InvalidDataException($"TGA {depth} bits incompatible avec le type d'image {type}.");
        int bpp = (depth + 7) / 8;
        var rgba = new byte[total];
        bool topFirst = (desc & 0x20) != 0, rightFirst = (desc & 0x10) != 0;
        int count = w * h, px = 0;
        Span<byte> tmp = stackalloc byte[4];

        void Put(int index, ReadOnlySpan<byte> src)
        {
            int y = index / w, x = index % w;
            if (!topFirst) y = h - 1 - y;
            if (rightFirst) x = w - 1 - x;
            int o = (y * w + x) * 4;
            if (mapped)
            {
                int idx = src[0] - cmFirst;
                if (idx >= 0 && (idx + 1) * palBytes <= pal.Length)
                {
                    int p = idx * palBytes;
                    if (palBytes >= 3) { rgba[o] = pal[p + 2]; rgba[o + 1] = pal[p + 1]; rgba[o + 2] = pal[p]; rgba[o + 3] = palBytes == 4 ? pal[p + 3] : (byte)255; }
                    else { int v = pal[p] | pal[p + 1] << 8; Unpack16(v, rgba, o); }
                }
                return;
            }
            if (gray) { rgba[o] = rgba[o + 1] = rgba[o + 2] = src[0]; rgba[o + 3] = depth == 16 ? src[1] : (byte)255; return; }
            switch (depth)
            {
                case 15: case 16: Unpack16(src[0] | src[1] << 8, rgba, o); break;
                case 24: rgba[o] = src[2]; rgba[o + 1] = src[1]; rgba[o + 2] = src[0]; rgba[o + 3] = 255; break;
                default: rgba[o] = src[2]; rgba[o + 1] = src[1]; rgba[o + 2] = src[0]; rgba[o + 3] = (desc & 0x0F) == 0 ? (byte)255 : src[3]; break;
            }
        }

        while (px < count)
        {
            if (rle)
            {
                if (pos >= d.Length) break;
                int packet = d[pos++], n = (packet & 0x7F) + 1;
                if ((packet & 0x80) != 0)
                {
                    if (pos + bpp > d.Length) break;
                    d.Slice(pos, bpp).CopyTo(tmp); pos += bpp;
                    for (int i = 0; i < n && px < count; i++) Put(px++, tmp[..bpp]);
                }
                else
                    for (int i = 0; i < n && px < count; i++)
                    {
                        if (pos + bpp > d.Length) { px = count; break; }
                        Put(px++, d.Slice(pos, bpp)); pos += bpp;
                    }
            }
            else
            {
                if (pos + bpp > d.Length) break;   // tronqué : le reste reste transparent
                Put(px++, d.Slice(pos, bpp)); pos += bpp;
            }
        }
        return new RasterImage(w, h, rgba);
    }

    private static void Unpack16(int v, byte[] rgba, int o)
    {
        rgba[o] = (byte)(((v >> 10) & 31) * 255 / 31); rgba[o + 1] = (byte)(((v >> 5) & 31) * 255 / 31); rgba[o + 2] = (byte)((v & 31) * 255 / 31);
        rgba[o + 3] = 255;
    }

    public static byte[] Encode(RasterImage img)
    {
        if (img.Width > 65535 || img.Height > 65535) throw new NotSupportedException("Image trop grande pour le format TGA.");
        var o = new byte[18 + img.Rgba.Length];
        o[2] = 2; o[12] = (byte)img.Width; o[13] = (byte)(img.Width >> 8); o[14] = (byte)img.Height; o[15] = (byte)(img.Height >> 8);
        o[16] = 32; o[17] = 0x28;   // 8 bits d'alpha, origine en haut à gauche
        for (int i = 0; i < img.Rgba.Length; i += 4)
        { o[18 + i] = img.Rgba[i + 2]; o[18 + i + 1] = img.Rgba[i + 1]; o[18 + i + 2] = img.Rgba[i]; o[18 + i + 3] = img.Rgba[i + 3]; }
        return o;
    }
}
