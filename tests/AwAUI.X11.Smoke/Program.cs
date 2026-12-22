// AwAUI X11 后端冒烟测试：在真实 X 服务器（CI/容器里是 Xvfb）上驱动只编译过、从未运行过的原生代码。
//
// 覆盖：
//   1. 平台连接、显示器、平台服务与系统偏好
//   2. 窗口生命周期、帧缓冲锁定、XPutImage 呈现，并用另一个 X 连接 XGetImage 读回像素
//   3. XTest 合成指针 / 键盘输入，验证 OnPointer / OnKey
//   4. 调整窗口尺寸（ConfigureNotify → OnResized / ClientSize）
//   5. 剪贴板（CLIPBOARD 选择的所有者路径）
//   6. 托盘工厂、所有者 / 模态窗口
//   7. 可选：AT-SPI2 桥（AWAUI_EXPECT_A11Y=1 时要求总线可用）
//   8. （--production）生产组合根 AwAppBuilder.Create().UseGpuRenderer()：
//      延迟创建设备、捕获帧回读、后端名，以及隐藏 libEGL 时的软件回退诊断
//
// 用法（在 Linux 上）：xvfb-run -a dotnet run --project tests/AwAUI.X11.Smoke/AwAUI.X11.Smoke.csproj
//   --gles-only         只跑 GLES 呈现检查（CI 的独立 GPU 作业用）
//   --production        只跑生产组合根冒烟（GPU 路径）
//   --production --expect-fallback
//                       同上，但要求 libEGL 不可用时正常回退软件并上报 GLES-INIT-FAILED
// 任一检查失败时退出码非零；没有 DISPLAY 时退出码 2。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.X11;

namespace AwAUI.X11.Smoke;

internal static unsafe class Program
{
    internal static X11Platform s_platform = null!;
    static int s_passes;
    static readonly List<string> s_failures = new();

    /// <summary>当前被测窗口的软件表面；由场景在创建窗口后设置，供帧回调写入像素。</summary>
    internal static IFramebufferSurface? Surface { get; set; }

    /// <summary>当前被测窗口（帧回调在尺寸尚未就绪时用它再请求一帧）。</summary>
    internal static X11Window? Window { get; set; }

    /// <summary><c>--gles-only</c>：只跑 OpenGL ES 呈现检查（CI 的独立 GPU 作业用）。</summary>
    internal static bool GlesOnly { get; private set; }

    /// <summary><c>--production</c>：只跑生产组合根（AwAppBuilder）冒烟。</summary>
    internal static bool Production { get; private set; }

    /// <summary><c>--expect-fallback</c>：生产模式要求 EGL 不可用、后端回退软件（用于隐藏 libEGL 的负向用例）。</summary>
    internal static bool ExpectFallback { get; private set; }

    static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        GlesOnly = Array.IndexOf(args, "--gles-only") >= 0;
        Production = Array.IndexOf(args, "--production") >= 0;
        ExpectFallback = Array.IndexOf(args, "--expect-fallback") >= 0;
        if (ExpectFallback && !Production)
        {
            Console.Error.WriteLine("--expect-fallback 只能与 --production 一起使用。");
            return 2;
        }
        if (Production && GlesOnly)
        {
            Console.Error.WriteLine("--production 与 --gles-only 不能同时使用。");
            return 2;
        }
        if (!OperatingSystem.IsLinux())
        {
            Console.Error.WriteLine("AwAUI.X11.Smoke 只能在 Linux 上运行。");
            return 2;
        }
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
        {
            Console.Error.WriteLine("AwAUI.X11.Smoke 需要 DISPLAY（例如 xvfb-run -a）。");
            return 2;
        }

        int exitCode = 3;
        var ui = new Thread(() =>
        {
            X11Platform? platform = null;
            try
            {
                platform = new X11Platform();
                s_platform = platform;
                var scenario = new Thread(() => Scenario.Run()) { IsBackground = true, Name = "AwAUI X11 smoke scenario" };
                scenario.Start();
                platform.Run();
                scenario.Join(TimeSpan.FromSeconds(30));
                exitCode = s_failures.Count == 0 ? 0 : 1;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("smoke harness crashed: " + e);
                exitCode = 3;
            }
            finally
            {
                try { platform?.Dispose(); } catch { }
            }
        })
        {
            IsBackground = false,
            Name = "AwAUI X11 smoke UI",
        };
        ui.Start();
        ui.Join();

