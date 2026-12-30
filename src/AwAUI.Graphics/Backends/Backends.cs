using System;
using System.Collections.Generic;

namespace AwAUI.Graphics;

/// <summary>像素格式。全部为 8 位每通道、预乘 alpha。</summary>
public enum PixelFormat : byte
{
    /// <summary>内存顺序 R, G, B, A。</summary>
    Rgba8888,
    /// <summary>内存顺序 B, G, R, A（Win32 DIB、多数 Linux 帧缓冲）。</summary>
    Bgra8888,
}

[Flags]
public enum BackendCapabilities
{
    None = 0,
    Gpu = 1 << 0,
    RetainedLayers = 1 << 1,
    BlurFilter = 1 << 2,
    BackdropFilter = 1 << 3,
    SubpixelText = 1 << 4,
    ColorGlyphs = 1 << 5,
    WideGamut = 1 << 6,
    AdvancedBlendModes = 1 << 7,
    /// <summary>可在窗口纯滚动时使用上一帧及精确受损矩形。</summary>
    ScrollShift = 1 << 8,
    /// <summary>窗口表面保留上一帧的画面：<see cref="RenderOptions.Damage"/> 之外的像素不必重画。</summary>
    SurfaceDamage = 1 << 9,
}

/// <summary>
/// 帧间复用已有像素的位块搬移（design/18「滚动：位块搬移已有像素 + 重画新露出的条带」）。
/// <see cref="Source"/> 是设备像素坐标下的源区域，目标区域是同一矩形平移 (<see cref="Dx"/>, <see cref="Dy"/>) 之后的结果；
/// 重叠的复制必须按 memmove 语义处理。渲染后端在光栅化 <see cref="RenderOptions.Damage"/> 之前执行搬移。
/// </summary>
public readonly struct FramebufferShift
{
    public FramebufferShift(PixelRect source, int dx, int dy)
    {
        Source = source;
        Dx = dx;
        Dy = dy;
    }

    /// <summary>源区域（设备像素），必须已经在目标位图之内。</summary>
    public PixelRect Source { get; }

    /// <summary>内容在设备像素上的水平位移（正 = 向右）。</summary>
    public int Dx { get; }

    /// <summary>内容在设备像素上的垂直位移（正 = 向下）。</summary>
    public int Dy { get; }

    /// <summary>没有可搬移的内容。</summary>
    public bool IsEmpty => Source.IsEmpty || (Dx == 0 && Dy == 0);
}

/// <summary>一次渲染的参数。</summary>
public readonly struct RenderOptions
{
    public RenderOptions(
        Color clearColor,
        PixelRect? damage = null,
        FramebufferShift? shift = null,
        IReadOnlyList<PixelRect>? damageRects = null,
        VisualSlotTable? visualSlots = null)
    {
        ClearColor = clearColor;
        Damage = damage;
        Shift = shift;
        DamageRects = damageRects;
        VisualSlots = visualSlots;
    }

    /// <summary>绘制前用此颜色清空目标（受损区域内）。</summary>
    public Color ClearColor { get; }

    /// <summary>只需重画的设备像素区域；为空表示整个目标。</summary>
    public PixelRect? Damage { get; }

    /// <summary>
    /// 受损区域的精确分解（设备像素，均在 <see cref="Damage"/> 之内）：若干互不相连的小区域，例如纯滚动帧的
    /// 「新露出的条带 + 滚动条条带」，或两段相隔较远的行（旧的选中行与新的选中行）。它们的包围盒可能远大于各矩形之和，
    /// 所以支持多矩形的后端应按这些矩形分别清屏与重画（结果与按包围盒重画逐字节相同）；不支持的后端退回按
    /// <see cref="Damage"/> 重画。为 null 或空表示按 <see cref="Damage"/> 重画。
    /// </summary>
    public IReadOnlyList<PixelRect>? DamageRects { get; }

    /// <summary>
    /// 光栅化之前先把已有像素按此位移搬移（纯滚动帧的快路径）。只在 <see cref="Damage"/> 不为空时生效：
    /// 目的区域由搬移得到，其余受损区域（新露出的条带、滚动条）从 DisplayList 重画。
    /// 后端不支持复用像素时忽略它（结果仍是完整重画，因为 <see cref="Damage"/> 之外的像素保持不变）。
    /// </summary>
    public FramebufferShift? Shift { get; }

    /// <summary>
    /// 间接合成槽表（design/39 D82）：供渲染后端在回放 <see cref="DrawOp.PushVisualSlot"/> 时 O(1) 读取本帧最新的变换、透明度与裁剪。
    /// 为 null 时回放命令按恒等变换处理。
    /// </summary>
    public VisualSlotTable? VisualSlots { get; }
}

