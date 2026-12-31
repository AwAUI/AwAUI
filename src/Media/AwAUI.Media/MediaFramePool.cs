using System;
using System.Collections.Generic;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;

namespace AwAUI.Media;

/// <summary>
/// 面向自绘视频合成（#339）的线程安全 3 槽环形 <see cref="Bitmap"/> 帧缓冲池：
/// 通过 <see cref="Present(GpuSurface, Bitmap)"/> 保持“当前展示帧 + 上一帧（可能仍在 GPU 上传队列中）”存活，
/// 直到再推进一帧后才将旧位图回收到空闲栈复用，避免 30/60fps 播放期持续分配、暂停时画面消失以及读写撕裂。
/// </summary>
public sealed class MediaBitmapFramePool : IDisposable
{
    readonly object _gate = new();
    readonly Stack<Bitmap> _idle = new();
    readonly int _maxPooled;
    Bitmap? _currentPresented;
    Bitmap? _retiringPresented;
    int _width;
    int _height;
    PixelFormat _format;
    bool _disposed;

    public MediaBitmapFramePool(int maxPooled = 3)
    {
        _maxPooled = Math.Max(1, maxPooled);
    }

    /// <summary>租用一块指定尺寸与格式的位图；池中无匹配空闲块时新分配一块。</summary>
    public Bitmap Rent(int width, int height, PixelFormat format = PixelFormat.Bgra8888)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
        lock (_gate)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(MediaBitmapFramePool));
            if (_width != width || _height != height || _format != format)
            {
                DrainIdleLocked();
                _width = width;
                _height = height;
                _format = format;
            }
            while (_idle.Count > 0)
            {
                var candidate = _idle.Pop();
                if (!candidate.IsDisposed && candidate.Width == width && candidate.Height == height && candidate.Format == format)
                    return candidate;
                candidate.Dispose();
            }
        }
        return new Bitmap(new PixelSize(width, height), format);
    }

    /// <summary>
    /// 将新解码帧提交到 <paramref name="surface"/> 并推进环形保留窗口：
    /// 当前帧在暂停或 UI 补帧期间始终保持有效，前前帧在安全退出渲染管线后自动回收到空闲栈复用。
    /// </summary>
    public void Present(GpuSurface surface, Bitmap frame)
    {
        if (surface is null) throw new ArgumentNullException(nameof(surface));
        if (frame is null) throw new ArgumentNullException(nameof(frame));

        surface.PresentSoftwareFrame(frame);

        Bitmap? retired;
        bool disposeFrame = false;
        lock (_gate)
        {
            if (_disposed)
            {
                retired = null;
                disposeFrame = true;
            }
            else
            {
                retired = _retiringPresented;
                _retiringPresented = _currentPresented;
                _currentPresented = frame;
            }
        }

        if (disposeFrame)
        {
            if (!frame.IsDisposed) frame.Dispose();
        }
        else if (retired is not null && !ReferenceEquals(retired, frame))
        {
            Return(retired);
        }
    }

    /// <summary>在释放或切换媒体表面后收回仍在保留窗口中的帧位图。</summary>
    public void ReleasePresented()
    {
        Bitmap? a;
        Bitmap? b;
        lock (_gate)
        {
            a = _currentPresented;
            b = _retiringPresented;
            _currentPresented = null;
            _retiringPresented = null;
        }
        if (a is not null) Return(a);
        if (b is not null && !ReferenceEquals(b, a)) Return(b);
    }

    /// <summary>将不再使用的位图归还池中。</summary>
    public void Return(Bitmap bitmap)
    {
        if (bitmap is null || bitmap.IsDisposed) return;
        bool dispose = false;
        lock (_gate)
        {
            if (_disposed || bitmap.Width != _width || bitmap.Height != _height || bitmap.Format != _format || _idle.Count >= _maxPooled)
                dispose = true;
            else
                _idle.Push(bitmap);
        }
        if (dispose) bitmap.Dispose();
    }

    /// <summary>将 BGRX / BGRA 帧像素行拷入目标 <see cref="Bitmap"/> 并强制 Alpha 为 0xFF（避免部分硬件解码器输出 XRGB 0 透明度）。</summary>
    public static unsafe void CopyOpaque32BitRows(IntPtr sourceAddress, int sourceRowBytes, Bitmap destination)
    {
        if (sourceAddress == IntPtr.Zero || destination is null || destination.IsDisposed) return;
        int w = destination.Width;
        int h = destination.Height;
        int copyRowBytes = Math.Min(Math.Abs(sourceRowBytes), destination.RowBytes);
        int pixelsPerRow = Math.Min(w, copyRowBytes / 4);
        byte* srcBase = (byte*)sourceAddress;
        byte* dstBase = (byte*)destination.Address;
        int dstRowBytes = destination.RowBytes;
        for (int y = 0; y < h; y++)
        {
            uint* srcRow = (uint*)(srcBase + (long)y * sourceRowBytes);
            uint* dstRow = (uint*)(dstBase + (long)y * dstRowBytes);
            for (int x = 0; x < pixelsPerRow; x++)
                dstRow[x] = srcRow[x] | 0xFF000000u;
        }
        destination.Invalidate();
        GC.KeepAlive(destination);
    }

    void DrainIdleLocked()
    {
        while (_idle.Count > 0)
        {
            var bmp = _idle.Pop();
            if (!bmp.IsDisposed) bmp.Dispose();
        }
    }

    public void Dispose()
    {
        Bitmap? a;
        Bitmap? b;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            a = _currentPresented;
            b = _retiringPresented;
            _currentPresented = null;
            _retiringPresented = null;
            DrainIdleLocked();
        }
        if (a is not null && !a.IsDisposed) a.Dispose();
        if (b is not null && !ReferenceEquals(b, a) && !b.IsDisposed) b.Dispose();
    }
}
