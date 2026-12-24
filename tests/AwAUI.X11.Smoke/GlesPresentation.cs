// GLES 呈现冒烟：在真实 X 服务器（容器 / CI 里是 Xvfb + Mesa llvmpipe）上把 GLES 后端渲染的帧真正上屏，
// 再用两条独立的证据链验证「呈现」确实发生：
//   1. 交换链的 ReadPresentedFrame 读回提交呈现时从窗口默认帧缓冲捕获的像素（GLES 的呈现路径：FBO → glBlitFramebuffer → eglSwapBuffers）
//   2. 用独立的 Xlib 连接 XGetImage 直接读取 X 服务器上窗口的内容（证明 swap 真的到达了服务器，而不只是宿主内存里的纹理）
// 内容：蓝底 + 中间绿块 + 中心红块 + 只出现在左上象限的品红标记。标记分别在两条链上断言「在左上、不在左下」，
// 因此去掉 PresentBlitDestination 的 y 翻转时两条链都会失败。任何像素不符即冒烟失败。
// 没有 EGL / OpenGL ES 3.0 设备时以明确的跳过码（77）结束，不算失败。

using System;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Render.Gpu;
using AwAUI.Rhi.Gles;
using AwAUI.X11;

namespace AwAUI.X11.Smoke;

internal static class GlesPresentation
{
    /// <summary>存在 EGL/ES3 设备但当前环境无法创建窗口表面时的跳过原因；null 表示实际跑过。</summary>
    internal static bool Skipped { get; private set; }

    static readonly Color s_clear = new(0.1f, 0.3f, 0.9f);   // 蓝底
    static readonly Color s_green = new(0f, 1f, 0f);
    static readonly Color s_red = new(1f, 0f, 0f);
    static readonly Color s_marker = new(1f, 0f, 1f);        // 左上象限的非对称标记（品红）

    /// <summary>在 UI 线程之外调用：创建窗口、在 UI 线程上完成 GLES 渲染与断言、关闭窗口。</summary>
    internal static void Run()
    {
        Program.Section("2b. OpenGL ES 3.0 presentation on a real X11 window (EGL)");

        if (!GlesRenderer.IsSupported)
        {
            Skipped = true;
            Program.Warn("SKIP no EGL / OpenGL ES 3.0 device in this environment (GlesRenderer.IsSupported == false)");
            return;
        }

        X11Window? window = null;
        try
        {
            window = Scenario.Ui(() =>
            {
                var w = Program.NewWindow(new WindowOptions
                {
                    Title = "AwAUI GLES presentation smoke",
                    Size = new Size(320, 240),
                    StartupLocation = WindowStartupLocation.Manual,
                    // 远离其他冒烟窗口，XGetImage 读窗口内容时不被遮挡
                    Position = new Point(640, 480),
                });
                w.Show();
                return w;
            });

            bool sized = Scenario.WaitFor(() => Scenario.Ui(() => !window!.ClientPixelSize.IsEmpty), 5000);
            Program.Check(sized, "2b.0 the GLES window is mapped and has a pixel size",
                Scenario.Ui(() => window!.ClientPixelSize).ToString());

            Scenario.Ui(() => RenderAndAssert(window!));
        }
        catch (Exception e)
        {
            Program.Check(false, "2b GLES presentation crashed", e.GetType().Name + ": " + e.Message);
        }
        finally
        {
            if (window is not null)
            {
                try { Scenario.Ui(() => window.Close()); } catch { }
            }
        }
    }

