namespace AwAUI.Desktop.UnitTests;

/// <summary>桌面平台元包注入应用程序集的 bootstrap 回归。</summary>
public class DesktopBackendBootstrapTests
{
#if AWAUI_LINUX
    [Theory]
    [InlineData(null, true, typeof(Rhi.Gles.GlesRenderBackend))]
    [InlineData("gles", true, typeof(Rhi.Gles.GlesRenderBackend))]
    [InlineData(" VULKAN ", true, typeof(Rhi.Vulkan.VulkanRenderBackend))]
    [InlineData("vulkan", false, typeof(Render.SoftwareRenderBackend))]
    [InlineData("software", true, typeof(Render.SoftwareRenderBackend))]
    public void Linux_renderer_selection_is_deferred_and_respects_software_mode(string? renderer, bool preferGpu, Type backend)
    {
        if (!OperatingSystem.IsLinux()) return;
        const string variable = "AWAUI_RENDERER";
        string? previous = Environment.GetEnvironmentVariable(variable);
        try
        {
            Environment.SetEnvironmentVariable(variable, renderer);
            using var instance = DesktopPlatform.CreateRenderer(preferGpu);
            Assert.IsType(backend, instance);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
        }
    }

    [Theory]
    [InlineData("framebuffer")]
    [InlineData("fbdev")]
    public void Linux_framebuffer_backend_forces_software_renderer(string backend)
    {
        if (!OperatingSystem.IsLinux()) return;
        const string variable = "AWAUI_LINUX_BACKEND";
        string? previous = Environment.GetEnvironmentVariable(variable);
        try
        {
            Environment.SetEnvironmentVariable(variable, backend);
            using var instance = DesktopPlatform.CreateRenderer(preferGpu: true);
            Assert.IsType<Render.SoftwareRenderBackend>(instance);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
        }
    }
#endif

    [Fact]
    public void Bootstrap_registers_host_backend()
    {
        string expectedTargetOS;
        string expectedBackend;
        if (OperatingSystem.IsWindows())
        {
            expectedTargetOS = "Windows";
            expectedBackend = "AwAUI.Win32";
        }
        else if (OperatingSystem.IsMacOS())
        {
            expectedTargetOS = "macOS";
            expectedBackend = "AwAUI.MacOS";
        }
#if AWAUI_LINUX
        else if (OperatingSystem.IsLinux())
        {
            expectedTargetOS = "Linux";
            string? requested = Environment.GetEnvironmentVariable("AWAUI_LINUX_BACKEND");
            if (string.Equals(requested, "framebuffer", StringComparison.OrdinalIgnoreCase)
                || string.Equals(requested, "fbdev", StringComparison.OrdinalIgnoreCase))
            {
                expectedBackend = "AwAUI.Framebuffer";
            }
            else
            {
                bool wayland = string.Equals(requested, "wayland", StringComparison.OrdinalIgnoreCase)
                    || (!string.Equals(requested, "x11", StringComparison.OrdinalIgnoreCase) && Wayland.WaylandPlatform.IsAvailable());
                expectedBackend = wayland ? "AwAUI.Wayland" : "AwAUI.X11";
            }
        }
#endif
        else
        {
            return;
        }

        Assert.Equal(expectedTargetOS, global::AwAUI.Desktop.DesktopPlatform.TargetOS);
        Assert.Equal(expectedBackend, global::AwAUI.Desktop.DesktopPlatform.BackendAssembly);
    }

    [Fact]
    public void Headless_platform_env_selects_headless_backend_and_software_renderer()
    {
        string? previous = Environment.GetEnvironmentVariable(global::AwAUI.UI.AppLaunchOptions.PlatformEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(global::AwAUI.UI.AppLaunchOptions.PlatformEnvironmentVariable, "headless");
            Assert.Equal("Headless", global::AwAUI.Desktop.DesktopPlatform.TargetOS);
            Assert.Equal("AwAUI.Headless", global::AwAUI.Desktop.DesktopPlatform.BackendAssembly);

            var platform = global::AwAUI.Desktop.DesktopPlatform.Create();
            Assert.IsType<global::AwAUI.Headless.HeadlessPlatform>(platform);

            using var renderer = global::AwAUI.Desktop.DesktopPlatform.CreateRenderer(preferGpu: true);
            Assert.IsType<global::AwAUI.Render.SoftwareRenderBackend>(renderer);
        }
        finally
        {
            Environment.SetEnvironmentVariable(global::AwAUI.UI.AppLaunchOptions.PlatformEnvironmentVariable, previous);
        }
    }
}