/// <summary>
/// 原生表面有效呈现区域的坐标原点约定（当底层图形表面尺寸与窗口可见区域不一致时，用于把逻辑像素映射到呈现目标）。
/// </summary>
public enum SurfaceOrigin : byte
{
    /// <summary>原点在表面左上角，Y 向下递增（与逻辑像素及多数窗口系统一致）。</summary>
    TopLeft = 0,
    /// <summary>原点在默认帧缓冲左下角，Y 向上递增（OpenGL / OpenGL ES 默认帧缓冲坐标系）。</summary>
    BottomLeft = 1,
}

/// <summary>
/// 宿主声明的有效呈现区域（设备像素）：当底层图形表面（例如 EGL 窗口表面）的分配或查询尺寸
/// 与窗口实际可见区域不一致，或窗口只呈现表面中的子矩形时，呈现后端按此区域与坐标原点定位输出并裁剪。
/// </summary>
public readonly struct SurfacePresentationRegion : IEquatable<SurfacePresentationRegion>
{
    /// <param name="bounds">有效呈现区域（设备像素，坐标原点由 <paramref name="origin"/> 决定）。</param>
    /// <param name="origin"><paramref name="bounds"/> 的坐标原点约定。</param>
    /// <param name="clampToSurface">
    /// 为 <c>true</c>（默认）时把有效区域钳制到查询得到的底层表面边界之内，避免在底层表面小于目标尺寸的尺寸过渡帧越界；
    /// 宿主确知查询尺寸低估实际缓冲时可传 <c>false</c> 以直接使用 <paramref name="bounds"/>。
    /// </param>
    public SurfacePresentationRegion(PixelRect bounds, SurfaceOrigin origin = SurfaceOrigin.TopLeft, bool clampToSurface = true)
    {
        Bounds = bounds;
        Origin = origin;
        ClampToSurface = clampToSurface;
    }

    /// <summary>有效呈现区域（设备像素，原点由 <see cref="Origin"/> 决定）。</summary>
    public PixelRect Bounds { get; }

    /// <summary><see cref="Bounds"/> 的坐标原点约定。</summary>
    public SurfaceOrigin Origin { get; }

    /// <summary>是否将有效区域钳制到查询得到的底层表面边界之内。</summary>
    public bool ClampToSurface { get; }

    /// <summary>区域宽高任一不大于 0。</summary>
    public bool IsEmpty => Bounds.IsEmpty;

    public bool Equals(SurfacePresentationRegion other) =>
        Bounds == other.Bounds && Origin == other.Origin && ClampToSurface == other.ClampToSurface;

    public override bool Equals(object? obj) => obj is SurfacePresentationRegion other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Bounds, Origin, ClampToSurface);

    public static bool operator ==(SurfacePresentationRegion left, SurfacePresentationRegion right) => left.Equals(right);
    public static bool operator !=(SurfacePresentationRegion left, SurfacePresentationRegion right) => !left.Equals(right);

    public override string ToString() => $"{Bounds} ({Origin}, clamp={ClampToSurface})";
}

