namespace GtaAll.Core.Resources;

/// <summary>Noms de fichiers sûrs pour l'export : caractères interdits, noms réservés Windows, évasion de dossier (« zip slip »).</summary>
public static class FileNames
{
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        "COM\u00B9", "COM\u00B2", "COM\u00B3", "LPT\u00B9", "LPT\u00B2", "LPT\u00B3"      // Windows réserve aussi les exposants (documentation « Naming Files, Paths, and Namespaces »)
    };
    private const int MaxSegment = 120;

    /// <summary>Transforme un nom quelconque en nom de fichier ou de dossier valide sur Windows et Linux (jamais vide, jamais « . » ni « .. »).</summary>
    public static string SanitizeSegment(string name)
    {
        var bad = new HashSet<char>(Path.GetInvalidFileNameChars()) { ':', '*', '?', '"', '<', '>', '|', '\\', '/' };
        var chars = name.Select(c => bad.Contains(c) || char.IsControl(c) ? '_' : c).ToArray();
        var s = new string(chars).TrimEnd(' ', '.').TrimStart(' ');
        if (s.Length == 0) return "_";
        // Windows réserve « CON » mais aussi « CON.txt » et « CON.tar.gz » : tout ce qui précède le premier point compte, espaces finaux ignorés.
        var stem = s.Split('.')[0].TrimEnd(' ');
        if (Reserved.Contains(stem)) s = "_" + s;
        if (s.Length > MaxSegment)
        {
            var ext = Path.GetExtension(s);
            if (ext.Length > 16) ext = ext[..16];
            s = s[..(MaxSegment - ext.Length)] + ext;
        }
        return s;
    }

    /// <summary>
    /// Combine un dossier de sortie et un chemin virtuel (séparateurs « / » ou « \ ») en neutralisant « .. », les chemins absolus
    /// et les caractères interdits. Le résultat est garanti à l'intérieur de <paramref name="root"/>.
    /// </summary>
    public static string SafeCombine(string root, string virtualPath)
    {
        var parts = virtualPath.Split('/', '\\');
        var clean = new List<string>();
        foreach (var p in parts)
        {
            if (p.Length == 0 || p == ".") continue;
            clean.Add(p == ".." ? "_" : SanitizeSegment(p));
        }
        if (clean.Count == 0) clean.Add("_");
        var full = Path.GetFullPath(Path.Combine(new[] { root }.Concat(clean).ToArray()));
        var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Chemin d'export en dehors du dossier de sortie : refusé.");
        return full;
    }

    /// <summary>Ajoute « (2) », « (3)»… avant l'extension tant que le fichier existe ou est déjà réservé.</summary>
    public static string Unique(string path, ISet<string>? reserved = null)
    {
        bool Taken(string p) => File.Exists(p) || Directory.Exists(p) || (reserved?.Contains(p) ?? false);
        if (!Taken(path)) return path;
        var dir = Path.GetDirectoryName(path)!; var stem = Path.GetFileNameWithoutExtension(path); var ext = Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            var c = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!Taken(c)) return c;
        }
    }
}
