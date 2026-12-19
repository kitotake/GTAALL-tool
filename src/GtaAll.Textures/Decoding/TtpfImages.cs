using GtaAll.Imaging;
using System.IO.Compression;
using GtaAll.Core.Formats;

namespace GtaAll.Textures.Decoding;

public sealed record DecodedTexture(int Width, int Height, byte[] Rgba, TexFmt Format, byte[] RawElements);

/// <summary>Cause précise pour laquelle une texture ne peut pas être décodée.</summary>
public enum TextureIssue
{
    None, MipOutOfRange, SliceOutOfRange, Volume3D, UnknownKind, CubeTileMode, UnknownFormat, TileMode, Layout, AddressRange,
    BcPack, UnknownChunk
}

/// <summary>Verdict de <see cref="TtpfImages.Diagnose"/> : décodable (<see cref="Issue"/> = None, message null) ou cause et message affichable.</summary>
public sealed record TextureDiagnosis(TextureIssue Issue, string? Message)
{
    public bool Ok => Issue == TextureIssue.None;
    public static readonly TextureDiagnosis Success = new(TextureIssue.None, null);

    /// <summary>Libellé court de la catégorie, pour les bilans (« 12 en blocs BCPack, 3 textures 3D… »).</summary>
    public static string Label(TextureIssue i) => i switch
    {
        TextureIssue.BcPack => "en blocs BCPack",
        TextureIssue.UnknownChunk => "en blocs de type inconnu",
        TextureIssue.Volume3D => "textures 3D",
        TextureIssue.UnknownKind => "type de ressource inconnu",
        TextureIssue.CubeTileMode => "cubes au tuilage inattendu",
        TextureIssue.UnknownFormat => "format de pixels non reconnu",
        TextureIssue.TileMode => "mode de tuilage non géré",
        TextureIssue.Layout => "disposition Gfx10 impossible",
        TextureIssue.AddressRange => "adresse hors du magasin",
        TextureIssue.MipOutOfRange or TextureIssue.SliceOutOfRange => "mip ou tranche inexistante",
        _ => "cause non précisée"
    };
}

/// <summary>Lecture de l'espace virtuel d'un magasin TTPF et décodage de la mip 0 d'une texture (lecture seule).</summary>
public static class TtpfImages
{
    /// <summary>
    /// Lit [virt, virt+len) de l'espace virtuel. Blocs zlib décompressés, blocs « stockés » copiés. Les blocs BCPack ne sont décodés que si
    /// un <see cref="IBcPackDecoder"/> est branché (<see cref="BcPackCodecs.Decoder"/>) ; sinon leurs octets restent à zéro et sont comptés
    /// dans <paramref name="missing"/>.
    /// </summary>
    public static byte[] ReadVirtual(Stream fs, TtpfStore st, long virt, long len, out long missing, TtpfChunkCache? cache = null)
    {
        var res = new byte[len];
        missing = 0;
        long end = virt + len;
        var ch = st.Chunks;
        for (int i = 0; i + 1 < ch.Count; i++)
        {
            long v0 = ch[i].VirtualOffset, v1 = ch[i + 1].VirtualOffset;
            if (v1 <= virt || v0 >= end) continue;
            if (v1 < v0) { missing += len; break; }   // table incohérente (adresses décroissantes) : ne rien inventer
            long s = Math.Max(virt, v0), e = Math.Min(end, v1);
            int flags = ch[i].Flags;
            if (flags is not (0x00 or 0x20) && !BcPackCodecs.CanDecode(flags)) { missing += e - s; continue; }
            long fileLen = ch[i + 1].FileOffset - ch[i].FileOffset - ch[i].Padding;
            if (fileLen <= 0 || fileLen > 256L << 20 || v1 - v0 > 1L << 30) { missing += e - s; continue; }
            byte[]? data;
            if (cache == null || !cache.TryGet(i, out data))
            {
                data = LoadChunk(fs, ch[i].FileOffset, fileLen, flags, v1 - v0);
                cache?.Put(i, data);
            }
            if (data == null) { missing += e - s; continue; }
            long from = s - v0, n = Math.Max(0, Math.Min(e - s, data.Length - from));
            if (n > 0) Array.Copy(data, from, res, s - virt, n);   // bloc plus court que prévu : le reste est compté manquant
            missing += (e - s) - n;
        }
        return res;
    }

