using System;

namespace AwAUI.Platform;

/// <summary>
/// 平台原生子视图的不透明描述符（design/31 §2.1）：
/// Win32 为 <c>HWND</c>、macOS 为 <c>NSView*</c>、iOS 为 <c>UIView*</c>、
/// Linux 为 <c>GtkWidget*</c> 或 X11 <c>Window</c>、Android 为 <c>View</c> 句柄，
/// 鸿蒙可通过 <see cref="Tag"/>（<c>webTag</c>）按名关联原生组件。
/// </summary>
public readonly struct NativeViewHandle : IEquatable<NativeViewHandle>
{
    public NativeViewHandle(IntPtr handle, string? tag = null)
    {
        Handle = handle;
        Tag = tag;
    }

    public IntPtr Handle { get; }
    public string? Tag { get; }

    public static NativeViewHandle Empty => default;

    public bool IsEmpty => Handle == IntPtr.Zero && string.IsNullOrEmpty(Tag);

    public bool Equals(NativeViewHandle other) =>
        Handle == other.Handle && string.Equals(Tag, other.Tag, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is NativeViewHandle other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            return (Handle.GetHashCode() * 397) ^ (Tag is null ? 0 : StringComparer.Ordinal.GetHashCode(Tag));
        }
    }

    public static bool operator ==(NativeViewHandle left, NativeViewHandle right) => left.Equals(right);
    public static bool operator !=(NativeViewHandle left, NativeViewHandle right) => !left.Equals(right);

    public override string ToString() =>
        string.IsNullOrEmpty(Tag) ? $"0x{Handle.ToInt64():X}" : $"{Tag}(0x{Handle.ToInt64():X})";
}

/// <summary>原生子视图的四角圆角半径提示（逻辑像素）。</summary>
public readonly struct NativeViewCornerRadius : IEquatable<NativeViewCornerRadius>
{
    public NativeViewCornerRadius(float uniform) : this(uniform, uniform, uniform, uniform)
    {
    }

    public NativeViewCornerRadius(float topLeft, float topRight, float bottomRight, float bottomLeft)
    {
        TopLeft = Sanitize(topLeft);
        TopRight = Sanitize(topRight);
        BottomRight = Sanitize(bottomRight);
        BottomLeft = Sanitize(bottomLeft);
    }

    static float Sanitize(float v) => v > 0 && !float.IsNaN(v) && !float.IsInfinity(v) ? v : 0f;

    public float TopLeft { get; }
    public float TopRight { get; }
    public float BottomRight { get; }
    public float BottomLeft { get; }

    public static NativeViewCornerRadius Zero => default;

    public bool IsZero => TopLeft == 0f && TopRight == 0f && BottomRight == 0f && BottomLeft == 0f;

    public bool Equals(NativeViewCornerRadius other) =>
        TopLeft.Equals(other.TopLeft)
        && TopRight.Equals(other.TopRight)
        && BottomRight.Equals(other.BottomRight)
        && BottomLeft.Equals(other.BottomLeft);

    public override bool Equals(object? obj) => obj is NativeViewCornerRadius other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = TopLeft.GetHashCode();
            hash = (hash * 397) ^ TopRight.GetHashCode();
            hash = (hash * 397) ^ BottomRight.GetHashCode();
            hash = (hash * 397) ^ BottomLeft.GetHashCode();
            return hash;
        }
    }

    public static bool operator ==(NativeViewCornerRadius left, NativeViewCornerRadius right) => left.Equals(right);
    public static bool operator !=(NativeViewCornerRadius left, NativeViewCornerRadius right) => !left.Equals(right);

    public override string ToString() => $"({TopLeft}, {TopRight}, {BottomRight}, {BottomLeft})";
}

