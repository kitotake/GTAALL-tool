using System.Buffers.Binary;
using GtaAll.Core.Media;

namespace GtaAll.Imaging;

/// <summary>Informations d'un fichier DDS.</summary>
public sealed record DdsInfo(int Width, int Height, int MipCount, string FormatName, bool IsCubemap, bool IsVolume, int ArraySize, bool HasDx10Header, bool Decodable)
{
    public int DataOffset { get; init; }
}

/// <summary>
/// Lecteur DDS : en-tête classique et DX10, formats compressés BC1 à BC7 (BC6H en aperçu tonemappé), formats non compressés usuels
/// (masques de bits 8/16/24/32 bits, luminance, alpha, R8, RG8, R16, RGBA16, RGBA16 flottant). Variante BC6H signée (DXGI 96) : non vérifiée contre un décodeur indépendant.
/// Pour les cubes, volumes et tableaux, c'est la première face, tranche ou entrée qui est affichée.
/// </summary>
public static class DdsReader
{
    public static bool HasSignature(ReadOnlySpan<byte> d) => d.Length >= 4 && d[..4].SequenceEqual("DDS "u8);

    private enum Kind { Bc1, Bc2, Bc3, Bc4, Bc5, Bc6, Bc6s, Bc7, Masked, Rgba8, Bgra8, Bgrx8, R8, A8, Rg8, R16, Rgba16, Rgba16f, R16f, Unsupported }

    private sealed record Layout(Kind Kind, string Name, int BitsPerPixel, uint RMask = 0, uint GMask = 0, uint BMask = 0, uint AMask = 0, bool Luminance = false);

    public static DdsInfo ReadInfo(ReadOnlySpan<byte> d)
    {
        var (info, _) = Parse(d);
        return info;
    }

    public static RasterImage Decode(ReadOnlySpan<byte> d, out DdsInfo info, int mip = 0)
    {
        var (i, layout) = Parse(d);
        info = i;
        if (!i.Decodable) throw new NotSupportedException($"Format DDS {i.FormatName} non décodé.");
        if (mip < 0 || mip >= i.MipCount) throw new ArgumentOutOfRangeException(nameof(mip));
        int offset = i.DataOffset;
        for (int m = 0; m < mip; m++) offset += checked((int)MipSize(layout, Math.Max(1, i.Width >> m), Math.Max(1, i.Height >> m)));
        int w = Math.Max(1, i.Width >> mip), h = Math.Max(1, i.Height >> mip);
        long need = MipSize(layout, w, h);
        if (offset > d.Length) throw new InvalidDataException("Données DDS absentes.");
        var data = d[offset..];
        // fichier tronqué : on décode ce qui est là (le reste reste noir transparent) plutôt que de tout refuser
        return new RasterImage(w, h, DecodePixels(layout, data[..(int)Math.Min(need, data.Length)], w, h));
    }

    private static long MipSize(Layout l, int w, int h) => l.Kind switch
    {
        Kind.Bc1 or Kind.Bc4 => (long)((w + 3) / 4) * ((h + 3) / 4) * 8,
        Kind.Bc2 or Kind.Bc3 or Kind.Bc5 or Kind.Bc6 or Kind.Bc6s or Kind.Bc7 => (long)((w + 3) / 4) * ((h + 3) / 4) * 16,
        _ => (long)((w * l.BitsPerPixel + 7) / 8) * h
    };

    private static uint U(ReadOnlySpan<byte> d, int o) => BinaryPrimitives.ReadUInt32LittleEndian(d.Slice(o, 4));

