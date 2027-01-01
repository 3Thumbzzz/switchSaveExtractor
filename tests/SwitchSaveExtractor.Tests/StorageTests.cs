using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using LibHac.Common.Keys;
using LibHac.Fs;
using LibHac.Tools.FsSystem;
using SwitchSaveExtractor.Emummc;
using SwitchSaveExtractor.Nand;

namespace SwitchSaveExtractor.Tests;

internal static class Fixtures
{
    private static byte[]? _fat;

    /// <summary>FAT32 image made by pyfatfs (see tests/fixtures/make_fat32.py).</summary>
    public static byte[] Fat32Image()
    {
        if (_fat != null) return _fat;
        using var gz = new GZipStream(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "fixtures", "fat32.img.gz")), CompressionMode.Decompress);
        using var ms = new MemoryStream();
        gz.CopyTo(ms);
        return _fat = ms.ToArray();
    }

    public static readonly byte[] TestBisKey = Enumerable.Range(0, 32).Select(i => (byte)(i * 7 + 3)).ToArray();

    public static KeySet TestKeys()
    {
        var ks = new KeySet();
        TestBisKey.CopyTo(MemoryMarshal.AsBytes(ks.BisKeys.Slice(2, 1)));
        return ks;
    }

    /// <summary>Builds a GPP (GPT + SYSTEM + USER) with both partitions XTS-encrypted like a real NAND.</summary>
    public static byte[] BuildGpp()
    {
        byte[] fat = Fat32Image();
        const long firstLba = 0x800; // 1 MiB
        long partSectors = fat.Length / 512;
        long sysFirst = firstLba, sysLast = sysFirst + partSectors - 1;
        long userFirst = sysLast + 1, userLast = userFirst + partSectors - 1;
        long totalSectors = userLast + 1 + 34;

        var gpp = new byte[totalSectors * 512];
        var hdr = gpp.AsSpan(0x200, 0x5C);
        Encoding.ASCII.GetBytes("EFI PART").CopyTo(hdr);
        BinaryPrimitives.WriteUInt64LittleEndian(hdr[0x20..], (ulong)(totalSectors - 1)); // alternate LBA
        BinaryPrimitives.WriteUInt64LittleEndian(hdr[0x48..], 2);                         // entries LBA
        BinaryPrimitives.WriteUInt32LittleEndian(hdr[0x50..], 4);                         // count
        BinaryPrimitives.WriteUInt32LittleEndian(hdr[0x54..], 0x80);                      // entry size

        void Entry(int i, string name, long first, long last)
        {
            var e = gpp.AsSpan(0x400 + i * 0x80, 0x80);
            e[0] = 0xAB; // non-zero type GUID
            BinaryPrimitives.WriteUInt64LittleEndian(e[0x20..], (ulong)first);
            BinaryPrimitives.WriteUInt64LittleEndian(e[0x28..], (ulong)last);
            Encoding.Unicode.GetBytes(name).CopyTo(e[0x38..]);
        }
        Entry(0, "SYSTEM", sysFirst, sysLast);
        Entry(1, "USER", userFirst, userLast);

        foreach (long first in new[] { sysFirst, userFirst })
        {
            var region = new SubStorage(new MemoryStorage(gpp), first * 512, fat.Length);
            using var xts = new Aes128XtsStorage(region, TestBisKey, 0x4000, true, true);
            for (int off = 0; off < fat.Length; off += 0x4000) // XTS storage writes one sector at a time
                xts.Write(off, fat.AsSpan(off, 0x4000)).ThrowIfFailure();
        }

        // Sanity: the encrypted partition must not contain the plain boot sector.
        if (gpp.AsSpan((int)(userFirst * 512), 512).SequenceEqual(fat.AsSpan(0, 512)))
            throw new InvalidOperationException("Encryption did not happen.");
        return gpp;
    }
}

