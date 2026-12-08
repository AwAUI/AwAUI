namespace AwAUI.Desktop.UnitTests;

/// <summary>桌面平台元包注入应用程序集的 bootstrap 回归。</summary>
public class DesktopBackendBootstrapTests
{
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
        else if (OperatingSystem.IsLinux())
        {
            expectedTargetOS = "Linux";
            expectedBackend = "AwAUI.X11";
        }
        else
        {
            return;
        }

        Assert.Equal(expectedTargetOS, global::AwAUI.Desktop.DesktopPlatform.TargetOS);
        Assert.Equal(expectedBackend, global::AwAUI.Desktop.DesktopPlatform.BackendAssembly);
    }
}
