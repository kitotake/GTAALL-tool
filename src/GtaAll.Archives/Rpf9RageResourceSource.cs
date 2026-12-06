using System.Buffers.Binary;
using GtaAll.Core.Formats;
using GtaAll.Core.Media;

namespace GtaAll.Archives;

/// <summary>Réassemble les pages système/graphiques RAGE et conserve la vue concaténée pour les exports bruts.</summary>
public sealed class Rpf9RageResourceSource : IRageResourcePageSource
{
    private const long MaxInflatedResourceBytes = 512L << 20;
    private readonly string _archivePath;
    private readonly object _gate = new();
    private RageResourcePages? _cachedPages;

    public Rpf9RageResourceSource(string archivePath, Rpf9Entry entry)
    {
        _archivePath = Path.GetFullPath(archivePath);
        Entry = entry;
    }

    public Rpf9Entry Entry { get; }

    public RageResourcePages ReadPages(CancellationToken ct)
    {
        lock (_gate)
        {
            ct.ThrowIfCancellationRequested();
            return _cachedPages ??= BuildPages(ct);
        }
    }

    public void ReleasePages()
    {
        lock (_gate) _cachedPages = null;
    }

    public Stream OpenRaw()
    {
        var pages = ReadPages(default);
        return new PageStream(pages.SystemPage, pages.GraphicsPage, ReleasePages);
    }

    private RageResourcePages BuildPages(CancellationToken ct)
    {
        var streams = new List<byte[]>();
        long inflatedTotal = 0;
        Rpf9Exporter.ReadInflatedStreams(_archivePath, Entry, data =>
        {
            inflatedTotal += data.Length;
            if (inflatedTotal > MaxInflatedResourceBytes)
                throw new NotSupportedException($"Ressource RAGE trop volumineuse (limite {MaxInflatedResourceBytes >> 20} Mio).");
            streams.Add(data.ToArray());
        }, ct);

        if (streams.Count == 0 || streams[0].Length < 16)
            throw new InvalidDataException("Ressource RAGE sans en-tête de page système complet.");
        ulong pageMapPointer = BinaryPrimitives.ReadUInt64LittleEndian(streams[0].AsSpan(8, 8));
        if (!TrySystemOffset(pageMapPointer, out int pageMapOffset) || pageMapOffset == 0)
            throw new InvalidDataException("Pointeur de page-map RAGE absent ou invalide à l'offset +0x08.");

        var system = new MemoryStream();
        int nextStream = 0;
        while (nextStream < streams.Count && system.Length < pageMapOffset)
        {
            ct.ThrowIfCancellationRequested();
            system.Write(streams[nextStream++]);
        }
        if (system.Length < pageMapOffset)
            throw new InvalidDataException("Flux zlib tronqués avant la fin de la page système RAGE.");

        while (nextStream < streams.Count && ReferencesNextSystemStream(system, streams[nextStream], ct))
        {
            ct.ThrowIfCancellationRequested();
            system.Write(streams[nextStream++]);
        }

        var graphics = new MemoryStream();
        while (nextStream < streams.Count)
        {
            ct.ThrowIfCancellationRequested();
            graphics.Write(streams[nextStream++]);
        }
        return new RageResourcePages(system.ToArray(), graphics.ToArray());
    }

    private static bool ReferencesNextSystemStream(MemoryStream system, byte[] next, CancellationToken ct)
    {
        long start = system.Length;
        long end = start + next.Length;
        int required = Math.Max(2, next.Length / 65536);
        int found = 0;
        var data = system.GetBuffer();
        for (int i = 0; i + 8 <= start; i += 4)
        {
            if ((i & 0x3FFFF) == 0) ct.ThrowIfCancellationRequested();
            ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(i, 8));
            if (TrySystemOffset(pointer, out int offset) && (offset & 3) == 0 && offset >= start && offset < end)
                if (++found >= required) return true;
        }
        return false;
    }

    private static bool TrySystemOffset(ulong pointer, out int offset)
    {
        offset = 0;
        if ((pointer >> 32) != 0 || (pointer & 0xF0000000UL) != 0x50000000UL) return false;
        offset = (int)(pointer & 0x0FFFFFFFUL);
        return true;
    }

    private sealed class PageStream : Stream
    {
        private readonly ReadOnlyMemory<byte> _system;
        private readonly ReadOnlyMemory<byte> _graphics;
        private readonly Action _onDispose;
        private long _position;
        private bool _disposed;

        public PageStream(ReadOnlyMemory<byte> system, ReadOnlyMemory<byte> graphics, Action onDispose)
        {
            _system = system;
            _graphics = graphics;
            _onDispose = onDispose;
        }

        public override bool CanRead => !_disposed;
        public override bool CanSeek => !_disposed;
        public override bool CanWrite => false;
        public override long Length => _system.Length + (long)_graphics.Length;
        public override long Position
        {
            get => _position;
            set
            {
                if (value < 0 || value > Length) throw new ArgumentOutOfRangeException(nameof(value));
                _position = value;
            }
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            int wanted = (int)Math.Min(buffer.Length, Length - _position);
            if (wanted <= 0) return 0;

            int copied = 0;
            if (_position < _system.Length)
            {
                int n = (int)Math.Min(wanted, _system.Length - _position);
                _system.Span.Slice((int)_position, n).CopyTo(buffer);
                copied += n;
                _position += n;
            }
            if (copied < wanted)
            {
                int graphicsOffset = (int)(_position - _system.Length);
                int n = wanted - copied;
                _graphics.Span.Slice(graphicsOffset, n).CopyTo(buffer[copied..]);
                copied += n;
                _position += n;
            }
            return copied;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            long next = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => Length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            };
            Position = next;
            return _position;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                _disposed = true;
                _onDispose();
            }
            base.Dispose(disposing);
        }
    }
}
