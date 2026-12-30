using System.Text;
using AwAUI.Win32;

namespace AwAUI.Platform.UnitTests;

public sealed class Win32VirtualFileTests
{
    static byte[] Group(params (string Name, uint Size)[] items)
    {
        var bytes = new byte[4 + items.Length * 592];
        BitConverter.GetBytes(items.Length).CopyTo(bytes, 0);
        for (int i = 0; i < items.Length; i++)
        {
            int start = 4 + 592 * i;
            bytes[start] = 0x40;
            BitConverter.GetBytes(items[i].Size).CopyTo(bytes, start + 68);
            Encoding.Unicode.GetBytes(items[i].Name).CopyTo(bytes, start + 72);
        }
        return bytes;
    }

    [Fact]
    public async Task Virtual_attachments_keep_original_indices_and_have_independent_readers()
    {
        var data = Group(("../file", 20), ("附件.pdf", 3), ("zero", 0), ("big", uint.MaxValue), ("bad", 6));
        var calls = new List<int>();
        var files = Win32VirtualFiles.Read(data, (index, size, limit) =>
        {
            calls.Add(index);
            return [8, 9, 10];
        });
        Assert.Equal(new[] { 1, 4 }, calls);
        Assert.Equal(new[] { "附件.pdf", "zero" }, files.Select(f => f.Name));
        Assert.Equal(0, await files[1].GetSizeAsync());
        using var first = await files[0].OpenReadAsync();
        using var second = await files[0].OpenReadAsync();
        Assert.Equal(8, first.ReadByte());
        Assert.Equal(8, second.ReadByte());
        Assert.False(first.CanWrite);
    }

    [Fact]
    public void Invalid_attachment_names_are_skipped_before_requesting_contents()
    {
        var data = Group(("aux.txt", 1), ("report:stream", 1), ("bad?.png", 1),
            ("com9", 1), ("lpt².dat", 1), ("file. ", 1), ("a\nb", 1), ("valid.pdf", 1));
        var file = Assert.Single(Win32VirtualFiles.Read(data, (index, _, _) =>
        {
            Assert.Equal(7, index);
            return [1];
        }));
        Assert.Equal("valid.pdf", file.Name);
    }

    [Fact]
    public void Incomplete_records_directories_and_unterminated_names_cannot_request_contents()
    {
        var data = Group(("folder", 4), (new string('x', 260), 3));
        data[4] |= 4;
        data[4 + 36] = 16;
        Assert.Empty(Win32VirtualFiles.Read(data, (_, _, _) => throw new InvalidOperationException()));
        Assert.Empty(Win32VirtualFiles.Read(data[..^1], (_, _, _) => throw new InvalidOperationException()));
    }
}
