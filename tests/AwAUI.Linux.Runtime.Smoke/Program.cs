// Linux 运行时探针：真实的 AwAUI 桌面应用，供 build/linux-runtime/ 的容器检查从进程外驱动。
//
// 窗口内容：
//   - 按钮 "Press me"（AT-SPI push button，动作 click）；点击把计数写进状态文本
//   - 单行输入框 "Probe input"（含非 ASCII 与 emoji，检查码位偏移）
//   - 多行文本框 "Probe area"（多行多句，检查 word / sentence / line 边界）
// 托盘：标题、工具提示、16×16 图标与菜单（Ping / Add item / Checked / Disabled / Share mail / Quit）；
//   "Add item" 改变菜单结构以触发 LayoutUpdated；"Disabled" 不可用（enabled=false）；
//   "Share mail" 经 Platform.Share 分享（Linux 上是 Email portal / xdg-email 撰写邮件），内容见 PROBE_SHARE_* 环境变量。
//
// PROBE_TRAY_CONTEXT=1：托盘不设菜单，改为订阅 ContextRequested；每次 Clicked 在“有菜单 / 没有菜单”之间切换。
//
// --kiosk：全屏启动 → 恢复 → 再次全屏，在每次切换后记录实际呈现的窗口尺寸与焦点。
// 所有可观察事件以 "PROBE " 前缀写到标准输出，断言在 Python 检查脚本里完成。
// 用法：AwAUI.Linux.Runtime.Smoke [--timeout 秒]；AWAUI_LINUX_BACKEND=x11|wayland 选择后端，
// AWAUI_LINUX_BACKEND=gtk 时用 UsePlatform(new GtkPlatform()) 选择 GTK 宿主后端（GDK 按 WAYLAND_DISPLAY / GDK_BACKEND 连 Wayland 或 X11）。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Desktop;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwAUI.Linux.Runtime.Smoke;

internal static class Program
{
    /// <summary>单行输入框初值：组合字符以外的非 BMP 字符（emoji）在 UTF-16 中占两个代码单元，AT-SPI 偏移按码位计。</summary>
    internal const string InputText = "Grüße 👋🏽 from AwAUI";

    /// <summary>多行文本框初值：两行、三句，用于 word / sentence / line 边界。</summary>
    internal const string AreaText = "Hello wörld. Ünïcode 🙂 test!\nSecond line here. End";

    static TrayIcon? s_tray;
    static PlatformBackend? s_platform;
    static NativeMenu? s_menu;
    static int s_extraItems;

    static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        bool kiosk = Array.IndexOf(args, "--kiosk") >= 0;
        int timeoutSeconds = 300;
        int index = Array.IndexOf(args, "--timeout");
        if (index >= 0 && index + 1 < args.Length)
            timeoutSeconds = int.Parse(args[index + 1], CultureInfo.InvariantCulture);

        using var builder = AwAppBuilder.Create()
            .UseWindow(options =>
            {
                options.Title = "AwAUI runtime probe";
                options.AppId = "awaui-runtime-probe";
                options.Size = new Size(480, 320);
                if (kiosk) options.State = WindowState.FullScreen;
            })
            .ConfigureHost((host, _) =>
            {
                if (kiosk) ObserveKiosk(host);
                Log("window-ready backend=" + host.BackendName
                    + " a11y=" + (host.Window.Accessibility is null ? "none" : host.Window.Accessibility.GetType().Name));
            });
        if (string.Equals(Environment.GetEnvironmentVariable("AWAUI_LINUX_BACKEND"), "gtk", StringComparison.OrdinalIgnoreCase))
            builder.UsePlatform(new AwAUI.Linux.Gtk.GtkPlatform());

        // 超时保护：容器脚本异常退出时进程也不会一直挂着
        var watchdog = new Timer(_ =>
        {
            Log("timeout");
            Environment.Exit(3);
        }, null, TimeSpan.FromSeconds(timeoutSeconds), Timeout.InfiniteTimeSpan);

