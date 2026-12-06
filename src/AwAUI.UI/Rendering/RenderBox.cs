using AwAUI.Css;
using AwAUI.Layout;

namespace AwAUI.UI;

/// <summary>元素在帧管线中的角色：决定它在布局树中如何出现。</summary>
internal enum BoxKind : byte
{
    /// <summary>普通盒（div、button ...），子元素各自成盒。</summary>
    Container,

    /// <summary>
    /// 段落叶子：<c>text</c> 元素、<c>input</c>、文本容器之外的 <c>span</c>（开启行内格式化时 <c>span</c> 不再特判）；子节点并入同一个段落，不单独布局。
    /// </summary>
    Paragraph,

    /// <summary>
    /// 匿名段落叶子，样式取父元素：容器中的裸文本节点；或开启行内格式化（<see cref="RenderPipeline.InlineFormattingEnabled"/>）时
    /// 块容器中一段连续行内级内容生成的匿名块（<see cref="AnonymousBlockElement"/>，匿名块与其中的匿名段落合为一个盒）。
    /// </summary>
    AnonymousText,

    /// <summary>段落内部的元素或文本节点（span、文本；开启行内格式化时也包括块容器中 display: inline 的元素）：没有自己的布局盒。</summary>
    Inline,

    /// <summary>替换元素（<c>img</c>、<c>svg</c>）：叶子，尺寸来自固有尺寸（<see cref="ReplacedContent"/>），子节点不参与布局与绘制。</summary>
    Replaced,
}

/// <summary>
/// 元素录制结果所依赖的局部几何（相对自身边框盒原点）。两帧之间不变时，元素的 DisplayList 只需在合成时平移，不必重录。
/// </summary>
internal readonly struct PaintGeometry : System.IEquatable<PaintGeometry>
{
    public PaintGeometry(float width, float height, float contentX, float contentY, float contentWidth, float contentHeight,
        float contentRight, float contentBottom, float fraction)
    {
        Width = width;
        Height = height;
        ContentX = contentX;
        ContentY = contentY;
        ContentWidth = contentWidth;
        ContentHeight = contentHeight;
        ContentRight = contentRight;
        ContentBottom = contentBottom;
        Fraction = fraction;
        Valid = true;
    }

    public readonly float Width, Height, ContentX, ContentY, ContentWidth, ContentHeight;

    /// <summary>对齐后的内容盒右、下边缘（相对边框盒原点；替换元素的内容矩形用它们）。</summary>
    public readonly float ContentRight, ContentBottom;

    /// <summary>
    /// 绘制结果还依赖的未对齐小数部分（输入框的文本垂直居中按未对齐的内容盒计算后再对齐）；其他元素为 0。
    /// </summary>
    public readonly float Fraction;

    /// <summary>为 false 表示「没有盒」（尚未布局或 display:none）。</summary>
    public readonly bool Valid;

    public bool Equals(PaintGeometry o) =>
        Valid == o.Valid && Width.Equals(o.Width) && Height.Equals(o.Height) && ContentX.Equals(o.ContentX) && ContentY.Equals(o.ContentY)
        && ContentWidth.Equals(o.ContentWidth) && ContentHeight.Equals(o.ContentHeight)
        && ContentRight.Equals(o.ContentRight) && ContentBottom.Equals(o.ContentBottom) && Fraction.Equals(o.Fraction);

    public override bool Equals(object? obj) => obj is PaintGeometry g && Equals(g);

    public override int GetHashCode() => HashCodeCompat.Combine(Width.GetHashCode(), Height.GetHashCode(), ContentX.GetHashCode(), ContentY.GetHashCode());
}

/// <summary>
/// 帧管线为一个元素保存的全部数据（design/05 元素表中的「ComputedStyle / 布局结果 / 绘制缓存」）：
/// 样式视图、计算样式、失效标志、布局节点、段落与绘制阶段算出的绝对位置。只在 UI 线程上访问。
/// </summary>
internal sealed class RenderBox
{
    RenderBox(Element element) => Element = element;

