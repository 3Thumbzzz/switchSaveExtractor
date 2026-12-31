using LibHac.Common.Keys;

namespace SwitchSaveExtractor.Saves;

public static class KeyLoader
{
    /// <summary>Places prod.keys is commonly found, most likely first.</summary>
    public static IEnumerable<string> CandidatePaths(string? driveRoot)
    {
        if (driveRoot != null)
            yield return Path.Combine(driveRoot, "switch", "prod.keys");
        yield return Path.Combine(AppContext.BaseDirectory, "prod.keys");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".switch", "prod.keys");
    }

    public static string? FindKeys(string? driveRoot) => CandidatePaths(driveRoot).FirstOrDefault(File.Exists);

    public static KeySet Load(string prodKeysPath)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(prodKeysPath))!;
        string titleKeys = Path.Combine(dir, "title.keys");
        KeySet keys = ExternalKeyReader.ReadKeyFile(prodKeysPath, File.Exists(titleKeys) ? titleKeys : null, null, null, KeySet.Mode.Prod);
        return keys;
    }
}
