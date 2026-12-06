using System.Globalization;
using GtaAll.Core.Media;

namespace GtaAll.Models;

/// <summary>
/// Résultat d'une lecture : le maillage, le nom précis du format, l'axe vertical probable et une remarque éventuelle.
/// <paramref name="Unread"/> : éléments présents dans le fichier mais jamais lus (textures, animations, peaux…), pour que l'utilisateur sache
/// que le modèle affiché ou converti est simplifié ; null s'il n'y en a pas.
/// </summary>
internal sealed record ParseResult(MeshData Mesh, string FormatDetail, bool ZUp, string? Note = null, string? Unread = null);

/// <summary>Lecture de texte ASCII sur des octets, sans allocation par ligne ni par nombre.</summary>
internal ref struct LineReader
{
    private ReadOnlySpan<byte> _rest;
    public int LineNumber { get; private set; }
    public LineReader(ReadOnlySpan<byte> data) { _rest = data; LineNumber = 0; }

    public bool Next(out ReadOnlySpan<byte> line)
    {
        if (_rest.Length == 0) { line = default; return false; }
        int i = _rest.IndexOf((byte)'\n');
        if (i < 0) { line = _rest; _rest = default; }
        else { line = _rest[..i]; _rest = _rest[(i + 1)..]; }
        LineNumber++;
        line = Trim(line);
        return true;
    }

    public static ReadOnlySpan<byte> Trim(ReadOnlySpan<byte> s)
    {
        int a = 0, b = s.Length;
        while (a < b && (s[a] is (byte)' ' or (byte)'\t' or (byte)'\r')) a++;
        while (b > a && (s[b - 1] is (byte)' ' or (byte)'\t' or (byte)'\r')) b--;
        return s[a..b];
    }

    /// <summary>Découpe le prochain mot (séparé par espaces ou tabulations).</summary>
    public static bool Token(ref ReadOnlySpan<byte> s, out ReadOnlySpan<byte> tok)
    {
        int a = 0;
        while (a < s.Length && (s[a] is (byte)' ' or (byte)'\t')) a++;
        if (a == s.Length) { tok = default; s = default; return false; }
        int b = a;
        while (b < s.Length && !(s[b] is (byte)' ' or (byte)'\t')) b++;
        tok = s[a..b]; s = s[b..];
        return true;
    }

    public static bool ParseFloat(ReadOnlySpan<byte> tok, out float v)
    {
        v = 0;
        if (tok.Length == 0 || tok.Length > 48) return false;
        Span<char> c = stackalloc char[tok.Length];
        for (int i = 0; i < tok.Length; i++) { if (tok[i] > 127) return false; c[i] = (char)tok[i]; }
        return float.TryParse(c, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
    }

    public static bool ParseInt(ReadOnlySpan<byte> tok, out int v)
    {
        v = 0;
        if (tok.Length == 0 || tok.Length > 16) return false;
        Span<char> c = stackalloc char[tok.Length];
        for (int i = 0; i < tok.Length; i++) { if (tok[i] > 127) return false; c[i] = (char)tok[i]; }
        return int.TryParse(c, NumberStyles.Integer, CultureInfo.InvariantCulture, out v);
    }
}

internal static class Fmt
{
    public static string F(float v) => v.ToString("R", CultureInfo.InvariantCulture);
}
