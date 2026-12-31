using System.Runtime.InteropServices;
using LibHac.Common.Keys;
using LibHac.Fs;
using LibHac.Tools.FsSystem;

namespace SwitchSaveExtractor.Nand;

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
        byte[] bisKey2 = MemoryMarshal.AsBytes(keys.BisKeys.Slice(2, 1)).ToArray();
        if (bisKey2.AsSpan().IndexOfAnyExcept((byte)0) < 0)
            throw new InvalidOperationException("bis_key_02 is missing from your keys file. Dump prod.keys with Lockpick_RCM.");

        User = OpenFat("USER", bisKey2);
        System = OpenFat("SYSTEM", bisKey2);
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
            throw new InvalidDataException(
                $"Could not read the {name} partition: {ex.Message} " +
                "This usually means the keys are from a different console.", ex);
        }
    }

    public void Dispose()
    {
        _gppStorage.Dispose();
        _gpp.Dispose();
    }
}
