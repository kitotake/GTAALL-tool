namespace GtaAll.Core.Formats;

/// <summary>
/// Export brut d'une entrée : concaténation des flux zlib décompressés, ou copie telle quelle des octets d'une entrée non compressée (AWC).
/// Les ressources RAGE (pages système/graphiques) ne sont PAS réassemblées ni converties à ce stade.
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
        using var h = File.OpenHandle(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (e.Kind == EntryKind.Awc && e.StreamCount == 0)
        {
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
        var buf = new byte[(int)Math.Min(e.CompressedSize + 16, 64 << 20)];
        long pos = e.Offset;
        while (pos < e.EndOffset)
        {
            ct.ThrowIfCancellationRequested();
            int n = RandomAccess.Read(h, buf.AsSpan(0, (int)Math.Min(buf.Length, e.EndOffset - pos + 16)), pos);
            if (!ZlibInflater.TryInflate(buf, 0, n, 256 << 20, out var data, out int len, out int used))
                throw new InvalidDataException($"Flux zlib invalide à 0x{pos:X}.");
            destination.Write(data, 0, len);
            pos = (pos + used + 15) & ~15L;
        }
    }
}
