using System.Reflection;
using System.Runtime.InteropServices;
using AwAUI.Graphics;

namespace AwAUI.Wayland.UnitTests;

public class WaylandContractTests
{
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

        string[] allowed = { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Platform" };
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