    public static RenderBox Get(Element e) => e.Render ??= new RenderBox(e);

    public readonly Element Element;

    ElementStyleView? _view;

    public ElementStyleView GetView(RenderPipeline pipeline)
    {
        if (_view is null || !ReferenceEquals(_viewPipeline, pipeline))
        {
            _view = new ElementStyleView(Element, pipeline);
            _viewPipeline = pipeline;
        }
        return _view;
    }

    RenderPipeline? _viewPipeline;

    // ---------------- 样式

    /// <summary>计算样式；文本节点与父元素共享同一实例。</summary>
    public ComputedStyle? Style;

    /// <summary>上次样式计算时的 class 数组（元素每次修改 class 都换成新数组），用于算出变化的 class。</summary>
    public System.Collections.Generic.IReadOnlyList<string>? StyledClasses;

    /// <summary>选择器输入的变化可能影响后代的匹配（祖先组合器中用到了它）：整棵子树重算样式。</summary>
    public bool RestyleSubtree;

    /// <summary>子节点结构变化而样式表用到了兄弟 / 结构伪类：所有直接子元素重算样式（<see cref="RestyleChildSubtrees"/> 时含其子树）。</summary>
    public bool RestyleChildren;

    public bool RestyleChildSubtrees;

    /// <summary>DevTools 对内联样式的修改（替代元素自身的 <see cref="Element.InlineStyle"/>，组件重建不会冲掉；为 null 表示没有修改）。</summary>
    public string? InlineOverride;

    /// <summary>本帧样式差异中含布局类变化，需要重新映射 <see cref="LayoutStyle"/>。</summary>
    public bool LayoutStyleDirty = true;

    // ---------------- 布局

    public BoxKind Kind;

    public LayoutNode? Layout;

    /// <summary>上次映射 <see cref="LayoutStyle"/> 所用的计算样式（引用相同则不必重新映射）。</summary>
    public ComputedStyle? MappedStyle;

    /// <summary>上次映射时的设备像素比（边框宽度按它对齐）。</summary>
    public float MappedScale;

    /// <summary>段落叶子的文本与测量。</summary>
    public TextParagraph? Paragraph;

    /// <summary>
    /// 开启行内格式化时，块容器（行内格式化上下文的根）的盒树子节点：匿名段落与块级盒按树序排列（RenderPipeline.Inline.cs）。
    /// 为 null 时盒树子节点就是 <see cref="Element.Children"/>。
    /// </summary>
    public InlineFlow? Flow;

    /// <summary>段落的元素区间表变了（重建或重排）：几何遍历要重新计算其中行内元素的 <see cref="Element.BoundingRect"/>。</summary>
    public bool InlineBoundsStale;

    /// <summary>上次同步时在父元素的行内格式化上下文中的角色（<see cref="RenderPipeline.FlowRole"/>；0 为未知或不在行内格式化上下文中）。</summary>
    public byte FlowRole;

    /// <summary>
    /// 原子行内盒（<see cref="RenderPipeline.FlowRole"/> 为 Atomic，design/27 P1）在匿名段落中的占位：对齐方式（<see cref="AwAUI.Text.PlaceholderAlignment"/>）
    /// 与自身 <c>vertical-align</c> 换算的基线偏移（不含外层行内元素的偏移）。变化时所在段落重建（只换占位样式，复用整形结果）。
    /// </summary>
    public byte AtomicAlign;
    public float AtomicShift;

    /// <summary>原子行内盒最近一次排版的占位尺寸（外边距盒与基线）：重建段落时沿用，内容不变时得到与上次相同的布局。</summary>
    public AwAUI.Text.PlaceholderSize AtomicSize;

    // ---------------- 绘制（本帧的绝对几何，逻辑像素，已对齐设备像素）

    /// <summary>绝对边框盒；display:none 或不生成盒时为空。</summary>
    public Rect Border;