/// <summary>
/// 平台层与渲染后端之间的唯一契约：一块可以被绘制的原生表面（窗口、canvas、离屏位图）。
/// 后端通过 <see cref="GetFeature{T}"/> 查询自己能使用的形态。
/// </summary>
public abstract class NativeSurface
{
    public abstract PixelSize Size { get; }
    public abstract double Scale { get; }
    public virtual T? GetFeature<T>() where T : class => this as T;

    /// <summary>
    /// 宿主可选声明的有效呈现区域（设备像素）；返回 <c>null</c> 表示由渲染后端按默认策略决定
    /// （常规情况下整个底层表面即为可见区域；底层表面与目标尺寸暂时不一致时按 1:1 左上对齐）。
    /// 当底层图形表面（如某些 EGL 实现）的分配或查询尺寸与窗口实际可见区不一致时，
    /// 宿主可通过本属性提供有效区域、坐标原点与钳制策略。
    /// </summary>
    public virtual SurfacePresentationRegion? PresentationRegion => null;

    /// <summary>平台即将解除映射或替换原生句柄。交换链应在此时解除绑定，下次取图时按需重建。</summary>
    public event Action? Releasing;

    /// <summary>在原生句柄仍有效时同步通知呈现后端。</summary>
    protected void OnReleasing() => Releasing?.Invoke();
}

/// <summary>可锁定为内存像素缓冲的表面（软件呈现）。</summary>
/// <remarks>
/// 契约：两次 <see cref="Lock"/> 之间缓冲保留上一次写入的内容（尺寸或缩放变化时除外，此时内容未定义），
/// 软件后端因此可以只光栅化损伤区域（<c>RenderOptions.Damage</c>，UI 宿主的局部光栅化依赖这一点）。
/// 不能保证这一点的实现应在每次锁定后视内容为未定义，并让宿主关闭局部光栅化。
/// </remarks>
public interface IFramebufferSurface
{
    ILockedFramebuffer Lock();

    /// <summary>
    /// 按设备像素声明本次可能改写的范围（包括滚动搬移的目标）。传 null 表示将完整覆盖且不读取旧像素；
    /// 否则保留上一帧，空矩形表示只读。不跟踪损伤的表面仍可沿用 <see cref="Lock"/>。
    /// </summary>
    ILockedFramebuffer LockForUpdate(PixelRect? damage) => Lock();
}

/// <summary>最终显示设备沿水平方向的逻辑子像素排列，与帧缓冲格式无关。</summary>
public enum LcdPixelGeometry : byte { Unknown, Rgb, Bgr }

/// <summary>软件呈现的可选 LCD 文字能力。只应由能将不透明窗口内容按物理像素 1:1 呈现的表面提供。</summary>
public interface ISoftwareLcdTextSurface
{
    /// <summary>系统未启用 LCD 抗锯齿、用户未选择或呈现条件不满足时返回 Unknown。</summary>
    LcdPixelGeometry LcdPixelGeometry { get; }
}

/// <summary>
/// 提供 CAMetalLayer 的原生表面（macOS / iOS 的平台层实现；Metal 设备据此创建交换链）。
/// 与 <see cref="IFramebufferSurface"/> 一样是表面能力接口（design/02），平台层因此不必引用 Metal 实现。
/// </summary>
public interface IMetalLayerSurface
{
    /// <summary>CAMetalLayer* 指针。层的生命周期由平台层管理，至少要长于交换链。</summary>
    IntPtr MetalLayer { get; }
}

/// <summary>
/// 提供 <c>ANativeWindow*</c> 的 Android 表面（<c>SurfaceView</c> 的 holder；EGL 据此创建窗口表面）。
/// 表面能力接口（design/02、design/24），平台层因此不必引用 GLES 实现。
/// </summary>
public interface IAndroidWindowSurface
{
    /// <summary><c>ANativeWindow*</c> 指针；表面销毁或尚未创建时为 <see cref="IntPtr.Zero"/>。</summary>
    IntPtr ANativeWindow { get; }
}

