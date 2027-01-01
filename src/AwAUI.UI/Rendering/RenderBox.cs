using AwAUI.Css;
using AwAUI.Css.Animation;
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
/// 直接继承 <see cref="AwAUI.Css.Selectors.StyleElement"/> 省去每个元素的独立适配器对象，
/// 并将低频的伪元素 / 容器查询 / 滚动槽 / 层叠列表 / 替换内容 / DisplayList 缓存拆入按需分配的附加对象。只在 UI 线程上访问。
/// </summary>
internal sealed partial class RenderBox : AwAUI.Css.Selectors.StyleElement
{
    RenderBox(Element element) => Element = element;

    public static RenderBox Get(Element e) => e.Render ??= new RenderBox(e);

    public readonly Element Element;

    RenderPipeline? _pipeline;

    public RenderBox GetView(RenderPipeline pipeline)
    {
        _pipeline = pipeline;
        return this;
    }

    // ---------------- 标志位压缩（所有 bool / byte 枚举共占单个 uint，节省 ~12 B/盒）
    // bit 0: RestyleSubtree, bit 1: RestyleChildren, bit 2: RestyleChildSubtrees, bit 3: LayoutStyleDirty,
    // bit 4: InlineBoundsStale, bit 5: HasBox, bit 6: ClipEscape, bit 7: MarkerStale,
    // bits 8-10: Kind (BoxKind 0..4), bits 11-13: FlowRole (0..4), bits 14-15: MonotonicChildAxis (0..2),
    // bits 16-19: PaintChurn (连续帧缓存失效计数 0..15，用于高频变动元素自适应平铺直录)
    uint _flags = FlagLayoutStyleDirty;

    /// <summary>连续绘制帧缓存失效次数（0..15）：达到阈值时暂时退回父单元平铺直录，避免高频变动元素每帧白白分配短命 DisplayList。</summary>
    public byte PaintChurn
    {
        get => (byte)((_flags >> 16) & 0xFu);
        set => _flags = (_flags & ~(0xFu << 16)) | (((uint)value & 0xFu) << 16);
    }
    const uint FlagRestyleSubtree = 1u << 0;
    const uint FlagRestyleChildren = 1u << 1;
    const uint FlagRestyleChildSubtrees = 1u << 2;
    const uint FlagLayoutStyleDirty = 1u << 3;
    const uint FlagInlineBoundsStale = 1u << 4;
    const uint FlagHasBox = 1u << 5;
    const uint FlagClipEscape = 1u << 6;
    const uint FlagMarkerStale = 1u << 7;
    const uint FlagCompositeQueued = 1u << 20;
    const uint FlagDeferredChildMaps = 1u << 21;
    const uint FlagHiddenSettled = 1u << 22;
    const uint FlagPendingTranslation = 1u << 23;
    const uint FlagLiveTextQueued = 1u << 24;
    const uint FlagInlineStyleOnlyDirty = 1u << 25;
    const uint FlagInkDirty = 1u << 26;
    const uint FlagPlainDecoration = 1u << 27;
    const uint FlagPlainFlow = 1u << 28;
    const uint FlagWidthVariant = 1u << 29;
    const uint FlagWidthDelta = 1u << 30;

    // WidthVariant 证明快路径的计算值只有 width 叠加在 BaseStyleNoInline 上；
    // WidthDelta 还要求旧映射属于同一基础样式。任何其他写入都使证明失效。
    internal bool WidthVariant => (_flags & FlagWidthVariant) != 0;
    internal bool WidthDelta => (_flags & FlagWidthDelta) != 0;
    internal void NoteWidthVariant(bool delta) => _flags |= FlagWidthVariant | (delta ? FlagWidthDelta : 0);

    // 只记当前样式的静态属性。滚动、槽、父盒透视等可变条件仍逐帧检查。
    internal bool HasPlainFlowStyle => (_flags & FlagPlainFlow) != 0;
    internal void NotePlainFlowStyle() => _flags |= FlagPlainFlow;
    internal bool CanPaintPlainFlow => _effects is null && Element._scroll is null && !Element.HasVisualSlotOrOverride
        && Layout is not ({ TableCellClipped: true } or { CollapsedBorders: not null });

    // 仅缓存不可变样式的形状判断。颜色、可见性与命中测试仍随每次绘制更新。
    internal bool HasPlainDecoration => (_flags & FlagPlainDecoration) != 0;
    internal void NotePlainDecoration() => _flags |= FlagPlainDecoration;

    /// <summary>几何更新导致本盒或后代墨迹需在局部重排后的 <c>ComputeInk</c> 中刷新（不作废录制缓存）。</summary>
    internal bool InkDirty
    {
        get => (_flags & FlagInkDirty) != 0;
        set => _flags = value ? _flags | FlagInkDirty : _flags & ~FlagInkDirty;
    }

