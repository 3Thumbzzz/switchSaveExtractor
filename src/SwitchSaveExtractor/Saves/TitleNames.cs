using System.Text;
using LibHac.Common;
using LibHac.Common.Keys;
using LibHac.Fs.Fsa;
using LibHac.FsSystem;
using LibHac.Tools.Fs;
using LibHac.Tools.FsSystem;
using LibHac.Tools.FsSystem.NcaUtils;
using SwitchSaveExtractor.Nand;

namespace SwitchSaveExtractor.Saves;

/// <summary>Game names per application ID, taken from installed control NCAs (NACP).</summary>
public sealed class TitleNames
{
    public static readonly string[] Languages =
    [
        "American English", "British English", "Japanese", "French", "German", "Latin American Spanish",
        "Spanish", "Italian", "Dutch", "Canadian French", "Portuguese", "Russian", "Korean",
        "Traditional Chinese", "Simplified Chinese", "Brazilian Portuguese"
    ];

    private readonly Dictionary<ulong, (string[] Names, bool FromPatch)> _names = new();

    public int Count => _names.Count;

    /// <summary>Adds the 16 language names for a title. Update (patch) data wins, like the console's ns service.</summary>
    public void Add(ulong titleId, string[] names, bool fromPatch)
    {
        if (names.All(string.IsNullOrEmpty)) return;
        ulong appId = titleId & ~0x800UL;
        if (_names.TryGetValue(appId, out var existing) && existing.FromPatch && !fromPatch) return;
        _names[appId] = (names, fromPatch);
    }

    /// <summary>Name in the given language, or the first non-empty one (same as libnx nacpGetLanguageEntry).</summary>
    public string? Get(ulong appId, int language)
    {
        if (!_names.TryGetValue(appId, out var e)) return null;
        if (language >= 0 && language < e.Names.Length && !string.IsNullOrEmpty(e.Names[language])) return e.Names[language];
        return e.Names.FirstOrDefault(n => !string.IsNullOrEmpty(n));
    }

    public static string[] ParseNacp(ReadOnlySpan<byte> nacp)
    {
        var names = new string[16];
        for (int i = 0; i < 16; i++)
        {
            if ((i + 1) * 0x300 > nacp.Length) { names[i] = ""; continue; }
            names[i] = ReadUtf8(nacp.Slice(i * 0x300, 0x200));
        }
        return names;
    }

    private static string ReadUtf8(ReadOnlySpan<byte> s)
    {
        int end = s.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? s : s[..end]).Trim();
    }

    /// <summary>Scans {SYSTEM,USER}:/Contents/registered for control NCAs.</summary>
    public void ScanNand(Fat32Volume vol, KeySet keys, Action<string> log)
    {
        var registered = vol.Find("/Contents/registered");
        if (registered is not { IsDirectory: true }) return;

        const long maxControlNcaSize = 64L * 1024 * 1024; // control NCAs are small
        foreach (var entry in EnumerateNcas(vol, registered))
        {
            if (!entry.IsDirectory && entry.Size > maxControlNcaSize) continue;
            try
            {
                using var stream = vol.OpenFile(entry);
                if (stream.Length > maxControlNcaSize) continue;
                var nca = new Nca(keys, stream.AsStorage(true));
                if (nca.Header.ContentType != NcaContentType.Control) continue;
                AddFromControlNca(nca);
            }
            catch (Exception ex)
            {
                log($"  skipped {entry.Name}: {ex.Message}");
            }
        }
    }

    private static IEnumerable<FatEntry> EnumerateNcas(Fat32Volume vol, FatEntry dir, int depth = 0)
    {
        foreach (var e in vol.ReadDirectory(dir))
        {
            bool isNca = e.Name.EndsWith(".nca", StringComparison.OrdinalIgnoreCase);
            if (isNca && (!e.IsDirectory || e.IsArchive)) yield return e;
            else if (e.IsDirectory && depth < 2)
                foreach (var child in EnumerateNcas(vol, e, depth + 1)) yield return child;
        }
    }

    private void AddFromControlNca(Nca nca)
    {
        IFileSystem romfs = nca.OpenFileSystem(NcaSectionType.Data, IntegrityCheckLevel.None);
        byte[] nacp = SaveFs.ReadAllBytes(romfs, "/control.nacp");
        ulong tid = nca.Header.TitleId;
        Add(tid, ParseNacp(nacp), (tid & 0x800) != 0);
    }

    /// <summary>Scans SD:/Nintendo/Contents (games installed to the SD card). Needs the SD seed.</summary>
    public void ScanSdCard(string nintendoRoot, KeySet keys, Action<string> log)
    {
        if (!Directory.Exists(Path.Combine(nintendoRoot, "Nintendo", "Contents"))) return;

        var local = new LocalFileSystem(nintendoRoot);
        using var fsRef = new UniqueRef<IAttributeFileSystem>(local);
        SwitchFs sw = SwitchFs.OpenSdCard(keys, ref fsRef.Ref);

        foreach (Title t in sw.Titles.Values)
        {
            if (t.ControlNca == null) continue;
            try
            {
                var names = new string[16];
                for (int i = 0; i < 16; i++) names[i] = t.Control.Value.Title[i].NameString.ToString().Trim();
                Add(t.Id, names, (t.Id & 0x800) != 0);
            }
            catch (Exception ex)
            {
                log($"  skipped SD title {t.Id:X16}: {ex.Message}");
            }
        }
    }
}
