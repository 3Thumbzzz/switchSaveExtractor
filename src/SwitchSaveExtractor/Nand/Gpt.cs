using System.Buffers.Binary;
using System.Text;

namespace SwitchSaveExtractor.Nand;

public sealed record GptPartition(string Name, long FirstLba, long LastLba)
{
    public long Offset => FirstLba * 512;
    public long Size => (LastLba - FirstLba + 1) * 512;
}

public static class Gpt
{
    public static List<GptPartition> Read(Stream gpp)
    {
        var header = new byte[0x5C];
        gpp.Position = 0x200;
        gpp.ReadExactly(header);
        if (Encoding.ASCII.GetString(header, 0, 8) != "EFI PART")
            throw new InvalidDataException("GPT header not found.");

        long entriesLba = (long)BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(0x48));
        int count = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0x50));
        int entrySize = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0x54));
        if (count is <= 0 or > 256 || entrySize is < 0x80 or > 0x1000)
            throw new InvalidDataException("GPT header is corrupt.");

        var table = new byte[count * entrySize];
        gpp.Position = entriesLba * 512;
        gpp.ReadExactly(table);

        var list = new List<GptPartition>();
        for (int i = 0; i < count; i++)
        {
            var e = table.AsSpan(i * entrySize, entrySize);
            if (e[..16].IndexOfAnyExcept((byte)0) < 0) continue; // unused entry
            long first = (long)BinaryPrimitives.ReadUInt64LittleEndian(e[0x20..]);
            long last = (long)BinaryPrimitives.ReadUInt64LittleEndian(e[0x28..]);
            string name = Encoding.Unicode.GetString(e.Slice(0x38, 72)).TrimEnd('\0');
            list.Add(new GptPartition(name, first, last));
        }
        return list;
    }
}
