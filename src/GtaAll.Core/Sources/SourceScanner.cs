using GtaAll.Core.Formats;
using GtaAll.Core.Resources;

namespace GtaAll.Core.Sources;

public enum SourceType { Rpf9, RpfOther, Ttpf, Audio, Video, Texture, Structured, Unknown, Image, Zip, Model, Rpf7 }

public sealed record SourceFile(string Path, string RelativePath, long Size, SourceType Type, string Status)
{
    public bool CanIndex => Type is SourceType.Rpf7 or SourceType.Rpf9;
}

public sealed record FileTypeCount(string Extension, string Availability, long Count, long TotalBytes)
{
    public string SizeText => StreamUtil.FormatSize(TotalBytes);
}

public sealed record FileTypeScanProgress(long FilesScanned, string CurrentDirectory);

public sealed record FileTypeScanReport(
    string RootPath,
    long TotalFiles,
    long TotalBytes,
    long SkippedEntries,
    IReadOnlyList<FileTypeCount> Types)
{
    public string SummaryText =>
        $"{TotalFiles:N0} fichier(s), {Types.Count:N0} extension(s), {StreamUtil.FormatSize(TotalBytes)}"
        + (SkippedEntries > 0 ? $" · {SkippedEntries:N0} chemin(s) ignoré(s)" : "");

    public string ScopeNote =>
        "Analyse les fichiers présents sur le disque. Le contenu des archives RPF, ZIP et TTPF n'est pas inclus. "
        + "Les formats de modèles propres au jeu ne sont pas pris en charge.";
}

/// <summary>Liste les fichiers reconnus d'un dossier (lecture seule). Les extensions et la classification viennent des modules enregistrés.</summary>
public static class SourceScanner
{
    /// <summary>Compte tous les fichiers d'un dossier, y compris les extensions inconnues, sans ouvrir ni modifier leur contenu.</summary>
    public static FileTypeScanReport ScanAllTypes(
        string root,
        ResourceRegistry registry,
        CancellationToken ct = default,
        IProgress<FileTypeScanProgress>? progress = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(registry);

        root = Path.GetFullPath(root);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"Dossier introuvable : {root}");

        var knownTypes = registry.Modules
            .SelectMany(module => module.KnownTypes)
            .ToDictionary(type => type.Extension, StringComparer.OrdinalIgnoreCase);
        var counts = new Dictionary<string, (long Count, long Bytes, string Availability)>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>();
        pending.Push(root);
        long totalFiles = 0, totalBytes = 0, skipped = 0;
        var enumeration = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            ReturnSpecialDirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var directory = pending.Pop();
            IEnumerable<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(directory, "*", enumeration); }
            catch (Exception ex) when (IsScanAccessError(ex)) { skipped++; continue; }

            try
            {
                foreach (var path in entries)
                {
                    ct.ThrowIfCancellationRequested();
                    FileAttributes attributes;
                    try { attributes = File.GetAttributes(path); }
                    catch (Exception ex) when (IsScanAccessError(ex)) { skipped++; continue; }

                    if ((attributes & FileAttributes.ReparsePoint) != 0) { skipped++; continue; }
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        pending.Push(path);
                        continue;
                    }

                    long size;
                    try { size = new FileInfo(path).Length; }
                    catch (Exception ex) when (IsScanAccessError(ex)) { skipped++; continue; }

                    var extension = Path.GetExtension(path);
                    if (extension.Length == 0) extension = "(sans extension)";
                    else extension = extension.ToLowerInvariant();

                    var type = knownTypes.TryGetValue(extension, out var registered) ? registered : null;
                    var availability = type == null
                        ? "Non pris en charge"
                        : registry.TypeOf(extension) == null ? "Module désactivé" : type.Label;
                    var current = counts.GetValueOrDefault(extension);
                    counts[extension] = (current.Count + 1, current.Bytes + size, availability);
                    totalFiles++;
                    totalBytes += size;
                    if ((totalFiles & 0xFF) == 0)
                        progress?.Report(new FileTypeScanProgress(totalFiles, directory));
                }
            }
            catch (Exception ex) when (IsScanAccessError(ex))
            {
                skipped++;
            }
        }

        progress?.Report(new FileTypeScanProgress(totalFiles, root));
        var types = counts
            .Select(pair => new FileTypeCount(pair.Key, pair.Value.Availability, pair.Value.Count, pair.Value.Bytes))
            .OrderByDescending(type => type.Count)
            .ThenBy(type => type.Extension, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return new FileTypeScanReport(root, totalFiles, totalBytes, skipped, types);
    }

    public static List<SourceFile> Scan(string root, CancellationToken ct = default, Modules.ModuleRegistry? registry = null)
    {
        registry ??= Modules.ModuleRegistry.Default;
        var res = new List<SourceFile>();
        var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, ReturnSpecialDirectories = false };
        foreach (var p in Directory.EnumerateFiles(root, "*", opt))
        {
            ct.ThrowIfCancellationRequested();
            var ext = Path.GetExtension(p);
            var module = registry.ForExtension(ext);
            if (module == null) continue;
            long size; try { size = new FileInfo(p).Length; } catch (IOException) { continue; }
            var c = module.Classify(p, ext);
            res.Add(new SourceFile(p, Path.GetRelativePath(root, p), size, c.Type, c.Status));
        }
        res.Sort((a, b) => string.Compare(a.RelativePath, b.RelativePath, StringComparison.OrdinalIgnoreCase));
        return res;
    }

    private static bool IsScanAccessError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException;
}
