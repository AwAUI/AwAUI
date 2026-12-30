namespace AwAUI.UI.UnitTests;

public class SnapshotReadbackTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Transparent_snapshot_preserves_premultiplied_color_on_every_row(int scale)
    {
        var (host, _, _) = ScrollSupport.Create(new Div
        {
            Id = "card",
            Style = "position:absolute;left:0;top:0;width:17px;height:11px;background-color:rgba(255,128,0,0.5)",
        }, css: ":root { background-color: transparent; }");
        using var ownedHost = host;
        host.ClearColor = Color.Transparent;
        var card = host.Root.RootElement.ById("card");
        using var subtree = host.CaptureSubtreeSnapshot(card, scale);
        using var region = host.CaptureElementSnapshot(card, scale);
        using var window = host.CaptureSnapshot(scale);
        Assert.NotNull(subtree);
        Assert.NotNull(region);
        Assert.NotNull(window);
        Assert.Equal(17 * scale, subtree.Width);
        Assert.Equal(11 * scale, subtree.Height);
        foreach (var (name, bitmap) in new[] { ("subtree", subtree), ("region", region), ("window", window) })
        {
            for (int row = 0; row < subtree.Height; ++row)
            {
                var pixel = bitmap.GetPixel(subtree.Width - 1, row);
                Assert.True(pixel.A is >= 0.49f and <= 0.51f, $"{name} row {row} half alpha: {pixel}");
                Assert.InRange(pixel.R, 0.99f, 1f);
                Assert.InRange(pixel.G, 0.49f, 0.51f);
                Assert.Equal(0f, pixel.B);
            }
        }
    }
}
