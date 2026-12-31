using System.Buffers.Binary;
using System.Text;

namespace SwitchSaveExtractor.Emummc;

public enum EmummcKind
{
    FileBased,
    PartitionBased,
    ImageFile,
}

/// <summary>One emuMMC (or NAND image) that can be opened.</summary>
public sealed record EmummcSource(
    EmummcKind Kind,
    string DisplayName,
    string? DriveRoot,      // e.g. "E:\"
    string? FolderPath,     // e.g. "E:\emuMMC\SD00" (null for an image file)
    long Sector,            // partition-based: start sector on the SD card
    string? NintendoRoot,   // folder that contains the "Nintendo" folder for this emuMMC
    string? ImagePath,      // ImageFile only
    bool IsActive)
{
    public override string ToString() => DisplayName;
}

/// <summary>Parsed SD:\emuMMC\emummc.ini.</summary>
public sealed record EmummcIni(bool Enabled, long Sector, string? Path, string? NintendoPath);

public static class EmummcLocator
{
    /// <summary>GPP offset candidates (in sectors) relative to the emuMMC partition start.
    /// hekate puts BOOT0 at +0, BOOT1 at +0x2000 and the GPP (GPT + partitions) at +0x4000.</summary>
    private static readonly long[] PartitionGppOffsets = [0x4000, 0, 0x2000];

    private const long BootPartitionsSize = 0x800000; // BOOT0 + BOOT1, for full eMMC images

    public static EmummcIni? ReadIni(string driveRoot)
    {
        string iniPath = System.IO.Path.Combine(driveRoot, "emuMMC", "emummc.ini");
        if (!File.Exists(iniPath)) return null;
        return ParseIni(File.ReadAllText(iniPath));
    }

