using System;
using AwAUI.Css;
using AwAUI.Graphics;
using AwAUI.Platform;

namespace AwAUI.UI;

/// <summary>
/// 通用原生子视图承载节点（标签 <c>native-view-host</c>，design/31 §2.2）：
/// 参与标准 CSS 布局、裁剪计算与焦点管理，并在每帧布局后将有效几何通过
/// <see cref="NativeViewHostManager"/> 批量同步到平台原生子视图槽位。
/// 本类型不含任何 WebView 概念，可供 WebView、视频、地图等原生嵌入共用。
/// </summary>
public sealed class NativeViewHost : ElementNode
{
    public NativeViewHost() { }

    public NativeViewHost(NativeViewHandle handle) => Handle = handle;

    /// <summary>要挂接的平台原生子视图句柄；为空时不挂接原生槽位。</summary>
    public NativeViewHandle Handle { get; set; }

    /// <summary>CSS 未指定宽度时的固有宽度（逻辑像素）。</summary>
    public float? Width { get; set; }

    /// <summary>CSS 未指定高度时的固有高度（逻辑像素）。</summary>
    public float? Height { get; set; }

    /// <summary>
    /// 冻结快照位图（Airspace 弹窗兜底）：非 null 时自动隐藏原生子视图，改为在内容盒内绘制该位图并遵循 <c>border-radius</c>。
    /// </summary>
    public Bitmap? Snapshot { get; set; }

    /// <summary>显式抑制原生子视图显示（不销毁槽位，仅同步 <see cref="NativeViewLayout.IsVisible"/> 为 false）。</summary>
    public bool SuppressNativeView { get; set; }

    /// <summary>宿主元素挂接到 <see cref="UIHost"/> 或从宿主摘除时的回调（供上层封装控件获取窗口宿主）。</summary>
    public Action<NativeViewHostElement, UIHost?>? OnHostChanged { get; set; }

    /// <summary>当更高层 <see cref="OverlayRoot"/> 浮层/模态框遮挡或解除遮挡本原生视图区域时的回调（用于 Airspace 自动快照兜底）。</summary>
    public Action<NativeViewHostElement, bool>? OnOverlayOcclusionChanged { get; set; }

    protected internal override Element CreateElement() => new NativeViewHostElement();

    protected internal override void Diff(ElementNode? oldNode, Element element)
    {
        base.Diff(oldNode, element);
        var old = (NativeViewHost?)oldNode;
        var e = (NativeViewHostElement)element;
        if (old is null || old.Width != Width || old.Height != Height) e.SetNaturalSize(Width ?? 0, Height ?? 0);
        if (old is null || !ReferenceEquals(old.OnHostChanged, OnHostChanged)) e.SetHostChangedCallback(OnHostChanged);
        if (old is null || !ReferenceEquals(old.OnOverlayOcclusionChanged, OnOverlayOcclusionChanged)) e.SetOverlayOcclusionCallback(OnOverlayOcclusionChanged);
        if (old is null || old.Handle != Handle) e.SetHandle(Handle);
        if (old is null || !ReferenceEquals(old.Snapshot, Snapshot)) e.SetSnapshot(Snapshot);
        if (old is null || old.SuppressNativeView != SuppressNativeView) e.SetSuppressNativeView(SuppressNativeView);
    }
}

/// <summary>
/// <see cref="NativeViewHost"/> 背后的保留元素（替换元素叶子，默认可聚焦）。
/// 管理与 <see cref="NativeViewSlot"/> 的绑定、焦点/IME 互斥、以及冻结快照绘制。
/// </summary>
public sealed class NativeViewHostElement : ReplacedElement, INativeViewSlotEvents
{
    readonly NativeViewContent _content = new();
    NativeViewHandle _handle;
    NativeViewSlot? _slot;
    NativeViewLayout _lastLayout;
    bool _hasSubmittedLayout;
    bool _suppressNativeView;
    bool _autoSuppressed;
    bool _isOccludedByOverlay;
    bool _inNativeFocus;
    bool _inNativeBlur;
    Action<NativeViewHostElement, UIHost?>? _onHostChanged;
    Action<NativeViewHostElement, bool>? _onOverlayOcclusionChanged;

    public NativeViewHostElement() : base("native-view-host") => _content.Owner = this;

