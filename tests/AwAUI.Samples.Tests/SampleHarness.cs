using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AwAUI.Headless;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.Themes.Fluent;
using AwAUI.UI;

namespace AwAUI.Samples.Tests;

/// <summary>
/// 统一无头测试夹具：经 <see cref="SingleViewApplicationLifetime"/> 启动任意示例的 <see cref="Application"/>，
/// 提供确定性时钟、元素查找与真实指针/键盘/文本输入辅助。
/// </summary>
internal sealed class SampleHarness : IDisposable
{
    readonly SoftwareRenderBackend _renderer = new();
    readonly IDisposable _session;
    readonly List<UIDiagnostic> _diagnostics = new();
    TimeSpan _time;

    public SampleHarness(Application application, bool useFluentTheme = false, float width = 1280, float height = 860, double scale = 1)
    {
        Platform = new HeadlessPlatform { DefaultScale = scale };
        Window = (HeadlessWindow)Platform.CreateWindow(new WindowOptions { Size = new Size(width, height) });
        Clock = new ManualUIClock();
        Lifetime = new SingleViewApplicationLifetime(Window, Platform, _renderer, CreateTextEngine())
        {
            HostConfiguring = host =>
            {
                host.Root.Clock = Clock;
                host.Root.Diagnostic += _diagnostics.Add;
                if (useFluentTheme) host.UseFluentTheme();
            },
        };
        _session = Lifetime.Attach(application);
        Settle(16);
    }

    public HeadlessPlatform Platform { get; }
    public HeadlessWindow Window { get; }
    public ManualUIClock Clock { get; }
    public SingleViewApplicationLifetime Lifetime { get; }
    public UIHost Host => Lifetime.Host ?? throw new InvalidOperationException("Host is not attached.");
    public Element Root => Host.Root.RootElement;
    public IReadOnlyList<UIDiagnostic> Diagnostics => _diagnostics;

    public void Settle(int frames = 4)
    {
        for (int i = 0; i < frames; i++)
        {
            Clock.Advance(Platform.FrameInterval);
            Platform.RunFrame();
        }
    }

    public void Advance(int milliseconds)
    {
        Clock.Advance(TimeSpan.FromMilliseconds(milliseconds));
        Settle(4);
    }

    public List<Element> All(Func<Element, bool> predicate)
    {
        var result = new List<Element>();
        var stack = new Stack<Element>();
        stack.Push(Root);
        while (stack.Count > 0)
        {
            var e = stack.Pop();
            if (predicate(e)) result.Add(e);
            for (int i = e.Children.Count - 1; i >= 0; i--) stack.Push(e.Children[i]);
        }
        return result;
    }

    public Element Find(Func<Element, bool> predicate) => All(predicate).Single();
    public Element? TryFind(Func<Element, bool> predicate) => All(predicate).FirstOrDefault();
    public Element ById(string id) => Find(e => e.Id == id);
    public bool HasText(string text) => All(e => e.TextContent == text).Count > 0;

    public void Click(Element element) => Click(element, PointerButtons.Left);

    public void Click(Element element, PointerButtons button)
    {
        var p = element.GetBoundingClientRect().Center;
        SendPointer(RawPointerEventType.Move, p, PointerButtons.None, PointerButtons.None);
        SendPointer(RawPointerEventType.Down, p, button, button);
        SendPointer(RawPointerEventType.Up, p, button, PointerButtons.None);
        Settle(4);
    }

    public void Type(string text)
    {
        Window.SendText(text);
        Settle(2);
    }

    public void Key(PhysicalKey key)
    {
        Window.SendKey(new RawKeyEvent(RawKeyEventType.Down, key, KeyModifiers.None, false, 0, _time));
        Window.SendKey(new RawKeyEvent(RawKeyEventType.Up, key, KeyModifiers.None, false, 0, _time));
        Settle(2);
    }

    void SendPointer(RawPointerEventType type, Point p, PointerButtons changed, PointerButtons buttons)
    {
        _time += TimeSpan.FromMilliseconds(16);
        Window.SendPointer(new RawPointerEvent(type, PointerType.Mouse, 1, p, changed, buttons, KeyModifiers.None, _time));
    }

    public void AssertHealthyFrame(string label)
    {
        var fb = Window.Framebuffer;
        Assert.NotNull(fb);
        Assert.True(fb!.Width > 0 && fb.Height > 0, $"{label}: framebuffer is empty.");
        Assert.True(PngCodec.Encode(fb).Length > 2048, $"{label}: rendered frame appears blank.");
        Assert.DoesNotContain(_diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    public void Dispose()
    {
        _session.Dispose();
        _renderer.Dispose();
    }

    static TextEngine CreateTextEngine()
    {
        var fonts = new FontCollection();
        fonts.RegisterFile(Path.Combine(FindRepoRoot(), "tests", "TestFiles", "Fonts", "NotoSans-Regular.ttf"));
        foreach (string generic in new[] { "sans-serif", "system-ui", "ui-sans-serif", "serif", "monospace", "ui-monospace" })
            fonts.SetGenericFamily(generic, "Noto Sans");
        return new DefaultTextEngine(fonts);
    }

    static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "AwAUI.slnx"))) return dir.FullName;
        throw new DirectoryNotFoundException("Repository root not found above " + AppContext.BaseDirectory);
    }
}
