using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Platform;
using AwAUI.Win32.Interop;

namespace AwAUI.Win32;

/// <summary>
/// Windows DirectManipulation 精密触控板宿主（纯手写 COM vtable，无反射、NativeAOT 友好）：
/// 在 <c>DM_POINTERHITTEST</c> 仅接管 <c>PT_TOUCHPAD</c>（不抢触摸屏与手写笔），通过
/// <c>IDirectManipulationUpdateManager::Update</c> 按帧推进，把变换矩阵经 <see cref="Win32DirectManipulationTracker"/>
/// 翻译为带 <see cref="ScrollPhase"/> / <see cref="RawPointerEvent.MomentumPhase"/> 的精确滚轮事件与原生 <see cref="RawGestureEvent"/>（捏合缩放）。
/// </summary>
internal sealed unsafe class Win32DirectManipulation : IDisposable
{
    static readonly Guid ClsidManager = new("54E211B6-3650-4F75-8334-FA359598E1C5");
    static readonly Guid IidManager = new("FBF5D3B4-70C7-4163-9322-5A6F660D6FBC");
    static readonly Guid IidUpdateManager = new("B0AE62FD-BE34-46E7-9CAA-D361FACBB9CC");
    static readonly Guid IidViewport = new("28B85A3D-60A0-48BD-9BA1-5CE8D9EA3A6D");
    static readonly Guid IidContent = new("B89962CB-3D89-442B-BB58-5098FA0F9F16");
    static readonly Guid IidViewportEventHandler = new("952121DA-D69F-45F9-B0F9-F23944321A6D");

    // DIRECTMANIPULATION_CONFIGURATION（与 Windows SDK directmanipulation.h 保持一致）
    const uint ConfigInteraction = 0x0001;
    const uint ConfigTranslationX = 0x0002;
    const uint ConfigTranslationY = 0x0004;
    const uint ConfigScaling = 0x0010;
    const uint ConfigTranslationInertia = 0x0020;
    const uint ConfigScalingInertia = 0x0080;
    // 不含 ConfigScalingInertia：Win32DirectManipulationTracker 的状态机按「捏合不启用惯性」实现——
    // 进入 Inertia 时结束 Pinch 并把 _mode 重置为 None，此时若缩放惯性带着平移分量继续上报，
    // OnContentUpdated 会在 _mode == None 且 _status == Inertia 下误判成 Scroll，派发幽灵滚轮惯性事件。
    const uint ConfigTouchpad = ConfigInteraction | ConfigTranslationX | ConfigTranslationY
        | ConfigScaling | ConfigTranslationInertia;

    // DIRECTMANIPULATION_VIEWPORT_OPTIONS
    const uint OptionManualUpdate = 0x0002;
    const uint OptionInput = 0x0004;
    const uint OptionDisablePixelSnapping = 0x0010;
    const uint OptionsTouchpad = OptionManualUpdate | OptionInput | OptionDisablePixelSnapping;

    // DIRECTMANIPULATION_INPUT_MODE
    const uint InputModeAutomatic = 0;

    // 虚拟无限内容区边界（物理像素）：正负两侧均有充足余量，避免滚动到原点被 DirectManipulation 钳制
    const int ContentExtent = 1_000_000;

    readonly Win32Window _window;
    readonly IntPtr _hwnd;
    readonly Win32DirectManipulationTracker _tracker = new();
    readonly ViewportEventHandler _handler;
    readonly Action<Win32DirectManipulationOutput> _emit;

    IntPtr _manager;
    IntPtr _updateManager;
    IntPtr _viewport;
    IntPtr _content;
    uint _handlerCookie;
    bool _pendingTransformReset;
    bool _disposed;
    Point _gesturePosition;

    Win32DirectManipulation(
        Win32Window window,
        IntPtr hwnd,
        IntPtr manager,
        IntPtr updateManager,
        IntPtr viewport,
        IntPtr content,
        ViewportEventHandler handler,
        uint handlerCookie)
    {
        _window = window;
        _hwnd = hwnd;
        _manager = manager;
        _updateManager = updateManager;
        _viewport = viewport;
        _content = content;
        _handler = handler;
        _handlerCookie = handlerCookie;
        _emit = DispatchOutput;
        _handler.Attach(this);
    }

    public bool NeedsUpdate => !_disposed && _tracker.NeedsUpdate;
    public bool IsActive => !_disposed && _tracker.IsActive;
    public bool HasScrollContact => !_disposed && _tracker.HasScrollContact;

