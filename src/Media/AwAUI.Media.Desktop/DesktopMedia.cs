using System;
using AwAUI.Desktop;

namespace AwAUI.Media.Desktop;

/// <summary>桌面端音视频组合根配置项（配合 <see cref="DesktopMediaExtensions.UseMedia"/> 使用）。</summary>
public sealed class DesktopMediaOptions
{
    /// <summary>可选覆盖默认后端（常用于测试或替换为自定义解码器后端）。</summary>
    public MediaBackend? CustomBackend { get; set; }
}

/// <summary>桌面端音视频后端工厂（支持构建期按 RID 静态绑定及运行期注册）。</summary>
public static class DesktopMedia
{
    static readonly object s_gate = new();
    static string? s_registeredOs;
    static Func<MediaBackend>? s_registeredFactory;

    public static string TargetOS
    {
        get
        {
            lock (s_gate)
            {
                if (s_registeredOs is not null) return s_registeredOs;
            }
#if AWAUI_MEDIA_WIN32
            return "Windows";
#elif AWAUI_MEDIA_MACOS
            return "macOS";
#elif AWAUI_MEDIA_LINUX
            return "Linux";
#else
            return "unsupported";
#endif
        }
    }

    public static void Register(string targetOs, Func<MediaBackend> backendFactory)
    {
        if (string.IsNullOrWhiteSpace(targetOs))
            throw new ArgumentException("Target OS cannot be empty.", nameof(targetOs));
        if (backendFactory is null) throw new ArgumentNullException(nameof(backendFactory));
        lock (s_gate)
        {
            s_registeredOs = targetOs;
            s_registeredFactory = backendFactory;
        }
    }

    /// <summary>清除运行期自定义注册（仅供测试隔离使用）。</summary>
    public static void ResetRegistration()
    {
        lock (s_gate)
        {
            s_registeredOs = null;
            s_registeredFactory = null;
        }
    }

    public static MediaBackend CreateBackend()
    {
        Func<MediaBackend>? factory;
        lock (s_gate) factory = s_registeredFactory;
        if (factory is not null) return factory();

#if AWAUI_MEDIA_WIN32
        return new AwAUI.Media.Win32.Win32MediaBackend();
#elif AWAUI_MEDIA_MACOS
        return new AwAUI.Media.MacOS.MacMediaBackend();
#elif AWAUI_MEDIA_LINUX
        return new AwAUI.Media.Linux.LinuxMediaBackend();
#else
        throw new PlatformNotSupportedException(
            "AwAUI.Media.Desktop did not bind a platform media backend for the current target OS. "
            + "Reference the matching platform media package or pass CustomBackend via UseMedia(...).");
#endif
    }
}

/// <summary><see cref="AwAppBuilder"/> 的桌面端音视频扩展方法（design/32 §4）。</summary>
public static class DesktopMediaExtensions
{
    public static AwAppBuilder UseMedia(this AwAppBuilder builder, Action<DesktopMediaOptions>? configure = null)
    {
        if (builder is null) throw new ArgumentNullException(nameof(builder));
        var options = new DesktopMediaOptions();
        configure?.Invoke(options);

        var backend = options.CustomBackend ?? DesktopMedia.CreateBackend();
        MediaRegistry.RegisterDefault(backend);
        return builder;
    }
}
