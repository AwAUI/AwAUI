using System;
using AwAUI.Graphics;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.Gles.Interop;

namespace AwAUI.Rhi.Gles;

/// <summary>
/// EGL 窗口表面的交换链。每帧先渲染到一张 RGBA8 离屏纹理（FBO），提交时把这张纹理
/// <c>glBlitFramebuffer</c> 到窗口的默认帧缓冲（上下翻转）并 <c>eglSwapBuffers</c>。
/// 与 Metal 的 CAMetalLayer 交换链语义相同：取得的纹理只在本帧有效、内容未定义（每帧完整重画）。
/// <para>
/// 表面尚未创建（<c>Window</c> / <c>ANativeWindow</c> / <c>wl_egl_window</c> 为 0）或尺寸为 0 时
/// <see cref="AcquireNextTexture"/> 返回 null，调用方跳过本帧。
/// </para>
/// <para>交换间隔（vsync）由 <see cref="SwapInterval"/> 控制，默认 1（跟随显示器刷新）；0 关闭垂直同步。</para>
/// </summary>
public sealed class GlesSwapchain : GpuSwapchain
{
    readonly GlesDevice _device;
    readonly IntPtr _eglDisplay;
    IntPtr _eglSurface;
    PixelSize _size;
    GlesTexture? _texture;
    int _swapInterval = 1;
    int? _appliedSwapInterval;

    GlesSwapchain(GlesDevice device, IntPtr eglSurface, PixelSize size)
    {
        _device = device;
        _eglDisplay = device.EglDisplay;
        _eglSurface = eglSurface;
        _size = size;
    }

    /// <summary>为本表面创建交换链；表面不提供本设备能用的原生窗口时抛 <see cref="NotSupportedException"/>。</summary>
    internal static GlesSwapchain Create(GlesDevice device, NativeSurface surface)
    {
        if (surface is null) throw new ArgumentNullException(nameof(surface));
        var egl = device.Egl;
        var display = device.EglDisplay;
        IntPtr nativeWindow;
        bool alpha;
        IntPtr visualId = IntPtr.Zero;
        int[] configAttributes;

        if (surface.GetFeature<IWlEglSurface>() is { } wayland)
        {
            EnsureSameDisplay(device, egl.GetDisplayFor(EglNativeDisplayKind.Wayland, wayland.WlDisplay), "Wayland");
            nativeWindow = wayland.WlEglWindow;
            alpha = true;
            configAttributes = EglConfigAttributes.BuildWindow(IntPtr.Zero, alpha);
        }
        else if (surface.GetFeature<IX11WindowSurface>() is { } x11)
        {
            EnsureSameDisplay(device, egl.GetDisplayFor(EglNativeDisplayKind.X11, x11.Display), "X11");
            nativeWindow = x11.Window;
            visualId = x11.VisualId;
            alpha = visualId == IntPtr.Zero;
            configAttributes = EglConfigAttributes.BuildWindow(visualId, alpha);
        }
        else if (surface.GetFeature<IAndroidWindowSurface>() is { } android)
        {
            nativeWindow = android.ANativeWindow;
            alpha = true;
            configAttributes = EglConfigAttributes.BuildWindow(IntPtr.Zero, alpha);
        }
        else if (surface.GetFeature<IWin32WindowSurface>() is { } win32)
        {
            nativeWindow = win32.Hwnd;
            alpha = true;
            configAttributes = EglConfigAttributes.BuildWindow(IntPtr.Zero, alpha);
        }
        else
        {
            throw new NotSupportedException(
                "The GLES device requires a surface that provides IX11WindowSurface, IWlEglSurface, IAndroidWindowSurface or IWin32WindowSurface.");
        }

        if (nativeWindow == IntPtr.Zero)
        {
            // 平台窗口还在创建 / 已经销毁：交换链存在但暂时取不到图像
            return new GlesSwapchain(device, IntPtr.Zero, surface.Size);
        }

        if (!TryChooseConfig(egl, display, configAttributes, out var config))
            throw new GpuException("EGL has no OpenGL ES 3.0 window config for this surface.");

        var eglSurface = egl.CreateWindowSurface(display, config, nativeWindow, new[] { EglConstants.EGL_NONE });
        if (eglSurface == IntPtr.Zero)
        {
            int error = egl.GetError();
            if (error == EglConstants.EGL_CONTEXT_LOST) device.MarkLost();
            throw new GpuException($"eglCreateWindowSurface failed (0x{error:X4}).");
        }
        return new GlesSwapchain(device, eglSurface, surface.Size);
    }

