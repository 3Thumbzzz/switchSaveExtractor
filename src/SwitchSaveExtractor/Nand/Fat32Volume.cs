using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace SwitchSaveExtractor.Nand;

public sealed record FatEntry(
    string Name,
    bool IsDirectory,
    byte Attributes,
    uint FirstCluster,
    long Size,
    DateTime? Modified)
{
    /// <summary>FAT "archive" bit. Horizon uses it on directories that hold a split file (00, 01, ...).</summary>
    public bool IsArchive => (Attributes & 0x20) != 0;
}

/// <summary>
/// Minimal read-only FAT32 reader with long file name (VFAT) support.
/// Enough to browse the Switch SYSTEM and USER partitions.
/// </summary>
public sealed class Fat32Volume
{
    private const uint EndOfChainMin = 0x0FFFFFF8;
    private const uint BadCluster = 0x0FFFFFF7;

    private readonly Stream _stream;
    private readonly object _lock = new();
    private readonly uint[] _fat;
    private readonly long _dataOffset;
    private readonly uint _rootCluster;
    private readonly uint _clusterCount;

    public int ClusterSize { get; }

    /// <summary>
    /// Cheap check that a sector is a plausible FAT32 boot sector. Used to test BIS keys:
    /// decrypting with the wrong key gives random bytes, which fail this check.
    /// </summary>
    public static bool LooksLikeFat32(ReadOnlySpan<byte> bs)
    {
        if (bs.Length < 512 || bs[510] != 0x55 || bs[511] != 0xAA) return false;
        int bytesPerSector = BinaryPrimitives.ReadUInt16LittleEndian(bs[0x0B..]);
        int sectorsPerCluster = bs[0x0D];
        int reserved = BinaryPrimitives.ReadUInt16LittleEndian(bs[0x0E..]);
        int numFats = bs[0x10];
        int rootEntries = BinaryPrimitives.ReadUInt16LittleEndian(bs[0x11..]);
        uint fatSize16 = BinaryPrimitives.ReadUInt16LittleEndian(bs[0x16..]);
        uint fatSize32 = BinaryPrimitives.ReadUInt32LittleEndian(bs[0x24..]);
        return bytesPerSector is 512 or 1024 or 2048 or 4096 &&
               sectorsPerCluster != 0 && (sectorsPerCluster & (sectorsPerCluster - 1)) == 0 &&
               numFats != 0 && reserved != 0 && rootEntries == 0 &&
               fatSize16 == 0 && fatSize32 != 0;
    }

    public Fat32Volume(Stream stream)
    {
        _stream = stream;
        var bs = new byte[512];
        ReadAt(0, bs);

        if (bs[510] != 0x55 || bs[511] != 0xAA)
            throw new InvalidDataException("No FAT boot sector found (bad signature). Wrong BIS keys?");

        int bytesPerSector = BinaryPrimitives.ReadUInt16LittleEndian(bs.AsSpan(0x0B));
        int sectorsPerCluster = bs[0x0D];
        int reserved = BinaryPrimitives.ReadUInt16LittleEndian(bs.AsSpan(0x0E));
        int numFats = bs[0x10];
        int rootEntries = BinaryPrimitives.ReadUInt16LittleEndian(bs.AsSpan(0x11));
        uint totalSectors16 = BinaryPrimitives.ReadUInt16LittleEndian(bs.AsSpan(0x13));
        uint fatSize16 = BinaryPrimitives.ReadUInt16LittleEndian(bs.AsSpan(0x16));
        uint totalSectors32 = BinaryPrimitives.ReadUInt32LittleEndian(bs.AsSpan(0x20));
        uint fatSize32 = BinaryPrimitives.ReadUInt32LittleEndian(bs.AsSpan(0x24));

        if (bytesPerSector is not (512 or 1024 or 2048 or 4096) ||
            sectorsPerCluster == 0 || (sectorsPerCluster & (sectorsPerCluster - 1)) != 0 ||
            numFats == 0 || reserved == 0)
            throw new InvalidDataException("Invalid FAT boot sector. Wrong BIS keys?");

        long fatSize = fatSize16 != 0 ? fatSize16 : fatSize32;
        long totalSectors = totalSectors16 != 0 ? totalSectors16 : totalSectors32;
        long rootDirSectors = (rootEntries * 32 + bytesPerSector - 1) / bytesPerSector;
        long dataSectors = totalSectors - (reserved + numFats * fatSize + rootDirSectors);
        long clusterCount = dataSectors / sectorsPerCluster;

        if (clusterCount < 65525 || rootEntries != 0)
            throw new NotSupportedException("Only FAT32 is supported.");

        ClusterSize = bytesPerSector * sectorsPerCluster;
        _clusterCount = (uint)clusterCount;
        _rootCluster = BinaryPrimitives.ReadUInt32LittleEndian(bs.AsSpan(0x2C));
        _dataOffset = (reserved + numFats * fatSize) * (long)bytesPerSector;

        // Load the first FAT into memory (a few MB at most for a Switch NAND).
        long fatBytes = Math.Min(((long)_clusterCount + 2) * 4, fatSize * bytesPerSector);
        var fatRaw = new byte[fatBytes];
        ReadAt((long)reserved * bytesPerSector, fatRaw);
        _fat = MemoryMarshal.Cast<byte, uint>(fatRaw).ToArray();
        if (!BitConverter.IsLittleEndian)
            for (int i = 0; i < _fat.Length; i++) _fat[i] = BinaryPrimitives.ReverseEndianness(_fat[i]);
    }

