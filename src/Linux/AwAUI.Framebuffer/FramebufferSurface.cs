using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Platform;

namespace AwAUI.Framebuffer;

/// <summary>将软件渲染器的 BGRA8888 影子缓冲提交到 Linux fbdev。</summary>
internal sealed unsafe class FramebufferSurface : NativeSurface, IFramebufferSurface, IDisposable
{
    readonly int _descriptor;
    readonly IntPtr _mappedAddress;
    readonly nuint _mappedLength;
    readonly IntPtr _shadowAddress;
    readonly FramebufferPage _page;
    readonly bool _waitForVsync;
    bool _disposed;

    public FramebufferSurface(string path, bool waitForVsync)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Framebuffer path is required.", nameof(path));
        _waitForVsync = waitForVsync;
        _descriptor = FramebufferNative.open(path, FramebufferNative.O_RDWR | FramebufferNative.O_CLOEXEC, 0);
        if (_descriptor < 0) throw LastError($"Cannot open framebuffer '{path}'.");

        try
        {
            var fixedInfo = default(FramebufferNative.FbFixScreenInfo);
            var variable = default(FramebufferNative.FbVarScreenInfo);
            CheckIoctl(FramebufferNative.ioctl(_descriptor, FramebufferNative.FBIOGET_FSCREENINFO, ref fixedInfo),
                $"FBIOGET_FSCREENINFO on '{path}'");
            CheckIoctl(FramebufferNative.ioctl(_descriptor, FramebufferNative.FBIOGET_VSCREENINFO, ref variable),
                $"FBIOGET_VSCREENINFO on '{path}'");

            Validate(variable, fixedInfo, path);
            int shadowBytes = checked((int)variable.XRes * 4 * (int)variable.YRes);

            nuint mappedLength = ComputeMappedLength(fixedInfo, variable);
            if (fixedInfo.SmemLen != 0 && mappedLength > fixedInfo.SmemLen)
                throw new InvalidOperationException("The framebuffer mapping exceeds the device memory length.");
            _mappedLength = mappedLength;
            _mappedAddress = FramebufferNative.mmap(IntPtr.Zero, mappedLength,
                FramebufferNative.PROT_READ | FramebufferNative.PROT_WRITE,
                FramebufferNative.MAP_SHARED, _descriptor, 0);
            if (FramebufferNative.IsMapFailed(_mappedAddress))
                throw LastError($"Cannot map framebuffer '{path}'.");

            _shadowAddress = Marshal.AllocHGlobal(shadowBytes);
            new Span<byte>((void*)_shadowAddress, shadowBytes).Clear();
            _page = new FramebufferPage(variable, fixedInfo, _mappedAddress, _shadowAddress);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public override PixelSize Size => _page.Size;
    public override double Scale => 1;
    public int Descriptor => _descriptor;
    public int RowBytes => _page.ShadowStride;
    public uint BitsPerPixel => _page.BitsPerPixel;

    public ILockedFramebuffer Lock() => LockForUpdate(null);

    public ILockedFramebuffer LockForUpdate(PixelRect? damage)
    {
        ThrowIfDisposed();
        return new Locked(this, _shadowAddress, Size, RowBytes, PixelFormat.Bgra8888,
            damage?.Intersect(_page.Screen) ?? _page.Screen);
    }

    internal void SetVisible(bool visible)
    {
        ThrowIfDisposed();
        _page.SetVisible(visible);
    }

    internal void SetPointer(Point position, CursorShape shape, bool pressed)
    {
        if (!_disposed) _page.SetPointer(position, shape, pressed);
    }

    void Present(PixelRect damage)
    {
        ThrowIfDisposed();
        if (_page.Present(damage) && _waitForVsync)
        {
            int zero = 0;
            _ = FramebufferNative.ioctl(_descriptor, FramebufferNative.FBIO_WAITFORVSYNC, ref zero);
        }
    }

    internal static void Validate(FramebufferNative.FbVarScreenInfo variable,
        FramebufferNative.FbFixScreenInfo fixedInfo, string path)
    {
        if (variable.XRes == 0 || variable.YRes == 0 || variable.XResVirtual < variable.XRes
            || variable.YResVirtual < variable.YRes || variable.XOffset > variable.XResVirtual - variable.XRes
            || variable.YOffset > variable.YResVirtual - variable.YRes)
            throw new InvalidOperationException($"Framebuffer '{path}' returned invalid dimensions.");
        if (fixedInfo.Type != FramebufferNative.FB_TYPE_PACKED_PIXELS ||
            fixedInfo.Visual != FramebufferNative.FB_VISUAL_TRUECOLOR ||
            variable.Grayscale != 0 || variable.NonStandard != 0 ||
            variable.BitsPerPixel is 0 or > 32 || fixedInfo.LineLength == 0)
            throw new InvalidOperationException($"Framebuffer '{path}' returned an unsupported pixel layout.");
        ValidateField(variable.Red, variable.BitsPerPixel, "red");
        ValidateField(variable.Green, variable.BitsPerPixel, "green");
        ValidateField(variable.Blue, variable.BitsPerPixel, "blue");
        ValidateField(variable.Transparent, variable.BitsPerPixel, "alpha", allowEmpty: true);
        ulong minimumStride = ((ulong)variable.XOffset + variable.XRes) * ((variable.BitsPerPixel + 7) / 8);
        if (fixedInfo.LineLength < minimumStride)
            throw new InvalidOperationException($"Framebuffer '{path}' returned a stride smaller than one row.");
    }

    /// <summary>
    /// 计算当前可见页所需的映射长度。此后端不调用 FBIOPAN_DISPLAY，因而不需要把未使用的
    /// 虚拟页映射进进程。保留 YOffset 以兼容驱动把可见页放在虚拟缓冲中部的情况。
    /// </summary>
    internal static nuint ComputeMappedLength(FramebufferNative.FbFixScreenInfo fixedInfo,
        FramebufferNative.FbVarScreenInfo variable)
    {
        ulong mappedRows = checked((ulong)variable.YOffset + variable.YRes);
        return checked((nuint)((ulong)fixedInfo.LineLength * mappedRows));
    }

    static void ValidateField(FramebufferNative.FbBitField field, uint bits, string name, bool allowEmpty = false)
    {
        if (field.MsbRight != 0)
            throw new InvalidOperationException($"Framebuffer returned a bit-reversed {name} channel.");
        if (allowEmpty && field.Length == 0) return;
        if (field.Length == 0 || field.Offset > bits || field.Length > bits - field.Offset)
            throw new InvalidOperationException($"Framebuffer returned an invalid {name} channel.");
    }

    static void CheckIoctl(int result, string operation)
    {
        if (result < 0) throw LastError(operation);
    }

    static Win32Exception LastError(string operation) =>
        new(Marshal.GetLastPInvokeError(), operation);

    void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(FramebufferSurface));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_mappedAddress != IntPtr.Zero && !FramebufferNative.IsMapFailed(_mappedAddress))
            FramebufferNative.munmap(_mappedAddress, _mappedLength);
        if (_shadowAddress != IntPtr.Zero) Marshal.FreeHGlobal(_shadowAddress);
        FramebufferNative.close(_descriptor);
    }

    sealed class Locked : ILockedFramebuffer
    {
        readonly FramebufferSurface _owner;
        readonly PixelRect _damage;
        bool _disposed;

        public Locked(FramebufferSurface owner, IntPtr address, PixelSize size, int rowBytes, PixelFormat format, PixelRect damage)
        {
            _owner = owner;
            _damage = damage;
            Address = address;
            Size = size;
            RowBytes = rowBytes;
            Format = format;
        }

        public IntPtr Address { get; }
        public PixelSize Size { get; }
        public int RowBytes { get; }
        public PixelFormat Format { get; }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _owner.Present(_damage);
        }
    }
}