/// <summary>单帧原生子视图的几何、裁剪与可见性快照（均相对于窗口客户区左上角，逻辑像素）。</summary>
public readonly struct NativeViewLayout : IEquatable<NativeViewLayout>
{
    public NativeViewLayout(
        Rect bounds,
        Rect clipRect,
        NativeViewCornerRadius clipRadius,
        int zOrder,
        bool isVisible,
        double renderScale)
    {
        Bounds = bounds;
        ClipRect = clipRect;
        ClipRadius = clipRadius;
        ZOrder = zOrder;
        IsVisible = isVisible;
        RenderScale = renderScale;
    }

    /// <summary>原生子视图的内容区域矩形（窗口客户区逻辑坐标）。</summary>
    public Rect Bounds { get; }

    /// <summary>所有祖先 <c>overflow</c> 裁剪与视口求交后的有效可见裁剪框（窗口客户区逻辑坐标）。</summary>
    public Rect ClipRect { get; }

    /// <summary>圆角裁剪提示；支持圆角裁剪的平台尽力应用。</summary>
    public NativeViewCornerRadius ClipRadius { get; }

    /// <summary>同一窗口内多个原生子视图的叠放顺序（值越大越靠上）。</summary>
    public int ZOrder { get; }

    /// <summary>综合可见性（<c>display: none</c>、<c>visibility: hidden</c>、裁剪为空或已冻结为快照时为 false）。</summary>
    public bool IsVisible { get; }

    /// <summary>窗口当前 DPI 缩放。</summary>
    public double RenderScale { get; }

    public bool Equals(NativeViewLayout other) =>
        Bounds.Equals(other.Bounds)
        && ClipRect.Equals(other.ClipRect)
        && ClipRadius.Equals(other.ClipRadius)
        && ZOrder == other.ZOrder
        && IsVisible == other.IsVisible
        && RenderScale.Equals(other.RenderScale);

    public override bool Equals(object? obj) => obj is NativeViewLayout other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = Bounds.GetHashCode();
            hash = (hash * 397) ^ ClipRect.GetHashCode();
            hash = (hash * 397) ^ ClipRadius.GetHashCode();
            hash = (hash * 397) ^ ZOrder;
            hash = (hash * 397) ^ (IsVisible ? 1 : 0);
            hash = (hash * 397) ^ RenderScale.GetHashCode();
            return hash;
        }
    }

    public static bool operator ==(NativeViewLayout left, NativeViewLayout right) => left.Equals(right);
    public static bool operator !=(NativeViewLayout left, NativeViewLayout right) => !left.Equals(right);
}

/// <summary>
/// 原生子视图 → 框架的回调契约（design/31 §2.1）。仅由框架实现、平台后端在主线程调用。
/// </summary>
public interface INativeViewSlotEvents
{
    /// <summary>原生子视图获得了平台焦点（例如用户点击了 WebView 内部）。</summary>
    void OnNativeFocused();

    /// <summary>原生子视图失去了平台焦点。</summary>
    void OnNativeBlurred();

    /// <summary>原生子视图内按 Tab / Shift+Tab 移出焦点链，请求将焦点交还给 AwAUI 焦点管理器。</summary>
    void OnNativeFocusExitRequested(bool forward);

    /// <summary>在转发原生子视图的快捷键之前派发给宿主。返回 true 表示宿主已阻止默认动作。</summary>
    bool OnNativeKey(in RawKeyEvent e) => false;
}

/// <summary>挂接到平台窗口中的单个原生子视图槽位。</summary>
public abstract class NativeViewSlot : IDisposable
{
    /// <summary>平台 → 框架的焦点与交互回调。</summary>
    public INativeViewSlotEvents? Events { get; set; }

    /// <summary>关联的原生子视图句柄。</summary>
    public abstract NativeViewHandle Handle { get; }

    /// <summary>更新原生子视图的边界、裁剪、圆角、层叠序与可见性（在事务内由框架调用）。</summary>
    public abstract void UpdateLayout(in NativeViewLayout layout);

    /// <summary>请求原生子视图获得平台焦点。</summary>
    public abstract void Focus();

    /// <summary>请求原生子视图放弃平台焦点并将焦点交还给宿主窗口。</summary>
    public abstract void Blur();

    /// <summary>将原生子视图从宿主窗口摘除并释放槽位资源。</summary>
    public abstract void Dispose();
}

/// <summary>
/// 窗口级原生子视图宿主管理器（design/31 §2.1）。经 <see cref="WindowImpl.GetFeature{T}"/> 查询；
/// 不支持原生嵌入的平台返回 null。底座本身不包含任何 WebView 或具体业务控件概念。
/// </summary>
public abstract class NativeViewHostManager
{
    /// <summary>将原生子视图挂接到当前窗口的原生覆盖层中。</summary>
    public abstract NativeViewSlot Attach(NativeViewHandle handle);

    /// <summary>
    /// 开始一帧的批量布局事务（如 Win32 <c>BeginDeferWindowPos</c>、macOS <c>CATransaction</c>、
    /// 鸿蒙单次 NAPI 批提交）。仅在本帧至少有一个槽位发生变化时调用。
    /// </summary>
    public virtual void BeginLayoutTransaction() { }

    /// <summary>提交本帧的批量布局事务，与 <see cref="BeginLayoutTransaction"/> 成对调用。</summary>
    public virtual void EndLayoutTransaction() { }
}