    internal void ReadAt(long offset, Span<byte> buffer)
    {
        lock (_lock)
        {
            _stream.Position = offset;
            _stream.ReadExactly(buffer);
        }
    }

    internal long ClusterOffset(uint cluster) => _dataOffset + (long)(cluster - 2) * ClusterSize;

    /// <summary>Follows a cluster chain.</summary>
    internal List<uint> GetChain(uint start, long maxClusters = long.MaxValue)
    {
        var chain = new List<uint>();
        if (start == 0) return chain;

        uint cluster = start;
        while (chain.Count < maxClusters)
        {
            if (cluster < 2 || cluster >= _clusterCount + 2 || cluster == BadCluster)
                throw new InvalidDataException($"Corrupt FAT chain (cluster 0x{cluster:X}).");
            chain.Add(cluster);
            if (chain.Count > _clusterCount) throw new InvalidDataException("FAT chain loop detected.");

            uint next = _fat[cluster] & 0x0FFFFFFF;
            if (next >= EndOfChainMin) break;
            cluster = next;
        }
        return chain;
    }

    public IReadOnlyList<FatEntry> ReadRoot() => ReadDirectory(_rootCluster);

    public IReadOnlyList<FatEntry> ReadDirectory(FatEntry dir)
    {
        if (!dir.IsDirectory) throw new ArgumentException($"{dir.Name} is not a directory.");
        return ReadDirectory(dir.FirstCluster == 0 ? _rootCluster : dir.FirstCluster);
    }

    private List<FatEntry> ReadDirectory(uint firstCluster)
    {
        var chain = GetChain(firstCluster);
        var data = new byte[chain.Count * ClusterSize];
        for (int i = 0; i < chain.Count; i++)
            ReadAt(ClusterOffset(chain[i]), data.AsSpan(i * ClusterSize, ClusterSize));
        return ParseDirectory(data);
    }

    internal static List<FatEntry> ParseDirectory(ReadOnlySpan<byte> data)
    {
        var entries = new List<FatEntry>();
        string?[]? lfnParts = null;
        byte lfnChecksum = 0;

        for (int pos = 0; pos + 32 <= data.Length; pos += 32)
        {
            var e = data.Slice(pos, 32);
            byte first = e[0];
            if (first == 0x00) break;           // end of directory
            if (first == 0xE5) { lfnParts = null; continue; } // deleted

            byte attr = e[11];
            if ((attr & 0x3F) == 0x0F)
            {
                // Long file name fragment.
                int ord = first & 0x1F;
                if ((first & 0x40) != 0)
                {
                    lfnParts = ord is >= 1 and <= 20 ? new string?[ord] : null;
                    lfnChecksum = e[13];
                }
                if (lfnParts == null || ord < 1 || ord > lfnParts.Length || e[13] != lfnChecksum)
                {
                    lfnParts = null;
                    continue;
                }
                lfnParts[ord - 1] = DecodeLfnFragment(e);
                continue;
            }

            if ((attr & 0x08) != 0) { lfnParts = null; continue; } // volume label

            string shortName = DecodeShortName(e);
            string name = shortName;
            if (lfnParts != null && lfnParts.All(p => p != null) && ShortNameChecksum(e[..11]) == lfnChecksum)
                name = string.Concat(lfnParts);
            lfnParts = null;

            if (name is "." or "..") continue;

            uint cluster = ((uint)BinaryPrimitives.ReadUInt16LittleEndian(e[0x14..]) << 16) |
                           BinaryPrimitives.ReadUInt16LittleEndian(e[0x1A..]);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(e[0x1C..]);
            bool isDir = (attr & 0x10) != 0;
            entries.Add(new FatEntry(name, isDir, attr, cluster, isDir ? 0 : size,
                DecodeTime(BinaryPrimitives.ReadUInt16LittleEndian(e[0x18..]), BinaryPrimitives.ReadUInt16LittleEndian(e[0x16..]))));
        }
        return entries;
    }

    private static string DecodeLfnFragment(ReadOnlySpan<byte> e)
    {
        Span<char> chars = stackalloc char[13];
        int n = 0;
        foreach (var (start, count) in new[] { (1, 5), (14, 6), (28, 2) })
        {
            for (int i = 0; i < count; i++)
            {
                char c = (char)BinaryPrimitives.ReadUInt16LittleEndian(e[(start + i * 2)..]);
                if (c == '\0' || c == '￿') return new string(chars[..n]);
                chars[n++] = c;
            }
        }
        return new string(chars[..n]);
    }

