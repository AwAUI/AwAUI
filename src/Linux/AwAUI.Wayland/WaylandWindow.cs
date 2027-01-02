using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using AwAUI.Graphics;
using AwAUI.Linux.Shared;
using AwAUI.Platform;
using static AwAUI.Wayland.WaylandNative;

namespace AwAUI.Wayland;

/// <summary>Pure-logic geometry, fractional scale, and <c>wl_shm</c> buffer layout calculations.</summary>
internal static class WaylandGeometry
{
    public const int FractionalScaleDenominator = 120;

    /// <summary>Converts a <c>wp_fractional_scale_v1.preferred_scale</c> value (120ths) to a render scale.</summary>
    public static double FractionalScaleToDouble(uint scale120) =>
        scale120 == 0 ? 1.0 : scale120 / (double)FractionalScaleDenominator;

    /// <summary>Computes device pixel size from logical size and render scale, clamped to at least 1x1.</summary>
    public static PixelSize LogicalToPixelSize(Size logicalSize, double scale, bool integerBufferScale = false)
    {
        double s = scale > 0 && !double.IsNaN(scale) && !double.IsInfinity(scale) ? scale : 1.0;
        if (integerBufferScale && s > 1)
        {
            // 没有 viewporter 时，wl_surface 要求缓冲区的每个维度都是 buffer_scale 的整数倍。
            PixelSize logical = LogicalToPixelSize(logicalSize, 1);
            return new PixelSize(checked(logical.Width * (int)s), checked(logical.Height * (int)s));
        }
        int w = Math.Max(1, (int)Math.Round(Math.Max(0, logicalSize.Width) * s, MidpointRounding.AwayFromZero));
        int h = Math.Max(1, (int)Math.Round(Math.Max(0, logicalSize.Height) * s, MidpointRounding.AwayFromZero));
        return new PixelSize(w, h);
    }

    /// <summary>Computes <c>wl_shm</c> stride (bytes per row) for 32-bit ARGB8888/XRGB8888 buffers.</summary>
    public static int ComputeShmStride(int pixelWidth)
    {
        if (pixelWidth <= 0) throw new ArgumentOutOfRangeException(nameof(pixelWidth));
        return checked(pixelWidth * 4);
    }

    /// <summary>Computes total <c>wl_shm</c> buffer byte size for the given pixel dimensions.</summary>
    public static int ComputeShmBufferSize(PixelSize pixelSize)
    {
        if (pixelSize.Width <= 0 || pixelSize.Height <= 0)
            throw new ArgumentOutOfRangeException(nameof(pixelSize));
        int stride = ComputeShmStride(pixelSize.Width);
        return checked(stride * pixelSize.Height);
    }

    /// <summary>Parses an <c>xdg_toplevel.configure</c> state array into <see cref="WindowState"/> and activation flag.</summary>
    public static (WindowState state, bool activated, bool resizing) ParseToplevelStates(ReadOnlySpan<uint> states)
    {
        bool maximized = false;
        bool fullscreen = false;
        bool activated = false;
        bool resizing = false;

        for (int i = 0; i < states.Length; i++)
        {
            switch (states[i])
            {
                case XDG_TOPLEVEL_STATE_MAXIMIZED: maximized = true; break;
                case XDG_TOPLEVEL_STATE_FULLSCREEN: fullscreen = true; break;
                case XDG_TOPLEVEL_STATE_ACTIVATED: activated = true; break;
                case XDG_TOPLEVEL_STATE_RESIZING: resizing = true; break;
            }
        }

        WindowState ws = fullscreen ? WindowState.FullScreen
            : maximized ? WindowState.Maximized
            : WindowState.Normal;
        return (ws, activated, resizing);
    }

    /// <summary>
    /// 按 configure 给出的尺寸决定客户区大小。某一维为 0 表示由客户端决定：回到 Normal 时恢复浮动尺寸
    /// （否则退出全屏 / 最大化后仍保持铺满时的大小），其他状态沿用当前尺寸。
    /// </summary>
    public static Size ResolveConfigureSize(int width, int height, WindowState state, Size current, Size floating)
    {
        Size fallback = state == WindowState.Normal ? floating : current;
        return new Size(width > 0 ? width : fallback.Width, height > 0 ? height : fallback.Height);
    }
}

/// <summary>
/// Wayland window surface implementing both <see cref="IWlEglSurface"/> (lazy <c>wl_egl_window</c>)
/// and <see cref="IFramebufferSurface"/> (release-paced <c>wl_shm</c> software fallback).
/// </summary>
internal sealed unsafe class WaylandSurface : NativeSurface, IFramebufferSurface, IWlEglSurface, IDisposable
{
    readonly IntPtr _wlDisplay;
    readonly IntPtr _wlShm;
    IntPtr _wlSurface;
    IntPtr _wlEglWindow;
    PixelSize _pixelSize;
    double _scale;
    bool _disposed;

    readonly ShmSlot?[] _slots = new ShmSlot?[WaylandShmQueue.Capacity];
    readonly WaylandShmQueue _shmQueue = new();
    int _stagedScale = 1;
    int _committedScale = 1;
    internal int BufferScale { get; set; } = 1;
    internal bool HasPendingBuffer => _shmQueue.HasPending;

    public WaylandSurface(IntPtr wlDisplay, IntPtr wlShm, IntPtr wlSurface, PixelSize pixelSize, double scale)
    {
        _wlDisplay = wlDisplay;
        _wlShm = wlShm;
        _wlSurface = wlSurface;
        _pixelSize = new PixelSize(Math.Max(1, pixelSize.Width), Math.Max(1, pixelSize.Height));
        _scale = scale > 0 ? scale : 1.0;
    }

    public override PixelSize Size => _pixelSize;
    public override double Scale => _scale;

    public IntPtr WlDisplay => _wlDisplay;
    public IntPtr WlSurface => _disposed ? IntPtr.Zero : _wlSurface;

    public IntPtr WlEglWindow
    {
        get
        {
            if (_disposed || _wlSurface == IntPtr.Zero) return IntPtr.Zero;
            if (_wlEglWindow == IntPtr.Zero)
            {
                try
                {
                    _wlEglWindow = wl_egl_window_create(_wlSurface, _pixelSize.Width, _pixelSize.Height);
                }
                catch (DllNotFoundException) { return IntPtr.Zero; }
                catch (EntryPointNotFoundException) { return IntPtr.Zero; }
            }
            return _wlEglWindow;
        }
    }

    public void UpdateSize(PixelSize pixelSize, double scale)
    {
        var clamped = new PixelSize(Math.Max(1, pixelSize.Width), Math.Max(1, pixelSize.Height));
        double s = scale > 0 ? scale : 1.0;
        if (clamped == _pixelSize && Math.Abs(s - _scale) < 0.0001) return;

        _pixelSize = clamped;
        _scale = s;
        _shmQueue.DiscardContent();

        if (_wlEglWindow != IntPtr.Zero)
        {
            wl_egl_window_resize(_wlEglWindow, clamped.Width, clamped.Height, 0, 0);
        }
    }

    public ILockedFramebuffer Lock() => LockCore(new PixelRect(0, 0, _pixelSize.Width, _pixelSize.Height));

    public ILockedFramebuffer LockForUpdate(PixelRect? damage) => LockCore(damage);