    /// <summary>本元素的 Style 脏标记仅由内联样式文本变化引起（选择器输入与结构均未变）。</summary>
    internal bool InlineStyleOnlyDirty
    {
        get => (_flags & FlagInlineStyleOnlyDirty) != 0;
        set => _flags = value ? _flags | FlagInlineStyleOnlyDirty : _flags & ~FlagInlineStyleOnlyDirty;
    }

    /// <summary>不含内联样式的基础计算样式缓存（仅用于动态内联样式增量直用快路径）。</summary>
    internal ComputedStyle? BaseStyleNoInline;
    internal ComputedStyle? BaseStyleParent;
    internal long BaseStyleGen;
    internal LayoutStyle? OwnedDynamicLayoutStyle;

    /// <summary>本元素是否已排入 <see cref="UIRoot"/> 的纯合成脏队列（O(1) 去重）。</summary>
    public bool CompositeQueued
    {
        get => (_flags & FlagCompositeQueued) != 0;
        set => _flags = value ? _flags | FlagCompositeQueued : _flags & ~FlagCompositeQueued;
    }

    /// <summary>本元素是否已排入 <see cref="UIRoot"/> 的动态文本脏队列（O(1) 去重）。</summary>
    public bool LiveTextQueued
    {
        get => (_flags & FlagLiveTextQueued) != 0;
        set => _flags = value ? _flags | FlagLiveTextQueued : _flags & ~FlagLiveTextQueued;
    }

    /// <summary>本元素当前是否绑定了可原位更新的动态文本字形槽。</summary>
    internal bool HasLiveTextSlot => Paragraph is { LiveTextSlotId: > 0 };

    // ---------------- 样式