        int exit = builder.Run(args, context =>
        {
            s_platform = context.Platform;
            // Flatpak 沙箱里有 /.flatpak-info，snap 里 snap run 设置 SNAP_NAME：检查脚本据此确认探针确实运行在沙箱里
            string? snap = Environment.GetEnvironmentVariable("SNAP_NAME");
            Log("platform " + context.Platform.Name
                + (File.Exists("/.flatpak-info") ? " sandbox=flatpak" : !string.IsNullOrEmpty(snap) ? " sandbox=snap:" + snap : ""));
            CreateTray(context.Platform);
            return new ProbeView();
        });
        watchdog.Dispose();
        s_tray?.Dispose();
        Log("exit " + exit.ToString(CultureInfo.InvariantCulture));
        return exit;
    }

    static void ObserveKiosk(UIHost host)
    {
        var window = host.Window;
        var expected = new[] { WindowState.FullScreen, WindowState.Normal, WindowState.FullScreen };
        int step = 0;
        host.FrameCompleted += h =>
        {
            if (!h.LastFrame.Rendered || step == expected.Length || window.WindowState != expected[step]) return;
            var size = window.ClientSize;
            Log(FormattableString.Invariant($"kiosk step={step} state={window.WindowState} size={size.Width}x{size.Height} scale={window.RenderScale} active={window.IsActive}"));
            int next = ++step;
            h.Dispatcher!.Post(() =>
            {
                if (next == expected.Length) window.Close();
                else window.SetWindowState(expected[next]);
            });
        };
    }

    internal static void Log(string message)
    {
        Console.WriteLine("PROBE " + message);
        Console.Out.Flush();
    }

    static void CreateTray(PlatformBackend platform)
    {
        var provider = platform.GetService<TrayIconProvider>();
        if (provider is null || !provider.IsSupported)
        {
            Log("tray unsupported");
            return;
        }

        s_menu = new NativeMenu();
        s_menu.Items.Add(new NativeMenuItem("Ping", () => Log("tray-menu ping")));
        s_menu.Items.Add(new NativeMenuItem("Add item", AddMenuItem));
        s_menu.Items.Add(new NativeMenuItem { Text = "Checked", IsChecked = true });
        s_menu.Items.Add(new NativeMenuItem("Disabled", () => Log("tray-menu disabled")) { IsEnabled = false });
        s_menu.Items.Add(new NativeMenuItem("Share mail", Share));
        s_menu.Items.Add(NativeMenuItem.Separator());
        s_menu.Items.Add(new NativeMenuItem("Quit", () =>
        {
            Log("tray-menu quit");
            Environment.Exit(0);
        }));

        var tray = provider.Create();
        tray.Title = "AwAUI probe";
        tray.ToolTip = "AwAUI probe tooltip";
        tray.Icon = CreateIcon();
        if (Environment.GetEnvironmentVariable("PROBE_TRAY_CONTEXT") == "1")
        {
            tray.ContextRequested += () => Log("tray-context");
            tray.Clicked += () =>
            {
                tray.Menu = tray.Menu is null ? s_menu : null;
                Log(tray.Menu is null ? "tray-menu-cleared" : "tray-menu-set");
            };
        }
        else
        {
            tray.Menu = s_menu;
            tray.Clicked += () => Log("tray-activate");
        }
        s_tray = tray;
        Log("tray created type=" + tray.GetType().Name);
    }

    static void AddMenuItem()
    {
        if (s_menu is null) return;
        s_extraItems++;
        string text = "Extra " + s_extraItems.ToString(CultureInfo.InvariantCulture);
        s_menu.Items.Insert(s_menu.Items.Count - 2, new NativeMenuItem(text, () => Log("tray-menu " + text)));
        s_menu.NotifyChanged();
        Log("tray-menu add-item " + text);
    }

    /// <summary>
    /// 分享一封邮件：标题 / 文本 / 链接 / 附件取 PROBE_SHARE_TITLE / _TEXT / _URI / _FILES（附件路径以 ':' 分隔，
    /// 不存在的文件按名字在临时目录里创建）。默认值含非 ASCII、换行、逗号与单引号，检查邮件程序收到的内容是否完整。
    /// </summary>
    static void Share()
    {
        var share = s_platform?.GetService<IShareService>();
        Log("share supported=" + (share?.IsSupported == true ? "true" : "false"));
        if (share is null) return;
        string? Env(string name, string fallback) => Environment.GetEnvironmentVariable(name) is { } value ? value : fallback;
        var files = new List<StorageFile>();
        foreach (string path in (Env("PROBE_SHARE_FILES", "/tmp/awaui-share/report.txt:/tmp/awaui-share/second file.csv") ?? "")
                     .Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!File.Exists(path))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "AwAUI share attachment " + Path.GetFileName(path) + "\n");
            }
            files.Add(new LocalFile(path));
        }
        string? uri = Env("PROBE_SHARE_URI", "https://example.com/awaui?a=1&b=2");
        var request = new ShareRequest
        {
            Title = Env("PROBE_SHARE_TITLE", "AwAUI share Grüße"),
            Text = Env("PROBE_SHARE_TEXT", "Hello from AwAUI, it's a test.\nSecond line"),
            Uri = string.IsNullOrEmpty(uri) ? null : new Uri(uri),
            Files = files,
        };
        Log("share start files=" + files.Count.ToString(CultureInfo.InvariantCulture));
        _ = share.ShareAsync(request).ContinueWith(t => Log("share result=" + (t.IsCompletedSuccessfully ? t.Result.ToString() : t.Status.ToString())),
            TaskScheduler.Default);
    }

    /// <summary>16×16 纯红不透明图标：IconPixmap 的 ARGB32 字节可以直接断言（每像素 FF FF 00 00）。</summary>
    static Bitmap CreateIcon()
    {
        const int size = 16;
        var rgba = new byte[size * size * 4];
        for (int i = 0; i < rgba.Length; i += 4)
        {
            rgba[i] = 255;
            rgba[i + 1] = 0;
            rgba[i + 2] = 0;
            rgba[i + 3] = 255;
        }
        return Bitmap.FromRgbaUnpremultiplied(rgba, new PixelSize(size, size));
    }
}

