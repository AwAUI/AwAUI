using AwAUI.iOS;

namespace AwAUI.Mobile.UnitTests;

public sealed class IosDropFileTests
{
    [Fact]
    public async Task A_provider_file_can_be_read_independently_after_its_temporary_url_expires()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, [1, 2, 3]);
            var file = IosDropFile.Capture(path, "../sample", "png", "image/png");
            File.Delete(path);
            Assert.Equal("sample.png", file.Name);
            Assert.Equal("image/png", file.ContentType);
            Assert.Empty(file.Path);
            Assert.Equal(3, await file.GetSizeAsync());
            using var a = await file.OpenReadAsync();
            Assert.Equal(1, a.ReadByte());
            using var b = await file.OpenReadAsync();
            Assert.Equal(1, b.ReadByte());
            Assert.Equal(2, a.ReadByte());
            a.Dispose();
            Assert.Throws<ObjectDisposedException>(() => a.ReadByte());
            b.Seek(-1, SeekOrigin.End);
            Assert.Equal(3, b.ReadByte());
        }
        finally { File.Delete(path); }
    }
}
