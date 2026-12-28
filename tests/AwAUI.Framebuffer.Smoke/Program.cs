using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Render;
using static AwAUI.Platform.RawPointerEventType;

namespace AwAUI.Framebuffer.Smoke;

internal static class Program
{
    static int Main(string[] args)
    {
        bool simulated = args is ["--simulate", _];
        int cycles = 1;
        if ((!simulated && args is not ["--device"]) ||
            (simulated && (!int.TryParse(args[1], out cycles) || cycles is < 1 or > 1024)))
        {
            Console.Error.WriteLine("Usage: AwAUI.Framebuffer.Smoke --simulate 1..1024 | --device");
            return 2;
        }

        try
        {
            if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.Arm ||
                IntPtr.Size != 4 || !BitConverter.IsLittleEndian)
                throw new PlatformNotSupportedException("Expected Linux ARM32 little-endian.");
            var platform = new FramebufferPlatform();
            using var window = platform.CreateWindow(new WindowOptions());
            if (window.Surface.Size != new PixelSize(1024, 600))
                throw new InvalidOperationException("Expected a 1024x600 framebuffer.");
            using var backend = new SoftwareRenderBackend();
            backend.ConfigureCacheOptions(new RenderCacheOptions
            {
                RasterThreads = 1, MaxGlyphCacheBytes = 512 * 1024,
                MaxRasterImageCacheBytes = 256 * 1024, MaxGradientRowCacheBytes = 1024 * 1024,
            });
            using var target = backend.CreateRenderTarget(window.Surface);
            using var screen = simulated ? File.OpenRead(Environment.GetEnvironmentVariable("AWAUI_FRAMEBUFFER_DEVICE")!) : null;
            var probe = new Probe(platform, target, screen, cycles);
            window.Events = probe;
            window.Show();
            using var refresh = simulated ? null : new Timer(_ => window.RequestFrame(), null, 1000, 1000);
            using var watchdog = new Timer(_ => platform.Exit(), null, simulated ? 60000 : 15000, Timeout.Infinite);
            platform.Run();
            probe.Verify();
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }
}

internal sealed class Probe(FramebufferPlatform platform, RenderTarget target, FileStream? screen, int cycles) : IWindowEvents
{
    // 触摸序列由本机 C 夹具写入 evdev 管道。这里独立检查框架实际交付的指针事件。
    // Type B 的指针 ID 为 slot 0 的 tracking ID + 1。第二指使用的 10 不应产生指针 11。
    static readonly (RawPointerEventType Type, int X, int Y, int TypeBId)[] Expected =
    [
        (Down, 582, 36, 8), (Up, 582, 36, 8), (Down, 451, 36, 9), (Up, 451, 36, 9),
        (Down, 0, 0, 10), (Move, 1023, 599, 10), (Up, 1023, 599, 10),
        (Down, 512, 300, 12), (Cancel, 512, 300, 12), (Down, 582, 36, 13), (Up, 582, 36, 13),
    ];

    int _events, _samples;
    bool _guarded, _presented;
    readonly bool _legacy = Environment.GetEnvironmentVariable("LEGACY_TOUCH") != null;
    readonly Stopwatch _elapsed = Stopwatch.StartNew();

    public void OnFrame(TimeSpan timestamp)
    {
        if (_presented)
        {
            if (screen == null) Sample("/proc/meminfo");
            return;
        }
        var dc = new DrawingContext();
        dc.FillRect(new Rect(0, 120, 1024, 320), new LinearGradientBrush(
            new Point(0, 120), new Point(1024, 440),
            [new GradientStop(0, Color.Black), new GradientStop(1, Color.White)]));
        target.Render(dc.Finish(), new RenderOptions(Color.Black));
        _presented = true;
        Sample(screen == null ? "/proc/meminfo" : "/tmp/normal");
    }