/// <summary>
/// 提供 <c>OHNativeWindow*</c> 的 HarmonyOS / OpenHarmony 表面（ArkUI <c>XComponent</c> 的原生窗口；EGL 据此创建窗口表面）。
/// 表面能力接口（design/02、design/24），平台层因此不必引用 GLES 实现。
/// </summary>
public interface IOhosWindowSurface
{
    /// <summary><c>OHNativeWindow*</c> 指针；表面销毁或尚未创建时为 <see cref="IntPtr.Zero"/>。</summary>
    IntPtr OhNativeWindow { get; }
}

/// <summary>
/// 提供 <c>wl_egl_window*</c> 的 Wayland 表面（EGL 据此创建窗口表面）。
/// 表面能力接口（design/02、design/24），平台层因此不必引用 GLES 实现。
/// </summary>
public interface IWlEglSurface
{
    /// <summary><c>wl_display*</c> 指针（平台连接）。</summary>
    IntPtr WlDisplay { get; }

    /// <summary><c>wl_surface*</c> 指针；表面销毁后为 <see cref="IntPtr.Zero"/>。</summary>
    IntPtr WlSurface { get; }

    /// <summary><c>wl_egl_window*</c> 指针；尚未创建时为 <see cref="IntPtr.Zero"/>。</summary>
    IntPtr WlEglWindow { get; }
}

/// <summary>
/// 提供 <c>HWND</c> 的 Win32 窗口表面（D3D11 据此创建 DXGI 交换链）。
/// 表面能力接口（design/02），平台层因此不必引用 D3D11 实现。
/// </summary>
public interface IWin32WindowSurface
{
    /// <summary><c>HWND</c>；窗口销毁后为 <see cref="IntPtr.Zero"/>。</summary>
    IntPtr Hwnd { get; }

    /// <summary>
    /// 通知窗口表面是否由 GPU 交换链直接呈现（如 D3D11 / Vulkan / GLES）：
    /// 启用时宿主跳过 GDI 黑色填充与重复的 <c>DwmFlush</c> 垂直同步等待；回退软件渲染或销毁交换链时传 <c>false</c>。
    /// </summary>
    void SetGpuPresented(bool active) { }

    /// <summary>通知窗口表面本次绘制周期已由 GPU 交换链执行 <c>Present</c>（含 VSync 节拍），避免未呈现帧跳过节拍导致空转。</summary>
    void NotifyGpuFramePresented() { }

    /// <summary>
    /// 窗口是否需要走 DirectComposition 合成交换链（启用 <c>TransparentBackground</c>、系统 Mica / Acrylic 材质，
    /// 或挂载了合成型原生子视图如 WebView2 时为 true）。
    /// 为 true 时，D3D11 后端优先走 DirectComposition（<c>CreateSwapChainForComposition</c>），
    /// 并经 <see cref="TryAttachCompositionSwapChain"/> 挂入窗口级视觉树；不可用时自动回退标准 HWND 交换链。
    /// </summary>
    bool RequiresCompositionSwapChain => false;

    /// <summary>
    /// 合成交换链是否需要预乘 Alpha（<c>DXGI_ALPHA_MODE_PREMULTIPLIED</c>）。
    /// 仅启用 <c>TransparentBackground</c> 或系统材质时为 true；普通不透明窗口为承载合成原生子视图开启合成交换链时为 false
    /// （使用 <c>DXGI_ALPHA_MODE_IGNORE</c>）。
    /// </summary>
    bool RequiresPremultipliedSwapChainAlpha => RequiresCompositionSwapChain;

    /// <summary>
    /// 将已创建的 <c>IDXGISwapChain1*</c> 挂接到窗口级 DirectComposition 视觉树的底层 <c>SwapChainVisual</c> 并提交。
    /// 返回 true 表示宿主已接管 DirectComposition 目标，RHI 无需自行调用 <c>CreateTargetForHwnd</c>；
    /// 返回 false 表示该表面不托管视觉树，RHI 可自行创建私有 DirectComposition 目标。
    /// </summary>
    bool TryAttachCompositionSwapChain(IntPtr swapChain) => false;