/// <summary>操作映射的可见页和 BGRA 影子缓冲，内存由 FramebufferSurface 持有。</summary>
internal sealed unsafe class FramebufferPage(FramebufferNative.FbVarScreenInfo variable,
    FramebufferNative.FbFixScreenInfo fixedInfo, IntPtr mappedAddress, IntPtr shadowAddress)
{
    readonly int _bytesPerPixel = (int)((variable.BitsPerPixel + 7) / 8);
    internal PixelSize Size { get; } = new((int)variable.XRes, (int)variable.YRes);
    internal int ShadowStride { get; } = (int)variable.XRes * 4;
    internal uint BitsPerPixel => variable.BitsPerPixel;
    internal PixelRect Screen => new(0, 0, Size.Width, Size.Height);
    bool _visible;
    bool _presented;
    Point _cursor;
    CursorShape _cursorShape = CursorShape.None;
    bool _pressed;

    byte* VisiblePage => (byte*)mappedAddress
        + (nuint)variable.YOffset * fixedInfo.LineLength
        + (nuint)variable.XOffset * (nuint)_bytesPerPixel;

    internal void SetVisible(bool visible)
    {
        if (_visible == visible) return;
        _visible = visible;
        if (visible)
        {
            if (_presented) Present(Screen);
            return;
        }

        // 只清可见区域，保留行填充、虚拟页和影子缓冲。有 alpha 通道时必须写不透明黑色。
        uint black = Encode(0, 0, 0, 255);
        for (int y = 0; y < Size.Height; y++)
        {
            byte* row = VisiblePage + (nuint)y * fixedInfo.LineLength;
            if (black == 0) new Span<byte>(row, Size.Width * _bytesPerPixel).Clear();
            else
            {
                for (int x = 0; x < Size.Width; x++) Store(row + x * _bytesPerPixel, black);
            }
        }
    }

    internal bool Present(PixelRect damage)
    {
        if (damage.IsEmpty) return false; // ReadPixels 使用空损伤只读锁
        if (!_presented) damage = Screen;
        _presented = true;
        if (!_visible) return false;
        Blit(damage);
        DrawCursor();
        return true;
    }

    // 影子缓冲只保存应用画面，光标单独写到可见页。移动时只需从影子缓冲恢复旧矩形。
    internal void SetPointer(Point position, CursorShape shape, bool pressed)
    {
        if (_cursor == position && shape == _cursorShape && pressed == _pressed) return;
        if (_visible && _presented && _cursorShape != CursorShape.None)
            Blit(FramebufferCursor.Bounds(_cursor, _cursorShape).Intersect(Screen));
        _cursor = position;
        _cursorShape = shape;
        _pressed = pressed;
        if (_visible && _presented) DrawCursor();
    }

    void DrawCursor()
    {
        if (_cursorShape == CursorShape.None) return;
        var rows = FramebufferCursor.Pixels(_cursorShape);
        var bounds = FramebufferCursor.Bounds(_cursor, _cursorShape);
        var clip = bounds.Intersect(Screen);
        uint ink = Encode(12, 23, 37, 255);
        uint fill = _pressed ? Encode(84, 239, 207, 255) : Encode(255, 255, 255, 255);
        for (int y = clip.Y; y < clip.Bottom; y++)
        {
            byte* row = VisiblePage + (nuint)y * fixedInfo.LineLength;
            string mask = rows[y - bounds.Y];
            for (int x = clip.X; x < clip.Right && x - bounds.X < mask.Length; x++)
            {
                char pixel = mask[x - bounds.X];
                if (pixel != '.') Store(row + x * _bytesPerPixel, pixel == '#' ? ink : fill);
            }
        }
    }

    uint Encode(byte r, byte g, byte b, byte a) => PackChannel(r, variable.Red)
        | PackChannel(g, variable.Green) | PackChannel(b, variable.Blue) | PackChannel(a, variable.Transparent);

    void Store(byte* destination, uint pixel)
    {
        for (int i = 0; i < _bytesPerPixel; i++) destination[i] = (byte)(pixel >> (8 * i));
    }

    void Blit(PixelRect rect)
    {
        if (rect.IsEmpty) return;
        bool bgra = variable.BitsPerPixel == 32
            && variable.Red is { Offset: 16, Length: 8 }
            && variable.Green is { Offset: 8, Length: 8 }
            && variable.Blue is { Offset: 0, Length: 8 }
            && (variable.Transparent.Length == 0 || variable.Transparent is { Offset: 24, Length: 8 });
        for (int y = rect.Y; y < rect.Bottom; y++)
        {
            byte* source = (byte*)shadowAddress + (nuint)y * (nuint)ShadowStride + rect.X * 4;
            byte* destination = VisiblePage + (nuint)y * fixedInfo.LineLength + rect.X * _bytesPerPixel;
            if (bgra)
            {
                int length = rect.Width * 4;
                Buffer.MemoryCopy(source, destination, length, length);
                continue;
            }
            for (int x = 0; x < rect.Width; x++, source += 4, destination += _bytesPerPixel)
                Store(destination, Encode(source[2], source[1], source[0], source[3]));
        }
    }

    static uint PackChannel(byte value, FramebufferNative.FbBitField field)
    {
        if (field.Length == 0) return 0;
        ulong mask = field.Length >= 32 ? uint.MaxValue : (1UL << (int)field.Length) - 1;
        ulong packed = field.Length >= 8
            ? (ulong)value << (int)(field.Length - 8)
            : (ulong)value >> (int)(8 - field.Length);
        return (uint)((packed & mask) << (int)field.Offset);
    }
}