    void Sample(string path)
    {
        if (_guarded) return;
        using var input = File.OpenText(path);
        for (int i = 0; i < 32 && input.ReadLine() is { } line; i++)
        {
            if (!line.StartsWith("MemAvailable:", StringComparison.Ordinal)) continue;
            int available = int.Parse(line["MemAvailable:".Length..].Trim().Split(' ')[0]);
            if (available < 12 * 1024)
            {
                _guarded = true;
                GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
                Console.WriteLine($"Refresh paused: available={available} KiB heap={GC.GetTotalMemory(false)} bytes");
                return;
            }
            Paint(40, 40, ++_samples % 2 == 1 ? Color.White : Color.Black);
            return;
        }
        throw new InvalidDataException("Missing MemAvailable.");
    }

    public void OnPointer(in RawPointerEvent e)
    {
        if (e.Device != PointerType.Touch) throw new InvalidOperationException("Expected touch input.");
        int x = (int)MathF.Round(e.Position.X), y = (int)MathF.Round(e.Position.Y);
        if (screen != null)
        {
            var (type, px, py, typeBId) = Expected[_events % Expected.Length];
            int id = _legacy ? 1 : typeBId;
            var changed = type is Down or Up ? PointerButtons.Left : PointerButtons.None;
            var buttons = type is Down or Move ? PointerButtons.Left : PointerButtons.None;
            if ((e.Type, x, y) != (type, px, py) || e.PointerId != id ||
                e.ChangedButton != changed || e.Buttons != buttons)
                throw new InvalidOperationException(
                    $"Touch {_events}: {e.Type} ({x},{y}) id={e.PointerId} changed={e.ChangedButton} buttons={e.Buttons}, " +
                    $"expected {type} ({px},{py}) id={id} changed={changed} buttons={buttons}.");
        }
        _events++;
        if (!_guarded) Paint(x, y, e.Type is Down or Move ? Color.White : Color.Black);
        if (screen == null) return;
        if (_events == 2)
        {
            Sample("/tmp/boundary");
            if (_samples != 2 || _guarded) throw new InvalidOperationException("Paused at the 12 MiB boundary.");
            Sample("/tmp/normal");
        }
        if (_events == cycles * Expected.Length - 2)
        {
            Sample("/tmp/pressure");
            Sample("/tmp/normal");
        }
        if (_events == cycles * Expected.Length) platform.Exit();
    }

    void Paint(int x, int y, Color color)
    {
        var dc = new DrawingContext();
        dc.FillRect(new Rect(x - 4, y - 4, 9, 9), color);
        target.Render(dc.Finish(), new RenderOptions(Color.Black, new PixelRect(x - 4, y - 4, 9, 9)));
        CheckPixel(x, y, color);
    }

    void CheckPixel(int x, int y, Color color)
    {
        if (screen == null) return;
        Span<byte> pixel = stackalloc byte[4];
        if (RandomAccess.Read(screen.SafeFileHandle, pixel, y * 4096L + x * 4) != 4 ||
            pixel[0] != color.B * 255 || pixel[1] != color.G * 255 || pixel[2] != color.R * 255)
            throw new InvalidOperationException($"Incorrect fbdev pixel at ({x},{y}).");
    }

    public void Verify()
    {
        if (screen != null)
        {
            if (_events != cycles * Expected.Length || !_guarded || _samples != 3)
                throw new InvalidOperationException($"Incomplete replay: events={_events}, samples={_samples}, guard={_guarded}.");
            CheckPixel(40, 40, Color.White);
        }
        else if (!_presented || _events == 0) throw new InvalidOperationException("Display or touch missing after 15 seconds.");
        Console.WriteLine($"PASS ARM32 fbdev 1024x600 events={_events} samples={_samples} guard={_guarded} elapsed={_elapsed.ElapsedMilliseconds}ms");
    }

    public void OnResized(Size clientSize, double scale) { }
    public void OnKey(in RawKeyEvent e) { }
    public void OnTextInput(string text) { }
    public void OnFocusChanged(bool focused) { }
    public bool OnCloseRequested() => true;
    public void OnClosed() { }
}