        Console.WriteLine();
        Console.WriteLine($"=== {s_passes} passed, {s_failures.Count} failed ===");
        if (s_failures.Count > 0)
        {
            Console.WriteLine("failures:");
            foreach (string failure in s_failures) Console.WriteLine("  - " + failure);
        }
        // 明确区分的跳过码：--gles-only 在没有 EGL/ES3 设备时返回 77，而不是伪装成通过或失败。
        if (exitCode == 0 && GlesOnly && GlesPresentation.Skipped) return 77;
        return exitCode;
    }

    internal static bool HoldsUiThread => s_platform.Dispatcher.CheckAccess();

    internal static void Section(string name) => Console.WriteLine("\n-- " + name);

    internal static void Check(bool condition, string description, string? detail = null)
    {
        if (condition)
        {
            s_passes++;
            Console.WriteLine($"  PASS {description}" + (detail is null ? "" : "  (" + detail + ")"));
        }
        else
        {
            string message = description + (detail is null ? "" : "  (" + detail + ")");
            s_failures.Add(message);
            Console.WriteLine("  FAIL " + message);
        }
    }

    internal static void Warn(string message) => Console.WriteLine("  WARN " + message);

    internal static X11Window NewWindow(WindowOptions options) => (X11Window)s_platform.CreateWindow(options);
}

internal sealed unsafe class SmokeEvents : IWindowEvents
{
    int _frames;
    int _filled;
    int _fillEnabled;
    public int PointerPressed;
    public int PointerReleased;
    public int PointerMoved;
    public int KeyDowns;
    public int KeyUps;
    public int Resizes;
    public int Closed;
    public int FocusChanges;
    public Point LastPointer;
    public PhysicalKey LastKey;
    public PixelFormat Format;
    public int FramebufferWidth;
    public int FramebufferHeight;

    public int Frames => Volatile.Read(ref _frames);
    public bool Filled => Volatile.Read(ref _filled) != 0;

    public void FillNextFrame() => Volatile.Write(ref _fillEnabled, 1);

    public void OnFrame(TimeSpan timestamp)
    {
        Interlocked.Increment(ref _frames);
        if (Volatile.Read(ref _fillEnabled) == 0 || Filled) return;
        var surface = Program.Surface;
        if (surface is null)
        {
            Program.Window?.RequestFrame();
            return;
        }
        using var fb = surface.Lock();
        int width = fb.Size.Width, height = fb.Size.Height;
        SurfaceWidthAtLock = width;
        if (width <= 0 || height <= 0)
        {
            EmptyFrames++;
            Program.Window?.RequestFrame();
            return; // 第一次出帧时 ConfigureNotify 可能还没到：留到下一帧再写
        }
        Format = fb.Format;
        FramebufferWidth = width;
        FramebufferHeight = height;
        // 纯红：24 位像素读回应为 0xFF0000
        for (int y = 0; y < height; y++)
        {
            byte* row = (byte*)fb.Address + y * fb.RowBytes;
            for (int x = 0; x < width; x++)
            {
                byte* p = row + x * 4;
                if (fb.Format == PixelFormat.Rgba8888) { p[0] = 255; p[1] = 0; p[2] = 0; }
                else { p[0] = 0; p[1] = 0; p[2] = 255; }
                p[3] = 255;
            }
        }
        Volatile.Write(ref _filled, 1);
    }

    public int EmptyFrames;
    public int SurfaceWidthAtLock;

    public void OnResized(Size clientSize, double scale) => Interlocked.Increment(ref Resizes);

    public void OnPointer(in RawPointerEvent e)
    {
        LastPointer = e.Position;
        switch (e.Type)
        {
            case RawPointerEventType.Down: Interlocked.Increment(ref PointerPressed); break;
            case RawPointerEventType.Up: Interlocked.Increment(ref PointerReleased); break;
            case RawPointerEventType.Move: Interlocked.Increment(ref PointerMoved); break;
        }
    }

    public void OnKey(in RawKeyEvent e)
    {
        LastKey = e.Key;
        if (e.Type == RawKeyEventType.Down) Interlocked.Increment(ref KeyDowns);
        else if (e.Type == RawKeyEventType.Up) Interlocked.Increment(ref KeyUps);
    }