    public static EmummcIni ParseIni(string text)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string section = "";
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#')) continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1].Trim();
                continue;
            }
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            if (section.Length > 0 && !section.Equals("emummc", StringComparison.OrdinalIgnoreCase)) continue;
            values[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }

        values.TryGetValue("enabled", out string? enabled);
        values.TryGetValue("sector", out string? sector);
        values.TryGetValue("path", out string? path);
        values.TryGetValue("nintendo_path", out string? nPath);
        return new EmummcIni(enabled != null && enabled != "0", ParseNumber(sector), NullIfEmpty(path), NullIfEmpty(nPath));
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    internal static long ParseNumber(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return 0;
        s = s.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return long.TryParse(s[2..], System.Globalization.NumberStyles.HexNumber, null, out long hex) ? hex : 0;
        return long.TryParse(s, out long dec) ? dec : 0;
    }

    /// <summary>Lists all emuMMC instances found on a drive. The one named in emummc.ini comes first.</summary>
    public static List<EmummcSource> Find(string driveRoot)
    {
        var result = new List<EmummcSource>();
        EmummcIni? ini = ReadIni(driveRoot);
        string emuDir = System.IO.Path.Combine(driveRoot, "emuMMC");

        string? activeFolder = ini?.Path is { } p
            ? System.IO.Path.GetFullPath(System.IO.Path.Combine(driveRoot, p.Replace('/', '\\').TrimStart('\\')))
            : null;

        if (Directory.Exists(emuDir))
        {
            foreach (string dir in Directory.EnumerateDirectories(emuDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                string name = System.IO.Path.GetFileName(dir);
                bool active = activeFolder != null && string.Equals(System.IO.Path.GetFullPath(dir).TrimEnd('\\'), activeFolder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
                string nintendoRoot = NintendoRootFor(driveRoot, dir, active ? ini : null);

                if (File.Exists(System.IO.Path.Combine(dir, "eMMC", "00")))
                {
                    result.Add(new EmummcSource(EmummcKind.FileBased, $"{name} (file-based){(active ? " [active]" : "")}",
                        driveRoot, dir, 0, nintendoRoot, null, active));
                }
                else if (File.Exists(System.IO.Path.Combine(dir, "raw_based")))
                {
                    byte[] raw = File.ReadAllBytes(System.IO.Path.Combine(dir, "raw_based"));
                    long sector = raw.Length >= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(raw) : 0;
                    if (active && ini!.Sector != 0) sector = ini.Sector;
                    if (sector != 0)
                        result.Add(new EmummcSource(EmummcKind.PartitionBased, $"{name} (partition, sector 0x{sector:X}){(active ? " [active]" : "")}",
                            driveRoot, dir, sector, nintendoRoot, null, active));
                }
            }
        }

        // emummc.ini points to a partition we did not find a folder marker for.
        if (ini is { Sector: > 0 } && !result.Any(r => r.Kind == EmummcKind.PartitionBased && r.Sector == ini.Sector))
        {
            string folder = activeFolder ?? emuDir;
            result.Add(new EmummcSource(EmummcKind.PartitionBased, $"emummc.ini partition (sector 0x{ini.Sector:X}) [active]",
                driveRoot, folder, ini.Sector, NintendoRootFor(driveRoot, folder, ini), null, true));
        }

        return result.OrderByDescending(r => r.IsActive).ToList();
    }

    private static string NintendoRootFor(string driveRoot, string emuFolder, EmummcIni? ini)
    {
        if (ini?.NintendoPath is { } np)
        {
            string full = System.IO.Path.Combine(driveRoot, np.Replace('/', '\\').TrimStart('\\'));
            if (Directory.Exists(full)) return System.IO.Path.GetDirectoryName(full.TrimEnd('\\'))!;
        }
        if (Directory.Exists(System.IO.Path.Combine(emuFolder, "Nintendo"))) return emuFolder;
        return driveRoot;
    }

    public static EmummcSource FromImage(string imagePath) =>
        new(EmummcKind.ImageFile, $"Image: {System.IO.Path.GetFileName(imagePath)}", null, null, 0, null, imagePath, true);

    /// <summary>Opens the GPP area (GPT + PRODINFO ... SYSTEM, USER) as a read-only stream.</summary>
    public static Stream OpenGpp(EmummcSource src)
    {
        switch (src.Kind)
        {
            case EmummcKind.FileBased:
            {
                string emmcDir = System.IO.Path.Combine(src.FolderPath!, "eMMC");
                var parts = new List<string>();
                for (int i = 0; i < 100; i++)
                {
                    string f = System.IO.Path.Combine(emmcDir, i.ToString("D2"));
                    if (!File.Exists(f)) break;
                    parts.Add(f);
                }
                if (parts.Count == 0) throw new FileNotFoundException($"No emuMMC parts found in {emmcDir}");
                var s = ConcatStream.OpenFiles(parts);
                if (!HasGpt(s, 0))
                {
                    s.Dispose();
                    throw new InvalidDataException("The emuMMC files do not start with a GPT. Is this really an emuMMC?");
                }
                return s;
            }
            case EmummcKind.PartitionBased:
            {
                char letter = char.ToUpperInvariant(src.DriveRoot![0]);
                int driveNo = Native.GetPhysicalDriveNumber(letter);
                var handle = Native.OpenPhysicalDrive(driveNo, out long diskLength);
                try
                {
                    var whole = new RawDiskStream(handle, 0, diskLength);
                    foreach (long rel in PartitionGppOffsets)
                    {
                        long gppOffset = (src.Sector + rel) * 512;
                        if (gppOffset + 0x400 > diskLength) continue;
                        if (!HasGpt(whole, gppOffset)) continue;

                        long length = GptLength(whole, gppOffset) ?? (diskLength - gppOffset);
                        length = Math.Min(length, diskLength - gppOffset);
                        return new RawDiskStream(handle, gppOffset, length);
                    }
                    throw new InvalidDataException($"No emuMMC GPT found near sector 0x{src.Sector:X} on PhysicalDrive{driveNo}.");
                }
                catch
                {
                    handle.Dispose();
                    throw;
                }
            }
            case EmummcKind.ImageFile:
            {
                var fs = new FileStream(src.ImagePath!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.RandomAccess);
                foreach (long off in new[] { 0L, BootPartitionsSize })
                {
                    if (off + 0x400 <= fs.Length && HasGpt(fs, off))
                    {
                        if (off == 0) return fs;
                        return new ConcatStream([new OffsetStream(fs, off, fs.Length - off)]);
                    }
                }
                fs.Dispose();
                throw new InvalidDataException("No GPT found in the image (expected a rawnand.bin / eMMC dump).");
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(src));
        }
    }

    internal static bool HasGpt(Stream s, long gppOffset)
    {
        var buf = new byte[8];
        s.Position = gppOffset + 0x200;
        if (s.ReadAtLeast(buf, 8, throwOnEndOfStream: false) < 8) return false;
        return Encoding.ASCII.GetString(buf) == "EFI PART";
    }

    private static long? GptLength(Stream s, long gppOffset)
    {
        var hdr = new byte[0x5C];
        s.Position = gppOffset + 0x200;
        s.ReadExactly(hdr);
        ulong alternateLba = BinaryPrimitives.ReadUInt64LittleEndian(hdr.AsSpan(0x20));
        if (alternateLba == 0) return null;
        return ((long)alternateLba + 1) * 512;
    }
}

/// <summary>Read-only window onto part of another stream.</summary>
public sealed class OffsetStream(Stream baseStream, long offset, long length) : Stream
{
    private long _position;
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => length;
    public override long Position { get => _position; set => _position = value; }

    public override int Read(byte[] buffer, int off, int count) => Read(buffer.AsSpan(off, count));

    public override int Read(Span<byte> buffer)
    {
        if (_position >= length) return 0;
        int n = (int)Math.Min(buffer.Length, length - _position);
        baseStream.Position = offset + _position;
        int read = baseStream.Read(buffer[..n]);
        _position += read;
        return read;
    }

    public override long Seek(long o, SeekOrigin origin)
    {
        _position = origin switch
        {
            SeekOrigin.Begin => o,
            SeekOrigin.Current => _position + o,
            _ => length + o
        };
        return _position;
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int off, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) baseStream.Dispose();
        base.Dispose(disposing);
    }
}
