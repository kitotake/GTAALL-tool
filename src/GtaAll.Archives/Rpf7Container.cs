using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using GtaAll.Core.Formats;
using GtaAll.Core.Resources;

namespace GtaAll.Archives;

public sealed class Rpf7Container : IResourceContainer, IFileRangeSource
{
    private const int MaxNameLength = 1024;
    private const int MaxSegmentLength = 255;
    private const int MaxPathLength = 4096;
    private const int MaxDepth = 64;
    /// <summary>Caractères cumulés de tous les chemins : borne la mémoire face aux index piégés (dossiers profonds, noms partagés).</summary>
    private const long MaxTotalPathChars = 64L << 20;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private readonly string _path;
    // L'archive occupe [_start, _start + _length) du fichier : tout le fichier, ou une archive imbriquée lue en place (P7-6).
    // Les décalages de l'index sont relatifs à _start.
    private readonly long _start, _length;
    private readonly Dictionary<string, List<ResourceItem>> _children = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Rpf7File> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Rpf7Unusable> _unusable = new(StringComparer.OrdinalIgnoreCase);
    private int _anomalies;
    private int _renamedOnExport;
    private long _pathChars;

    public Rpf7Container(string path, CancellationToken ct = default) : this(path, 0, -1, null, ct) { }

    /// <summary>
    /// Archive RPF7 occupant <paramref name="length"/> octets de <paramref name="path"/> à partir de <paramref name="start"/>
    /// (-1 : jusqu'à la fin du fichier). Rien n'est lu en dehors de cette plage.
    /// </summary>
    public Rpf7Container(string path, long start, long length, string? displayName, CancellationToken ct = default)
    {
        _path = Path.GetFullPath(path);
        using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long fileLength = stream.Length;
        if (length == -1) length = fileLength - start;
        if (start < 0 || length < 0 || start > fileLength - length)
            throw new InvalidDataException("Archive RPF7 imbriquée hors du fichier (archive modifiée depuis son ouverture ?).");
        _start = start;
        _length = length;
        stream.Position = _start;
        var headerBytes = new byte[Rpf7Header.Size];
        ReadExactly(stream, headerBytes, ct);
        var header = Rpf7Header.Parse(headerBytes, _length);
        if (!header.CanReadIndex)
            throw new NotSupportedException($"L'index de cette archive RPF7 est protégé (tag 0x{header.Encryption:X8}); GTAALL ne le déchiffre pas.");

        int tableSize = checked((int)header.EntryCount * 16);
        var table = new byte[tableSize];
        var names = new byte[checked((int)header.NamesSize)];
        stream.Position = _start + Rpf7Header.Size;
        ReadExactly(stream, table, ct);
        ReadExactly(stream, names, ct);

        var records = ReadRecords(table, names, ct);
        BuildTree(records, stream, header.IndexEnd, ct);

        string window = _start == 0 && _length == fileLength ? "" : $"@{_start}+{_length}";
        Id = $"rpf7:{_path}{window}|{fileLength}|{File.GetLastWriteTimeUtc(_path).Ticks}";
        DisplayName = displayName ?? Path.GetFileName(_path);
        SourceDirectory = Path.GetDirectoryName(_path);
        int protectedFiles = _files.Values.Count(file => file.IsEncrypted);
        string notice = protectedFiles == 0
            ? "Archive RPF7 ouverte en lecture seule. Les ressources RAGE sont exportées dans leur forme native."
            : $"{protectedFiles:N0} entrée(s) chiffrée(s) ne peuvent pas être lues; aucun déchiffrement n'est tenté.";
        if (_renamedOnExport > 0)
            notice += $" {_renamedOnExport:N0} entrée(s) au nom interdit sous Windows : lisibles, exportées sous un nom assaini (le nom d'origine reste affiché).";
        Notice = _anomalies == 0
            ? notice
            : notice + $" {_anomalies:N0} entrée(s) anormale(s) de l'index marquée(s) indisponible(s); les autres restent lisibles.";
    }

    public string Id { get; }
    public string DisplayName { get; }
    public string? SourceDirectory { get; }
    public string? Notice { get; }

    public IReadOnlyList<ResourceItem> GetChildren(string folderPath) =>
        _children.TryGetValue(folderPath.Trim('/'), out var children) ? children : Array.Empty<ResourceItem>();

