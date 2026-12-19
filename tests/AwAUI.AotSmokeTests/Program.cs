using System;
using System.Collections.Generic;
using System.IO;
using AwAUI;
using AwAUI.Desktop;
using AwAUI.Headless;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.Themes.Fluent;
using AwAUI.UI;

namespace AwAUI.AotSmokeTests;

internal static class Program
{
    public static int Main(string[] args)
    {
        string outputPath = ParseOutput(args);
        if (Array.IndexOf(args, "--desktop-check") >= 0)
        {
            // 保留 AwAppBuilder 桌面组合根在裁剪图中的可达性（验证桌面后端代码可无警告裁剪）
            // 显式触发平台检测（而不是等到 Run），让桌面平台创建路径进入裁剪图
#pragma warning disable CS0618 // UsePlatformDetect 已是默认行为，这里只为保留可达性
            using var builder = AwAppBuilder.Create()
                .UsePlatformDetect()
                .UseSoftwareRenderer();
#pragma warning restore CS0618
            return builder is not null ? 0 : 1;
        }

        var platform = new HeadlessPlatform { DefaultScale = 2 };
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Title = "AOT Smoke", Size = new Size(480, 320) });
        using var renderer = new SoftwareRenderBackend();
        var lifetime = new SingleViewApplicationLifetime(window, platform, renderer, CreateTextEngine())
        {
            HostConfiguring = host => host.UseFluentTheme(),
        };

        using var session = lifetime.Attach(new SmokeApplication(), args);
        platform.RunFrame();

        var host = lifetime.Host ?? throw new InvalidOperationException("Host was not created.");
        var button = FindById(host.Root.RootElement, "increment")
            ?? throw new InvalidOperationException("Increment button not found.");
        var center = button.BoundingRect.Center;
        window.SendPointer(new RawPointerEvent(RawPointerEventType.Move, PointerType.Mouse, 1, center, PointerButtons.None, PointerButtons.None, KeyModifiers.None, TimeSpan.Zero));
        window.SendPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1, center, PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.Zero));
        window.SendPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1, center, PointerButtons.Left, PointerButtons.None, KeyModifiers.None, TimeSpan.Zero));
        platform.RunFrame();

        var count = FindById(host.Root.RootElement, "count")
            ?? throw new InvalidOperationException("Count element not found.");
        if (!string.Equals(count.TextContent, "Clicks: 1", StringComparison.Ordinal))
            throw new InvalidOperationException($"Expected 'Clicks: 1', got '{count.TextContent}'.");

        var framebuffer = window.Framebuffer ?? throw new InvalidOperationException("No framebuffer rendered.");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        PngCodec.Save(framebuffer, outputPath);
        Console.WriteLine($"AOT smoke passed: {framebuffer.Width}x{framebuffer.Height} -> {outputPath}");
        return 0;
    }

    static string ParseOutput(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == "--headless" || args[i] == "--out") return args[i + 1];
        return "aot-smoke.png";
    }

    static TextEngine CreateTextEngine()
    {
        var fonts = new FontCollection();
        using var stream = typeof(Program).Assembly.GetManifestResourceStream("AwAUI.AotSmokeTests.NotoSans-Regular.ttf")
            ?? throw new InvalidOperationException("Embedded font missing.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        fonts.Register(buffer.ToArray());
        foreach (string family in new[] { "sans-serif", "system-ui", "ui-sans-serif" })
            fonts.SetGenericFamily(family, "Noto Sans");
        return new DefaultTextEngine(fonts);
    }

    static Element? FindById(Element root, string id)
    {
        var stack = new Stack<Element>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var e = stack.Pop();
            if (e.Id == id) return e;
            foreach (var child in e.Children) stack.Push(child);
        }
        return null;
    }

    sealed class SmokeApplication : Application
    {
        public override void OnFrameworkInitializationCompleted()
        {
            if (Lifetime is SingleViewApplicationLifetime singleView)
                singleView.MainView = new SmokeView();
        }
    }
}
