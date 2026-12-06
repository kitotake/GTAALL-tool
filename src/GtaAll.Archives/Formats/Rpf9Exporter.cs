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

    /// <summary>Lit séparément les flux zlib d'une entrée, sans concaténer les flux de pages RAGE.</summary>
    public static void ReadInflatedStreams(string archivePath, Rpf9Entry e, Action<ReadOnlyMemory<byte>> onStream, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(onStream);
        if (e.Kind == EntryKind.Awc && e.StreamCount == 0)
            throw new InvalidOperationException("An uncompressed AWC entry does not contain zlib streams.");
        if (e.Offset < 0 || e.EndOffset <= e.Offset)
            throw new InvalidDataException("Plage d'entrée RPF9 invalide.");

        using var h = File.OpenHandle(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var buf = new byte[(int)Math.Min(Math.Max(e.CompressedSize + 16, 16), 64 << 20)];
        long pos = e.Offset;
        while (pos < e.EndOffset)
        {
            ct.ThrowIfCancellationRequested();
            int readSize = (int)Math.Min(buf.Length, e.EndOffset - pos + 16);
            int n = RandomAccess.Read(h, buf.AsSpan(0, readSize), pos);
            if (!ZlibInflater.TryInflate(buf, 0, n, 256 << 20, out var data, out int len, out int used))
                throw new InvalidDataException($"Flux zlib invalide à 0x{pos:X}.");
            onStream(data.AsMemory(0, len));
            pos = (pos + used + 15) & ~15L;
        }
    }
}
