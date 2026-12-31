// AwAUI Win32 后端冒烟测试：在真实 Windows 上驱动「只编译过、从未运行过」的原生代码。
//
// 覆盖：
//   1. 平台 + 窗口生命周期、帧缓冲、窗口服务
//   2. 平台服务：显示器、平台设置、剪贴板（文本 / HTML / 文件 / 图片）、启动器 / 存储 / 托盘工厂
//   3. OLE 拖放：手写 IDataObject vtable、OleSetClipboard/OleGetClipboard 往返、IEnumFORMATETC、
//      IDropTarget vtable（DragEnter/DragOver/DragLeave/Drop）、RegisterDragDrop/RevokeDragDrop
//   4. UI Automation：WM_GETOBJECT + 手写 provider vtable，用一个 PowerShell UIA 客户端进程
//      遍历树、读属性、调用 Invoke/Toggle/Value/RangeValue/ExpandCollapse 模式
//   5. 原生菜单栏：GetMenu / GetMenuItemInfo / WM_COMMAND / 重建（禁用、勾选、改文本）
//   6. 托盘图标：Shell_NotifyIconW、WM_AWAUI_TRAY 点击路由、HICON 转换
//   7. 所有者 / 模态窗口：EnableWindow(owner,false)、CenterOwner、关闭后恢复
//
// 用法（在 Windows 上）：dotnet run --project tests\AwAUI.Win32.Smoke\AwAUI.Win32.Smoke.csproj -c Debug
// 任一检查失败时退出码非零。SSH 会话没有交互桌面：窗口能创建但看不到；托盘图标可能因没有
// explorer 通知区域而无法出现（打印警告，不算失败）。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Win32;
using AwAUI.Win32.Interop;
using static AwAUI.Win32.Interop.Const;

namespace AwAUI.Win32.Smoke;

internal static unsafe class Program
{
    static Win32Platform s_platform = null!;
    static int s_passes;
    static readonly List<string> s_failures = new();

