using LibHac.Fs;

namespace SwitchSaveExtractor.Nand;

/// <summary>
/// Read-only Stream over a LibHac IStorage. Always reads whole aligned blocks (which the
/// AES-XTS storage needs) and keeps a small LRU cache of decrypted blocks.
/// </summary>
public sealed class BlockCacheStream : Stream
{
    private readonly IStorage _storage;
    private readonly int _blockSize;
    private readonly int _maxBlocks;
    private readonly Dictionary<long, LinkedListNode<(long Index, byte[] Data)>> _map = new();
    private readonly LinkedList<(long Index, byte[] Data)> _lru = new();
    private readonly object _lock = new();
    private long _position;

    public BlockCacheStream(IStorage storage, long length, int blockSize = 0x4000, int maxBlocks = 2048)
    {
        _storage = storage;
        _blockSize = blockSize;
        _maxBlocks = maxBlocks;
        Length = length;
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
        int n = ReadAt(_position, buffer);
        _position += n;
        return n;
    }

    /// <summary>Thread-safe positional read.</summary>
    public int ReadAt(long position, Span<byte> buffer)
    {
        lock (_lock)
        {
            int total = 0;
            while (buffer.Length > 0 && position < Length)
            {
                long index = position / _blockSize;
                int inBlock = (int)(position % _blockSize);
                byte[] block = GetBlock(index);
                int n = (int)Math.Min(Math.Min(buffer.Length, _blockSize - inBlock), Length - position);
                block.AsSpan(inBlock, n).CopyTo(buffer);
                buffer = buffer[n..];
                position += n;
                total += n;
            }
            return total;
        }
    }

    private byte[] GetBlock(long index)
    {
        if (_map.TryGetValue(index, out var node))
        {
            _lru.Remove(node);
            _lru.AddFirst(node);
            return node.Value.Data;
        }

        byte[] data;
        if (_lru.Count >= _maxBlocks)
        {
            var last = _lru.Last!;
            _lru.RemoveLast();
            _map.Remove(last.Value.Index);
            data = last.Value.Data; // reuse buffer
        }
        else
        {
            data = new byte[_blockSize];
        }

        long offset = index * _blockSize;
        int toRead = (int)Math.Min(_blockSize, Length - offset);
        if (toRead < _blockSize) Array.Clear(data);
        _storage.Read(offset, data.AsSpan(0, toRead)).ThrowIfFailure();

        var newNode = _lru.AddFirst((index, data));
        _map[index] = newNode;
        return data;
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
}
