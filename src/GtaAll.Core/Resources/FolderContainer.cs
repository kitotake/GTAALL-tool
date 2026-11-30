namespace GtaAll.Core.Resources;

/// <summary>Dossier du disque vu comme un conteneur (lecture seule). Fichiers et dossiers cachés/système ignorés.</summary>
public sealed class FolderContainer : IResourceContainer, IPhysicalPathSource
{
    private readonly string _root;

    public FolderContainer(string rootDirectory)
    {
        _root = Path.GetFullPath(rootDirectory);
        if (!Directory.Exists(_root)) throw new DirectoryNotFoundException($"Dossier introuvable : {_root}");
    }

    public string RootPath => _root;
    public string Id => "dir:" + _root;
    public string DisplayName => new DirectoryInfo(_root).Name is { Length: > 0 } n ? n : _root;
    public string? SourceDirectory => _root;
    public string? Notice => null;

    private string Physical(string virtualPath)
    {
        var parts = virtualPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(p => p is "." or ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new InvalidOperationException("Chemin virtuel invalide.");
        return parts.Length == 0 ? _root : Path.Combine(new[] { _root }.Concat(parts).ToArray());
    }

    public bool TryGetPhysicalPath(ResourceItem item, out string path)
    {
        path = item.IsFolder ? "" : Physical(item.Path);
        return !item.IsFolder && File.Exists(path);
    }

    private static string Join(string folder, string name) => folder.Length == 0 ? name : folder + "/" + name;

    public IReadOnlyList<ResourceItem> GetChildren(string folderPath)
    {
        var dir = new DirectoryInfo(Physical(folderPath));
        var opt = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = false, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
        var res = new List<ResourceItem>();
        foreach (var e in dir.EnumerateFileSystemInfos("*", opt))
        {
            if (e is DirectoryInfo d) res.Add(new ResourceItem(d.Name, Join(folderPath, d.Name), true) { Modified = Safe(() => d.LastWriteTime) });
            else if (e is FileInfo f) res.Add(new ResourceItem(f.Name, Join(folderPath, f.Name), false) { Size = Safe(() => f.Length, -1L), Modified = Safe(() => f.LastWriteTime) });
        }
        return res;
    }

    public IEnumerable<ResourceItem> EnumerateFiles(string folderPath, CancellationToken ct = default)
    {
        var dir = Physical(folderPath);
        // les liens symboliques de dossier sont ignorés : pas de boucle possible
        var opt = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint };
        foreach (var p in Directory.EnumerateFiles(dir, "*", opt))
        {
            ct.ThrowIfCancellationRequested();
            var rel = Path.GetRelativePath(_root, p).Replace(Path.DirectorySeparatorChar, '/');
            FileInfo fi;
            try { fi = new FileInfo(p); _ = fi.Length; } catch (IOException) { continue; }
            yield return new ResourceItem(fi.Name, rel, false) { Size = fi.Length, Modified = fi.LastWriteTime };
        }
    }

    public Stream OpenRead(ResourceItem item)
    {
        if (item.IsFolder) throw new InvalidOperationException("Un dossier n'a pas de contenu.");
        return new FileStream(Physical(item.Path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.SequentialScan);
    }

    public void Dispose() { }

    private static T Safe<T>(Func<T> f, T fallback = default!) { try { return f(); } catch (IOException) { return fallback; } catch (UnauthorizedAccessException) { return fallback; } }
}
