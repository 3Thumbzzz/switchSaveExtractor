namespace SwitchSaveExtractor.Emummc;

/// <summary>
/// Read-only, seekable stream that presents several streams back to back as one.
/// Used for file-based emuMMC (eMMC\00, 01, ...) and for split NCAs on FAT.
/// </summary>
public sealed class ConcatStream : Stream
{
    private readonly Stream[] _parts;
    private readonly long[] _starts; // start offset of each part
    private readonly bool _ownsParts;
    private readonly object _lock = new();
    private long _position;

    public ConcatStream(IReadOnlyList<Stream> parts, bool ownsParts = true)
    {
        if (parts.Count == 0) throw new ArgumentException("At least one part is required.", nameof(parts));
        _parts = parts.ToArray();
        _starts = new long[_parts.Length];
        _ownsParts = ownsParts;

        long offset = 0;
        for (int i = 0; i < _parts.Length; i++)
        {
            if (!_parts[i].CanSeek || !_parts[i].CanRead)
                throw new ArgumentException("All parts must be readable and seekable.", nameof(parts));
            _starts[i] = offset;
            offset += _parts[i].Length;
        }
        Length = offset;
    }

    /// <summary>Opens host files read-only (sharing allowed) and concatenates them.</summary>
    public static ConcatStream OpenFiles(IEnumerable<string> paths)
    {
        var streams = new List<Stream>();
        try
        {
            foreach (string p in paths)
                streams.Add(new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.RandomAccess));
            return new ConcatStream(streams);
        }
        catch
        {
            foreach (var s in streams) s.Dispose();
            throw;
        }
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length { get; }

    public override long Position
    {
        get => _position;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _position = value;
        }
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        lock (_lock)
        {
            int total = 0;
            while (buffer.Length > 0 && _position < Length)
            {
                int idx = FindPart(_position);
                Stream part = _parts[idx];
                long inPart = _position - _starts[idx];
                int toRead = (int)Math.Min(buffer.Length, part.Length - inPart);

                part.Position = inPart;
                int n = part.Read(buffer[..toRead]);
                if (n <= 0) break;

                total += n;
                _position += n;
                buffer = buffer[n..];
            }
            return total;
        }
    }

    private int FindPart(long position)
    {
        int idx = Array.BinarySearch(_starts, position);
        if (idx < 0) idx = ~idx - 1;
        // Skip zero-length parts.
        while (idx < _parts.Length - 1 && position >= _starts[idx] + _parts[idx].Length) idx++;
        return idx;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => Length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };
        return _position;
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("Read-only stream.");

    protected override void Dispose(bool disposing)
    {
        if (disposing && _ownsParts)
            foreach (var p in _parts) p.Dispose();
        base.Dispose(disposing);
    }
}