    ILockedFramebuffer LockCore(PixelRect? damage)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(WaylandSurface));
        if (_wlShm == IntPtr.Zero)
            throw new NotSupportedException("wl_shm is not available on this Wayland display.");

        int previous = _shmQueue.LastDrawn;
        bool readOnly = damage is { IsEmpty: true };
        int idx = readOnly && previous >= 0 ? previous : _shmQueue.WritableSlot();
        ShmSlot slot = _slots[idx] ??= new ShmSlot(this, idx);
        slot.EnsureAllocated(_wlShm, _pixelSize);
        var full = new PixelRect(0, 0, _pixelSize.Width, _pixelSize.Height);
        if (damage.HasValue && previous >= 0 && previous != idx)
        {
            var source = _slots[previous]!;
            foreach (var region in _shmQueue.Stale(idx)) slot.CopyFrom(source, region);
        }

        // 首个缓冲区相对新表面总是全帧损伤。只读锁既不占用新槽位也不触发呈现。
        var changed = previous < 0 || !damage.HasValue ? full : damage.Value.Intersect(full);
        return new LockedShmFramebuffer(this, readOnly ? -1 : idx, slot.Pixels, _pixelSize, slot.Stride, changed);
    }

    internal void Suspend()
    {
        // FIFO 的驱动可能仍在等待上次 present 的 wl_callback。解除映射后该回调不保证送达，
        // 重显时若沿用旧交换链，下一次 present 会在驱动内部永久等待。
        OnReleasing();
        _shmQueue.DiscardContent();
    }

    void SubmitShmSlot(int idx, PixelRect damage)
    {
        if (!_disposed && _shmQueue.Submit(idx, damage)) CommitShmSlot(idx);
    }

    void OnBufferReleased(int idx)
    {
        int pending = _shmQueue.Release(idx);
        if (pending >= 0) CommitShmSlot(pending);
    }

    // set_buffer_scale 和 attach 一起提交。取图失败或等待 wl_buffer.release 时，
    // 仅含输入区域或帧回调的 commit 必须沿用旧缓冲区的比例。
    internal void PrepareBufferScale(bool attach)
    {
        int scale = attach ? BufferScale : _committedScale;
        if (scale == _stagedScale) return;
        MarshalVoid(_wlSurface, WL_SURFACE_SET_BUFFER_SCALE, WlArgument.FromInt(scale));
        _stagedScale = scale;
    }

    internal void MarkBufferCommitted() => _committedScale = _stagedScale;

    void CommitShmSlot(int idx)
    {
        PrepareBufferScale(attach: true);
        ShmSlot slot = _slots[idx]!;
        MarshalVoid(_wlSurface, WL_SURFACE_ATTACH,
            WlArgument.FromPointer(slot.WlBuffer), WlArgument.FromInt(0), WlArgument.FromInt(0));

        var damage = _shmQueue.TakeDamage();
        if (wl_proxy_get_version(_wlSurface) >= 4)
        {
            if (!damage.IsEmpty)
                MarshalVoid(_wlSurface, WL_SURFACE_DAMAGE_BUFFER,
                    WlArgument.FromInt(damage.X), WlArgument.FromInt(damage.Y),
                    WlArgument.FromInt(damage.Width), WlArgument.FromInt(damage.Height));
        }
        else
        {
            MarshalVoid(_wlSurface, WL_SURFACE_DAMAGE,
                WlArgument.FromInt(0), WlArgument.FromInt(0),
                WlArgument.FromInt(_pixelSize.Width), WlArgument.FromInt(_pixelSize.Height));
        }

        MarshalVoid(_wlSurface, WL_SURFACE_COMMIT);
        MarkBufferCommitted();
    }

    public void Dispose()
    {
        if (_disposed) return;
        Rebind(IntPtr.Zero);
        _disposed = true;
    }

    internal void Rebind(IntPtr surface)
    {
        if (_wlSurface == surface) return;
        if (_wlSurface != IntPtr.Zero) OnReleasing();
        if (_wlEglWindow != IntPtr.Zero)
        {
            wl_egl_window_destroy(_wlEglWindow);
            _wlEglWindow = IntPtr.Zero;
        }
        for (int i = 0; i < _slots.Length; i++) _slots[i]?.Dispose();
        _shmQueue.Reset();
        BufferScale = _stagedScale = _committedScale = 1;
        _wlSurface = surface;
    }

    internal sealed class ShmSlot(WaylandSurface? owner, int index) : IDisposable
    {
        public IntPtr WlBuffer;
        public IntPtr Pixels;
        public int ByteSize;
        public int Stride;
        public PixelSize Size;
        GCHandle _selfHandle;
        IntPtr* _listener;

        public void CopyFrom(ShmSlot source, PixelRect stale)
        {
            var area = stale.Intersect(new PixelRect(0, 0, Size.Width, Size.Height));
            if (area.IsEmpty || source.Size != Size) return;
            int offset = area.Y * Stride + area.X * 4;
            int bytes = area.Width * 4;
            if (bytes == Stride)
            {
                int count = bytes * area.Height;
                Buffer.MemoryCopy((byte*)source.Pixels + offset, (byte*)Pixels + offset, count, count);
                return;
            }
            for (int y = 0; y < area.Height; y++, offset += Stride)
                Buffer.MemoryCopy((byte*)source.Pixels + offset, (byte*)Pixels + offset, bytes, bytes);
        }

        public void EnsureAllocated(IntPtr wlShm, PixelSize pixelSize)
        {
            if (WlBuffer != IntPtr.Zero && Size == pixelSize) return;
            Dispose();

            int stride = WaylandGeometry.ComputeShmStride(pixelSize.Width);
            int byteSize = WaylandGeometry.ComputeShmBufferSize(pixelSize);
            byte* name = stackalloc byte[16];
            name[0] = (byte)'a'; name[1] = (byte)'w'; name[2] = (byte)'a'; name[3] = (byte)'u';
            name[4] = (byte)'i'; name[5] = (byte)'-'; name[6] = (byte)'s'; name[7] = (byte)'h';
            name[8] = (byte)'m'; name[9] = 0;

            int fd = memfd_create(name, MFD_CLOEXEC);
            if (fd < 0)
                throw new InvalidOperationException($"memfd_create failed (errno {Marshal.GetLastWin32Error()}).");

            IntPtr mem = IntPtr.Zero;
            IntPtr pool = IntPtr.Zero;
            try
            {
                if (ftruncate(fd, byteSize) != 0)
                    throw new InvalidOperationException($"ftruncate failed (errno {Marshal.GetLastWin32Error()}).");

                mem = mmap(IntPtr.Zero, (UIntPtr)(uint)byteSize, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
                if (mem == new IntPtr(-1))
                    throw new InvalidOperationException($"mmap failed (errno {Marshal.GetLastWin32Error()}).");

                pool = MarshalConstructor(wlShm, WL_SHM_CREATE_POOL, WlProtocols.WlShmPool, wl_proxy_get_version(wlShm),
                    default, WlArgument.FromFd(fd), WlArgument.FromInt(byteSize));
                if (pool == IntPtr.Zero)
                    throw new InvalidOperationException("wl_shm.create_pool failed.");

                IntPtr buf = MarshalConstructor(pool, WL_SHM_POOL_CREATE_BUFFER, WlProtocols.WlBuffer, wl_proxy_get_version(pool),
                    default, WlArgument.FromInt(0), WlArgument.FromInt(pixelSize.Width), WlArgument.FromInt(pixelSize.Height),
                    WlArgument.FromInt(stride), WlArgument.FromUint(WL_SHM_FORMAT_ARGB8888));
                if (buf == IntPtr.Zero)
                    throw new InvalidOperationException("wl_shm_pool.create_buffer failed.");

                WlBuffer = buf;
                Pixels = mem;
                ByteSize = byteSize;
                Stride = stride;
                Size = pixelSize;
                _selfHandle = GCHandle.Alloc(this);
                _listener = (IntPtr*)Marshal.AllocHGlobal(sizeof(IntPtr));
                _listener[0] = BufferReleaseCallback;
                wl_proxy_add_listener(buf, _listener, GCHandle.ToIntPtr(_selfHandle));
            }
            catch
            {
                if (WlBuffer != IntPtr.Zero) Dispose();
                else if (mem != IntPtr.Zero && mem != new IntPtr(-1)) munmap(mem, (UIntPtr)(uint)byteSize);
                throw;
            }
            finally
            {
                if (pool != IntPtr.Zero) MarshalDestroy(pool, WL_SHM_POOL_DESTROY);
                close(fd);
            }
        }

        public void Dispose()
        {
            if (WlBuffer != IntPtr.Zero) { MarshalDestroy(WlBuffer, WL_BUFFER_DESTROY); WlBuffer = IntPtr.Zero; }
            if (Pixels != IntPtr.Zero) { munmap(Pixels, (UIntPtr)(uint)ByteSize); Pixels = IntPtr.Zero; }
            if (_listener != null) { Marshal.FreeHGlobal((IntPtr)_listener); _listener = null; }
            if (_selfHandle.IsAllocated) _selfHandle.Free();
            ByteSize = 0;
            Stride = 0;
            Size = default;
        }

        internal Action? BufferReleased { get; init; }

        void Released()
        {
            if (owner is not null) owner.OnBufferReleased(index);
            else BufferReleased?.Invoke();
        }

        static void OnReleaseImpl(IntPtr data, IntPtr wlBuffer)
        {
            if (GCHandle.FromIntPtr(data).Target is ShmSlot slot && slot.WlBuffer == wlBuffer)
                slot.Released();
        }

#if NET8_0_OR_GREATER
        [UnmanagedCallersOnly]
        static void OnReleaseEntry(IntPtr data, IntPtr wlBuffer) => OnReleaseImpl(data, wlBuffer);
        static IntPtr BufferReleaseCallback => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, void>)&OnReleaseEntry;
#else
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate void ReleaseFn(IntPtr data, IntPtr wlBuffer);
        static readonly ReleaseFn s_release = OnReleaseImpl;
        static IntPtr BufferReleaseCallback => Marshal.GetFunctionPointerForDelegate(s_release);
#endif
    }

    sealed class LockedShmFramebuffer : ILockedFramebuffer
    {
        readonly WaylandSurface _owner;
        readonly int _slotIndex;
        readonly PixelRect _damage;
        bool _disposed;

        public LockedShmFramebuffer(WaylandSurface owner, int slotIndex, IntPtr address, PixelSize size, int rowBytes, PixelRect damage)
        {
            _damage = damage;
            _owner = owner;
            _slotIndex = slotIndex;
            Address = address;
            Size = size;
            RowBytes = rowBytes;
        }

        public IntPtr Address { get; }
        public PixelSize Size { get; }
        public int RowBytes { get; }
        public PixelFormat Format => PixelFormat.Bgra8888;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_slotIndex >= 0) _owner.SubmitShmSlot(_slotIndex, _damage);
        }
    }
}

/// <summary>
/// Wayland 窗口。每个 wl_surface 只选择一种角色：普通 xdg_toplevel 或桌面 layer_surface。
/// Implements <see cref="WindowImpl"/> and <see cref="IWindowChrome"/>.
/// </summary>
public sealed unsafe partial class WaylandWindow : WindowImpl, IWindowChrome, IWindowPresentationGate
{
    readonly WaylandPlatform _platform;
    readonly WaylandSurface _surface;
    readonly GCHandle _selfHandle;
    WaylandWindow? _parentWindow;
    System.Collections.Generic.List<WaylandWindow>? _childWindows;
    WaylandTextInput? _textInput;
    WaylandDragSource? _dragSource;
    WaylandNativeViewHostManager? _nativeViewHost;
    WaylandAccessibilityBridge? _accessibility;