    /// <summary>尝试为窗口初始化 DirectManipulation。COM 不可用或任意步骤失败时安静返回 null，退回 WM_POINTERWHEEL。</summary>
    public static Win32DirectManipulation? TryCreate(Win32Window window, IntPtr hwnd, int pixelWidth, int pixelHeight)
    {
        if (hwnd == IntPtr.Zero) return null;

        IntPtr manager = IntPtr.Zero;
        IntPtr updateManager = IntPtr.Zero;
        IntPtr viewport = IntPtr.Zero;
        IntPtr content = IntPtr.Zero;
        ViewportEventHandler? handler = null;
        uint cookie = 0;
        bool activated = false;

        try
        {
            var clsid = ClsidManager;
            var iidMgr = IidManager;
            if (Ole32.CoCreateInstance(ref clsid, IntPtr.Zero, Const.CLSCTX_INPROC_SERVER, ref iidMgr, out manager) < 0 || manager == IntPtr.Zero)
                return null;

            var iidUpd = IidUpdateManager;
            if (ComGetUpdateManager(manager, &iidUpd, &updateManager) < 0 || updateManager == IntPtr.Zero)
                goto Fail;

            var iidVp = IidViewport;
            if (ComCreateViewport(manager, IntPtr.Zero, hwnd, &iidVp, &viewport) < 0 || viewport == IntPtr.Zero)
                goto Fail;

            if (ComActivateConfiguration(viewport, ConfigTouchpad) < 0)
                goto Fail;

            // 部分旧版系统不支持 DISABLEPIXELSNAPPING，失败时退回 MANUALUPDATE | INPUT
            if (ComSetViewportOptions(viewport, OptionsTouchpad) < 0)
            {
                if (ComSetViewportOptions(viewport, OptionManualUpdate | OptionInput) < 0)
                    goto Fail;
            }

            _ = ComSetInputMode(viewport, InputModeAutomatic);

            handler = new ViewportEventHandler();
            if (ComAddEventHandler(viewport, hwnd, handler.InterfacePointer, &cookie) < 0)
                goto Fail;

            var iidContent = IidContent;
            if (ComGetPrimaryContent(viewport, &iidContent, &content) < 0 || content == IntPtr.Zero)
                goto Fail;

            ApplyViewportAndContentRects(viewport, content, pixelWidth, pixelHeight);
            ResetTransformCore(content);

            if (ComManagerActivate(manager, hwnd) < 0)
                goto Fail;
            activated = true;

            if (ComViewportEnable(viewport) < 0)
                goto Fail;

            _ = ComUpdate(updateManager, IntPtr.Zero);

            return new Win32DirectManipulation(window, hwnd, manager, updateManager, viewport, content, handler, cookie);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            // 非 Windows 或精简环境：静默退回普通滚轮路径
        }

    Fail:
        if (viewport != IntPtr.Zero)
        {
            if (cookie != 0) _ = ComRemoveEventHandler(viewport, cookie);
            _ = ComViewportAbandon(viewport);
        }
        if (activated && manager != IntPtr.Zero) _ = ComManagerDeactivate(manager, hwnd);
        ReleaseCom(ref content);
        ReleaseCom(ref viewport);
        ReleaseCom(ref updateManager);
        ReleaseCom(ref manager);
        handler?.Dispose();
        return null;
    }

    /// <summary>在 <c>DM_POINTERHITTEST</c> 中把 <c>PT_TOUCHPAD</c> 触点交给视口接管。</summary>
    public bool OnTouchpadHitTest(uint pointerId, Point cursorPositionDip)
    {
        if (_disposed || _viewport == IntPtr.Zero) return false;
        _gesturePosition = cursorPositionDip;
        if (ComSetContact(_viewport, pointerId) < 0) return false;
        // 立即唤醒帧时钟以按 VSync 推进 UpdateManager::Update
        _window.RequestFrame();
        return true;
    }

    /// <summary>窗口尺寸变化时更新视口边界。</summary>
    public void Resize(int pixelWidth, int pixelHeight)
    {
        if (_disposed || _viewport == IntPtr.Zero || _content == IntPtr.Zero) return;
        ApplyViewportAndContentRects(_viewport, _content, pixelWidth, pixelHeight);
    }

    /// <summary>每帧调用：驱动 DirectManipulation 输出当前帧的平移 / 惯性 / 缩放变换。</summary>
    public void Update()
    {
        if (_disposed || _updateManager == IntPtr.Zero) return;
        _ = ComUpdate(_updateManager, IntPtr.Zero);
        if (_pendingTransformReset && !_disposed && _content != IntPtr.Zero)
        {
            _pendingTransformReset = false;
            ResetTransformCore(_content);
        }
    }