    /// <summary>布局给出的内容盒左上角（绝对，未对齐）与宽度（未对齐，用于段落断行）。</summary>
    public float ContentX, ContentY, ContentWidth, ContentHeight;

    /// <summary>本帧是否生成了盒（祖先与自身都不是 display:none）。</summary>
    public bool HasBox;

    /// <summary><see cref="MonotonicChildAxis"/> 的取值：0 无，1 纵向单调，2 横向单调。</summary>
    internal const byte MonotonicNone = 0, MonotonicVertical = 1, MonotonicHorizontal = 2;

    /// <summary>
    /// 常规流子盒墨迹是否沿主轴单调不减（用于绘制与命中测试的 O(log N + K) 二分剔除）：
    /// 0 = 无（退回线性扫描）；
    /// 1 = 纵向单调（所有直接子盒均非层叠常规流且 Ink.Top 与 Ink.Bottom 单调不减）；
    /// 2 = 横向单调（所有直接子盒均非层叠常规流且 Ink.Left 与 Ink.Right 单调不减）。
    /// </summary>
    public byte MonotonicChildAxis;

    /// <summary>
    /// 墨迹范围（绝对坐标）：自身边框盒连同阴影与轮廓的外扩、段落文本的溢出，以及全部后代的墨迹。
    /// 每次重绘前自底向上算出，与视口不相交的子树整体跳过录制。
    /// </summary>
    public Rect Ink;

    // ---------------- 增量绘制（元素级 DisplayList 缓存，design/18「不提升为层的元素通过 DrawDisplayList 嵌入」）

    /// <summary>上次布局后的局部几何；变化时本元素（及包含它的录制单元）需要重录。</summary>
    public PaintGeometry Geometry;

    /// <summary>边框盒相对父元素边框盒的偏移；变化时父元素需要重录（本元素只在合成时平移）。</summary>
    public float OffsetX, OffsetY;

    /// <summary>
    /// 本元素作为录制单元的 DisplayList（局部坐标：录制时先平移到自身边框盒原点）。为 null 表示没有缓存。
    /// 普通元素缓存「背景边框 → 内容 → 轮廓」；层叠上下文缓存其内部（不含外部裁剪链）。
    /// </summary>
    public Graphics.DisplayList? Cache;

    /// <summary>录制单元的命中表快照（见 <see cref="RenderPipeline.UnitHitCache"/>）；只在其所属列表仍是 <see cref="Cache"/> 时有效。</summary>
    internal RenderPipeline.UnitHitCache? HitCache;

    /// <summary>录制单元的层边界缓存（见 <see cref="RenderPipeline.UnitLayerCache"/>）；只在其所属列表仍是 <see cref="Cache"/> 时有效。</summary>
    internal RenderPipeline.UnitLayerCache? LayerCache;

    /// <summary>缓存是作为层叠上下文录制的（否则是普通元素）。</summary>
    public bool CacheIsContext;

    /// <summary>录制缓存时所在的绘制轮次、缓存世代与边框盒原点。</summary>
    public long CacheSerial;
    public int CacheEpoch;

    /// <summary>录制时的剔除矩形（相对边框盒原点）；<see cref="CacheComplete"/> 表示录制时整个墨迹都在视口内（没有剔除任何内容）。</summary>
    public Rect CacheCullLocal;
    public bool CacheComplete;

    /// <summary>最近一次被判定失效的绘制轮次（几何变化、层叠列表变化）；大于 <see cref="CacheSerial"/> 时缓存无效。</summary>
    public long DirtySerial;

    /// <summary>本轮已计入损伤区域（避免重复）。</summary>
    public long DamageSerial;

    /// <summary>层叠上下文的层叠项（负 z、0 / auto、正 z），按 <see cref="LayerSerial"/> 缓存。</summary>
    public System.Collections.Generic.List<(RenderBox Box, int Z, int Order)>? Negative, Positive;
    public System.Collections.Generic.List<RenderBox>? Zero;
    public long LayerSerial = -1;

