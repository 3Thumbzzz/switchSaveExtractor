using System.Buffers.Binary;
using SwitchSaveExtractor.Nand;

namespace SwitchSaveExtractor.Saves;

/// <summary>Matches FsSaveDataType / LibHac.Fs.SaveDataType.</summary>
public enum SaveType : byte
{
    System = 0,
    Account = 1,
    Bcat = 2,
    Device = 3,
    Temporary = 4,
    Cache = 5,
    SystemBcat = 6,
}

/// <summary>Save data "extra data" (FsSaveDataExtraData, 0x200 bytes) stored in every save's header.</summary>
public sealed record SaveExtraData(
    ulong ProgramId,
    byte[] UserId,          // 16 raw bytes (AccountUid as two little-endian u64)
    ulong StaticSaveDataId,
    SaveType Type,
    byte Rank,
    ushort Index,
    ulong OwnerId,
    ulong Timestamp,
    uint Flags,
    long DataSize,
    long JournalSize,
    ulong CommitId)
{
    public const int Size = 0x200;

    public static SaveExtraData Parse(ReadOnlySpan<byte> d)
    {
        if (d.Length < 0x70) throw new ArgumentException("Extra data is too short.");
        return new SaveExtraData(
            ProgramId: BinaryPrimitives.ReadUInt64LittleEndian(d),
            UserId: d.Slice(0x08, 0x10).ToArray(),
            StaticSaveDataId: BinaryPrimitives.ReadUInt64LittleEndian(d[0x18..]),
            Type: (SaveType)d[0x20],
            Rank: d[0x21],
            Index: BinaryPrimitives.ReadUInt16LittleEndian(d[0x22..]),
            OwnerId: BinaryPrimitives.ReadUInt64LittleEndian(d[0x40..]),
            Timestamp: BinaryPrimitives.ReadUInt64LittleEndian(d[0x48..]),
            Flags: BinaryPrimitives.ReadUInt32LittleEndian(d[0x50..]),
            DataSize: BinaryPrimitives.ReadInt64LittleEndian(d[0x58..]),
            JournalSize: BinaryPrimitives.ReadInt64LittleEndian(d[0x60..]),
            CommitId: BinaryPrimitives.ReadUInt64LittleEndian(d[0x68..]));
    }

    public bool HasUser => UserId.AsSpan().IndexOfAnyExcept((byte)0) >= 0;

    /// <summary>The application ID JKSV files this save under (system saves use their save ID).</summary>
    public ulong TitleFolderId => Type is SaveType.System or SaveType.SystemBcat ? StaticSaveDataId : ProgramId;

    public static string UserIdString(byte[] uid) =>
        $"{BinaryPrimitives.ReadUInt64LittleEndian(uid):X16}{BinaryPrimitives.ReadUInt64LittleEndian(uid.AsSpan(8)):X16}";
}

/// <summary>A save file found on the NAND.</summary>
public sealed class SaveEntry
{
    public required string Partition { get; init; }   // "USER" or "SYSTEM"
    public required FatEntry File { get; init; }
    public required SaveExtraData Extra { get; init; }

    public string SaveId => File.Name;

    public string? GameName { get; set; }      // display name (null = unknown)
    public string? UserName { get; set; }      // nickname for account saves

    /// <summary>FsSaveDataSpaceId: 0 = System, 1 = User.</summary>
    public byte SpaceId => Partition == "SYSTEM" ? (byte)0 : (byte)1;

    public string TypeName => Extra.Type switch
    {
        SaveType.Account => "Account",
        SaveType.Device => "Device",
        SaveType.Bcat => "BCAT",
        SaveType.Cache => "Cache",
        SaveType.Temporary => "Temporary",
        SaveType.System => "System",
        SaveType.SystemBcat => "System BCAT",
        _ => $"Type {(int)Extra.Type}"
    };

    public string UserDisplay => Extra.Type switch
    {
        SaveType.Account => UserName ?? SaveExtraData.UserIdString(Extra.UserId),
        SaveType.Device => "Device",
        SaveType.Bcat => "BCAT",
        SaveType.Cache => "Cache",
        _ => Extra.HasUser ? UserName ?? SaveExtraData.UserIdString(Extra.UserId) : "System"
    };

    public string GameDisplay => GameName ?? $"{Extra.TitleFolderId:X16}";
}
