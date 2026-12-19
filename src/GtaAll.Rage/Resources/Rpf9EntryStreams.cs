using System.Runtime.InteropServices;
using GtaAll.Core.Formats;

namespace GtaAll.Rage.Resources;

/// <summary>
/// Relit une entrée RPF9 flux par flux et vérifie qu'elle correspond à l'index : même nombre de flux, même taille décompressée.
/// Le parcours des flux (fenêtre de lecture adaptative, plafonds, erreurs) est celui de <see cref="Rpf9Exporter.ReadInflatedStreams"/>,
/// partagé avec l'export brut et la source de pages RAGE ; ce lecteur y ajoute les bornes mémoire et la cohérence avec l'index.
/// </summary>
public static class Rpf9EntryStreams
{
    private const long MaxTotal = RageResourceSplitter.MaxTotalBytes;

    public static IReadOnlyList<byte[]> Read(string archivePath, Rpf9Entry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(archivePath);
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.StreamCount <= 0)
            throw new NotSupportedException("Entrée stockée sans flux zlib (AWC) : elle n'a pas de pages RAGE.");

        long length = new FileInfo(archivePath).Length;
        if (entry.Offset < 0 || entry.EndOffset <= entry.Offset || entry.EndOffset > length)
            throw new InvalidDataException($"Entrée 0x{entry.Offset:X} hors de l'archive : index obsolète ?");

        // Capacité bornée : un index périmé ou malveillant ne doit pas pouvoir réserver une liste de plusieurs Gio.
        var streams = new List<byte[]>(Math.Min(entry.StreamCount, 4096));
        long total = 0;
        Rpf9Exporter.ReadInflatedStreams(archivePath, entry, data =>
        {
            // Arrêt anticipé : plus de flux que l'index n'en annonce -> inutile de tout relire pour le constater.
            if (streams.Count >= entry.StreamCount)
                throw new InvalidDataException(
                    $"L'entrée 0x{entry.Offset:X} annonce {entry.StreamCount} flux ; l'archive en contient davantage : index obsolète ou archive modifiée.");
            total += data.Length;
            if (total > MaxTotal) throw new InvalidDataException($"Entrée 0x{entry.Offset:X} : plus de {MaxTotal / (1 << 20):N0} Mio décompressés, refusée.");
            // Le tableau du flux est réutilisé tel quel quand il a exactement la bonne taille ; sinon une copie à la taille exacte.
            streams.Add(MemoryMarshal.TryGetArray(data, out var segment) && segment.Offset == 0 && segment.Count == segment.Array!.Length
                ? segment.Array : data.ToArray());
        }, ct);

        // L'index et l'archive doivent dire la même chose : sinon l'index est périmé et un découpage en pages serait faux.
        if (streams.Count != entry.StreamCount || (entry.InflatedSize > 0 && total != entry.InflatedSize))
            throw new InvalidDataException(
                $"L'entrée 0x{entry.Offset:X} annonce {entry.StreamCount} flux et {entry.InflatedSize:N0} octets ; {streams.Count} flux et {total:N0} octets lus : index obsolète ou archive modifiée.");
        return streams;
    }
}