public class Fat32Tests
{
    private static Fat32Volume Open() => new(new MemoryStream(Fixtures.Fat32Image(), false));

    [Fact]
    public void Reads_long_and_short_names()
    {
        var root = Open().ReadRoot().Select(e => e.Name).ToList();
        Assert.Contains("save", root);
        Assert.Contains("Contents", root);
        Assert.Contains("SHORT.TXT", root);
        Assert.Contains("lower.txt", root);
        Assert.Contains("A very long file name with spaces.bin", root);
    }

    [Fact]
    public void Reads_file_contents()
    {
        var vol = Open();
        using var s = vol.OpenFile("/save/0000000000000001");
        var data = new byte[s.Length];
        s.ReadExactly(data);
        Assert.Equal(10240, data.Length);
        Assert.Equal(Enumerable.Repeat(Enumerable.Range(0, 256).Select(i => (byte)i), 40).SelectMany(x => x).ToArray(), data);

        using var s2 = vol.OpenFile("/A very long file name with spaces.bin");
        Assert.Equal(5000, s2.Length);
        var buf = new byte[5000];
        s2.ReadExactly(buf);
        Assert.All(buf, b => Assert.Equal((byte)'x', b));
    }

    [Fact]
    public void Random_access_reads()
    {
        var vol = Open();
        using var s = vol.OpenFile("/save/0000000000000001");
        s.Position = 1000;
        var buf = new byte[3];
        s.ReadExactly(buf);
        Assert.Equal(new byte[] { 1000 % 256, 1001 % 256, 1002 % 256 }, buf);
    }

    [Fact]
    public void Multi_cluster_directory()
    {
        var many = Open().ListDirectory("/many");
        Assert.Equal(150, many.Count);
        Assert.Contains(many, e => e.Name == "file_number_149_with_long_name.dat");
    }

    [Fact]
    public void Case_insensitive_lookup_and_missing()
    {
        var vol = Open();
        Assert.NotNull(vol.Find("/SAVE/8000000000000010"));
        Assert.Null(vol.Find("/save/nope"));
        Assert.Null(vol.Find("/nope/nope"));
    }

    [Fact]
    public void Split_file_directory_is_concatenated()
    {
        var vol = Open();
        var dir = vol.Find("/Contents/registered/000000A1/0123456789abcdef0123456789abcdef.nca")!;
        Assert.True(dir.IsDirectory);
        // pyfatfs does not set the archive bit Horizon uses, so set it here.
        using var s = vol.OpenFile(dir with { Attributes = (byte)(dir.Attributes | 0x20) });
        Assert.Equal(4000, s.Length);
        var buf = new byte[4000];
        s.ReadExactly(buf);
        Assert.True(buf.AsSpan(0, 3000).IndexOfAnyExcept((byte)'A') < 0);
        Assert.True(buf.AsSpan(3000).IndexOfAnyExcept((byte)'B') < 0);
    }

    [Fact]
    public void Lfn_checksum()
    {
        // "README  TXT" has a well-known checksum.
        Assert.Equal(0x73, Fat32Volume.ShortNameChecksum(Encoding.ASCII.GetBytes("README  TXT")));
    }
}

