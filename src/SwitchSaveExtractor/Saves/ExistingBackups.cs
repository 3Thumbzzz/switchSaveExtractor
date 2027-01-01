namespace SwitchSaveExtractor.Saves;

/// <summary>A folder of save backups already on the SD card. These are decrypted, so they need no keys.</summary>
public sealed record BackupFolder(string Tool, string Path, int Games);

public static class ExistingBackups
{
    public static List<BackupFolder> Find(string driveRoot)
    {
        var list = new List<BackupFolder>();
        Add(list, "JKSV", Path.Combine(driveRoot, "JKSV"));
        Add(list, "Checkpoint", Path.Combine(driveRoot, "switch", "Checkpoint", "saves"));
        return list;
    }

    private static void Add(List<BackupFolder> list, string tool, string dir)
    {
        if (!Directory.Exists(dir)) return;
        try
        {
            // One folder per game. Skip JKSV's own "_TRASH_"-style folders and empty ones.
            int games = Directory.EnumerateDirectories(dir)
                .Count(d => !Path.GetFileName(d).StartsWith('_') && Directory.EnumerateFileSystemEntries(d).Any());
            if (games > 0) list.Add(new BackupFolder(tool, dir, games));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // unreadable: ignore
        }
    }
}
