using LibHac.Common.Keys;
using SwitchSaveExtractor.Nand;

namespace SwitchSaveExtractor.Saves;

public enum KeyStatus
{
    /// <summary>bis_key_02 decrypts this emuMMC.</summary>
    Match,
    /// <summary>Has bis_key_02, but from a different console.</summary>
    NoMatch,
    /// <summary>Readable, but has no bis_key_02.</summary>
    NoBisKey,
    /// <summary>Could not be read as a keys file.</summary>
    Unreadable,
}

public sealed record KeyCheck(string Path, KeyStatus Status, string? Error = null)
{
    public string StatusText => Status switch
    {
        KeyStatus.Match => "matches this console",
        KeyStatus.NoMatch => "from a different console",
        KeyStatus.NoBisKey => "no bis_key_02 in it",
        _ => "unreadable" + (Error != null ? $" ({Error})" : ""),
    };
}

public static class KeyLoader
{
    /// <summary>How deep below the SD card root to look for keys files.</summary>
    public const int MaxDepth = 4;

    private const long MaxKeysFileSize = 256 * 1024;

    /// <summary>Big folders that never hold a keys file; skipped to keep the search quick.</summary>
    private static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "Nintendo", "Emutendo", "emuMMC", "JKSV", "System Volume Information", "$RECYCLE.BIN",
    };

    /// <summary>File names that may hold a console's BIS keys (Lockpick_RCM writes prod.keys).</summary>
    public static bool IsKeysFileName(string name)
    {
        if (name.Equals("keys.txt", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("keys.dat", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("prod.keys.txt", StringComparison.OrdinalIgnoreCase))
            return true;
        // title.keys only holds title keys, never BIS keys.
        return name.EndsWith(".keys", StringComparison.OrdinalIgnoreCase) &&
               !name.StartsWith("title", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Every possible keys file on the SD card, most likely first (SD:\switch\prod.keys, then shallowest).
    /// Only the SD card is searched; files elsewhere must be picked by hand.
    /// </summary>
    public static List<string> CandidatePaths(string driveRoot)
    {
        var found = new List<(string Path, int Depth)>();
        Walk(driveRoot, 0, found);

        string preferred = Path.GetFullPath(Path.Combine(driveRoot, "switch", "prod.keys"));
        return found
            .OrderByDescending(f => string.Equals(Path.GetFullPath(f.Path), preferred, StringComparison.OrdinalIgnoreCase))
            .ThenBy(f => f.Depth)
            .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .Select(f => f.Path)
            .ToList();
    }

    private static void Walk(string dir, int depth, List<(string, int)> found)
    {
        try
        {
            foreach (string f in Directory.EnumerateFiles(dir))
            {
                if (!IsKeysFileName(Path.GetFileName(f))) continue;
                try
                {
                    if (new FileInfo(f).Length is > 0 and <= MaxKeysFileSize) found.Add((f, depth));
                }
                catch (IOException) { }
            }

            if (depth >= MaxDepth) return;
            foreach (string sub in Directory.EnumerateDirectories(dir))
            {
                if (SkipDirs.Contains(Path.GetFileName(sub))) continue;
                Walk(sub, depth + 1, found);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // unreadable folder: skip it
        }
    }

    public static KeySet Load(string prodKeysPath) => Load(prodKeysPath, true);

    private static KeySet Load(string prodKeysPath, bool withTitleKeys)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(prodKeysPath))!;
        string titleKeys = Path.Combine(dir, "title.keys");
        return ExternalKeyReader.ReadKeyFile(prodKeysPath, withTitleKeys && File.Exists(titleKeys) ? titleKeys : null, null, null, KeySet.Mode.Prod);
    }

    /// <summary>Tests each keys file against the emuMMC. <paramref name="gpp"/> is left open.</summary>
    public static List<KeyCheck> CheckAll(Stream gpp, IEnumerable<string> candidates)
    {
        var partitions = Gpt.Read(gpp);
        var results = new List<KeyCheck>();
        foreach (string path in candidates)
        {
            byte[]? key;
            try
            {
                key = EmuNand.GetBisKey2(Load(path, false));
            }
            catch (Exception ex)
            {
                results.Add(new KeyCheck(path, KeyStatus.Unreadable, ex.Message));
                continue;
            }

            if (key == null) results.Add(new KeyCheck(path, KeyStatus.NoBisKey));
            else results.Add(new KeyCheck(path, EmuNand.KeyMatches(gpp, partitions, key) ? KeyStatus.Match : KeyStatus.NoMatch));
        }
        return results;
    }
}