    static void EnsureSameDisplay(GlesDevice device, IntPtr display, string platform)
    {
        if (display == IntPtr.Zero)
            throw new NotSupportedException($"Could not obtain the EGL display for this {platform} surface.");
        if (display != device.EglDisplay)
            throw new NotSupportedException(
                $"The {platform} surface uses a native display that differs from the device's EGL display. " +
                "Create the device with GlesDevice.CreateForSurface(surface) (or the same native display) so the context is shared.");
    }

    static bool TryChooseConfig(EglApi egl, IntPtr display, int[] attributes, out IntPtr config)
    {
        config = IntPtr.Zero;
        if (egl.ChooseConfig(display, attributes, IntPtr.Zero, 0, out int count) == 0 || count <= 0)
        {
            egl.GetError();
            return false;
        }
        var configs = new IntPtr[count];
        unsafe
        {
            fixed (IntPtr* p = configs)
            {
                if (egl.ChooseConfig(display, attributes, (IntPtr)p, count, out int written) == 0 || written <= 0)
                {
                    egl.GetError();
                    return false;
                }
            }
        }
        config = configs[0];
        return true;
    }

    /// <summary>EGL 表面句柄（诊断用）；表面不可用时为 0。</summary>
    public IntPtr EglSurface => _eglSurface;

    /// <summary>交换链当前是否可用（原生窗口存在）。</summary>
    public bool IsValid => _eglSurface != IntPtr.Zero;

    /// <summary>是否与显示器同步呈现（<c>eglSwapInterval</c>，默认 1）。</summary>
    public int SwapInterval
    {
        get => _swapInterval;
        set
        {
            if (value < -1) throw new ArgumentOutOfRangeException(nameof(value));
            _swapInterval = value;
            _appliedSwapInterval = null;
        }
    }

    public override PixelSize Size => _size;

    /// <summary>EGL 窗口的默认帧缓冲是 RGBA8；交换链纹理也以此为格式。</summary>
    public override GpuTextureFormat Format => GpuTextureFormat.Rgba8Unorm;

    /// <summary>本帧取得、尚未呈现的纹理；呈现前为 null。</summary>
    internal GlesTexture? CurrentTexture => _texture;

    public override void Resize(PixelSize size)
    {
        if (size == _size) return;
        _size = size;
        if (_texture is not null && (_texture.Width != size.Width || _texture.Height != size.Height))
        {
            _texture.Dispose();
            _texture = null;
        }
    }

    public override GpuTexture? AcquireNextTexture()
    {
        if (_size.IsEmpty || _eglSurface == IntPtr.Zero) return null;
        if (_texture is null || _texture.Width != _size.Width || _texture.Height != _size.Height)
        {
            _texture?.Dispose();
            _texture = (GlesTexture)_device.CreateTexture(new GpuTextureDesc(_size.Width, _size.Height,
                GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled, "AwAUI swapchain"));
        }
        return _texture;
    }

    /// <summary>呈现前设置交换间隔（需要窗口表面 current；由命令列表在 blit 前调用）。</summary>
    internal void ApplySwapInterval()
    {
        if (_appliedSwapInterval == _swapInterval) return;
        _device.SetSwapInterval(_swapInterval);
        _appliedSwapInterval = _swapInterval;
    }

    protected override void Release()
    {
        _texture?.Dispose();
        _texture = null;
        if (_eglSurface != IntPtr.Zero && !_device.Disposed)
        {
            _device.Egl.DestroySurface(_eglDisplay, _eglSurface);
            _eglSurface = IntPtr.Zero;
        }
        GC.KeepAlive(_device);
    }
}