    private static (DdsInfo, Layout) Parse(ReadOnlySpan<byte> d)
    {
        if (!HasSignature(d)) throw new InvalidDataException("Signature DDS absente.");
        if (d.Length < 128) throw new InvalidDataException("En-tête DDS tronqué.");
        if (U(d, 4) != 124) throw new InvalidDataException("Taille d'en-tête DDS invalide.");
        int h = (int)U(d, 12), w = (int)U(d, 16), mips = Math.Max(1, (int)U(d, 28));
        uint pfFlags = U(d, 80), fourCc = U(d, 84), bits = U(d, 88), caps2 = U(d, 112);
        bool cube = (caps2 & 0x200) != 0, volume = (caps2 & 0x200000) != 0;
        if (w <= 0 || h <= 0 || w > ImageLimits.MaxDimension || h > ImageLimits.MaxDimension) throw new InvalidDataException($"Dimensions DDS invalides ({w}×{h}).");
        mips = Math.Min(mips, 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)Math.Max(w, h)));

        Layout layout; int offset = 128; bool dx10 = false; int array = 1;
        if ((pfFlags & 4) != 0)
        {
            string cc = System.Text.Encoding.ASCII.GetString(d.Slice(84, 4));
            switch (cc)
            {
                case "DXT1": layout = new(Kind.Bc1, "BC1 (DXT1)", 4); break;
                case "DXT2": case "DXT3": layout = new(Kind.Bc2, "BC2 (DXT3)", 8); break;
                case "DXT4": case "DXT5": layout = new(Kind.Bc3, "BC3 (DXT5)", 8); break;
                case "ATI1": case "BC4U": layout = new(Kind.Bc4, "BC4", 4); break;
                case "ATI2": case "BC5U": layout = new(Kind.Bc5, "BC5", 8); break;
                case "DX10":
                    if (d.Length < 148) throw new InvalidDataException("En-tête DX10 tronqué.");
                    dx10 = true; offset = 148; array = Math.Max(1, (int)U(d, 140));
                    uint misc = U(d, 136); if ((misc & 4) != 0) cube = true;
                    layout = FromDxgi((int)U(d, 128));
                    break;
                default:
                    layout = fourCc switch
                    {
                        36 => new(Kind.Rgba16, "RGBA16", 64),
                        111 => new(Kind.R16f, "R16 flottant", 16),
                        113 => new(Kind.Rgba16f, "RGBA16 flottant", 64),
                        _ => new(Kind.Unsupported, $"FourCC « {cc.Trim('\0')} »", 0)
                    };
                    break;
            }
        }
        else if ((pfFlags & 0x40) != 0 || (pfFlags & 0x20000) != 0 || (pfFlags & 0x2) != 0)
        {
            if (bits is not (8 or 16 or 24 or 32)) layout = new(Kind.Unsupported, $"{bits} bits par pixel", 0);
            else
            {
                bool lum = (pfFlags & 0x20000) != 0;
                uint r = U(d, 92), g = U(d, 96), b = U(d, 100), a = (pfFlags & 0x1) != 0 || (pfFlags & 0x2) != 0 ? U(d, 104) : 0;
                layout = new(Kind.Masked, lum ? $"Luminance {bits} bits" : (pfFlags & 0x2) != 0 && (pfFlags & 0x40) == 0 ? "Alpha 8 bits" : $"RVB(A) {bits} bits", (int)bits, r, g, b, a, lum);
            }
        }
        else layout = new(Kind.Unsupported, "format de pixels inconnu", 0);

        bool ok = layout.Kind != Kind.Unsupported;
        return (new DdsInfo(w, h, mips, layout.Name, cube, volume, array, dx10, ok) { DataOffset = offset }, layout);
    }

    private static Layout FromDxgi(int f) => f switch
    {
        >= 70 and <= 72 => new(Kind.Bc1, "BC1", 4),
        >= 73 and <= 75 => new(Kind.Bc2, "BC2", 8),
        >= 76 and <= 78 => new(Kind.Bc3, "BC3", 8),
        >= 79 and <= 81 => new(Kind.Bc4, "BC4", 4),
        >= 82 and <= 84 => new(Kind.Bc5, "BC5", 8),
        94 or 95 => new(Kind.Bc6, "BC6H (HDR)", 8),
        96 => new(Kind.Bc6s, "BC6H signé (HDR)", 8),
        >= 97 and <= 99 => new(Kind.Bc7, "BC7", 8),
        >= 27 and <= 32 => new(Kind.Rgba8, "RGBA8", 32),
        87 or 90 or 91 => new(Kind.Bgra8, "BGRA8", 32),
        88 or 92 or 93 => new(Kind.Bgrx8, "BGRX8", 32),
        >= 60 and <= 64 => new(Kind.R8, "R8", 8),
        65 => new(Kind.A8, "A8", 8),
        >= 48 and <= 52 => new(Kind.Rg8, "RG8", 16),
        >= 53 and <= 57 and not 54 => new(Kind.R16, "R16", 16),
        54 => new(Kind.R16f, "R16 flottant", 16),
        11 => new(Kind.Rgba16, "RGBA16", 64),
        10 => new(Kind.Rgba16f, "RGBA16 flottant", 64),
        _ => new(Kind.Unsupported, $"DXGI {f}", 0)
    };

    private static byte[] DecodePixels(Layout l, ReadOnlySpan<byte> data, int w, int h)
    {
        ImageLimits.CheckRgbaSize(w, h);
        switch (l.Kind)
        {
            case Kind.Bc1: return BcDecoder.Decode(BcDecoder.Format.Bc1, data, w, h);
            case Kind.Bc2: return BcDecoder.Decode(BcDecoder.Format.Bc2, data, w, h);
            case Kind.Bc3: return BcDecoder.Decode(BcDecoder.Format.Bc3, data, w, h);
            case Kind.Bc4: return BcDecoder.Decode(BcDecoder.Format.Bc4, data, w, h);
            case Kind.Bc5: return BcDecoder.Decode(BcDecoder.Format.Bc5, data, w, h);
            case Kind.Bc6: return BcDecoder.Decode(BcDecoder.Format.Bc6, data, w, h);
            case Kind.Bc6s: return BcDecoder.Decode(BcDecoder.Format.Bc6s, data, w, h);
            case Kind.Bc7: return BcDecoder.Decode(BcDecoder.Format.Bc7, data, w, h);
        }
        var o = new byte[w * h * 4];
        int bpp = (l.BitsPerPixel + 7) / 8, rowBytes = (w * l.BitsPerPixel + 7) / 8;
        for (int y = 0; y < h; y++)
        {
            int rowStart = y * rowBytes;
            for (int x = 0; x < w; x++)
            {
                int p = rowStart + x * bpp, d = (y * w + x) * 4;
                if (p + bpp > data.Length) return o;   // fichier tronqué : le reste reste à zéro
                switch (l.Kind)
                {
                    case Kind.Rgba8: o[d] = data[p]; o[d + 1] = data[p + 1]; o[d + 2] = data[p + 2]; o[d + 3] = data[p + 3]; break;
                    case Kind.Bgra8: o[d] = data[p + 2]; o[d + 1] = data[p + 1]; o[d + 2] = data[p]; o[d + 3] = data[p + 3]; break;
                    case Kind.Bgrx8: o[d] = data[p + 2]; o[d + 1] = data[p + 1]; o[d + 2] = data[p]; o[d + 3] = 255; break;
                    case Kind.R8: case Kind.A8: o[d] = o[d + 1] = o[d + 2] = data[p]; o[d + 3] = 255; break;
                    case Kind.Rg8: o[d] = data[p]; o[d + 1] = data[p + 1]; o[d + 2] = 0; o[d + 3] = 255; break;
                    case Kind.R16: o[d] = o[d + 1] = o[d + 2] = data[p + 1]; o[d + 3] = 255; break;
                    case Kind.R16f: o[d] = o[d + 1] = o[d + 2] = HalfToByte(data, p); o[d + 3] = 255; break;
                    case Kind.Rgba16: for (int c = 0; c < 4; c++) o[d + c] = data[p + c * 2 + 1]; break;
                    case Kind.Rgba16f: for (int c = 0; c < 4; c++) o[d + c] = HalfToByte(data, p + c * 2); break;
                    case Kind.Masked:
                        {
                            uint v = 0;
                            for (int k = 0; k < bpp; k++) v |= (uint)data[p + k] << (8 * k);
                            if (l.Luminance)
                            {
                                byte g = Extract(v, l.RMask == 0 ? (uint)((1UL << l.BitsPerPixel) - 1) : l.RMask);
                                o[d] = o[d + 1] = o[d + 2] = g; o[d + 3] = l.AMask != 0 ? Extract(v, l.AMask) : (byte)255;
                            }
                            else if (l.RMask == 0 && l.GMask == 0 && l.BMask == 0 && l.AMask != 0)
                            { o[d] = o[d + 1] = o[d + 2] = 255; o[d + 3] = Extract(v, l.AMask); }   // alpha seul : blanc + transparence
                            else
                            {
                                o[d] = Extract(v, l.RMask); o[d + 1] = Extract(v, l.GMask); o[d + 2] = Extract(v, l.BMask);
                                o[d + 3] = l.AMask != 0 ? Extract(v, l.AMask) : (byte)255;
                            }
                            break;
                        }
                }
            }
        }
        return o;
    }

    private static byte Extract(uint v, uint mask)
    {
        if (mask == 0) return 0;
        int shift = System.Numerics.BitOperations.TrailingZeroCount(mask);
        uint max = mask >> shift, val = (v & mask) >> shift;
        return (byte)(max == 0 ? 0 : (val * 255 + max / 2) / max);
    }

    private static byte HalfToByte(ReadOnlySpan<byte> d, int p)
    {
        float f = (float)BitConverter.ToHalf(d.Slice(p, 2));
        return float.IsNaN(f) ? (byte)0 : (byte)Math.Clamp(f * 255f + 0.5f, 0f, 255f);
    }
}