    /// <summary>窗口失焦时重置跟踪状态，避免残留未结束的相位。</summary>
    public void OnFocusLost()
    {
        if (_disposed) return;
        if (_viewport != IntPtr.Zero && _tracker.IsActive)
            _ = ComViewportStop(_viewport);
        _tracker.Reset();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _tracker.Reset();
        if (_viewport != IntPtr.Zero)
        {
            if (_handlerCookie != 0) { _ = ComRemoveEventHandler(_viewport, _handlerCookie); _handlerCookie = 0; }
            _ = ComViewportDisable(_viewport);
            _ = ComViewportAbandon(_viewport);
        }
        if (_manager != IntPtr.Zero)
            _ = ComManagerDeactivate(_manager, _hwnd);
        ReleaseCom(ref _content);
        ReleaseCom(ref _viewport);
        ReleaseCom(ref _updateManager);
        ReleaseCom(ref _manager);
        _handler.Dispose();
    }

    void OnViewportStatusChanged(int current, int previous)
    {
        if (_disposed) return;
        var pos = _window.CurrentCursorPositionOrFallback(_gesturePosition);
        _gesturePosition = pos;
        bool needReset = _tracker.OnStatusChanged(
            (Win32DirectManipulationStatus)current,
            (Win32DirectManipulationStatus)previous,
            pos,
            _window.CurrentButtons,
            KeyMap.Modifiers(),
            _window.ElapsedTime,
            _emit);
        if (needReset) _pendingTransformReset = true;
        if (_tracker.NeedsUpdate) _window.RequestFrame();
    }

    void OnContentUpdated(IntPtr content)
    {
        if (_disposed || content == IntPtr.Zero) return;
        float* matrix = stackalloc float[6];
        if (ComGetContentTransform(content, matrix, 6) < 0) return;

        var pos = _window.CurrentCursorPositionOrFallback(_gesturePosition);
        _gesturePosition = pos;
        // 2D 仿射变换矩阵布局：[m11(scaleX), m12, m21, m22(scaleY), m31(tx), m32(ty)]
        _tracker.OnContentUpdated(
            matrix[0], matrix[4], matrix[5],
            _window.RenderScale,
            pos,
            _window.CurrentButtons,
            KeyMap.Modifiers(),
            _window.ElapsedTime,
            _emit);
    }

    void DispatchOutput(Win32DirectManipulationOutput output)
    {
        if (output.IsGesture)
            _window.DispatchDirectManipulationGesture(output.GestureEvent);
        else
            _window.DispatchDirectManipulationWheel(output.PointerEvent);
    }

    static void ApplyViewportAndContentRects(IntPtr viewport, IntPtr content, int pixelWidth, int pixelHeight)
    {
        var vpRect = new RECT { Left = 0, Top = 0, Right = Math.Max(1, pixelWidth), Bottom = Math.Max(1, pixelHeight) };
        _ = ComSetViewportRect(viewport, &vpRect);
        var contentRect = new RECT
        {
            Left = -ContentExtent,
            Top = -ContentExtent,
            Right = ContentExtent,
            Bottom = ContentExtent,
        };
        _ = ComSetContentRect(content, &contentRect);
    }

    static void ResetTransformCore(IntPtr content)
    {
        float* identity = stackalloc float[6];
        identity[0] = 1f; identity[1] = 0f;
        identity[2] = 0f; identity[3] = 1f;
        identity[4] = 0f; identity[5] = 0f;
        _ = ComSyncContentTransform(content, identity, 6);
    }

    // ---------------------------------------------------------------- 手写 COM vtable 调用封装

    static IntPtr Slot(IntPtr obj, int index) => ((IntPtr*)*(IntPtr*)obj)[index];

    static void ReleaseCom(ref IntPtr obj)
    {
        if (obj == IntPtr.Zero) return;
        var release = (delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(obj, 2);
        release(obj);
        obj = IntPtr.Zero;
    }

    // IDirectManipulationManager
    static int ComManagerActivate(IntPtr mgr, IntPtr hwnd) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Slot(mgr, 3))(mgr, hwnd);

