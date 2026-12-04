namespace GtaAll.Core.Resources;

/// <summary>
/// Accès contrôlé aux fichiers voisins d'une ressource, dans le même conteneur (dossier ou archive) : par exemple le « .bin » d'un « .gltf ».
/// Une référence est relative au dossier de la ressource ; tout ce qui pourrait en sortir est refusé.
/// </summary>
public static class SiblingFiles
{
    public const long MaxSiblingBytes = 256L << 20;

    /// <summary>
    /// Crée un lecteur de références pour <paramref name="item"/>. Il renvoie les octets du fichier voisin, ou null s'il n'existe pas ;
    /// il lève <see cref="InvalidDataException"/> si la référence est dangereuse (évasion de dossier, chemin absolu…).
    /// </summary>
    public static Func<string, byte[]?> CreateReader(IResourceContainer container, ResourceItem item)
    {
        int slash = item.Path.LastIndexOf('/');
        var folder = slash >= 0 ? item.Path[..slash] : "";
        return reference => Read(container, folder, reference);
    }

    /// <summary>
    /// Normalise une référence en chemin relatif à séparateur « / » ; null si elle est dangereuse. Les séquences « %xx » sont décodées
    /// une fois, <b>avant</b> le contrôle (« %2e%2e/secret » est donc refusé comme « ../secret »).
    /// </summary>
    public static string? Normalize(string reference)
    {
        if (string.IsNullOrWhiteSpace(reference)) return null;
        string decoded;
        try { decoded = Uri.UnescapeDataString(reference); } catch (UriFormatException) { return null; }
        if (decoded.Any(c => char.IsControl(c)) || decoded.Contains(':')) return null;   // « : » : lecteur (C:), schéma (file:, http:)
        decoded = decoded.Replace('\\', '/');
        if (decoded.StartsWith('/')) return null;
        var segments = new List<string>();
        foreach (var seg in decoded.Split('/'))
        {
            if (seg.Length == 0 || seg == ".") continue;
            if (seg == ".." || seg.Trim().Length == 0 || seg.TrimEnd().EndsWith('.')) return null;   // « ... » ou nom se terminant par un point : ambigu sous Windows
            segments.Add(seg);
        }
        return segments.Count == 0 ? null : string.Join('/', segments);
    }

    private static byte[]? Read(IResourceContainer container, string folder, string reference)
    {
        var rel = Normalize(reference)
            ?? throw new InvalidDataException($"Référence de fichier voisin refusée (« {reference} ») : elle doit être relative et rester dans le dossier de la ressource.");
        var segments = rel.Split('/');
        string cur = folder;
        for (int i = 0; i < segments.Length - 1; i++)
        {
            var sub = Find(container.GetChildren(cur), segments[i], folders: true);
            if (sub == null) return null;
            cur = sub.Path;
        }
        var file = Find(container.GetChildren(cur), segments[^1], folders: false);
        if (file == null || file.Unavailable != null) return null;
        if (file.Size > MaxSiblingBytes) throw new InvalidDataException($"Fichier voisin « {reference} » trop volumineux ({StreamUtil.FormatSize(file.Size)}).");
        using var s = container.OpenRead(file);
        return StreamUtil.ReadAll(s, MaxSiblingBytes);
    }

    private static ResourceItem? Find(IReadOnlyList<ResourceItem> items, string name, bool folders)
    {
        ResourceItem? ci = null;
        foreach (var it in items)
        {
            if (it.IsFolder != folders) continue;
            if (it.Name == name) return it;   // correspondance exacte d'abord
            if (ci == null && string.Equals(it.Name, name, StringComparison.OrdinalIgnoreCase)) ci = it;
        }
        return ci;
    }
}