    IntPtr _wlSurface;
    IntPtr _xdgSurface;
    IntPtr _xdgToplevel;
    IntPtr _decoration;
    IntPtr _extBackgroundEffectSurface;
    IntPtr _kdeBlur;
    IntPtr _toplevelIcon;
    IntPtr _iconShmBuffer;
    IntPtr _fractionalScale;
    IntPtr _viewport;
    IntPtr _frameCallback;

    IntPtr* _surfaceListener;
    IntPtr* _xdgSurfaceListener;
    IntPtr* _xdgToplevelListener;
    IntPtr* _decorationListener;
    IntPtr* _fractionalScaleListener;
    IntPtr* _frameCallbackListener;

    readonly WindowDecorations _decorations;
    readonly bool _transparentBackground;
    uint _configuredDecorationMode;
    Size _clientSize;
    double _renderScale;
    double _fractionalScaleFactor;
    readonly List<WaylandOutputState> _enteredOutputs = new();
    int _preferredScale;
    bool _remapping;
    string? _appId, _title;
    WindowState _remapState;
    (int Width, int Height, WindowState State, bool Activated, bool Resizing)? _pendingConfigure;
    WindowState _windowState = WindowState.Normal;
    Size _floatingSize; // 最近一次处于 Normal 状态时的尺寸
    bool _isActive = true;
    bool _frameRequested;
    int _postedFrame;
    readonly WaylandInitialFrame _initial = new();
    bool IWindowPresentationGate.CanPresent => IsVisible && _initial.Configured && !_outputChangeQueued;
    bool IWindowPresentationGate.NeedsInitialPresent => !_initial.Presented;
    void IWindowPresentationGate.PreparePresent()
    {
        // 帧回调属于 surface 的双缓冲状态，和即将 attach 的缓冲区一起生效。
        // 取图失败时保留 commit 请求，让事件循环仍能调度下一次尝试。
        ApplyPendingState();
        _surface.PrepareBufferScale(attach: true);
        if (_initial.Presented) ArmFrameCallback();
    }

    void IWindowPresentationGate.OnPresented()
    {
        // 第三个 SHM 槽位可能尚未 attach，缩放或隐藏又可能取消它，不能丢掉独立的帧回调。
        if (!_surface.HasPendingBuffer)
        {
            _surface.MarkBufferCommitted();
            _pending &= ~SurfaceChanges.Commit;
            _nativeViewHost?.OnParentCommitted();
        }
        if (!_initial.Presented) MarkInitialPresent();
    }

    void IWindowPresentationGate.OnInitialPresent() => MarkInitialPresent();

    void MarkInitialPresent()
    {
        if (!IsVisible) return;
        _initial.MarkPresented();
        if (_frameRequested) ArmFrameCallback();
    }
    bool _closed;

    internal WaylandWindow(WaylandPlatform platform, WindowOptions options)
    {
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        if (options is null) throw new ArgumentNullException(nameof(options));

        _clientSize = new Size(
            Math.Max(1, options.Size.Width),
            Math.Max(1, options.Size.Height));
        _renderScale = 1.0;
        _decorations = options.Decorations;
        _transparentBackground = options.TransparentBackground;

        _selfHandle = GCHandle.Alloc(this);
        PixelSize pixelSize = WaylandGeometry.LogicalToPixelSize(_clientSize, _renderScale);
        _surface = new WaylandSurface(_platform.Display, _platform.Shm, IntPtr.Zero, pixelSize, _renderScale);
        try
        {
            CreateSurface();
            IntPtr userData = GCHandle.ToIntPtr(_selfHandle);
            if (options.DesktopLayer is { } desktopLayer && _platform.SupportsLayerShell
                && options.Owner is null && !options.IsModal)
                CreateLayerRole(options, desktopLayer, userData);
            else
                CreateXdgRole(options, userData);

            _backdropCornerRadius = options.BackdropCornerRadius;
            SetBackdrop(options.Backdrop);
            if (_xdgToplevel != IntPtr.Zero && options.Icon is { } icon)
                ApplyToplevelIcon(icon);

            if (options.State != WindowState.Normal)
                SetWindowState(options.State);

            SetInputRegion(options.InputRegion);
            _platform.Screens.Changed += OnOutputsChanged;
            _accessibility = WaylandAccessibilityBridge.TryCreate(this, _platform.Dispatcher);
        }
        catch
        {
            _platform.Screens.Changed -= OnOutputsChanged;
            _parentWindow?._childWindows?.Remove(this);
            _surface.Dispose();
            ReleaseSurface();
            _selfHandle.Free();
            throw;
        }
    }

    void CreateSurface()
    {
        IntPtr userData = GCHandle.ToIntPtr(_selfHandle);

        _wlSurface = MarshalConstructor(_platform.Compositor, WL_COMPOSITOR_CREATE_SURFACE,
            WlProtocols.WlSurface, wl_proxy_get_version(_platform.Compositor));
        if (_wlSurface == IntPtr.Zero)
            throw new InvalidOperationException("wl_compositor.create_surface failed.");

        _surfaceListener = AllocTable(4, SurfaceEnterEntry, SurfaceLeaveEntry, SurfacePreferredScaleEntry, SurfacePreferredTransformEntry);
        wl_proxy_add_listener(_wlSurface, _surfaceListener, userData);

        if (_platform.Viewporter != IntPtr.Zero)
        {
            _viewport = MarshalConstructor(_platform.Viewporter, WP_VIEWPORTER_GET_VIEWPORT,
                WlProtocols.WpViewport, wl_proxy_get_version(_platform.Viewporter),
                default, WlArgument.FromPointer(_wlSurface));
        }

        if (_viewport != IntPtr.Zero && _platform.FractionalScaleManager != IntPtr.Zero)
        {
            _fractionalScale = MarshalConstructor(_platform.FractionalScaleManager, WP_FRACTIONAL_SCALE_MANAGER_V1_GET_FRACTIONAL_SCALE,
                WlProtocols.WpFractionalScaleV1, wl_proxy_get_version(_platform.FractionalScaleManager),
                default, WlArgument.FromPointer(_wlSurface));
            if (_fractionalScale != IntPtr.Zero)
            {
                _fractionalScaleListener = AllocTable(1, FractionalScalePreferredEntry);
                wl_proxy_add_listener(_fractionalScale, _fractionalScaleListener, userData);
            }
        }
        _surface.Rebind(_wlSurface);
        _viewportDestination = default;
        if (_viewport != IntPtr.Zero) _pending |= SurfaceChanges.Viewport;
    }

    void CreateXdgRole(WindowOptions options, IntPtr userData)
    {
        _xdgSurface = MarshalConstructor(_platform.XdgWmBase, XDG_WM_BASE_GET_XDG_SURFACE,
            WlProtocols.XdgSurface, wl_proxy_get_version(_platform.XdgWmBase),
            default, WlArgument.FromPointer(_wlSurface));
        if (_xdgSurface == IntPtr.Zero)
            throw new InvalidOperationException("xdg_wm_base.get_xdg_surface failed.");

        _xdgSurfaceListener = AllocTable(1, XdgSurfaceConfigureEntry);
        wl_proxy_add_listener(_xdgSurface, _xdgSurfaceListener, userData);

        _xdgToplevel = MarshalConstructor(_xdgSurface, XDG_SURFACE_GET_TOPLEVEL,
            WlProtocols.XdgToplevel, wl_proxy_get_version(_xdgSurface));
        if (_xdgToplevel == IntPtr.Zero)
            throw new InvalidOperationException("xdg_surface.get_toplevel failed.");

        _xdgToplevelListener = AllocTable(4, XdgToplevelConfigureEntry, XdgToplevelCloseEntry,
            XdgToplevelConfigureBoundsEntry, XdgToplevelWmCapabilitiesEntry);
        wl_proxy_add_listener(_xdgToplevel, _xdgToplevelListener, userData);

        SetTitle(options.Title);
        _appId = options.AppId;
        if (!string.IsNullOrEmpty(_appId))
            SetAppId(_appId);

        // 父子窗口（design/35，D74）：经 xdg_toplevel.set_parent 建立从属关系
        if (options.Owner is WaylandWindow owner && !owner.IsClosed && owner._xdgToplevel != IntPtr.Zero)
        {
            _parentWindow = owner;
            (owner._childWindows ??= new System.Collections.Generic.List<WaylandWindow>()).Add(this);
            MarshalVoid(_xdgToplevel, XDG_TOPLEVEL_SET_PARENT, WlArgument.FromPointer(owner._xdgToplevel));
        }

        SetSizeConstraints(options.MinWidth, options.MinHeight, options.MaxWidth, options.MaxHeight);

        if (_platform.DecorationManager != IntPtr.Zero)
        {
            _decoration = MarshalConstructor(_platform.DecorationManager, ZXDG_DECORATION_MANAGER_V1_GET_TOPLEVEL_DECORATION,
                WlProtocols.ZxdgToplevelDecorationV1, wl_proxy_get_version(_platform.DecorationManager),
                default, WlArgument.FromPointer(_xdgToplevel));
            if (_decoration != IntPtr.Zero)
            {
                _decorationListener = AllocTable(1, DecorationConfigureEntry);
                wl_proxy_add_listener(_decoration, _decorationListener, userData);
                uint mode = options.Decorations != WindowDecorations.System
                    ? ZXDG_TOPLEVEL_DECORATION_V1_MODE_CLIENT_SIDE
                    : ZXDG_TOPLEVEL_DECORATION_V1_MODE_SERVER_SIDE;
                MarshalVoid(_decoration, ZXDG_TOPLEVEL_DECORATION_V1_SET_MODE, WlArgument.FromUint(mode));
            }
        }
    }