    public override bool IsFocusableByDefault => true;

    /// <summary>当前绑定的原生子视图句柄。</summary>
    public NativeViewHandle Handle => _handle;

    /// <summary>当前挂接的平台槽位；尚未挂接或平台不支持原生承载时为 null。</summary>
    public NativeViewSlot? AttachedSlot => _slot;

    /// <summary>当前用于 Airspace 兜底的冻结快照；null 表示原生覆盖层处于活跃状态。</summary>
    public Bitmap? Snapshot => _content.Snapshot;

    /// <summary>是否显式抑制原生子视图显示。</summary>
    public bool SuppressNativeView => _suppressNativeView;

    /// <summary>是否因自动 Airspace 遮挡策略而临时隐藏原生子视图（独立于 <see cref="SuppressNativeView"/>）。</summary>
    public bool AutoSuppressed => _autoSuppressed;

    /// <summary>当前是否被更高层的 <see cref="OverlayRoot"/> 覆盖层（模态对话框/浮层/弹出菜单等）几何遮挡。</summary>
    public bool IsOccludedByOverlay => _isOccludedByOverlay;

    /// <summary>最近一次提交给平台槽位的布局快照；尚未提交过时为 null。</summary>
    public NativeViewLayout? LastSubmittedLayout => _hasSubmittedLayout ? _lastLayout : null;

    /// <summary>元素挂接到 <see cref="UIHost"/> 或从其摘离时触发。</summary>
    public event Action<NativeViewHostElement, UIHost?>? HostChanged;

    /// <summary>更高层覆盖层遮挡状态变化时触发（<c>true</c> 表示被遮挡，<c>false</c> 表示解除遮挡）。</summary>
    public event Action<NativeViewHostElement, bool>? OverlayOcclusionChanged;

    internal void SetHostChangedCallback(Action<NativeViewHostElement, UIHost?>? callback)
    {
        if (ReferenceEquals(_onHostChanged, callback)) return;
        bool wasNull = _onHostChanged is null;
        _onHostChanged = callback;
        if (wasNull && callback is not null && Root is { Host: { } host }) callback(this, host);
    }

    internal void SetOverlayOcclusionCallback(Action<NativeViewHostElement, bool>? callback)
    {
        if (ReferenceEquals(_onOverlayOcclusionChanged, callback)) return;
        bool wasNull = _onOverlayOcclusionChanged is null;
        _onOverlayOcclusionChanged = callback;
        if (wasNull && callback is not null && _isOccludedByOverlay) callback(this, true);
    }

