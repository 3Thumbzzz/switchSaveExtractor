using System.Runtime.InteropServices;
using LibHac.Common.Keys;
using LibHac.Fs;
using LibHac.Tools.FsSystem;

namespace SwitchSaveExtractor.Nand;

/// <summary>The keys can't decrypt this NAND: bis_key_02 is missing, or it belongs to a different console.</summary>
public sealed class BisKeyException(string message, bool missing, Exception? inner = null) : Exception(message, inner)
{
    public bool Missing { get; } = missing;
}

/// <summary>
/// An opened (emu)NAND: decrypts the SYSTEM and USER partitions with BIS key 2
/// and exposes them as read-only FAT32 volumes.
/// </summary>
public sealed class EmuNand : IDisposable
{
    private const int XtsSectorSize = 0x4000;

    private readonly Stream _gpp;
    private readonly IStorage _gppStorage;

    public Fat32Volume User { get; }
    public Fat32Volume System { get; }
    public IReadOnlyList<GptPartition> Partitions { get; }

    public EmuNand(Stream gpp, KeySet keys)
    {
        _gpp = gpp;
        Partitions = Gpt.Read(gpp);
        _gppStorage = gpp.AsStorage(true);

        // SYSTEM and USER both use BIS key 2.
        byte[] bisKey2 = GetBisKey2(keys)
            ?? throw new BisKeyException("bis_key_02 is missing from your keys file. Dump prod.keys with Lockpick_RCM.", true);

        User = OpenFat("USER", bisKey2);
        System = OpenFat("SYSTEM", bisKey2);
    }

    /// <summary>bis_key_02 (the SYSTEM/USER key), or null when the keys file doesn't have it.</summary>
    public static byte[]? GetBisKey2(KeySet keys)
    {
        byte[] key = MemoryMarshal.AsBytes(keys.BisKeys.Slice(2, 1)).ToArray();
        return key.AsSpan().IndexOfAnyExcept((byte)0) < 0 ? null : key;
    }

    /// <summary>
    /// True when <paramref name="bisKey2"/> decrypts the first sector of USER into a FAT32 boot sector,
    /// i.e. the key belongs to the console this NAND came from. Leaves <paramref name="gpp"/> open.
    /// </summary>
    public static bool KeyMatches(Stream gpp, IReadOnlyList<GptPartition> partitions, byte[] bisKey2)
    {
        var part = partitions.FirstOrDefault(p => p.Name == "USER")
                   ?? throw new InvalidDataException("Partition USER not found in the emuMMC GPT.");
        using var storage = gpp.AsStorage(true);
        var sub = new SubStorage(storage, part.Offset, Math.Min(part.Size, XtsSectorSize));
        using var xts = new Aes128XtsStorage(sub, bisKey2, XtsSectorSize, true, true);
        var sector = new byte[XtsSectorSize];
        xts.Read(0, sector).ThrowIfFailure();
        return Fat32Volume.LooksLikeFat32(sector);
    }

    private Fat32Volume OpenFat(string name, byte[] key)
    {
        var part = Partitions.FirstOrDefault(p => p.Name == name)
                   ?? throw new InvalidDataException($"Partition {name} not found in the emuMMC GPT.");

        var sub = new SubStorage(_gppStorage, part.Offset, part.Size);
        var xts = new Aes128XtsStorage(sub, key, XtsSectorSize, true, true);
        var stream = new BlockCacheStream(xts, part.Size, XtsSectorSize);
        try
        {
            return new Fat32Volume(stream);
        }
        catch (InvalidDataException ex)
        {
            throw new BisKeyException(
                $"Could not read the {name} partition: {ex.Message} " +
                "This usually means the keys are from a different console.", false, ex);
        }
    }

    public void Dispose()
    {
        _gppStorage.Dispose();
        _gpp.Dispose();
    }
}
