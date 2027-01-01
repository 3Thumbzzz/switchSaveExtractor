using SwitchSaveExtractor.Nand;
using SwitchSaveExtractor.Saves;

namespace SwitchSaveExtractor.Tests;

public sealed class TempDir : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "sse-test-" + Guid.NewGuid().ToString("N"));

    public TempDir() => Directory.CreateDirectory(Root);

    public string Write(string relative, string content)
    {
        string path = Path.Combine(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose() => Directory.Delete(Root, true);
}

public class KeyTests
{
    private static string KeysFile(byte[] bisKey2) => $"bis_key_02 = {Convert.ToHexString(bisKey2)}\n";

    [Fact]
    public void Fat32_boot_sector_check()
    {
        byte[] fat = Fixtures.Fat32Image();
        Assert.True(Fat32Volume.LooksLikeFat32(fat.AsSpan(0, 512)));
        Assert.False(Fat32Volume.LooksLikeFat32(new byte[512]));

        var random = new byte[512];
        new Random(1234).NextBytes(random);
        Assert.False(Fat32Volume.LooksLikeFat32(random));

        byte[] badSig = fat[..512];
        badSig[511] = 0;
        Assert.False(Fat32Volume.LooksLikeFat32(badSig));
    }

    [Theory]
    [InlineData("prod.keys", true)]
    [InlineData("PROD.KEYS", true)]
    [InlineData("old_switch.keys", true)]
    [InlineData("keys.txt", true)]
    [InlineData("title.keys", false)]
    [InlineData("prod.txt", false)]
    [InlineData("readme.md", false)]
    public void Keys_file_names(string name, bool expected) => Assert.Equal(expected, KeyLoader.IsKeysFileName(name));

    [Fact]
    public void Candidate_search_stays_on_sd_and_skips_big_folders()
    {
        using var sd = new TempDir();
        string lockpick = sd.Write(@"switch\prod.keys", "x");
        string backup = sd.Write(@"backup\old\prod.keys", "x");
        string root = sd.Write("mine.keys", "x");
        sd.Write(@"switch\title.keys", "x");
        sd.Write(@"Nintendo\Contents\prod.keys", "x");
        sd.Write(@"emuMMC\SD00\prod.keys", "x");
        sd.Write(@"a\b\c\d\e\prod.keys", "x"); // deeper than MaxDepth
        sd.Write(@"empty\prod.keys", "");

        var found = KeyLoader.CandidatePaths(sd.Root + "\\");
        Assert.Equal([lockpick, root, backup], found);
    }

    [Fact]
    public void Finds_the_matching_keys_file()
    {
        using var sd = new TempDir();
        string wrong = sd.Write("wrong.keys", KeysFile(Enumerable.Repeat((byte)0x55, 32).ToArray()));
        string right = sd.Write(@"backup\prod.keys", KeysFile(Fixtures.TestBisKey));
        string noBis = sd.Write("other.keys", "header_key = " + new string('1', 64) + "\n");

        using var gpp = new MemoryStream(Fixtures.BuildGpp(), false);
        var results = KeyLoader.CheckAll(gpp, [wrong, right, noBis]);

        Assert.Equal(KeyStatus.NoMatch, results[0].Status);
        Assert.Equal(KeyStatus.Match, results[1].Status);
        Assert.Equal(KeyStatus.NoBisKey, results[2].Status);
        Assert.True(gpp.CanRead); // stream left open for the caller
    }

    [Fact]
    public void Finds_existing_backups()
    {
        using var sd = new TempDir();
        sd.Write(@"JKSV\Game A\Player - 2026-01-01_10-00-00\save.dat", "x");
        sd.Write(@"JKSV\Game B\Player - 2026-01-02_10-00-00\save.dat", "x");
        sd.Write(@"JKSV\_TRASH_\junk\save.dat", "x");
        Directory.CreateDirectory(Path.Combine(sd.Root, "JKSV", "Empty Game"));
        sd.Write(@"JKSV\config.json", "{}");
        sd.Write(@"switch\Checkpoint\saves\0x0100000000010000 Game C\2026-01-01\save.dat", "x");

        var found = ExistingBackups.Find(sd.Root + "\\");
        Assert.Equal(2, found.Count);
        Assert.Equal(("JKSV", 2), (found[0].Tool, found[0].Games));
        Assert.Equal(("Checkpoint", 1), (found[1].Tool, found[1].Games));
        Assert.Empty(ExistingBackups.Find(Path.Combine(sd.Root, "nope")));
    }
}