    /// <summary>Lit un bloc du fichier et le décompresse si besoin. Retourne null si le flux zlib est invalide ou si le décodeur BCPack échoue.</summary>
    private static byte[]? LoadChunk(Stream fs, long fileOffset, long fileLen, int flags, long virtLen)
    {
        var raw = new byte[fileLen];
        fs.Position = fileOffset;
        fs.ReadExactly(raw);
        if (flags == 0x00) return raw;
        if (flags != 0x20) return BcPackCodecs.Decoder?.Decode(flags, raw, virtLen);
        using var z = new ZLibStream(new MemoryStream(raw), CompressionMode.Decompress);
        // virtLen vient de la table de blocs : il n'est pas préalloué tel quel (jusqu'à 1 Gio pour quelques octets) et le flux ne le dépasse pas.
        var ms = new MemoryStream((int)Math.Min(virtLen, Math.Max(64 << 10, 4 * fileLen)));
        var buffer = new byte[81920];
        try
        {
            while (ms.Length < virtLen)
            {
                int read = z.Read(buffer, 0, (int)Math.Min(buffer.Length, virtLen - ms.Length));
                if (read == 0) break;
                ms.Write(buffer, 0, read);
            }
        }
        catch (InvalidDataException) { return null; }
        return ms.ToArray();
    }

    /// <summary>Vrai pour une texture 3D (volume) : ses « tranches » sont les plans de profondeur.</summary>
    public static bool IsVolume(TtpfTexture t) => t.Kind == 6;

    /// <summary>Nombre de tranches d'une texture (1 : 2D simple ; 6 : cube ; N : tableau ou profondeur d'un volume), ou 1 si sa disposition n'est pas gérée.</summary>
    public static int SliceCount(TtpfTexture t) => TextureLayouts.LayoutFor(t, t.Mips)?.Slices ?? 1;

    /// <summary>Vrai pour un cube (tuilage 9-12).</summary>
    public static bool IsCube(TtpfTexture t) => TextureLayouts.IsCubeTile(t.TileMode);

    private static TextureDiagnosis Fail(TextureIssue i, string msg) => new(i, msg);

    /// <summary>
    /// Vérifie type, format, tuilage et position de la mip <paramref name="mip"/> de la tranche <paramref name="slice"/>, sans lire de données.
    /// Fournit la disposition et la plage d'octets quand tout est géré.
    /// </summary>
    private static TextureDiagnosis Plan(TtpfTexture t, int mip, int slice, out Gfx10Layout? layout, out long a, out long b)
    {
        layout = null; a = b = 0;
        if (mip < 0 || mip >= t.Mips) return Fail(TextureIssue.MipOutOfRange, "mip inexistante");
        if (t.Kind is not (2 or 4 or 6 or 10)) return Fail(TextureIssue.UnknownKind, $"type de ressource {t.Kind} inconnu : non géré");
        bool cube = TextureLayouts.IsCubeTile(t.TileMode);
        if (t.Kind == 4 && !cube) return Fail(TextureIssue.CubeTileMode, $"cube avec le mode de tuilage {t.TileMode} (9 à 12 attendus) : non géré");
        if (TextureLayouts.FromDxgi(t.DxgiFormat) == TexFmt.Unknown)
            return Fail(TextureIssue.UnknownFormat, t.FormatName.StartsWith("DXGI", StringComparison.Ordinal)
                ? $"format DXGI {t.DxgiFormat} non reconnu" : $"format {t.FormatName} (DXGI {t.DxgiFormat}) non reconnu");
        if (t.TileMode > 3 && !cube) return Fail(TextureIssue.TileMode, $"mode de tuilage {t.TileMode} non géré (0 à 3, et 9 à 12 pour les cubes)");
        layout = TextureLayouts.LayoutFor(t, t.Mips);
        if (layout == null && t.Kind == 6)
            return Fail(TextureIssue.Volume3D, $"texture 3D {t.FormatName} {t.Width}×{t.Height}×{t.Slices}, {t.Mips} mip(s), tuilage {t.TileMode} : seuls les volumes à une mip, " +
                "en tuilage 1 à 3 et à éléments non compressés de 2 ou 8 octets sont pris en charge");
        if (layout == null)
            return Fail(TextureIssue.Layout, $"disposition Gfx10 impossible pour {t.FormatName} {t.Width}×{t.Height} en tuilage {t.TileMode}" + (cube ? " (cube)" : ""));
        if (slice < 0 || slice >= layout.Slices) return Fail(TextureIssue.SliceOutOfRange, $"tranche {slice} inexistante ({layout.Slices} tranche(s))");
        (a, b) = layout.MipSpan(mip, slice);
        return TextureDiagnosis.Success;
    }

