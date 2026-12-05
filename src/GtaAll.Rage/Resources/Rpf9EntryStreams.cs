using GtaAll.Core.Formats;

namespace GtaAll.Rage.Resources;

/// <summary>
/// Relit une entrée RPF9 flux par flux. Même parcours que <c>Rpf9Exporter.CopyEntryTo</c> (flux contigus, alignés sur 16 octets)
/// mais sans concaténer : les frontières entre flux, nécessaires au découpage en pages, sont conservées.
/// </summary>
public static class Rpf9EntryStreams
{
    private const int MaxInflated = 256 << 20;                       // plafond par flux, comme l'indexeur et l'exporteur
    private const long MaxTotal = 2L * RageResourceSplitter.MaxPageBytes;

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

        var streams = new List<byte[]>(entry.StreamCount);
        var buffer = new byte[(int)Math.Min(entry.CompressedSize + 16, 64 << 20)];
        long position = entry.Offset, total = 0;
        while (position < entry.EndOffset)
        {
            ct.ThrowIfCancellationRequested();
            int read = RandomAccess.Read(handle, buffer.AsSpan(0, (int)Math.Min(buffer.Length, entry.EndOffset - position + 16)), position);
            if (!ZlibInflater.TryInflate(buffer, 0, read, MaxInflated, out var data, out int inflated, out int used))
                throw new InvalidDataException($"Flux zlib invalide à 0x{position:X}.");
            total += inflated;
            if (total > MaxTotal) throw new InvalidDataException($"Entrée 0x{entry.Offset:X} : plus de {MaxTotal / (1 << 20):N0} Mio décompressés, refusée.");
            streams.Add(inflated == data.Length ? data : data.AsSpan(0, inflated).ToArray());
            position = (position + used + 15) & ~15L;
        }

        // L'index et l'archive doivent dire la même chose : sinon l'index est périmé et un découpage en pages serait faux.
        if (streams.Count != entry.StreamCount || (entry.InflatedSize > 0 && total != entry.InflatedSize))
            throw new InvalidDataException(
                $"L'entrée 0x{entry.Offset:X} annonce {entry.StreamCount} flux et {entry.InflatedSize:N0} octets ; {streams.Count} flux et {total:N0} octets lus : index obsolète ou archive modifiée.");
        return streams;
    }
}
