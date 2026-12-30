using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using AwAUI.Platform;

namespace AwAUI.Win32;

// FILEGROUPDESCRIPTORW is a count followed by fixed-size FILEDESCRIPTORW records.
// Index is the original FORMATETC.lindex, including entries that we skip.
internal static class Win32VirtualFiles
{
    internal const int RecordSize = 592;
    const uint FileSize = 0x40, Attributes = 0x04, Directory = 0x10;

    static bool IsFileName(string name)
    {
        if (name.Length == 0 || name[^1] is ' ' or '.') return false;
        foreach (char c in name)
            if (c < ' ' || c is '<' or '>' or '"' or '/' or '\\' or ':' or '|' or '?' or '*') return false;
        int dot = name.IndexOf('.');
        var stem = (dot < 0 ? name.AsSpan() : name.AsSpan(0, dot)).TrimEnd(' ');
        if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase) || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase))
            return false;
        return !(stem.Length == 4 && stem[3] is (>= '1' and <= '9') or '¹' or '²' or '³'
            && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)));
    }

    internal static IReadOnlyList<StorageFile> Read(byte[] descriptors, Func<int, long, int, byte[]?> readContents)
    {
        var files = new List<StorageFile>();
        if (descriptors.Length < 4) return files;
        uint count = BitConverter.ToUInt32(descriptors, 0);
        if (count > 4096 || count > (descriptors.Length - 4) / RecordSize) return files;
        int remaining = Clipboard.MaxDataLength;
        for (int i = 0; i < count; i++)
        {
            int offset = 4 + i * RecordSize;
            uint flags = BitConverter.ToUInt32(descriptors, offset);
            if ((flags & Attributes) != 0 && (BitConverter.ToUInt32(descriptors, offset + 36) & Directory) != 0) continue;
            int length = 0;
            while (length < 260 && BitConverter.ToUInt16(descriptors, offset + 72 + length * 2) != 0) length++;
            if (length is 0 or 260) continue;
            var name = Encoding.Unicode.GetString(descriptors, offset + 72, length * 2);
            if (!IsFileName(name)) continue;
            long size = -1;
            if ((flags & FileSize) != 0)
            {
                if (BitConverter.ToUInt32(descriptors, offset + 64) != 0) continue;
                size = BitConverter.ToUInt32(descriptors, offset + 68);
                if (size > remaining) continue;
            }
            var bytes = size == 0 ? Array.Empty<byte>() : readContents(i, size, remaining);
            if (bytes is null || bytes.Length > remaining || (size >= 0 && bytes.Length != size)) continue;
            remaining -= bytes.Length;
            files.Add(new VirtualStorageFile(name, () => Task.FromResult<Stream>(
                new MemoryStream(bytes, writable: false)), bytes.Length));
        }
        return files;
    }
}