    internal WaylandPlatform HostPlatform => _platform;
    internal IntPtr WlSurface => _wlSurface;
    internal bool IsClosed => _closed;

    public override NativeSurface Surface => _surface;
    public override Size ClientSize => _clientSize;

    /// <summary>
    /// 程序性设置客户区尺寸（SizeToContent 等）。xdg-shell 语义下窗口尺寸由 configure 事件决定：
    /// 合成器配置非零尺寸时以合成器为准；配置 0×0（浮动窗口的常见行为）时尺寸由客户端决定，
    /// 此时本方法更新的尺寸在下一次 commit 生效。若合成器随后给出其他尺寸，以 configure 为准。
    /// </summary>
    public override void SetClientSize(Size size)
    {
        if (_closed || _wlSurface == IntPtr.Zero) return;
        if (!_platform.Dispatcher.CheckAccess())
        {
            PostClientSize(size);
            return;
        }
        var target = _layerSurface != IntPtr.Zero
            ? _layer.ResolveClientSizeUpdate(size, _clientSize)
            : new Size(Math.Max(1, size.Width), Math.Max(1, size.Height));
        if (_layerSurface != IntPtr.Zero)
        {
            var nextLayer = _layer.WithClientSize(target);
            if (nextLayer != _layer)
            {
                _layer = nextLayer;
                _pending |= SurfaceChanges.Layer;
            }
        }
        UpdateScaleAndResize(target, _renderScale);
    }

    void PostClientSize(Size size) => _platform.Dispatcher.Post(() => SetClientSize(size));

    public override double RenderScale => _renderScale;
    public override WindowState WindowState => _windowState;
    public override bool IsActive => _isActive;
    public override Clipboard? Clipboard => _platform.Clipboard;
    public override Screens? Screens => _platform.Screens;
    LinuxStorageProvider? _storageProvider;
    public override StorageProvider StorageProvider => _storageProvider ??= new LinuxStorageProvider(owner: this);
    public override Launcher? Launcher => _platform.Launcher;
    public override NotificationService? Notifications => _platform.Notifications;
    bool _visible;
    public override bool IsVisible => _visible && !_closed;
    public override ScrollbarStyle PreferredScrollbarStyle => ScrollbarStyle.Classic;
    public override bool SupportsTrackpadBounce => true;
    public override TextInputMethod TextInput => _textInput ??= new WaylandTextInput(this, _platform);
    public override AccessibilityBridge? Accessibility => _accessibility;

    /// <inheritdoc />
    public override PlatformHandle? TryGetPlatformHandle() =>
        !_closed && _wlSurface != IntPtr.Zero ? new PlatformHandle(_wlSurface, "wl_surface", _platform.Display) : null;

    public override T? GetFeature<T>() where T : class
    {
        if (typeof(T) == typeof(StorageProvider)) return StorageProvider as T;
        if (typeof(T) == typeof(DragSource))
            return (T)(object)(_dragSource ??= new WaylandDragSource(this, _platform));
        if (typeof(T) == typeof(NativeViewHostManager))
            return (T)(object)(_nativeViewHost ??= new WaylandNativeViewHostManager(this, _platform));
        return this as T ?? _platform.GetService<T>();
    }

    public override void Show()
    {
        if (_closed || _visible) return;
        _visible = true;
        if (_remapping)
        {
            _remapping = false;
            if (_xdgToplevel != IntPtr.Zero) RestoreToplevel();
        }
        RequestSurfaceCommit();
        FlushPendingState();
        ScheduleInitialFrame();
        wl_display_flush(_platform.Display);
    }

    public override void Hide()
    {
        if (!IsVisible) return;
        _visible = false;
        _frameRequested = false;
        // 首个缓冲区尚未提交时没有发生 unmap，保留已确认的 configure。
        if (!_initial.Presented)
        {
            bool configured = _initial.Configured;
            _initial.Reset();
            if (configured) _initial.Configure();
            return;
        }
        _remapping = true;
        _remapState = _windowState;
        _pendingConfigure = null;
        _initial.Reset();
        _pending &= ~SurfaceChanges.Commit;
        _appliedLayer = null;
        if (_layerSurface != IntPtr.Zero) _pending |= SurfaceChanges.Layer;
        _appliedConstraints = default;
        if (_constraints != default) _pending |= SurfaceChanges.Constraints;
        _surface.Suspend();
        if (_frameCallback != IntPtr.Zero)
        {
            wl_proxy_destroy(_frameCallback);
            _frameCallback = IntPtr.Zero;
        }
        MarshalVoid(_wlSurface, WL_SURFACE_ATTACH, WlArgument.FromPointer(IntPtr.Zero), WlArgument.FromInt(0), WlArgument.FromInt(0));
        MarshalVoid(_wlSurface, WL_SURFACE_COMMIT);
        wl_display_flush(_platform.Display);
    }

    public override void Close()
    {
        if (_closed) return;
        _visible = false;
        _closed = true;
        _platform.Screens.Changed -= OnOutputsChanged;
        _initial.Reset();

        // 解除父子 xdg_toplevel 引用，避免父窗先销毁时留下悬空 parent 指针
        if (_parentWindow is { } parent)
        {
            parent._childWindows?.Remove(this);
            _parentWindow = null;
        }
        if (_childWindows is { Count: > 0 } children)
        {
            foreach (var child in children.ToArray())
            {
                child._parentWindow = null;
                if (!child._closed && child._xdgToplevel != IntPtr.Zero)
                    MarshalVoid(child._xdgToplevel, XDG_TOPLEVEL_SET_PARENT, WlArgument.FromPointer(IntPtr.Zero));
            }
            children.Clear();
        }
        _textInput?.Dispose();
        _storageProvider?.Dispose();
        _textInput = null;
        _dragSource?.Dispose();
        _dragSource = null;
        _nativeViewHost?.DisposeAll();
        _nativeViewHost = null;
        _accessibility?.Dispose();
        _accessibility = null;

        _platform.OnWindowClosed(this);
        _surface.Dispose();
        ReleaseSurface();
        if (_selfHandle.IsAllocated) _selfHandle.Free();

        Events?.OnClosed();
    }

    void ReleaseSurface()
    {
        if (_frameCallback != IntPtr.Zero)
        {
            wl_proxy_destroy(_frameCallback);
            _frameCallback = IntPtr.Zero;
        }
        if (_viewport != IntPtr.Zero) { MarshalDestroy(_viewport, WP_VIEWPORT_DESTROY); _viewport = IntPtr.Zero; }
        if (_fractionalScale != IntPtr.Zero) { MarshalDestroy(_fractionalScale, WP_FRACTIONAL_SCALE_V1_DESTROY); _fractionalScale = IntPtr.Zero; }
        ReleaseBackgroundBlur();
        if (_toplevelIcon != IntPtr.Zero) { MarshalDestroy(_toplevelIcon, XDG_TOPLEVEL_ICON_V1_DESTROY); _toplevelIcon = IntPtr.Zero; }
        if (_iconShmBuffer != IntPtr.Zero) { MarshalDestroy(_iconShmBuffer, WL_BUFFER_DESTROY); _iconShmBuffer = IntPtr.Zero; }
        if (_decoration != IntPtr.Zero) { MarshalDestroy(_decoration, ZXDG_TOPLEVEL_DECORATION_V1_DESTROY); _decoration = IntPtr.Zero; }
        if (_xdgToplevel != IntPtr.Zero) { MarshalDestroy(_xdgToplevel, XDG_TOPLEVEL_DESTROY); _xdgToplevel = IntPtr.Zero; }
        if (_xdgSurface != IntPtr.Zero) { MarshalDestroy(_xdgSurface, XDG_SURFACE_DESTROY); _xdgSurface = IntPtr.Zero; }
        DestroyLayerRole();
        if (_wlSurface != IntPtr.Zero) { MarshalDestroy(_wlSurface, WL_SURFACE_DESTROY); _wlSurface = IntPtr.Zero; }

        FreeTable(ref _surfaceListener);
        FreeTable(ref _xdgSurfaceListener);
        FreeTable(ref _xdgToplevelListener);
        FreeTable(ref _decorationListener);
        FreeTable(ref _fractionalScaleListener);
        FreeTable(ref _frameCallbackListener);
    }

    // xdg_toplevel 在 unmap 后丢弃角色属性。wl_surface 自身的输入区域和 viewport 仍然有效。
    void RestoreToplevel()
    {
        if (!string.IsNullOrEmpty(_title)) SendTitle(_title);
        if (!string.IsNullOrEmpty(_appId)) SetAppId(_appId);
        if (_parentWindow is { IsClosed: false } owner)
            MarshalVoid(_xdgToplevel, XDG_TOPLEVEL_SET_PARENT, WlArgument.FromPointer(owner._xdgToplevel));
        if (_toplevelIcon != IntPtr.Zero && _platform.ToplevelIconManager != IntPtr.Zero)
            MarshalVoid(_platform.ToplevelIconManager, XDG_TOPLEVEL_ICON_MANAGER_V1_SET_ICON,
                WlArgument.FromPointer(_xdgToplevel), WlArgument.FromPointer(_toplevelIcon));
        if (_remapState != WindowState.Normal) SetWindowState(_remapState);
    }

