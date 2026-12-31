using LibHac.Common;
using LibHac.Common.Keys;
using LibHac.Fs;
using LibHac.Fs.Fsa;
using LibHac.Tools.FsSystem;
using LibHac.Tools.FsSystem.Save;
using SwitchSaveExtractor.Nand;

namespace SwitchSaveExtractor.Saves;

/// <summary>Helpers for opening Switch save files and reading files inside them.</summary>
public static class SaveFs
{
    public static SaveDataFileSystem Open(Fat32Volume vol, FatEntry file, KeySet keys)
    {
        var stream = vol.OpenFile(file);
        try
        {
            IStorage storage = stream.AsStorage(false);
            return new SaveDataFileSystem(keys, storage, IntegrityCheckLevel.None, false);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    public static SaveExtraData ReadExtraData(Fat32Volume vol, FatEntry file, KeySet keys)
    {
        using var stream = vol.OpenFile(file);
        using IStorage storage = stream.AsStorage(true);
        var header = new Header(storage, keys);
        var buf = new byte[SaveExtraData.Size];
        header.ExtraDataStorage.Read(0, buf).ThrowIfFailure();
        return SaveExtraData.Parse(buf);
    }

    public static byte[] ReadAllBytes(IFileSystem fs, string path)
    {
        using var file = new UniqueRef<IFile>();
        fs.OpenFile(ref file.Ref, path.ToU8Span(), OpenMode.Read).ThrowIfFailure();
        file.Get.GetSize(out long size).ThrowIfFailure();
        var buf = new byte[size];
        file.Get.Read(out long read, 0, buf).ThrowIfFailure();
        return read == size ? buf : buf[..(int)read];
    }

    public static void CopyFileTo(IFileSystem fs, string path, Stream destination)
    {
        using var file = new UniqueRef<IFile>();
        fs.OpenFile(ref file.Ref, path.ToU8Span(), OpenMode.Read).ThrowIfFailure();
        file.Get.GetSize(out long size).ThrowIfFailure();

        var buf = new byte[Math.Min(size, 1024 * 1024)];
        long offset = 0;
        while (offset < size)
        {
            int toRead = (int)Math.Min(buf.Length, size - offset);
            file.Get.Read(out long read, offset, buf.AsSpan(0, toRead)).ThrowIfFailure();
            if (read <= 0) throw new IOException($"Unexpected end of file reading {path}");
            destination.Write(buf, 0, (int)read);
            offset += read;
        }
    }
}