    /// <summary>
    /// 层叠上下文内有绝对 / 固定定位的后代，其包含块链跳过了本上下文外部裁剪链中的某个溢出裁剪祖先：
    /// 本上下文不能把外部裁剪链整体施加于自己（否则会错误地裁掉那个后代），改为逐块施加，且不作为独立的录制单元。
    /// </summary>
    public bool ClipEscape;

    // ---------------- 计数器与列表标记（RenderPipeline.Counters.cs / RenderPipeline.Markers.cs）

    /// <summary>计数器阶段的标记世代：等于当前世代表示本元素或其后代用到了计数器（遍历只进入这样的子树）。</summary>
    public int CounterMark;

    /// <summary>本元素的 outside 标记需要按本元素的几何重新放置。</summary>
    public bool MarkerStale;

    /// <summary>替换元素的内容（图片、SVG）；其他元素为 null。</summary>
    public ReplacedContent? Replaced;

    // ---------------- 几何与视觉效果（transform、filter、backdrop-filter、clip-path，见 RenderPipeline.Effects.cs）

    /// <summary>效果缓存所依据的计算样式与边框盒；与当前不同时重新计算（<see cref="RenderPipeline.EnsureEffects"/>）。</summary>
    public ComputedStyle? EffectsStyle;
    public Rect EffectsBorder;
    public float EffectsScale;

    // 效果的计算结果放在按需分配的附加对象里：绝大多数盒没有变换、滤镜与裁剪路径，原来每个盒都常驻两个矩阵与几个引用（约 80 字节）。
    // 下面的属性保持原来的字段名与读写方式：没有附加对象时读到默认值（单位矩阵、false、null），写入默认值不分配。
    BoxEffects? _effects;

    BoxEffects Effects => _effects ??= new BoxEffects();

    /// <summary>
    /// 元素的变换（绝对坐标：把未变换的布局坐标映射到父元素的坐标空间，已含 transform-origin 与参考盒的位置）。
    /// <see cref="HasTransform"/> 为 false 时是单位矩阵。
    /// </summary>
    public bool HasTransform
    {
        get => _effects is { } fx && fx.HasTransform;
        set { if (_effects is not null || value) Effects.HasTransform = value; }
    }

    public System.Numerics.Matrix3x2 Transform
    {
        get => _effects is { } fx ? fx.Transform : System.Numerics.Matrix3x2.Identity;
        set { if (_effects is not null || !value.IsIdentity) Effects.Transform = value; }
    }

    public System.Numerics.Matrix3x2 InverseTransform
    {
        get => _effects is { } fx ? fx.InverseTransform : System.Numerics.Matrix3x2.Identity;
        set { if (_effects is not null || !value.IsIdentity) Effects.InverseTransform = value; }
    }

    /// <summary>是否为真实 3D / 透视变换（需通过 <see cref="Graphics.DrawingContext.PushPerspectiveLayer"/> 录制）。</summary>
    public bool HasPerspectiveTransform
    {
        get => _effects is { } fx && fx.HasPerspectiveTransform;
        set { if (_effects is not null || value) Effects.HasPerspectiveTransform = value; }
    }

    /// <summary>元素的完整 4×4 透视变换矩阵（含自身变换与父元素的 <c>perspective</c>）。</summary>
    public System.Numerics.Matrix4x4 Transform3D
    {
        get => _effects is { } fx ? fx.Transform3D : System.Numerics.Matrix4x4.Identity;
        set { if (_effects is not null || value != System.Numerics.Matrix4x4.Identity) Effects.Transform3D = value; }
    }