    /// <summary>当前请求的光标；指针进入窗口时由平台应用。</summary>
    internal CursorShape Cursor { get; private set; }

    public override void SetCursor(CursorShape cursor)
    {
        if (Cursor == cursor) return;
        Cursor = cursor;
        _platform.SetCursor(this, cursor);
    }

    public override void SetIcon(Bitmap? icon)
    {
        if (_closed || _xdgToplevel == IntPtr.Zero) return;
        if (!_platform.Dispatcher.CheckAccess())
        {
            _platform.Dispatcher.Post(() => SetIcon(icon));
            return;
        }
        if (icon is null)
        {
            if (_platform.ToplevelIconManager != IntPtr.Zero)
                MarshalVoid(_platform.ToplevelIconManager, XDG_TOPLEVEL_ICON_MANAGER_V1_SET_ICON,
                    WlArgument.FromPointer(_xdgToplevel), WlArgument.FromPointer(IntPtr.Zero));
            if (_toplevelIcon != IntPtr.Zero) { MarshalDestroy(_toplevelIcon, XDG_TOPLEVEL_ICON_V1_DESTROY); _toplevelIcon = IntPtr.Zero; }
            if (_iconShmBuffer != IntPtr.Zero) { MarshalDestroy(_iconShmBuffer, WL_BUFFER_DESTROY); _iconShmBuffer = IntPtr.Zero; }
            return;
        }
        ApplyToplevelIcon(icon);
    }

    public override void SetTitle(string title)
    {
        if (_closed || _xdgToplevel == IntPtr.Zero) return;
        if (!_platform.Dispatcher.CheckAccess())
        {
            PostTitle(title);
            return;
        }
        if (title == _title) return;
        _title = title;
        if (!_remapping) SendTitle(title);
    }

    void PostTitle(string title) => _platform.Dispatcher.Post(() => SetTitle(title));

    /// <summary>Last title sent to the compositor (the AT-SPI window object's name).</summary>
    internal string? Title => _title;

    void SendTitle(string title)
    {
        byte[] bytes = Encoding.UTF8.GetBytes((title ?? string.Empty) + "\0");
        fixed (byte* p = bytes)
        {
            MarshalVoid(_xdgToplevel, XDG_TOPLEVEL_SET_TITLE, WlArgument.FromPointer((IntPtr)p));
        }
    }

    void SetAppId(string appId)
    {
        if (_closed || _xdgToplevel == IntPtr.Zero) return;
        byte[] bytes = Encoding.UTF8.GetBytes(appId + "\0");
        fixed (byte* p = bytes)
        {
            MarshalVoid(_xdgToplevel, XDG_TOPLEVEL_SET_APP_ID, WlArgument.FromPointer((IntPtr)p));
        }
    }

    public override void SetWindowState(WindowState state)
    {
        if (_closed || _xdgToplevel == IntPtr.Zero) return;
        if (_remapping)
        {
            _remapState = state;
            return;
        }
        switch (state)
        {
            case WindowState.Minimized:
                MarshalVoid(_xdgToplevel, XDG_TOPLEVEL_SET_MINIMIZED);
                break;
            case WindowState.Maximized:
                MarshalVoid(_xdgToplevel, XDG_TOPLEVEL_SET_MAXIMIZED);
                break;
            case WindowState.FullScreen:
                MarshalVoid(_xdgToplevel, XDG_TOPLEVEL_SET_FULLSCREEN, WlArgument.FromPointer(IntPtr.Zero));
                break;
            case WindowState.Normal:
                if (_windowState == WindowState.FullScreen)
                    MarshalVoid(_xdgToplevel, XDG_TOPLEVEL_UNSET_FULLSCREEN);
                else if (_windowState == WindowState.Maximized)
                    MarshalVoid(_xdgToplevel, XDG_TOPLEVEL_UNSET_MAXIMIZED);
                break;
        }
        wl_display_flush(_platform.Display);
    }

    public override void RequestFrame()
    {
        if (_closed) return;
        if (!_platform.Dispatcher.CheckAccess())
        {
            if (Interlocked.Exchange(ref _postedFrame, 1) == 0) _platform.Dispatcher.Post(DispatchFrameRequest);
            return;
        }
        if (_wlSurface == IntPtr.Zero) return;
        _frameRequested = true;
        if (_initial.Presented) ArmFrameCallback();
        else ScheduleInitialFrame();
    }

    void DispatchFrameRequest()
    {
        Interlocked.Exchange(ref _postedFrame, 0);
        RequestFrame();
    }

    public override void Invalidate(in Rect rect) => RequestFrame();

    // 未映射的 surface 不保证收到 frame.done。首次 ack 后独立调度，不能在 configure 回调中重入 EGL。
    internal int PollInitialFrame(int now, int timeout)
    {
        if (_initial.TakeRetry(now))
        {
            ScheduleInitialFrame();
            return 0;
        }
        return _initial.PollTimeout(now, timeout);
    }

    void ScheduleInitialFrame()
    {
        if (IsVisible && _initial.TryQueue()) _platform.Dispatcher.Post(DispatchInitialFrame);
    }

    void DispatchInitialFrame()
    {
        if (!IsVisible || !_initial.TryBegin()) return;
        _frameRequested = false;
        Events?.OnFrame(MonotonicTime());
        _initial.EndAttempt();
        if (!IsVisible || !_frameRequested) return;
        if (_initial.Presented) ArmFrameCallback();
        else _initial.Retry(Environment.TickCount);
    }

    void ArmFrameCallback()
    {
        if (_closed || !_initial.Presented || _frameCallback != IntPtr.Zero || _wlSurface == IntPtr.Zero) return;
        _frameCallback = MarshalConstructor(_wlSurface, WL_SURFACE_FRAME, WlProtocols.WlCallback,
            wl_proxy_get_version(_wlSurface));
        if (_frameCallback != IntPtr.Zero)
        {
            if (_frameCallbackListener == null)
                _frameCallbackListener = AllocTable(1, FrameCallbackDoneEntry);
            wl_proxy_add_listener(_frameCallback, _frameCallbackListener, GCHandle.ToIntPtr(_selfHandle));
            RequestSurfaceCommit();
        }
    }

    // ---------------------------------------------------------------- IWindowChrome

    public void BeginDragMove()
    {
        if (_closed || _xdgToplevel == IntPtr.Zero || _platform.Seat == IntPtr.Zero) return;
        uint serial = _platform.LastPointerPressSerial;
        if (serial == 0) return;
        MarshalVoid(_xdgToplevel, XDG_TOPLEVEL_MOVE,
            WlArgument.FromPointer(_platform.Seat), WlArgument.FromUint(serial));
        wl_display_flush(_platform.Display);
    }

    public void Minimize() => SetWindowState(WindowState.Minimized);

    public void ToggleMaximize() =>
        SetWindowState(_windowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);

    public bool IsMaximized => _windowState == WindowState.Maximized;

    public override WindowCapabilities Capabilities =>
        _layerSurface != IntPtr.Zero ? LayerCapabilities :
        WindowCapabilities.MultipleWindows
        | WindowCapabilities.HideWithoutDestroy
        | WindowCapabilities.InputRegion
        | WindowCapabilities.ClientResizing
        | WindowCapabilities.WindowStates
        | WindowCapabilities.CustomChrome
        | WindowCapabilities.InteractiveResize
        | WindowCapabilities.WindowOwnership
        | WindowCapabilities.TransparentBackground
        | WindowCapabilities.NativeCaptionHitTest
        | WindowCapabilities.ExtendedClientArea
        | (_platform.SupportsBackgroundBlur ? WindowCapabilities.SystemBackdrop : WindowCapabilities.None)
        | (_platform.XdgActivation != IntPtr.Zero ? WindowCapabilities.UserAttention : WindowCapabilities.None);

    public override bool UsesClientSideDecorations =>
        _layerSurface == IntPtr.Zero && WaylandWindowChromeLogic.ResolveUsesClientSideDecorations(
            _decorations,
            _platform.DecorationManager != IntPtr.Zero,
            _configuredDecorationMode);

