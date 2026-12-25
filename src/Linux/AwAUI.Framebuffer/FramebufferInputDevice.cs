using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using AwAUI.Platform;
using static AwAUI.Framebuffer.FramebufferNative;

namespace AwAUI.Framebuffer;

internal readonly record struct FramebufferInputEvent(ushort Type, ushort Code, int Value);

/// <summary>共享非阻塞 evdev 读取。仅在有匹配的指针能力时保留描述符。</summary>
internal sealed unsafe class FramebufferInputDevice : IDisposable
{
    const int BitSetBytes = 64;
    readonly FramebufferTouchDecoder? _touch;
    public FramebufferMouseDecoder? Mouse { get; }
    public int Descriptor { get; private set; }

    FramebufferInputDevice(int descriptor, FramebufferTouchDecoder? touch, FramebufferMouseDecoder? mouse)
    {
        Descriptor = descriptor;
        _touch = touch;
        Mouse = mouse;
    }

    public static FramebufferInputDevice? TryOpen(PixelSize size, bool mouse)
    {
        string? path = Environment.GetEnvironmentVariable(mouse ? "AWAUI_MOUSE_DEVICE" : "AWAUI_TOUCH_DEVICE");
        if (string.Equals(path, "none", StringComparison.OrdinalIgnoreCase)) return null;
        if (!string.IsNullOrWhiteSpace(path)) return Open(path, size, mouse);
        try
        {
            foreach (string candidate in Directory.EnumerateFiles("/dev/input", "event*")
                         .Take(64).Order(StringComparer.Ordinal))
                if (Open(candidate, size, mouse) is { } device) return device;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return null;
    }

    static FramebufferInputDevice? Open(string path, PixelSize size, bool mouse)
    {
        int fd = open(path, O_RDONLY | O_NONBLOCK | O_CLOEXEC, 0);
        if (fd < 0) return null;
        FramebufferInputDevice? result = null;
        try
        {
            Span<byte> axes = stackalloc byte[BitSetBytes];
            Span<byte> keys = stackalloc byte[BitSetBytes];
            if (!ReadBits(fd, mouse ? EV_REL : EV_ABS, axes) || !ReadBits(fd, EV_KEY, keys)) return null;
            if (mouse)
            {
                if (!IsMouse(axes, keys)) return null;
                result = new(fd, null, new FramebufferMouseDecoder(size));
            }
            else
            {
                if (!Has(keys, BTN_TOUCH) && !Has(keys, BTN_TOOL_FINGER)) return null;
                bool mt = Has(axes, ABS_MT_POSITION_X) && Has(axes, ABS_MT_POSITION_Y);
                if (!mt && !(Has(axes, ABS_X) && Has(axes, ABS_Y))) return null;
                FbInputAbsInfo x = default, y = default, pressure = default;
                if (ioctl(fd, EvIoCGAbs(mt ? ABS_MT_POSITION_X : ABS_X), ref x) < 0 ||
                    ioctl(fd, EvIoCGAbs(mt ? ABS_MT_POSITION_Y : ABS_Y), ref y) < 0) return null;
                _ = ioctl(fd, EvIoCGAbs(ABS_PRESSURE), ref pressure);
                result = new(fd, new FramebufferTouchDecoder(size.Width, size.Height, x, y, pressure), null);
            }
            return result;
        }
        finally
        {
            if (result is null) close(fd);
        }
    }

    static bool ReadBits(int fd, ushort type, Span<byte> bits)
    {
        bits.Clear(); // ioctl 只填充驱动实现的位数
        fixed (byte* p = bits) return ioctl(fd, EvIoCGBit(type, bits.Length), (IntPtr)p) >= 0;
    }

    static bool Has(ReadOnlySpan<byte> bits, int bit) =>
        bit / 8 < bits.Length && (bits[bit / 8] & (1 << (bit % 8))) != 0;

    internal static bool IsMouse(ReadOnlySpan<byte> relative, ReadOnlySpan<byte> keys) =>
        Has(relative, REL_X) && Has(relative, REL_Y) && Has(keys, BTN_LEFT);

    /// <summary>Linux input_event 的时间戳占两个原生字，ARMv7 共 16 字节，LP64 共 24 字节。</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct InputEvent
    {
        public nint Seconds, Microseconds;
        public ushort Type, Code;
        public int Value;
    }

    public bool Process(short flags, Action<RawPointerEvent> sink)
    {
        if (Descriptor < 0 || (flags & (POLLERR | POLLHUP | POLLNVAL)) != 0) return false;
        if ((flags & POLLIN) == 0) return true;
        const int capacity = 64;
        var buffer = stackalloc InputEvent[capacity];
        int bytes = sizeof(InputEvent) * capacity;
        for (int pass = 0; pass < 4 && Descriptor >= 0; pass++)
        {
            nint count = read(Descriptor, (byte*)buffer, (nuint)bytes);
            if (count < 0) return Marshal.GetLastPInvokeError() is 4 or 11; // EINTR / EAGAIN
            if (count == 0 || count % sizeof(InputEvent) != 0) return false;
            int n = (int)count / sizeof(InputEvent);
            for (int i = 0; i < n && Descriptor >= 0; i++)
            {
                var input = new FramebufferInputEvent(buffer[i].Type, buffer[i].Code, buffer[i].Value);
                if (Mouse is { } mouse) mouse.Process(input, sink);
                else _touch!.Process(input, sink);
            }
            if (count < bytes) break;
        }
        return true;
    }

    public void Dispose()
    {
        if (Descriptor < 0) return;
        close(Descriptor);
        Descriptor = -1;
    }
}

internal static class FramebufferClock
{
    internal static TimeSpan MonotonicTime() =>
        TimeSpan.FromSeconds(System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency);
}