    /// <summary><see cref="Transform3D"/> 在局部平面 z = 0 上的 3×3 逆单应性矩阵（存于 M11/M12/M14、M21/M22/M24、M41/M42/M44）。</summary>
    public System.Numerics.Matrix4x4 InverseHomography
    {
        get => _effects is { } fx ? fx.InverseHomography : System.Numerics.Matrix4x4.Identity;
        set { if (_effects is not null || value != System.Numerics.Matrix4x4.Identity) Effects.InverseHomography = value; }
    }

    /// <summary>上次计算效果缓存时父元素是否带有 <c>perspective</c>（用于缓存失效判定）。</summary>
    public bool HasParentPerspective
    {
        get => _effects is { } fx && fx.HasParentPerspective;
        set { if (_effects is not null || value) Effects.HasParentPerspective = value; }
    }

    public ComputedStyle? EffectsParentStyle
    {
        get => _effects?.ParentStyle;
        set { if (_effects is not null || value is not null) Effects.ParentStyle = value; }
    }

    public Rect EffectsParentBorder
    {
        get => _effects is { } fx ? fx.ParentBorder : default;
        set { if (_effects is not null || !value.Equals(default(Rect))) Effects.ParentBorder = value; }
    }

    /// <summary>变换不可逆（缩放为 0 等）或背面朝前且 <c>backface-visibility: hidden</c>：元素及其后代不绘制、不可命中。</summary>
    public bool EffectsInvisible
    {
        get => _effects is { } fx && fx.Invisible;
        set { if (_effects is not null || value) Effects.Invisible = value; }
    }

    /// <summary><c>filter</c> 换算成的滤镜链（none 或含 url() 时为 null）。</summary>
    public Graphics.Filter? Filter
    {
        get => _effects?.Filter;
        set { if (_effects is not null || value is not null) Effects.Filter = value; }
    }

    /// <summary><c>backdrop-filter</c> 换算成的滤镜链（none 或含 url() 时为 null）。</summary>
    public Graphics.Filter? BackdropFilter
    {
        get => _effects?.BackdropFilter;
        set { if (_effects is not null || value is not null) Effects.BackdropFilter = value; }
    }

    /// <summary><c>clip-path</c> 的形状（绝对坐标，未变换的布局空间）；none 或 url() 时为 null。</summary>
    public Graphics.VectorPath? ClipPath
    {
        get => _effects?.ClipPath;
        set { if (_effects is not null || value is not null) Effects.ClipPath = value; }
    }

    /// <summary>元素是否有任何几何 / 视觉效果（变换、滤镜、背景滤镜、裁剪路径）。</summary>
    public bool HasEffects
    {
        get => _effects is { } fx && fx.HasEffects;
        set { if (_effects is not null || value) Effects.HasEffects = value; }
    }

    /// <summary>盒的效果计算结果（见 <see cref="RenderBox"/> 中的同名属性）。</summary>
    sealed class BoxEffects
    {
        public bool HasTransform, HasPerspectiveTransform, HasLocalTransform3D, Invisible, HasEffects, HasParentPerspective;
        public System.Numerics.Matrix3x2 Transform = System.Numerics.Matrix3x2.Identity;
        public System.Numerics.Matrix3x2 InverseTransform = System.Numerics.Matrix3x2.Identity;
        public System.Numerics.Matrix4x4 LocalTransform3D = System.Numerics.Matrix4x4.Identity;
        public System.Numerics.Matrix4x4 Transform3D = System.Numerics.Matrix4x4.Identity;
        public System.Numerics.Matrix4x4 InverseHomography = System.Numerics.Matrix4x4.Identity;
        public ComputedStyle? ParentStyle;
        public Rect ParentBorder;
        public Graphics.Filter? Filter, BackdropFilter;
        public Graphics.VectorPath? ClipPath;
        public HitSpace? Cached3DHitSpace;
    }

    internal bool HasLocalTransform3D
    {
        get => _effects is { } fx && fx.HasLocalTransform3D;
        set { if (_effects is not null || value) Effects.HasLocalTransform3D = value; }
    }

