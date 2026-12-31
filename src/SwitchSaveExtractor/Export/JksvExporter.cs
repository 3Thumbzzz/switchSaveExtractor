using LibHac.Common.Keys;
using LibHac.Fs;
using LibHac.Tools.FsSystem;
using SwitchSaveExtractor.Nand;
using SwitchSaveExtractor.Saves;

namespace SwitchSaveExtractor.Export;

public sealed record ExportResult(SaveEntry Save, string? Folder, int Files, long Bytes, string? Error);

/// <summary>Writes saves as JKSV backups: [out]\JKSV\[Title]\[User] - [date]\...</summary>
public static class JksvExporter
{
    public static string TargetFolder(string outputRoot, SaveEntry save, DateTime time)
    {
        string title = MakeWindowsSafe(JksvNaming.TitleFolder(save.GameName, save.Extra.TitleFolderId));
        string user = save.Extra.Type switch
        {
            SaveType.Account => JksvNaming.NicknameFolder(save.UserName, SaveExtraData.UserIdString(save.Extra.UserId)),
            SaveType.Device => "Device",
            SaveType.Bcat => "BCAT",
            SaveType.Cache => "Cache",
            _ => "System",
        };
        string backup = MakeWindowsSafe(JksvNaming.BackupFolder(user, time));

        string dir = Path.Combine(outputRoot, "JKSV", title, backup);
        // Never overwrite an existing backup.
        for (int n = 2; Directory.Exists(dir); n++)
            dir = Path.Combine(outputRoot, "JKSV", title, $"{backup} ({n})");
        return dir;
    }

    /// <summary>JKSV can emit a few characters Windows does not allow (e.g. from “curly quotes”).</summary>
    private static string MakeWindowsSafe(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string s = new(name.Where(c => !invalid.Contains(c)).ToArray());
        return s.Length == 0 ? "_" : s;
    }

    public static ExportResult Export(EmuNand nand, KeySet keys, SaveEntry save, string outputRoot, DateTime time, Action<string> log)
    {
        string dir = TargetFolder(outputRoot, save, time);
        Fat32Volume vol = save.Partition == "SYSTEM" ? nand.System : nand.User;
        int files = 0;
        long bytes = 0;

        try
        {
            using var fs = SaveFs.Open(vol, save.File, keys);
            Directory.CreateDirectory(dir);

            foreach (var entry in fs.EnumerateEntries("/", "*", SearchOptions.RecurseSubdirectories))
            {
                string rel = entry.FullPath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
                string target = Path.GetFullPath(Path.Combine(dir, rel));
                if (!target.StartsWith(Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Unsafe path in save: {entry.FullPath}");

                if (entry.Type == DirectoryEntryType.Directory)
                {
                    Directory.CreateDirectory(target);
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using (var outFile = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
                    SaveFs.CopyFileTo(fs, entry.FullPath, outFile);
                files++;
                bytes += entry.Size;
            }

            File.WriteAllBytes(Path.Combine(dir, JksvMeta.FileName), JksvMeta.Build(save.Extra, save.SpaceId));
            return new ExportResult(save, dir, files, bytes, null);
        }
        catch (Exception ex)
        {
            log($"  failed: {ex.Message}");
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
            catch
            {
                // leave the partial folder; error already reported
            }
            return new ExportResult(save, null, files, bytes, ex.Message);
        }
    }
}