    public IEnumerable<ResourceItem> EnumerateFiles(string folderPath, CancellationToken ct = default)
    {
        var pending = new Stack<string>();
        pending.Push(folderPath.Trim('/'));
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var child in GetChildren(pending.Pop()))
            {
                if (child.IsFolder) pending.Push(child.Path);
                else yield return child;
            }
        }
    }

    public Stream OpenRead(ResourceItem item)
    {
        if (!item.IsFolder && item.Tag is Rpf7Unusable unusable
            && _unusable.TryGetValue(item.Path, out var known) && ReferenceEquals(known, unusable))
            throw new InvalidDataException(unusable.Message);
        if (item.IsFolder || !_files.TryGetValue(item.Path, out var file) || !ReferenceEquals(item.Tag, file))
            throw new FileNotFoundException("Entrée absente de l'archive.", item.Path);
        if (file.IsEncrypted)
            throw new NotSupportedException("Cette entrée RPF7 est chiffrée; GTAALL ne la déchiffre pas.");

        var range = new RangeStream(_path, _start + file.Offset, file.StoredSize);
        if (file.Compression == Rpf7Compression.Deflate)
            return new LimitedReadStream(new DeflateStream(range, CompressionMode.Decompress), file.Size);
        return range;
    }

    public bool TryGetFileRange(ResourceItem item, out string path, out long offset, out long length)
    {
        path = _path;
        offset = length = 0;
        if (item.IsFolder || !_files.TryGetValue(item.Path, out var file) || !ReferenceEquals(item.Tag, file)
            || file.IsEncrypted || file.Compression != Rpf7Compression.Stored) return false;
        offset = _start + file.Offset;
        length = file.StoredSize;
        return true;
    }

    public void Dispose() { }

    private static Rpf7Record[] ReadRecords(byte[] table, byte[] names, CancellationToken ct)
    {
        var records = new Rpf7Record[table.Length / 16];
        // Plusieurs entrées peuvent viser le même nom : il n'est décodé (et alloué) qu'une fois par décalage.
        var decoded = new Dictionary<uint, (string Name, string? Problem)>();
        for (int i = 0; i < records.Length; i++)
        {
            if ((i & 0xFFF) == 0) ct.ThrowIfCancellationRequested();
            int offset = i * 16;
            uint a = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(offset, 4));
            uint b = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(offset + 4, 4));
            uint c = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(offset + 8, 4));
            uint d = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(offset + 12, 4));
            bool isDirectory = b == 0x7FFFFF00;
            uint nameOffset = isDirectory ? a : a & 0xFFFF;
            if (!decoded.TryGetValue(nameOffset, out var entry))
            {
                try { entry = (ReadName(names, nameOffset), null); }
                catch (InvalidDataException ex) { entry = (string.Empty, ex.Message); }
                decoded.Add(nameOffset, entry);
            }
            var (name, nameProblem) = entry;
            records[i] = new Rpf7Record(name, c, d, ((ulong)b << 32) | a, isDirectory, !isDirectory && (b & 0x80000000) != 0, nameProblem);
        }
        if (!records[0].IsDirectory) throw new InvalidDataException("La racine de l'index RPF7 n'est pas un dossier.");
        return records;
    }

    private void BuildTree(Rpf7Record[] records, FileStream stream, long indexEnd, CancellationToken ct)
    {
        _children[""] = new List<ResourceItem>();
        var visited = new bool[records.Length];
        visited[0] = true;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<(int Index, string Path, int Depth)>();
        pending.Push((0, "", 0));

        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (parentIndex, parentPath, depth) = pending.Pop();
            if (depth > MaxDepth) throw new InvalidDataException("Arborescence RPF7 trop profonde.");
            var parent = records[parentIndex];
            long end = (long)parent.C + parent.D;
            if (end > records.Length) throw new InvalidDataException("Plage d'enfants RPF7 hors de l'index.");

            for (long child = parent.C; child < end; child++)
            {
                if ((child & 0xFFF) == 0) ct.ThrowIfCancellationRequested();
                int index = (int)child;
                // Structural inconsistency invalidates the entire index.
                if (visited[index]) throw new InvalidDataException("Cycle ou entrée partagée dans l'index RPF7.");
                visited[index] = true;
                var record = records[index];

                string? problem = record.NameProblem;
                if (problem == null && StructuralProblem(record.Name) is { } nameProblem)
                    problem = $"{nameProblem} ({Printable(record.Name)})";
                string name = problem == null ? record.Name : SafeSegment(record.Name, index);
                // Un nom valide dans l'archive mais interdit sous Windows (point ou espace final, caractère réservé, périphérique) reste lisible :
                // l'explorateur montre le nom d'origine, l'export le assainit (FileNames, déjà appliqué par BatchExporter et le cache) (fiche P7-5).
                string? exportName = problem == null && FileNames.SanitizeSegment(record.Name) is var sanitized && sanitized != record.Name ? sanitized : null;
                if (exportName != null) _renamedOnExport++;
                string path = Join(parentPath, name);
                if (problem == null && path.Length > MaxPathLength) problem = "Chemin RPF7 trop long";
                if (!paths.Add(path))
                {
                    problem ??= $"Chemin RPF7 en doublon, casse ignorée ({Printable(record.Name)})";
                    string baseName = name;
                    for (int attempt = 0; ; attempt++)
                    {
                        name = WithSuffix(baseName, attempt == 0 ? $" (doublon {index})" : $" (doublon {index}-{attempt})");
                        path = Join(parentPath, name);
                        if (paths.Add(path)) break;
                    }
                }

                if (record.IsDirectory)
                {
                    if (problem != null) _anomalies++;
                    AddChild(parentPath, new ResourceItem(name, path, true) { Detail = problem ?? RenamedDetail(exportName) });
                    _children.Add(path, new List<ResourceItem>());
                    pending.Push((index, path, depth + 1));
                    continue;
                }

                Rpf7File? file = null;
                if (problem == null)
                {
                    try { file = CreateFile(record, stream, indexEnd); }
                    catch (InvalidDataException ex) { problem = ex.Message; }
                }

                if (file == null)
                {
                    var unusable = new Rpf7Unusable("Entrée RPF7 inutilisable : " + problem);
                    _anomalies++;
                    _unusable.Add(path, unusable);
                    AddChild(parentPath, new ResourceItem(name, path, false) { Detail = problem, Unavailable = unusable.Message, Tag = unusable });
                    continue;
                }

                var item = new ResourceItem(name, path, false)
                {
                    Size = file.Size,
                    PackedSize = file.StoredSize,
                    Detail = $"{file.Compression} · offset 0x{file.Offset:X}" + (exportName == null ? "" : " · " + RenamedDetail(exportName)),
                    Unavailable = file.IsEncrypted ? "Entrée protégée; aucun déchiffrement n'est tenté." : null,
                    Tag = file
                };
                _files.Add(path, file);
                AddChild(parentPath, item);
            }
        }

        if (visited.Any(value => !value)) throw new InvalidDataException("L'index RPF7 contient des entrées inaccessibles.");
    }

    private Rpf7File CreateFile(Rpf7Record record, FileStream stream, long indexEnd)
    {
        long packedSize = (long)((record.Packed >> 16) & 0xFFFFFFUL);
        long sector = (long)((record.Packed >> 40) & (record.IsResource ? 0x7FFFFFUL : 0xFFFFFFUL));
        long offset = checked(sector * 512);

        if (record.IsResource)
        {
            long storedSize = packedSize;
            if (packedSize == 0xFFFFFF)
            {
                ValidateRange(offset, 16, _length, indexEnd);
                var resourceHeader = new byte[16];
                stream.Position = _start + offset;
                stream.ReadExactly(resourceHeader);
                storedSize = (long)resourceHeader[7] | ((long)resourceHeader[14] << 8)
                    | ((long)resourceHeader[5] << 16) | ((long)resourceHeader[2] << 24);
            }
            ValidateRange(offset, storedSize, _length, indexEnd);
            return new Rpf7File(offset, storedSize, storedSize, Rpf7Compression.Resource, false);
        }

        if (record.D > 1) throw new InvalidDataException($"Drapeau de protection RPF7 inconnu (0x{record.D:X8})");
        long size = record.C;
        long stored = packedSize == 0 ? size : packedSize;
        ValidateRange(offset, stored, _length, indexEnd);
        return new Rpf7File(offset, stored, size, packedSize == 0 ? Rpf7Compression.Stored : Rpf7Compression.Deflate, record.D == 1);
    }

    private static string ReadName(byte[] names, uint offset)
    {
        if (offset >= names.Length) throw new InvalidDataException("Décalage de nom RPF7 hors de la table.");
        int start = (int)offset;
        int remaining = Math.Min(names.Length - start, MaxNameLength + 1);
        int terminator = names.AsSpan(start, remaining).IndexOf((byte)0);
        if (terminator < 0 || terminator > MaxNameLength)
            throw new InvalidDataException("Nom RPF7 non terminé ou trop long.");
        try { return StrictUtf8.GetString(names, start, terminator); }
        catch (DecoderFallbackException ex) { throw new InvalidDataException("Nom RPF7 UTF-8 invalide.", ex); }
    }

    /// <summary>
    /// Ce qui rend un nom inutilisable dans l'archive elle-même : vide, séparateur de chemin, « . » ou « .. », trop long, caractère de contrôle.
    /// Le reste de <see cref="SegmentProblem"/> (point ou espace final, caractères et noms réservés de Windows) n'empêche pas de lire l'entrée.
    /// </summary>
    private static string? StructuralProblem(string segment)
    {
        if (segment.Length == 0) return "Nom RPF7 vide";
        if (segment.Contains('/') || segment.Contains('\\')) return "Nom RPF7 contenant un séparateur de chemin";
        if (segment is "." or ".." || segment.Length > MaxSegmentLength || segment.Any(c => c < 32)) return "Nom RPF7 invalide (« . », « .. », trop long ou caractère de contrôle)";
        return null;
    }

    private static string RenamedDetail(string? exportName) => exportName == null ? "" : $"nom interdit sous Windows, exporté sous « {exportName} »";

    /// <summary>Tout ce qui est interdit dans un nom de fichier Windows : sert à fabriquer un nom de remplacement lisible pour une entrée inutilisable.</summary>
    private static string? SegmentProblem(string segment)
    {
        if (segment.Length == 0) return "Nom RPF7 vide";
        if (segment.Contains('/') || segment.Contains('\\')) return "Nom RPF7 contenant un séparateur de chemin";
        if (segment is "." or ".." || segment.Length > MaxSegmentLength || segment.EndsWith('.') || segment.EndsWith(' ')
            || segment.Any(c => c < 32 || "<>:\"|?*".Contains(c)))
            return "Nom RPF7 invalide pour un fichier Windows";
        string device = segment.Split('.')[0].ToUpperInvariant();
        if (device is "CON" or "PRN" or "AUX" or "NUL"
            || (device.Length == 4 && (device.StartsWith("COM") || device.StartsWith("LPT")) && device[3] is >= '1' and <= '9'))
            return "Nom de périphérique Windows interdit dans l'index RPF7";
        return null;
    }

    private static string SafeSegment(string name, int index)
    {
        var builder = new StringBuilder(Math.Min(name.Length, MaxSegmentLength));
        foreach (char c in name)
        {
            if (builder.Length == MaxSegmentLength) break;
            builder.Append(c < 32 || c is '/' or '\\' or '<' or '>' or ':' or '"' or '|' or '?' or '*' ? '_' : c);
        }
        string safe = builder.ToString().TrimEnd('.', ' ');
        if (safe.Length == 0) return $"entrée_{index}";
        if (SegmentProblem(safe) == null) return safe;
        safe = "_" + safe;
        if (safe.Length > MaxSegmentLength) safe = safe[..MaxSegmentLength].TrimEnd('.', ' ');
        return safe.Length == 0 || SegmentProblem(safe) != null ? $"entrée_{index}" : safe;
    }

    private static string WithSuffix(string name, string suffix) =>
        name.Length + suffix.Length <= MaxSegmentLength ? name + suffix : name[..(MaxSegmentLength - suffix.Length)] + suffix;

    private static string Join(string parentPath, string name) => parentPath.Length == 0 ? name : parentPath + "/" + name;

    private static string Printable(string value)
    {
        const int Max = 60;
        var builder = new StringBuilder("«");
        foreach (char c in value.Length > Max ? value[..Max] : value) builder.Append(c < 32 ? '?' : c);
        if (value.Length > Max) builder.Append('…');
        return builder.Append('»').ToString();
    }

    private static void ValidateRange(long offset, long length, long fileLength, long indexEnd)
    {
        if (length < 0 || offset > fileLength || length > fileLength - offset
            || (length > 0 && offset < indexEnd))
            throw new InvalidDataException("Entrée RPF7 hors du fichier ou chevauchant l'index.");
    }

    private static void ReadExactly(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            ct.ThrowIfCancellationRequested();
            int read = stream.Read(buffer, offset, Math.Min(64 * 1024, buffer.Length - offset));
            if (read == 0) throw new EndOfStreamException("Index RPF7 tronqué.");
            offset += read;
        }
    }

    private void AddChild(string parent, ResourceItem item)
    {
        if (!_children.TryGetValue(parent, out var children))
            throw new InvalidDataException("Dossier parent RPF7 absent.");
        _pathChars += item.Path.Length;
        if (_pathChars > MaxTotalPathChars)
            throw new InvalidDataException($"Index RPF7 refusé : les chemins cumulés dépassent {MaxTotalPathChars >> 20} millions de caractères.");
        children.Add(item);
    }

    private sealed record Rpf7Record(string Name, uint C, uint D, ulong Packed, bool IsDirectory, bool IsResource, string? NameProblem);
    private sealed record Rpf7File(long Offset, long StoredSize, long Size, Rpf7Compression Compression, bool IsEncrypted);
    private sealed record Rpf7Unusable(string Message);
    private enum Rpf7Compression { Stored, Deflate, Resource }

    /// <summary>
    /// Ensures a declared decompressed size is reached instead of silently returning truncated data.
    /// </summary>
    private sealed class LimitedReadStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _length;
        private long _remaining;

        public LimitedReadStream(Stream inner, long length) { _inner = inner; _length = length; _remaining = length; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_remaining == 0 || buffer.Length == 0) return 0;
            int read = _inner.Read(buffer[..(int)Math.Min(buffer.Length, _remaining)]);
            if (read == 0)
                throw new InvalidDataException($"Entrée RPF7 tronquée : {_length - _remaining:N0} octet(s) obtenus sur {_length:N0} déclarés.");
            _remaining -= read;
            return read;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) _inner.Dispose(); base.Dispose(disposing); }
    }
}
