using GtaAll.Core.IO;
using GtaAll.Core.Logging;

namespace GtaAll.Core.Resources;

public enum ConflictPolicy { Rename, Overwrite, Skip }

/// <param name="FormatByCategory">Identifiant de format choisi par famille (« raw » = original). Une famille absente, ou un format que l'élément ne propose pas, retombe sur l'original.</param>
public sealed record BatchExportOptions(
    string OutputDirectory,
    IReadOnlyDictionary<ResourceCategory, string> FormatByCategory,
    bool KeepStructure = true,
    ConflictPolicy Conflict = ConflictPolicy.Rename);

public sealed record BatchProgress(int Done, int Total, string Current, int Succeeded, int Failed, int Skipped);
public sealed record BatchFailure(string Path, string Reason);
public sealed record BatchResult(int Succeeded, int Failed, int Skipped, bool Cancelled, string OutputDirectory, IReadOnlyList<BatchFailure> Failures);

/// <summary>Export individuel et en lot, indépendant de l'interface. Les sources ne sont jamais modifiées ni utilisées comme sortie.</summary>
public sealed class BatchExporter
{
    private readonly ResourceRegistry _registry;
    public BatchExporter(ResourceRegistry registry) => _registry = registry;

    /// <summary>
    /// Exporte un seul élément vers un chemin de fichier choisi (« Enregistrer sous »). Écriture atomique (fichier .part puis renommage), voisins compris :
    /// un format qui écrit des fichiers voisins (le .mtl d'un OBJ) les crée à côté, sous un nom qui suit celui du fichier principal ; ils remplacent ceux
    /// d'une exportation précédente quand le fichier principal est lui-même remplacé, et prennent un autre nom sinon, pour ne jamais écraser un fichier
    /// étranger. <paramref name="reserved"/> : chemins déjà pris par le lot en cours, auxquels les voisins s'ajoutent.
    /// </summary>
    public void ExportOne(IResourceContainer container, ResourceItem item, ExportFormat format, string destinationFile, CancellationToken ct = default, ISet<string>? reserved = null)
    {
        if (item.IsFolder) throw new InvalidOperationException("Un dossier ne s'exporte qu'avec l'export en lot.");
        if (item.Unavailable != null) throw new InvalidOperationException(item.Unavailable);
        var dir = Path.GetDirectoryName(Path.GetFullPath(destinationFile))!;
        if (container.SourceDirectory != null) SafeFileAccess.EnsureOutputOutsideSources(container.SourceDirectory, dir);
        Directory.CreateDirectory(dir);
        var part = destinationFile + ".part";
        var companions = new CompanionFiles(destinationFile, File.Exists(destinationFile), reserved);
        try
        {
            using (var src = container.OpenRead(item))
            using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                if (format.IsRaw) src.CopyTo(dst);
                else
                {
                    using var seekable = StreamUtil.EnsureSeekable(src, ResourceRegistry.MaxPreviewBuffer);
                    var head = StreamUtil.ReadHead(seekable, ResourceRegistry.HeadSize);
                    var handler = _registry.FindHandler(item, head)
                        ?? throw new NotSupportedException($"Aucun module ne sait convertir {item.Name}.");
                    handler.Export(new ExportRequest(item, seekable, format, dst, ct, SiblingFiles.CreateReader(container, item), companions));
                }
            }
            companions.Commit();                         // les voisins d'abord : le fichier principal ne cite jamais un fichier qui manque
            File.Move(part, destinationFile, true);
        }
        catch { TryDelete(part); companions.Rollback(); throw; }
    }

    public BatchResult Run(IResourceContainer container, IReadOnlyList<ResourceItem> items, BatchExportOptions options,
                           IProgress<BatchProgress>? progress = null, CancellationToken ct = default)
    {
        var outDir = Path.GetFullPath(options.OutputDirectory);
        if (container.SourceDirectory != null) SafeFileAccess.EnsureOutputOutsideSources(container.SourceDirectory, outDir);
        Directory.CreateDirectory(outDir);

        // dossiers → fichiers, sans doublon (l'énumération d'un gros dossier peut être annulée)
        var files = new List<ResourceItem>(); var seen = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (var it in items)
            {
                if (it.IsFolder) { foreach (var f in container.EnumerateFiles(it.Path, ct)) if (seen.Add(f.Path)) files.Add(f); }
                else if (seen.Add(it.Path)) files.Add(it);
            }
        }
        catch (OperationCanceledException) { return new BatchResult(0, 0, 0, true, outDir, Array.Empty<BatchFailure>()); }

        var failures = new List<BatchFailure>();
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int done = 0, ok = 0, fail = 0, skipped = 0; bool cancelled = false;
        foreach (var item in files)
        {
            if (ct.IsCancellationRequested) { cancelled = true; break; }
            progress?.Report(new BatchProgress(done, files.Count, item.Name, ok, fail, skipped));
            try
            {
                _registry.Classify(item);
                var formats = _registry.ExportFormats(item);
                var chosen = options.FormatByCategory.TryGetValue(item.Category, out var id) ? formats.FirstOrDefault(f => f.Id == id) : null;
                var format = chosen ?? formats[0];

                var rel = options.KeepStructure ? item.Path : item.Name;
                var target = FileNames.SafeCombine(outDir, rel);
                if (!format.IsRaw) target = Path.ChangeExtension(target, format.Extension);

                // collision dans ce lot (export à plat) : toujours renommer ; fichier déjà présent : selon la politique
                if (reserved.Contains(target)) target = FileNames.Unique(target, reserved);
                else if (File.Exists(target))
                {
                    if (options.Conflict == ConflictPolicy.Skip) { skipped++; done++; continue; }
                    if (options.Conflict == ConflictPolicy.Rename) target = FileNames.Unique(target, reserved);
                }
                reserved.Add(target);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                ExportOne(container, item, format, target, ct, reserved);
                ok++;
            }
            catch (OperationCanceledException) { cancelled = true; break; }
            catch (Exception ex)
            {
                fail++;
                failures.Add(new BatchFailure(item.Path, ex.Message));
                Log.Warn("export", $"{item.Path} : export impossible", ex);
            }
            done++;
        }
        progress?.Report(new BatchProgress(done, files.Count, "", ok, fail, skipped));
        return new BatchResult(ok, fail, skipped, cancelled, outDir, failures);
    }

    /// <summary>Fichiers voisins d'un export : écrits en .part, renommés ensemble à la réussite, supprimés à l'échec.</summary>
    private sealed class CompanionFiles : IExportCompanions
    {
        private readonly string _main; private readonly bool _mainReplaced; private readonly ISet<string>? _reserved;
        private readonly List<(FileStream Stream, string Part, string Target, bool Existed)> _files = new();
        private readonly List<string> _created = new();      // voisins déjà en place qui n'existaient pas avant cet export : supprimés si le principal échoue ensuite
        public CompanionFiles(string mainFile, bool mainReplaced, ISet<string>? reserved) { _main = Path.GetFullPath(mainFile); _mainReplaced = mainReplaced; _reserved = reserved; }

        public Stream Create(string extension, out string fileName)
        {
            if (!extension.StartsWith('.')) extension = "." + extension;
            var dir = Path.GetDirectoryName(_main)!;
            // le nom est cité par le fichier principal, où une espace séparerait deux noms (mtllib) : il n'en a pas
            var stem = FileNames.SanitizeSegment(Path.GetFileNameWithoutExtension(_main).Replace(' ', '_'));
            int number = 1; string target;
            while (true)
            {
                target = Path.Combine(dir, (number == 1 ? stem : $"{stem}_{number}") + extension);
                bool taken = _files.Any(f => string.Equals(f.Target, target, StringComparison.OrdinalIgnoreCase)) || (_reserved?.Contains(target) ?? false)
                    || Directory.Exists(target) || (File.Exists(target) && !_mainReplaced);       // un fichier existant n'est remplacé que si le principal l'est aussi
                if (!taken) break;
                number++;
            }
            _reserved?.Add(target);
            var part = target + ".part";
            var stream = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None);
            _files.Add((stream, part, target, File.Exists(target)));
            fileName = Path.GetFileName(target);
            return stream;
        }

        public void Commit()
        {
            foreach (var file in _files) file.Stream.Dispose();
            foreach (var (_, part, target, existed) in _files) { File.Move(part, target, true); if (!existed) _created.Add(target); }
            _files.Clear();
        }

        /// <summary>Ne laisse rien derrière l'export : les .part, et les voisins que cet export a créés (ceux qu'il a remplacés ne peuvent pas être restaurés).</summary>
        public void Rollback()
        {
            foreach (var (stream, part, _, _) in _files) { try { stream.Dispose(); } catch (IOException) { } TryDelete(part); }
            foreach (var target in _created) TryDelete(target);
            _files.Clear(); _created.Clear();
        }
    }

    private static void TryDelete(string p) { try { if (File.Exists(p)) File.Delete(p); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}
