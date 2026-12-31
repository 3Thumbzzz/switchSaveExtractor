using LibHac.Common.Keys;
using SwitchSaveExtractor.Nand;

namespace SwitchSaveExtractor.Saves;

public sealed class ScanResult
{
    public required List<SaveEntry> Saves { get; init; }
    public required TitleNames Names { get; init; }
    public required Dictionary<string, string> Profiles { get; init; }
}

public static class SaveScanner
{
    public static ScanResult Scan(EmuNand nand, KeySet keys, string? nintendoRoot, Action<string> log, IProgress<int>? progress = null)
    {
        // 1. Users
        Dictionary<string, string> profiles = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            profiles = SystemSaves.ReadProfiles(nand, keys);
            log($"Found {profiles.Count} user profile(s): {string.Join(", ", profiles.Values)}");
        }
        catch (Exception ex)
        {
            log($"Could not read user profiles: {ex.Message}");
        }

        // 2. Saves
        var saves = new List<SaveEntry>();
        foreach (var (partName, vol) in new[] { ("USER", nand.User), ("SYSTEM", nand.System) })
        {
            var files = vol.ListDirectory("/save")
                .Where(e => !e.IsDirectory && e.Name.Length == 16 && e.Name.All(Uri.IsHexDigit))
                .ToList();
            log($"{partName}: {files.Count} save file(s)");

            for (int i = 0; i < files.Count; i++)
            {
                var f = files[i];
                try
                {
                    var extra = SaveFs.ReadExtraData(vol, f, keys);
                    var entry = new SaveEntry { Partition = partName, File = f, Extra = extra };
                    if (extra.HasUser && profiles.TryGetValue(SaveExtraData.UserIdString(extra.UserId), out string? nick))
                        entry.UserName = nick;
                    saves.Add(entry);
                }
                catch (Exception ex)
                {
                    log($"  {partName}:/save/{f.Name}: cannot read header ({ex.Message})");
                }
                progress?.Report(saves.Count);
            }
        }

        // 3. Game names
        var names = new TitleNames();
        foreach (var (partName, vol) in new[] { ("USER", nand.User), ("SYSTEM", nand.System) })
        {
            try
            {
                names.ScanNand(vol, keys, log);
            }
            catch (Exception ex)
            {
                log($"Could not scan {partName} contents: {ex.Message}");
            }
        }
        log($"Game names from NAND: {names.Count}");

        if (nintendoRoot != null && Directory.Exists(Path.Combine(nintendoRoot, "Nintendo", "Contents")))
        {
            byte[]? seed = null;
            try
            {
                seed = SystemSaves.ReadSdSeed(nand, keys, nintendoRoot, log);
            }
            catch (Exception ex)
            {
                log($"Could not read the SD seed from the emuMMC ({ex.Message}); trying sd_seed from the keys file.");
            }

            bool keysHaveSeed = System.Runtime.InteropServices.MemoryMarshal
                .AsBytes(System.Runtime.InteropServices.MemoryMarshal.CreateReadOnlySpan(ref keys.SdCardEncryptionSeed, 1))
                .IndexOfAnyExcept((byte)0) >= 0;
            if (seed != null) keys.SetSdSeed(seed);

            if (seed == null && !keysHaveSeed)
            {
                log("No SD seed available; names of games installed on the SD card will be missing.");
            }
            else try
            {
                keys.DeriveSdCardKeys();
                int before = names.Count;
                names.ScanSdCard(nintendoRoot, keys, log);
                log($"Game names from SD card: {names.Count - before}");
            }
            catch (Exception ex)
            {
                log($"Could not scan SD card contents: {ex.Message}");
            }
        }

        return new ScanResult { Saves = saves, Names = names, Profiles = profiles };
    }
}
