using GtaAll.Core.Formats;

namespace GtaAll.Textures.Decoding;

/// <summary>Une ligne de la liste de textures d'un magasin TTPF (aucun pixel lu : seulement l'index et l'état de décodage).</summary>
public sealed record TextureRow(int Index, TtpfTexture Texture, string? Reason, TextureIssue Issue = TextureIssue.None)
{
    public string Hash => Texture.Hash.ToString("X16");
    public string SizeText => $"{Texture.Width}×{Texture.Height}";
    public string FormatText => Texture.FormatName;
    public int Mips => Texture.Mips;
    public bool Decodable => Reason == null;
    public string State => Reason ?? "ok";

    /// <summary>Texte parcouru par le filtre : hash, taille (avec « x » et « × »), format, état.</summary>
    public string SearchText => $"{Hash} {Texture.Width}x{Texture.Height} {Texture.Width}×{Texture.Height} {Texture.FormatName} {State}";
}

/// <summary>Liste, filtre et description des textures d'un magasin TTPF, pour l'interface.</summary>
public static class TextureCatalog
{
    public static List<TextureRow> Build(TtpfStore st)
    {
        var rows = new List<TextureRow>(st.Textures.Count);
        for (int i = 0; i < st.Textures.Count; i++)
        {
            var d = TtpfImages.Diagnose(st, st.Textures[i]);
            rows.Add(new TextureRow(i, st.Textures[i], d.Message, d.Issue));
        }
        return rows;
    }

    /// <summary>
    /// Bilan des textures non décodables par cause, de la plus fréquente à la moins fréquente
    /// (par exemple « 12 en blocs BCPack, 3 textures 3D »). Chaîne vide s'il n'y en a aucune.
    /// </summary>
    public static string Summarize(IEnumerable<TextureRow> rows)
    {
        var parts = rows.Where(r => !r.Decodable)
            .GroupBy(r => r.Issue)
            .OrderByDescending(g => g.Count())
            .Select(g => $"{g.Count():N0} {TextureDiagnosis.Label(g.Key)}");
        return string.Join(", ", parts);
    }

    /// <summary>
    /// Vérifie réellement les textures dont la mip 0 s'appuie sur un bloc BCPack décodé de façon approchée : <see cref="TtpfImages.Diagnose"/> ne lit aucune donnée
    /// et les annonce décodables, mais le flux peut être refusé (flux tronqué ou invalide, voie 1 hors bloc, emplacement de fenêtre inconnu). Celles qui échouent sont
    /// renvoyées non décodables avec la cause précise (catégorie BcPack). Les blocs décodés restent dans <paramref name="cache"/> pour les lectures suivantes.
    /// </summary>
    public static List<TextureRow> VerifyBcPack(Stream fs, TtpfStore st, IEnumerable<TextureRow> rows, TtpfChunkCache? cache = null)
    {
        var res = new List<TextureRow>();
        foreach (var r in rows)
        {
            if (r.Decodable && TtpfImages.UsesApproximateBcPack(st, r.Texture)
                && TtpfImages.ReadMipElements(fs, st, r.Texture, 0, out var why, cache) == null)
                res.Add(r with { Reason = why ?? "décodage BCPack refusé", Issue = TextureIssue.BcPack });
            else res.Add(r);
        }
        return res;
    }

