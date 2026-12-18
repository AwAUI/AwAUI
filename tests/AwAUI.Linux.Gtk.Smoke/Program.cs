using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwAUI;
using AwAUI.Linux.Gtk;
using AwAUI.Platform;
using AwAUI.X11.Smoke;

if (!OperatingSystem.IsLinux()) return 0;
// XTest 会移动整个显示器上的指针并发送按键，只在显式指定的隔离会话中运行。
if (args is not ["--xvfb"])
{
    Console.Error.WriteLine("Usage: xvfb-run -a env GDK_BACKEND=x11 dotnet run --project tests/AwAUI.Linux.Gtk.Smoke -- --xvfb");
    return 2;
}

using var platform = new GtkPlatform();
using var window = platform.CreateWindow(new WindowOptions
{
    Size = new Size(400, 300),
    InputRegion = new WindowInputRegion(new Rect(90, 70, 20, 20)),
});
IntPtr display = NativeSmoke.XOpenDisplay(null);
if (display == IntPtr.Zero) return 2;
try
{
    if (window.StorageProvider is not { } storage || !ReferenceEquals(storage, window.GetFeature<StorageProvider>())
        || platform.StorageProvider is null || !ReferenceEquals(platform.StorageProvider, platform.GetService<StorageProvider>()))
    {
        Console.Error.WriteLine("Missing GTK file chooser service.");
        return 1;
    }
    var events = new InputEvents(platform, window, display);
    window.Events = events;
    window.Show();
    window.RequestFrame();
    _ = Task.Delay(TimeSpan.FromSeconds(5)).ContinueWith(_ => platform.Dispatcher.Post(platform.Exit));
    platform.Run();

    Console.WriteLine($"{platform.Name}: {string.Join(", ", events.Pointers)}, keys: {string.Join(", ", events.Keys)}, text: '{events.Text}'");
    Console.WriteLine($"Input outside the region: {events.Outside}");
    return !events.Outside && events.Pointers is [RawPointerEventType.Down, RawPointerEventType.Up, RawPointerEventType.Wheel]
        && events.Keys is [RawKeyEventType.Down, RawKeyEventType.Up] && events.Text == "a" ? 0 : 1;
}
finally
{
    NativeSmoke.XCloseDisplay(display);
}

sealed class InputEvents(GtkPlatform platform, WindowImpl window, IntPtr display) : IWindowEvents
{
    static readonly Point s_target = new(100, 80);
    bool _sent;
    int _frames;
    public bool Outside { get; private set; }

    public List<RawPointerEventType> Pointers { get; } = new();
    public List<RawKeyEventType> Keys { get; } = new();
    public string Text { get; private set; } = "";

    public void OnFrame(TimeSpan timestamp)
    {
        if (_sent) return;
        // 映射后的第一次 layout / draw 才能确定客户区到 GdkSurface 的偏移。
        if (++_frames < 3)
        {
            window.RequestFrame();
            return;
        }
        // 独立 Xvfb 中窗口位于原点。XTest 使用设备像素，窗口事件使用逻辑像素。
        double scale = window.RenderScale;
        NativeSmoke.XTestFakeMotionEvent(display, -1, 50, 40, 0);
        NativeSmoke.XTestFakeButtonEvent(display, 1, 1, 0);
        NativeSmoke.XTestFakeButtonEvent(display, 1, 0, 0);
        NativeSmoke.XTestFakeMotionEvent(display, -1, (int)(s_target.X * scale), (int)(s_target.Y * scale), 0);
        NativeSmoke.XFlush(display);
        window.RequestFrame();
    }

    public void OnPointer(in RawPointerEvent e)
    {
        if (e.Position != s_target)
        {
            if (e.Type == RawPointerEventType.Down) Outside = true;
            return;
        }
        if (!_sent && e.Type is RawPointerEventType.Enter or RawPointerEventType.Move)
        {
            // 等自绘区实际收到指针再发送点击、滚轮和按键，避免依赖窗口映射耗时。
            _sent = true;
            NativeSmoke.XTestFakeButtonEvent(display, 1, 1, 0);
            NativeSmoke.XTestFakeButtonEvent(display, 1, 0, 0);
            NativeSmoke.XTestFakeButtonEvent(display, 4, 1, 0);
            NativeSmoke.XTestFakeButtonEvent(display, 4, 0, 0);
            byte key = NativeSmoke.XKeysymToKeycode(display, 'a');
            NativeSmoke.XTestFakeKeyEvent(display, key, 1, 0);
            NativeSmoke.XTestFakeKeyEvent(display, key, 0, 0);
            NativeSmoke.XFlush(display);
        }
        if (e.ChangedButton == PointerButtons.Left || e.WheelDeltaY > 0)
            Pointers.Add(e.Type);
    }

    public void OnKey(in RawKeyEvent e)
    {
        if (e.Key != PhysicalKey.KeyA) return;
        Keys.Add(e.Type);
        if (e.Type == RawKeyEventType.Up) platform.Exit();
    }

    public void OnTextInput(string text) => Text += text;
    public void OnResized(Size clientSize, double scale) { }
    public void OnFocusChanged(bool focused) { }
    public bool OnCloseRequested() => true;
    public void OnClosed() { }
}
