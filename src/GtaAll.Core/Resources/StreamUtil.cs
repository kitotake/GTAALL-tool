using System.Text;

namespace GtaAll.Core.Resources;

/// <summary>Utilitaires de flux, de taille et de texte partagés par l'hôte et les modules.</summary>
public static class StreamUtil
{
    /// <summary>Lit jusqu'à <paramref name="max"/> octets depuis la position courante, puis revient au début si le flux est positionnable.</summary>
    public static byte[] ReadHead(Stream s, int max)
    {
        long start = s.CanSeek ? s.Position : 0;
        var buf = new byte[max];
        int total = 0;
        while (total < max)
        {
            int n = s.Read(buf, total, max - total);
            if (n <= 0) break;
            total += n;
        }
        if (s.CanSeek) s.Position = start;
        return total == max ? buf : buf.AsSpan(0, total).ToArray();
    }

    /// <summary>Renvoie un flux positionnable : le flux d'origine s'il l'est déjà, sinon une copie mémoire (le flux d'origine est alors fermé).</summary>
    public static Stream EnsureSeekable(Stream s, long limitBytes)
    {
        if (s.CanSeek) return s;
        try
        {
            var ms = new MemoryStream();
            var buf = new byte[81920];
            int n;
            while ((n = s.Read(buf, 0, buf.Length)) > 0)
            {
                if (ms.Length + n > limitBytes)
                    throw new InvalidOperationException($"Ressource trop volumineuse pour l'aperçu (plus de {FormatSize(limitBytes)}). L'export reste possible.");
                ms.Write(buf, 0, n);
            }
            ms.Position = 0;
            return ms;
        }
        finally { s.Dispose(); }
    }

    /// <summary>Lit tout le flux en mémoire ; refuse au-delà de <paramref name="limitBytes"/>.</summary>
    public static byte[] ReadAll(Stream s, long limitBytes)
    {
        if (s.CanSeek)
        {
            long len = s.Length - s.Position;
            if (len > limitBytes) throw new InvalidOperationException($"Fichier trop volumineux ({FormatSize(len)}, maximum {FormatSize(limitBytes)}).");
            var buf = new byte[len];
            s.ReadExactly(buf);
            return buf;
        }
        using var ms = new MemoryStream();
        var tmp = new byte[81920]; int n;
        while ((n = s.Read(tmp, 0, tmp.Length)) > 0)
        {
            if (ms.Length + n > limitBytes) throw new InvalidOperationException($"Fichier trop volumineux (maximum {FormatSize(limitBytes)}).");
            ms.Write(tmp, 0, n);
        }
        return ms.ToArray();
    }

    public static string FormatSize(long bytes)
    {
        if (bytes < 0) return "—";
        string[] u = { "o", "Ko", "Mo", "Go", "To" };
        double v = bytes; int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{bytes} o" : $"{v:0.##} {u[i]}";
    }

    /// <summary>Vrai si les octets ressemblent à du texte (UTF-8/UTF-16 avec BOM, ou ASCII/UTF-8 sans caractère de contrôle ni octet nul).</summary>
    public static bool LooksLikeText(ReadOnlySpan<byte> h)
    {
        if (h.Length == 0) return false;
        if (h.Length >= 2 && ((h[0] == 0xFF && h[1] == 0xFE) || (h[0] == 0xFE && h[1] == 0xFF))) return true;
        int control = 0;
        foreach (var b in h)
        {
            if (b == 0) return false;
            if (b < 32 && b != 9 && b != 10 && b != 13 && b != 12) control++;
        }
        if (control * 100 > h.Length) return false;
        try { new UTF8Encoding(false, true).GetCharCount(h[..Math.Min(h.Length, h.Length - TrailingPartialUtf8(h))]); return true; }
        catch (ArgumentException) { return false; }
    }

    // Un échantillon coupé au milieu d'un caractère UTF-8 ne doit pas être pris pour un échec.
    private static int TrailingPartialUtf8(ReadOnlySpan<byte> h)
    {
        for (int back = 1; back <= Math.Min(3, h.Length); back++)
        {
            byte b = h[^back];
            if ((b & 0xC0) == 0x80) continue;
            int need = b >= 0xF0 ? 4 : b >= 0xE0 ? 3 : b >= 0xC0 ? 2 : 1;
            return need > back ? back : 0;
        }
        return 0;
    }

    /// <summary>Décode du texte : BOM UTF-8/UTF-16, sinon UTF-8 strict, sinon Latin-1.</summary>
    public static string DecodeText(ReadOnlySpan<byte> data, out string encodingName)
    {
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF) { encodingName = "UTF-8 (BOM)"; return Encoding.UTF8.GetString(data[3..]); }
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE) { encodingName = "UTF-16 LE"; return Encoding.Unicode.GetString(data[2..]); }
        if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF) { encodingName = "UTF-16 BE"; return Encoding.BigEndianUnicode.GetString(data[2..]); }
        try { var s = new UTF8Encoding(false, true).GetString(data); encodingName = "UTF-8"; return s; }
        catch (ArgumentException)
        {
            // coupure possible au milieu d'un caractère (fichier tronqué) : on retire la fin partielle avant de conclure
            int cut = TrailingPartialUtf8(data);
            if (cut > 0)
                try { var s = new UTF8Encoding(false, true).GetString(data[..^cut]); encodingName = "UTF-8"; return s; } catch (ArgumentException) { }
            encodingName = "Latin-1";
            return Encoding.Latin1.GetString(data);
        }
    }

    /// <summary>Vue hexadécimale classique : décalage, 16 octets en hexadécimal, colonne ASCII.</summary>
    public static string HexDump(ReadOnlySpan<byte> data, int perLine = 16)
    {
        var sb = new StringBuilder(data.Length / perLine * (10 + perLine * 4 + 4) + 16);
        for (int off = 0; off < data.Length; off += perLine)
        {
            sb.Append(off.ToString("X8")).Append("  ");
            int n = Math.Min(perLine, data.Length - off);
            for (int i = 0; i < perLine; i++)
            {
                if (i < n) sb.Append(data[off + i].ToString("X2")).Append(' '); else sb.Append("   ");
                if (i == perLine / 2 - 1) sb.Append(' ');
            }
            sb.Append(" |");
            for (int i = 0; i < n; i++) { byte b = data[off + i]; sb.Append(b >= 32 && b < 127 ? (char)b : '.'); }
            sb.Append('|').Append('\n');
        }
        return sb.ToString();
    }
}