    /// <summary>在 UI 线程（X11 事件循环线程）上创建 EGL 设备、渲染已知内容并断言二条呈现证据。</summary>
    static void RenderAndAssert(X11Window window)
    {
        GlesDevice? device = null;
        GpuRenderBackend? backend = null;
        GlesSwapchain? swapchain = null;
        GpuRenderTarget? target = null;
        Bitmap? presented = null;
        bool swapchainOwnedByTarget = false;
        try
        {
            var surface = window.Surface;

            // 用窗口所属的原生显示（Display*）创建设备：EGL 上下文与交换链必须共享同一个 EGLDisplay。
            device = GlesDevice.CreateForSurface(surface);
            Program.Check(device.Api == "OpenGL ES", "2b.1 EGL device created for the X11 Display*", device.Name);

            backend = new GpuRenderBackend(device);   // ownsDevice: true
            swapchain = (GlesSwapchain)device.CreateSwapchain(surface);
            Program.Check(swapchain.IsValid, "2b.2 eglCreateWindowSurface succeeds for the X11 window",
                "eglSurface=0x" + swapchain.EglSurface.ToString("X", System.Globalization.CultureInfo.InvariantCulture));
            swapchain.CapturePresentedFrames = true;
            swapchain.SwapInterval = 0;   // Xvfb 没有垂直同步：关闭以免 eglSwapBuffers 阻塞

            target = backend.CreateRenderTarget(swapchain, surface.Scale);
            swapchainOwnedByTarget = true;

            var size = target.PixelSize;
            Program.Check(!size.IsEmpty && size.Width == surface.Size.Width && size.Height == surface.Size.Height,
                "2b.3 swapchain matches the window's pixel size",
                size.Width.ToString(System.Globalization.CultureInfo.InvariantCulture) + "x" +
                size.Height.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                " scale=" + surface.Scale.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));

            var list = BuildKnownContent(size, surface.Scale);
            for (int i = 0; i < 3; i++)
                target.Render(list, new RenderOptions(s_clear));
            backend.Device.WaitIdle();   // 保证 swap 之后服务器端内容可见

            Program.Check(target.LastFramePresented, "2b.4 the frame was presented (the swapchain delivered a texture)");

            presented = swapchain.ReadPresentedFrame();
            Program.Check(presented is not null, "2b.5 ReadPresentedFrame returns the captured presented frame");
            if (presented is null) return;

            Program.Check(presented.Size.Width == size.Width && presented.Size.Height == size.Height,
                "2b.6 the captured frame has the window's pixel size",
                presented.Size.Width.ToString(System.Globalization.CultureInfo.InvariantCulture) + "x" +
                presented.Size.Height.ToString(System.Globalization.CultureInfo.InvariantCulture));

            // 关键像素：中心红、左中绿、左上角蓝（=清屏色）。不是全黑 / 全零。
            int cx = size.Width / 2, cy = size.Height / 2;
            int gx = size.Width * 3 / 8, gy = size.Height / 2;
            var center = presented.GetPixel(cx, cy);
            var green = presented.GetPixel(gx, gy);
            var corner = presented.GetPixel(2, 2);

            Program.Check(IsNear(center, s_red), "2b.7 captured frame center is red (the centre rectangle)", Describe(center));
            Program.Check(IsNear(green, s_green), "2b.8 captured frame (3/8,1/2) is green (the middle rectangle)", Describe(green));
            Program.Check(IsNear(corner, s_clear), "2b.9 captured frame corner is the blue clear colour", Describe(corner));
            Program.Check(!(center.R < 0.02f && center.G < 0.02f && center.B < 0.02f)
                          && !(corner.R < 0.02f && corner.G < 0.02f && corner.B < 0.02f),
                "2b.10 captured frame is not all-black / all-zero");

            // 非对称标记：只画在逻辑左上象限。捕获帧是实际呈现到窗口的像素（已翻转），
            // 所以「左上为品红、上下镜像位置为蓝底」同时证明了内容与 y 翻转方向。
            int markerX = Math.Max(1, size.Width * 14 / 100);
            int markerY = Math.Max(1, size.Height * 14 / 100);
            int mirroredY = Math.Max(0, size.Height - 1 - markerY);
            var marker = presented.GetPixel(markerX, markerY);
            var mirrored = presented.GetPixel(markerX, mirroredY);
            Program.Check(IsNear(marker, s_marker),
                "2b.11 captured frame has the magenta marker in the top-left quadrant", Describe(marker) + " at " + markerX + "," + markerY);
            Program.Check(IsNear(mirrored, s_clear),
                "2b.12 captured frame bottom-left is the clear colour (no vertical mirroring)", Describe(mirrored) + " at " + markerX + "," + mirroredY);

            // 第二条证据链：直接读 X 服务器上的窗口内容，证明 eglSwapBuffers 把帧送到了 X client。
            NativeSmoke.XSync(Scenario.Display, 0);
            string? serverCenter = ReadWindowPixel(window, cx, cy, out uint serverCenterPixel);
            string? serverCorner = ReadWindowPixel(window, 2, 2, out uint serverCornerPixel);
            Program.Check(RgbNear(serverCenterPixel, ToRgb(s_red)),
                "2b.13 X server window center is red after eglSwapBuffers", serverCenter ?? "XGetImage failed");
            Program.Check(RgbNear(serverCornerPixel, ToRgb(s_clear)),
                "2b.14 X server window corner is the blue clear colour after eglSwapBuffers", serverCorner ?? "XGetImage failed");
            string? serverMarker = ReadWindowPixel(window, markerX, markerY, out uint serverMarkerPixel);
            string? serverMirrored = ReadWindowPixel(window, markerX, mirroredY, out uint serverMirroredPixel);
            Program.Check(RgbNear(serverMarkerPixel, ToRgb(s_marker)),
                "2b.15 X server window has the magenta marker in the top-left quadrant (y flip is correct)",
                serverMarker ?? "XGetImage failed");
            Program.Check(RgbNear(serverMirroredPixel, ToRgb(s_clear)),
                "2b.16 X server window bottom-left is the clear colour (the present blit flips y exactly once)",
                serverMirrored ?? "XGetImage failed");

            // 钉住捕获点：捕获帧必须与 X 服务器上的窗口内容逐像素相同（两者都是“已上屏”的像素）。
            // 改回读离屏 FBO（blit 之前的纹理）时，行序与呈现后的窗口不同，这条断言会失败。
            int compared = CompareCapturedWithServer(window, presented, out int mismatches, out string? mismatchDetail);
            Program.Check(compared > 0 && mismatches == 0,
                "2b.17 captured presented frame equals the XGetImage window content pixel-for-pixel",
                compared <= 0
                    ? mismatchDetail ?? "comparison failed"
                    : mismatches == 0
                        ? compared.ToString(System.Globalization.CultureInfo.InvariantCulture) + " pixels match"
                        : mismatches.ToString(System.Globalization.CultureInfo.InvariantCulture) + " mismatching pixel(s); first " + mismatchDetail);

            // 同一帧先画离屏图层、再直出窗口；随后改变窗口高度。两种情况下内容都不能镜像或消失（#193、#226、#227）。
            AssertLayeredFrame(window, swapchain, target, "2b.18 frame with an opacity layer");
            var taller = new PixelSize(size.Width, size.Height + 80);
            window.SetClientSize(new Size((float)(taller.Width / surface.Scale), (float)(taller.Height / surface.Scale)));
            NativeSmoke.XSync(Scenario.Display, 0);
            target.Resize(taller, surface.Scale);
            AssertLayeredFrame(window, swapchain, target, "2b.19 same frame after the window height changed");
        }
        catch (Exception e)
        {
            Program.Check(false, "2b GLES render/present/readback", e.GetType().Name + ": " + e.Message);
        }
        finally
        {
            presented?.Dispose();
            target?.Dispose();
            if (!swapchainOwnedByTarget) swapchain?.Dispose();
            // backend owns the device (ownsDevice == true)；只有后端创建失败时才需要手动释放设备。
            if (backend is not null) backend.Dispose();
            else device?.Dispose();
        }
    }

    /// <summary>蓝底 + 中间竖直绿块 + 中心小红块 + 左上象限的品红标记；坐标是逻辑像素（后端按 <paramref name="scale"/> 放大）。</summary>
    static DisplayList BuildKnownContent(PixelSize size, double scale)
    {
        if (scale <= 0 || double.IsInfinity(scale)) scale = 1;
        float w = (float)(size.Width / scale), h = (float)(size.Height / scale);
        using var dc = new DrawingContext();
        // 只出现在左上象限：上下左右都不对称，y 翻转错误时它跑到左下象限。
        dc.FillRect(new Rect(w * 0.10f, h * 0.10f, w * 0.08f, h * 0.08f), s_marker);
        dc.FillRect(new Rect(w * 0.25f, h * 0.25f, w * 0.5f, h * 0.5f), s_green);
        dc.FillRect(new Rect(w * 0.45f, h * 0.45f, w * 0.10f, h * 0.10f), s_red);
        return dc.Finish();
    }

    /// <summary>呈现一帧带不透明度图层的内容，检查图层内外的矩形都在原位，且上下镜像位置仍是底色。</summary>
    static void AssertLayeredFrame(X11Window window, GlesSwapchain swapchain, GpuRenderTarget target, string name)
    {
        var size = target.PixelSize;
        double scale = target.Scale;
        float w = (float)(size.Width / scale), h = (float)(size.Height / scale);
        DisplayList list;
        using (var dc = new DrawingContext())
        {
            dc.FillRect(new Rect(w * 0.10f, h * 0.10f, w * 0.20f, h * 0.10f), s_marker);
            dc.PushLayer(new LayerOptions(0.5f, BlendMode.SrcOver, new Rect(w * 0.5f, h * 0.10f, w * 0.4f, h * 0.2f)));
            dc.FillRect(new Rect(w * 0.5f, h * 0.10f, w * 0.4f, h * 0.10f), s_red);
            dc.FillRect(new Rect(w * 0.5f, h * 0.20f, w * 0.4f, h * 0.10f), s_green);
            dc.PopLayer();
            list = dc.Finish();
        }
        for (int i = 0; i < 2; i++) target.Render(list, new RenderOptions(s_clear));
        target.WaitForGpu();

        using var presented = swapchain.ReadPresentedFrame();
        if (presented is null || presented.Size.Width != size.Width || presented.Size.Height != size.Height)
        {
            Program.Check(false, name, "no captured frame of the expected size");
            return;
        }
        Color At(float x, float y) => presented.GetPixel((int)(size.Width * x), (int)(size.Height * y));
        static Color Half(Color c) => new((c.R + s_clear.R) / 2, (c.G + s_clear.G) / 2, (c.B + s_clear.B) / 2);
        var marker = At(0.20f, 0.15f);
        var upper = At(0.70f, 0.15f);
        var lower = At(0.70f, 0.25f);
        var mirrored = At(0.20f, 0.85f);
        var mirroredLayer = At(0.70f, 0.80f);
        Program.Check(
            IsNear(marker, s_marker) && IsNear(upper, Half(s_red)) && IsNear(lower, Half(s_green))
            && IsNear(mirrored, s_clear) && IsNear(mirroredLayer, s_clear),
            name, $"marker={Describe(marker)} layer={Describe(upper)}/{Describe(lower)} mirrored={Describe(mirrored)}/{Describe(mirroredLayer)}");

        int compared = CompareCapturedWithServer(window, presented, out int mismatches, out string? detail);
        Program.Check(compared > 0 && mismatches == 0, name + " reaches the X server unchanged", detail);
    }

    /// <summary>
    /// 逐像素比较捕获的呈现帧与 XGetImage 读到的窗口内容（0xRRGGBB）。返回比较的像素数；
    /// 0 表示读回失败（<paramref name="detail"/> 给出原因）。像素允许 ±3 的驱动舍入误差。
    /// </summary>
    static int CompareCapturedWithServer(X11Window window, Bitmap presented, out int mismatches, out string? detail)
    {
        mismatches = 0;
        detail = null;
        int width = presented.Size.Width, height = presented.Size.Height;
        if (width <= 0 || height <= 0) return 0;

        IntPtr image = IntPtr.Zero;
        try
        {
            image = NativeSmoke.XGetImage(Scenario.Display, unchecked((ulong)(long)window.Handle), 0, 0,
                (uint)width, (uint)height, NativeSmoke.AllPlanes, NativeSmoke.ZPixmap);
            if (image == IntPtr.Zero)
            {
                detail = "XGetImage returned null";
                return 0;
            }

            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    uint pixel = unchecked((uint)NativeSmoke.XGetPixel(image, x, y));
                    var captured = presented.GetPixel(x, y);
                    int dr = Math.Abs(ToByte(captured.R) - (int)((pixel >> 16) & 0xFF));
                    int dg = Math.Abs(ToByte(captured.G) - (int)((pixel >> 8) & 0xFF));
                    int db = Math.Abs(ToByte(captured.B) - (int)(pixel & 0xFF));
                    if (dr <= 3 && dg <= 3 && db <= 3) continue;

                    if (mismatches == 0)
                        detail = "(" + x.ToString(System.Globalization.CultureInfo.InvariantCulture) + "," +
                                 y.ToString(System.Globalization.CultureInfo.InvariantCulture) + ") captured " +
                                 Describe(captured) + " vs server 0x" +
                                 pixel.ToString("X8", System.Globalization.CultureInfo.InvariantCulture);
                    mismatches++;
                }
            }
            return width * height;
        }
        catch (Exception e)
        {
            detail = e.GetType().Name + ": " + e.Message;
            return 0;
        }
        finally
        {
            if (image != IntPtr.Zero) NativeSmoke.XDestroyImage(image);
        }
    }

    /// <summary>用独立 Xlib 连接读取窗口上的一个像素；颜色格式为 0xRRGGBB。</summary>
    static string? ReadWindowPixel(X11Window window, int x, int y, out uint pixel)
    {
        pixel = 0;
        IntPtr image = IntPtr.Zero;
        try
        {
            image = NativeSmoke.XGetImage(Scenario.Display, unchecked((ulong)(long)window.Handle), x, y, 1, 1,
                NativeSmoke.AllPlanes, NativeSmoke.ZPixmap);
            if (image == IntPtr.Zero) return "XGetImage returned null";
            pixel = unchecked((uint)NativeSmoke.XGetPixel(image, 0, 0));
            return "0x" + pixel.ToString("X8", System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception e)
        {
            return e.GetType().Name + ": " + e.Message;
        }
        finally
        {
            if (image != IntPtr.Zero) NativeSmoke.XDestroyImage(image);
        }
    }

    /// <summary>X11 视觉的像素是 0x00RRGGBB（与现有 2.10 检查同一约定）。</summary>
    static uint ToRgb(Color c) =>
        ((uint)ToByte(c.R) << 16) | ((uint)ToByte(c.G) << 8) | ToByte(c.B);

    static byte ToByte(float v) => (byte)Math.Clamp((int)(v * 255f + 0.5f), 0, 255);

    static bool RgbNear(uint actual, uint expected, int tolerance = 3) =>
        Math.Abs((int)((actual >> 16) & 0xFF) - (int)((expected >> 16) & 0xFF)) <= tolerance
        && Math.Abs((int)((actual >> 8) & 0xFF) - (int)((expected >> 8) & 0xFF)) <= tolerance
        && Math.Abs((int)(actual & 0xFF) - (int)(expected & 0xFF)) <= tolerance;

    static bool IsNear(Color actual, Color expected, float tolerance = 0.04f) =>
        Math.Abs(actual.R - expected.R) <= tolerance
        && Math.Abs(actual.G - expected.G) <= tolerance
        && Math.Abs(actual.B - expected.B) <= tolerance
        && actual.A >= 0.9f;

    static string Describe(Color c) =>
        "(" + c.R.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ", "
            + c.G.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ", "
            + c.B.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ", "
            + c.A.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ")";
}
