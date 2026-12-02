namespace GtaAll.Archives;

/// <summary>Vue en lecture seule et positionnable sur une plage d'un fichier : une entrée non compressée d'une archive se lit sans être copiée en mémoire.</summary>
internal sealed class RangeStream : Stream
{
    private readonly FileStream _file;
    private readonly long _start, _length;
    private long _pos;

    public RangeStream(string path, long start, long length)
    {
        _file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (start < 0 || length < 0 || start + length > _file.Length) { _file.Dispose(); throw new InvalidDataException("Plage hors du fichier (archive modifiée depuis l'indexation ?)."); }
        _start = start; _length = length;
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => _length;
    public override long Position { get => _pos; set => _pos = Math.Clamp(value, 0, _length); }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        long left = _length - _pos;
        if (left <= 0 || buffer.Length == 0) return 0;
        _file.Position = _start + _pos;
        int n = _file.Read(buffer[..(int)Math.Min(buffer.Length, left)]);
        _pos += n;
        return n;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        long target = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => _pos + offset, _ => _length + offset };
        if (target < 0) throw new IOException("Position négative.");
        _pos = Math.Min(target, _length);
        return _pos;
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { if (disposing) _file.Dispose(); base.Dispose(disposing); }
}
