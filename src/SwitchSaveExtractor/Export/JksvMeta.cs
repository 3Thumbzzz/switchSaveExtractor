using System.Buffers.Binary;
using SwitchSaveExtractor.Saves;

namespace SwitchSaveExtractor.Export;

/// <summary>
/// JKSV's ".nx_save_meta.bin" (fs::SaveMetaData, packed, little-endian). JKSV reads it on
/// restore and grows the target save if the backup came from a bigger one.
/// </summary>
public static class JksvMeta
{
    public const string FileName = ".nx_save_meta.bin";
    public const uint Magic = 0x56534B4A; // "JKSV"
    public const byte Revision = 0x01;
    public const int Size = 4 + 1 + 8 + 16 + 8 + 1 + 1 + 2 + 8 + 8 + 4 + 8 + 8 + 8 + 1; // 0x56

    public static byte[] Build(SaveExtraData x, byte spaceId)
    {
        var b = new byte[Size];
        var s = b.AsSpan();
        int o = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(s[o..], Magic); o += 4;
        s[o++] = Revision;
        BinaryPrimitives.WriteUInt64LittleEndian(s[o..], x.ProgramId); o += 8;
        x.UserId.AsSpan(0, 16).CopyTo(s[o..]); o += 16;
        BinaryPrimitives.WriteUInt64LittleEndian(s[o..], x.StaticSaveDataId); o += 8;
        s[o++] = (byte)x.Type;
        s[o++] = x.Rank;
        BinaryPrimitives.WriteUInt16LittleEndian(s[o..], x.Index); o += 2;
        BinaryPrimitives.WriteUInt64LittleEndian(s[o..], x.OwnerId); o += 8;
        BinaryPrimitives.WriteUInt64LittleEndian(s[o..], x.Timestamp); o += 8;
        BinaryPrimitives.WriteUInt32LittleEndian(s[o..], x.Flags); o += 4;
        BinaryPrimitives.WriteInt64LittleEndian(s[o..], x.DataSize); o += 8;
        BinaryPrimitives.WriteInt64LittleEndian(s[o..], x.JournalSize); o += 8;
        BinaryPrimitives.WriteUInt64LittleEndian(s[o..], x.CommitId); o += 8;
        s[o++] = spaceId;
        System.Diagnostics.Debug.Assert(o == Size);
        return b;
    }
}