/// <summary>本机文件（只用路径；分享服务自己打开文件）。</summary>
internal sealed class LocalFile(string path) : StorageFile
{
    public override string Name => System.IO.Path.GetFileName(path);
    public override string Path => path;
    public override Task<Stream> OpenReadAsync() => Task.FromResult<Stream>(File.OpenRead(path));
    public override Task<Stream> OpenWriteAsync() => Task.FromResult<Stream>(File.Create(path));
}

/// <summary>探针窗口内容：按钮、状态文本、受控单行输入框与多行文本框。</summary>
internal sealed partial class ProbeView : Component
{
    readonly State<int> _clicks = new(0);
    readonly State<string> _input = new(Program.InputText);
    readonly State<string> _area = new(Program.AreaText);

    protected override Node Build() => new Div
    {
        Style = "display: flex; flex-direction: column; gap: 8px; padding: 12px; width: 100%; height: 100%;",
        Children =
        [
            new Button("Press me")
            {
                Id = "probe-button",
                OnClick = _ =>
                {
                    _clicks.Value++;
                    Program.Log("button-clicked " + _clicks.Value.ToString(CultureInfo.InvariantCulture));
                },
            },
            new AwAUI.UI.Text("Clicks: " + _clicks.Value.ToString(CultureInfo.InvariantCulture)) { Id = "probe-status" },
            new Input
            {
                Id = "probe-input",
                AriaLabel = "Probe input",
                Value = _input.Value,
                OnInput = e =>
                {
                    _input.Value = e.Value;
                    Program.Log("input-changed " + e.Value);
                },
            },
            new TextArea
            {
                Id = "probe-area",
                AriaLabel = "Probe area",
                Style = "height: 80px;",
                Value = _area.Value,
                OnInput = e =>
                {
                    _area.Value = e.Value;
                    Program.Log("area-changed " + e.Value.Replace("\n", "\\n", StringComparison.Ordinal));
                },
            },
        ],
    };
}