    void ApplyToplevelIcon(Bitmap icon)
    {
        if (_platform.ToplevelIconManager == IntPtr.Zero || _platform.Shm == IntPtr.Zero || _xdgToplevel == IntPtr.Zero)
            return;
        if (icon.Width <= 0 || icon.Height <= 0 || icon.Width != icon.Height || icon.Width > 512)
            return;

        int stride = icon.Width * 4;
        int byteSize = stride * icon.Height;
        byte* name = stackalloc byte[16];
        name[0] = (byte)'a'; name[1] = (byte)'w'; name[2] = (byte)'a'; name[3] = (byte)'u';
        name[4] = (byte)'i'; name[5] = (byte)'-'; name[6] = (byte)'i'; name[7] = (byte)'c';
        name[8] = (byte)'o'; name[9] = 0;

        int fd = memfd_create(name, MFD_CLOEXEC);
        if (fd < 0) return;

        IntPtr mem = IntPtr.Zero;
        IntPtr pool = IntPtr.Zero;
        try
        {
            if (ftruncate(fd, byteSize) != 0) return;
            mem = mmap(IntPtr.Zero, (UIntPtr)(uint)byteSize, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
            if (mem == new IntPtr(-1)) { mem = IntPtr.Zero; return; }

            byte[] src = icon.ToRgbaUnpremultiplied();
            var dst = (byte*)mem;
            for (int i = 0; i + 3 < src.Length && i + 3 < byteSize; i += 4)
            {
                // Bitmap RGBA → WL_SHM_FORMAT_ARGB8888（预乘小端 BGRA）
                uint a = src[i + 3];
                dst[i + 0] = (byte)((src[i + 2] * a + 127) / 255);
                dst[i + 1] = (byte)((src[i + 1] * a + 127) / 255);
                dst[i + 2] = (byte)((src[i + 0] * a + 127) / 255);
                dst[i + 3] = (byte)a;
            }

            pool = MarshalConstructor(_platform.Shm, WL_SHM_CREATE_POOL, WlProtocols.WlShmPool,
                wl_proxy_get_version(_platform.Shm), default, WlArgument.FromFd(fd), WlArgument.FromInt(byteSize));
            if (pool == IntPtr.Zero) return;

            IntPtr buf = MarshalConstructor(pool, WL_SHM_POOL_CREATE_BUFFER, WlProtocols.WlBuffer,
                wl_proxy_get_version(pool), default,
                WlArgument.FromInt(0), WlArgument.FromInt(icon.Width), WlArgument.FromInt(icon.Height),
                WlArgument.FromInt(stride), WlArgument.FromUint(WL_SHM_FORMAT_ARGB8888));
            if (buf == IntPtr.Zero) return;

            IntPtr xdgIcon = MarshalConstructor(_platform.ToplevelIconManager, XDG_TOPLEVEL_ICON_MANAGER_V1_CREATE_ICON,
                WlProtocols.XdgToplevelIconV1, wl_proxy_get_version(_platform.ToplevelIconManager));
            if (xdgIcon == IntPtr.Zero)
            {
                MarshalDestroy(buf, WL_BUFFER_DESTROY);
                return;
            }

            MarshalVoid(xdgIcon, XDG_TOPLEVEL_ICON_V1_ADD_BUFFER, WlArgument.FromPointer(buf), WlArgument.FromInt(1));
            MarshalVoid(_platform.ToplevelIconManager, XDG_TOPLEVEL_ICON_MANAGER_V1_SET_ICON,
                WlArgument.FromPointer(_xdgToplevel), WlArgument.FromPointer(xdgIcon));

            if (_toplevelIcon != IntPtr.Zero) MarshalDestroy(_toplevelIcon, XDG_TOPLEVEL_ICON_V1_DESTROY);
            if (_iconShmBuffer != IntPtr.Zero) MarshalDestroy(_iconShmBuffer, WL_BUFFER_DESTROY);
            _toplevelIcon = xdgIcon;
            _iconShmBuffer = buf;
        }
        finally
        {
            if (pool != IntPtr.Zero) MarshalDestroy(pool, WL_SHM_POOL_DESTROY);
            if (mem != IntPtr.Zero) munmap(mem, (UIntPtr)(uint)byteSize);
            close(fd);
        }
    }

    void OnDecorationConfigure(uint mode)
    {
        bool previous = UsesClientSideDecorations;
        _configuredDecorationMode = mode;
        bool current = UsesClientSideDecorations;
        if (current != previous)
            (Events as IWindowLifecycleEvents)?.OnClientSideDecorationsChanged(current);
    }

    public override bool ShowSystemMenu(Point? clientPosition = null)
    {
        if (_closed || _xdgToplevel == IntPtr.Zero || _platform.Seat == IntPtr.Zero) return false;
        uint serial = _platform.LastPointerPressSerial != 0 ? _platform.LastPointerPressSerial : _platform.LastInputSerial;
        if (serial == 0) return false;
        var pos = clientPosition ?? _lastPointerPos;
        MarshalVoid(_xdgToplevel, XDG_TOPLEVEL_SHOW_WINDOW_MENU,
            WlArgument.FromPointer(_platform.Seat),
            WlArgument.FromUint(serial),
            WlArgument.FromInt((int)Math.Round(pos.X)),
            WlArgument.FromInt((int)Math.Round(pos.Y)));
        wl_display_flush(_platform.Display);
        return true;
    }

    public override void RequestAttention(WindowAttentionKind kind)
    {
        if (kind == WindowAttentionKind.None) return;
        // Wayland 协议中对非激活表面发起 xdg_activation_v1.activate 即由合成器表现为紧急/任务栏高亮提醒
        Activate();
    }

    public override bool BeginDragResize(WindowResizeEdge edge)
    {
        if (_closed || _xdgToplevel == IntPtr.Zero || _platform.Seat == IntPtr.Zero) return false;
        uint serial = _platform.LastPointerPressSerial;
        if (serial == 0 || edge == 0) return false;
        // WindowResizeEdge 的位值与 xdg_toplevel_resize_edge 协议定义一一对应（top=1, bottom=2, left=4, right=8）
        MarshalVoid(_xdgToplevel, XDG_TOPLEVEL_RESIZE,
            WlArgument.FromPointer(_platform.Seat), WlArgument.FromUint(serial), WlArgument.FromUint((uint)edge));
        wl_display_flush(_platform.Display);
        return true;
    }

    public override void Activate()
    {
        if (_closed || _xdgToplevel == IntPtr.Zero || _platform.XdgActivation == IntPtr.Zero) return;
        IntPtr token = MarshalConstructor(_platform.XdgActivation, XDG_ACTIVATION_V1_GET_ACTIVATION_TOKEN,
            WlProtocols.XdgActivationTokenV1, wl_proxy_get_version(_platform.XdgActivation));
        if (token == IntPtr.Zero) return;

        var request = new ActivationTokenRequest(this, token);
        IntPtr* listener = AllocTable(1, ActivationTokenDoneEntry);
        request.Listener = listener;
        GCHandle handle = GCHandle.Alloc(request);
        request.Handle = handle;
        wl_proxy_add_listener(token, listener, GCHandle.ToIntPtr(handle));

        if (_platform.Seat != IntPtr.Zero && _platform.LastInputSerial != 0)
        {
            MarshalVoid(token, XDG_ACTIVATION_TOKEN_V1_SET_SERIAL,
                WlArgument.FromUint(_platform.LastInputSerial), WlArgument.FromPointer(_platform.Seat));
        }
        IntPtr sourceSurface = _platform.ActiveSurface;
        if (sourceSurface != IntPtr.Zero)
        {
            MarshalVoid(token, XDG_ACTIVATION_TOKEN_V1_SET_SURFACE, WlArgument.FromPointer(sourceSurface));
        }
        MarshalVoid(token, XDG_ACTIVATION_TOKEN_V1_COMMIT);
        wl_display_flush(_platform.Display);
    }

    sealed class ActivationTokenRequest
    {
        public readonly WaylandWindow Window;
        public readonly IntPtr TokenProxy;
        public IntPtr* Listener;
        public GCHandle Handle;

        public ActivationTokenRequest(WaylandWindow window, IntPtr tokenProxy)
        {
            Window = window;
            TokenProxy = tokenProxy;
        }
    }

    static void ActivationTokenDoneImpl(IntPtr data, IntPtr tokenProxy, byte* tokenStr)
    {
        if (data == IntPtr.Zero) return;
        GCHandle handle = GCHandle.FromIntPtr(data);
        if (handle.Target is not ActivationTokenRequest req) return;
        try
        {
            var win = req.Window;
            if (!win._closed && win._wlSurface != IntPtr.Zero && win._platform.XdgActivation != IntPtr.Zero && tokenStr != null)
            {
                MarshalVoid(win._platform.XdgActivation, XDG_ACTIVATION_V1_ACTIVATE,
                    WlArgument.FromPointer((IntPtr)tokenStr), WlArgument.FromPointer(win._wlSurface));
                wl_display_flush(win._platform.Display);
            }
        }
        finally
        {
            if (req.TokenProxy != IntPtr.Zero)
                MarshalDestroy(req.TokenProxy, XDG_ACTIVATION_TOKEN_V1_DESTROY);
            FreeTable(ref req.Listener);
            if (req.Handle.IsAllocated) req.Handle.Free();
        }
    }

    // ---------------------------------------------------------------- Internal event dispatchers

    Point _lastPointerPos;
    TimeSpan _lastCaptionClickTime = TimeSpan.MinValue;
    Point _lastCaptionClickPos;
    bool _suppressNextNonClientUp;

    internal void DispatchPointer(in RawPointerEvent e)
    {
        _lastPointerPos = e.Position;
        if (e.Type == RawPointerEventType.Down && TryHandleNonClientPointerDown(e))
            return;
        if (e.Type == RawPointerEventType.Up && _suppressNextNonClientUp)
        {
            _suppressNextNonClientUp = false;
            return;
        }
        if (_nativeViewHost?.DispatchPointer(in e) != true) Events?.OnPointer(e);
    }

    bool TryHandleNonClientPointerDown(in RawPointerEvent e)
    {
        if (_xdgToplevel == IntPtr.Zero || NonClientHitTest is not { } hitTest) return false;
        var region = hitTest(e.Position);
        if (e.ChangedButton == PointerButtons.Left)
        {
            if (region == WindowHitTestKind.Caption)
            {
                bool isDoubleClick = _lastCaptionClickTime != TimeSpan.MinValue
                    && (e.Timestamp - _lastCaptionClickTime).TotalMilliseconds is >= 0 and <= 400
                    && Math.Abs(e.Position.X - _lastCaptionClickPos.X) <= 4
                    && Math.Abs(e.Position.Y - _lastCaptionClickPos.Y) <= 4;
                if (isDoubleClick)
                {
                    _lastCaptionClickTime = TimeSpan.MinValue;
                    _suppressNextNonClientUp = true;
                    ToggleMaximize();
                }
                else
                {
                    _lastCaptionClickTime = e.Timestamp;
                    _lastCaptionClickPos = e.Position;
                    BeginDragMove();
                }
                return true;
            }
            if (TryMapResizeEdge(region, out var edge))
            {
                return BeginDragResize(edge);
            }
        }
        else if (e.ChangedButton == PointerButtons.Right && region is WindowHitTestKind.Caption or WindowHitTestKind.SystemMenu)
        {
            if (ShowSystemMenu(e.Position))
            {
                _suppressNextNonClientUp = true;
                return true;
            }
        }
        return false;
    }

    static bool TryMapResizeEdge(WindowHitTestKind kind, out WindowResizeEdge edge)
    {
        edge = kind switch
        {
            WindowHitTestKind.ResizeWest => WindowResizeEdge.West,
            WindowHitTestKind.ResizeEast => WindowResizeEdge.East,
            WindowHitTestKind.ResizeNorth => WindowResizeEdge.North,
            WindowHitTestKind.ResizeNorthWest => WindowResizeEdge.NorthWest,
            WindowHitTestKind.ResizeNorthEast => WindowResizeEdge.NorthEast,
            WindowHitTestKind.ResizeSouth => WindowResizeEdge.South,
            WindowHitTestKind.ResizeSouthWest => WindowResizeEdge.SouthWest,
            WindowHitTestKind.ResizeSouthEast => WindowResizeEdge.SouthEast,
            _ => 0,
        };
        return edge != 0;
    }

    internal void DispatchGesture(in RawGestureEvent e) => (Events as IWindowGestureEvents)?.OnGesture(e);
    internal void DispatchKey(in RawKeyEvent e) => Events?.OnKey(e);
    internal void DispatchTextInput(string text) => Events?.OnTextInput(text);
    internal WaylandNativeViewSlot? FocusedSlot => _nativeViewHost?.FocusedSlot();

    internal void DispatchFocusChanged(bool focused)
    {
        _nativeViewHost?.SetWindowFocus(focused);
        if (_layerSurface != IntPtr.Zero && _isActive != focused)
        {
            _isActive = focused;
            (Events as IWindowLifecycleEvents)?.OnActivated(focused);
            _accessibility?.OnWindowActivated(focused);
        }
        Events?.OnFocusChanged(focused);
    }

    PixelSize _viewportDestination;

    void ApplyViewportDestination()
    {
        if (_viewport == IntPtr.Zero) return;
        var destination = WaylandGeometry.LogicalToPixelSize(_clientSize, 1);
        if (destination == _viewportDestination) return;
        _viewportDestination = destination;
        MarshalVoid(_viewport, WP_VIEWPORT_SET_DESTINATION,
            WlArgument.FromInt(destination.Width), WlArgument.FromInt(destination.Height));
        RequestSurfaceCommit();
    }

    void UpdateScaleAndResize(Size newLogicalSize, double newScale)
    {
        bool sizeChanged = newLogicalSize != _clientSize;
        bool scaleChanged = Math.Abs(newScale - _renderScale) > 0.0001;
        if (!sizeChanged && !scaleChanged) return;
        _clientSize = newLogicalSize;
        _renderScale = newScale;
        bool integerScale = _viewport == IntPtr.Zero && _renderScale > 1 && wl_proxy_get_version(_wlSurface) >= 3;
        _surface.BufferScale = integerScale ? (int)_renderScale : 1;
        _surface.UpdateSize(WaylandGeometry.LogicalToPixelSize(_clientSize, _renderScale, integerScale), _renderScale);

        if (sizeChanged)
        {
            if (_windowGeometry.HasValue || _backdrop != WindowBackdrop.None || _opaqueRegionSet)
                _pending |= SurfaceChanges.Geometry;
            if (_viewport != IntPtr.Zero) _pending |= SurfaceChanges.Viewport;
        }
        Events?.OnResized(_clientSize, _renderScale);
    }

    // ---------------------------------------------------------------- Wayland protocol callbacks

    void OnXdgSurfaceConfigure(uint serial)
    {
        if (_closed || _xdgSurface == IntPtr.Zero) return;
        MarshalVoid(_xdgSurface, XDG_SURFACE_ACK_CONFIGURE, WlArgument.FromUint(serial));
        if (_remapping) return;

        // xdg_surface.configure 结束一组原子状态更新。ack 之前不能让布局回调提交新尺寸的缓冲区。
        if (_pendingConfigure is { } pending)
        {
            _pendingConfigure = null;
            if (_windowState == WindowState.Normal) _floatingSize = _clientSize;
            if (pending.State != _windowState)
            {
                _windowState = pending.State;
                (Events as IWindowStateEvents)?.OnWindowStateChanged(_windowState);
            }
            if (pending.Activated != _isActive)
            {
                _isActive = pending.Activated;
                (Events as IWindowLifecycleEvents)?.OnActivated(_isActive);
                _accessibility?.OnWindowActivated(_isActive);
            }
            var size = WaylandGeometry.ResolveConfigureSize(
                pending.Width, pending.Height, pending.State, _clientSize, _floatingSize);
            if (pending.Resizing && size != _clientSize)
                (Events as IWindowUserResizeEvents)?.OnUserResize();
            if (_closed || _remapping) return;
            UpdateScaleAndResize(size, _renderScale);
        }
        _initial.Configure();
        ScheduleInitialFrame();
    }

    void OnXdgToplevelConfigure(int width, int height, WlArray* states)
    {
        if (!IsVisible) return;
        var (state, activated, resizing) = states == null
            ? (_windowState, _isActive, false)
            : WaylandGeometry.ParseToplevelStates(states->AsUInt32Span());
        _pendingConfigure = (width, height, state, activated, resizing);
    }

    void OnXdgToplevelClose()
    {
        if (_closed) return;
        if (Events is { } ev && !ev.OnCloseRequested()) return;
        Close();
    }

    internal event Action? OutputChanged;

    internal WaylandOutputState? CurrentOutput =>
        _layerOutput ?? (_enteredOutputs.Count > 0 ? _enteredOutputs[^1] : null);

    void OnSurfaceOutput(IntPtr proxy, bool entered)
    {
        if (_closed || _platform.FindOutput(proxy) is not { } output) return;
        if (entered)
        {
            if (_enteredOutputs.Contains(output)) return;
            _enteredOutputs.Add(output);
            if (_layerSurface != IntPtr.Zero) _lastLayerOutput = output;
        }
        else if (!_enteredOutputs.Remove(output)) return;
        UpdateOutputScale();
    }

    void OnOutputsChanged()
    {
        for (int i = _enteredOutputs.Count - 1; i >= 0; i--)
            if (_enteredOutputs[i].Handle == IntPtr.Zero) _enteredOutputs.RemoveAt(i);
        var layerOutput = _outputChangeQueued ? _pendingOutput : _layerOutput ?? _lastLayerOutput;
        if (layerOutput?.Handle == IntPtr.Zero && _layerSurface != IntPtr.Zero)
            QueueLayerOutput(null);
        UpdateOutputScale();
    }

    void UpdateOutputScale()
    {
        if (_closed) return;
        OutputChanged?.Invoke();
        if (_fractionalScaleFactor > 0 || _preferredScale > 0 || _enteredOutputs.Count == 0) return;
        int scale = 1;
        foreach (var output in _enteredOutputs) scale = Math.Max(scale, output.Scale);
        if (_viewport != IntPtr.Zero || wl_proxy_get_version(_wlSurface) >= 3)
            UpdateScaleAndResize(_clientSize, scale);
    }

    void OnPreferredScale(int scale)
    {
        if (_closed || scale <= 0) return;
        _preferredScale = scale;
        if (_fractionalScaleFactor == 0) UpdateScaleAndResize(_clientSize, scale);
    }

    void OnFractionalScale(uint scale120)
    {
        _fractionalScaleFactor = WaylandGeometry.FractionalScaleToDouble(scale120);
        UpdateScaleAndResize(_clientSize, _fractionalScaleFactor);
    }

    void OnFrameDone(IntPtr callback)
    {
        if (_frameCallback != callback) return;
        wl_proxy_destroy(callback);
        _frameCallback = IntPtr.Zero;
        if (IsVisible && _frameRequested) _platform.QueueFrame(this);
    }

    internal void DispatchFrame()
    {
        if (!IsVisible || !_frameRequested || !_initial.Presented) return;
        _frameRequested = false;
        Events?.OnFrame(MonotonicTime());
        if (_frameRequested) ArmFrameCallback();
    }

    // ---------------------------------------------------------------- Listener vtable plumbing

    static WaylandWindow? FromUserData(IntPtr data) =>
        data != IntPtr.Zero && GCHandle.FromIntPtr(data).Target is WaylandWindow w && !w._closed ? w : null;

    static IntPtr* AllocTable(int count, params IntPtr[] entries)
    {
        var table = (IntPtr*)Marshal.AllocHGlobal(sizeof(IntPtr) * count);
        for (int i = 0; i < count; i++)
            table[i] = i < entries.Length ? entries[i] : IntPtr.Zero;
        return table;
    }

    static void FreeTable(ref IntPtr* table)
    {
        if (table != null) { Marshal.FreeHGlobal((IntPtr)table); table = null; }
    }

    static void SurfaceEnterImpl(IntPtr data, IntPtr surface, IntPtr output) => FromUserData(data)?.OnSurfaceOutput(output, true);
    static void SurfaceLeaveImpl(IntPtr data, IntPtr surface, IntPtr output) => FromUserData(data)?.OnSurfaceOutput(output, false);
    static void SurfacePreferredScaleImpl(IntPtr data, IntPtr surface, int factor) => FromUserData(data)?.OnPreferredScale(factor);
    static void SurfacePreferredTransformImpl(IntPtr data, IntPtr surface, uint transform) { }
    static void XdgSurfaceConfigureImpl(IntPtr data, IntPtr xdgSurface, uint serial) => FromUserData(data)?.OnXdgSurfaceConfigure(serial);
    static void XdgToplevelConfigureImpl(IntPtr data, IntPtr toplevel, int w, int h, WlArray* states) => FromUserData(data)?.OnXdgToplevelConfigure(w, h, states);
    static void XdgToplevelCloseImpl(IntPtr data, IntPtr toplevel) => FromUserData(data)?.OnXdgToplevelClose();
    static void XdgToplevelConfigureBoundsImpl(IntPtr data, IntPtr toplevel, int w, int h) { }
    static void XdgToplevelWmCapabilitiesImpl(IntPtr data, IntPtr toplevel, WlArray* caps) { }
    static void DecorationConfigureImpl(IntPtr data, IntPtr decoration, uint mode) => FromUserData(data)?.OnDecorationConfigure(mode);
    static void FractionalScalePreferredImpl(IntPtr data, IntPtr frac, uint scale) => FromUserData(data)?.OnFractionalScale(scale);
    static void FrameCallbackDoneImpl(IntPtr data, IntPtr cb, uint time) => FromUserData(data)?.OnFrameDone(cb);

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly] static void SurfaceEnterCb(IntPtr d, IntPtr s, IntPtr o) => SurfaceEnterImpl(d, s, o);
    [UnmanagedCallersOnly] static void SurfaceLeaveCb(IntPtr d, IntPtr s, IntPtr o) => SurfaceLeaveImpl(d, s, o);
    [UnmanagedCallersOnly] static void SurfacePreferredScaleCb(IntPtr d, IntPtr s, int f) => SurfacePreferredScaleImpl(d, s, f);
    [UnmanagedCallersOnly] static void SurfacePreferredTransformCb(IntPtr d, IntPtr s, uint t) => SurfacePreferredTransformImpl(d, s, t);
    [UnmanagedCallersOnly] static void XdgSurfaceConfigureCb(IntPtr d, IntPtr xs, uint ser) => XdgSurfaceConfigureImpl(d, xs, ser);
    [UnmanagedCallersOnly] static void XdgToplevelConfigureCb(IntPtr d, IntPtr tl, int w, int h, WlArray* st) => XdgToplevelConfigureImpl(d, tl, w, h, st);
    [UnmanagedCallersOnly] static void XdgToplevelCloseCb(IntPtr d, IntPtr tl) => XdgToplevelCloseImpl(d, tl);
    [UnmanagedCallersOnly] static void XdgToplevelConfigureBoundsCb(IntPtr d, IntPtr tl, int w, int h) => XdgToplevelConfigureBoundsImpl(d, tl, w, h);
    [UnmanagedCallersOnly] static void XdgToplevelWmCapabilitiesCb(IntPtr d, IntPtr tl, WlArray* c) => XdgToplevelWmCapabilitiesImpl(d, tl, c);
    [UnmanagedCallersOnly] static void DecorationConfigureCb(IntPtr d, IntPtr dec, uint mode) => DecorationConfigureImpl(d, dec, mode);
    [UnmanagedCallersOnly] static void FractionalScalePreferredCb(IntPtr d, IntPtr fs, uint sc) => FractionalScalePreferredImpl(d, fs, sc);
    [UnmanagedCallersOnly] static void FrameCallbackDoneCb(IntPtr d, IntPtr cb, uint t) => FrameCallbackDoneImpl(d, cb, t);
    [UnmanagedCallersOnly] static void ActivationTokenDoneCb(IntPtr d, IntPtr tok, byte* s) => ActivationTokenDoneImpl(d, tok, s);