    internal void SetNaturalSize(float width, float height)
    {
        var size = new Size(Clean(width), Clean(height));
        if (_content.Size.Equals(size)) return;
        _content.Size = size;
        PropertyChanged("size", ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
    }

    static float Clean(float value) =>
        value > 0 && !float.IsNaN(value) && !float.IsInfinity(value) ? Math.Min(value, 1e7f) : 0;

    /// <summary>更新原生子视图句柄；句柄变化时会摘除旧槽位并在已挂载时立即挂接新槽位。</summary>
    public void SetHandle(NativeViewHandle handle)
    {
        if (_handle == handle) return;
        _handle = handle;
        ReattachSlot();
    }

    /// <summary>设置或清除冻结快照位图。</summary>
    public void SetSnapshot(Bitmap? snapshot)
    {
        if (ReferenceEquals(_content.Snapshot, snapshot)) return;
        _content.Snapshot = snapshot;
        PropertyChanged("snapshot", ElementDirtyFlags.Paint);
        Root?.RequestFrame();
    }

    /// <summary>设置是否显式抑制原生子视图可见性。</summary>
    public void SetSuppressNativeView(bool suppress)
    {
        if (_suppressNativeView == suppress) return;
        _suppressNativeView = suppress;
        Root?.RequestFrame();
    }

    /// <summary>设置自动 Airspace 抑制标记（由上层封装控件在无快照可用时隐藏原生子视图）。</summary>
    public void SetAutoSuppressed(bool suppressed)
    {
        if (_autoSuppressed == suppressed) return;
        _autoSuppressed = suppressed;
        Root?.RequestFrame();
    }

    internal void SetOverlayOccluded(bool occluded)
    {
        if (_isOccludedByOverlay == occluded) return;
        _isOccludedByOverlay = occluded;
        _onOverlayOcclusionChanged?.Invoke(this, occluded);
        OverlayOcclusionChanged?.Invoke(this, occluded);
    }

    internal override void OnRootChanged(UIRoot? oldRoot, UIRoot? newRoot)
    {
        if (oldRoot is not null)
        {
            oldRoot.UnregisterNativeViewHost(this);
            SetOverlayOccluded(false);
            DetachSlot();
            if (oldRoot.Host is not null) NotifyHostChanged(null);
        }

        if (newRoot is not null)
        {
            newRoot.RegisterNativeViewHost(this);
            ReattachSlot();
            if (newRoot.Host is { } host) NotifyHostChanged(host);
            newRoot.RequestFrame();
        }
    }

    internal override void ReleaseContent()
    {
        DetachSlot();
    }

    internal void ReattachSlot()
    {
        DetachSlot();
        if (_handle.IsEmpty) return;
        var manager = Root?.Host?.Window.GetFeature<NativeViewHostManager>();
        if (manager is null) return;
        var slot = manager.Attach(_handle);
        slot.Events = this;
        _slot = slot;
        _hasSubmittedLayout = false;
        if (Root is { FocusManager.FocusedElement: var focused } && ReferenceEquals(focused, this)
            && !_suppressNativeView && !_autoSuppressed && _content.Snapshot is null)
        {
            slot.Focus();
        }
        Root?.RequestFrame();
    }

    internal void DetachSlot()
    {
        var slot = _slot;
        if (slot is null) return;
        _slot = null;
        _hasSubmittedLayout = false;
        slot.Events = null;
        slot.Dispose();
    }

    internal bool TryPrepareLayoutUpdate(in NativeViewLayout next)
    {
        if (_slot is null) return false;
        if (_hasSubmittedLayout && _lastLayout.Equals(next)) return false;
        _lastLayout = next;
        _hasSubmittedLayout = true;
        return true;
    }

    internal void CommitPreparedLayout()
    {
        _slot?.UpdateLayout(in _lastLayout);
    }

    internal void OnElementFocused()
    {
        if (_inNativeFocus) return;
        if (_suppressNativeView || _autoSuppressed || _content.Snapshot is not null) return;
        _slot?.Focus();
    }

    internal void OnElementBlurred()
    {
        if (_inNativeBlur) return;
        _slot?.Blur();
    }

    void INativeViewSlotEvents.OnNativeFocused()
    {
        var root = Root;
        if (root is null) return;
        _inNativeFocus = true;
        try
        {
            root.FocusManager.Focus(this, FocusOrigin.Pointer);
        }
        finally
        {
            _inNativeFocus = false;
        }
    }

    void INativeViewSlotEvents.OnNativeBlurred()
    {
        var root = Root;
        if (root is null || !ReferenceEquals(root.FocusManager.FocusedElement, this)) return;
        _inNativeBlur = true;
        try
        {
            root.FocusManager.ClearFocus();
        }
        finally
        {
            _inNativeBlur = false;
        }
    }

    bool INativeViewSlotEvents.OnNativeKey(in RawKeyEvent e) =>
        Root?.Input.DispatchNativeKey(this, e) == true;

    void INativeViewSlotEvents.OnNativeFocusExitRequested(bool forward)
    {
        Root?.FocusManager.MoveFocus(forward);
    }

    void NotifyHostChanged(UIHost? host)
    {
        _onHostChanged?.Invoke(this, host);
        HostChanged?.Invoke(this, host);
    }

    internal override ReplacedContent? GetContent(RenderPipeline pipeline) => _content;

    sealed class NativeViewContent : ReplacedContent
    {
        public NativeViewHostElement? Owner;
        public Bitmap? Snapshot;
        public Size Size;

        public override Size NaturalSize => Size;

        public override void Paint(DrawingContext dc, Rect contentBox, ComputedStyle style, float scale)
        {
            var snapshot = Snapshot;
            if (snapshot is null || contentBox.Width <= 0 || contentBox.Height <= 0) return;
            bool clipped = BeginContentClip(dc, contentBox, style, Owner, needRect: true);
            try
            {
                dc.DrawImage(snapshot, contentBox);
            }
            finally
            {
                if (clipped) dc.Restore();
            }
        }
    }
}
