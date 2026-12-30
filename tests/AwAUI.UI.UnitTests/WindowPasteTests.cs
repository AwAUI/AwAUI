using AwAUI.Headless;
using AwAUI.Platform;

namespace AwAUI.UI.UnitTests;

public sealed class WindowPasteTests
{
    [Fact]
    public async Task Native_paste_uses_event_files_and_bubbles_before_default_insertion()
    {
        ClipboardEvent? pasted = null;
        using var host = PlatformIntegrationSupport.CreateHost(new Div
        {
            OnPaste = e =>
            {
                pasted = e;
                e.PreventDefault();
            },
            Children = [new Div { Id = "zone", TabIndex = 0 }],
        });
        var target = host.Root.RootElement.ById("zone");
        host.Root.FocusManager.Focus(target);
        var file = new HeadlessStorageFile("photo.png", new byte[] { 1, 2, 3 });
        Assert.True(((IWindowClipboardEvents)host).OnPaste("caption", [file]));
        Assert.NotNull(pasted);
        Assert.Same(target, pasted.Target);
        Assert.Equal("caption", pasted.Text);
        Assert.Same(file, Assert.Single(await pasted.GetFilesAsync()));
    }

    [Fact]
    public void Unhandled_native_paste_leaves_text_insertion_to_the_platform()
    {
        using var host = PlatformIntegrationSupport.CreateHost(new Input { Id = "editor" });
        host.Root.FocusManager.Focus(host.Root.RootElement.ById("editor"));
        Assert.False(((IWindowClipboardEvents)host).OnPaste("text", []));
    }
}