    static IntPtr SurfaceEnterEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, void>)&SurfaceEnterCb;
    static IntPtr SurfaceLeaveEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, void>)&SurfaceLeaveCb;
    static IntPtr SurfacePreferredScaleEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, int, void>)&SurfacePreferredScaleCb;
    static IntPtr SurfacePreferredTransformEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, void>)&SurfacePreferredTransformCb;
    static IntPtr XdgSurfaceConfigureEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, void>)&XdgSurfaceConfigureCb;
    static IntPtr XdgToplevelConfigureEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, int, int, WlArray*, void>)&XdgToplevelConfigureCb;
    static IntPtr XdgToplevelCloseEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, void>)&XdgToplevelCloseCb;
    static IntPtr XdgToplevelConfigureBoundsEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, int, int, void>)&XdgToplevelConfigureBoundsCb;
    static IntPtr XdgToplevelWmCapabilitiesEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, WlArray*, void>)&XdgToplevelWmCapabilitiesCb;
    static IntPtr DecorationConfigureEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, void>)&DecorationConfigureCb;
    static IntPtr FractionalScalePreferredEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, void>)&FractionalScalePreferredCb;
    static IntPtr FrameCallbackDoneEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, void>)&FrameCallbackDoneCb;
    static IntPtr ActivationTokenDoneEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, byte*, void>)&ActivationTokenDoneCb;
