using System.Buffers.Binary;
using SwitchSaveExtractor.Export;
using SwitchSaveExtractor.Saves;

namespace SwitchSaveExtractor.Tests;

public class JksvNamingTests
{
    [Theory]
    [InlineData("The Legend of Zelda: Tears of the Kingdom", "The Legend of Zelda Tears of the Kingdom")]
    [InlineData("Pokémon™ Scarlet", "Pokemon Scarlet")]
    [InlineData("Super Mario Bros.™ Wonder", "Super Mario Bros. Wonder")]
    [InlineData("Mario Kart™ 8 Deluxe", "Mario Kart 8 Deluxe")]
    [InlineData("Xenoblade Chronicles™ 3", "Xenoblade Chronicles 3")]
    [InlineData("A/B\\C<D>E:F\"G|H?I*J,K", "ABCDEFGHIJK")]
    [InlineData("Ends with dots...", "Ends with dots")]
    [InlineData("Trailing space  ", "Trailing space")]
    [InlineData("Œuvre — Straße", "OEuvre - Strasse")]
    [InlineData("Final Fantasy Ⅸ", "Final Fantasy IX")]
    public void Sanitize_matches_jksv(string input, string expected) =>
        Assert.Equal(expected, JksvNaming.Sanitize(input, JksvNaming.TitlePathSize));

    [Theory]
    [InlineData("ゼルダの伝説")]
    [InlineData("Game 中文")]
    public void Non_ascii_falls_back(string input) => Assert.Null(JksvNaming.Sanitize(input, JksvNaming.TitlePathSize));

    [Fact]
    public void Title_folder_uses_id_when_unsanitizable()
    {
        Assert.Equal("0100F2C0115B6000", JksvNaming.TitleFolder("ゼルダの伝説", 0x0100F2C0115B6000));
        Assert.Equal("0100F2C0115B6000", JksvNaming.TitleFolder(null, 0x0100F2C0115B6000));
    }

    [Fact]
    public void Too_long_name_falls_back()
    {
        Assert.Null(JksvNaming.Sanitize(new string('a', 0x20), JksvNaming.NicknamePathSize));
        Assert.Equal(new string('a', 0x1F), JksvNaming.Sanitize(new string('a', 0x1F), JksvNaming.NicknamePathSize));
    }

    [Fact]
    public void Backup_folder_format()
    {
        Assert.Equal("Player - 2026-12-31_18-05-09", JksvNaming.BackupFolder("Player", new DateTime(2026, 12, 31, 18, 5, 9)));
    }
}

public class JksvMetaTests
{
    [Fact]
    public void Layout_matches_packed_struct()
    {
        var uid = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
        var extra = new SaveExtraData(
            ProgramId: 0x0100F2C0115B6000, UserId: uid, StaticSaveDataId: 0x1122, Type: SaveType.Account,
            Rank: 1, Index: 0x0203, OwnerId: 0x0100F2C0115B6000, Timestamp: 0x5555, Flags: 0x42,
            DataSize: 0x10000000, JournalSize: 0x2000000, CommitId: 0x99);

        byte[] b = JksvMeta.Build(extra, 1);

        Assert.Equal(0x56, b.Length);
        Assert.Equal(0x56534B4Au, BinaryPrimitives.ReadUInt32LittleEndian(b));
        Assert.Equal("JKSV", System.Text.Encoding.ASCII.GetString(b, 0, 4));
        Assert.Equal(1, b[4]);
        Assert.Equal(0x0100F2C0115B6000ul, BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(5)));
        Assert.Equal(uid, b.AsSpan(13, 16).ToArray());
        Assert.Equal(0x1122ul, BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(29)));
        Assert.Equal((byte)SaveType.Account, b[37]);
        Assert.Equal(1, b[38]);
        Assert.Equal(0x0203, BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(39)));
        Assert.Equal(0x0100F2C0115B6000ul, BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(41)));
        Assert.Equal(0x5555ul, BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(49)));
        Assert.Equal(0x42u, BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(57)));
        Assert.Equal(0x10000000L, BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(61)));
        Assert.Equal(0x2000000L, BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(69)));
        Assert.Equal(0x99ul, BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(77)));
        Assert.Equal(1, b[85]);
    }

    [Fact]
    public void Extra_data_parses_fs_layout()
    {
        var raw = new byte[0x200];
        BinaryPrimitives.WriteUInt64LittleEndian(raw, 0x01006F8002326000);
        raw[0x08] = 0xAA; raw[0x17] = 0xBB;
        raw[0x20] = (byte)SaveType.Device;
        BinaryPrimitives.WriteUInt64LittleEndian(raw.AsSpan(0x40), 0x01006F8002326000);
        BinaryPrimitives.WriteInt64LittleEndian(raw.AsSpan(0x58), 0x400000);
        BinaryPrimitives.WriteInt64LittleEndian(raw.AsSpan(0x60), 0x100000);
        BinaryPrimitives.WriteUInt64LittleEndian(raw.AsSpan(0x68), 7);

        var x = SaveExtraData.Parse(raw);
        Assert.Equal(0x01006F8002326000ul, x.ProgramId);
        Assert.Equal(SaveType.Device, x.Type);
        Assert.Equal(0xAA, x.UserId[0]);
        Assert.Equal(0xBB, x.UserId[15]);
        Assert.Equal(0x400000, x.DataSize);
        Assert.Equal(0x100000, x.JournalSize);
        Assert.Equal(7ul, x.CommitId);
        Assert.Equal(0x01006F8002326000ul, x.TitleFolderId);
    }

    [Fact]
    public void User_id_string_matches_jksv_format()
    {
        var uid = new byte[16];
        BinaryPrimitives.WriteUInt64LittleEndian(uid, 0x0123456789ABCDEF);
        BinaryPrimitives.WriteUInt64LittleEndian(uid.AsSpan(8), 0xFEDCBA9876543210);
        Assert.Equal("0123456789ABCDEFFEDCBA9876543210", SaveExtraData.UserIdString(uid));
    }

    [Fact]
    public void Profiles_dat_parsing()
    {
        var data = new byte[0x10 + 8 * 0xC8];
        int e = 0x10 + 0xC8; // second slot used, first empty
        data[e] = 0x11;
        System.Text.Encoding.UTF8.GetBytes("Jamie").CopyTo(data, e + 0x28);

        var list = SystemSaves.ParseProfiles(data).ToList();
        Assert.Single(list);
        Assert.Equal("Jamie", list[0].Nickname);
        Assert.Equal(0x11, list[0].Uid[0]);
    }
}
