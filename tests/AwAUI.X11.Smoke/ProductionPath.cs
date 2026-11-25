// 生产路径冒烟：不直接构造 GlesDevice / GpuRenderBackend，而是走真实应用的组合根
//   AwAppBuilder.Create().UsePlatformDetect().UseGpuRenderer()
// 这条路径覆盖 GlesRenderer.CreateDeferred → GlesRenderBackend 的延迟创建设备（拿到窗口表面后才建 EGL 设备）、
// 捕获已呈现帧与整后端软件回退。把 AwAppBuilder 的 X11 分支改回旧的“先 Create() 再传给 UIHost”实现时，
// UIHost 构造期间 CreateRenderTarget 会因 EGLDisplay / EGL config 不一致失败，本用例必须变红。
//
// --expect-fallback：在 LD_LIBRARY_PATH 指向空桩（隐藏 libEGL）时运行，要求后端回退软件、诊断码是
// GLES-INIT-FAILED，并且应用正常退出（不是崩溃）。

using System;
using System.Reflection;
using AwAUI.Desktop;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Rhi.Gles;
using AwAUI.UI;

namespace AwAUI.X11.Smoke;

internal static class ProductionPath
{
    /// <summary>呈现多少帧之后读取捕获帧并关闭窗口。</summary>
    const int FrameTarget = 3;

    static readonly Color s_rootColor = new(0.118f, 0.565f, 1f);   // #1e90ff

    internal static void Run()
    {
        bool expectFallback = Program.ExpectFallback;
        Program.Section(expectFallback
            ? "2c. production composition root with EGL hidden (software fallback)"
            : "2c. production composition root (AwAppBuilder) on a real X11 window");

        int exitCode = 3;
        int frames = 0;
        Bitmap? captured = null;
        string? backendName = null;
        bool? isFallback = null;
        bool? hasDevice = null;
        string? fallbackCode = null;
        string? fallbackReason = null;
        GlesRenderBackend? backend = null;
        bool closed = false;

        try
        {
            var builder = AwAppBuilder.Create()
                .UsePlatformDetect()
                .UseGpuRenderer()
                .UseWindow(options =>
                {
                    options.Title = "AwAUI production smoke";
                    options.Size = new Size(320, 240);
                    options.StartupLocation = WindowStartupLocation.Manual;
                    options.Position = new Point(640, 480);
                })
                .ConfigureHost(host =>
                {
                    // UIHost 的构造函数已经调用过后端的 CreateRenderTarget（设备在此延迟创建），
                    // 所以 ConfigureHost 里看到的就是生产路径实际使用的后端。
                    backend = FindDeferredBackend(host);
                    hasDevice = backend?.Device is not null;
                    if (backend is not null) backend.CapturePresentedFrames = true;

                    host.FrameCompleted += h =>
                    {
                        frames++;
                        if (frames < FrameTarget)
                        {
                            h.RequestFrame();
                            return;
                        }
                        backendName = h.BackendName;
                        if (backend is not null)
                        {
                            isFallback = backend.IsSoftwareFallback;
                            fallbackCode = backend.FallbackCode;
                            fallbackReason = backend.FallbackReason;
                            captured = backend.ReadPresentedFrame();
                        }
                        closed = true;
                        h.Window.Close();
                    };
                });

            exitCode = builder.Run(BuildRoot());
        }
        catch (Exception e)
        {
            Program.Check(false, "2c.0 the production host ran to completion", e.GetType().Name + ": " + e.Message);
            return;
        }

        Program.Check(exitCode == 0, "2c.1 AwAppBuilder.Run exited normally", "exit=" + exitCode);
        Program.Check(closed, "2c.2 the production host rendered and closed its window", "frames=" + frames);
        Program.Check(frames >= FrameTarget, "2c.3 the production host presented several frames", "frames=" + frames);
        Program.Check(backend is not null, "2c.4 UseGpuRenderer() wired the deferred GLES backend into the host",
            backend?.GetType().Name ?? "<none>");

        if (expectFallback)
        {
            Program.Check(isFallback == true, "2c.5 the deferred backend fell back to software", fallbackReason ?? "<no fallback>");
            Program.Check(fallbackCode == GlesRenderBackend.InitializationFailedCode,
                "2c.6 the fallback code is GLES-INIT-FAILED", fallbackCode ?? "<null>");
            Program.Check(hasDevice == false, "2c.7 no EGL device was created when libEGL is hidden");
            Program.Check(captured is null, "2c.8 no GPU frame is captured after the fallback");
            Program.Check(backendName is not null && backendName.Contains("Software", StringComparison.Ordinal),
                "2c.9 the host reports the software backend", backendName ?? "<null>");
        }
        else
        {
            Program.Check(isFallback == false, "2c.5 the deferred backend stayed on the GPU path", fallbackReason ?? "no fallback");
            Program.Check(hasDevice == true, "2c.6 the EGL device was created from the window surface (delayed creation)");
            Program.Check(backendName is not null && backendName.Contains("GPU", StringComparison.Ordinal)
                          && backendName.Contains("OpenGL ES", StringComparison.Ordinal),
                "2c.7 the host backend name identifies the GPU backend", backendName ?? "<null>");
            Program.Check(captured is not null, "2c.8 the GPU backend captured the presented frame");
            if (captured is not null && captured.Size.Width > 0 && captured.Size.Height > 0)
            {
                Program.Check(captured.Size.Width == 320 && captured.Size.Height == 240,
                    "2c.9 the captured frame has the window pixel size", captured.Size.ToString());
                var center = captured.GetPixel(captured.Size.Width / 2, captured.Size.Height / 2);
                Program.Check(IsNear(center, s_rootColor) && center.A >= 0.9f,
                    "2c.10 the captured frame contains the UI root's background", Describe(center));
            }
            else
            {
                Program.Check(false, "2c.9 the captured frame has the window pixel size", captured is null ? "<null>" : captured.Size.ToString());
            }
        }
    }

    static Node BuildRoot() => new Div
    {
        Style = "background-color: #1e90ff; width: 100%; height: 100%;",
    };

    /// <summary>
    /// 从 UIHost 取得组合根传入的渲染后端。UIHost.Backend 是 internal（AwAUI.UI 不把内部成员开放给冒烟程序），
    /// 这里用反射读取私有字段；字段名变化时本用例会以“没有接线到延迟后端”失败，而不是悄悄通过。
    /// </summary>
    static GlesRenderBackend? FindDeferredBackend(UIHost host)
    {
        FieldInfo? field = typeof(UIHost).GetField("_backend", BindingFlags.Instance | BindingFlags.NonPublic);
        return field?.GetValue(host) as GlesRenderBackend;
    }

    static bool IsNear(Color actual, Color expected, float tolerance = 0.05f) =>
        Math.Abs(actual.R - expected.R) <= tolerance
        && Math.Abs(actual.G - expected.G) <= tolerance
        && Math.Abs(actual.B - expected.B) <= tolerance;

    static string Describe(Color c) =>
        "(" + c.R.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ", "
            + c.G.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ", "
            + c.B.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ", "
            + c.A.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ")";
}
