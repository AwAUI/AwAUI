using System;
using System.Collections.Generic;
using System.Runtime.InteropServices.JavaScript;
using AwAUI.Browser.Interop;
using AwAUI.Platform;

namespace AwAUI.Browser;

/// <summary>
/// Web 平台的窗口级原生子视图宿主管理器（design/31 §2.1）：canvas 之上叠一层绝对定位的覆盖容器，
/// 每个「原生子视图」是一个真实 DOM 元素（<c>AwAUI.WebView.Browser</c> 的 iframe、<c>AwAUI.Media.Browser</c> 的 video），
/// 包在独立的 <c>overflow: hidden</c> 裁剪容器中并按 <see cref="NativeViewLayout"/> 同步位置、裁剪、圆角、层叠与可见性。
/// <para>
/// <see cref="NativeViewHandle.Handle"/> 是 JS 端共享表 <c>globalThis.__awauiNativeViews</c>（编号 → HTMLElement）中的编号，
/// 由创建元素的包登记；本管理器只负责摆放，不创建也不销毁元素。槽位释放时只隐藏容器、不把元素移出文档，
/// 因而 KeepAlive 复挂不会重新加载 iframe / 中断播放。
/// </para>
/// </summary>
internal sealed class BrowserNativeViewHostManager : NativeViewHostManager
{
    readonly BrowserWindow _window;
    readonly Dictionary<int, BrowserNativeViewSlot> _slots = new();
    bool _inTransaction;

    internal BrowserNativeViewHostManager(BrowserWindow window) => _window = window;

    internal BrowserWindow Window => _window;

    public override NativeViewSlot Attach(NativeViewHandle handle)
    {
        int viewId = NativeViewOverlayGeometry.ViewIdOf(handle);
        int slotId = 0;
        if (viewId > 0 && _window.CanvasHandle != 0)
        {
            try
            {
                slotId = BrowserNativeViewInterop.Attach(_window.Handle, viewId);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // JS 胶水不可用（例如旧版本静态资产）：返回惰性槽位，原生视图不显示但不影响框架其余部分
                slotId = 0;
            }
        }
        var slot = new BrowserNativeViewSlot(this, handle, slotId);
        if (slotId != 0) _slots[slotId] = slot;
        return slot;
    }

    public override void BeginLayoutTransaction() => _inTransaction = true;

    /// <summary>事务结束时把覆盖层重新对齐到 canvas（页面布局可能在两帧之间移动了 canvas）。</summary>
    public override void EndLayoutTransaction()
    {
        if (!_inTransaction) return;
        _inTransaction = false;
        if (_window.CanvasHandle == 0) return;
        try { BrowserNativeViewInterop.Sync(_window.Handle); }
        catch (Exception e) when (e is not OutOfMemoryException) { }
    }

    internal void Remove(BrowserNativeViewSlot slot)
    {
        if (slot.SlotId != 0 && _slots.TryGetValue(slot.SlotId, out var current) && ReferenceEquals(current, slot))
            _slots.Remove(slot.SlotId);
    }

    /// <summary>JS 报告槽位容器内的焦点进出（用户点进 iframe / 控件，或焦点离开）。</summary>
    internal void HandleFocus(int slotId, bool focused)
    {
        if (!_slots.TryGetValue(slotId, out var slot)) return;
        if (focused) slot.Events?.OnNativeFocused();
        else slot.Events?.OnNativeBlurred();
    }
}

internal sealed class BrowserNativeViewSlot : NativeViewSlot
{
    readonly BrowserNativeViewHostManager _owner;
    NativeViewOverlayGeometry.Frame _last;
    bool _hasLast;
    bool _disposed;

    internal BrowserNativeViewSlot(BrowserNativeViewHostManager owner, NativeViewHandle handle, int slotId)
    {
        _owner = owner;
        Handle = handle;
        SlotId = slotId;
    }

    public override NativeViewHandle Handle { get; }

    /// <summary>JS 端槽位编号；0 表示元素不存在或 JS 胶水不可用（惰性槽位）。</summary>
    internal int SlotId { get; }

    public override void UpdateLayout(in NativeViewLayout layout)
    {
        if (_disposed || SlotId == 0) return;
        var f = NativeViewOverlayGeometry.Compute(in layout);
        if (_hasLast && _last.Equals(f)) return;
        _last = f;
        _hasLast = true;
        var r = f.Radius;
        BrowserNativeViewInterop.Layout(SlotId, f.IsVisible,
            f.ClipX, f.ClipY, f.ClipWidth, f.ClipHeight,
            f.ChildX, f.ChildY, f.ChildWidth, f.ChildHeight,
            r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft, f.ZOrder);
    }

    public override void Focus()
    {
        if (_disposed || SlotId == 0) return;
        BrowserNativeViewInterop.Focus(SlotId);
    }

    public override void Blur()
    {
        if (_disposed || SlotId == 0) return;
        // 元素内的焦点移走后交还给窗口的代理文本框（键盘与输入法事件从它进入框架）
        if (BrowserNativeViewInterop.Blur(SlotId) && _owner.Window.CanvasHandle != 0)
            _owner.Window.Focus();
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Events = null;
        _owner.Remove(this);
        if (SlotId == 0) return;
        try { BrowserNativeViewInterop.Detach(SlotId); }
        catch (Exception e) when (e is not OutOfMemoryException) { }
    }
}

/// <summary>
/// C# → JS：awaui-browser.js 中的原生子视图覆盖层函数。与 <see cref="BrowserTextInputHints"/> 一样独立于
/// <see cref="BrowserInterop"/>，使只替换 BrowserInterop.cs 的宿主（NetWasm 适配层）无需同步修改即可编译。
/// </summary>
internal static partial class BrowserNativeViewInterop
{
    /// <summary>把编号为 <paramref name="viewId"/> 的 DOM 元素放进窗口覆盖层；返回槽位编号，元素或窗口不存在时返回 0。</summary>
    [JSImport("nativeViewAttach", BrowserInterop.ModuleName)]
    internal static partial int Attach(int windowHandle, int viewId);

    /// <summary>应用 <see cref="NativeViewOverlayGeometry.Frame"/>（CSS 像素）。</summary>
    [JSImport("nativeViewLayout", BrowserInterop.ModuleName)]
    internal static partial void Layout(int slotId, bool visible,
        double clipX, double clipY, double clipWidth, double clipHeight,
        double childX, double childY, double childWidth, double childHeight,
        double radiusTopLeft, double radiusTopRight, double radiusBottomRight, double radiusBottomLeft, int zOrder);

    [JSImport("nativeViewFocus", BrowserInterop.ModuleName)]
    internal static partial void Focus(int slotId);

    /// <summary>若焦点在槽位元素内则移走它；返回之前是否持有焦点。</summary>
    [JSImport("nativeViewBlur", BrowserInterop.ModuleName)]
    internal static partial bool Blur(int slotId);

    /// <summary>释放槽位：隐藏容器但保留元素在文档中（元素由创建它的包销毁）。</summary>
    [JSImport("nativeViewDetach", BrowserInterop.ModuleName)]
    internal static partial void Detach(int slotId);

    /// <summary>把窗口覆盖层重新对齐到 canvas 的当前位置。</summary>
    [JSImport("nativeViewSync", BrowserInterop.ModuleName)]
    internal static partial void Sync(int windowHandle);
}