    /// <summary>从宿主 <c>SwapChainVisual</c> 摘除当前交换链并提交（重建、设备丢失或销毁时调用）。</summary>
    void DetachCompositionSwapChain() { }

    /// <summary>
    /// 呈现重置代次：当窗口原生属性变化导致现有 HWND 交换链需要重建时递增（例如运行期切换 <c>SetWindowDisplayAffinity</c> / #296）。
    /// GPU 交换链在下次可见获取后备缓冲时检测到代次变化即重建交换链，确保 DWM 重新绑定客户区原点。
    /// </summary>
    long PresentationResetGeneration => 0;
}

/// <summary>
/// 提供 Xlib <c>Display*</c> 与 <c>Window</c> 的 X11 窗口表面（EGL 据此创建窗口表面）。
/// 表面能力接口（design/02），平台层因此不必引用 GLES 实现。
/// </summary>
public interface IX11WindowSurface
{
    /// <summary>Xlib <c>Display*</c> 指针（平台连接）。</summary>
    IntPtr Display { get; }

    /// <summary>X11 <c>Window</c> 标识；窗口销毁后为 <see cref="IntPtr.Zero"/>。</summary>
    IntPtr Window { get; }

    /// <summary>窗口使用的 <c>VisualID</c>；EGL 选择配置时需要匹配（0 表示未知）。</summary>
    IntPtr VisualId { get; }
}

/// <summary>
/// 提供浏览器 canvas 的表面（WebGL2 据此取得上下文）。句柄是 Browser 后端 JS 侧 canvas 表中的编号。
/// 表面能力接口（design/02），WebGL2 实现因此不必引用 Browser 后端。
/// </summary>
public interface IWebCanvasSurface
{
    /// <summary>JS 侧 canvas 表中的句柄；canvas 分离后为 0。</summary>
    int CanvasHandle { get; }
}

/// <summary>锁定期间可写的像素缓冲；Dispose 时提交显示。</summary>
public interface ILockedFramebuffer : IDisposable
{
    IntPtr Address { get; }
    PixelSize Size { get; }
    int RowBytes { get; }
    PixelFormat Format { get; }
}

/// <summary><see cref="ILockedFramebuffer"/> 的 C# 15 扩展索引器：按行取得可写像素切片。</summary>
public static class LockedFramebufferExtensions
{
    extension(ILockedFramebuffer fb)
    {
        /// <summary>取得第 <paramref name="y"/> 行对应的像素字节切片。</summary>
        public safe Span<byte> this[int y]
        {
            get
            {
                if ((uint)y >= (uint)fb.Size.Height) throw new ArgumentOutOfRangeException(nameof(y));
                byte* row = (byte*)fb.Address + (nint)y * fb.RowBytes;
                return unsafe(new Span<byte>(row, fb.RowBytes));
            }
        }

        /// <summary>按二维坐标零拷贝读写 32 位打包像素（C# 15 <c>safe ref</c> 扩展索引器）。</summary>
        public safe ref uint this[int x, int y]
        {
            get
            {
                if ((uint)x >= (uint)fb.Size.Width || (uint)y >= (uint)fb.Size.Height)
                    throw new ArgumentOutOfRangeException( (uint)x >= (uint)fb.Size.Width ? nameof(x) : nameof(y));
                byte* pixel = (byte*)fb.Address + (nint)y * fb.RowBytes + ((nint)x << 2);
                return ref unsafe(*(uint*)pixel);
            }
        }
    }
}

/// <summary>
/// 渲染后端（design/02 的接缝②）。用抽象类而不是接口：发布后仍可追加带默认实现的成员（design/11）。
/// </summary>
public abstract class RenderBackend : IDisposable
{
    public abstract string Name { get; }
    public abstract BackendCapabilities Capabilities { get; }

