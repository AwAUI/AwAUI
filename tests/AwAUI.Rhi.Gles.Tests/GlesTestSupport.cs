using System.Runtime.InteropServices;
using AwAUI.Render.Gpu;
using AwAUI.Rhi.Gles;

namespace AwAUI.Rhi.Gles.Tests;

/// <summary>需要 EGL + OpenGL ES 3.0 的测试：没有设备时以明确的原因跳过。</summary>
public sealed class GlesFactAttribute : FactAttribute
{
    public GlesFactAttribute()
    {
        if (GlesTestSupport.SkipReason is { } reason) Skip = reason;
    }
}

/// <inheritdoc cref="GlesFactAttribute"/>
public sealed class GlesTheoryAttribute : TheoryAttribute
{
    public GlesTheoryAttribute()
    {
        if (GlesTestSupport.SkipReason is { } reason) Skip = reason;
    }
}

/// <summary>
/// 需要真实 X11 显示 + EGL 的测试：只在 Linux 上运行（Xvfb 或桌面），没有 EGL 或 DISPLAY 时跳过。
/// </summary>
public sealed class GlesX11FactAttribute : FactAttribute
{
    public GlesX11FactAttribute()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            Skip = "EGL window/config tests need a real X11 connection and run on Linux only.";
        else if (GlesTestSupport.SkipReason is { } reason)
            Skip = reason;
        else if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
            Skip = "No DISPLAY is available; run under xvfb-run or a desktop session.";
    }
}

public static class GlesTestSupport
{
    /// <summary>为 null 表示可以运行需要真实 GLES 设备的测试。</summary>
    public static string? SkipReason { get; } =
        !RuntimeInformation.IsOSPlatform(OSPlatform.Linux) && !RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? "GLES device tests need EGL (Linux, Android, or Windows with ANGLE); they do not run on this platform."
            : !GlesDevice.IsSupported
                ? "No EGL / OpenGL ES 3.0 device is available."
                : null;

    static readonly Lazy<GpuRenderBackend> s_backend = new(() => new GpuRenderBackend(GlesDevice.Create()));

    /// <summary>测试进程共享的 GPU 后端（xunit 按测试类并行，后端不是线程安全的，用 <see cref="Lock"/> 串行化）。</summary>
    public static GpuRenderBackend Backend => s_backend.Value;

    public static readonly object Lock = new();
}