    /// <summary>
    /// Dit, sans lire aucun pixel, si la mip <paramref name="mip"/> de la tranche <paramref name="slice"/> peut être décodée, et sinon pourquoi
    /// (catégorie + message précis). Mêmes règles que <see cref="DecodeMip"/>.
    /// </summary>
    public static TextureDiagnosis Diagnose(TtpfStore st, TtpfTexture t, int mip = 0, int slice = 0)
    {
        var d = Plan(t, mip, slice, out _, out long a, out long b);
        if (!d.Ok) return d;
        long start = t.Virt + a, end = t.Virt + b;
        var ch = st.Chunks;
        for (int i = 0; i + 1 < ch.Count; i++)
        {
            long v0 = ch[i].VirtualOffset, v1 = ch[i + 1].VirtualOffset;
            if (v1 <= start || v0 >= end) continue;
            int fl = ch[i].Flags;
            if (fl is 0x00 or 0x20 || BcPackCodecs.CanDecode(fl)) continue;
            return BcPackCodecs.IsBcPack(fl)
                ? Fail(TextureIssue.BcPack, $"en blocs {ch[i].Codec} (non décodés : seul BCPack BC1 est pris en charge, de façon approchée)")
                : Fail(TextureIssue.UnknownChunk, $"bloc de type inconnu 0x{fl:X2} (non décodé)");
        }
        return TextureDiagnosis.Success;
    }

    /// <summary>
    /// Codes de codec (drapeaux de bloc) des blocs qui portent la mip 0 de la texture, sans doublon, dans l'ordre du magasin.
    /// Vide si la disposition de la texture n'est pas gérée (la plage de données est alors inconnue).
    /// </summary>
    public static IReadOnlyList<int> ChunkFlags(TtpfStore st, TtpfTexture t)
    {
        var res = new List<int>();
        var d = Plan(t, 0, 0, out _, out long a, out long b);
        if (!d.Ok) return res;
        long start = t.Virt + a, end = t.Virt + b;
        var ch = st.Chunks;
        for (int i = 0; i + 1 < ch.Count; i++)
        {
            long v0 = ch[i].VirtualOffset, v1 = ch[i + 1].VirtualOffset;
            if (v1 <= start || v0 >= end) continue;
            if (!res.Contains(ch[i].Flags)) res.Add(ch[i].Flags);
        }
        return res;
    }

    /// <summary>
    /// Vrai si la mip 0 de la texture s'appuie sur au moins un bloc BCPack décodé de façon approchée (rendu non exact bit à bit : à signaler).
    /// </summary>
    public static bool UsesApproximateBcPack(TtpfStore st, TtpfTexture t)
    {
        var d = Plan(t, 0, 0, out _, out long a, out long b);
        if (!d.Ok) return false;
        long start = t.Virt + a, end = t.Virt + b;
        var ch = st.Chunks;
        for (int i = 0; i + 1 < ch.Count; i++)
        {
            long v0 = ch[i].VirtualOffset, v1 = ch[i + 1].VirtualOffset;
            if (v1 <= start || v0 >= end) continue;
            if (BcPackCodecs.IsApproximate(ch[i].Flags)) return true;
        }
        return false;
    }

    /// <summary>Message d'indisponibilité de la mip <paramref name="mip"/> (null = décodable en principe). Voir <see cref="Diagnose"/>.</summary>
    public static string? Unavailable(TtpfStore st, TtpfTexture t, int mip = 0) => Diagnose(st, t, mip).Message;

    /// <summary>Décode la mip 0 (première tranche). Retourne null et un message si la texture n'est pas prise en charge.</summary>
    public static DecodedTexture? DecodeMip0(Stream fs, TtpfStore st, TtpfTexture t, out string? problem, TtpfChunkCache? cache = null) => DecodeMip(fs, st, t, 0, out problem, cache);

    /// <summary>
    /// Lit la mip <paramref name="mip"/> de la tranche <paramref name="slice"/> (0 pour une texture simple ; face d'un cube ; entrée d'un tableau)
    /// et la désentrelace (Gfx10) : éléments bruts, dans le format d'origine (blocs BC ou pixels), prêts à être écrits dans un DDS.
    /// Retourne null et un message si la texture n'est pas prise en charge.
    /// </summary>
    public static byte[]? ReadMipElements(Stream fs, TtpfStore st, TtpfTexture t, int mip, out string? problem, TtpfChunkCache? cache = null, int slice = 0)
    {
        problem = null;
        var d = Plan(t, mip, slice, out var layout, out long a, out long b);
        if (!d.Ok) { problem = d.Message; return null; }
        if (t.Virt + b > st.VirtualSizeField + (1L << 32) * 8) { problem = "adresse hors de l'espace virtuel"; return null; }
        if (b - a > ImageLimits.MaxRgbaBytes) { problem = $"texture trop volumineuse ({(b - a) >> 20} Mio pour une seule mip)"; return null; }
        var data = ReadVirtual(fs, st, t.Virt + a, b - a, out long missing, cache);
        if (missing > 0) { problem = $"{missing:N0} octets en blocs BCPack non décodés (codec non géré, flux tronqué ou invalide, emplacement de fenêtre inconnu ou référence d'index avant le bloc 0)"; return null; }
        return layout!.Untile(data, a, mip, slice);
    }