public class StreamTests
{
    [Fact]
    public void Concat_reads_across_boundaries()
    {
        var a = new MemoryStream(new byte[] { 1, 2, 3 });
        var empty = new MemoryStream(Array.Empty<byte>());
        var b = new MemoryStream(new byte[] { 4, 5 });
        var c = new MemoryStream(new byte[] { 6, 7, 8, 9 });
        using var s = new ConcatStream([a, empty, b, c]);
        Assert.Equal(9, s.Length);

        var all = new byte[9];
        s.ReadExactly(all);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 }, all);

        s.Position = 2;
        var mid = new byte[4];
        s.ReadExactly(mid);
        Assert.Equal(new byte[] { 3, 4, 5, 6 }, mid);

        s.Position = 9;
        Assert.Equal(0, s.Read(mid));
    }

    [Fact]
    public void Ini_parsing()
    {
        var file = EmummcLocator.ParseIni("[emummc]\nenabled=1\nsector=0x2\npath=emuMMC/RAW1\nid=0x0000\nnintendo_path=emuMMC/RAW1/Nintendo\n");
        Assert.True(file.Enabled);
        Assert.Equal(2, file.Sector);
        Assert.Equal("emuMMC/RAW1", file.Path);
        Assert.Equal("emuMMC/RAW1/Nintendo", file.NintendoPath);

        var fb = EmummcLocator.ParseIni("[emummc]\r\nenabled=1\r\nsector=0x0\r\npath=emuMMC/SD00\r\n");
        Assert.Equal(0, fb.Sector);
        Assert.Equal("emuMMC/SD00", fb.Path);
        Assert.Null(fb.NintendoPath);
    }
}

public class EmuNandTests
{
    [Fact]
    public void Decrypts_partitions_from_gpp()
    {
        using var nand = new EmuNand(new MemoryStream(Fixtures.BuildGpp(), false), Fixtures.TestKeys());
        Assert.Contains(nand.Partitions, p => p.Name == "USER");
        Assert.NotNull(nand.User.Find("/save/0000000000000001"));
        Assert.NotNull(nand.System.Find("/save/8000000000000010"));

        using var s = nand.User.OpenFile("/save/8000000000000010");
        var buf = new byte[s.Length];
        s.ReadExactly(buf);
        Assert.Equal("account", Encoding.ASCII.GetString(buf));
    }

    [Fact]
    public void Wrong_key_gives_clear_error()
    {
        var keys = new KeySet();
        Enumerable.Repeat((byte)0x55, 32).ToArray().CopyTo(MemoryMarshal.AsBytes(keys.BisKeys.Slice(2, 1)));
        var ex = Assert.Throws<BisKeyException>(() => new EmuNand(new MemoryStream(Fixtures.BuildGpp(), false), keys));
        Assert.False(ex.Missing);
        Assert.Contains("different console", ex.Message);
    }

    [Fact]
    public void Missing_key_gives_clear_error()
    {
        var ex = Assert.Throws<BisKeyException>(() => new EmuNand(new MemoryStream(Fixtures.BuildGpp(), false), new KeySet()));
        Assert.True(ex.Missing);
        Assert.Contains("bis_key_02", ex.Message);
    }

    [Fact]
    public void File_based_emummc_end_to_end()
    {
        string root = Path.Combine(Path.GetTempPath(), "sse-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            string emmc = Path.Combine(root, "emuMMC", "SD00", "eMMC");
            Directory.CreateDirectory(emmc);
            File.WriteAllText(Path.Combine(root, "emuMMC", "emummc.ini"), "[emummc]\nenabled=1\nsector=0x0\npath=emuMMC/SD00\nid=0x0000\nnintendo_path=emuMMC/SD00/Nintendo\n");

            // Split the GPP into uneven parts, like hekate's 00, 01, ... files.
            byte[] gpp = Fixtures.BuildGpp();
            int[] cuts = [0, 7_000_001, 50_000_000, gpp.Length];
            for (int i = 0; i < cuts.Length - 1; i++)
                File.WriteAllBytes(Path.Combine(emmc, i.ToString("D2")), gpp[cuts[i]..cuts[i + 1]]);

            var found = EmummcLocator.Find(root + "\\");
            var src = Assert.Single(found);
            Assert.Equal(EmummcKind.FileBased, src.Kind);
            Assert.True(src.IsActive);

            using var nand = new EmuNand(EmummcLocator.OpenGpp(src), Fixtures.TestKeys());
            Assert.Equal(150, nand.User.ListDirectory("/many").Count);
            using var s = nand.User.OpenFile("/A very long file name with spaces.bin");
            Assert.Equal(5000, s.Length);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