    private static string DecodeShortName(ReadOnlySpan<byte> e)
    {
        Span<byte> raw = stackalloc byte[11];
        e[..11].CopyTo(raw);
        if (raw[0] == 0x05) raw[0] = 0xE5;
        string baseName = Encoding.Latin1.GetString(raw[..8]).TrimEnd(' ');
        string ext = Encoding.Latin1.GetString(raw[8..11]).TrimEnd(' ');
        byte caseFlags = e[12];
        if ((caseFlags & 0x08) != 0) baseName = baseName.ToLowerInvariant();
        if ((caseFlags & 0x10) != 0) ext = ext.ToLowerInvariant();
        return ext.Length > 0 ? $"{baseName}.{ext}" : baseName;
    }

    internal static byte ShortNameChecksum(ReadOnlySpan<byte> name11)
    {
        byte sum = 0;
        foreach (byte b in name11) sum = (byte)(((sum & 1) << 7) + (sum >> 1) + b);
        return sum;
    }

    private static DateTime? DecodeTime(ushort date, ushort time)
    {
        if (date == 0) return null;
        int year = 1980 + (date >> 9), month = (date >> 5) & 0xF, day = date & 0x1F;
        int hour = time >> 11, minute = (time >> 5) & 0x3F, second = (time & 0x1F) * 2;
        if (month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month) || hour > 23 || minute > 59 || second > 59)
            return null;
        return new DateTime(year, month, day, hour, minute, second, DateTimeKind.Local);
    }

    /// <summary>Finds an entry by path ("/save/0000000000000001"), case-insensitively.</summary>
    public FatEntry? Find(string path)
    {
        var parts = path.Split('/', '\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;

        IReadOnlyList<FatEntry> current = ReadRoot();
        FatEntry? entry = null;
        for (int i = 0; i < parts.Length; i++)
        {
            entry = current.FirstOrDefault(x => string.Equals(x.Name, parts[i], StringComparison.OrdinalIgnoreCase));
            if (entry == null) return null;
            if (i < parts.Length - 1)
            {
                if (!entry.IsDirectory) return null;
                current = ReadDirectory(entry);
            }
        }
        return entry;
    }

    public IReadOnlyList<FatEntry> ListDirectory(string path)
    {
        if (path.Trim('/', '\\').Length == 0) return ReadRoot();
        var dir = Find(path);
        return dir is { IsDirectory: true } ? ReadDirectory(dir) : Array.Empty<FatEntry>();
    }

    /// <summary>Opens a file. Archive-bit directories (Horizon split files) are joined automatically.</summary>
    public Stream OpenFile(FatEntry entry)
    {
        if (!entry.IsDirectory) return new FatFileStream(this, entry);
        if (!entry.IsArchive) throw new IOException($"{entry.Name} is a directory.");

        var parts = ReadDirectory(entry)
            .Where(e => !e.IsDirectory && e.Name.Length == 2 && char.IsAsciiDigit(e.Name[0]) && char.IsAsciiDigit(e.Name[1]))
            .OrderBy(e => e.Name, StringComparer.Ordinal)
            .Select(e => (Stream)new FatFileStream(this, e))
            .ToList();
        if (parts.Count == 0) throw new IOException($"Split file {entry.Name} has no parts.");
        return new Emummc.ConcatStream(parts);
    }

    public Stream OpenFile(string path) =>
        OpenFile(Find(path) ?? throw new FileNotFoundException($"Not found on FAT volume: {path}"));
}

/// <summary>Read-only stream over a FAT file's cluster chain.</summary>
internal sealed class FatFileStream : Stream
{
    private readonly Fat32Volume _vol;
    private readonly List<uint> _clusters;
    private long _position;

    public FatFileStream(Fat32Volume vol, FatEntry entry)
    {
        _vol = vol;
        Length = entry.Size;
        long needed = (entry.Size + vol.ClusterSize - 1) / vol.ClusterSize;
        _clusters = needed == 0 ? new List<uint>() : vol.GetChain(entry.FirstCluster, needed);
        if (_clusters.Count < needed)
            throw new InvalidDataException($"FAT chain of {entry.Name} is shorter than its size.");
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
        int cs = _vol.ClusterSize;
        int total = 0;
        while (buffer.Length > 0 && _position < Length)
        {
            int ci = (int)(_position / cs);
            int inCluster = (int)(_position % cs);

            // Merge physically contiguous clusters into one read.
            long want = Math.Min(buffer.Length, Length - _position);
            int run = 1;
            while ((long)run * cs - inCluster < want && ci + run < _clusters.Count && _clusters[ci + run] == _clusters[ci] + run)
                run++;

            int n = (int)Math.Min(want, (long)run * cs - inCluster);
            _vol.ReadAt(_vol.ClusterOffset(_clusters[ci]) + inCluster, buffer[..n]);
            buffer = buffer[n..];
            _position += n;
            total += n;
        }
        return total;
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
