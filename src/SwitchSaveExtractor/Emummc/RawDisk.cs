using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SwitchSaveExtractor.Emummc;

/// <summary>
/// Read-only access to a physical disk (\\.\PhysicalDriveN). Handles the
/// sector alignment Windows requires for raw disk reads.
/// </summary>
public sealed class RawDiskStream : Stream
{
    private const int SectorSize = 512;
    private const int ChunkSize = 1024 * 1024; // aligned read granularity

    private readonly SafeFileHandle _handle;
    private readonly long _baseOffset;
    private readonly object _lock = new();
    private readonly byte[] _chunk = new byte[ChunkSize];
    private long _chunkStart = -1;
    private int _chunkValid;
    private long _position;

    /// <param name="handle">Handle opened with GENERIC_READ.</param>
    /// <param name="baseOffset">Absolute byte offset on the disk where this stream starts (must be sector aligned).</param>
    /// <param name="length">Length of the exposed region.</param>
    public RawDiskStream(SafeFileHandle handle, long baseOffset, long length)
    {
        if (baseOffset % SectorSize != 0) throw new ArgumentException("Base offset must be sector aligned.");
        _handle = handle;
        _baseOffset = baseOffset;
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
        lock (_lock)
        {
            int total = 0;
            while (buffer.Length > 0 && _position < Length)
            {
                long abs = _baseOffset + _position;
                long chunkStart = abs - (abs % ChunkSize);
                if (chunkStart != _chunkStart) LoadChunk(chunkStart);

                int inChunk = (int)(abs - chunkStart);
                if (inChunk >= _chunkValid) break; // end of device
                int n = (int)Math.Min(Math.Min(buffer.Length, _chunkValid - inChunk), Length - _position);
                _chunk.AsSpan(inChunk, n).CopyTo(buffer);
                buffer = buffer[n..];
                _position += n;
                total += n;
            }
            return total;
        }
    }

    private void LoadChunk(long chunkStart)
    {
        _chunkStart = -1;
        _chunkValid = Native.ReadAt(_handle, chunkStart, _chunk);
        _chunkStart = chunkStart;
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
        if (disposing) _handle.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>Win32 helpers for raw disk access.</summary>
public static class Native
{
    private const uint GENERIC_READ = 0x80000000;
    private const uint FILE_SHARE_READ = 0x1;
    private const uint FILE_SHARE_WRITE = 0x2;
    private const uint OPEN_EXISTING = 3;
    private const uint IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x002D1080;
    private const uint IOCTL_DISK_GET_LENGTH_INFO = 0x0007405C;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, IntPtr inBuf, uint inSize,
        out StorageDeviceNumber outBuf, uint outSize, out uint returned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, IntPtr inBuf, uint inSize,
        out long outBuf, uint outSize, out uint returned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFilePointerEx(SafeFileHandle file, long distance, out long newPos, uint method);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern unsafe bool ReadFile(SafeFileHandle file, byte* buffer, int toRead, out int read, IntPtr overlapped);

    [StructLayout(LayoutKind.Sequential)]
    private struct StorageDeviceNumber
    {
        public uint DeviceType;
        public uint DeviceNumber;
        public uint PartitionNumber;
    }

    /// <summary>Returns the PhysicalDrive number that holds the given volume (e.g. "E").</summary>
    public static int GetPhysicalDriveNumber(char driveLetter)
    {
        // Zero access rights is enough for this IOCTL and does not need admin.
        using var vol = CreateFile($@"\\.\{driveLetter}:", 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (vol.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), $"Cannot open volume {driveLetter}:");
        if (!DeviceIoControl(vol, IOCTL_STORAGE_GET_DEVICE_NUMBER, IntPtr.Zero, 0, out StorageDeviceNumber num,
                (uint)Marshal.SizeOf<StorageDeviceNumber>(), out _, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "IOCTL_STORAGE_GET_DEVICE_NUMBER failed");
        return (int)num.DeviceNumber;
    }

    /// <summary>Opens a physical drive read-only. Throws UnauthorizedAccessException without admin rights.</summary>
    public static SafeFileHandle OpenPhysicalDrive(int number, out long diskLength)
    {
        string path = $@"\\.\PhysicalDrive{number}";
        var h = CreateFile(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            if (err == 5) throw new UnauthorizedAccessException($"Access to {path} was denied. Administrator rights are required for partition-based emuMMC.");
            throw new Win32Exception(err, $"Cannot open {path}");
        }
        if (!DeviceIoControl(h, IOCTL_DISK_GET_LENGTH_INFO, IntPtr.Zero, 0, out diskLength, 8, out _, IntPtr.Zero))
        {
            int err = Marshal.GetLastWin32Error();
            h.Dispose();
            throw new Win32Exception(err, "IOCTL_DISK_GET_LENGTH_INFO failed");
        }
        return h;
    }

    /// <summary>Reads at an aligned offset; returns bytes read (may be short at end of disk).</summary>
    public static unsafe int ReadAt(SafeFileHandle h, long offset, byte[] buffer)
    {
        if (!SetFilePointerEx(h, offset, out _, 0))
            throw new IOException("Seek failed", new Win32Exception(Marshal.GetLastWin32Error()));
        fixed (byte* p = buffer)
        {
            if (!ReadFile(h, p, buffer.Length, out int read, IntPtr.Zero))
            {
                int err = Marshal.GetLastWin32Error();
                // ERROR_SECTOR_NOT_FOUND / ERROR_INVALID_PARAMETER at the end of the disk: retry with one sector.
                if ((err == 27 || err == 87) && buffer.Length > 512)
                {
                    var small = new byte[512];
                    int got = ReadAt(h, offset, small);
                    small.AsSpan(0, got).CopyTo(buffer);
                    return got;
                }
                throw new IOException($"Disk read failed at 0x{offset:X}", new Win32Exception(err));
            }
            return read;
        }
    }

    public static bool IsAdministrator()
    {
        using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
        return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }
}
