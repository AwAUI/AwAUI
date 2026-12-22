using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Imaging;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.RenderTests;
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
    /// <summary>
    /// ANGLE 所在目录（含 libEGL / libGLESv2）。macOS 没有系统 EGL，dotnet 宿主又会剥离 DYLD_LIBRARY_PATH，
    /// 因此用这个变量指定，例如 Android SDK 自带的 <c>emulator/lib64/gles_angle</c>。
    /// </summary>
    public const string AngleDirectoryVariable = "AWAUI_ANGLE_DIR";

    /// <summary>为 null 表示可以运行需要真实 GLES 设备的测试。</summary>
    public static string? SkipReason { get; } = IsDeviceAvailable()
        ? null
        : $"No EGL / OpenGL ES 3.0 device is available (on macOS or Windows set {AngleDirectoryVariable} to a directory with ANGLE).";

    static bool IsDeviceAvailable() => InAngleDirectory(() => GlesDevice.IsSupported);

    /// <summary>dlopen 对裸文件名会查找当前目录：装载 EGL / GLES 期间临时切换到 ANGLE 目录。</summary>
    static T InAngleDirectory<T>(Func<T> load)
    {
        if (Environment.GetEnvironmentVariable(AngleDirectoryVariable) is not { Length: > 0 } angle || !Directory.Exists(angle))
            return load();
        var previous = Environment.CurrentDirectory;
        Environment.CurrentDirectory = angle;
        try { return load(); }
        finally { Environment.CurrentDirectory = previous; }
    }

    static GpuRenderBackend? s_backend;

    /// <summary>测试进程共享的 GPU 后端：EGL 上下文只在创建它的线程上有效，只能在 <see cref="Run"/> 里访问。</summary>
    public static GpuRenderBackend Backend => s_backend ??= InAngleDirectory(() => new GpuRenderBackend(GlesDevice.Create()));

    /// <summary>丢弃共享后端（设备丢失测试之后），下次访问时重建。只能在 <see cref="Run"/> 里调用。</summary>
    public static void ResetBackend()
    {
        s_backend?.Dispose();
        s_backend = null;
    }

    static readonly System.Collections.Concurrent.BlockingCollection<Action> s_work = new();
    static readonly Lazy<Thread> s_thread = new(() =>
    {
        var thread = new Thread(() =>
        {
            foreach (var work in s_work.GetConsumingEnumerable()) work();
        }) { IsBackground = true, Name = "GLES tests" };
        thread.Start();
        return thread;
    });

    /// <summary>在唯一的 GL 线程上同步执行（xunit 按测试类并行，且不保证线程固定），异常原样抛回。</summary>
    public static void Run(Action action)
    {
        if (Thread.CurrentThread == s_thread.Value)
        {
            action();
            return;
        }
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        s_work.Add(() =>
        {
            try { action(); done.SetResult(); }
            catch (Exception e) { done.SetException(e); }
        });
        done.Task.GetAwaiter().GetResult();
    }

    // 每个目标框架各用一个子目录：net10 / net11 两个测试进程并行运行
    public static string OutputDir => Path.Combine(Golden.OutputDir, "Gles", "net" + Environment.Version.Major);

    public static Bitmap RenderGpu(DisplayList list, int width, int height, double scale = 1, Color? clear = null)
    {
        Bitmap? result = null;
        Run(() =>
        {
            var size = new PixelSize((int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale));
            using var target = Backend.CreateOffscreenTarget(size, scale);
            target.Render(list, new RenderOptions(clear ?? Color.White));
            result = ReadAll(target);
        });
        return result!;
    }

    public static Bitmap ReadAll(RenderTarget target)
    {
        var size = target.PixelSize;
        var bmp = new Bitmap(size);
        unsafe
        {
            var span = new Span<byte>((void*)bmp.Address, bmp.RowBytes * size.Height);
            target.ReadPixels(new PixelRect(0, 0, size.Width, size.Height), span, PixelFormat.Rgba8888);
        }
        return bmp;
    }

    public static Bitmap RenderSoftware(DisplayList list, int width, int height, double scale = 1, Color? clear = null) =>
        Golden.Render(list, width, height, scale, clear);

    public static void Save(Bitmap bmp, string name)
    {
        Directory.CreateDirectory(OutputDir);
        PngCodec.Save(bmp, Path.Combine(OutputDir, name + ".png"));
    }
}
