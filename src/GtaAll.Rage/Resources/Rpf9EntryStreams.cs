using GtaAll.Core.Formats;

namespace GtaAll.Rage.Resources;

/// <summary>
/// Relit une entrée RPF9 flux par flux. Même parcours que <c>Rpf9Exporter.CopyEntryTo</c> (flux contigus, alignés sur 16 octets)
/// mais sans concaténer : les frontières entre flux, nécessaires au découpage en pages, sont conservées.
/// </summary>
public static class Rpf9EntryStreams
{
    private const int MaxInflated = 256 << 20;                       // plafond par flux, comme l'indexeur et l'exporteur

    /// <summary>
    /// Plafond d'un flux compressé : sa taille décompressée maximale plus la marge d'un flux presque incompressible (blocs « stockés »,
    /// quelques octets par bloc) — et non plus un tampon fixe de 64 Mio qui tronquait en silence les flux plus gros.
    /// </summary>
    internal const int MaxCompressedStream = MaxInflated + (MaxInflated >> 10) + 4096;

    private const int InitialWindow = 64 << 10;                      // taille d'un bloc compressé habituel (règle de jointure n°1 de l'indexeur)
    private const int MinWindow = 4096;
    private const long MaxTotal = RageResourceSplitter.MaxTotalBytes;

    public static IReadOnlyList<byte[]> Read(string archivePath, Rpf9Entry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(archivePath);
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.StreamCount <= 0)
            throw new NotSupportedException("Entrée stockée sans flux zlib (AWC) : elle n'a pas de pages RAGE.");

        using var handle = File.OpenHandle(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        long length = RandomAccess.GetLength(handle);
        if (entry.Offset < 0 || entry.EndOffset <= entry.Offset || entry.EndOffset > length)
            throw new InvalidDataException($"Entrée 0x{entry.Offset:X} hors de l'archive : index obsolète ?");

        // Capacité bornée : un index périmé ou malveillant ne doit pas pouvoir réserver une liste de plusieurs Gio.
        var streams = new List<byte[]>(Math.Min(entry.StreamCount, 4096));
        byte[] buffer = Array.Empty<byte>();
        long position = entry.Offset, total = 0;
        int window = InitialWindow;
        while (position < entry.EndOffset)
        {
            ct.ThrowIfCancellationRequested();

            // Arrêt anticipé : plus de flux que l'index n'en annonce -> inutile de tout relire pour le constater.
            if (streams.Count >= entry.StreamCount)
                throw new InvalidDataException(
                    $"L'entrée 0x{entry.Offset:X} annonce {entry.StreamCount} flux ; l'archive en contient davantage : index obsolète ou archive modifiée.");

            // Fenêtre de lecture bornée par ce que le flux courant peut occuper, qui s'agrandit seulement si le flux ne tient pas dedans :
            // coût proportionnel à la taille de chaque flux (et non plus « tout le reste de l'entrée » à chaque flux).
            byte[] data = Array.Empty<byte>();
            int inflated = 0, used = 0;
            while (true)
            {
                long available = entry.EndOffset - position + 16;
                int want = (int)Math.Min(Math.Min(available, MaxCompressedStream), window);
                if (buffer.Length < want) buffer = new byte[want];
                int read = RandomAccess.Read(handle, buffer.AsSpan(0, want), position);
                if (ZlibInflater.TryInflate(buffer, 0, read, MaxInflated, out data, out inflated, out used)) break;
                if (want >= available) throw new InvalidDataException($"Flux zlib invalide à 0x{position:X}.");
                if (want >= MaxCompressedStream)
                    throw new InvalidDataException($"Flux à 0x{position:X} invalide, ou de plus de {MaxCompressedStream / (1 << 20):N0} Mio compressés (limite).");
                window = (int)Math.Min(window * 2L, MaxCompressedStream);
            }
            if (used <= 0) throw new InvalidDataException($"Flux zlib à 0x{position:X} sans progression : archive refusée.");

            total += inflated;
            if (total > MaxTotal) throw new InvalidDataException($"Entrée 0x{entry.Offset:X} : plus de {MaxTotal / (1 << 20):N0} Mio décompressés, refusée.");
            streams.Add(inflated == data.Length ? data : data.AsSpan(0, inflated).ToArray());
            position = (position + used + 15) & ~15L;
            window = (int)Math.Clamp(2L * used, MinWindow, MaxCompressedStream);
        }

        // L'index et l'archive doivent dire la même chose : sinon l'index est périmé et un découpage en pages serait faux.
        if (streams.Count != entry.StreamCount || (entry.InflatedSize > 0 && total != entry.InflatedSize))
            throw new InvalidDataException(
                $"L'entrée 0x{entry.Offset:X} annonce {entry.StreamCount} flux et {entry.InflatedSize:N0} octets ; {streams.Count} flux et {total:N0} octets lus : index obsolète ou archive modifiée.");
        return streams;
    }
}