    public void OnTextInput(string text) { }

    public void OnFocusChanged(bool focused) => Interlocked.Increment(ref FocusChanges);

    public bool OnCloseRequested() => true;

    public void OnClosed() => Interlocked.Increment(ref Closed);
}

internal static class Scenario
{
    static X11Window s_window = null!;
    static SmokeEvents s_events = null!;
    static readonly List<X11Window> s_windows = new();
    static IntPtr s_display;

    /// <summary>独立的 Xlib 连接（读回像素、合成输入事件用）。</summary>
    internal static IntPtr Display => s_display;

    internal static void Run()
    {
        try
        {
            s_display = NativeSmoke.XOpenDisplay(null);
            Program.Check(s_display != IntPtr.Zero, "0.1 second X connection opens", "display=0x" + s_display.ToString("X", CultureInfo.InvariantCulture));
            if (s_display == IntPtr.Zero) return;

            if (Program.Production)
            {
                ProductionPath.Run();
                // 生产宿主使用自己的平台连接与消息循环；跑完后结束外层的冒烟事件循环。
                Program.s_platform.Dispatcher.Post(() => Program.s_platform.Exit());
                return;
            }

            if (Program.GlesOnly)
            {
                GlesPresentation.Run();
                // 跳过 / 提前失败时可能一个窗口都没创建过：主动结束事件循环，否则 Run() 永远不返回。
                // 用 Post 而不是直接调用：即使 Run() 还没开始，消息也会在进入循环时被处理。
                Program.s_platform.Dispatcher.Post(() => Program.s_platform.Exit());
                return;
            }

            Program.Section("1. platform & services");
            CheckPlatformServices();

            Program.Section("2. window lifecycle, framebuffer & XPutImage readback");
            CheckWindowAndFramebuffer();

            // GLES 呈现（EGL 窗口表面 → 离屏 FBO → blit → eglSwapBuffers → 回读断言）
            GlesPresentation.Run();

            Program.Section("3. synthesised pointer and keyboard input (XTest)");
            CheckInput();
            CheckDesktopLayer();

            Program.Section("4. resize");
            CheckResize();
            CheckMaximizeRequests();

            Program.Section("5. clipboard");
            CheckClipboard();

            Program.Section("6. tray, owner / modal windows, accessibility");
            CheckDesktopIntegrations();

            Program.Section("7. teardown");
            CloseEverything();
        }
        catch (Exception e)
        {
            Program.Check(false, "scenario crashed", e.ToString());
            try { CloseEverything(); } catch { }
        }
        finally
        {
            if (s_display != IntPtr.Zero) NativeSmoke.XCloseDisplay(s_display);
        }
    }

    // ------------------------------------------------------------------ 1

    static void CheckPlatformServices()
    {
        var screens = Ui(() => Program.s_platform.Screens);
        Program.Check(screens is not null && screens.All.Count >= 1, "1.1 at least one screen",
            screens is null ? "null" : screens.All.Count.ToString(CultureInfo.InvariantCulture) + " screen(s)");
        Program.Check(Program.s_platform.Clipboard is X11Clipboard, "1.2 Clipboard is X11Clipboard");
        Program.Check(Program.s_platform.StorageProvider is not null
            && ReferenceEquals(Program.s_platform.StorageProvider, Program.s_platform.GetService<StorageProvider>()), "1.3 StorageProvider available");
        Program.Check(Program.s_platform.Launcher is not null, "1.4 Launcher non-null");

        var settings = Ui(() => Program.s_platform.GetService<PlatformSettings>());
        Program.Check(settings is null || settings.DoubleClickTime > TimeSpan.Zero, "1.5 PlatformSettings (XSETTINGS) has a sane double-click time",
            settings is null ? "no XSETTINGS owner in this X server" : settings.DoubleClickTime.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture) + "ms");

