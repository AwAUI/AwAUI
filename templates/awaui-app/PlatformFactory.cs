using System;
using AwAUI.Platform;

namespace AwAUIApp;

/// <summary>
/// 按构建时的操作系统创建窗口后端。
/// <para>
/// csproj 用 <c>IsOSPlatform</c> 条件只引用当前平台的包，并定义对应的
/// <c>AWAUI_PLATFORM_*</c> 常量；切换平台时改 csproj 条件即可，Program.cs 不用改。
/// </para>
/// </summary>
public static class PlatformFactory
{
    public static PlatformBackend Create()
    {
#if AWAUI_PLATFORM_WIN32
        return new AwAUI.Win32.Win32Platform();
#elif AWAUI_PLATFORM_MACOS
        return new AwAUI.MacOS.MacPlatform();
#elif AWAUI_PLATFORM_X11
        return new AwAUI.X11.X11Platform();
#else
        throw new PlatformNotSupportedException(
            "AwAUI desktop apps support Windows, macOS and Linux. Add a platform backend in PlatformFactory.cs.");
#endif
    }
}
