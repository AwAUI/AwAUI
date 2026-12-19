// Linux 运行时探针：真实的 AwAUI 桌面应用，供 build/linux-runtime/ 的容器检查从进程外驱动。
//
// 窗口内容：
//   - 按钮 "Press me"（AT-SPI push button，动作 click）；点击把计数写进状态文本
//   - 单行输入框 "Probe input"（含非 ASCII 与 emoji，检查码位偏移）
//   - 多行文本框 "Probe area"（多行多句，检查 word / sentence / line 边界）
// 托盘：标题、工具提示、16×16 图标与菜单（Ping / Add item / Quit）；"Add item" 改变菜单结构以触发 LayoutUpdated。
//
// 所有可观察事件以 "PROBE " 前缀写到标准输出，断言在 Python 检查脚本里完成。
// 用法：AwAUI.Linux.Runtime.Smoke [--timeout 秒]；AWAUI_LINUX_BACKEND=x11|wayland 选择后端。

using System;
using System.Globalization;
using System.Threading;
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
    static NativeMenu? s_menu;
    static int s_extraItems;

    static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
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
            })
            .ConfigureHost((host, _) =>
            {
                Log("window-ready backend=" + host.BackendName
                    + " a11y=" + (host.Window.Accessibility is null ? "none" : host.Window.Accessibility.GetType().Name));
            });

        // 超时保护：容器脚本异常退出时进程也不会一直挂着
        var watchdog = new Timer(_ =>
        {
            Log("timeout");
            Environment.Exit(3);
        }, null, TimeSpan.FromSeconds(timeoutSeconds), Timeout.InfiniteTimeSpan);

        int exit = builder.Run(args, context =>
        {
            CreateTray(context.Platform);
            return new ProbeView();
        });
        watchdog.Dispose();
        s_tray?.Dispose();
        Log("exit " + exit.ToString(CultureInfo.InvariantCulture));
        return exit;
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
        tray.Menu = s_menu;
        tray.Clicked += () => Log("tray-activate");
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