    internal System.Numerics.Matrix4x4 LocalTransform3D
    {
        get => _effects is { } fx ? fx.LocalTransform3D : System.Numerics.Matrix4x4.Identity;
        set { if (_effects is not null || value != System.Numerics.Matrix4x4.Identity) Effects.LocalTransform3D = value; }
    }

    internal HitSpace Reuse3DHitSpace(HitSpace? parent, in System.Numerics.Matrix4x4 transform3D, in System.Numerics.Matrix4x4 inverse3D,
        int context3DId, Rect parentClip, in RoundRect parentClipShape, Graphics.VectorPath? clipPath)
    {
        var fx = Effects;
        if (fx.Cached3DHitSpace is { } existing)
        {
            existing.Reset3D(parent, in transform3D, in inverse3D, context3DId, parentClip, in parentClipShape, clipPath);
            return existing;
        }
        var created = new HitSpace(parent, in transform3D, in inverse3D, context3DId, parentClip, in parentClipShape, clipPath);
        fx.Cached3DHitSpace = created;
        return created;
    }

    /// <summary>
    /// 内容墨迹：自身与全部后代的墨迹之并，位于元素自己（未变换）的坐标空间，未计入滤镜外扩，<b>相对边框盒原点</b>保存
    /// （滚动只平移几何、不重算墨迹，相对值随边框盒一起移动）。<see cref="Ink"/> 是它经滤镜外扩、变换后的结果。
    /// 滤镜图层以它为输入范围。
    /// </summary>
    public Rect ContentInkLocal;

    /// <summary><see cref="ContentInkLocal"/> 的绝对坐标。</summary>
    public Rect ContentInk => ContentInkLocal.Width <= 0 && ContentInkLocal.Height <= 0 ? default : ContentInkLocal.Offset(Border.X, Border.Y);

    /// <summary>录制缓存时是否以边框盒原点为局部原点（否则按绝对坐标录制，见 RenderPipeline.PaintUnit）与当时的原点。</summary>
    public bool CacheLocalOrigin
    {
        get => (_cacheFlags & CacheFlagAbsoluteOrigin) == 0;
        set => _cacheFlags = (byte)(value ? _cacheFlags & ~CacheFlagAbsoluteOrigin : _cacheFlags | CacheFlagAbsoluteOrigin);
    }

    public Point CacheOrigin;

    /// <summary>
    /// 缓存的列表里有按绝对坐标录制、平移后不能与整树重建逐位相同的内容：变换、clip-path、背景滤镜、带输入范围的滤镜图层，
    /// 或合成了按绝对坐标录制（变换之内）的单元（见 RenderPipeline.PaintUnit 的 _absoluteContentSerial）。
    /// 子盒偏移只有末位噪声时，这样的单元不能当作「只是平移」而复用（RenderPipeline.OnOffsetNoise）。
    /// </summary>
    public bool CacheAbsoluteContent
    {
        get => (_cacheFlags & CacheFlagAbsoluteContent) != 0;
        set => _cacheFlags = (byte)(value ? _cacheFlags | CacheFlagAbsoluteContent : _cacheFlags & ~CacheFlagAbsoluteContent);
    }

    /// <summary>
    /// 缓存的列表里含有 <c>background-attachment: fixed</c>（自身或子树内）：背景定位相对视口固定，
    /// 盒原点或视口范围变化时不能平移复用，必须重录。
    /// </summary>
    public bool CacheFixedBackground
    {
        get => (_cacheFlags & CacheFlagFixedBackground) != 0;
        set => _cacheFlags = (byte)(value ? _cacheFlags | CacheFlagFixedBackground : _cacheFlags & ~CacheFlagFixedBackground);
    }

    // 三个缓存标志共用一个字节（不增加对象大小）
    const byte CacheFlagAbsoluteOrigin = 1, CacheFlagAbsoluteContent = 2, CacheFlagFixedBackground = 4;
    byte _cacheFlags;

    public override string ToString() => "RenderBox(" + Element + ", " + Kind + ")";
}