#else
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void Ptr2Fn(IntPtr d, IntPtr a, IntPtr b);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void PtrIntFn(IntPtr d, IntPtr a, int b);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void PtrUintFn(IntPtr d, IntPtr a, uint b);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void PtrFn(IntPtr d, IntPtr a);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void ToplevelCfgFn(IntPtr d, IntPtr a, int w, int h, WlArray* s);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void Ptr2IntFn(IntPtr d, IntPtr a, int w, int h);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void PtrArrFn(IntPtr d, IntPtr a, WlArray* c);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void PtrStrFn(IntPtr d, IntPtr a, byte* s);

    static readonly Ptr2Fn s_surfEnter = SurfaceEnterImpl, s_surfLeave = SurfaceLeaveImpl;
    static readonly PtrIntFn s_surfScale = SurfacePreferredScaleImpl;
    static readonly PtrUintFn s_surfTx = SurfacePreferredTransformImpl, s_xdgCfg = XdgSurfaceConfigureImpl, s_decCfg = DecorationConfigureImpl, s_frac = FractionalScalePreferredImpl, s_frame = FrameCallbackDoneImpl;
    static readonly ToplevelCfgFn s_topCfg = XdgToplevelConfigureImpl;
    static readonly PtrFn s_topClose = XdgToplevelCloseImpl;
    static readonly Ptr2IntFn s_topBounds = XdgToplevelConfigureBoundsImpl;
    static readonly PtrArrFn s_topCaps = XdgToplevelWmCapabilitiesImpl;
    static readonly PtrStrFn s_actDone = ActivationTokenDoneImpl;

    static IntPtr SurfaceEnterEntry => Marshal.GetFunctionPointerForDelegate(s_surfEnter);
    static IntPtr SurfaceLeaveEntry => Marshal.GetFunctionPointerForDelegate(s_surfLeave);
    static IntPtr SurfacePreferredScaleEntry => Marshal.GetFunctionPointerForDelegate(s_surfScale);
    static IntPtr SurfacePreferredTransformEntry => Marshal.GetFunctionPointerForDelegate(s_surfTx);
    static IntPtr XdgSurfaceConfigureEntry => Marshal.GetFunctionPointerForDelegate(s_xdgCfg);
    static IntPtr XdgToplevelConfigureEntry => Marshal.GetFunctionPointerForDelegate(s_topCfg);
    static IntPtr XdgToplevelCloseEntry => Marshal.GetFunctionPointerForDelegate(s_topClose);
    static IntPtr XdgToplevelConfigureBoundsEntry => Marshal.GetFunctionPointerForDelegate(s_topBounds);
    static IntPtr XdgToplevelWmCapabilitiesEntry => Marshal.GetFunctionPointerForDelegate(s_topCaps);
    static IntPtr DecorationConfigureEntry => Marshal.GetFunctionPointerForDelegate(s_decCfg);
    static IntPtr FractionalScalePreferredEntry => Marshal.GetFunctionPointerForDelegate(s_frac);
    static IntPtr FrameCallbackDoneEntry => Marshal.GetFunctionPointerForDelegate(s_frame);
    static IntPtr ActivationTokenDoneEntry => Marshal.GetFunctionPointerForDelegate(s_actDone);
#endif
}
