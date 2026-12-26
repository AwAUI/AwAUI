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
    public FramebufferTouchDecoder? Touch { get; }
    public FramebufferMouseDecoder? Mouse { get; }
    public int Descriptor { get; private set; }

    FramebufferInputDevice(int descriptor, FramebufferTouchDecoder? touch, FramebufferMouseDecoder? mouse)
    {
        Descriptor = descriptor;
        Touch = touch;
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
                         .Order(StringComparer.Ordinal).Take(64))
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
            if (!ReadBits(fd, mouse ? EV_REL : EV_ABS, axes)) return null;
            // 纯 Type B 设备可以完全没有 EV_KEY。
            if (!ReadBits(fd, EV_KEY, keys)) keys.Clear();
            if (mouse)
            {
                if (!IsMouse(axes, keys)) return null;
                result = new(fd, null, new FramebufferMouseDecoder(size));
            }
            else
            {
                if (SelectTouchMode(axes, keys) is not { } mode) return null;
                bool mt = mode == FramebufferTouchMode.TypeB;
                FbInputAbsInfo x = default, y = default, pressure = default;
                if (ioctl(fd, EvIoCGAbs(mt ? ABS_MT_POSITION_X : ABS_X), ref x) < 0 ||
                    ioctl(fd, EvIoCGAbs(mt ? ABS_MT_POSITION_Y : ABS_Y), ref y) < 0) return null;
                _ = ioctl(fd, EvIoCGAbs(mt ? ABS_MT_PRESSURE : ABS_PRESSURE), ref pressure);
                result = new(fd, new FramebufferTouchDecoder(size.Width, size.Height, mode, x, y, pressure,
                    Has(keys, BTN_TOUCH) ? BTN_TOUCH : BTN_TOOL_FINGER), null);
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

    internal static FramebufferTouchMode? SelectTouchMode(ReadOnlySpan<byte> axes, ReadOnlySpan<byte> keys)
    {
        bool x = Has(axes, ABS_MT_POSITION_X), y = Has(axes, ABS_MT_POSITION_Y);
        bool slot = Has(axes, ABS_MT_SLOT), id = Has(axes, ABS_MT_TRACKING_ID);
        // Type A 没有可靠的 slot 生命周期，不能把兼容轴误当成独立的单点设备。
        if (x || y || slot || id) return x && y && slot && id ? FramebufferTouchMode.TypeB : null;
        return Has(axes, ABS_X) && Has(axes, ABS_Y) && (Has(keys, BTN_TOUCH) || Has(keys, BTN_TOOL_FINGER))
            ? FramebufferTouchMode.Legacy : null;
    }

    bool ResynchronizeTouch(FramebufferTouchDecoder touch)
    {
        FbInputAbsInfo x = default, y = default, slot = default;
        if (touch.Mode == FramebufferTouchMode.TypeB)
        {
            // EVIOCGABS 返回当前槽，EVIOCGMTSLOTS 的第一个值才是本后端跟踪的 slot 0。
            if (ioctl(Descriptor, EvIoCGAbs(ABS_MT_SLOT), ref slot) < 0 ||
                !ReadSlotZero(ABS_MT_POSITION_X, out x.Value) || !ReadSlotZero(ABS_MT_POSITION_Y, out y.Value))
                return false;
        }
        else if (ioctl(Descriptor, EvIoCGAbs(ABS_X), ref x) < 0 ||
                 ioctl(Descriptor, EvIoCGAbs(ABS_Y), ref y) < 0) return false;
        touch.Resynchronize(slot.Value, x.Value, y.Value);
        return true;
    }

    bool ReadSlotZero(int axis, out int value)
    {
        int* request = stackalloc int[2] { axis, 0 };
        bool ok = ioctl(Descriptor, EvIoCGMtSlots(2 * sizeof(int)), (IntPtr)request) >= 0;
        value = request[1];
        return ok;
    }

    // Linux include/uapi/linux/input.h 中，32 位启用 __USE_TIME_BITS64 时，input_event 改用
    // 两个 __kernel_ulong_t，仍为 16 字节（armhf），LP64 为 24 字节。不能按 libc 的
    // time_t 宽度或 read 返回的字节数推断布局，48 字节可同时整除两种事件长度。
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
                else if (Touch is { } touch && touch.Process(input, sink) && !ResynchronizeTouch(touch)) return false;
            }
            if (count < bytes) break;
        }
        return true;
    }

    public void Disconnect(Action<RawPointerEvent> sink)
    {
        try
        {
            Touch?.Cancel(sink);
            Mouse?.Disconnect(sink);
        }
        finally { Dispose(); }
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