    static int ComManagerDeactivate(IntPtr mgr, IntPtr hwnd) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Slot(mgr, 4))(mgr, hwnd);

    static int ComGetUpdateManager(IntPtr mgr, Guid* riid, IntPtr* obj) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Slot(mgr, 7))(mgr, riid, obj);

    static int ComCreateViewport(IntPtr mgr, IntPtr frameInfo, IntPtr hwnd, Guid* riid, IntPtr* obj) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, Guid*, IntPtr*, int>)Slot(mgr, 8))(mgr, frameInfo, hwnd, riid, obj);

    // IDirectManipulationUpdateManager
    static int ComUpdate(IntPtr upd, IntPtr frameInfo) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Slot(upd, 5))(upd, frameInfo);

    // IDirectManipulationViewport
    static int ComViewportEnable(IntPtr vp) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(vp, 3))(vp);

    static int ComViewportDisable(IntPtr vp) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(vp, 4))(vp);

    static int ComSetContact(IntPtr vp, uint pointerId) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Slot(vp, 5))(vp, pointerId);

    static int ComSetViewportRect(IntPtr vp, RECT* rect) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, RECT*, int>)Slot(vp, 12))(vp, rect);

    static int ComGetPrimaryContent(IntPtr vp, Guid* riid, IntPtr* obj) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Slot(vp, 16))(vp, riid, obj);

    static int ComSetViewportOptions(IntPtr vp, uint options) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Slot(vp, 19))(vp, options);

    static int ComActivateConfiguration(IntPtr vp, uint config) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Slot(vp, 22))(vp, config);

    static int ComAddEventHandler(IntPtr vp, IntPtr hwnd, IntPtr handler, uint* cookie) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint*, int>)Slot(vp, 25))(vp, hwnd, handler, cookie);

    static int ComRemoveEventHandler(IntPtr vp, uint cookie) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Slot(vp, 26))(vp, cookie);

    static int ComSetInputMode(IntPtr vp, uint mode) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Slot(vp, 27))(vp, mode);

    static int ComViewportStop(IntPtr vp) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(vp, 29))(vp);

    static int ComViewportAbandon(IntPtr vp) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(vp, 30))(vp);

    // IDirectManipulationContent
    static int ComSetContentRect(IntPtr content, RECT* rect) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, RECT*, int>)Slot(content, 4))(content, rect);

    static int ComGetContentTransform(IntPtr content, float* matrix, uint count) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, float*, uint, int>)Slot(content, 9))(content, matrix, count);

    static int ComSyncContentTransform(IntPtr content, float* matrix, uint count) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, float*, uint, int>)Slot(content, 10))(content, matrix, count);

    // ---------------------------------------------------------------- IDirectManipulationViewportEventHandler COM 回调对象

    sealed class ViewportEventHandler : Win32ComObject, IDisposable
    {
        static readonly IntPtr s_vtable = BuildVtable(
            (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)&QueryInterfaceEntry,
            (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&AddRefEntry,
            (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&ReleaseEntry,
            (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, int, int>)&OnViewportStatusChangedEntry,
            (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)&OnViewportUpdatedEntry,
            (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, int>)&OnContentUpdatedEntry);

        Win32DirectManipulation? _owner;

        internal void Attach(Win32DirectManipulation owner) => _owner = owner;

        protected override Guid InterfaceId => IidViewportEventHandler;
        protected override IntPtr Vtable => s_vtable;

        public void Dispose()
        {
            _owner = null;
            DisposeCom();
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static int QueryInterfaceEntry(IntPtr self, Guid* iid, IntPtr* ppv)
        {
            if (iid == null || ppv == null) return Win32OleConstants.E_FAIL;
            Guid g = *iid;
            int hr = QueryInterfaceCallback(self, ref g, out IntPtr ptr);
            *ppv = ptr;
            return hr;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static uint AddRefEntry(IntPtr self) => AddRefCallback(self);

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static uint ReleaseEntry(IntPtr self) => ReleaseCallback(self);

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static int OnViewportStatusChangedEntry(IntPtr self, IntPtr viewport, int current, int previous)
        {
            _ = viewport;
            try
            {
                FromPointer<ViewportEventHandler>(self)._owner?.OnViewportStatusChanged(current, previous);
                return Win32OleConstants.S_OK;
            }
            catch { return Win32OleConstants.S_OK; }
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static int OnViewportUpdatedEntry(IntPtr self, IntPtr viewport)
        {
            _ = self; _ = viewport;
            return Win32OleConstants.S_OK;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static int OnContentUpdatedEntry(IntPtr self, IntPtr viewport, IntPtr content)
        {
            _ = viewport;
            try
            {
                FromPointer<ViewportEventHandler>(self)._owner?.OnContentUpdated(content);
                return Win32OleConstants.S_OK;
            }
            catch { return Win32OleConstants.S_OK; }
        }
    }
}
