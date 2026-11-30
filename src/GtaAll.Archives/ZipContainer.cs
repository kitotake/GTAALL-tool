using System.IO.Compression;
using GtaAll.Core.Formats;
using GtaAll.Core.Modules;
using GtaAll.Core.Resources;
using GtaAll.Core.Settings;
using GtaAll.Core.Sources;

namespace GtaAll.Archives;

/// <summary>Archive ZIP vue comme une arborescence de dossiers (lecture seule).</summary>
public sealed class ZipContainer : IResourceContainer
{
    /// <summary>Au-delà, une entrée est lue par un flux indépendant au lieu d'être copiée en mémoire.</summary>
    private const long LargeEntry = 64L << 20;

    private readonly string _path;
    private readonly FileStream _file;
    private readonly ZipArchive _zip;
    private readonly object _gate = new();
    private readonly Dictionary<string, List<ResourceItem>> _children = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.Ordinal);

    public ZipContainer(string path)
    {
        _path = Path.GetFullPath(path);
        var fi = new FileInfo(_path);
        Id = $"zip:{_path}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
        _file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        try { _zip = new ZipArchive(_file, ZipArchiveMode.Read, leaveOpen: false); }
        catch { _file.Dispose(); throw; }

        int duplicates = 0;
        var folders = new HashSet<string>(StringComparer.Ordinal) { "" };
        _children[""] = new();
        foreach (var e in _zip.Entries)
        {
            var full = e.FullName.Replace('\\', '/').TrimStart('/');
            bool isDir = full.EndsWith('/');
            var parts = full.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || parts.Any(p => p == "..")) continue;   // chemins d'évasion ignorés
            string parent = "";
            for (int i = 0; i < parts.Length - (isDir ? 0 : 1); i++)
            {
                var folder = parent.Length == 0 ? parts[i] : parent + "/" + parts[i];
                if (folders.Add(folder))
                {
                    _children[folder] = new();
                    _children[parent].Add(new ResourceItem(parts[i], folder, true));
                }
                parent = folder;
            }
            if (isDir) continue;
            var key = parts.Length == 1 ? parts[0] : string.Join('/', parts);
            if (!_entries.TryAdd(key, e)) { duplicates++; continue; }
            DateTime? mod = null;
            try { var d = e.LastWriteTime.DateTime; if (d.Year >= 1980) mod = d; } catch (ArgumentOutOfRangeException) { }
            _children[parent].Add(new ResourceItem(parts[^1], key, false) { Size = e.Length, PackedSize = e.CompressedLength, Modified = mod, Tag = e.FullName });
        }
        Notice = duplicates > 0 ? $"{duplicates} entrée(s) en doublon ignorée(s) (même chemin dans l'archive)." : null;
    }

    public string Id { get; }
    public string DisplayName => Path.GetFileName(_path);
    public string? SourceDirectory => Path.GetDirectoryName(_path);
    public string? Notice { get; }

    public IReadOnlyList<ResourceItem> GetChildren(string folderPath) =>
        _children.TryGetValue(folderPath.Trim('/'), out var l) ? l : Array.Empty<ResourceItem>();

    public IEnumerable<ResourceItem> EnumerateFiles(string folderPath, CancellationToken ct = default)
    {
        var root = folderPath.Trim('/');
        var stack = new Stack<string>(); stack.Push(root);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var c in GetChildren(stack.Pop()))
            {
                if (c.IsFolder) stack.Push(c.Path);
                else yield return c;
            }
        }
    }

    public Stream OpenRead(ResourceItem item)
    {
        if (item.IsFolder || !_entries.TryGetValue(item.Path, out var entry)) throw new FileNotFoundException("Entrée absente de l'archive.", item.Path);
        long declared = entry.Length;
        try
        {
            if (declared > LargeEntry) return OpenIndependent(entry.FullName, declared);
            lock (_gate)
            {
                using var s = entry.Open();
                var ms = new MemoryStream((int)declared);
                CopyBounded(s, ms, declared);
                ms.Position = 0;
                return ms;
            }
        }
        catch (InvalidDataException ex) { throw new InvalidDataException($"Entrée illisible (corrompue, chiffrée ou méthode de compression non gérée) : {ex.Message}", ex); }
    }

    // La taille déclarée borne la lecture : une archive piégée ne peut pas faire gonfler la mémoire.
    private static void CopyBounded(Stream src, Stream dst, long limit)
    {
        var buf = new byte[81920]; long total = 0; int n;
        while (total < limit && (n = src.Read(buf, 0, (int)Math.Min(buf.Length, limit - total))) > 0) { dst.Write(buf, 0, n); total += n; }
    }

    private Stream OpenIndependent(string fullName, long declared)
    {
        var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        ZipArchive? za = null;
        try
        {
            za = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);
            var e = za.GetEntry(fullName) ?? throw new FileNotFoundException("Entrée absente de l'archive.", fullName);
            return new OwnedBoundedStream(e.Open(), za, declared);
        }
        catch { (za as IDisposable ?? fs).Dispose(); throw; }
    }

    public void Dispose() { lock (_gate) _zip.Dispose(); }

    /// <summary>Flux séquentiel qui ferme l'archive indépendante avec lui et s'arrête à la taille déclarée.</summary>
    private sealed class OwnedBoundedStream : Stream
    {
        private readonly Stream _inner; private readonly IDisposable _owner; private long _left;
        public OwnedBoundedStream(Stream inner, IDisposable owner, long length) { _inner = inner; _owner = owner; _left = length; }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_left <= 0) return 0;
            int n = _inner.Read(buffer, offset, (int)Math.Min(count, _left));
            _left -= n; return n;
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) { _inner.Dispose(); _owner.Dispose(); } base.Dispose(disposing); }
    }
}

public sealed class ZipContainerProvider : IContainerProvider
{
    public ModuleId Module => ModuleId.Zip;
    public bool CanOpen(ResourceItem item) => item.Extension == ".zip";

    public IResourceContainer Open(IResourceContainer parent, ResourceItem item, ContainerOpenContext ctx)
    {
        ctx.Progress?.Report(new OperationProgress(null, $"Ouverture de {item.Name}…"));
        try { return new ZipContainer(ctx.GetPhysicalPath(parent, item)); }
        catch (InvalidDataException ex) { throw new InvalidDataException($"{item.Name} n'est pas une archive ZIP valide : {ex.Message}", ex); }
    }
}

/// <summary>Module ZIP : les archives .zip s'ouvrent comme des dossiers ; le contenu est géré par les autres modules.</summary>
public sealed class ZipModule : IResourceModule
{
    private static readonly IContainerProvider[] Providers = { new ZipContainerProvider() };
    public ModuleId Id => ModuleId.Zip;
    public string DisplayName => "Archives ZIP";
    public IReadOnlyCollection<string> Extensions { get; } = new[] { ".zip" };
    public IReadOnlyList<ResourceTypeInfo> KnownTypes { get; } = new[] { new ResourceTypeInfo(".zip", "Archive ZIP", ResourceCategory.Archive) };
    public IReadOnlyList<IContainerProvider> Containers => Providers;
    public SourceClassification Classify(string path, string extension) => new(SourceType.Zip, "ZIP : s'ouvre comme un dossier");
    public InspectionResult? Inspect(SourceFile file) => null;
}