        var tray = Ui(() => Program.s_platform.GetService<TrayIconProvider>());
        Program.Check(tray is not null, "1.6 TrayIconProvider is available");
    }

    // ------------------------------------------------------------------ 2

    static void CheckWindowAndFramebuffer()
    {
        s_events = new SmokeEvents();
        s_window = Ui(() =>
        {
            var w = Program.NewWindow(new WindowOptions
            {
                Title = "AwAUI X11 smoke",
                Size = new Size(320, 240),
                StartupLocation = WindowStartupLocation.Manual,
                Position = new Point(40, 40),
            });
            w.Events = s_events;
            Program.Window = w;
            Program.Surface = w.Surface as IFramebufferSurface;
            s_events.FillNextFrame();
            s_windows.Add(w);
            return w;
        });

        Program.Check(Ui(() => s_window.StorageProvider is { } storage && ReferenceEquals(storage, s_window.GetFeature<StorageProvider>())),
            "Window file chooser service available");
        Program.Check(s_window.Handle != 0, "2.1 XCreateWindow returns a handle", "xid=0x" + s_window.Handle.ToString("X", CultureInfo.InvariantCulture));
        Ui(() => { s_window.Show(); s_window.RequestFrame(); });

        Program.Check(WaitFor(() => s_events.Frames >= 1, 5000), "2.2 the frame loop delivers OnFrame", "frames=" + s_events.Frames);
        Program.Check(s_window.Surface is IFramebufferSurface, "2.3 Surface implements IFramebufferSurface", s_window.Surface.GetType().Name);
        Program.Surface = s_window.Surface as IFramebufferSurface;

        Program.Check(WaitFor(() => s_events.Filled, 5000), "2.4 framebuffer locks and is filled inside OnFrame",
            "emptyFrames=" + s_events.EmptyFrames + " surfaceWidth=" + s_events.SurfaceWidthAtLock);
        Program.Check(s_events.FramebufferWidth > 0 && s_events.FramebufferHeight > 0, "2.5 framebuffer has a non-empty size",
            s_events.FramebufferWidth.ToString(CultureInfo.InvariantCulture) + "x" + s_events.FramebufferHeight.ToString(CultureInfo.InvariantCulture));
        Program.Check(s_window.ClientPixelSize.Width > 0 && s_window.ClientPixelSize.Height > 0, "2.6 client size is non-empty",
            s_window.ClientPixelSize.Width.ToString(CultureInfo.InvariantCulture) + "x" + s_window.ClientPixelSize.Height.ToString(CultureInfo.InvariantCulture));
        Program.Check(s_window.RenderScale > 0 && !double.IsInfinity(s_window.RenderScale), "2.7 RenderScale finite and positive", s_window.RenderScale.ToString("0.###", CultureInfo.InvariantCulture));
        Program.Check(!s_window.UsesSharedMemory || s_events.Filled, "2.8 MIT-SHM path (when used) still commits frames",
            s_window.UsesSharedMemory ? "shared memory" : "XPutImage");

        Thread.Sleep(150);
        NativeSmoke.XSync(s_display, 0);
        uint pixel = 0;
        try
        {
            IntPtr image = NativeSmoke.XGetImage(s_display, s_window.Handle, 2, 2, 4, 4, NativeSmoke.AllPlanes, NativeSmoke.ZPixmap);
            Program.Check(image != IntPtr.Zero, "2.9 XGetImage on the window succeeds");
            if (image != IntPtr.Zero)
            {
                pixel = unchecked((uint)NativeSmoke.XGetPixel(image, 1, 1));
                NativeSmoke.XDestroyImage(image);
            }
        }
        catch (Exception e)
        {
            Program.Check(false, "2.9 XGetImage on the window succeeds", e.GetType().Name);
        }
        Program.Check((pixel & 0xFFFFFF) == 0xFF0000, "2.10 presented pixels are red after XPutImage/ XShmPutImage",
            "0x" + pixel.ToString("X8", CultureInfo.InvariantCulture));

        var size = Ui(() => s_window.ClientSize);
        Program.Check(size.Width > 0 && size.Height > 0, "2.11 ClientSize (logical) is non-empty",
            size.Width.ToString("0.#", CultureInfo.InvariantCulture) + "x" + size.Height.ToString("0.#", CultureInfo.InvariantCulture));
    }

    // ------------------------------------------------------------------ 3

    static void CheckInput()
    {
        int rootX = 0, rootY = 0;
        NativeSmoke.XTranslateCoordinates(s_display, s_window.Handle, NativeSmoke.XDefaultRootWindow(s_display), 0, 0, out rootX, out rootY, out _);
        Program.Check(rootX >= 0 && rootY >= 0, "3.1 window origin translates to root coordinates",
            rootX.ToString(CultureInfo.InvariantCulture) + "," + rootY.ToString(CultureInfo.InvariantCulture));

        NativeSmoke.XTestFakeMotionEvent(s_display, -1, rootX + 100, rootY + 80, 0);
        NativeSmoke.XSync(s_display, 0);
        Program.Check(WaitFor(() => s_events.PointerMoved >= 1 || s_events.PointerPressed >= 1, 3000),
            "3.2 pointer motion is delivered", "moved=" + s_events.PointerMoved);

        NativeSmoke.XTestFakeButtonEvent(s_display, 1, 1, 0);
        NativeSmoke.XTestFakeButtonEvent(s_display, 1, 0, 0);
        NativeSmoke.XSync(s_display, 0);
        Program.Check(WaitFor(() => s_events.PointerPressed >= 1 && s_events.PointerReleased >= 1, 3000),
            "3.3 button press and release are delivered",
            "pressed=" + s_events.PointerPressed + " released=" + s_events.PointerReleased);

        double scale = s_window.RenderScale > 0 ? s_window.RenderScale : 1;
        double expectedX = 100 / scale, expectedY = 80 / scale;
        Program.Check(Math.Abs(s_events.LastPointer.X - expectedX) <= 1.5 && Math.Abs(s_events.LastPointer.Y - expectedY) <= 1.5,
            "3.4 pointer position is reported in logical window coordinates",
            s_events.LastPointer.X.ToString("0.#", CultureInfo.InvariantCulture) + "," + s_events.LastPointer.Y.ToString("0.#", CultureInfo.InvariantCulture) +
            " expected " + expectedX.ToString("0.#", CultureInfo.InvariantCulture) + "," + expectedY.ToString("0.#", CultureInfo.InvariantCulture));

        NativeSmoke.XSetInputFocus(s_display, s_window.Handle, NativeSmoke.RevertToParent, 0);
        NativeSmoke.XSync(s_display, 0);
        WaitFor(() => s_events.FocusChanges >= 1, 2000);
        byte keycode = NativeSmoke.XKeysymToKeycode(s_display, 0x61); // XK_a
        Program.Check(keycode != 0, "3.5 XKeysymToKeycode maps XK_a", "keycode=" + keycode);
        NativeSmoke.XTestFakeKeyEvent(s_display, keycode, 1, 0);
        NativeSmoke.XTestFakeKeyEvent(s_display, keycode, 0, 0);
        NativeSmoke.XSync(s_display, 0);
        Program.Check(WaitFor(() => s_events.KeyDowns >= 1 && s_events.KeyUps >= 1, 3000),
            "3.6 key press and release are delivered",
            "down=" + s_events.KeyDowns + " up=" + s_events.KeyUps);
        Program.Check(s_events.LastKey == PhysicalKey.KeyA, "3.7 the key is translated to PhysicalKey.KeyA", s_events.LastKey.ToString());
    }

    static void CheckDesktopLayer()
    {
        var overlayEvents = new SmokeEvents();
        NativeSmoke.XTranslateCoordinates(s_display, s_window.Handle, NativeSmoke.XDefaultRootWindow(s_display),
            0, 0, out int x, out int y, out _);
        double scale = s_window.RenderScale;
        var overlay = Ui(() =>
        {
            var window = Program.NewWindow(new WindowOptions
            {
                Title = "AwAUI X11 overlay",
                Size = new Size(200, 140),
                Position = new Point((float)(x / scale), (float)(y / scale)),
                DesktopLayer = new DesktopLayerOptions(),
                InputRegion = new WindowInputRegion(new Rect(60, 40, 32, 32)),
            });
            s_windows.Add(window);
            window.Events = overlayEvents;
            window.Show();
            return window;
        });
        Program.Check(WaitFor(() => Ui(() => overlay.IsVisible), 3000), "3.8 desktop window mapped");
        Program.Check(overlay.Capabilities.HasFlag(WindowCapabilities.DesktopLayer)
            && !s_window.Capabilities.HasFlag(WindowCapabilities.DesktopLayer), "3.9 layer role is opt-in");
        bool input = overlay.Capabilities.HasFlag(WindowCapabilities.InputRegion);
        Program.Check(input, "3.10 X Shape input is available");
        if (!input) return;

        void Click(int left, int top, SmokeEvents target, string description)
        {
            int before = target.PointerPressed;
            NativeSmoke.XTestFakeMotionEvent(s_display, -1, x + (int)(left * scale), y + (int)(top * scale), 0);
            NativeSmoke.XTestFakeButtonEvent(s_display, 1, 1, 0);
            NativeSmoke.XTestFakeButtonEvent(s_display, 1, 0, 0);
            NativeSmoke.XSync(s_display, 0);
            Program.Check(WaitFor(() => target.PointerPressed == before + 1, 2000), description);
        }

        Click(20, 20, s_events, "3.11 outside the input region reaches the underlying window");
        Click(75, 55, overlayEvents, "3.12 inside the input region reaches the overlay");
        Ui(() => overlay.SetInputRegion(WindowInputRegion.Empty));
        Click(75, 55, s_events, "3.13 an empty region passes all input through");
        Ui(() => overlay.SetInputRegion(null));
        Click(20, 20, overlayEvents, "3.14 null restores the default region");
        Ui(() => overlay.Close());
    }

    // ------------------------------------------------------------------ 4

    static void CheckResize()
    {
        NativeSmoke.XResizeWindow(s_display, s_window.Handle, 400, 300);
        NativeSmoke.XSync(s_display, 0);
        Program.Check(WaitFor(() => s_window.ClientPixelSize.Width == 400 && s_window.ClientPixelSize.Height == 300, 3000),
            "4.1 XResizeWindow updates the client size",
            s_window.ClientPixelSize.Width.ToString(CultureInfo.InvariantCulture) + "x" + s_window.ClientPixelSize.Height.ToString(CultureInfo.InvariantCulture));
        Program.Check(s_events.Resizes >= 1, "4.2 OnResized is raised", "resizes=" + s_events.Resizes);
    }

    // CI 的 Xvfb 没有窗口管理器。在第二条连接上监听根窗口，直接检查发给 WM 的请求。
    static void CheckMaximizeRequests()
    {
        ulong root = NativeSmoke.XDefaultRootWindow(s_display);
        ulong state = NativeSmoke.XInternAtom(s_display, "_NET_WM_STATE", 0);
        ulong vert = NativeSmoke.XInternAtom(s_display, "_NET_WM_STATE_MAXIMIZED_VERT", 0);
        ulong horz = NativeSmoke.XInternAtom(s_display, "_NET_WM_STATE_MAXIMIZED_HORZ", 0);

        NativeSmoke.XSelectInput(s_display, root, NativeSmoke.SubstructureNotifyMask);
        NativeSmoke.XSync(s_display, 0);
        try
        {
            Check(WindowState.Maximized, 1, "4.3 maximize adds both axes in one message");
            Check(WindowState.Normal, 0, "4.4 restore removes both axes in one message");
            Check(WindowState.Maximized, 1, "4.5 maximize again adds both axes in one message");
            Check(WindowState.FullScreen, 0, "4.6 fullscreen removes both axes in one message");
        }
        finally
        {
            NativeSmoke.XSelectInput(s_display, root, 0);
            Ui(() => s_window.SetWindowState(WindowState.Normal));
        }

        void Check(WindowState requested, long action, string description)
        {
            Ui(() =>
            {
                s_window.SetWindowState(requested);
                NativeSmoke.XSync(s_window.DisplayHandle, 0);
            });

            int count = 0;
            bool paired = false;
            while (NativeSmoke.XCheckTypedWindowEvent(s_display, s_window.Handle, NativeSmoke.ClientMessage, out var e) != 0)
            {
                if (e.MessageType != state || (e.First != vert && e.First != horz)) continue;
                count++;
                paired = e.Format == 32 && e.Action == action
                    && e.Second == (e.First == vert ? horz : vert);
            }
            Program.Check(count == 1 && paired, description, "messages=" + count);
        }
    }

    // ------------------------------------------------------------------ 5

    static void CheckClipboard()
    {
        const string text = "hello 世界 — AwAUI clipboard";
        var clipboard = Program.s_platform.Clipboard;
        bool set;
        try
        {
            var task = clipboard.SetTextAsync(text);
            set = task.Wait(5000) && task.Result;
        }
        catch (Exception e)
        {
            set = false;
            Program.Warn("SetTextAsync threw " + e.GetType().Name + ": " + e.Message);
        }
        Program.Check(set, "5.1 SetTextAsync takes CLIPBOARD ownership");

        string? roundTrip = null;
        try
        {
            var task = clipboard.GetTextAsync();
            if (task.Wait(5000)) roundTrip = task.Result;
        }
        catch (Exception e)
        {
            Program.Warn("GetTextAsync threw " + e.GetType().Name + ": " + e.Message);
        }
        Program.Check(roundTrip == text, "5.2 GetTextAsync returns the same text", roundTrip ?? "<null>");
    }

    // ------------------------------------------------------------------ 6

    static void CheckDesktopIntegrations()
    {
        var provider = Ui(() => Program.s_platform.GetService<TrayIconProvider>());
        if (provider is not null)
        {
            try
            {
                var icon = Ui(() => provider.Create());
                Program.Check(icon is not null, "6.1 TrayIconProvider.Create returns an icon");
                Ui(() =>
                {
                    icon!.ToolTip = "AwAUI smoke";
                    icon.IsVisible = true;
                });
                Program.Check(true, "6.2 setting tooltip and visibility does not throw");
                if (!icon!.IsVisible) Program.Warn("tray managed by a system tray host is not available in this X server");
                Ui(() => icon.Dispose());
            }
            catch (Exception e)
            {
                Program.Check(false, "6.1 TrayIconProvider.Create returns an icon", e.GetType().Name + ": " + e.Message);
            }
        }

        var owner = Ui(() =>
        {
            var w = Program.NewWindow(new WindowOptions
            {
                Title = "AwAUI smoke owner",
                Size = new Size(220, 160),
                Position = new Point(420, 40),
            });
            s_windows.Add(w);
            w.Show();
            return w;
        });
        var childEvents = new SmokeEvents();
        var child = Ui(() =>
        {
            var w = Program.NewWindow(new WindowOptions
            {
                Title = "AwAUI smoke modal child",
                Size = new Size(160, 120),
                Owner = owner,
                IsModal = true,
            });
            w.Events = childEvents;
            s_windows.Add(w);
            w.Show();
            return w;
        });
        Program.Check(child.Handle != 0 && child.Handle != owner.Handle, "6.3 modal child window is created");

        bool expectA11y = Environment.GetEnvironmentVariable("AWAUI_EXPECT_A11Y") == "1";
        if (expectA11y)
        {
            Program.Check(s_window.Accessibility is not null, "6.4 AT-SPI bridge connects to the accessibility bus");
            Thread.Sleep(2500); // 给外部 Registry 查询留出窗口（AWAUI_EXPECT_A11Y=1 时才等）
        }
        else
            Program.Warn("AT-SPI bridge check skipped (set AWAUI_EXPECT_A11Y=1 with dbus-run-session and at-spi2-core)");

        Ui(() => owner.Close());
        Program.Check(WaitFor(() => childEvents.Closed == 1, 3000), "6.5 closing the owner also closes the modal child",
            "childClosed=" + childEvents.Closed);
    }

    // ------------------------------------------------------------------ 7

    static void CloseEverything()
    {
        // 关闭最后一个窗口会退出消息循环，故在同一个 UI 回调内清理剩余窗口。
        Ui(() =>
        {
            foreach (var window in s_windows) window.Close();
        });
        s_windows.Clear();
    }

    // ------------------------------------------------------------------ helpers

    internal static void Ui(Action action) => Ui(() => { action(); return 0; });

    internal static T Ui<T>(Func<T> action)
    {
        if (Program.HoldsUiThread) return action();
        using var done = new ManualResetEventSlim(false);
        T result = default!;
        Exception? error = null;
        Program.s_platform.Dispatcher.Post(() =>
        {
            try { result = action(); }
            catch (Exception e) { error = e; }
            finally { done.Set(); }
        });
        if (!done.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("the UI thread did not process the posted action");
        if (error is not null) throw new InvalidOperationException("UI action failed: " + error.Message, error);
        return result;
    }

    internal static bool WaitFor(Func<bool> condition, int milliseconds)
    {
        long deadline = Environment.TickCount64 + milliseconds;
        while (Environment.TickCount64 < deadline)
        {
            if (condition()) return true;
            Thread.Sleep(10);
        }
        return condition();
    }
}
