using System.Reflection;
using System.Runtime.InteropServices;
using AwAUI.Graphics;

namespace AwAUI.Wayland.UnitTests;

public class WaylandContractTests
{
    [Fact]
    public void Initial_frame_does_not_require_a_frame_callback_and_retries_until_presented()
    {
        var frame = new WaylandInitialFrame();
        frame.MarkPresented(); // startup before ack cannot map the window
        Assert.False(frame.TryQueue());
        frame.Configure();
        Assert.True(frame.TryQueue());
        frame.Configure();
        Assert.False(frame.TryQueue());
        Assert.True(frame.TryBegin());
        Assert.False(frame.TryQueue());
        frame.EndAttempt(); // no drawable buffer
        frame.Retry(100);
        Assert.False(frame.TryQueue());
        Assert.Equal(16, frame.PollTimeout(100, -1));
        Assert.Equal(3, frame.PollTimeout(100, 3));
        Assert.False(frame.TakeRetry(115));
        Assert.True(frame.TakeRetry(116));
        Assert.True(frame.TryQueue());
        Assert.True(frame.TryBegin());
        frame.MarkPresented();
        frame.EndAttempt();
        frame.Configure();
        Assert.False(frame.TryQueue());
        Assert.True(frame.Presented);
    }

    [Fact]
    public void Unmap_cancels_queued_frame_and_requires_new_configure()
    {
        var frame = new WaylandInitialFrame();
        frame.Configure();
        Assert.True(frame.TryQueue());
        frame.Reset();
        Assert.False(frame.TryBegin());
        Assert.False(frame.TryQueue());
        frame.Configure();
        Assert.True(frame.TryQueue());
    }

    [Fact]
    public void WaylandSurface_implements_IWlEglSurface_and_IFramebufferSurface()
    {
        using var surface = new WaylandSurface(
            wlDisplay: IntPtr.Zero,
            wlShm: IntPtr.Zero,
            wlSurface: IntPtr.Zero,
            pixelSize: new PixelSize(640, 480),
            scale: 1.5);

        Assert.Equal(new PixelSize(640, 480), surface.Size);
        Assert.Equal(1.5, surface.Scale);

        var egl = surface.GetFeature<IWlEglSurface>();
        Assert.NotNull(egl);
        Assert.Equal(IntPtr.Zero, egl!.WlDisplay);
        Assert.Equal(IntPtr.Zero, egl.WlSurface);
        Assert.Equal(IntPtr.Zero, egl.WlEglWindow);

        var fb = surface.GetFeature<IFramebufferSurface>();
        Assert.NotNull(fb);
        Assert.Throws<NotSupportedException>(() => fb!.Lock());
    }

    [Fact]
    public void WaylandSurface_update_size_clamps_and_updates_scale()
    {
        using var surface = new WaylandSurface(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, new PixelSize(100, 100), 1.0);
        surface.UpdateSize(new PixelSize(0, -5), 2.0);
        Assert.Equal(new PixelSize(1, 1), surface.Size);
        Assert.Equal(2.0, surface.Scale);
    }

    [Fact]
    public void WaylandPlatform_availability_check_does_not_throw()
    {
        bool envConfigured = WaylandPlatform.IsEnvironmentConfigured();
        bool available = WaylandPlatform.IsAvailable();

        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            Assert.False(envConfigured);
            Assert.False(available);
            Assert.Throws<PlatformNotSupportedException>(() => new WaylandPlatform());
        }
    }

    [Fact]
    public void AwAUI_Wayland_obeys_architecture_dependency_rules()
    {
        var asm = typeof(WaylandPlatform).Assembly;
        var awRefs = asm.GetReferencedAssemblies()
            .Select(r => r.Name!)
            .Where(n => n.StartsWith("AwAUI", StringComparison.Ordinal))
            .ToArray();

        // AwAUI.Unicode: segmentation for the AT-SPI Text interface (a leaf assembly with no AwAUI dependencies).
        string[] allowed = { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Platform", "AwAUI.Unicode" };
        Assert.Empty(awRefs.Except(allowed));

        var thirdParty = asm.GetReferencedAssemblies()
            .Select(r => r.Name!)
            .Where(n => !n.StartsWith("AwAUI", StringComparison.Ordinal)
                        && !n.StartsWith("System", StringComparison.Ordinal)
                        && n != "netstandard" && n != "mscorlib")
            .ToArray();
        Assert.Empty(thirdParty);

        var publicInterfaces = asm.GetExportedTypes().Where(t => t.IsInterface).ToArray();
        Assert.Empty(publicInterfaces);
    }
}