    /// <summary>为原生表面创建渲染目标。表面不提供所需能力时抛出 <see cref="NotSupportedException"/>。</summary>
    public abstract RenderTarget CreateRenderTarget(NativeSurface surface);

    public abstract RenderTarget CreateOffscreenTarget(PixelSize size, double scale);

    /// <summary>设备丢失后调用：丢弃全部设备资源，之后可从逻辑资源重建。</summary>
    public virtual void InvalidateDeviceResources() { }

    /// <summary>
    /// 回收空闲或可重建的缓存资源以降低内存 / 显存占用（例如窗口失焦、进入空闲或内存紧张时调用）。
    /// <paramref name="aggressive"/> 为 <c>true</c> 时等待在途 GPU 命令完成并清空保留层、离屏纹理池、临时拷贝纹理与图片纹理等全部可重建缓存；
    /// 后续帧按需重建，不影响渲染语义。
    /// </summary>
    public virtual void TrimMemory(bool aggressive = false) { }

    /// <summary>配置渲染后端的 GPU / 光栅资源缓存字节预算（图片纹理、保留层、字形缓存等）。</summary>
    public virtual void ConfigureCacheOptions(RenderCacheOptions options) { }

    /// <summary>读取当前后端资源缓存占用与预算统计；不支持统计的后端返回 <c>null</c>。</summary>
    public virtual RenderCacheMetrics? GetCacheMetrics() => null;

    /// <summary>后端发生能力降级（不支持的效果被忽略或近似）时触发，供诊断使用。</summary>
    public event Action<string>? Degraded;

    protected void ReportDegradation(string message) => Degraded?.Invoke(message);

    public virtual T? GetFeature<T>() where T : class => null;

    public virtual void Dispose() { }
}

/// <summary>渲染目标：把 DisplayList 画到一块表面上。</summary>
public abstract class RenderTarget : IDisposable
{
    public abstract PixelSize PixelSize { get; }
    public abstract double Scale { get; }

    /// <summary>窗口尺寸或缩放变化后调用（离屏目标可直接改变尺寸）。</summary>
    public abstract void Resize(PixelSize size, double scale);

    /// <summary>
    /// 渲染一帧。DisplayList 使用逻辑像素坐标，目标按 <see cref="Scale"/> 映射到设备像素。
    /// 层合成由上层的合成器负责（design/18），后端只需按命令绘制。
    /// </summary>
    public abstract void Render(DisplayList content, in RenderOptions options);

    /// <summary>
    /// 最近一次 <see cref="Render"/> 画出的帧是否已交给表面呈现。为 false 表示该帧被丢弃，表面上仍是更早的内容：
    /// 例如交换链在超时内没有给出可绘制纹理（窗口被遮挡、最小化、窗口服务器繁忙）。
    /// <para>
    /// 契约：每次 <see cref="Render"/> 返回时更新（抛出异常时不更新）；第一次渲染之前为 true。为 false 时调用方应在下一次机会
    /// （下一个节拍 / vsync，不要立即循环重试：取纹理本身可能已阻塞了一段时间）重新渲染，并把这一帧的损伤区域并入下一帧
    /// （交换链图像每帧写满；损伤区域只用来决定保留的窗口副本里要重画的部分）。丢帧不是错误，不经 <see cref="RenderBackend.Degraded"/> 上报。
    /// </para>
    /// 默认实现恒为 true：软件目标同步写入帧缓冲或位图，不会丢帧；离屏目标同样如此。
    /// </summary>
    public virtual bool LastFramePresented => true;

    /// <summary>回读像素（截图、黄金图像测试）。</summary>
    public abstract void ReadPixels(PixelRect rect, Span<byte> destination, PixelFormat format);

    /// <summary>查询目标的可选能力（例如 <c>SceneRenderTarget</c> 保留层提交）。不支持时返回 null。</summary>
    public virtual T? GetFeature<T>() where T : class => this as T;

    public virtual void Dispose() { }
}