    /// <summary>
    /// Bilan des textures non décodables par format de pixels, du plus fréquent au moins fréquent
    /// (par exemple « BC7 : 9, BC3 : 4, DXGI 26 : 1 »). Chaîne vide s'il n'y en a aucune.
    /// </summary>
    public static string SummarizeByFormat(IEnumerable<TextureRow> rows)
    {
        var parts = rows.Where(r => !r.Decodable)
            .GroupBy(r => r.Texture.FormatName)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => $"{g.Key} : {g.Count():N0}");
        return string.Join(", ", parts);
    }

    /// <summary>Nom lisible d'un code de codec de bloc (« zlib », « BCPack BC7 », « inconnu 0x2C »…).</summary>
    public static string CodecName(int flags) => new TtpfChunk(0, 0, flags, 0).Codec;

    /// <summary>
    /// Codecs de bloc inconnus (ni stocké, ni zlib, ni BCPack connu) rencontrés par les textures non décodables, avec le nombre de textures concernées.
    /// </summary>
    public static IReadOnlyDictionary<int, int> UnknownCodecs(TtpfStore st, IEnumerable<TextureRow> rows)
    {
        var res = new SortedDictionary<int, int>();
        foreach (var r in rows)
        {
            if (r.Decodable) continue;
            foreach (var f in TtpfImages.ChunkFlags(st, r.Texture))
                if (f is not (0x00 or 0x20) && !BcPackCodecs.IsBcPack(f)) res[f] = res.GetValueOrDefault(f) + 1;
        }
        return res;
    }

    private static string Csv(string? v)
    {
        v ??= "";
        return v.IndexOfAny(new[] { ';', '"', '\n', '\r' }) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
    }

    /// <summary>
    /// Rapport CSV (séparateur « ; ») des textures qui ne sont pas décodées sûrement : non décodables (cause précise, codecs de bloc concernés)
    /// et décodées de façon approchée (BCPack). Une ligne par texture, aucune donnée de pixel.
    /// </summary>
    public static string BuildReport(TtpfStore st, IReadOnlyList<TextureRow> rows)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("index;hash;format;dxgi;largeur;hauteur;profondeur_ou_tranches;type;tuilage;mips;etat;categorie;message;codecs_de_bloc");
        foreach (var r in rows)
        {
            var t = r.Texture;
            bool approx = r.Decodable && TtpfImages.UsesApproximateBcPack(st, t);
            if (r.Decodable && !approx) continue;
            var codecs = string.Join(" + ", TtpfImages.ChunkFlags(st, t).Select(CodecName));
            sb.Append(r.Index).Append(';').Append(r.Hash).Append(';').Append(Csv(t.FormatName)).Append(';').Append(t.DxgiFormat).Append(';')
              .Append(t.Width).Append(';').Append(t.Height).Append(';').Append(t.Slices).Append(';').Append(Csv(t.KindName)).Append(';')
              .Append(t.TileMode).Append(';').Append(t.Mips).Append(';')
              .Append(approx ? "decodee_approchee" : "non_decodable").Append(';')
              .Append(approx ? "BcPackApprochee" : r.Issue.ToString()).Append(';')
              .Append(Csv(approx ? "BCPack BC1 : rendu approché, non exact bit à bit" : r.Reason)).Append(';').Append(Csv(codecs)).AppendLine();
        }
        return sb.ToString();
    }

    /// <summary>Écrit <see cref="BuildReport"/> dans un fichier UTF-8 (avec BOM, pour Excel). Retourne le nombre de lignes de données.</summary>
    public static int WriteReport(string path, TtpfStore st, IReadOnlyList<TextureRow> rows)
    {
        var text = BuildReport(st, rows);
        File.WriteAllText(path, text, new System.Text.UTF8Encoding(true));
        return Math.Max(0, text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length - 1);
    }

    /// <summary>
    /// Garde les lignes qui contiennent tous les mots de <paramref name="query"/> (sans tenir compte de la casse ; un préfixe « 0x »
    /// devant un mot est ignoré). <paramref name="onlyDecodable"/> écarte les textures qu'on ne sait pas décoder.
    /// </summary>
    public static List<TextureRow> Filter(IReadOnlyList<TextureRow> rows, string? query, bool onlyDecodable)
    {
        var terms = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? t[2..] : t)
            .Where(t => t.Length > 0).ToArray();
        var res = new List<TextureRow>();
        foreach (var r in rows)
        {
            if (onlyDecodable && !r.Decodable) continue;
            var hay = r.SearchText;
            if (terms.All(t => hay.Contains(t, StringComparison.OrdinalIgnoreCase))) res.Add(r);
        }
        return res;
    }

    /// <summary>Description multi-lignes d'une texture, pour le panneau d'information.</summary>
    public static string Describe(TextureRow r)
    {
        var t = r.Texture;
        return string.Join("\n",
            $"Hash      : {r.Hash}",
            $"Taille    : {t.Width}×{t.Height}",
            $"Format    : {t.FormatName} (DXGI {t.DxgiFormat})",
            $"Mips      : {t.Mips}",
            $"Type      : {t.KindName}, {t.Slices} tranche(s)",
            $"Tuilage   : {t.TileMode}",
            $"État      : {(r.Decodable ? "décodable" : r.State)}");
    }
}
