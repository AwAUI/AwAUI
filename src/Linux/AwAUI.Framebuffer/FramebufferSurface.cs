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
    readonly int _shadowStride;
    readonly FramebufferNative.FbFixScreenInfo _fixed;
    readonly FramebufferNative.FbVarScreenInfo _variable;
    readonly bool _waitForVsync;
    readonly int _bytesPerPixel;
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
            _fixed = fixedInfo;
            _variable = variable;
            _bytesPerPixel = checked((int)((variable.BitsPerPixel + 7) / 8));
            _shadowStride = checked((int)variable.XRes * 4);

            nuint mappedLength = checked((nuint)((ulong)fixedInfo.LineLength * variable.YResVirtual));
            if (fixedInfo.SmemLen != 0 && mappedLength > fixedInfo.SmemLen)
                throw new InvalidOperationException("The framebuffer mapping exceeds the device memory length.");
            _mappedLength = mappedLength;
            _mappedAddress = FramebufferNative.mmap(IntPtr.Zero, mappedLength,
                FramebufferNative.PROT_READ | FramebufferNative.PROT_WRITE,
                FramebufferNative.MAP_SHARED, _descriptor, 0);
            if (FramebufferNative.IsMapFailed(_mappedAddress))
                throw LastError($"Cannot map framebuffer '{path}'.");

            nuint shadowBytes = checked((nuint)((ulong)_shadowStride * variable.YRes));
            _shadowAddress = Marshal.AllocHGlobal(checked((nint)shadowBytes));
            new Span<byte>((void*)_shadowAddress, checked((int)shadowBytes)).Clear();
        }
        catch
        {
            if (_mappedAddress != IntPtr.Zero && !FramebufferNative.IsMapFailed(_mappedAddress))
                FramebufferNative.munmap(_mappedAddress, _mappedLength);
            FramebufferNative.close(_descriptor);
            throw;
        }
    }

    public override PixelSize Size => new(checked((int)_variable.XRes), checked((int)_variable.YRes));
    public override double Scale => 1;
    public int Descriptor => _descriptor;
    public int RowBytes => _shadowStride;
    public uint BitsPerPixel => _variable.BitsPerPixel;

    PixelRect Screen => new(0, 0, Size.Width, Size.Height);
    bool _presented;
    Point _cursor;
    CursorShape _cursorShape = CursorShape.None;
    bool _pressed;

    public ILockedFramebuffer Lock() => LockForUpdate(null);

    public ILockedFramebuffer LockForUpdate(PixelRect? damage)
    {
        ThrowIfDisposed();
        return new Locked(this, _shadowAddress, Size, _shadowStride, PixelFormat.Bgra8888,
            damage?.Intersect(Screen) ?? Screen);
    }

    byte* VisiblePage => (byte*)_mappedAddress
        + (nuint)_variable.YOffset * _fixed.LineLength
        + (nuint)_variable.XOffset * (nuint)_bytesPerPixel;

    void Present(PixelRect damage)
    {
        ThrowIfDisposed();
        if (damage.IsEmpty) return; // ReadPixels 使用空损伤只读锁
        Blit(_presented ? damage : Screen);
        _presented = true;
        DrawCursor();
        if (_waitForVsync)
        {
            int zero = 0;
            _ = FramebufferNative.ioctl(_descriptor, FramebufferNative.FBIO_WAITFORVSYNC, ref zero);
        }
    }

    // 影子缓冲只保存应用画面，光标单独写到可见页。移动时只需从影子缓冲恢复旧矩形。
    internal void SetPointer(Point position, CursorShape shape, bool pressed)
    {
        if (_disposed || (_cursor == position && shape == _cursorShape && pressed == _pressed)) return;
        if (_presented && _cursorShape != CursorShape.None)
            Blit(FramebufferCursor.Bounds(_cursor, _cursorShape).Intersect(Screen));
        _cursor = position;
        _cursorShape = shape;
        _pressed = pressed;
        if (_presented) DrawCursor();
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
            byte* row = VisiblePage + (nuint)y * _fixed.LineLength;
            string mask = rows[y - bounds.Y];
            for (int x = clip.X; x < clip.Right && x - bounds.X < mask.Length; x++)
            {
                char pixel = mask[x - bounds.X];
                if (pixel != '.') Store(row + x * _bytesPerPixel, pixel == '#' ? ink : fill);
            }
        }
    }

    uint Encode(byte r, byte g, byte b, byte a) => PackChannel(r, _variable.Red)
        | PackChannel(g, _variable.Green) | PackChannel(b, _variable.Blue) | PackChannel(a, _variable.Transparent);

    void Store(byte* destination, uint pixel)
    {
        for (int i = 0; i < _bytesPerPixel; i++) destination[i] = (byte)(pixel >> (8 * i));
    }

    void Blit(PixelRect rect)
    {
        if (rect.IsEmpty) return;
        bool bgra = _variable.BitsPerPixel == 32
            && _variable.Red is { Offset: 16, Length: 8, MsbRight: 0 }
            && _variable.Green is { Offset: 8, Length: 8, MsbRight: 0 }
            && _variable.Blue is { Offset: 0, Length: 8, MsbRight: 0 }
            && _variable.Transparent is { Offset: 24, Length: 8, MsbRight: 0 };
        for (int y = rect.Y; y < rect.Bottom; y++)
        {
            byte* source = (byte*)_shadowAddress + (nuint)y * (nuint)_shadowStride + rect.X * 4;
            byte* destination = VisiblePage + (nuint)y * _fixed.LineLength + rect.X * _bytesPerPixel;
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

    static void Validate(FramebufferNative.FbVarScreenInfo variable,
        FramebufferNative.FbFixScreenInfo fixedInfo, string path)
    {
        if (variable.XRes == 0 || variable.YRes == 0 || variable.XResVirtual < variable.XRes
            || variable.YResVirtual < variable.YRes || variable.XOffset > variable.XResVirtual - variable.XRes
            || variable.YOffset > variable.YResVirtual - variable.YRes)
            throw new InvalidOperationException($"Framebuffer '{path}' returned invalid dimensions.");
        if (variable.BitsPerPixel is 0 or > 32 || fixedInfo.LineLength == 0)
            throw new InvalidOperationException($"Framebuffer '{path}' returned an unsupported pixel layout.");
        ValidateField(variable.Red, variable.BitsPerPixel, "red");
        ValidateField(variable.Green, variable.BitsPerPixel, "green");
        ValidateField(variable.Blue, variable.BitsPerPixel, "blue");
        ValidateField(variable.Transparent, variable.BitsPerPixel, "alpha", allowEmpty: true);
        ulong minimumStride = ((ulong)variable.XOffset + variable.XRes) * ((variable.BitsPerPixel + 7) / 8);
        if (fixedInfo.LineLength < minimumStride)
            throw new InvalidOperationException($"Framebuffer '{path}' returned a stride smaller than one row.");
    }

    static void ValidateField(FramebufferNative.FbBitField field, uint bits, string name, bool allowEmpty = false)
    {
        if (allowEmpty && field.Length == 0) return;
        if (field.Length == 0 || field.Offset > bits || field.Length > bits - field.Offset)
            throw new InvalidOperationException($"Framebuffer returned an invalid {name} channel.");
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
