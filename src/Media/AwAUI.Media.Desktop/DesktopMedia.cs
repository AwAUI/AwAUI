using System;
using AwAUI.Desktop;

namespace AwAUI.Media.Desktop;

/// <summary>桌面端音视频组合根配置项（配合 <see cref="DesktopMediaExtensions.UseMedia"/> 使用）。</summary>
public sealed class DesktopMediaOptions
{
    /// <summary>可选覆盖默认后端（常用于测试或替换为自定义解码器后端）。</summary>
    public MediaBackend? CustomBackend { get; set; }
}

/// <summary>桌面端音视频后端工厂：运行期按操作系统选择，可用 <see cref="Register"/> 覆盖。</summary>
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
            return OperatingSystem.IsWindows() ? "Windows"
                : OperatingSystem.IsMacOS() ? "macOS"
                : OperatingSystem.IsLinux() ? "Linux"
                : "unsupported";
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

        if (OperatingSystem.IsWindows()) return new AwAUI.Media.Win32.Win32MediaBackend();
        if (OperatingSystem.IsMacOS()) return new AwAUI.Media.MacOS.MacMediaBackend();
        if (OperatingSystem.IsLinux()) return new AwAUI.Media.Linux.LinuxMediaBackend();
        throw new PlatformNotSupportedException(
            "AwAUI.Media.Desktop has no media backend for this operating system. "
            + "Register one with DesktopMedia.Register(...) or pass CustomBackend via UseMedia(...).");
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