    static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("AwAUI.Win32.Smoke 只能在 Windows 上运行。");
            return 2;
        }

        int exitCode = 3;
        var thread = new Thread(() =>
        {
            try
            {
                RunAll();
                exitCode = s_failures.Count == 0 ? 0 : 1;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("smoke harness crashed: " + e);
                exitCode = 3;
            }
        })
        {
            IsBackground = false,
            Name = "AwAUI Win32 smoke UI",
        };
        // OLE 拖放要求 STA；Win32Platform 必须在将要运行消息循环的线程上创建。
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Console.WriteLine();
        Console.WriteLine($"=== {s_passes} passed, {s_failures.Count} failed ===");
        if (s_failures.Count > 0)
        {
            Console.WriteLine("failures:");
            foreach (string failure in s_failures) Console.WriteLine("  - " + failure);
        }
        return exitCode;
    }

    static Win32Window NewWindow(WindowOptions options) => (Win32Window)s_platform.CreateWindow(options);

    static void RunAll()
    {
        Console.WriteLine($"AwAUI Win32 smoke  os={Environment.OSVersion}  x64={Environment.Is64BitProcess}  session={Process.GetCurrentProcess().SessionId}");

        s_platform = new Win32Platform();
        Console.WriteLine($"platform={s_platform.Name} OLE={s_platform.OleAvailable} messageWindow=0x{s_platform.MessageWindow:X}");

        Section("1. window lifecycle & surface", CheckWindowLifecycle);
        Section("2. platform services", CheckPlatformServices);
        Section("3. OLE drag and drop (hand-written COM vtables)", CheckOleDragAndDrop);
        Section("4. UI Automation provider (WM_GETOBJECT + hand-written vtables)", CheckUiAutomation);
        Section("5. native menu bar", CheckNativeMenu);
        Section("6. tray icon", CheckTrayIcon);
        Section("7. owner / modal windows", CheckOwnerModal);
        Section("8. LCD text opt-in", CheckLcdTextOptIn);
        Section("9. share (WinRT DataTransferManager, hand-written vtables)", CheckShare);
        Section("10. notifications (WinRT Toast, unpackaged AUMID, COM CustomActivator)", CheckNotifications);
        Section("11. ExcludeFromCapture geometry preservation (#315)", CheckExcludeFromCapture);
        Section("12. ExtendClientArea Snap Layouts top inset & hit-test (#289)", CheckExtendClientAreaSnapLayouts);

        // 关掉所有剩余窗口
        while (s_platform.Windows.Count > 0)
        {
            s_platform.Windows[0].Close();
            Pump(50);
        }

        // 配对惰性 OleInitialize（正常由 Run() 结束消息循环时完成）。
        if (s_platform.OleAvailable)
        {
            try { Ole32.OleUninitialize(); }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        }
    }

    static void CheckExcludeFromCapture()
    {
        using var win = NewWindow(new WindowOptions
        {
            Title = "AwAUI ExcludeFromCapture smoke",
            Size = new Size(480, 320),
            StartupLocation = WindowStartupLocation.CenterScreen,
        });
        var events = new SmokeEvents();
        win.Events = events;
        if (!win.Capabilities.HasFlag(WindowCapabilities.ExcludeFromCapture))
        {
            Console.WriteLine("    [SKIP] 11.1 ExcludeFromCapture unsupported on this Windows build");
            return;
        }

        win.Show();
        Pump(80);
        var surface = (IWin32WindowSurface)win.Surface;

        // 1. 可见普通窗口：false -> true -> false 须保持客户区/外框尺寸不变、不派发伪造 OnResized、递增呈现重置代次并实际触发客户区尺寸变化
        RECT rectBefore;
        NativeSmoke.GetWindowRect(win.Handle, &rectBefore);
        var clientBefore = win.ClientPixelSize;
        int resizesBefore = events.Resizes;
        long genBefore = surface.PresentationResetGeneration;
        long nudgesBefore = win.DisplayAffinityGeometryNudgeCount;

        Check(win.SetExcludeFromCapture(true), "11.1 SetExcludeFromCapture(true) succeeds on visible window");
        Check(win.SetExcludeFromCapture(false), "11.2 SetExcludeFromCapture(false) succeeds on visible window");
        Pump(50);

        RECT rectAfter;
        NativeSmoke.GetWindowRect(win.Handle, &rectAfter);
        Check(rectAfter.Width == rectBefore.Width && rectAfter.Height == rectBefore.Height,
            "11.3 normal window outer size preserved after display-affinity nudge",
            $"before={rectBefore.Width}x{rectBefore.Height} after={rectAfter.Width}x{rectAfter.Height}");
        Check(win.ClientPixelSize == clientBefore,
            "11.4 normal window client size preserved after display-affinity nudge",
            $"before={clientBefore} after={win.ClientPixelSize}");
        Check(events.Resizes == resizesBefore,
            "11.5 transient display-affinity nudge emits no spurious OnResized callbacks",
            $"before={resizesBefore} after={events.Resizes}");
        Check(surface.PresentationResetGeneration >= genBefore + 2,
            "11.6 PresentationResetGeneration incremented for both transitions",
            $"before={genBefore} after={surface.PresentationResetGeneration}");
        Check(win.DisplayAffinityGeometryNudgeCount >= nudgesBefore + 2,
            "11.6b normal display-affinity nudge observed real transient client size change",
            $"before={nudgesBefore} after={win.DisplayAffinityGeometryNudgeCount}");

        // 2. 最大化窗口：切换后仍保持最大化与原尺寸，不派发伪造 OnResized，且客户区尺寸在中间确实发生过变化（#346）
        win.SetWindowState(WindowState.Maximized);
        Pump(80);
        NativeSmoke.GetWindowRect(win.Handle, &rectBefore);
        clientBefore = win.ClientPixelSize;
        resizesBefore = events.Resizes;
        nudgesBefore = win.DisplayAffinityGeometryNudgeCount;

        Check(win.SetExcludeFromCapture(true), "11.7 SetExcludeFromCapture(true) succeeds on maximized window");
        Check(win.SetExcludeFromCapture(false), "11.8 SetExcludeFromCapture(false) succeeds on maximized window");
        Pump(50);

        NativeSmoke.GetWindowRect(win.Handle, &rectAfter);
        Check(win.WindowState == WindowState.Maximized, "11.9 maximized window remains maximized after nudge", win.WindowState.ToString());
        Check(rectAfter.Width == rectBefore.Width && rectAfter.Height == rectBefore.Height && win.ClientPixelSize == clientBefore,
            "11.10 maximized window geometry preserved after nudge",
            $"win={rectAfter.Width}x{rectAfter.Height} client={win.ClientPixelSize}");
        Check(events.Resizes == resizesBefore,
            "11.11 maximized display-affinity nudge emits no spurious OnResized callbacks",
            $"before={resizesBefore} after={events.Resizes}");
        Check(win.DisplayAffinityGeometryNudgeCount >= nudgesBefore + 2,
            "11.11b maximized display-affinity nudge observed real transient client size change (#346)",
            $"before={nudgesBefore} after={win.DisplayAffinityGeometryNudgeCount}");

        // 3. 隐藏期间切换：延迟到再次 Show() 后补做轻推并递增 PresentationResetGeneration
        win.SetWindowState(WindowState.Normal);
        Pump(60);
        win.Hide();
        Pump(40);
        Check(win.SetExcludeFromCapture(true), "11.12 SetExcludeFromCapture(true) succeeds while hidden");
        long genWhileHidden = surface.PresentationResetGeneration;
        long nudgesWhileHidden = win.DisplayAffinityGeometryNudgeCount;
        win.Show();
        Pump(80);
        Check(surface.PresentationResetGeneration > genWhileHidden,
            "11.13 deferred display-affinity nudge runs and resets presentation after Show()",
            $"hidden={genWhileHidden} shown={surface.PresentationResetGeneration}");
        Check(win.DisplayAffinityGeometryNudgeCount > nudgesWhileHidden,
            "11.13b deferred display-affinity nudge observed real transient client size change after Show()",
            $"hidden={nudgesWhileHidden} shown={win.DisplayAffinityGeometryNudgeCount}");
        Check(win.SetExcludeFromCapture(false), "11.14 SetExcludeFromCapture(false) restores default affinity");
        win.Close();
        Pump(50);
    }

    static void CheckExtendClientAreaSnapLayouts()
    {
        bool isWin11 = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
        int expectedNormalTopInset = Win32WindowChromeLogic.ComputeNormalTopBorderInset(isWin11);

        using var win = NewWindow(new WindowOptions
        {
            Title = "AwAUI ExtendClientArea Snap Layouts smoke",
            Size = new Size(720, 440),
            MinWidth = 330,
            MinHeight = 250,
            Resizable = true,
            StartupLocation = WindowStartupLocation.CenterScreen,
            Decorations = WindowDecorations.ExtendClientArea,
        });
        win.NonClientHitTest = pt =>
        {
            var size = win.ClientSize;
            if (pt.X >= size.Width - 92f && pt.X < size.Width - 46f && pt.Y >= 0f && pt.Y < 42f)
                return WindowHitTestKind.MaximizeButton;
            if (pt.Y >= 0f && pt.Y < 42f)
                return WindowHitTestKind.Caption;
            return WindowHitTestKind.Default;
        };

        win.Show();
        Pump(80);

        // 1. 普通态：Windows 11 必须保留 1px 顶部非客户区留白（clientTop - windowTop == 1），Windows 10 为 0；
        //    WM_NCCALCSIZE(wParam=0) 与实际客户区一致，且自定义最大化按钮在中心与上缘均返回 HTMAXBUTTON。
        RECT winRect;
        NativeSmoke.GetWindowRect(win.Handle, &winRect);
        var clientOrigin = new POINT { X = 0, Y = 0 };
        User32.ClientToScreen(win.Handle, &clientOrigin);
        int actualNormalTopInset = clientOrigin.Y - winRect.Top;
        Check(actualNormalTopInset == expectedNormalTopInset,
            "12.1 normal ExtendClientArea top non-client inset matches OS expectation",
            $"isWin11={isWin11} expected={expectedNormalTopInset} actual={actualNormalTopInset}");

        RECT probeRect = winRect;
        User32.SendMessageW(win.Handle, WM_NCCALCSIZE, IntPtr.Zero, (IntPtr)(&probeRect));
        Check(probeRect.Top - winRect.Top == expectedNormalTopInset,
            "12.2 WM_NCCALCSIZE(wParam=0) matches normal top inset",
            $"expected={expectedNormalTopInset} actual={probeRect.Top - winRect.Top}");

        double scale = win.RenderScale;
        int maxBtnScreenX = clientOrigin.X + (int)Math.Round((win.ClientSize.Width - 69.0) * scale);
        int maxBtnCenterY = clientOrigin.Y + (int)Math.Round(21.0 * scale);
        int maxBtnTopEdgeY = clientOrigin.Y + 1;
        IntPtr htNormalCenter = User32.SendMessageW(win.Handle, WM_NCHITTEST, IntPtr.Zero,
            Win32WindowChromeLogic.PackScreenPointLParam(maxBtnScreenX, maxBtnCenterY));
        IntPtr htNormalTopEdge = User32.SendMessageW(win.Handle, WM_NCHITTEST, IntPtr.Zero,
            Win32WindowChromeLogic.PackScreenPointLParam(maxBtnScreenX, maxBtnTopEdgeY));
        Check((int)(long)htNormalCenter == HTMAXBUTTON,
            "12.3 normal WM_NCHITTEST over maximize button center returns HTMAXBUTTON",
            $"ht={(long)htNormalCenter}");
        Check((int)(long)htNormalTopEdge == HTMAXBUTTON,
            "12.4 normal WM_NCHITTEST over maximize button top edge returns HTMAXBUTTON",
            $"ht={(long)htNormalTopEdge}");

        if (expectedNormalTopInset > 0)
        {
            IntPtr htOuterTop = User32.SendMessageW(win.Handle, WM_NCHITTEST, IntPtr.Zero,
                Win32WindowChromeLogic.PackScreenPointLParam(maxBtnScreenX, winRect.Top));
            Check((int)(long)htOuterTop == HTTOP,
                "12.5 normal WM_NCHITTEST on 1px outer top frame returns HTTOP",
                $"ht={(long)htOuterTop}");
        }

        // 2. 最大化态：clientOrigin.Y > winRect.Top 且最大化按钮仍返回 HTMAXBUTTON
        win.SetWindowState(WindowState.Maximized);
        Pump(80);
        NativeSmoke.GetWindowRect(win.Handle, &winRect);
        clientOrigin = new POINT { X = 0, Y = 0 };
        User32.ClientToScreen(win.Handle, &clientOrigin);
        Check(clientOrigin.Y > winRect.Top,
            "12.6 maximized ExtendClientArea preserves positive top frame offset above work area",
            $"winTop={winRect.Top} clientTop={clientOrigin.Y}");
        int maxStateBtnX = clientOrigin.X + (int)Math.Round((win.ClientSize.Width - 69.0) * win.RenderScale);
        int maxStateBtnY = clientOrigin.Y + (int)Math.Round(21.0 * win.RenderScale);
        IntPtr htMaximized = User32.SendMessageW(win.Handle, WM_NCHITTEST, IntPtr.Zero,
            Win32WindowChromeLogic.PackScreenPointLParam(maxStateBtnX, maxStateBtnY));
        Check((int)(long)htMaximized == HTMAXBUTTON,
            "12.7 maximized WM_NCHITTEST over maximize button returns HTMAXBUTTON",
            $"ht={(long)htMaximized}");

        // 3. 从最大化还原回普通态：顶部留白与 HTMAXBUTTON 命中必须保持一致
        win.SetWindowState(WindowState.Normal);
        Pump(80);
        NativeSmoke.GetWindowRect(win.Handle, &winRect);
        clientOrigin = new POINT { X = 0, Y = 0 };
        User32.ClientToScreen(win.Handle, &clientOrigin);
        int restoredTopInset = clientOrigin.Y - winRect.Top;
        Check(restoredTopInset == expectedNormalTopInset,
            "12.8 restored ExtendClientArea keeps expected normal top inset",
            $"expected={expectedNormalTopInset} actual={restoredTopInset}");
        int restoredBtnX = clientOrigin.X + (int)Math.Round((win.ClientSize.Width - 69.0) * win.RenderScale);
        int restoredBtnY = clientOrigin.Y + (int)Math.Round(21.0 * win.RenderScale);
        IntPtr htRestored = User32.SendMessageW(win.Handle, WM_NCHITTEST, IntPtr.Zero,
            Win32WindowChromeLogic.PackScreenPointLParam(restoredBtnX, restoredBtnY));
        Check((int)(long)htRestored == HTMAXBUTTON,
            "12.9 restored WM_NCHITTEST over maximize button returns HTMAXBUTTON",
            $"ht={(long)htRestored}");

        win.Close();
        Pump(50);
    }

    static void CheckShare()
    {
        var service = s_platform.GetService<IShareService>();
        Check(service is Win32ShareService, "9.1 GetService<IShareService> returns the Win32 share service", service?.GetType().FullName);
        if (service is not Win32ShareService share) return;
        Check(share.IsSupported, "9.2 IDataTransferManagerInterop activation factory is available");
        if (!share.IsSupported) return;

        // DataPackage 的 vtable 槽位：写入标题 / 文本 / 链接后从同一个包读回
        IntPtr inspectable = IntPtr.Zero, package = IntPtr.Zero, props = IntPtr.Zero, view = IntPtr.Zero;
        try
        {
            Check(WinRt.TryActivate("Windows.ApplicationModel.DataTransfer.DataPackage", out inspectable), "9.3 RoActivateInstance(DataPackage)");
            Check(WinRt.TryQueryInterface(inspectable, new Guid("61EBF5C7-EFEA-4346-9554-981D7E198FFE"), out package), "9.4 QueryInterface(IDataPackage)");
            if (package == IntPtr.Zero) return;

            var request = new ShareRequest { Title = "Smoke share", Text = "hello from AwAUI", Uri = new Uri("https://example.com/awaui") };
            Check(Win32ShareService.FillPackage(package, request), "9.5 FillPackage writes title, text and web link");

            var getProperties = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)package)[7];
            IntPtr p;
            int hr = getProperties(package, &p);
            props = p;
            string? title = hr >= 0 ? WinRt.GetHString(props, 6) : null; // IDataPackagePropertySet.get_Title
            Check(title == "Smoke share", "9.6 package title reads back", $"hr=0x{hr:X8} title={title}");

            var getView = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)package)[6];
            IntPtr v;
            hr = getView(package, &v);
            view = v;
            Check(hr >= 0 && view != IntPtr.Zero, "9.7 IDataPackage.GetView", $"hr=0x{hr:X8}");
            if (view != IntPtr.Zero)
            {
                Check(ViewContains(view, "Text"), "9.8 view contains the Text format");
                Check(ViewContains(view, "UniformResourceLocatorW"), "9.9 view contains the web link format");
            }
        }
        finally
        {
            WinRt.Release(view);
            WinRt.Release(props);
            WinRt.Release(package);
            WinRt.Release(inspectable);
        }

        // 真实 HWND 上的 GetForWindow + add_DataRequested（不调用 ShowShareUIForWindow，避免在 CI 上弹出界面）
        using var win = NewWindow(new WindowOptions { Size = new Size(240, 160) });
        win.Show();
        Pump(50);
        Check(share.Register(win.Handle), "9.10 GetForWindow + add_DataRequested on a real window");
        Check(!share.ShareAsync(new ShareRequest { Files = new StorageFile[] { new Win32StorageFile(@"C:\x.txt") } }).Result,
            "9.11 file-only requests are rejected without touching WinRT");
        win.Close();
        Pump(50);
    }

    static void CheckNotifications()
    {
        DesktopServices.AppId = "AwAUI.Win32.Smoke";
        DesktopServices.AppDisplayName = "AwAUI Win32 Smoke";

        var service = s_platform.Notifications;
        Check(service is Win32NotificationService, "10.1 Platform.Notifications returns Win32NotificationService", service?.GetType().FullName);
        if (service is not Win32NotificationService winNotif) return;

        var (aumid, isPackaged) = winNotif.ResolveIdentity();
        Check(!string.IsNullOrWhiteSpace(aumid), "10.2 ResolveIdentity produces a non-empty AUMID", $"aumid={aumid} packaged={isPackaged}");
        if (!isPackaged)
        {
            Check(winNotif.IsActivatorRegistered, "10.3 COM CustomActivator registered via CoRegisterClassObject");
        }

        var req = new NotificationRequest { Id = "smoke-notif-1", Title = "AwAUI Smoke", Body = "Toast verification", Silent = true };
        req.Actions.Add(new NotificationAction("ok", "OK"));
        string? shownId = winNotif.ShowAsync(req).GetAwaiter().GetResult();
        Check(shownId == "smoke-notif-1", "10.4 ShowAsync returns requested notification id", $"id={shownId}");
        Pump(50);

        bool removed = winNotif.TryRemoveWinRtToast("smoke-notif-1");
        Check(removed, "10.5 TryRemoveWinRtToast (IToastNotificationHistory slot 8) succeeds");
        winNotif.CloseAsync("smoke-notif-1").GetAwaiter().GetResult();
        winNotif.ClearAllAsync().GetAwaiter().GetResult();
        Pump(50);
    }

    static bool ViewContains(IntPtr view, string formatId)
    {
        IntPtr h = WinRt.CreateHString(formatId);
        try
        {
            byte value;
            var contains = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, byte*, int>)(*(IntPtr**)view)[10]; // IDataPackageView.Contains
            return contains(view, h, &value) >= 0 && value != 0;
        }
        finally { WinRt.DeleteHString(h); }
    }

    static void CheckLcdTextOptIn()
    {
        using var gray = NewWindow(new WindowOptions { Size = new Size(200, 120) });
        Check(gray.Surface.GetFeature<ISoftwareLcdTextSurface>() is null, "8.1 grayscale windows never opt in to LCD");

        using var automatic = NewWindow(new WindowOptions
        {
            Size = new Size(200, 120),
            StartupLocation = WindowStartupLocation.CenterScreen,
            TextAntialiasing = TextAntialiasingMode.Auto,
        });
        var lcd = automatic.Surface.GetFeature<ISoftwareLcdTextSurface>();
        // 实际几何取决于系统配置、显示器与 CI 会话，Unknown 也是合法值。
        Check(lcd is not null, "8.2 Auto exposes the software LCD surface feature", lcd?.LcdPixelGeometry.ToString());

        using var transparent = NewWindow(new WindowOptions
        {
            Size = new Size(200, 120),
            TransparentBackground = true,
            TextAntialiasing = TextAntialiasingMode.Auto,
        });
        Check(transparent.Surface.GetFeature<ISoftwareLcdTextSurface>()?.LcdPixelGeometry == LcdPixelGeometry.Unknown,
            "8.3 transparent windows always fall back to grayscale");
    }

    // ------------------------------------------------------------------ 1

    static void CheckWindowLifecycle()
    {
        var events = new SmokeEvents();
        var win = NewWindow(new WindowOptions
        {
            Title = "AwAUI smoke window",
            Size = new Size(640, 480),
            StartupLocation = WindowStartupLocation.CenterScreen,
        });
        win.Events = events;
        Check(win.Handle != IntPtr.Zero, "1.1 CreateWindowExW returns a handle", $"hwnd=0x{win.Handle:X}");
        Check(NativeSmoke.IsWindow(win.Handle) != 0, "1.2 IsWindow on the new handle");

        win.Show();
        Pump(100);
        Check(events.Frames > 0 || events.Resizes >= 0, "1.3 Show pumps messages without crashing",
            $"frames={events.Frames} resizes={events.Resizes}");

        var framebuffer = win.Surface as IFramebufferSurface;
        Check(framebuffer is not null, "1.4 Surface implements IFramebufferSurface", win.Surface.GetType().FullName);
        if (framebuffer is not null)
        {
            using var locked = framebuffer.Lock();
            Check(locked.Size.Width > 0 && locked.Size.Height > 0, "1.5 locked framebuffer has a non-empty size",
                $"{locked.Size.Width}x{locked.Size.Height} rowBytes={locked.RowBytes} format={locked.Format}");
            Check(locked.Address != IntPtr.Zero, "1.6 locked framebuffer address is non-null",
                $"0x{locked.Address:X}");
        }

        Check(win.RenderScale > 0 && !double.IsInfinity(win.RenderScale), "1.7 RenderScale is finite and positive",
            win.RenderScale.ToString("0.###", CultureInfo.InvariantCulture));
        Check(win.ClientSize.Width > 0 && win.ClientSize.Height > 0, "1.8 client size is non-empty",
            win.ClientSize.ToString());

        Check(ReferenceEquals(win.Screens, s_platform.Screens), "1.9 window exposes platform Screens");
        Check(ReferenceEquals(win.Clipboard, s_platform.Clipboard), "1.10 window exposes platform Clipboard");
        Check(ReferenceEquals(win.StorageProvider, s_platform.StorageProvider), "1.11 window exposes platform StorageProvider");
        Check(ReferenceEquals(win.Launcher, s_platform.Launcher), "1.12 window exposes platform Launcher");
        Check(win.GetFeature<NativeMenuBar>() is Win32NativeMenuBar, "1.13 GetFeature<NativeMenuBar> returns the Win32 menu bar");
        if (s_platform.OleAvailable)
            Check(win.GetFeature<DragSource>() is Win32DragSource, "1.14 GetFeature<DragSource> returns the Win32 drag source");
        else
            Console.WriteLine("    [SKIP] 1.14 drag source: OLE not available on this thread");

        win.Close();
        Pump(100);
        Check(win.Handle == IntPtr.Zero, "1.15 Close destroys the window (handle cleared)");
        Check(events.Closed == 1, "1.16 OnClosed raised exactly once", $"closed={events.Closed}");

        // Issue #2: WindowOptions.Icon 必须通过 WM_SETICON (0x0080) 应用到 ICON_BIG 与 ICON_SMALL
        Check(WM_GETICON == 0x007Fu && WM_SETICON == 0x0080u, "1.17 WM_GETICON / WM_SETICON constants match winuser.h",
            $"WM_GETICON=0x{WM_GETICON:X4} WM_SETICON=0x{WM_SETICON:X4}");
        using var iconBitmap = CreateTestIconBitmap(64, 64);
        var iconWin = NewWindow(new WindowOptions
        {
            Title = "AwAUI icon smoke window",
            Size = new Size(320, 240),
            Icon = iconBitmap,
        });
        iconWin.Show();
        Pump(80);
        IntPtr bigIcon = User32.SendMessageW(iconWin.Handle, WM_GETICON, new IntPtr(ICON_BIG), IntPtr.Zero);
        IntPtr smallIcon = User32.SendMessageW(iconWin.Handle, WM_GETICON, new IntPtr(ICON_SMALL), IntPtr.Zero);
        Check(bigIcon != IntPtr.Zero, "1.18 WM_GETICON(ICON_BIG) returns non-zero HICON", $"hIcon=0x{bigIcon:X}");
        Check(smallIcon != IntPtr.Zero, "1.19 WM_GETICON(ICON_SMALL) returns non-zero HICON", $"hIcon=0x{smallIcon:X}");
        iconWin.Close();
        Pump(80);
        Check(iconWin.Handle == IntPtr.Zero, "1.20 icon window closes cleanly");
    }

    static Bitmap CreateTestIconBitmap(int width, int height)
    {
        var rgba = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 4;
                bool border = x < 4 || y < 4 || x >= width - 4 || y >= height - 4;
                rgba[i] = border ? (byte)56 : (byte)15;
                rgba[i + 1] = border ? (byte)189 : (byte)23;
                rgba[i + 2] = border ? (byte)248 : (byte)42;
                rgba[i + 3] = (x == 0 && y == 0) ? (byte)0 : (byte)255;
            }
        }
        return Bitmap.FromRgbaUnpremultiplied(rgba, new PixelSize(width, height));
    }

    // ------------------------------------------------------------------ 2

    static void CheckPlatformServices()
    {
        var screens = s_platform.Screens;
        Check(screens is Win32Screens, "2.1 Screens service type", screens?.GetType().Name);
        var all = screens!.All;
        Check(all.Count >= 1, "2.2 at least one monitor", $"count={all.Count}");
        var primary = screens.Primary;
        Check(primary is not null && primary.Bounds.Width > 0 && primary.Bounds.Height > 0,
            "2.3 primary monitor has sane bounds", primary?.ToString());
        Check(primary!.Scaling > 0 && !double.IsInfinity(primary.Scaling), "2.4 primary monitor scaling",
            primary.Scaling.ToString("0.###", CultureInfo.InvariantCulture));

        var settings = s_platform.GetService<PlatformSettings>();
        Check(settings is Win32PlatformSettings, "2.5 PlatformSettings service type", settings?.GetType().Name);
        Check(ReferenceEquals(settings, s_platform.GetService<PlatformSettings>()), "2.6 PlatformSettings is cached");
        Check(settings!.DoubleClickTime > TimeSpan.Zero, "2.7 double click time",
            settings.DoubleClickTime.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture) + " ms");
        Check(settings.DoubleClickDistance >= 0, "2.8 double click distance",
            settings.DoubleClickDistance.ToString("0.###", CultureInfo.InvariantCulture));
        Console.WriteLine($"    accent={settings.AccentColor?.ToString() ?? "null"} highContrast={settings.HighContrast} " +
                          $"doubleClick={settings.DoubleClickTime.TotalMilliseconds:0}ms distance={settings.DoubleClickDistance:0.###}");

        Check(s_platform.StorageProvider is Win32StorageProvider, "2.9 StorageProvider type", s_platform.StorageProvider.GetType().Name);
        Check(s_platform.Launcher is Win32Launcher, "2.10 Launcher type", s_platform.Launcher.GetType().Name);
        Check(s_platform.Clipboard is Win32Clipboard, "2.11 Clipboard type", s_platform.Clipboard.GetType().Name);
        Check(s_platform.GetService<TrayIconProvider>() is Win32TrayIconProvider, "2.12 TrayIconProvider type");
        Check(s_platform.AppearancePreference is Win32AppearancePreference, "2.13 appearance preference type",
            s_platform.AppearancePreference.GetType().Name);
        Check(s_platform.ReducedMotionPreference is Win32ReducedMotionPreference, "2.14 reduced motion preference type",
            s_platform.ReducedMotionPreference.GetType().Name);

        var clipboard = s_platform.Clipboard;

        bool setText = clipboard.SetTextAsync("hello\r\nworld").GetAwaiter().GetResult();
        string? text = clipboard.GetTextAsync().GetAwaiter().GetResult();
        Check(setText, "2.15 clipboard SetTextAsync succeeds");
        Check(text == "hello\nworld", "2.16 clipboard text round trip (CRLF normalized to LF)", Quote(text));

        const string html = "<p>Hello <b>World</b></p>";
        bool setHtml = clipboard.SetHtmlAsync(html).GetAwaiter().GetResult();
        string? gotHtml = clipboard.GetHtmlAsync().GetAwaiter().GetResult();
        Check(setHtml, "2.17 clipboard SetHtmlAsync succeeds");
        Check(gotHtml == html, "2.18 clipboard HTML round trip", Quote(gotHtml));

        string filePath = Path.Combine(Path.GetTempPath(), "awaui-smoke-clip.txt");
        bool setFiles = clipboard.SetFilesAsync(new StorageFile[] { new Win32StorageFile(filePath) })
            .GetAwaiter().GetResult();
        var files = clipboard.GetFilesAsync().GetAwaiter().GetResult();
        Check(setFiles, "2.19 clipboard SetFilesAsync succeeds");
        Check(files.Count == 1 && files[0].Path == filePath, "2.20 clipboard file list round trip",
            $"count={files.Count} path='{files.FirstOrDefault()?.Path}'");

        // CF_DIB 图片往返：走 Win32Dib.Build/TryParse + GlobalAlloc/SetClipboardData/GetClipboardData 的真实路径。
        var expected = new byte[]
        {
            255, 0, 0, 255,     0, 255, 0, 255,     0, 0, 255, 255,
            255, 255, 0, 255,  0, 255, 255, 255,    0, 0, 0, 0,
        };
        bool setImage;
        Bitmap? gotImage;
        using (var image = new Bitmap(new PixelSize(3, 2)))
        {
            for (int y = 0; y < 2; y++)
                new ReadOnlySpan<byte>(expected, y * 12, 12).CopyTo(image.GetRow(y));
            image.Invalidate();
            setImage = clipboard.SetImageAsync(image).GetAwaiter().GetResult();
            gotImage = clipboard.GetImageAsync().GetAwaiter().GetResult();
        }
        Check(setImage, "2.21 clipboard SetImageAsync succeeds");
        Check(gotImage is not null && gotImage.Width == 3 && gotImage.Height == 2,
            "2.22 clipboard image size round trip",
            gotImage is null ? "null" : $"{gotImage.Width}x{gotImage.Height}");
        if (gotImage is not null)
        {
            byte[] pixels = gotImage.ToRgbaUnpremultiplied();
            bool same = pixels.Length == expected.Length;
            int diff = -1;
            for (int i = 0; same && i < pixels.Length; i++)
                if (pixels[i] != expected[i]) { same = false; diff = i; }
            Check(same, "2.23 clipboard image pixels round trip",
                diff < 0 ? "all pixels equal" :
                $"byte {diff}: expected {expected[diff]} got {pixels[diff]} (rgba={BitConverter.ToString(pixels)})");
            gotImage.Dispose();
        }
    }

    // ------------------------------------------------------------------ 3

    static void CheckOleDragAndDrop()
    {
        Check(s_platform.OleAvailable, "3.1 OleInitialize succeeded on the UI (STA) thread");

        string filePath = Path.Combine(Path.GetTempPath(), "awaui-smoke-drag.txt");
        var data = new DataTransfer
        {
            Text = "hello\r\nworld",
            Html = "<p>Hello <b>World</b></p>",
            Files = new StorageFile[] { new Win32StorageFile(filePath) },
            Uris = new[] { new Uri("https://example.com/page") },
        };
        byte[] customBytes = { 1, 2, 3, 4, 5 };
        data.Custom["com.awaui.smoke"] = customBytes;

        var dataObject = new Win32DragDataObject(data);
        IntPtr dataObjectPointer = dataObject.InterfacePointer;
        Check(dataObjectPointer != IntPtr.Zero, "3.2 Win32DragDataObject exposes an IDataObject pointer",
            $"0x{dataObjectPointer:X}");

        try
        {
            int setHr = OleSetClipboardWithRetry(dataObjectPointer);
            Check(setHr == 0, "3.3 OleSetClipboard(S_OK)", Hr(setHr));

            int getHr = NativeSmoke.OleGetClipboard(out IntPtr clipboardPointer);
            Check(getHr == 0 && clipboardPointer != IntPtr.Zero, "3.4 OleGetClipboard returns an IDataObject",
                $"{Hr(getHr)} 0x{clipboardPointer:X}");
            try
            {
                var read = Win32DataObjectReader.Read(clipboardPointer);
                Check(read.Text == "hello\nworld", "3.5 OLE text round trip (via provider vtable)", Quote(read.Text));
                Check(read.Html == data.Html, "3.6 OLE HTML round trip", Quote(read.Html));
                Check(read.Files.Count == 1 && read.Files[0].Path == filePath, "3.7 OLE CF_HDROP round trip",
                    $"count={read.Files.Count}");
                Check(read.Uris.Count == 1 && read.Uris[0].AbsoluteUri == "https://example.com/page",
                    "3.8 OLE CFSTR_INETURLW round trip", read.Uris.FirstOrDefault()?.AbsoluteUri);
            }
            finally
            {
                Marshal.Release(clipboardPointer);
            }

            CheckCustomFormat(dataObjectPointer, customBytes);
            CheckFormatEnumerator(dataObjectPointer);
        }
        finally
        {
            int flushHr = NativeSmoke.OleFlushClipboard();
            Check(flushHr == 0, "3.42 OleFlushClipboard(S_OK)", Hr(flushHr));
            int clearHr = NativeSmoke.OleSetClipboard(IntPtr.Zero);
            Check(clearHr == 0, "3.43 OleSetClipboard(null) releases the clipboard", Hr(clearHr));
            dataObject.DisposeCom();
        }

        CheckDropTargetVtable();
        CheckDragSourceNone(data);
        CheckRegisterDragDrop();
        CheckComQueryInterface();
    }

    static void CheckComQueryInterface()
    {
        Guid iidDataObject = new("0000010e-0000-0000-C000-000000000046");
        Guid iidDropTarget = new("00000122-0000-0000-C000-000000000046");
        Guid iidDropSource = new("00000121-0000-0000-C000-000000000046");

        var dataObject = new Win32DragDataObject(new DataTransfer { Text = "query interface" });
        try
        {
            IntPtr self = dataObject.InterfacePointer;
            CheckQueryInterfaceSucceeds(self, iidDataObject, "IDataObject");
            CheckQueryInterfaceRejects(self, iidDropTarget, "IDropTarget");
            Check(CallAddRef(self) == 2, "3.36 IDataObject::AddRef -> 2");
            Check(CallRelease(self) == 1, "3.37 IDataObject::Release -> 1 (host reference remains)");
        }
        finally
        {
            dataObject.DisposeCom();
        }

        var dropSource = new Win32DropSource();
        try
        {
            IntPtr self = dropSource.InterfacePointer;
            CheckQueryInterfaceSucceeds(self, iidDropSource, "IDropSource");
            Check(CallQueryContinueDrag(self, 1, 0) == Win32OleConstants.DRAGDROP_S_CANCEL,
                "3.38 IDropSource::QueryContinueDrag(ESC) returns DRAGDROP_S_CANCEL");
            Check(CallQueryContinueDrag(self, 0, (uint)Win32OleConstants.MK_LBUTTON) == Win32OleConstants.S_OK,
                "3.39 QueryContinueDrag(left button down) returns S_OK (continue)");
            Check(CallQueryContinueDrag(self, 0, 0) == Win32OleConstants.DRAGDROP_S_DROP,
                "3.40 QueryContinueDrag(no buttons) returns DRAGDROP_S_DROP");
            Check(CallGiveFeedback(self, Win32OleConstants.DROPEFFECT_COPY) == Win32OleConstants.DRAGDROP_S_USEDEFAULTCURSORS,
                "3.41 IDropSource::GiveFeedback returns DRAGDROP_S_USEDEFAULTCURSORS");
        }
        finally
        {
            dropSource.DisposeCom();
        }
    }

    static void CheckQueryInterfaceSucceeds(IntPtr self, Guid iid, string name)
    {
        IntPtr ppv = IntPtr.Zero;
        int hr = CallQueryInterface(self, &iid, &ppv);
        Check(hr == 0 && ppv == self, $"QI({name}) returns S_OK and the interface block", Hr(hr));
        if (ppv != IntPtr.Zero) CallRelease(ppv);
    }

    static void CheckQueryInterfaceRejects(IntPtr self, Guid iid, string name)
    {
        IntPtr ppv = new(1);
        int hr = CallQueryInterface(self, &iid, &ppv);
        Check(hr == Win32OleConstants.E_NOINTERFACE && ppv == IntPtr.Zero,
            $"QI({name}) returns E_NOINTERFACE and a null pointer", Hr(hr));
    }

    static void CheckCustomFormat(IntPtr dataObjectPointer, byte[] expected)
    {
        uint format = Win32DataObjectReader.ClipboardFormat("com.awaui.smoke");
        Check(format != 0, "3.9 RegisterClipboardFormatW(custom format)", $"cfFormat={format}");
        if (format == 0) return;

        var fetc = new Win32FormatEtc
        {
            cfFormat = (ushort)format,
            ptd = IntPtr.Zero,
            dwAspect = Win32OleConstants.DVASPECT_CONTENT,
            lindex = -1,
            tymed = Win32OleConstants.TYMED_HGLOBAL,
        };
        var medium = default(Win32StgMedium);
        int hr = CallGetData(dataObjectPointer, &fetc, &medium);
        Check(hr == 0, "3.10 IDataObject::GetData(custom format) S_OK", Hr(hr));
        if (hr != 0) return;
        try
        {
            long size = (long)(ulong)Kernel32.GlobalSize(medium.data);
            var copy = new byte[size];
            IntPtr locked = (IntPtr)Kernel32.GlobalLock(medium.data);
            try { Marshal.Copy(locked, copy, 0, copy.Length); }
            finally { Kernel32.GlobalUnlock(medium.data); }
            Check(copy.SequenceEqual(expected), "3.11 custom format bytes round trip",
                $"size={copy.Length} bytes=[{string.Join(",", copy)}]");
        }
        finally
        {
            Ole32.ReleaseStgMedium(&medium);
        }
    }

    static void CheckFormatEnumerator(IntPtr dataObjectPointer)
    {
        IntPtr enumerator = IntPtr.Zero;
        int hr = CallEnumFormatEtc(dataObjectPointer, Win32OleConstants.DATADIR_GET, &enumerator);
        Check(hr == 0 && enumerator != IntPtr.Zero, "3.12 IDataObject::EnumFormatEtc(DATADIR_GET) S_OK", Hr(hr));
        if (hr != 0 || enumerator == IntPtr.Zero) return;

        try
        {
            var formats = new Win32FormatEtc[16];
            uint fetched;
            fixed (Win32FormatEtc* pFormats = formats)
            {
                int nextHr = CallNext(enumerator, (uint)formats.Length, pFormats, &fetched);
                Check(nextHr == Win32OleConstants.S_FALSE, "3.13 IEnumFORMATETC::Next returns S_FALSE at the end",
                    $"{Hr(nextHr)} fetched={fetched}");
            }

            var ids = new List<ushort>();
            for (int i = 0; i < fetched; i++) ids.Add(formats[i].cfFormat);
            Console.WriteLine($"    formats=[{string.Join(",", ids)}]");
            Check(ids.Count >= 5, "3.14 all formats are enumerated", $"count={ids.Count}");
            Check(ids.Count >= 2 && ids[0] == Win32OleConstants.CF_UNICODETEXT && ids[1] == Win32OleConstants.CF_HDROP,
                "3.15 standard formats come first (CF_UNICODETEXT, CF_HDROP)");

            uint htmlId = Win32DataObjectReader.HtmlFormat();
            uint urlId = Win32DataObjectReader.ClipboardFormat(Win32DragDropLogic.InternetUrlFormat);
            uint customId = Win32DataObjectReader.ClipboardFormat("com.awaui.smoke");
            Check(ids.Contains((ushort)htmlId) && ids.Contains((ushort)urlId) && ids.Contains((ushort)customId),
                "3.16 HTML / URL / custom formats are all enumerated",
                $"html={htmlId} url={urlId} custom={customId}");

            fixed (Win32FormatEtc* pFormats = formats)
            {
                uint after;
                int afterHr = CallNext(enumerator, 1, pFormats, &after);
                Check(afterHr == Win32OleConstants.S_FALSE && after == 0,
                    "3.17 Next after exhaustion returns S_FALSE with 0 fetched", $"{Hr(afterHr)} fetched={after}");
            }
            Check(CallSkip(enumerator, 1) == Win32OleConstants.S_FALSE,
                "3.18 Skip at the end returns S_FALSE");
            Check(CallReset(enumerator) == 0, "3.19 Reset returns S_OK");

            IntPtr clonePointer = IntPtr.Zero;
            int cloneHr = CallClone(enumerator, &clonePointer);
            Check(cloneHr == 0 && clonePointer != IntPtr.Zero, "3.20 Clone returns a new enumerator", Hr(cloneHr));
            if (clonePointer != IntPtr.Zero) Marshal.Release(clonePointer); // 最后一个 Release 走 OnFinalRelease
        }
        finally
        {
            Marshal.Release(enumerator);
        }
    }

    static void CheckDropTargetVtable()
    {
        var events = new SmokeEvents { EnterResult = DragDropEffects.Copy, DropResult = DragDropEffects.Copy };
        var win = NewWindow(new WindowOptions
        {
            Title = "AwAUI smoke drop target",
            Size = new Size(320, 240),
            Position = new Point(80, 80),
            StartupLocation = WindowStartupLocation.Manual,
        });
        win.Events = events;
        win.Show();
        Pump(50);

        var data = new DataTransfer
        {
            Text = "drop text",
            Files = new StorageFile[] { new Win32StorageFile(Path.Combine(Path.GetTempPath(), "awaui-drop.txt")) },
        };
        var dataObject = new Win32DragDataObject(data);
        IntPtr dataObjectPointer = dataObject.InterfacePointer;

        var target = new Win32DropTarget(win);
        try
        {
            IntPtr self = target.InterfacePointer;

            uint allowed = Win32OleConstants.DROPEFFECT_COPY | Win32OleConstants.DROPEFFECT_MOVE;
            var point = new Win32PointL { X = 42, Y = 24 };
            uint effect = allowed;
            int enterHr = CallDragEnter(self, dataObjectPointer, 0, point, &effect);
            Check(enterHr == 0, "3.21 IDropTarget::DragEnter S_OK", Hr(enterHr));
            Check(effect == Win32OleConstants.DROPEFFECT_COPY, "3.22 DragEnter picks the copy effect",
                $"effect={effect}");
            Check(events.Enter is not null && events.Enter.Data.Text == "drop text",
                "3.23 DragEnter raised OnDragEnter with the dragged text", Quote(events.Enter?.Data.Text));

            effect = Win32OleConstants.DROPEFFECT_COPY;
            int overHr = CallDragOver(self, 0, point, &effect);
            Check(overHr == 0 && events.Over is not null, "3.24 IDropTarget::DragOver S_OK + event", Hr(overHr));
            Check(effect == Win32OleConstants.DROPEFFECT_COPY, "3.25 DragOver keeps the copy effect", $"effect={effect}");

            effect = Win32OleConstants.DROPEFFECT_COPY;
            int dropHr = CallDrop(self, dataObjectPointer, 0, point, &effect);
            Check(dropHr == 0 && events.DropEvent is not null, "3.26 IDropTarget::Drop S_OK + event", Hr(dropHr));
            Check(events.DropEvent is not null && events.DropEvent.Data.Files.Count == 1,
                "3.27 Drop event carries the file list", $"files={events.DropEvent?.Data.Files.Count}");
            Check(effect == Win32OleConstants.DROPEFFECT_COPY, "3.28 Drop returns the copy effect", $"effect={effect}");

            int leaveHr = CallDragLeave(self);
            Check(leaveHr == 0 && events.Leaves == 1, "3.29 IDropTarget::DragLeave S_OK + event",
                $"{Hr(leaveHr)} leaves={events.Leaves}");
        }
        finally
        {
            target.Dispose();
            dataObject.DisposeCom();
            win.Close();
            Pump(50);
        }
    }

    static void CheckDragSourceNone(DataTransfer data)
    {
        var win = NewWindow(new WindowOptions { Size = new Size(200, 120), Position = new Point(20, 20) });
        try
        {
            var dragSource = win.GetFeature<DragSource>();
            Check(dragSource is Win32DragSource, "3.30 window exposes a DragSource", dragSource?.GetType().Name);
            if (dragSource is not null)
            {
                // 允许集合为空时直接返回 None（不进入 DoDragDrop，SSH 会话也能安全执行）。
                var result = dragSource.StartDragAsync(data, DragDropEffects.None).GetAwaiter().GetResult();
                Check(result == DragDropEffects.None, "3.31 StartDragAsync(None) returns None", result.ToString());
            }
        }
        finally
        {
            win.Close();
            Pump(50);
        }
    }

    static void CheckRegisterDragDrop()
    {
        var win = NewWindow(new WindowOptions { Size = new Size(200, 120), Position = new Point(30, 30) });
        IntPtr scratch = User32.CreateWindowExW(0, (char*)(IntPtr)s_platform.WindowClass, null, 0,
            0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, s_platform.Instance, IntPtr.Zero);
        try
        {
            Check(scratch != IntPtr.Zero, "3.32 scratch HWND for RegisterDragDrop", $"0x{scratch:X}");

            var target = new Win32DropTarget(win);
            try
            {
                int registerHr = Ole32.RegisterDragDrop(scratch, target.InterfacePointer);
                Check(registerHr == 0, "3.33 RegisterDragDrop(S_OK) on a plain window", Hr(registerHr));
                int revokeHr = Ole32.RevokeDragDrop(scratch);
                Check(revokeHr == 0, "3.34 RevokeDragDrop(S_OK)", Hr(revokeHr));
            }
            finally
            {
                target.Dispose();
            }

            // Win32Window 在首帧绘制后才为自己的 HWND 注册 IDropTarget（避免启动路径加载 OLE）；这里直接触发注册，
            // 之后再次注册必须返回 DRAGDROP_E_ALREADYREGISTERED。
            win.TryRegisterDropTarget();
            var duplicate = new Win32DropTarget(win);
            try
            {
                int duplicateHr = Ole32.RegisterDragDrop(win.Handle, duplicate.InterfacePointer);
                Check(duplicateHr == unchecked((int)0x80040101),
                    "3.35 second RegisterDragDrop on a window returns DRAGDROP_E_ALREADYREGISTERED", Hr(duplicateHr));
            }
            finally
            {
                duplicate.Dispose();
            }
        }
        finally
        {
            if (scratch != IntPtr.Zero) User32.DestroyWindow(scratch);
            win.Close();
            Pump(50);
        }
    }

    // ------------------------------------------------------------------ 4

    static void CheckUiAutomation()
    {
        var win = NewWindow(new WindowOptions
        {
            Title = "AwAUI smoke UIA",
            Size = new Size(400, 300),
            Position = new Point(120, 120),
        });
        // 与 UIHost 的生产路径一致：桥在窗口显示前创建。这样能保证 UIA 初始化绝不会首次发生在
        // WM_GETOBJECT 内（AccessKit issue #37 的 STA 重入竞态）。
        var bridge = win.Accessibility;
        win.Show();
        Pump(100);

        Check(bridge is Win32AccessibilityBridge, "4.1 window exposes the Win32 accessibility bridge",
            bridge?.GetType().Name);
        if (bridge is null)
        {
            win.Close();
            Pump(50);
            return;
        }

        var actions = new List<AccessibilityActionRequest>();
        bridge.ActionHandler = request =>
        {
            lock (actions) actions.Add(request);
            return true;
        };
        var snapshot = BuildSnapshot();
        // 冒烟测试直接使用平台桥；生产路径由 AccessibilityTree.ConnectBridge 设置 SnapshotFactory。
        // 客户端首次接入时桥会用它补齐懒激活期间跳过的快照。
        bridge.SnapshotFactory = () => snapshot;
        bridge.Update(snapshot);

        var log = new List<string>();
        try
        {
            string scriptPath = WriteUiaScript();
            var (exitCode, output) = RunPowerShell(scriptPath, win.Handle);
            foreach (string line in output.Split('\n'))
            {
                string trimmed = line.TrimEnd('\r');
                if (trimmed.Length == 0) continue;
                log.Add(trimmed);
                Console.WriteLine("    [uia] " + trimmed);
            }
            Check(exitCode == 0, "4.2 PowerShell UIA client exited successfully", $"exit={exitCode}");

            Check(log.Any(l => l.StartsWith("UIAINVOKE", StringComparison.Ordinal)),
                "4.3 InvokePattern.Invoke reached the provider");
            Check(log.Any(l => l.StartsWith("UIATOGGLE", StringComparison.Ordinal)),
                "4.4 TogglePattern.Toggle reached the provider");
            Check(log.Any(l => l.StartsWith("UIAVALUE", StringComparison.Ordinal) && l.Contains("hello", StringComparison.Ordinal)),
                "4.5 ValuePattern.Current.Value reads the snapshot value");
            Check(log.Any(l => l.StartsWith("UIARANGE", StringComparison.Ordinal) && l.Contains("50", StringComparison.Ordinal)),
                "4.6 RangeValuePattern.Current.Value reads 50");
            Check(log.Any(l => l.StartsWith("UIAEXPAND", StringComparison.Ordinal)),
                "4.7 ExpandCollapsePattern.Expand reached the provider");
            Check(log.Any(l => l.Contains("name='Invoke Me'", StringComparison.Ordinal) &&
                               l.Contains("ControlType.Button", StringComparison.Ordinal)),
                "4.8 UIA reads Name + ControlType for the button");
            Check(log.Any(l => l.Contains("name='Name'", StringComparison.Ordinal) &&
                               l.Contains("ControlType.Edit", StringComparison.Ordinal)),
                "4.9 UIA reads Name + ControlType for the textbox");
            Check(TryParseCount(log, out int childCount) && childCount == 6,
                "4.10 UIA walks all six children", TryParseCount(log, out int c) ? c.ToString(CultureInfo.InvariantCulture) : "?");
            Check(log.Any(l => l.Contains("enabled=True", StringComparison.Ordinal)),
                "4.11 UIA reads IsEnabled=true");
            Check(log.Any(l => l.StartsWith("UIAPARENT ", StringComparison.Ordinal) && l.Contains("Smoke Root", StringComparison.Ordinal)),
                "4.11b TreeWalker.GetParent resolves back to root");
            Check(log.Any(l => l.StartsWith("UIASELECTION ", StringComparison.Ordinal) && l.Contains("count=1", StringComparison.Ordinal)),
                "4.11c SelectionPattern.GetSelection returns VT_UNKNOWN SAFEARRAY without crashing");
            Check(log.Any(l => l.StartsWith("UIAHIT ", StringComparison.Ordinal)),
                "4.11d AutomationElement.FromPoint exercises ElementProviderFromPoint");
        }
        finally
        {
            // UIA 线程已经把动作投递到 UI 线程；泵消息让它们执行。
            Pump(500);
        }

        lock (actions)
        {
            Console.WriteLine("    actions=" + string.Join(", ",
                actions.Select(a => $"{a.NodeId}:{a.Action}{(a.Value is null ? "" : "=" + a.Value)}")));
            Check(actions.Any(a => a.NodeId == "button" && a.Action == AccessibilityActionKind.Invoke),
                "4.12 InvokePattern produced Invoke for button");
            Check(actions.Any(a => a.NodeId == "radio" && a.Action == AccessibilityActionKind.Toggle),
                "4.13 TogglePattern produced Toggle for radio");
            Check(actions.Any(a => a.NodeId == "textbox" && a.Action == AccessibilityActionKind.SetValue && a.Value == "new"),
                "4.14 ValuePattern.SetValue produced SetValue(textbox, new)");
            Check(actions.Any(a => a.NodeId == "slider" && a.Action == AccessibilityActionKind.SetValue && a.Value == "70"),
                "4.15 RangeValuePattern.SetValue produced SetValue(slider, 70)");
            Check(actions.Any(a => a.NodeId == "details" && a.Action == AccessibilityActionKind.Expand),
                "4.16 ExpandCollapsePattern produced Expand for details");
        }

        win.Close();
        Pump(100);
        Check(win.Handle == IntPtr.Zero, "4.17 UIA window closes cleanly");
    }

    static bool TryParseCount(List<string> log, out int count)
    {
        count = -1;
        foreach (string line in log)
        {
            if (!line.StartsWith("UIACOUNT ", StringComparison.Ordinal)) continue;
            return int.TryParse(line.Substring("UIACOUNT ".Length).Trim(), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out count);
        }
        return false;
    }

    static AccessibilitySnapshot BuildSnapshot()
    {
        static AccessibilityNodeSnapshot Node(string id, string role, string? name, string? value,
            Rect bounds, string? parent, string[] children, AccessibilityActionKind[] actions,
            string[]? states = null, AccessibilityTextSnapshot? text = null) => new()
            {
                Id = id,
                Role = role,
                Name = name,
                Value = value,
                Bounds = bounds,
                ParentId = parent,
                ChildIds = children,
                Actions = actions,
                States = states ?? Array.Empty<string>(),
                Text = text,
            };

        return new AccessibilitySnapshot
        {
            Version = 1,
            RootId = "root",
            Nodes = new[]
            {
                Node("root", "root", "Smoke Root", null, new Rect(0, 0, 400, 300), null,
                    new[] { "button", "textbox", "slider", "details", "radio", "list" }, Array.Empty<AccessibilityActionKind>()),
                Node("button", "button", "Invoke Me", null, new Rect(10, 10, 100, 30), "root",
                    Array.Empty<string>(), new[] { AccessibilityActionKind.Invoke }),
                Node("textbox", "textbox", "Name", null, new Rect(10, 50, 200, 30), "root",
                    Array.Empty<string>(), new[] { AccessibilityActionKind.Focus, AccessibilityActionKind.SetValue },
                    states: new[] { "focused" },
                    text: new AccessibilityTextSnapshot { Value = "hello" }),
                Node("slider", "slider", "Volume", "50", new Rect(10, 90, 200, 30), "root",
                    Array.Empty<string>(), new[] { AccessibilityActionKind.Focus, AccessibilityActionKind.SetValue }),
                Node("details", "group", "Details", null, new Rect(10, 130, 200, 30), "root",
                    Array.Empty<string>(), new[] { AccessibilityActionKind.Expand, AccessibilityActionKind.Collapse }),
                Node("radio", "radio", "Option A", null, new Rect(10, 170, 200, 30), "root",
                    Array.Empty<string>(), new[] { AccessibilityActionKind.Toggle, AccessibilityActionKind.Focus },
                    states: new[] { "checked" }),
                Node("list", "list", "Items", null, new Rect(10, 210, 200, 60), "root",
                    new[] { "item1" }, Array.Empty<AccessibilityActionKind>()),
                Node("item1", "listitem", "Row 1", null, new Rect(10, 210, 200, 30), "list",
                    Array.Empty<string>(), new[] { AccessibilityActionKind.Invoke },
                    states: new[] { "selected" }),
            },
        };
    }

    static string WriteUiaScript()
    {
        const string script = """
param([Parameter(Mandatory=$true)][string]$HwndHex)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$hwnd = [IntPtr][Convert]::ToInt64($HwndHex, 16)
$root = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)
if ($null -eq $root) { Write-Output 'UIAERROR FromHandle returned null'; exit 3 }
Write-Output ("UIAROOT name='" + $root.Current.Name + "' type=" + $root.Current.ControlType.ProgrammaticName)
$walker = [System.Windows.Automation.TreeWalker]::RawViewWalker
$elements = @{}
$child = $walker.GetFirstChild($root)
$count = 0
while ($child -ne $null) {
    $count++
    $name = $child.Current.Name
    $type = $child.Current.ControlType.ProgrammaticName
    $enabled = $child.Current.IsEnabled
    $rect = $child.Current.BoundingRectangle
    Write-Output ("UIAELEM name='" + $name + "' type=" + $type + " enabled=" + $enabled + " rect=" + $rect.ToString())
    if (-not $elements.ContainsKey($name)) { $elements[$name] = $child }
    $child = $walker.GetNextSibling($child)
}
Write-Output ("UIACOUNT " + $count)

$button = $elements['Invoke Me']
if ($null -eq $button) { Write-Output 'UIAERROR missing button'; exit 4 }
$invoke = $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
$invoke.Invoke()
Write-Output 'UIAINVOKE ok'

$radio = $elements['Option A']
if ($null -eq $radio) { Write-Output 'UIAERROR missing radio'; exit 5 }
$toggle = $radio.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
Write-Output ("UIATOGGLE state=" + $toggle.Current.ToggleState)
$toggle.Toggle()

$textbox = $elements['Name']
if ($null -eq $textbox) { Write-Output 'UIAERROR missing textbox'; exit 6 }
$value = $textbox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
Write-Output ("UIAVALUE value='" + $value.Current.Value + "'")
$value.SetValue('new')

$slider = $elements['Volume']
if ($null -eq $slider) { Write-Output 'UIAERROR missing slider'; exit 7 }
$range = $slider.GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern)
Write-Output ("UIARANGE value=" + $range.Current.Value)
$range.SetValue(70.0)

$details = $elements['Details']
if ($null -eq $details) { Write-Output 'UIAERROR missing details'; exit 8 }
$expand = $details.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
Write-Output ("UIAEXPAND state=" + $expand.Current.ExpandCollapseState)
$expand.Expand()

$parent = $walker.GetParent($button)
if ($null -ne $parent) { Write-Output ("UIAPARENT name='" + $parent.Current.Name + "'") }

$list = $elements['Items']
if ($null -eq $list) { Write-Output 'UIAERROR missing list'; exit 9 }
$selection = $list.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern)
$selected = $selection.Current.GetSelection()
Write-Output ("UIASELECTION count=" + $selected.Length)

$btnRect = $button.Current.BoundingRectangle
if (-not $btnRect.IsEmpty) {
    $pt = New-Object System.Windows.Point(($btnRect.Left + 5), ($btnRect.Top + 5))
    $hit = [System.Windows.Automation.AutomationElement]::FromPoint($pt)
    if ($null -ne $hit) { Write-Output ("UIAHIT name='" + $hit.Current.Name + "'") }
}

Write-Output 'UIADONE'
exit 0
""";

        string directory = Path.Combine(Path.GetTempPath(), "awaui-uia-smoke-" + Environment.ProcessId);
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "uia-client.ps1");
        File.WriteAllText(path, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return path;
    }

    static (int ExitCode, string Output) RunPowerShell(string scriptPath, IntPtr hwnd)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-File");
        startInfo.ArgumentList.Add(scriptPath);
        startInfo.ArgumentList.Add(hwnd.ToInt64().ToString("X", CultureInfo.InvariantCulture));

        using var process = new Process { StartInfo = startInfo };
        var output = new StringBuilder();
        var error = new StringBuilder();
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (output) output.AppendLine(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (error) lock (output) output.AppendLine("[stderr] " + e.Data);
        };

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        // UIA 客户端会向 UI 线程发 WM_GETOBJECT / 属性查询；必须一边等它退出一边泵消息。
        long started = Environment.TickCount64;
        while (!process.HasExited)
        {
            if (Environment.TickCount64 - started > 120_000)
            {
                try { process.Kill(entireProcessTree: true); } catch { /* 已经退出 */ }
                throw new TimeoutException("PowerShell UIA 客户端 120 秒内没有退出。");
            }
            Pump(50);
        }
        process.WaitForExit();
        lock (output) return (process.ExitCode, output.ToString());
    }

    // ------------------------------------------------------------------ 5

    static void CheckNativeMenu()
    {
        var win = NewWindow(new WindowOptions
        {
            Title = "AwAUI smoke menu",
            Size = new Size(360, 260),
            Position = new Point(160, 160),
        });
        win.Show();
        Pump(50);

        var bar = win.GetFeature<NativeMenuBar>();
        Check(bar is not null, "5.1 GetFeature<NativeMenuBar>");
        if (bar is null)
        {
            win.Close();
            Pump(50);
            return;
        }

        int openClicks = 0, exitClicks = 0;
        var menu = new NativeMenu();
        var file = new NativeMenuItem("&File") { Gesture = "Alt+F" };
        var submenu = new NativeMenu();
        var open = new NativeMenuItem("Open", () => openClicks++);
        var exit = new NativeMenuItem("Exit", () => exitClicks++);
        submenu.Items.Add(open);
        submenu.Items.Add(NativeMenuItem.Separator());
        submenu.Items.Add(exit);
        file.Submenu = submenu;
        menu.Items.Add(file);
        menu.Items.Add(new NativeMenuItem("&Help"));

        bar.Menu = menu;
        Pump(50);

        IntPtr hmenu = NativeSmoke.GetMenu(win.Handle);
        Check(hmenu != IntPtr.Zero, "5.2 SetMenu produced a window menu", $"0x{hmenu:X}");
        if (hmenu == IntPtr.Zero)
        {
            win.Close();
            Pump(50);
            return;
        }

        Check(NativeSmoke.GetMenuItemCount(hmenu) == 2, "5.3 top-level item count is 2",
            NativeSmoke.GetMenuItemCount(hmenu).ToString(CultureInfo.InvariantCulture));
        string fileText = MenuItemText(hmenu, 0);
        Check(fileText.Contains("File", StringComparison.Ordinal) && fileText.Contains("Alt+F", StringComparison.Ordinal),
            "5.4 top-level text includes the gesture", Quote(fileText));

        IntPtr hsub = NativeSmoke.GetSubMenu(hmenu, 0);
        Check(hsub != IntPtr.Zero && NativeSmoke.GetMenuItemCount(hsub) == 3, "5.5 submenu has 3 items",
            $"0x{hsub:X} count={(hsub == IntPtr.Zero ? -1 : NativeSmoke.GetMenuItemCount(hsub))}");
        uint openId = MenuItemId(hsub, 0);
        uint exitId = MenuItemId(hsub, 2);
        Check(openId != 0 && exitId != 0 && openId != exitId, "5.6 leaf items got distinct command IDs",
            $"open={openId} exit={exitId}");

        User32.SendMessageW(win.Handle, WM_COMMAND, new IntPtr(openId), IntPtr.Zero);
        Check(openClicks == 1, "5.7 WM_COMMAND dispatches the menu click", $"openClicks={openClicks}");
        User32.SendMessageW(win.Handle, WM_COMMAND, new IntPtr(exitId), IntPtr.Zero);
        Check(exitClicks == 1, "5.8 WM_COMMAND dispatches the second item", $"exitClicks={exitClicks}");

        exit.IsEnabled = false;
        menu.NotifyChanged();
        Pump(50);
        hmenu = NativeSmoke.GetMenu(win.Handle);
        hsub = NativeSmoke.GetSubMenu(hmenu, 0);
        uint state = MenuItemState(hsub, 2);
        Check((state & MF_GRAYED) != 0, "5.9 disabled item is rebuilt with MF_GRAYED", $"state=0x{state:X}");
        User32.SendMessageW(win.Handle, WM_COMMAND, new IntPtr(exitId), IntPtr.Zero);
        Check(exitClicks == 1, "5.10 disabled item does not raise Click", $"exitClicks={exitClicks}");

        open.IsChecked = true;
        menu.NotifyChanged();
        Pump(50);
        hmenu = NativeSmoke.GetMenu(win.Handle);
        hsub = NativeSmoke.GetSubMenu(hmenu, 0);
        state = MenuItemState(hsub, 0);
        Check((state & MF_CHECKED) != 0, "5.11 checked item is rebuilt with MF_CHECKED", $"state=0x{state:X}");

        file.Text = "&File2";
        menu.NotifyChanged();
        Pump(50);
        hmenu = NativeSmoke.GetMenu(win.Handle);
        Check(MenuItemText(hmenu, 0).Contains("File2", StringComparison.Ordinal),
            "5.12 text mutation rebuilds the menu", Quote(MenuItemText(hmenu, 0)));

        win.Close();
        Pump(50);
        Check(NativeSmoke.GetMenu(win.Handle) == IntPtr.Zero || win.Handle == IntPtr.Zero,
            "5.13 closing the window removes the menu");
    }

    static unsafe string MenuItemText(IntPtr menu, uint position)
    {
        var buffer = new char[256];
        fixed (char* p = buffer)
        {
            var info = new NativeSmoke.MENUITEMINFOW
            {
                cbSize = (uint)sizeof(NativeSmoke.MENUITEMINFOW),
                fMask = NativeSmoke.MIIM_STRING,
                dwTypeData = p,
                cch = (uint)buffer.Length,
            };
            if (NativeSmoke.GetMenuItemInfoW(menu, position, 1, &info) == 0) return "";
            int length = (int)Math.Min(info.cch, (uint)buffer.Length);
            return new string(buffer, 0, length);
        }
    }

    static unsafe uint MenuItemState(IntPtr menu, uint position)
    {
        var info = new NativeSmoke.MENUITEMINFOW
        {
            cbSize = (uint)sizeof(NativeSmoke.MENUITEMINFOW),
            fMask = NativeSmoke.MIIM_STATE,
        };
        return NativeSmoke.GetMenuItemInfoW(menu, position, 1, &info) != 0 ? info.fState : 0;
    }

    static unsafe uint MenuItemId(IntPtr menu, uint position)
    {
        var info = new NativeSmoke.MENUITEMINFOW
        {
            cbSize = (uint)sizeof(NativeSmoke.MENUITEMINFOW),
            fMask = NativeSmoke.MIIM_ID,
        };
        return NativeSmoke.GetMenuItemInfoW(menu, position, 1, &info) != 0 ? info.wID : 0;
    }

    // ------------------------------------------------------------------ 6

    static void CheckTrayIcon()
    {
        var provider = s_platform.GetService<TrayIconProvider>();
        Check(provider is Win32TrayIconProvider, "6.1 TrayIconProvider service", provider?.GetType().Name);
        if (provider is null) return;

        IntPtr trayWindow = s_platform.TrayWindow;
        Check(trayWindow != IntPtr.Zero, "6.2 tray callback window exists", $"hwnd=0x{trayWindow:X}");

        var icon = provider.Create();
        bool iconShown = false;
        try
        {
            int clicks = 0;
            icon.Clicked += () => clicks++;
            icon.ToolTip = "AwAUI smoke";
            Check(icon.ToolTip == "AwAUI smoke", "6.3 tooltip round trip", Quote(icon.ToolTip));

            using var bitmap = CreateSmokeBitmap();
            icon.Icon = bitmap;
            Check(ReferenceEquals(icon.Icon, bitmap), "6.4 icon bitmap is stored");

            icon.IsVisible = false;
            Check(!icon.IsVisible, "6.5 IsVisible=false");
            icon.IsVisible = true;
            Check(icon.IsVisible, "6.6 IsVisible=true");

            if (trayWindow != IntPtr.Zero)
            {
                User32.PostMessageW(trayWindow, WM_AWAUI_TRAY, new IntPtr(1), new IntPtr(unchecked((int)WM_LBUTTONUP)));
                Pump(100);
            }
            Check(clicks == 1, "6.7 WM_AWAUI_TRAY / WM_LBUTTONUP routes to Clicked", $"clicks={clicks}");

            int contextRequests = 0;
            icon.ContextRequested += () => contextRequests++;
            if (trayWindow != IntPtr.Zero)
            {
                User32.PostMessageW(trayWindow, WM_AWAUI_TRAY, new IntPtr(1), new IntPtr(unchecked((int)WM_RBUTTONUP)));
                Pump(100);
            }
            Check(contextRequests == 1 && clicks == 1, "6.13 WM_AWAUI_TRAY / WM_RBUTTONUP without a menu routes to ContextRequested",
                $"contextRequests={contextRequests} clicks={clicks}");

            IntPtr hIcon = Win32Window.CreateIcon(bitmap);
            Check(hIcon != IntPtr.Zero, "6.8 Bitmap converts to HICON", $"0x{hIcon:X}");
            if (hIcon != IntPtr.Zero) User32.DestroyIcon(hIcon);

            // 主显示器 DPI 变化也会广播 TaskbarCreated，此时 Explorer 未重启、旧图标仍在（#179）
            iconShown = TrayIconExists(trayWindow, 1);
            if (iconShown)
            {
                uint taskbarCreated;
                fixed (char* name = "TaskbarCreated") taskbarCreated = User32.RegisterWindowMessageW(name);
                User32.SendMessageW(trayWindow, taskbarCreated, IntPtr.Zero, IntPtr.Zero);
                Check(TrayIconExists(trayWindow, 1), "6.10 icon is present after TaskbarCreated");
                icon.IsVisible = false;
                Check(!TrayIconExists(trayWindow, 1), "6.11 IsVisible=false removes the icon after TaskbarCreated");
                icon.IsVisible = true;
                User32.SendMessageW(trayWindow, taskbarCreated, IntPtr.Zero, IntPtr.Zero);
            }
            else
            {
                Console.WriteLine("    [WARN] 本会话没有通知区域（explorer）；跳过 TaskbarCreated 检查 6.10–6.12。");
            }
        }
        finally
        {
            icon.Dispose();
        }
        if (iconShown)
            Check(!TrayIconExists(trayWindow, 1), "6.12 Dispose removes the icon after TaskbarCreated");

        // 直接调用 Shell_NotifyIconW：SSH 会话可能没有 explorer 通知区域，结果只作报告。
        var data = default(NOTIFYICONDATAW);
        data.cbSize = (uint)sizeof(NOTIFYICONDATAW);
        data.hWnd = trayWindow;
        data.uID = 0xABCD;
        data.uFlags = NIF_MESSAGE | NIF_TIP;
        data.uCallbackMessage = WM_AWAUI_TRAY;
        char* tip = data.szTip;
        const string text = "AwAUI smoke direct";
        for (int i = 0; i < text.Length; i++) tip[i] = text[i];
        tip[text.Length] = '\0';
        int add = Shell32.Shell_NotifyIconW(NIM_ADD, &data);
        int delete = add != 0 ? Shell32.Shell_NotifyIconW(NIM_DELETE, &data) : 0;
        Console.WriteLine($"    Shell_NotifyIconW(NIM_ADD)=0x{add:X} NIM_DELETE=0x{delete:X}");
        if (add == 0)
            Console.WriteLine("    [WARN] 本会话没有通知区域（explorer）；托盘图标无法真正出现，这不是代码失败。");
        else
            Check(delete != 0, "6.9 Shell_NotifyIconW NIM_DELETE succeeds");
    }

    /// <summary>不带任何标志的 NIM_MODIFY 不改变图标，只在图标存在时成功。</summary>
    static bool TrayIconExists(IntPtr window, uint id)
    {
        var data = default(NOTIFYICONDATAW);
        data.cbSize = (uint)sizeof(NOTIFYICONDATAW);
        data.hWnd = window;
        data.uID = id;
        return Shell32.Shell_NotifyIconW(NIM_MODIFY, &data) != 0;
    }

    static Bitmap CreateSmokeBitmap()
    {
        var bitmap = new Bitmap(new PixelSize(16, 16));
        for (int y = 0; y < 16; y++)
        {
            var row = bitmap.GetRow(y);
            for (int x = 0; x < 16; x++)
            {
                int o = x * 4;
                row[o] = 64;
                row[o + 1] = 160;
                row[o + 2] = 255;
                row[o + 3] = 255;
            }
        }
        bitmap.Invalidate();
        return bitmap;
    }

    // ------------------------------------------------------------------ 7

    static void CheckOwnerModal()
    {
        var owner = NewWindow(new WindowOptions
        {
            Title = "AwAUI smoke owner",
            Size = new Size(400, 300),
            Position = new Point(200, 150),
        });
        owner.Show();
        Pump(100);
        Check(NativeSmoke.IsWindowEnabled(owner.Handle) != 0, "7.1 owner window starts enabled");

        var modal = NewWindow(new WindowOptions
        {
            Title = "AwAUI smoke modal",
            Size = new Size(200, 120),
            Owner = owner,
            IsModal = true,
            StartupLocation = WindowStartupLocation.CenterOwner,
        });
        Check(modal.Handle != IntPtr.Zero, "7.2 modal child window created", $"hwnd=0x{modal.Handle:X}");
        modal.Show();
        Pump(100);

        Check(NativeSmoke.IsWindowEnabled(owner.Handle) == 0, "7.3 modal Show disables the owner",
            $"ownerEnabled={NativeSmoke.IsWindowEnabled(owner.Handle)}");
        Check(NativeSmoke.IsWindowEnabled(modal.Handle) != 0, "7.4 modal window itself stays enabled");

        RECT ownerRect, modalRect;
        NativeSmoke.GetWindowRect(owner.Handle, &ownerRect);
        NativeSmoke.GetWindowRect(modal.Handle, &modalRect);
        int dx = (modalRect.Left + modalRect.Right) - (ownerRect.Left + ownerRect.Right);
        int dy = (modalRect.Top + modalRect.Bottom) - (ownerRect.Top + ownerRect.Bottom);
        Check(Math.Abs(dx) <= 4 && Math.Abs(dy) <= 4, "7.5 CenterOwner centers the modal on the owner",
            $"owner=({ownerRect.Left},{ownerRect.Top},{ownerRect.Width}x{ownerRect.Height}) " +
            $"modal=({modalRect.Left},{modalRect.Top},{modalRect.Width}x{modalRect.Height}) delta=({dx},{dy})");

        modal.Close();
        Pump(100);
        Check(NativeSmoke.IsWindowEnabled(owner.Handle) != 0, "7.6 closing the modal re-enables the owner",
            $"ownerEnabled={NativeSmoke.IsWindowEnabled(owner.Handle)}");

        owner.Close();
        Pump(50);
    }

    // ------------------------------------------------------------------ helpers

    static void Section(string title, Action action)
    {
        Console.WriteLine();
        Console.WriteLine("== " + title + " ==");
        try
        {
            action();
        }
        catch (Exception e)
        {
            s_failures.Add(title + " threw " + e.GetType().Name + ": " + e.Message);
            Console.WriteLine($"  [FAIL] section threw {e.GetType().Name}: {e.Message}");
            Console.WriteLine(e);
        }
    }

    static void Check(bool condition, string name, string? detail = null)
    {
        string suffix = detail is null ? "" : "  :: " + detail;
        if (condition)
        {
            s_passes++;
            Console.WriteLine($"  [PASS] {name}{suffix}");
        }
        else
        {
            s_failures.Add(name + suffix);
            Console.WriteLine($"  [FAIL] {name}{suffix}");
        }
    }

    static string Hr(int hr) => $"hr=0x{hr:X8}";

    static string Quote(string? value) => value is null ? "null" : "'" + value.Replace("\r", "\\r").Replace("\n", "\\n") + "'";

    static void Pump(int milliseconds = 0)
    {
        long deadline = Environment.TickCount64 + milliseconds;
        while (true)
        {
            while (NativeSmoke.PeekMessageW(out MSG message, IntPtr.Zero, 0, 0, NativeSmoke.PM_REMOVE) != 0)
            {
                User32.TranslateMessage(&message);
                User32.DispatchMessageW(&message);
            }
            if (Environment.TickCount64 >= deadline) break;
            Thread.Sleep(5);
        }
    }

    static int OleSetClipboardWithRetry(IntPtr dataObject)
    {
        int hr = 0;
        for (int i = 0; i < 10; i++)
        {
            hr = NativeSmoke.OleSetClipboard(dataObject);
            if (hr == 0) return 0;
            Thread.Sleep(10);
            Pump(20);
        }
        return hr;
    }

    // 直接以非托管函数指针调用手写 COM vtable。不能用 Marshal.GetDelegateForFunctionPointer：
    // 运行时会把之前由 Marshal.GetFunctionPointerForDelegate 创建的委托（生产代码里的 GetDataCallback）
    // 按函数指针缓存并返回，导致到本测试委托类型的强制转换失败。
    static IntPtr Slot(IntPtr instance, int index) =>
        Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), index * IntPtr.Size);

    static int CallQueryInterface(IntPtr self, Guid* iid, IntPtr* interfacePointer) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Slot(self, 0))(self, iid, interfacePointer);

    static uint CallAddRef(IntPtr self) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(self, 1))(self);

    static uint CallRelease(IntPtr self) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(self, 2))(self);

    static int CallQueryContinueDrag(IntPtr self, int escapePressed, uint keyState) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, int, uint, int>)Slot(self, 3))(self, escapePressed, keyState);

    static int CallGiveFeedback(IntPtr self, uint effect) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Slot(self, 4))(self, effect);

    static int CallGetData(IntPtr self, Win32FormatEtc* format, Win32StgMedium* medium) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, Win32FormatEtc*, Win32StgMedium*, int>)Slot(self, 3))(self, format, medium);

    static int CallEnumFormatEtc(IntPtr self, uint direction, IntPtr* enumerator) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Slot(self, 8))(self, direction, enumerator);

    static int CallNext(IntPtr self, uint count, Win32FormatEtc* formats, uint* fetched) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, Win32FormatEtc*, uint*, int>)Slot(self, 3))(self, count, formats, fetched);

    static int CallSkip(IntPtr self, uint count) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Slot(self, 4))(self, count);

    static int CallReset(IntPtr self) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(self, 5))(self);

    static int CallClone(IntPtr self, IntPtr* clone) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(self, 6))(self, clone);

    static int CallDragEnter(IntPtr self, IntPtr dataObject, uint keyState, Win32PointL point, uint* effect) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, Win32PointL, uint*, int>)Slot(self, 3))(
            self, dataObject, keyState, point, effect);

    static int CallDragOver(IntPtr self, uint keyState, Win32PointL point, uint* effect) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, Win32PointL, uint*, int>)Slot(self, 4))(self, keyState, point, effect);

    static int CallDragLeave(IntPtr self) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(self, 5))(self);

    static int CallDrop(IntPtr self, IntPtr dataObject, uint keyState, Win32PointL point, uint* effect) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, Win32PointL, uint*, int>)Slot(self, 6))(
            self, dataObject, keyState, point, effect);

    /// <summary>窗口回调：记录平台事件（拖放 / 生命周期）。</summary>
    sealed class SmokeEvents : IWindowEvents, IWindowDragDropEvents
    {
        public RawDragEvent? Enter;
        public RawDragEvent? Over;
        public RawDragEvent? DropEvent;
        public int Leaves;
        public int Frames;
        public int Resizes;
        public int Closes;
        public int Closed;
        public int FocusChanges;
        public string? LastText;
        public DragDropEffects EnterResult = DragDropEffects.Copy;
        public DragDropEffects OverResult = DragDropEffects.Copy;
        public DragDropEffects DropResult = DragDropEffects.Copy;

        public void OnFrame(TimeSpan timestamp) => Frames++;
        public void OnResized(Size clientSize, double scale) => Resizes++;
        public void OnPointer(in RawPointerEvent e) { }
        public void OnKey(in RawKeyEvent e) { }
        public void OnTextInput(string text) => LastText = text;
        public void OnFocusChanged(bool focused) => FocusChanges++;
        public bool OnCloseRequested() { Closes++; return true; }
        public void OnClosed() => Closed++;

        public DragDropEffects OnDragEnter(RawDragEvent e) { Enter = e; return EnterResult; }
        public DragDropEffects OnDragOver(RawDragEvent e) { Over = e; return OverResult; }
        public void OnDragLeave() => Leaves++;
        public DragDropEffects OnDrop(RawDragEvent e) { DropEvent = e; return DropResult; }
    }

    /// <summary>冒烟测试自用的少量 P/Invoke（生产互操作里没有声明的入口）。</summary>
    static unsafe class NativeSmoke
    {
        public const uint PM_REMOVE = 0x0001;
        public const uint MIIM_STATE = 0x00000001;
        public const uint MIIM_ID = 0x00000002;
        public const uint MIIM_STRING = 0x00000040;

        [StructLayout(LayoutKind.Sequential)]
        public struct MENUITEMINFOW
        {
            public uint cbSize;
            public uint fMask;
            public uint fType;
            public uint fState;
            public uint wID;
            public IntPtr hSubMenu;
            public IntPtr hbmpChecked;
            public IntPtr hbmpUnchecked;
            public IntPtr dwItemData;
            public char* dwTypeData;
            public uint cch;
            public IntPtr hbmpItem;
        }

        [DllImport("user32.dll", ExactSpelling = true)]
        public static extern int PeekMessageW(out MSG message, IntPtr hwnd, uint filterMin, uint filterMax, uint removeMsg);
        [DllImport("user32.dll", ExactSpelling = true)]
        public static extern IntPtr GetMenu(IntPtr hwnd);
        [DllImport("user32.dll", ExactSpelling = true)]
        public static extern IntPtr GetSubMenu(IntPtr menu, int position);
        [DllImport("user32.dll", ExactSpelling = true)]
        public static extern int GetMenuItemCount(IntPtr menu);
        [DllImport("user32.dll", ExactSpelling = true)]
        public static extern int GetMenuItemInfoW(IntPtr menu, uint item, int byPosition, MENUITEMINFOW* info);
        [DllImport("user32.dll", ExactSpelling = true)]
        public static extern int GetWindowRect(IntPtr hwnd, RECT* rect);
        [DllImport("user32.dll", ExactSpelling = true)]
        public static extern int IsWindow(IntPtr hwnd);
        [DllImport("user32.dll", ExactSpelling = true)]
        public static extern int IsWindowEnabled(IntPtr hwnd);

        [DllImport("ole32.dll", ExactSpelling = true)]
        public static extern int OleSetClipboard(IntPtr dataObject);
        [DllImport("ole32.dll", ExactSpelling = true)]
        public static extern int OleGetClipboard(out IntPtr dataObject);
        [DllImport("ole32.dll", ExactSpelling = true)]
        public static extern int OleFlushClipboard();
    }
}
