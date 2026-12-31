using System.Text;
using LibHac.Common.Keys;
using SwitchSaveExtractor.Nand;

namespace SwitchSaveExtractor.Saves;

/// <summary>Reads data the tool needs from emuMMC system saves.</summary>
public static class SystemSaves
{
    private const string AccountSaveId = "8000000000000010";
    private const string SdSeedSaveId = "8000000000000043";

    /// <summary>Reads user profiles (UID hex → nickname) from the account save.</summary>
    public static Dictionary<string, string> ReadProfiles(EmuNand nand, KeySet keys)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var file = nand.System.Find($"/save/{AccountSaveId}");
        if (file == null) return result;

        using var save = SaveFs.Open(nand.System, file, keys);
        byte[] data = SaveFs.ReadAllBytes(save, "/su/avators/profiles.dat");
        foreach (var (uid, nick) in ParseProfiles(data))
            result[SaveExtraData.UserIdString(uid)] = nick;
        return result;
    }

    /// <summary>
    /// profiles.dat: 0x10-byte header, then up to 8 entries of 0xC8 bytes:
    /// +0x00 UID, +0x10 ProfileBase { UID, u64 timestamp, char nickname[0x20] }, +0x48 UserData (0x80).
    /// </summary>
    internal static IEnumerable<(byte[] Uid, string Nickname)> ParseProfiles(byte[] data)
    {
        const int headerSize = 0x10, entrySize = 0xC8;
        for (int off = headerSize; off + entrySize <= data.Length; off += entrySize)
        {
            var e = data.AsSpan(off, entrySize);
            var uid = e[..0x10];
            if (uid.IndexOfAnyExcept((byte)0) < 0) continue;
            var nickRaw = e.Slice(0x28, 0x20);
            int end = nickRaw.IndexOf((byte)0);
            string nick = Encoding.UTF8.GetString(end < 0 ? nickRaw : nickRaw[..end]);
            yield return (uid.ToArray(), nick);
        }
    }

    /// <summary>
    /// Reads the SD seed from the emuMMC's own system save 8000000000000043 (/private: 0x10 key-check + 0x10 seed).
    /// Returns null if it is not available.
    /// </summary>
    public static byte[]? ReadSdSeed(EmuNand nand, KeySet keys, string? nintendoRoot, Action<string> log)
    {
        var file = nand.System.Find($"/save/{SdSeedSaveId}");
        if (file == null) return null;

        using var save = SaveFs.Open(nand.System, file, keys);
        byte[] priv = SaveFs.ReadAllBytes(save, "/private");
        if (priv.Length < 0x20) return null;

        if (nintendoRoot != null)
        {
            string sdPrivate = Path.Combine(nintendoRoot, "Nintendo", "Contents", "private");
            if (File.Exists(sdPrivate))
            {
                byte[] check = File.ReadAllBytes(sdPrivate);
                if (check.Length >= 0x10 && !check.AsSpan(0, 0x10).SequenceEqual(priv.AsSpan(0, 0x10)))
                    log("  note: SD card key-check does not match this emuMMC; SD-installed game names may be missing.");
            }
        }
        return priv.AsSpan(0x10, 0x10).ToArray();
    }
}