    /// <summary>计算样式；文本节点与父元素共享同一实例。</summary>
    ComputedStyle? _style;
    public ComputedStyle? Style
    {
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        get => (_flags & FlagPendingTranslation) != 0 ? MaterializePendingTranslation() : _style;
        set
        {
            _style = value;
            _flags &= ~(FlagPendingTranslation | FlagPlainDecoration | FlagPlainFlow | FlagWidthVariant | FlagWidthDelta);
            if (_effects is { } fx)
            {
                fx.PendingTranslation = null;
                fx.Leaf = null;
            }
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    ComputedStyle? MaterializePendingTranslation()
    {
        _flags &= ~FlagPendingTranslation;
        if (_effects?.PendingTranslation is { } transform)
        {
            _style = _style!.WithAnimatedTransform(transform);
            _effects.PendingTranslation = null;
        }
        return _style;
    }

    // 只有 transform 列表可被延迟。合成路径从这里读不变量，矩阵求值使用当前列表。
    internal ComputedStyle? TranslationBasis => _style;
    internal AwAUI.Css.Values.CssTransformList? PendingTranslation => (_flags & FlagPendingTranslation) != 0 ? _effects?.PendingTranslation : null;
    internal void DeferTranslation(AwAUI.Css.Values.CssTransformList transform)
    {
        Effects.PendingTranslation = transform;
        Effects.Style = null;
        _flags = (_flags & ~(FlagPlainFlow | FlagWidthVariant | FlagWidthDelta)) | FlagPendingTranslation;
    }

    // 仅更新已验证、几何未变的平移叶子。其余特效与参考盒沿用上一次完整绘制的结果。
    internal bool TryRefreshTranslation(float scale)
    {
        if (_effects is not { PendingTranslation: { } sample, Invisible: false, HasPerspectiveTransform: false,
                HasParentPerspective: false, HasVisualMatrix: false } fx || _style is not { } style
            || fx.Scale != scale || !fx.Border.Equals(Border) || sample.Functions is not { Count: 1 } functions)
            return false;

        var fn = functions[0];
        var reference = style.TransformBox is AwAUI.Css.Values.CssTransformBox.ContentBox or AwAUI.Css.Values.CssTransformBox.FillBox
            ? new Rect(ContentX, ContentY, ContentWidth, ContentHeight) : Border;
        var origin = style.TransformOrigin;
        float ox = reference.X + origin.X.Resolve(reference.Width), oy = reference.Y + origin.Y.Resolve(reference.Height);
        // 与 CssTransforms.GetTransform 的 -origin / transform / +origin 使用相同的单精度舍入。
        float x = (fn.X.Resolve(reference.Width) - ox) + ox;
        float y = (fn.Y.Resolve(reference.Height) - oy) + oy;
        if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(origin.Z) || fn.Z != 0) return false;

        fx.Transform = System.Numerics.Matrix3x2.CreateTranslation(x, y);
        fx.InverseTransform = System.Numerics.Matrix3x2.CreateTranslation(-x, -y);
        fx.LocalTransform3D = System.Numerics.Matrix4x4.CreateTranslation(x, y, 0);
        fx.HasLocalTransform3D = true;
        fx.HasEffects = fx.HasTransform = x != 0 || y != 0;
        fx.Style = style;
        return true;
    }

    internal AwAUI.Css.Cascade.StyleEngine.VariablePlan? VariablePlan;

    internal bool DeferredChildMaps
    {
        get => (_flags & FlagDeferredChildMaps) != 0;
        set => _flags = value ? _flags | FlagDeferredChildMaps : _flags & ~FlagDeferredChildMaps;
    }

    // A skipped terminal has no local variable definitions. Materialize the new map only
    // when queried or when this terminal becomes a parent. Never mutate a published style.
    // 只给正在做尺寸动画的叶子分配。静态样式继续用于结构判断，公开读取得到独立、不可变的样式。
    internal sealed class LeafAnimation
    {
        public CssAnimationValues Values;
        public LayoutNode.AnimatedSize OwnedLayout;
    }

    internal LeafAnimation? AnimatedLeaf => _effects?.Leaf;

    internal void ApplyLeafValues(in CssAnimationValues values)
    {
        var fx = Effects;
        var leaf = fx.Leaf;
        bool resized = leaf is null ? _style!.Width != values.Width || _style.Height != values.Height
            : leaf.Values.Width != values.Width || leaf.Values.Height != values.Height;
        (fx.Leaf ??= new LeafAnimation()).Values = values;
        fx.Style = null;
        Element.MarkDirty(resized ? ElementDirtyFlags.Layout | ElementDirtyFlags.Paint : ElementDirtyFlags.Paint);
    }

    internal ComputedStyle? MaterializeLeaf()
    {
        if (AnimatedLeaf is { } leaf) Style = leaf.Values.ToComputedStyle();
        return Style;
    }

    internal ComputedStyle? ObservableStyle()
    {
        MaterializeLeaf();
        if (Element.IsTextNode && Element.Parent?.Render is { } owner)
            return Style = owner.ObservableStyle();
        if (Style is { } style && !ReferenceEquals(VariablePlan, AwAUI.Css.Cascade.StyleEngine.VariablePlan.Recalculate)
            && Element.Parent?.Render is { DeferredChildMaps: true, Style: { } parent })
            Style = style.WithInheritedMap(parent.CustomProperties);
        return Style;
    }

    /// <summary>上次样式计算时的 class 数组（元素每次修改 class 都换成新数组），用于算出变化的 class。</summary>
    public System.Collections.Generic.IReadOnlyList<string>? StyledClasses;

    /// <summary>选择器输入的变化可能影响后代的匹配（祖先组合器中用到了它）：整棵子树重算样式。</summary>
    public bool RestyleSubtree { get => (_flags & FlagRestyleSubtree) != 0; set => _flags = value ? _flags | FlagRestyleSubtree : _flags & ~FlagRestyleSubtree; }

    /// <summary>子节点结构变化而样式表用到了兄弟 / 结构伪类：所有直接子元素重算样式（<see cref="RestyleChildSubtrees"/> 时含其子树）。</summary>
    public bool RestyleChildren { get => (_flags & FlagRestyleChildren) != 0; set => _flags = value ? _flags | FlagRestyleChildren : _flags & ~FlagRestyleChildren; }

    public bool RestyleChildSubtrees { get => (_flags & FlagRestyleChildSubtrees) != 0; set => _flags = value ? _flags | FlagRestyleChildSubtrees : _flags & ~FlagRestyleChildSubtrees; }

    /// <summary>本帧样式差异中含布局类变化，需要重新映射 <see cref="LayoutStyle"/>。</summary>
    public bool LayoutStyleDirty { get => (_flags & FlagLayoutStyleDirty) != 0; set => _flags = value ? _flags | FlagLayoutStyleDirty : _flags & ~(FlagLayoutStyleDirty | FlagWidthDelta); }

    // ---------------- 布局

    public BoxKind Kind
    {
        get => (BoxKind)((_flags >> 8) & 7u);
        set => _flags = (_flags & ~(7u << 8)) | (((uint)value & 7u) << 8);
    }

    public LayoutNode? Layout;

    /// <summary>上次映射 <see cref="LayoutStyle"/> 所用的计算样式（引用相同则不必重新映射）。</summary>
    public ComputedStyle? MappedStyle;

    /// <summary>上次映射时的设备像素比（边框宽度按它对齐）。</summary>
    public float MappedScale;

    /// <summary>段落叶子的文本与测量。</summary>
    public TextParagraph? Paragraph;

    /// <summary>段落的元素区间表变了（重建或重排）：几何遍历要重新计算其中行内元素的 <see cref="Element.BoundingRect"/>。</summary>
    public bool InlineBoundsStale { get => (_flags & FlagInlineBoundsStale) != 0; set => _flags = value ? _flags | FlagInlineBoundsStale : _flags & ~FlagInlineBoundsStale; }

    /// <summary>上次同步时在父元素的行内格式化上下文中的角色（<see cref="RenderPipeline.FlowRole"/>；0 为未知或不在行内格式化上下文中）。</summary>
    public byte FlowRole
    {
        get => (byte)((_flags >> 11) & 7u);
        set => _flags = (_flags & ~(7u << 11)) | (((uint)value & 7u) << 11);
    }

    // ---------------- 绘制（本帧的绝对几何，逻辑像素，已对齐设备像素）

    /// <summary>绝对边框盒；display:none 或不生成盒时为空。</summary>
    public Rect Border;

    /// <summary>布局给出的内容盒左上角（绝对，未对齐）与宽度（未对齐，用于段落断行）。</summary>
    public float ContentX, ContentY, ContentWidth, ContentHeight;

    /// <summary>本帧是否生成了盒（祖先与自身都不是 display:none）。</summary>
    public bool HasBox
    {
        get => (_flags & FlagHasBox) != 0;
        set => _flags = value ? (_flags | FlagHasBox) & ~FlagHiddenSettled : _flags & ~FlagHasBox;
    }

    /// <summary>
    /// display:none 的根：它的整棵子树已经收起（没有盒、几何清零、缓存作废），之后也没有插入过带着旧盒的子树。
    /// 几何遍历据此不再每次重走保活的隐藏子树。重新得到盒，或有子树插入其中时清除。
    /// </summary>
    public bool HiddenSettled { get => (_flags & FlagHiddenSettled) != 0; set => _flags = value ? _flags | FlagHiddenSettled : _flags & ~FlagHiddenSettled; }

    /// <summary><see cref="MonotonicChildAxis"/> 的取值：0 无，1 纵向单调，2 横向单调。</summary>
    internal const byte MonotonicNone = 0, MonotonicVertical = 1, MonotonicHorizontal = 2;

    /// <summary>
    /// 常规流子盒墨迹是否沿主轴单调不减（用于绘制与命中测试的 O(log N + K) 二分剔除）：
    /// 0 = 无（退回线性扫描）；
    /// 1 = 纵向单调（所有直接子盒均非层叠常规流且 Ink.Top 与 Ink.Bottom 单调不减）；
    /// 2 = 横向单调（所有直接子盒均非层叠常规流且 Ink.Left 与 Ink.Right 单调不减）。
    /// </summary>
    public byte MonotonicChildAxis
    {
        get => (byte)((_flags >> 14) & 3u);
        set => _flags = (_flags & ~(3u << 14)) | (((uint)value & 3u) << 14);
    }

    /// <summary>
    /// 墨迹范围（绝对坐标）：自身边框盒连同阴影与轮廓的外扩、段落文本的溢出，以及全部后代的墨迹。
    /// 每次重绘前自底向上算出，与视口不相交的子树整体跳过录制。
    /// </summary>
    public Rect Ink;

    /// <summary>上次布局后的局部几何；变化时本元素（及包含它的录制单元）需要重录。</summary>
    public PaintGeometry Geometry;

    /// <summary>边框盒相对父元素边框盒的偏移；变化时父元素需要重录（本元素只在合成时平移）。</summary>
    public float OffsetX, OffsetY;

    /// <summary>最近一次被判定失效的绘制轮次（几何变化、层叠列表变化）；大于 <see cref="CacheSerial"/> 时缓存无效。</summary>
    public long DirtySerial;

    /// <summary>本轮已计入损伤区域（避免重复）。</summary>
    public long DamageSerial;

    /// <summary>
    /// 层叠上下文内有绝对 / 固定定位的后代，其包含块链跳过了本上下文外部裁剪链中的某个溢出裁剪祖先。
    /// </summary>
    public bool ClipEscape { get => (_flags & FlagClipEscape) != 0; set => _flags = value ? _flags | FlagClipEscape : _flags & ~FlagClipEscape; }

    /// <summary>本元素的 outside 标记需要按本元素的几何重新放置。</summary>
    public bool MarkerStale { get => (_flags & FlagMarkerStale) != 0; set => _flags = value ? _flags | FlagMarkerStale : _flags & ~FlagMarkerStale; }

    // ---------------- 按需分配的录制单元缓存（仅实际作为录制单元的元素分配；叶子文本与屏外元素为零开销）

    BoxCache? _cache;
    BoxCache CacheData => _cache ??= new BoxCache();

    sealed class BoxCache
    {
        public Graphics.DisplayList? List;
        public RenderPipeline.UnitHitCache? HitCache;
        public RenderPipeline.UnitLayerCache? LayerCache;
        public long Serial;
        public int Epoch;
        public Rect CullLocal;
        public Point Origin;
        public byte Flags; // bit 0: AbsoluteOrigin, bit 1: AbsoluteContent, bit 2: FixedBackground, bit 3: IsContext, bit 4: Complete
    }

    const byte CacheFlagAbsoluteOrigin = 1, CacheFlagAbsoluteContent = 2, CacheFlagFixedBackground = 4, CacheFlagIsContext = 8, CacheFlagComplete = 16;

    public Graphics.DisplayList? Cache
    {
        get => _cache?.List;
        set { if (_cache is not null || value is not null) CacheData.List = value; }
    }

    internal RenderPipeline.UnitHitCache? HitCache
    {
        get => _cache?.HitCache;
        set { if (_cache is not null || value is not null) CacheData.HitCache = value; }
    }

    internal RenderPipeline.UnitLayerCache? LayerCache
    {
        get => _cache?.LayerCache;
        set { if (_cache is not null || value is not null) CacheData.LayerCache = value; }
    }

    public bool CacheIsContext
    {
        get => _cache is { } c && (c.Flags & CacheFlagIsContext) != 0;
        set { if (_cache is not null || value) { var c = CacheData; c.Flags = (byte)(value ? c.Flags | CacheFlagIsContext : c.Flags & ~CacheFlagIsContext); } }
    }

    public long CacheSerial
    {
        get => _cache is { } c ? c.Serial : 0;
        set { if (_cache is not null || value != 0) CacheData.Serial = value; }
    }

    public int CacheEpoch
    {
        get => _cache is { } c ? c.Epoch : 0;
        set { if (_cache is not null || value != 0) CacheData.Epoch = value; }
    }

    public Rect CacheCullLocal
    {
        get => _cache is { } c ? c.CullLocal : default;
        set { if (_cache is not null || !value.Equals(default(Rect))) CacheData.CullLocal = value; }
    }

    public bool CacheComplete
    {
        get => _cache is { } c && (c.Flags & CacheFlagComplete) != 0;
        set { if (_cache is not null || value) { var c = CacheData; c.Flags = (byte)(value ? c.Flags | CacheFlagComplete : c.Flags & ~CacheFlagComplete); } }
    }

    public bool CacheLocalOrigin
    {
        get => _cache is null || (_cache.Flags & CacheFlagAbsoluteOrigin) == 0;
        set { if (_cache is not null || !value) { var c = CacheData; c.Flags = (byte)(value ? c.Flags & ~CacheFlagAbsoluteOrigin : c.Flags | CacheFlagAbsoluteOrigin); } }
    }

    public Point CacheOrigin
    {
        get => _cache is { } c ? c.Origin : default;
        set { if (_cache is not null || !value.Equals(default(Point))) CacheData.Origin = value; }
    }

    public bool CacheAbsoluteContent
    {
        get => _cache is { } c && (c.Flags & CacheFlagAbsoluteContent) != 0;
        set { if (_cache is not null || value) { var c = CacheData; c.Flags = (byte)(value ? c.Flags | CacheFlagAbsoluteContent : c.Flags & ~CacheFlagAbsoluteContent); } }
    }

    public bool CacheFixedBackground
    {
        get => _cache is { } c && (c.Flags & CacheFlagFixedBackground) != 0;
        set { if (_cache is not null || value) { var c = CacheData; c.Flags = (byte)(value ? c.Flags | CacheFlagFixedBackground : c.Flags & ~CacheFlagFixedBackground); } }
    }

    // ---------------- 按需分配的低频盒状态（伪元素、容器查询、滚动槽、层叠列表、行内流、替换内容、DevTools 覆盖）

    BoxRare? _rare;
    BoxRare Rare => _rare ??= new BoxRare();

    sealed class BoxRare
    {
        public Rect? LayerInk;
        public bool LayerInkOutgrown;
        public Rect? SlotCull;
        public string? InlineOverride;
        public InlineFlow? Flow;
        public byte AtomicAlign;
        public float AtomicShift;
        public AwAUI.Text.PlaceholderSize AtomicSize;
        public System.Collections.Generic.List<(RenderBox Box, int Z, int Order)>? Negative, Positive;
        public System.Collections.Generic.List<RenderBox>? Zero;
        public long LayerSerial = -1;
        public int CounterMark;
        public ReplacedContent? Replaced;
        // 原 ElementStyleView 的低频状态
        public GeneratedContentElement? Before, After, Marker;
        public ComputedStyle? PlaceholderStyle, SelectionStyle, QueryStyle;
        public float QueryWidth = float.NaN, QueryHeight = float.NaN;
        public float GutterRight, GutterBottom, GutterLeft;
        public bool AutoGutterX, AutoGutterY;
    }

    public string? InlineOverride
    {
        get => _rare?.InlineOverride;
        set { if (_rare is not null || value is not null) Rare.InlineOverride = value; }
    }

    public InlineFlow? Flow
    {
        get => _rare?.Flow;
        set { if (_rare is not null || value is not null) Rare.Flow = value; }
    }

    public byte AtomicAlign
    {
        get => _rare is { } r ? r.AtomicAlign : (byte)0;
        set { if (_rare is not null || value != 0) Rare.AtomicAlign = value; }
    }

    public float AtomicShift
    {
        get => _rare is { } r ? r.AtomicShift : 0f;
        set { if (_rare is not null || value != 0f) Rare.AtomicShift = value; }
    }

    public AwAUI.Text.PlaceholderSize AtomicSize
    {
        get => _rare is { } r ? r.AtomicSize : default;
        set { if (_rare is not null || !value.Equals(default(AwAUI.Text.PlaceholderSize))) Rare.AtomicSize = value; }
    }

    public System.Collections.Generic.List<(RenderBox Box, int Z, int Order)>? Negative
    {
        get => _rare?.Negative;
        set { if (_rare is not null || value is not null) Rare.Negative = value; }
    }

    public System.Collections.Generic.List<(RenderBox Box, int Z, int Order)>? Positive
    {
        get => _rare?.Positive;
        set { if (_rare is not null || value is not null) Rare.Positive = value; }
    }

    public System.Collections.Generic.List<RenderBox>? Zero
    {
        get => _rare?.Zero;
        set { if (_rare is not null || value is not null) Rare.Zero = value; }
    }

    public long LayerSerial
    {
        get => _rare is { } r ? r.LayerSerial : -1;
        set { if (_rare is not null || value != -1) Rare.LayerSerial = value; }
    }

    public int CounterMark
    {
        get => _rare is { } r ? r.CounterMark : 0;
        set { if (_rare is not null || value != 0) Rare.CounterMark = value; }
    }

    public ReplacedContent? Replaced
    {
        get => _rare?.Replaced;
        set { if (_rare is not null || value is not null) Rare.Replaced = value; }
    }

    internal GeneratedContentElement? Before
    {
        get => _rare?.Before;
        set { if (_rare is not null || value is not null) Rare.Before = value; }
    }

    internal GeneratedContentElement? After
    {
        get => _rare?.After;
        set { if (_rare is not null || value is not null) Rare.After = value; }
    }

    internal GeneratedContentElement? Marker
    {
        get => _rare?.Marker;
        set { if (_rare is not null || value is not null) Rare.Marker = value; }
    }

    internal ComputedStyle? PlaceholderStyle
    {
        get => _rare?.PlaceholderStyle;
        set { if (_rare is not null || value is not null) Rare.PlaceholderStyle = value; }
    }

    internal ComputedStyle? SelectionStyle
    {
        get => _rare?.SelectionStyle;
        set { if (_rare is not null || value is not null) Rare.SelectionStyle = value; }
    }

    internal float QueryWidth
    {
        get => _rare is { } r ? r.QueryWidth : float.NaN;
        set { if (_rare is not null || !float.IsNaN(value)) Rare.QueryWidth = value; }
    }

    internal float QueryHeight
    {
        get => _rare is { } r ? r.QueryHeight : float.NaN;
        set { if (_rare is not null || !float.IsNaN(value)) Rare.QueryHeight = value; }
    }

    internal ComputedStyle? QueryStyle
    {
        get => _rare?.QueryStyle;
        set { if (_rare is not null || value is not null) Rare.QueryStyle = value; }
    }

    internal float GutterRight
    {
        get => _rare is { } r ? r.GutterRight : 0f;
        set { if (_rare is not null || value != 0f) Rare.GutterRight = value; }
    }

    internal float GutterBottom
    {
        get => _rare is { } r ? r.GutterBottom : 0f;
        set { if (_rare is not null || value != 0f) Rare.GutterBottom = value; }
    }

    internal float GutterLeft
    {
        get => _rare is { } r ? r.GutterLeft : 0f;
        set { if (_rare is not null || value != 0f) Rare.GutterLeft = value; }
    }

    internal bool AutoGutterX
    {
        get => _rare is { } r && r.AutoGutterX;
        set { if (_rare is not null || value) Rare.AutoGutterX = value; }
    }

    internal bool AutoGutterY
    {
        get => _rare is { } r && r.AutoGutterY;
        set { if (_rare is not null || value) Rare.AutoGutterY = value; }
    }

    /// <summary>
    /// 最近一次按内容墨迹给离屏图层定界时的 <see cref="ContentInkLocal"/>；没有录制过这样的图层时为 null。
    /// 纯合成帧不重录图层，内容墨迹超出它时必须回退到标准绘制（见 RenderPipeline.RecomputeInkUpward）。
    /// </summary>
    internal Rect? LayerInk
    {
        get => _rare?.LayerInk;
        set { if (_rare is not null || value is not null) Rare.LayerInk = value; }
    }

    /// <summary>纯合成帧发现内容超出了 <see cref="LayerInk"/>（它已并入新墨迹）：下一次录制沿用并集，来回运动不会每个来回都重录。</summary>
    internal bool LayerInkOutgrown
    {
        get => _rare is { LayerInkOutgrown: true };
        set { if (_rare is not null || value) Rare.LayerInkOutgrown = value; }
    }

    /// <summary>
    /// 合成槽的内容录制（及登记命中表）时的剔除范围，相对边框盒原点；内容全部在范围内时为 null。
    /// 见 RenderPipeline.RecordSlotCull。
    /// </summary>
    internal Rect? SlotCull
    {
        get => _rare?.SlotCull;
        set { if (_rare is not null || value is not null) Rare.SlotCull = value; }
    }

    // ---------------- 几何与视觉效果（transform、filter、backdrop-filter、clip-path，见 RenderPipeline.Effects.cs）

    BoxEffects? _effects;

    BoxEffects Effects => _effects ??= new BoxEffects();

    internal void ClearEffects()
    {
        if (_effects is not { } fx) return;
        if (fx.VisualSlotId == 0 && !fx.HasVisualMatrix && !Element.HasVisualSlotOrOverride)
        {
            _effects = null;
            return;
        }
        fx.Style = null;
        fx.HasTransform = fx.HasPerspectiveTransform = fx.HasLocalTransform3D = fx.Invisible = fx.HasEffects = fx.HasParentPerspective = false;
        fx.Transform = System.Numerics.Matrix3x2.Identity;
        fx.InverseTransform = System.Numerics.Matrix3x2.Identity;
        fx.LocalTransform3D = System.Numerics.Matrix4x4.Identity;
        fx.Transform3D = System.Numerics.Matrix4x4.Identity;
        fx.InverseHomography = System.Numerics.Matrix4x4.Identity;
        fx.ParentStyle = null;
        fx.Filter = null;
        fx.BackdropFilter = null;
        fx.ClipPath = null;
        fx.Cached3DHitSpace = null;
    }

    public ComputedStyle? EffectsStyle
    {
        get => _effects?.Style;
        set { if (_effects is not null || value is not null) Effects.Style = value; }
    }

    public Rect EffectsBorder
    {
        get => _effects is { } fx ? fx.Border : default;
        set { if (_effects is not null || !value.Equals(default(Rect))) Effects.Border = value; }
    }

    public float EffectsScale
    {
        get => _effects is { } fx ? fx.Scale : 0f;
        set { if (_effects is not null || value != 0f) Effects.Scale = value; }
    }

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

    public bool HasPerspectiveTransform
    {
        get => _effects is { } fx && fx.HasPerspectiveTransform;
        set { if (_effects is not null || value) Effects.HasPerspectiveTransform = value; }
    }

    public System.Numerics.Matrix4x4 Transform3D
    {
        get => _effects is { } fx ? fx.Transform3D : System.Numerics.Matrix4x4.Identity;
        set { if (_effects is not null || value != System.Numerics.Matrix4x4.Identity) Effects.Transform3D = value; }
    }

    public System.Numerics.Matrix4x4 InverseHomography
    {
        get => _effects is { } fx ? fx.InverseHomography : System.Numerics.Matrix4x4.Identity;
        set { if (_effects is not null || value != System.Numerics.Matrix4x4.Identity) Effects.InverseHomography = value; }
    }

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

    public bool EffectsInvisible
    {
        get => _effects is { } fx && fx.Invisible;
        set { if (_effects is not null || value) Effects.Invisible = value; }
    }

    public Graphics.Filter? Filter
    {
        get => _effects?.Filter;
        set { if (_effects is not null || value is not null) Effects.Filter = value; }
    }

    public Graphics.Filter? BackdropFilter
    {
        get => _effects?.BackdropFilter;
        set { if (_effects is not null || value is not null) Effects.BackdropFilter = value; }
    }

    public Graphics.VectorPath? ClipPath
    {
        get => _effects?.ClipPath;
        set { if (_effects is not null || value is not null) Effects.ClipPath = value; }
    }

    public bool HasEffects
    {
        get => _effects is { } fx && fx.HasEffects;
        set { if (_effects is not null || value) Effects.HasEffects = value; }
    }

    sealed class BoxEffects
    {
        public LeafAnimation? Leaf;
        public ComputedStyle? Style;
        public Rect Border;
        public float Scale;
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
        public HitSpace? Cached2DHitSpace;
        public HitSpace? Cached3DHitSpace;
        // 间接合成槽（design/39 D82/D83）：仅存在 VisualOverride / BindVisual 时使用
        public uint VisualSlotId;
        public uint VisualSlotGeneration;
        public bool HasVisualMatrix;
        public System.Numerics.Matrix3x2 VisualMatrix = System.Numerics.Matrix3x2.Identity;
        public System.Numerics.Matrix3x2 VisualInverseMatrix = System.Numerics.Matrix3x2.Identity;
        public float VisualOpacity = 1f;
        public long VisualRecordedPaintSerial;
        // CSS 平移与应用的 VisualOverride 使用不同的槽，不能改变元素的层叠上下文。
        public uint TranslationSlot;
        public AwAUI.Css.Values.CssTransformList? PendingTranslation;
        public long TranslationSerial;
    }

    internal uint TranslationSlot
    {
        get => _effects?.TranslationSlot ?? 0;
        set => Effects.TranslationSlot = value;
    }

    internal long TranslationSerial
    {
        get => _effects?.TranslationSerial ?? 0;
        set => Effects.TranslationSerial = value;
    }

    internal bool HasVisualSlot => _effects is { VisualSlotId: > 0 };

    internal uint VisualSlotId
    {
        get => _effects is { } fx ? fx.VisualSlotId : 0u;
        set { if (_effects is not null || value != 0u) Effects.VisualSlotId = value; }
    }

    internal uint VisualSlotGeneration
    {
        get => _effects is { } fx ? fx.VisualSlotGeneration : 0u;
        set { if (_effects is not null || value != 0u) Effects.VisualSlotGeneration = value; }
    }

    internal bool HasVisualMatrix
    {
        get => _effects is { HasVisualMatrix: true };
        set { if (_effects is not null || value) Effects.HasVisualMatrix = value; }
    }

    internal System.Numerics.Matrix3x2 VisualMatrix
    {
        get => _effects is { } fx ? fx.VisualMatrix : System.Numerics.Matrix3x2.Identity;
        set { if (_effects is not null || value != System.Numerics.Matrix3x2.Identity) Effects.VisualMatrix = value; }
    }

    internal System.Numerics.Matrix3x2 VisualInverseMatrix
    {
        get => _effects is { } fx ? fx.VisualInverseMatrix : System.Numerics.Matrix3x2.Identity;
        set { if (_effects is not null || value != System.Numerics.Matrix3x2.Identity) Effects.VisualInverseMatrix = value; }
    }

    internal float VisualOpacity
    {
        get => _effects is { } fx ? fx.VisualOpacity : 1f;
        set { if (_effects is not null || value != 1f) Effects.VisualOpacity = value; }
    }

    internal long VisualRecordedPaintSerial
    {
        get => _effects is { } fx ? fx.VisualRecordedPaintSerial : 0;
        set { if (_effects is not null || value != 0) Effects.VisualRecordedPaintSerial = value; }
    }

    internal HitSpace? Cached2DHitSpace => _effects?.Cached2DHitSpace;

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

    internal HitSpace Reuse2DHitSpace(HitSpace? parent, in System.Numerics.Matrix3x2 inverse, bool hasInverse,
        Rect parentClip, in RoundRect parentClipShape, Graphics.VectorPath? clipPath)
    {
        var fx = Effects;
        if (fx.Cached2DHitSpace is { } existing)
        {
            existing.Reset2D(parent, in inverse, hasInverse, parentClip, in parentClipShape, clipPath);
            return existing;
        }
        var created = new HitSpace(parent, in inverse, hasInverse, parentClip, in parentClipShape, clipPath);
        fx.Cached2DHitSpace = created;
        return created;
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
    /// 内容墨迹：自身与全部后代的墨迹之并，位于元素自己（未变换）的坐标空间，未计入滤镜外扩，<b>相对边框盒原点</b>保存。
    /// </summary>
    public Rect ContentInkLocal;

    /// <summary><see cref="ContentInkLocal"/> 的绝对坐标。</summary>
    public Rect ContentInk => ContentInkLocal.Width <= 0 && ContentInkLocal.Height <= 0 ? default : ContentInkLocal.Offset(Border.X, Border.Y);

    public override string ToString() => "RenderBox(" + Element + ", " + Kind + ")";
}
