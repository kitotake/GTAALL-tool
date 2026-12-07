namespace GtaAll.Core.Formats;

/// <summary>
/// Export brut d'une entrée : concaténation des flux zlib décompressés, ou copie telle quelle des octets d'une entrée non compressée (AWC).
/// La reconstruction des pages RAGE est réservée à l'aperçu; cet export conserve le contenu concaténé d'origine.
/// </summary>
public static class Rpf9Exporter
{
    public static string Export(string archivePath, Rpf9Entry e, string outputDir)
    {
        GtaAll.Core.IO.SafeFileAccess.EnsureOutputOutsideSources(Path.GetDirectoryName(Path.GetFullPath(archivePath))!, outputDir);
        Directory.CreateDirectory(outputDir);
        var name = $"{Path.GetFileNameWithoutExtension(archivePath)}_{e.Id}.{EntryClassifier.Extension(e.Kind)}";
        var outPath = Path.Combine(outputDir, name);
        using var o = File.Create(outPath);
        CopyEntryTo(archivePath, e, o, default);
        return outPath;
    }

    /// <summary>Écrit le contenu brut (flux zlib décompressés, concaténés) d'une entrée dans <paramref name="destination"/>.</summary>
    public static void CopyEntryTo(string archivePath, Rpf9Entry e, Stream destination, CancellationToken ct)
    {
        if (e.Kind == EntryKind.Awc && e.StreamCount == 0)
        {
            using var h = File.OpenHandle(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            // entrée non compressée : copie directe de la plage [Offset, EndOffset)
            var copy = new byte[(int)Math.Min(Math.Max(e.CompressedSize, 1), 1 << 20)];
            long at = e.Offset;
            while (at < e.EndOffset)
            {
                ct.ThrowIfCancellationRequested();
                int got = RandomAccess.Read(h, copy.AsSpan(0, (int)Math.Min(copy.Length, e.EndOffset - at)), at);
                if (got <= 0) throw new InvalidDataException($"Archive tronquée à 0x{at:X}.");
                destination.Write(copy, 0, got);
                at += got;
            }
            return;
        }

        ReadInflatedStreams(archivePath, e, data => destination.Write(data.Span), ct);
    }

    /// <summary>Plafond d'un flux décompressé (celui de l'indexeur).</summary>
    private const int MaxInflatedStream = 256 << 20;
    /// <summary>
    /// Plafond d'un flux compressé : sa taille décompressée maximale plus la marge d'un flux presque incompressible (blocs « stockés »,
    /// quelques octets par bloc). Un tampon fixe de 64 Mio rejetait comme « invalide » un flux valide plus gros.
    /// </summary>
    private const int MaxCompressedStream = MaxInflatedStream + (MaxInflatedStream >> 10) + 4096;
    private const int InitialWindow = 64 << 10;     // taille d'un bloc compressé habituel (règle de jointure n°1 de l'indexeur)
    private const int MinWindow = 4096;

    /// <summary>
    /// Lit séparément les flux zlib d'une entrée, sans concaténer les flux de pages RAGE.
    /// La fenêtre de lecture suit la taille des flux (celle des précédents, puis elle double seulement si un flux ne tient pas dedans) :
    /// le coût est proportionnel à la taille de l'entrée. Avec un tampon couvrant « tout le reste de l'entrée » à chaque flux, il était
    /// quadratique (mesuré : 2,1 s pour 50 Mio en blocs de 64 Kio, 8,5 s pour 100 Mio).
    /// </summary>
    public static void ReadInflatedStreams(string archivePath, Rpf9Entry e, Action<ReadOnlyMemory<byte>> onStream, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(onStream);
        if (e.Kind == EntryKind.Awc && e.StreamCount == 0)
            throw new InvalidOperationException("An uncompressed AWC entry does not contain zlib streams.");
        if (e.Offset < 0 || e.EndOffset <= e.Offset)
            throw new InvalidDataException("Plage d'entrée RPF9 invalide.");

        using var h = File.OpenHandle(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        byte[] buf = Array.Empty<byte>();
        long pos = e.Offset;
        // Première fenêtre : le double de la taille moyenne d'un flux d'après l'index (une entrée à un seul gros flux se lit d'un coup).
        int window = e.StreamCount > 0
            ? (int)Math.Clamp(2L * ((e.EndOffset - e.Offset) / e.StreamCount), MinWindow, MaxCompressedStream)
            : InitialWindow;
        while (pos < e.EndOffset)
        {
            ct.ThrowIfCancellationRequested();
            byte[] data;
            int len, used;
            while (true)
            {
                long available = e.EndOffset - pos + 16;
                int want = (int)Math.Min(Math.Min(available, MaxCompressedStream), window);
                if (buf.Length < want) buf = new byte[want];
                int n = RandomAccess.Read(h, buf.AsSpan(0, want), pos);
                if (ZlibInflater.TryInflate(buf, 0, n, MaxInflatedStream, out data, out len, out used)) break;
                if (n < want || want >= available) throw new InvalidDataException($"Flux zlib invalide à 0x{pos:X}.");
                if (want >= MaxCompressedStream)
                    throw new InvalidDataException($"Flux à 0x{pos:X} invalide, ou de plus de {MaxCompressedStream >> 20:N0} Mio compressés (limite).");
                window = (int)Math.Min(window * 2L, MaxCompressedStream);
            }
            if (used <= 0) throw new InvalidDataException($"Flux zlib à 0x{pos:X} sans progression : archive refusée.");
            onStream(data.AsMemory(0, len));
            pos = (pos + used + 15) & ~15L;
            window = (int)Math.Clamp(2L * used, MinWindow, MaxCompressedStream);
        }
    }
}