    private static byte HalfToByte(byte[] d, int p)
    {
        float f = (float)BitConverter.ToHalf(d, p);
        return float.IsNaN(f) ? (byte)0 : (byte)Math.Clamp(f * 255f + 0.5f, 0f, 255f);
    }

    /// <summary>Décode la mip <paramref name="mip"/> (0 = pleine résolution) de la tranche <paramref name="slice"/> en RGBA8.</summary>
    public static DecodedTexture? DecodeMip(Stream fs, TtpfStore st, TtpfTexture t, int mip, out string? problem, TtpfChunkCache? cache = null, int slice = 0)
    {
        var el = ReadMipElements(fs, st, t, mip, out problem, cache, slice);
        if (el == null) return null;
        var fmt = TextureLayouts.FromDxgi(t.DxgiFormat);
        int mw = Math.Max(1, t.Width >> mip), mh = Math.Max(1, t.Height >> mip);
        byte[] rgba;
        switch (fmt)
        {
            case TexFmt.Bc1: rgba = BcDecoder.Decode(BcDecoder.Format.Bc1, el, mw, mh); break;
            case TexFmt.Bc2: rgba = BcDecoder.Decode(BcDecoder.Format.Bc2, el, mw, mh); break;
            case TexFmt.Bc3: rgba = BcDecoder.Decode(BcDecoder.Format.Bc3, el, mw, mh); break;
            case TexFmt.Bc4: rgba = BcDecoder.Decode(BcDecoder.Format.Bc4, el, mw, mh); break;
            case TexFmt.Bc5: rgba = BcDecoder.Decode(BcDecoder.Format.Bc5, el, mw, mh); break;
            case TexFmt.Bc6: rgba = BcDecoder.Decode(t.DxgiFormat == 96 ? BcDecoder.Format.Bc6s : BcDecoder.Format.Bc6, el, mw, mh); break;
            case TexFmt.Bc7: rgba = BcDecoder.Decode(BcDecoder.Format.Bc7, el, mw, mh); break;
            case TexFmt.Rgba8: rgba = el; break;
            case TexFmt.Bgra8:
                rgba = (byte[])el.Clone();
                for (int i = 0; i + 3 < rgba.Length; i += 4) (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]);
                if (t.DxgiFormat == 88) for (int i = 3; i < rgba.Length; i += 4) rgba[i] = 255;   // BGRX : le 4e octet est inutilisé
                break;
            case TexFmt.R8:
            case TexFmt.A8:
                rgba = new byte[el.Length * 4];
                for (int i = 0; i < el.Length; i++) { rgba[i * 4] = rgba[i * 4 + 1] = rgba[i * 4 + 2] = el[i]; rgba[i * 4 + 3] = 255; }
                break;
            case TexFmt.Rg8:
                rgba = new byte[el.Length / 2 * 4];
                for (int i = 0; i < el.Length / 2; i++) { rgba[i * 4] = el[i * 2]; rgba[i * 4 + 1] = el[i * 2 + 1]; rgba[i * 4 + 3] = 255; }
                break;
            case TexFmt.R16:   // octet de poids fort (aperçu)
                rgba = new byte[el.Length / 2 * 4];
                for (int i = 0; i < el.Length / 2; i++) { rgba[i * 4] = rgba[i * 4 + 1] = rgba[i * 4 + 2] = el[i * 2 + 1]; rgba[i * 4 + 3] = 255; }
                break;
            case TexFmt.R16f:  // valeurs écrêtées à 0-1 (aperçu)
                rgba = new byte[el.Length / 2 * 4];
                for (int i = 0; i < el.Length / 2; i++) { rgba[i * 4] = rgba[i * 4 + 1] = rgba[i * 4 + 2] = HalfToByte(el, i * 2); rgba[i * 4 + 3] = 255; }
                break;
            case TexFmt.Rgba16:
                rgba = new byte[el.Length / 2];
                for (int i = 0; i < rgba.Length; i++) rgba[i] = el[i * 2 + 1];
                break;
            case TexFmt.Rgba16f:
                rgba = new byte[el.Length / 2];
                for (int i = 0; i < rgba.Length; i++) rgba[i] = HalfToByte(el, i * 2);
                break;
            default: problem = $"format {t.FormatName} non décodé"; return null;
        }
        return new DecodedTexture(mw, mh, rgba, fmt, el);
    }
}
