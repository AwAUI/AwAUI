using System;
using System.Collections.Generic;
using AwAUI.Css;
using AwAUI.Css.Values;
using AwAUI.Layout;
using AwAUI.Text;

namespace AwAUI.UI;

// 行内格式化上下文第 0 期（design/27 §3.1、§3.2、§3.6）。只在 RenderPipeline.InlineFormattingEnabled 开启时生效：
//
//   - 盒的角色按计算后的 display 判定（块级化已在样式阶段完成）：块容器（block / flow-root / list-item / inline-block /
//     table-cell / table-caption / -webkit-box ...）是行内格式化上下文的根；它的子节点中 display: inline 的元素与文本节点是
//     行内内容，不生成布局节点；块级盒照常是块流中的盒；display: none 与绝对 / 固定定位的盒不打断行内内容。
//   - 原子行内级盒（第 1 期：inline-block / inline-flex / inline-grid / inline-table、行内级的替换元素与 text / input）不打断行内内容：
//     在匿名段落中是一个占位（ParagraphBuilder.AddPlaceholder），对齐方式与基线偏移来自 vertical-align；自身照常有盒与布局节点，
//     布局节点是匿名段落节点（Display.InlineContent）的子节点，尺寸与基线由布局引擎测量后经 TextParagraph 更新占位（不重新整形），
//     位置取 TextLayout.GetPlaceholderRect。在盒树中它排在所在匿名段落之后（RenderBox.Flow，树序），所以绘制、命中、层叠、损伤与
//     块级盒相同；几何遍历把匿名段落的偏移累加到它的布局位置上（AdjustForInlineContent）。
//   - 连续的行内内容组成一个匿名段落（AnonymousBlockElement，BoxKind.AnonymousText）。块流不做外边距折叠、匿名块没有盒属性，
//     所以「匿名块」与其中唯一的「匿名段落」合为一个布局节点；块容器只有行内内容时它就是唯一的布局子节点。
//     只含可折叠空白的片段不生成匿名段落（CSS 2.1 §9.2.2.1）。
//   - 块中行内（CSS 2.1 §9.2.1.1）：行内元素里的块级后代结束当前匿名段落、作为容器的盒树子节点插入，之后的内容进入新的
//     匿名段落，仍未结束的行内元素在新段落中重新压入样式（续段）。
//   - 容器的盒树子节点（匿名段落与块级盒，树序）记录在 RenderBox.Flow；几何、墨迹、绘制、层叠、损伤与文本选择的遍历经
//     BoxChildrenOf 使用它。行内元素自身没有盒：BoundingRect 取元素区间的选区矩形之并，命中测试按字符偏移查元素区间表。
//
// 第 2 期（行内盒的起止间距、背景 / 边框 / 阴影 / outline 按片段绘制、片段几何与命中）见 RenderPipeline.InlineDecorations.cs。
// 未做（后续各期）：行内级的 ::before / ::after 之外的原子伪元素（inline-block 的伪元素仍是块级布局子节点）。

/// <summary>
/// 匿名块（CSS 2.1 §9.2.1.1）：块容器中一段连续行内级内容生成的盒，帧管线私有。与 <see cref="GeneratedContentElement"/> 一样，
/// <see cref="Element.Parent"/> 是容器（继承、包含块、裁剪与祖先判断都经过它），但不在容器的 <see cref="Element.Children"/> 中，
/// 协调器、选择器、焦点、DevTools 的元素树与无障碍树都看不到它。它的盒是一个匿名段落叶子（<see cref="BoxKind.AnonymousText"/>，
/// 样式取容器），由容器的录制单元绘制（与裸文本相同）。
/// </summary>
internal sealed class AnonymousBlockElement : Element
{
    public AnonymousBlockElement(Element container) : base("::anonymous")
    {
        _parent = container;
        _root = container._root;
        // 脏标记只由帧管线在重建段落时打上（MarkDirtyQuiet），帧末随容器一起清除
        ClearDirty(ElementDirtyFlags.All);
    }

    /// <summary>
    /// 上次构建时本段之前最近的块级盒与本段的第一个行内节点：段落的内容没有任何脏标记时，只有这两者都相同才能沿用上次的段落
    /// （否则是前面的片段增减后序号错位，复用了别的片段的匿名块）。
    /// </summary>
    internal Element? KeyBlock, KeyFirst;

    public override string ToString() => _parent + "::anonymous";
}

/// <summary>
/// 行内格式化上下文根（块容器）的盒树子节点（见 <see cref="RenderBox.Flow"/>）。每个块容器都有一个：各个列表按需分配，
/// 只有块级子元素的容器（最常见的布局容器）只占这个对象本身。
/// </summary>
internal sealed class InlineFlow
{
    /// <summary>没有匿名块的容器共用的空列表（只读使用；添加经 <see cref="AddAnonymous"/>）。</summary>
    static readonly List<AnonymousBlockElement> s_noAnonymous = new();

    public InlineFlow(Element container) => Container = container;

    public readonly Element Container;

    /// <summary>上次计算边界时被块级后代拆开的行内元素（块中行内）；没有时为 null。</summary>
    public List<Element>? SplitElements;

    /// <summary>拆开的行内元素的边界待在布局阶段末尾重算。</summary>
    public bool SplitPending;

    /// <summary>
    /// 自己保存的盒树子节点列表；为 null 时盒树子节点与容器的元素子节点完全相同（没有行内内容，子元素都是块级或脱离常规流的盒），
    /// 不另存列表。
    /// </summary>
    public List<Element>? OwnBoxes;

    /// <summary>盒树子节点：匿名段落与块级盒（含块中行内拆出的块级后代），按树序。</summary>
    public IReadOnlyList<Element> Boxes => OwnBoxes ?? Container.Children;

    /// <summary>容器是否有不同于元素子节点的盒树子节点或匿名段落（只有块级 / 脱离常规流子元素的容器为 false）。</summary>
    public bool HasInlineContent => OwnBoxes is not null || Anonymous.Count > 0;

    /// <summary>容器的匿名块，按树序（第 i 个片段复用第 i 个）。</summary>
    public List<AnonymousBlockElement> Anonymous { get; private set; } = s_noAnonymous;

    public void AddAnonymous(AnonymousBlockElement anon)
    {
        if (ReferenceEquals(Anonymous, s_noAnonymous)) Anonymous = new List<AnonymousBlockElement>();
        Anonymous.Add(anon);
    }
}

/// <summary>
/// 行内格式化开启时（<see cref="RenderPipeline.InlineFormattingEnabled"/>）附加的默认样式（HTML 渲染一节的 UA 样式中常用的部分），以 UserAgent 来源
/// 加入级联（随 <see cref="DefaultStyleSheet"/>：管线不含默认样式表时也不加入）。
/// <para>
/// 只在开启时加入：关闭时这些标签保持 CSS 初始值 <c>display: inline</c>（收缩适应的盒、纵向堆叠）且没有任何外观，现有界面逐字节不变；
/// 开启后块级标签若仍是 <c>inline</c> 就会与文字同行，短语元素（<c>b / em / code / a</c> ...）则要像浏览器一样有可见的区别。
/// </para>
/// <para>
/// 取舍（每条规则都参与匹配，所以只收常用标签，且每条选择器都以标签为主体，能被 <c>SelectorIndex</c> 按标签分桶：其他元素只多一次字典查找，
/// 没有通配规则）：
/// <list type="bullet">
/// <item>块级的 display（HTML §15.3.3 / §15.3.6 / §15.3.7 / §15.3.10）。</item>
/// <item>短语元素（§15.3.4）：粗体、斜体、等宽、<c>small</c>、上下标、下划线 / 删除线、<c>mark</c>、<c>abbr[title]</c>、<c>q</c> 的引号。
/// 等宽字体不做浏览器的「monospace 默认字号 13px」怪癖（只在 font-family 恰为 monospace 时把 medium 换成 13px，依赖字体设置面板，
/// 这里没有）：等宽文字与周围文字同字号，等同于作者写了 <c>font-family: monospace, monospace</c>。<c>sub / sup</c> 的位置按
/// <see cref="TextStyleMapper.BaselineShiftOf"/> 的近似（父字号的 0.2 / 0.34 倍）。</item>
/// <item>链接（§15.3.4 的 <c>:link</c>）：只匹配带 <c>href</c> 的 <c>a</c>（不写裸的 <c>:any-link</c>，它会落入通配桶）；颜色用系统颜色
/// <c>LinkText / ActiveText</c>，随元素的 used color-scheme（浅色 / 深色）与强制颜色模式取值，不必写 <c>light-dark()</c>；
/// 没有访问历史，<c>:visited</c> 永不匹配，所以不写 VisitedText。</item>
/// <item>标题（§15.3.7）：<c>h1–h6</c> 的字号与字重（不做 <c>section h1</c> 之类按嵌套缩小的规则，浏览器也已移除）。<c>hr</c>（§15.3.11）：
/// 灰色 1px inset 边框与上下 0.5em 外边距（不写 <c>overflow: hidden</c>：没有浮动，它只会让 hr 多一个裁剪层）。<c>pre</c> 保留空白。</item>
/// <item>不补的：<c>p / h1–h6 / ul / ol / blockquote / figure / dl</c> 的上下外边距——块流不折叠外边距（design/27 §7 决策点 2），
/// 相邻块的外边距会叠加成浏览器的两倍，待决定外边距折叠后再加（对比见 InlineUserAgentStyleTests 的 margin-* 黄金图）。
/// 水平方向的缩进（<c>blockquote / figure</c> 两侧 40px、<c>dd</c> 起始侧 40px）不受折叠影响，照规范加上。
/// <c>br</c>：框架没有 br 元素的特殊处理（没有强制换行），不在这里模拟。</item>
/// </list>
/// Tailwind 的 preflight（作者来源）重置了其中大部分（<c>h1–h6</c>、<c>a</c>、<c>small</c>、<c>sub / sup</c>、<c>code</c> 等），使用它的界面不受影响。
/// </para>
/// </summary>
public static class InlineStyleSheet
{
    /// <summary>CSS 文本（HTML §15.3 渲染一节的 UA 样式，按上面的取舍裁剪）。</summary>
    public const string Text = """
        address, article, aside, blockquote, body, dd, details, dl, dt, fieldset, figcaption, figure, footer, form,
        h1, h2, h3, h4, h5, h6, header, hgroup, hr, html, legend, main, nav, p, pre, search, section, summary { display: block; }
        address, cite, dfn, em, i, var { font-style: italic; }
        b, strong { font-weight: bolder; }
        code, kbd, samp, pre, tt { font-family: monospace; }
        pre { white-space: pre; }
        small { font-size: smaller; }
        sub { vertical-align: sub; font-size: smaller; line-height: normal; }
        sup { vertical-align: super; font-size: smaller; line-height: normal; }
        u, ins { text-decoration: underline; }
        s, del, strike { text-decoration: line-through; }
        abbr[title] { text-decoration: dotted underline; }
        mark { background-color: Mark; color: MarkText; }
        q::before { content: open-quote; }
        q::after { content: close-quote; }
        a:any-link { color: LinkText; text-decoration: underline; cursor: pointer; }
        a:any-link:active { color: ActiveText; }
        h1 { font-size: 2em; font-weight: bold; }
        h2 { font-size: 1.5em; font-weight: bold; }
        h3 { font-size: 1.17em; font-weight: bold; }
        h4 { font-size: 1em; font-weight: bold; }
        h5 { font-size: 0.83em; font-weight: bold; }
        h6 { font-size: 0.67em; font-weight: bold; }
        hr { color: gray; border-style: inset; border-width: 1px; margin: 0.5em auto; }
        blockquote, figure { margin-inline: 40px; }
        dd { margin-inline-start: 40px; }
        """;

    static readonly Lazy<StyleSheet> s_sheet = new(() => StyleSheet.Parse(Text, "AwAUI inline-formatting stylesheet"));

    /// <summary>解析后的样式表（进程内共享，不可变，线程安全）。</summary>
    public static StyleSheet Sheet => s_sheet.Value;
}

public sealed partial class RenderPipeline
{
    bool _inlineFormatting;
    Css.Cascade.CascadeStyleSheet? _inlineSheet;

    /// <summary>
    /// 行内格式化上下文（design/27，第 0、1 期）：开启后盒的角色按计算后的 <c>display</c> 判定，块容器中的行内元素与文字同行排列
    /// （匿名块与匿名段落、块中行内拆分），行内元素可以单独被命中（悬停、点击、<c>cursor</c>、<c>:hover / :active</c>），
    /// 其 <see cref="Element.BoundingRect"/> 是文字区间的选区矩形之并。<c>span</c> 不再按标签特判。
    /// <para>
    /// 默认开启（可通过环境变量 <c>AWAUI_NEW_LAYOUT=0</c> 或显式设为 <c>false</c> 回退到旧行为：<c>display: inline</c> 的元素是收缩适应的盒、纵向堆叠）。
    /// 第 1 期起原子行内盒（<c>inline-block / inline-flex / inline-grid / inline-table</c>、图片、<c>svg</c>、行内级的 <c>text / input</c>、按钮）
    /// 与文字同行排列、按 <c>vertical-align</c> 对齐、随文字换行。第 2 期起行内元素在行内方向的外边距 / 边框 / 内边距参与排版，
    /// 背景、边框、<c>box-shadow</c> 与 <c>outline</c> 按行片段绘制（<c>box-decoration-break: slice</c>），几何与命中计入内边距与边框。
    /// </para>
    /// </summary>
    public bool InlineFormattingEnabled
    {
        get => _inlineFormatting;
        set
        {
            if (_inlineFormatting == value) return;
            _inlineFormatting = value;
            if (value && _includeDefaultStyleSheet) _inlineSheet = _engine.AddStyleSheet(InlineStyleSheet.Sheet, Css.Cascade.CascadeOrigin.UserAgent);
            else if (_inlineSheet is not null)
            {
                _engine.RemoveStyleSheet(_inlineSheet);
                _inlineSheet = null;
            }
            if (_includeDefaultStyleSheet) StyleSheetsChanged();
            // 盒树的生成方式变了：下一帧所有容器重新同步子节点、所有段落重建（与字体集合变化相同的强制路径）
            _forceParagraphRebuild = true;
            _forceRepaint = true;
            _cacheEpoch++;
            _damageAll = true;
            LayeringChanged();
            _root?.RootElement.MarkDirty(ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
            // inline-block 的布局映射随开关变化（Display.InlineBlock / 纵向 InlineFlex）：所有元素重新映射布局样式
            if (_root is { } root) MarkLayoutStylesDirty(root.RootElement);
        }
    }

    /// <summary>元素在盒树中的子节点：行内格式化上下文的根取 <see cref="RenderBox.Flow"/>，其余为元素子节点。</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal static List<Element> BoxChildrenOf(Element e) => e.Render?.Flow is { OwnBoxes: { } boxes } ? boxes : e._children;

    /// <summary>
    /// 计算后的 display 是否建立（或参与）行内格式化上下文的块容器：子节点中的行内内容组成匿名段落。flex / grid 容器（子元素已块级化，
    /// 连续文本是匿名项）、display: contents 与表格内部的结构盒（行、行组、列，由表格布局处理）不是。
    /// display: inline 的容器只出现在不建立行内上下文的父元素中（如 contents 之内），按收缩适应的块对待。
    /// </summary>
    static bool EstablishesInlineContext(ComputedStyle? s) => s is not null && s.Display switch
    {
        CssDisplay.Block or CssDisplay.FlowRoot or CssDisplay.ListItem or CssDisplay.InlineBlock or CssDisplay.TableCell
            or CssDisplay.TableCaption or CssDisplay.WebkitBox or CssDisplay.WebkitInlineBox or CssDisplay.Inline => true,
        _ => false,
    };

    /// <summary>行内格式化上下文中子元素的角色（记录在 <see cref="RenderBox.FlowRole"/>，0 表示未知）。</summary>
    internal enum FlowRole : byte
    {
        /// <summary>非原子行内盒：样式片段，内容并入匿名段落。</summary>
        Inline = 1,

        /// <summary>块级盒：结束当前匿名段落。</summary>
        Block,

        /// <summary>display: none 或绝对 / 固定定位：是盒树子节点，但不打断行内内容。</summary>
        OutOfFlow,

        /// <summary>原子行内级盒（第 1 期）：在匿名段落中是占位，布局节点是匿名段落节点的子节点。</summary>
        Atomic,
    }

    static FlowRole RoleOf(Element c, ComputedStyle? cs)
    {
        if (cs is not null && (cs.Display == CssDisplay.None || cs.Position is CssPosition.Absolute or CssPosition.Fixed)) return FlowRole.OutOfFlow;
        if (cs is not null && IsAtomicInline(c, cs)) return FlowRole.Atomic;
        // text 是独立的段落（相当于块级的 <p>）、input 自己排版、替换元素尺寸来自固有尺寸：块级时是块流中的盒
        if (c is TextElement or InputElement or ReplacedElement) return FlowRole.Block;
        // 还没有样式的元素（不应出现在布局阶段）按没有样式的行内片段处理，与段落内部的做法一致
        if (cs is null || cs.Display == CssDisplay.Inline) return FlowRole.Inline;
        return FlowRole.Block;
    }

    /// <summary>
    /// 原子行内级盒（CSS 2.1 §9.2.2）：inline-block / inline-flex / inline-grid / inline-table（-webkit-inline-box 同 inline-block），
    /// 以及 display: inline 的替换元素与自己排版的 text / input（它们不能拆成行内片段）。
    /// </summary>
    static bool IsAtomicInline(Element c, ComputedStyle cs) =>
        cs.Display is CssDisplay.InlineBlock or CssDisplay.InlineFlex or CssDisplay.InlineGrid or CssDisplay.InlineTable or CssDisplay.WebkitInlineBox
        || (cs.Display == CssDisplay.Inline && c is TextElement or InputElement or ReplacedElement);

    /// <summary>
    /// 原子行内盒的 vertical-align 映射为占位的对齐方式与自身的基线偏移（向上为正；sub / super / 长度 / 百分比，百分比相对自身的行高，
    /// 见 <see cref="TextStyleMapper.BaselineShiftOf"/>）。外层行内元素的偏移由调用方叠加。
    /// </summary>
    static PlaceholderAlignment AtomicAlignment(ComputedStyle cs, ComputedStyle? parent, out float ownShift)
    {
        ownShift = 0;
        switch (cs.VerticalAlign.Kind)
        {
            case CssVerticalAlignKind.Top: return PlaceholderAlignment.Top;
            case CssVerticalAlignKind.Bottom: return PlaceholderAlignment.Bottom;
            case CssVerticalAlignKind.Middle: return PlaceholderAlignment.Middle;
            case CssVerticalAlignKind.TextTop: return PlaceholderAlignment.TextTop;
            case CssVerticalAlignKind.TextBottom: return PlaceholderAlignment.TextBottom;
            default:
                ownShift = TextStyleMapper.BaselineShiftOf(cs, parent);
                return PlaceholderAlignment.Baseline;
        }
    }

    /// <summary>原子行内盒自身的占位对齐（不含外层偏移）与上次构建段落时不同。</summary>
    static bool AtomicKeyChanged(RenderBox cb, ComputedStyle? parent)
    {
        if (cb.Style is not { } cs) return false;
        var a = AtomicAlignment(cs, parent, out float shift);
        return (byte)a != cb.AtomicAlign || !shift.Equals(cb.AtomicShift);
    }

    /// <summary>不按 display 区分时元素的盒的种类（与关闭开关时的分类相同，只是 span 不再特判）。</summary>
    static BoxKind BoxKindOf(Element c) =>
        c is TextElement or InputElement ? BoxKind.Paragraph : c is ReplacedElement ? BoxKind.Replaced : BoxKind.Container;

    /// <summary>伪元素是否是容器行内内容的一部分（display: inline，不脱离常规流）。</summary>
    static bool IsInlineGenerated(GeneratedContentElement? g) =>
        g?.Render?.Style is { Display: CssDisplay.Inline } s && s.Position is not (CssPosition.Absolute or CssPosition.Fixed);

    /// <summary>
    /// 容器的行内内容（不含块级盒自身的子树）是否可能变化：行内子节点或其后代带布局 / 绘制标记（文字、样式、结构），
    /// 或者某个盒子节点的角色变了（display / position 变化；只是尺寸变化的块级子节点不需要重新组织行内内容）。
    /// </summary>
    static bool InlineContentDirty(Element e)
    {
        // 单调子盒序列只含常规盒。无行内片段且角色不可能改变时，改色不必再逐行检查。
        if ((e.DescendantDirtyFlags & ElementDirtyFlags.Layout) == 0
            && e.Render is { MonotonicChildAxis: not RenderBox.MonotonicNone, Flow.HasInlineContent: false }) return false;
        var ch = e.DirtyBranches ?? e.Children;
        for (int i = 0; i < ch.Count; i++)
        {
            var c = ch[i];
            var f = c.DirtyFlags | c.DescendantDirtyFlags;
            if ((f & (ElementDirtyFlags.Layout | ElementDirtyFlags.Paint)) == 0) continue;
            if (c.IsTextNode || c.Render is not { } cb || cb.Kind == BoxKind.Inline) return true;
            if ((c.DirtyFlags & ElementDirtyFlags.Layout) == 0) continue;
            var role = RoleOf(c, cb.Style);
            if ((byte)role != cb.FlowRole || BoxKindOf(c) != cb.Kind) return true;
            // 原子行内盒的 vertical-align 变了：占位样式变了（尺寸、内部的变化只经布局引擎更新占位尺寸，不重建段落）
            if (role == FlowRole.Atomic && AtomicKeyChanged(cb, e.Render?.Style)) return true;
        }
        return false;
    }

    // ------------------------------------------------------------ 盒树与匿名段落

    /// <summary>遍历中仍未结束的行内元素（[0] 是容器自身）。</summary>
    struct OpenInline
    {
        public Element Element;
        public int Index;
        public bool Pushed;
        public TextStyle? Style;
        public float FontSize;

        /// <summary>在当前片段的区间表中的下标；当前没有片段时为 -1。</summary>
        public int Range;

        /// <summary>元素自身带布局 / 绘制标记：它所在的每个片段（含续段）都要重建。</summary>
        public bool Dirty;

        /// <summary>行内盒在当前片段装饰表中的下标（第 2 期）；当前没有片段或没有样式时为 -1。</summary>
        public int Deco;

        /// <summary>元素建立图层（opacity / filter / mix-blend-mode，第 3 期，RenderPipeline.InlineEffects.cs）。</summary>
        public bool Effect;

        /// <summary>元素的图层组在当前片段组表中的下标；当前没有片段或不建立图层时为 -1。</summary>
        public int Group;
    }

    readonly List<OpenInline> _open = new();
    readonly List<InlineRange> _segRanges = new();
    List<Element> _flowBoxes = new();

    // 一次同步的状态（SyncInlineFlow 不会嵌套）
    Element _flowContainer = null!;
    InlineFlow _flow = null!;
    ComputedStyle _flowStyle = null!;

    /// <summary>匿名段落共用的段落样式：第一个片段开始时才建立（<see cref="BeginFlowParagraph"/>），没有行内内容的容器为 null。</summary>
    ParagraphStyle? _flowParagraphStyle;
    bool _flowDirty, _flowForce, _flowCarry, _flowBlockSeen, _flowHadSplit;
    Element? _flowLastBlock;
    int _flowAnonIndex, _flowParagraphs;
    GeneratedContentElement? _flowMarker;

    /// <summary>承载 inside 标记的段落：第一个匿名段落，或作为第一个在流内容的 text 段落（与关闭开关时相同）。</summary>
    Element? _flowMarkerHost;

    // 当前片段（匿名段落）
    readonly List<RenderBox> _segAtomics = new();
    readonly List<LayoutNode> _segAtomicNodes = new();
    readonly List<RenderBox> _reflowed = new();
    ParagraphBuilder? _seg;
    AnonymousBlockElement? _segAnon;
    int _segSlot;
    bool _segDirty, _segContent;
    Element? _segKeyBlock, _segKeyFirst;

    /// <summary>
    /// 同步行内格式化上下文根的盒树：按 display 判定每个子孙的角色，把连续的行内内容组成匿名段落（只重建内容有变化的），
    /// 更新 <see cref="RenderBox.Flow"/> 与布局子节点列表。容器自身的 ::before / ::after 与 inside ::marker 一并处理。返回重建的段落数。
    /// </summary>
    int SyncInlineFlow(Element e, RenderBox box, LayoutNode node, bool force)
    {
        var style = box.Style!;
        var flow = box.Flow ??= new InlineFlow(e);
        // 块级的 ::before / ::after 照旧作为布局子节点同步（先于段落状态的设置：构建它们的段落会改写共用的装饰栈）
        var (before, after) = GetGenerated(e);
        bool beforeInline = IsInlineGenerated(before), afterInline = IsInlineGenerated(after);
        int generatedParagraphs = 0;
        if (before is not null && !beforeInline) generatedParagraphs += SyncGenerated(before, force);
        if (after is not null && !afterInline) generatedParagraphs += SyncGenerated(after, force);
        _flowContainer = e;
        _flow = flow;
        _flowStyle = style;
        _flowForce = force;
        // 容器自身的布局类变化（结构、段落样式、伪元素、标记）：所有片段都按「可能变化」重建（内容没变时 Build 复用整形结果）。
        // 只影响绘制的变化（背景、边框、阴影）与文字无关；继承给文字的变化（颜色、装饰）已经标脏了各个行内节点
        _flowDirty = force || (e.DirtyFlags & ElementDirtyFlags.Layout) != 0;
        _flowCarry = _flowBlockSeen = _flowHadSplit = false;
        _flowLastBlock = null;
        _flowAnonIndex = _flowParagraphs = 0;
        var boxes = _flowBoxes;
        boxes.Clear();

        // 段落根的样式（段落样式、装饰传播栈）在第一个片段开始时才建立（BeginFlowParagraph）：只有块级子元素的容器（最常见的布局容器）
        // 不建段落样式，重新同步时不分配
        _flowParagraphStyle = null;
        _inlineDecorations.Clear();
        _inlineShifts.Clear();
        _open.Clear();
        _open.Add(new OpenInline { Element = e, Range = -1, Deco = -1, Group = -1 });

        var listMarker = _markers.Count > 0 ? GetMarker(e) : null;
        _flowMarker = listMarker is { Outside: false } ? listMarker : null;
        _flowMarkerHost = null;
        if (listMarker is { Outside: true, Host: { } oldHost })
        {
            // 改为 outside：原来承载标记的 text 段落去掉标记文字（匿名段落随容器的布局标记重建）
            if (oldHost is not AnonymousBlockElement) MarkHostDirty(oldHost);
            listMarker.Host = null;
        }

        // 行内元素与行内伪元素记录行内盒（起止间距与装饰，第 2 期）
        _decorateInline = true;
        if (before is not null)
        {
            if (beforeInline) FlowGenerated(before);
            // 在流内的块级 ::before 在所有内容之前：其后的内容不承载 inside 标记
            else if (before.Render?.Style is { } bs && bs.Display != CssDisplay.None && bs.Position is not (CssPosition.Absolute or CssPosition.Fixed))
                _flowBlockSeen = true;
        }
        WalkInlineContent();
        if (after is not null && afterInline) FlowGenerated(after);
        EndSegment();
        _decorateInline = false;

        // 不再使用的匿名块
        var anon = flow.Anonymous;
        for (int i = anon.Count - 1; i >= _flowAnonIndex; i--)
        {
            DropAnonymous(anon[i]);
            anon.RemoveAt(i);
        }
        // inside 标记：并入第一个匿名段落或 text 段落（它之前没有块级盒时），否则单独成为第一个块级布局子节点。
        // 匿名段落在本次同步中已按承载关系重建；text 段落要标脏才会加上 / 去掉标记文字
        if (_flowMarker is { } m)
        {
            var host = _flowMarkerHost;
            if (!ReferenceEquals(m.Host, host))
            {
                if (m.Host is not AnonymousBlockElement) MarkHostDirty(m.Host);
                m.Host = host;
                if (host is not AnonymousBlockElement) MarkHostDirty(host);
            }
            if (host is not null) HideMarkerBox(m);
        }

        // 块中行内：拆开的行内元素的边界由所有匿名段落共同决定，布局阶段末尾重算
        if ((_flowHadSplit || flow.SplitElements is { Count: > 0 }) && !flow.SplitPending)
        {
            flow.SplitPending = true;
            _splitPending.Add(flow);
        }

        // 盒树子节点：与元素子节点完全相同（只有块级 / 脱离常规流的子元素）时不另存列表（BoxChildrenOf 取元素子节点）；
        // 否则换成本次的列表（旧列表留作下次的缓冲）
        IReadOnlyList<Element> list;
        if (SameElements(boxes, e.Children))
        {
            flow.OwnBoxes = null;
            boxes.Clear();
            list = e.Children;
        }
        else
        {
            (flow.OwnBoxes, _flowBoxes) = (boxes, flow.OwnBoxes ?? new List<Element>());
            _flowBoxes.Clear();
            list = boxes;
        }

        var desired = _desiredChildren;
        desired.Clear();
        if (_flowMarker is { Host: null } standalone) AddGeneratedNode(standalone, desired);
        if (before is not null && !beforeInline) AddGeneratedNode(before, desired);
        for (int i = 0; i < list.Count; i++)
        {
            var lb = list[i].Render!;
            // 原子行内盒的布局节点是匿名段落节点的子节点（EndSegment）
            if (lb.FlowRole != (byte)FlowRole.Atomic) desired.Add(lb.Layout!);
        }
        if (after is not null && !afterInline) AddGeneratedNode(after, desired);
        // 表格布局同时开启时：子表格换成包装盒、散落的表格部件补匿名表格（与 SyncChildren 相同，见 RenderPipeline.Tables.cs）
        if (_tableLayout) FixupTableChildren(e, desired);
        ApplyDesiredChildren(node, desired);

        _flowMarker = null;
        _flowMarkerHost = null;
        _segPseudo = null;
        _letterPending = false;
        _flowContainer = null!;
        _flow = null!;
        _flowStyle = null!;
        _flowParagraphStyle = null;
        _flowLastBlock = null;
        _inlineDecorations.Clear();
        _inlineShifts.Clear();
        ReleaseSegmentScratch();
        return _flowParagraphs + generatedParagraphs;
    }

    /// <summary>
    /// 第一个片段开始时建立段落根的状态：段落根的样式与匿名文本相同（取容器的样式），装饰从容器（含）向上传播。
    /// 同一次同步中只调用一次，之前没有压入任何行内元素（行内元素与原子盒都先开始片段），所以装饰 / 偏移栈的底是段落根。
    /// </summary>
    ParagraphStyle BeginFlowParagraph()
    {
        var style = _flowStyle;
        _paragraphDecoration = DecorationInfo.Propagated(_flowContainer);
        var ts = _textStyles.Get(style, 1f, _paragraphDecoration);
        _paragraphDecoration = DecorationInfo.Combine(DecorationInfo.Of(style), _paragraphDecoration);
        System.Diagnostics.Debug.Assert(_inlineDecorations.Count == 0 && _inlineShifts.Count == 0);
        _inlineDecorations.Clear();
        _inlineDecorations.Push(_paragraphDecoration);
        _inlineShifts.Clear();
        _inlineShifts.Push(0);
        return _textStyles.GetParagraphStyle(style, ts, singleLine: false);
    }

    /// <summary>
    /// 清空片段构建缓冲（区间表、装饰表、图层组、原子盒与片段键）。这些缓冲跨调用复用，用完不清空会继续引用最后处理的元素、盒与样式，
    /// 让已经移除的子树（连同 RenderBox、段落与布局节点）不能回收。同步结束与布局树同步结束时调用。
    /// </summary>
    void ReleaseSegmentScratch()
    {
        _segRanges.Clear();
        _segDecos.Clear();
        _segGroups.Clear();
        _segGroup = -1;
        _segAtomics.Clear();
        _segAtomicNodes.Clear();
        _segKeyBlock = _segKeyFirst = null;
        _segAnon = null;
        _segPseudo = null;
        _letterPending = false;
    }

    static bool SameElements(List<Element> a, IReadOnlyList<Element> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (!ReferenceEquals(a[i], b[i])) return false;
        return true;
    }

    /// <summary>容器自身的行内 ::before / ::after：文字并入片段，自身不再有盒。</summary>
    void FlowGenerated(GeneratedContentElement g)
    {
        var gb = RenderBox.Get(g);
        if (gb.Kind != BoxKind.Inline)
        {
            DropBox(gb);
            gb.Kind = BoxKind.Inline;
            _flowCarry = true;
        }
        gb.Paragraph = null;
        if (g.Text.Length == 0)
        {
            g.LayoutDirty = g.PaintDirty = false;
            return;
        }
        BeginSegment(g);
        NoteGeneratedContent(g);
        AddGeneratedInline(g, _seg!, 0);
    }

    /// <summary>按树序遍历容器的子孙（显式栈，不受嵌套深度影响），行内内容追加到当前片段，块级盒结束片段。</summary>
    void WalkInlineContent()
    {
        var open = _open;
        var decos = _inlineDecorations;
        var shifts = _inlineShifts;
        while (open.Count > 0)
        {
            int top = open.Count - 1;
            var f = open[top];
            var ch = f.Element.Children;
            if (f.Index >= ch.Count)
            {
                if (top > 0)
                {
                    // 行内元素结束：::after、闭合区间、弹出样式
                    if (_generated.Count > 0 && GetGenerated(f.Element).After is { Text.Length: > 0 } ga)
                    {
                        BeginSegment(ga);
                        NoteGeneratedContent(ga);
                        AddGeneratedInline(ga, _seg!, top);
                        f = open[top];
                    }
                    if (f.Range >= 0)
                    {
                        var r = _segRanges[f.Range];
                        _segRanges[f.Range] = r.WithEnd(_seg!.Length, r.Split);
                    }
                    if (f.Group >= 0) EndInlineGroup(f.Group, _seg!.Length);
                    if (f.Pushed)
                    {
                        _seg?.Pop();
                        decos.Pop();
                        shifts.Pop();
                    }
                }
                open.RemoveAt(top);
                continue;
            }
            f.Index++;
            open[top] = f;
            var c = ch[f.Index - 1];
            var cb = RenderBox.Get(c);
            if (c is TextNodeElement t)
            {
                bool dirty = (c.DirtyFlags & (ElementDirtyFlags.Layout | ElementDirtyFlags.Paint)) != 0;
                if (BecomeInline(cb)) dirty = true;
                c.ClearDirty(ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
                if (t.Text.Length == 0 && _seg is null)
                {
                    // 空文本节点不开始片段（片段之外的它没有几何）
                    c.BoundingRect = default;
                    if (dirty) _flowCarry = true;
                    continue;
                }
                BeginSegment(c);
                if (dirty) _segDirty = true;
                int start = _seg!.Length;
                if (_letterPending) AddSegmentText(t.Text, _seg.CurrentStyle, f.Element.Render?.Style ?? _flowStyle, f.Element, top + 1);
                else _seg.AddText(t.Text);
                _segRanges.Add(new InlineRange(c, start, _seg.Length, top + 1, false));
                if (!_segContent && HasContent(t.Text)) _segContent = true;
                continue;
            }
            var cs = cb.Style;
            switch (RoleOf(c, cs))
            {
                case FlowRole.Inline:
                {
                    bool dirty = (c.DirtyFlags & (ElementDirtyFlags.Layout | ElementDirtyFlags.Paint)) != 0;
                    if (BecomeInline(cb)) dirty = true;
                    // 只清自身的标记：块中行内的块级后代的标记要留给盒树遍历（帧末统一清除）
                    c.ClearDirty(ElementDirtyFlags.Layout | ElementDirtyFlags.Paint, includeDescendantFlags: false);
                    BeginSegment(c);
                    if (dirty) _segDirty = true;
                    TextStyle? textStyle = null;
                    float fontSize = 0;
                    int deco = -1;
                    if (cs is not null)
                    {
                        var outer = decos.Peek();
                        // vertical-align（sub / super / 长度）：基线偏移随嵌套累加
                        float shift = shifts.Peek() + TextStyleMapper.BaselineShiftOf(cs, f.Element.Render?.Style);
                        textStyle = _textStyles.Get(cs, 1f, outer, shift);
                        // 行内盒：起止间距参与断行，背景 / 边框按片段绘制（RenderPipeline.InlineDecorations.cs）
                        deco = PushInlineBox(_seg!, c, c, cs, textStyle, top + 1, openStart: false);
                        if (_segDecos[deco].HasSpacing) _segContent = true;
                        decos.Push(DecorationInfo.Combine(DecorationInfo.Of(cs), outer));
                        shifts.Push(shift);
                        fontSize = cs.FontSize;
                        if (fontSize > _maxFontSize) _maxFontSize = fontSize;
                    }
                    int range = _segRanges.Count;
                    _segRanges.Add(new InlineRange(c, _seg!.Length, _seg.Length, top + 1, false, deco));
                    // opacity / filter / mix-blend-mode：元素与其内容成组绘制（第 3 期）
                    bool effect = cs is not null && IsInlineEffect(cs);
                    int group = effect ? BeginInlineGroup(c, cs!, _seg.Length, deco) : -1;
                    open.Add(new OpenInline { Element = c, Pushed = textStyle is not null, Style = textStyle, FontSize = fontSize, Range = range, Dirty = dirty, Deco = deco, Effect = effect, Group = group });
                    if (_generated.Count > 0 && GetGenerated(c).Before is { Text.Length: > 0 } gb)
                    {
                        NoteGeneratedContent(gb);
                        AddGeneratedInline(gb, _seg, top + 1);
                    }
                    break;
                }
                case FlowRole.Block:
                {
                    // 第一个在流内容是 text 段落：它承载 inside 标记（text 的行为不变）
                    if (_flowMarker is not null && !_flowBlockSeen && _flowMarkerHost is null && top == 0 && c is TextElement) _flowMarkerHost = c;
                    // 角色变了（行内 / 脱离常规流 → 块级）：它两侧的片段的内容都变了
                    if (AddFlowBox(c, cb, FlowRole.Block))
                    {
                        if (_seg is not null) _segDirty = true;
                        _flowCarry = true;
                    }
                    EndSegment();
                    _flowLastBlock = c;
                    _flowBlockSeen = true;
                    break;
                }
                case FlowRole.Atomic:
                {
                    // 原子行内盒：先开始片段（匿名块排在它之前），盒树中排在匿名块之后（绘制与命中顺序：段落文字、原子盒）
                    BeginSegment(c);
                    NoteNonTextContent();
                    if (AddFlowBox(c, cb, FlowRole.Atomic)) _segDirty = true;
                    var align = AtomicAlignment(cs!, f.Element.Render?.Style, out float own);
                    if ((byte)align != cb.AtomicAlign || !own.Equals(cb.AtomicShift))
                    {
                        cb.AtomicAlign = (byte)align;
                        cb.AtomicShift = own;
                        _segDirty = true;
                    }
                    // 外层行内元素的基线偏移（sub / super / 长度）随嵌套累加；顶部 / 底部对齐不使用偏移
                    float shift = align is PlaceholderAlignment.Top or PlaceholderAlignment.Bottom ? 0 : shifts.Peek() + own;
                    // 尺寸先用上次排版的结果（内容不变时整个段落与上次相同），布局引擎测量后再更新
                    var size = cb.AtomicSize;
                    _seg!.AddPlaceholder(new PlaceholderStyle(size.Width, size.Height, align, size.Baseline, shift));
                    _segAtomics.Add(cb);
                    _segContent = true;
                    break;
                }
                default:
                {
                    // 不打断行内内容；角色变了（行内 → 隐藏 / 绝对定位等）时所在片段的内容变了
                    if (AddFlowBox(c, cb, FlowRole.OutOfFlow))
                    {
                        if (_seg is not null) _segDirty = true;
                        else _flowCarry = true;
                    }
                    break;
                }
            }
        }
    }

    /// <summary>节点成为行内内容：原来有盒的（块级 → 行内）计入损伤并去掉盒。返回角色是否变了。</summary>
    bool BecomeInline(RenderBox b)
    {
        bool changed = b.FlowRole != (byte)FlowRole.Inline;
        b.FlowRole = (byte)FlowRole.Inline;
        if (b.Kind == BoxKind.Inline) return changed;
        DropBox(b);
        DropFlow(b);
        b.Kind = BoxKind.Inline;
        b.Paragraph = null;
        // 边界改由所在段落的元素区间给出（不在任何段落中时为空）；盒树变了，几何遍历全量执行一次
        b.Element.BoundingRect = default;
        _geometryStale = true;
        return true;
    }

    /// <summary>
    /// 盒树子节点：确定盒的种类与布局节点（种类变了时要重新映射样式、同步子节点）。块级盒插在当前片段之后（当前片段已结束），
    /// 脱离常规流的盒插在当前片段的匿名块之后。返回在行内格式化上下文中的角色是否变了。
    /// </summary>
    bool AddFlowBox(Element c, RenderBox cb, FlowRole role)
    {
        bool changed = cb.FlowRole != (byte)role;
        cb.FlowRole = (byte)role;
        // 角色变了（行内 → 盒、块级 ↔ 隐藏等）：新盒可能没有几何变化（隐藏、零尺寸），几何遍历全量执行一次，
        // 保证它（及原来作为行内内容的后代）的边界与隐藏状态得到更新
        if (changed) _geometryStale = true;
        var kind = BoxKindOf(c);
        if (cb.Kind != kind)
        {
            cb.Kind = kind;
            cb.LayoutStyleDirty = true;
            c.MarkDirtyQuiet(ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
        }
        cb.Layout ??= new LayoutNode { Owner = cb };
        _flowBoxes.Add(c);
        return changed;
    }

    /// <summary>开始一个片段（已有片段时什么也不做）：建构建器，分配匿名块，重新压入仍未结束的行内元素（续段）。</summary>
    void BeginSegment(Element? first)
    {
        if (_seg is not null) return;
        _seg = TextEngine.CreateParagraphBuilder(_flowParagraphStyle ??= BeginFlowParagraph());
        _segRanges.Clear();
        _segAtomics.Clear();
        _maxFontSize = _flowStyle.FontSize;
        _segDirty = _flowCarry;
        _flowCarry = false;
        _segContent = false;
        _segKeyBlock = _flowLastBlock;
        _segKeyFirst = first;
        var flow = _flow;
        var anon = _flowAnonIndex < flow.Anonymous.Count ? flow.Anonymous[_flowAnonIndex] : null;
        if (anon is null)
        {
            anon = new AnonymousBlockElement(_flowContainer);
            flow.AddAnonymous(anon);
        }
        _flowAnonIndex++;
        _segAnon = anon;
        // 容器的首行段落：::first-line / ::first-letter（RenderPipeline.FirstLine.cs）
        BeginSegmentPseudo();
        // 百分比间距相对包含块（容器的内容盒）宽度：取匿名段落上次排版的宽度，新的匿名段落取容器的
        BeginDecorations(anon.Render is { HasBox: true } ar ? ar.ContentWidth : PercentBasisOf(_flowContainer.Render));
        _segSlot = _flowBoxes.Count;
        _flowBoxes.Add(anon);
        // inside ::marker：列表项的第一个行内内容（之前没有块级盒）承载标记文字
        if (_flowMarker is { } marker && !_flowBlockSeen && _flowMarkerHost is null)
        {
            _flowMarkerHost = anon;
            if (!ReferenceEquals(marker.Host, anon) || marker.LayoutDirty || marker.PaintDirty) _segDirty = true;
            if (marker.Text.Length > 0) _segContent = true;
            AddGeneratedInline(marker, _seg);
        }
        // 块中行内的续段：仍未结束的行内元素在新段落中延续样式与区间
        var open = _open;
        for (int i = 1; i < open.Count; i++)
        {
            var o = open[i];
            // 续段：起始侧在前面的段落中（没有起始间距，起始侧开口）
            o.Deco = o.Pushed ? PushInlineBox(_seg, o.Element, o.Element, o.Element.Render!.Style!, o.Style!, i, openStart: true) : -1;
            o.Group = o.Effect ? BeginInlineGroup(o.Element, o.Element.Render!.Style!, 0, o.Deco) : -1;
            if (o.FontSize > _maxFontSize) _maxFontSize = o.FontSize;
            o.Range = _segRanges.Count;
            _segRanges.Add(new InlineRange(o.Element, 0, 0, i, true, o.Deco));
            _flowHadSplit = true;
            if (o.Dirty) _segDirty = true;
            open[i] = o;
        }
    }

    /// <summary>
    /// 结束当前片段：只含可折叠空白时丢弃；否则（内容可能变了时）构建段落。整形结果可以复用（只有颜色等变化）时不标脏布局节点。
    /// </summary>
    void EndSegment()
    {
        var builder = _seg;
        if (builder is null) return;
        _seg = null;
        // 仍未结束的行内元素（块中行内）：区间到段尾为止，续段在后面的片段中
        var open = _open;
        for (int i = open.Count - 1; i >= 1; i--)
        {
            var o = open[i];
            if (o.Group < 0) continue;
            EndInlineGroup(o.Group, builder.Length);
            o.Group = -1;
            open[i] = o;
        }
        for (int i = 1; i < open.Count; i++)
        {
            var o = open[i];
            if (o.Range < 0) continue;
            var r = _segRanges[o.Range];
            _segRanges[o.Range] = r.WithEnd(builder.Length, true);
            o.Range = -1;
            // 结束侧在后面的段落中：本段没有结束间距，结束侧开口
            if (o.Deco >= 0) OpenInlineBoxEnd(builder, o.Deco);
            o.Deco = -1;
            _flowHadSplit = true;
            open[i] = o;
        }
        var anon = _segAnon!;
        _segAnon = null;
        if (!_segContent)
        {
            // 只有可折叠的空白（或什么都没有）：不生成匿名段落（CSS 2.1 §9.2.2.1）；匿名块留给下一个片段
            _flowBoxes.RemoveAt(_segSlot);
            _flowAnonIndex--;
            if (ReferenceEquals(_flowMarkerHost, anon)) _flowMarkerHost = null;
            // 其中的行内元素没有几何；被拆开的元素若还在保留的段落中，布局阶段末尾按那些段落重算（SetSplitBounds）
            for (int i = 0; i < _segRanges.Count; i++) _segRanges[i].Element.BoundingRect = default;
            return;
        }
        var ab = RenderBox.Get(anon);
        anon._root = _flowContainer._root;
        ab.Kind = BoxKind.AnonymousText;
        ab.Style = _flowStyle;
        bool created = ab.Layout is null;
        var node = ab.Layout ??= new LayoutNode { Owner = ab };
        // 含原子行内盒的匿名段落是行内内容节点，原子盒的布局节点是它的子节点（表格布局开启时 inline-table 换成包装盒）
        var atomics = _segAtomics;
        var nodes = _segAtomicNodes;
        nodes.Clear();
        for (int i = 0; i < atomics.Count; i++)
        {
            var an = atomics[i].Layout!;
            // 原子盒换到了另一个匿名段落（片段增减后匿名块错位、移动到别的位置）：它相对新父节点的偏移可能与旧的相同，布局引擎不会因此
            // 标记几何变化，几何遍历全量执行一次（否则它的绝对位置停在旧的匿名段落上）
            var old = an.Parent;
            while (old is not null && old.Owner is not RenderBox) old = old.Parent;   // 表格包装盒等匿名节点
            if (old is not null && !ReferenceEquals(old, node)) _geometryStale = true;
            nodes.Add(an);
        }
        if (_tableLayout && nodes.Count > 0) FixupTableChildren(anon, nodes);
        ApplyDesiredChildren(node, nodes);
        var anonStyle = atomics.Count == 0 ? LayoutMapper.AnonymousText
            : _flowStyle.Direction == CssDirection.Rtl ? LayoutMapper.InlineContentRtl : LayoutMapper.InlineContent;
        if (!ReferenceEquals(node.Style, anonStyle)) node.Style = anonStyle;
        bool dirty = _segDirty || _flowDirty || created || ab.Paragraph is null || !SameAtomics(ab.Paragraph.Atomics, atomics)
                     || !ReferenceEquals(anon.KeyBlock, _segKeyBlock) || !ReferenceEquals(anon.KeyFirst, _segKeyFirst);
        anon.KeyBlock = _segKeyBlock;
        anon.KeyFirst = _segKeyFirst;
        if (!dirty) return;
        _flowParagraphs++;
        var previous = _flowForce ? null : ab.Paragraph?.PlainLayout;
        var tl = builder.Build(previous, out bool recolored);
        // 复用了整形结果（原文与片段的排版属性都相同，只换了颜色、占位样式等）：度量不变，布局缓存仍然有效
        bool layoutChange = !recolored;
        var para = ab.Paragraph;
        if (para is null) para = ab.Paragraph = new TextParagraph(tl, false);
        else para.IsEmpty = false;
        RenderBox[]? atomicArray = null;
        PlaceholderSize[]? sizes = null;
        // 承载 inside 图像标记的段落：标记图像是第 0 个占位（尺寸固定），原子盒的占位排在它之后（RenderPipeline.MarkerImages.cs）
        var markerImage = ReferenceEquals(_flowMarkerHost, anon) ? _flowMarker?.ImageUse : null;
        if (markerImage is not null && !layoutChange && !SameMarkerImageSlot(previous!, markerImage)) layoutChange = true;
        if (atomics.Count > 0)
        {
            atomicArray = atomics.ToArray();
            int lead = markerImage is not null ? 1 : 0;
            sizes = new PlaceholderSize[lead + atomicArray.Length];
            if (lead > 0) sizes[0] = MarkerImageSize(markerImage!);
            for (int i = 0; i < atomicArray.Length; i++) sizes[lead + i] = atomicArray[i].AtomicSize;
            // 占位的对齐或偏移变了（只换占位样式也复用整形结果）：行的度量变了，要重新排版
            if (!layoutChange && !SamePlaceholders(previous!, tl)) layoutChange = true;
        }
        para.SetLayout(tl, atomicArray, sizes);
        para.Box = ab;
        para.ReflowSink = _reflowed;
        if (!ReferenceEquals(node.Measure, para)) node.Measure = para;
        para.MaxFontSize = _maxFontSize;
        // 首行样式（第 3 期）：变了时度量随之变化；按上次的内容宽度先换上首行布局（几何遍历按最终宽度再换）
        if (UpdateFirstLine(para)) layoutChange = true;
        if (para.FirstLine is not null) para.ApplyFirstLine(ab.HasBox ? ab.ContentWidth : 0);
        UpdateRanges(ab, layoutChange);
        if (layoutChange) node.MarkDirty();
        anon.MarkDirtyQuiet(ElementDirtyFlags.Paint);
    }

    static bool SameAtomics(RenderBox[]? a, List<RenderBox> b)
    {
        int n = a?.Length ?? 0;
        if (n != b.Count) return false;
        for (int i = 0; i < n; i++)
            if (!ReferenceEquals(a![i], b[i])) return false;
        return true;
    }

    /// <summary>两个布局的占位样式（对齐与偏移；尺寸另由布局引擎更新）是否相同。</summary>
    static bool SamePlaceholders(TextLayout a, TextLayout b)
    {
        if (a.PlaceholderCount != b.PlaceholderCount) return false;
        for (int i = 0; i < a.PlaceholderCount; i++)
        {
            var x = a.GetPlaceholderStyle(i);
            var y = b.GetPlaceholderStyle(i);
            if (x.Alignment != y.Alignment || !x.BaselineShift.Equals(y.BaselineShift)) return false;
        }
        return true;
    }

    /// <summary>
    /// 换上本次记录的元素区间表。排版或区间变了的段落登记为待更新：几何遍历访问到它时重新计算行内元素的边界，
    /// 没有访问到的（几何不变）在布局阶段末尾补算（<see cref="FlushInlineBounds"/>）。
    /// </summary>
    void UpdateRanges(RenderBox b, bool layoutChange)
    {
        var para = b.Paragraph!;
        var old = para.Ranges;
        bool same;
        if (_segRanges.Count == 0)
        {
            same = old is null || old.Length == 0;
            if (!same) para.Ranges = null;
        }
        else
        {
            same = old is not null && old.Length == _segRanges.Count;
            for (int i = 0; same && i < old!.Length; i++)
            {
                var x = old[i];
                var y = _segRanges[i];
                same = ReferenceEquals(x.Element, y.Element) && x.Start == y.Start && x.End == y.End && x.Depth == y.Depth && x.Split == y.Split && x.Deco == y.Deco;
            }
            if (!same) para.Ranges = _segRanges.ToArray();
        }
        // 装饰表（第 2 期）：纵向内边距 / 边框只影响片段几何，排版不变时也要重算边界
        if (UpdateDecorations(b)) same = false;
        // 图层组（第 3 期）：只影响绘制
        UpdateEffects(b);
        if ((para.Ranges is { Length: > 0 } || !same) && (layoutChange || !same) && !b.InlineBoundsStale)
        {
            b.InlineBoundsStale = true;
            _inlineBoundsPending.Add(b);
        }
    }

    readonly List<RenderBox> _inlineBoundsPending = new();

    /// <summary>
    /// 布局阶段末尾（几何已是本帧的）：区间表或排版变了、但几何遍历没有访问到的段落（盒的位置与尺寸都没变）补算行内元素的边界。
    /// </summary>
    void FlushInlineBounds()
    {
        var pending = _inlineBoundsPending;
        if (pending.Count == 0 && _splitPending.Count == 0) return;
        for (int i = 0; i < pending.Count; i++)
        {
            var b = pending[i];
            if (!b.InlineBoundsStale) continue;
            if (b.HasBox && b.Element.IsAttached) SetInlineRangeBounds(b);
            else b.InlineBoundsStale = false;
        }
        pending.Clear();
        var flows = _splitPending;
        for (int i = 0; i < flows.Count; i++)
        {
            var f = flows[i];
            if (f.SplitPending && ReferenceEquals(f.Container.Render?.Flow, f) && f.Container.IsAttached) SetSplitBounds(f);
            f.SplitPending = false;
        }
        flows.Clear();
    }

    /// <summary>伪元素文字是否非空白内容；伪元素自身的布局 / 绘制变化已经标脏了原始元素。</summary>
    void NoteGeneratedContent(GeneratedContentElement g)
    {
        if (!_segContent && HasContent(g.Text)) _segContent = true;
        if (g.LayoutDirty || g.PaintDirty) _segDirty = true;
    }

    /// <summary>文字在段落的 white-space 下是否有不可折叠的内容（CSS Text 3 §4.1.1：可折叠空白不产生行内内容）。</summary>
    bool HasContent(string text)
    {
        if (text.Length == 0) return false;
        var ws = _flowStyle.WhiteSpace;
        bool collapseNewlines = ws is CssWhiteSpace.Normal or CssWhiteSpace.Nowrap;
        if (!collapseNewlines && ws != CssWhiteSpace.PreLine) return true;
        foreach (char ch in text)
        {
            if (ch is ' ' or '\t') continue;
            if (collapseNewlines && ch is '\n' or '\r' or '\f') continue;
            return true;
        }
        return false;
    }

    /// <summary>元素的盒不再存在（成为行内内容或匿名块被丢弃）：旧墨迹计入损伤，几何作废。</summary>
    void DropBox(RenderBox b)
    {
        if (b.HasBox)
        {
            DamageBox(b);
            InvalidateCache(b);
        }
        b.HasBox = false;
        b.Geometry = default;
        b.Ink = b.ContentInkLocal = default;
    }

    void DropAnonymous(AnonymousBlockElement anon)
    {
        anon.KeyBlock = anon.KeyFirst = null;
        if (anon.Render is { } ab)
        {
            DropBox(ab);
            ab.Layout?.Parent?.RemoveChild(ab.Layout);
            // 原子行内盒的布局节点（还没有被别的父节点取走的）放开
            ab.Layout?.ClearChildren();
            ReleaseInlineEffects(ab.Paragraph);
            ab.Paragraph = null;
        }
        anon._root = null;
    }

    /// <summary>容器不再是行内格式化上下文的根（display 变了或开关关闭）：丢弃匿名块与盒树记录。</summary>
    void DropFlow(RenderBox box)
    {
        if (box.Flow is not { } flow) return;
        foreach (var a in flow.Anonymous) DropAnonymous(a);
        box.Flow = null;
    }

    /// <summary>
    /// 行内元素（没有自己的盒）的子树中各个盒的墨迹之并：块中行内的块级后代、绝对定位的后代等。移除这样的行内元素时计入损伤
    /// （它们的盒不在被移除元素的墨迹里）。
    /// </summary>
    Rect InlineSubtreeInk(Element top)
    {
        var stack = _hideStack;
        stack.Clear();
        stack.Push(top);
        Rect ink = default;
        while (stack.Count > 0)
        {
            var x = stack.Pop();
            if (x.Render is { HasBox: true } b && b.Kind != BoxKind.Inline)
            {
                ink = Union(ink, b.Ink);
                continue;
            }
            var ch = x.Children;
            for (int i = 0; i < ch.Count; i++)
                if (!ch[i].IsTextNode) stack.Push(ch[i]);
        }
        return ink;
    }

    /// <summary>移除的子树中行内格式化上下文的匿名块不再属于树（文本选择等用 <see cref="Element.IsAttached"/> 判断）。</summary>
    void DetachAnonymousBlocks(Element top)
    {
        var stack = _hideStack;
        stack.Clear();
        stack.Push(top);
        while (stack.Count > 0)
        {
            var x = stack.Pop();
            if (x.Render?.Flow is { } flow)
                foreach (var a in flow.Anonymous)
                {
                    a._root = null;
                    ReleaseInlineEffects(a.Render?.Paragraph);
                }
            // 被移除的原子行内盒在（仍在树中的）带滤镜的图层组里：它的滤镜外扩登记随它释放
            if (_inlineFilterAtomics.Count > 0 && x.Render is { } xb) _inlineFilterAtomics.Remove(xb);
            var ch = x.Children;
            for (int i = 0; i < ch.Count; i++)
                if (!ch[i].IsTextNode) stack.Push(ch[i]);
        }
    }

    /// <summary>把布局子节点列表改成 <paramref name="desired"/>（只在真的不同时修改）。</summary>
    static void ApplyDesiredChildren(LayoutNode node, List<LayoutNode> desired)
    {
        bool same = node.ChildCount == desired.Count;
        for (int i = 0; same && i < desired.Count; i++)
            if (!ReferenceEquals(node.GetChild(i), desired[i])) same = false;
        if (!same)
        {
            node.ClearChildren();
            foreach (var d in desired)
            {
                d.Parent?.RemoveChild(d);
                node.AddChild(d);
            }
        }
        desired.Clear();
    }

    // ------------------------------------------------------------ 几何

    readonly List<Rect> _rangeRects = new();

    /// <summary>
    /// 段落中行内元素与文本节点的 <see cref="Element.BoundingRect"/>：元素区间的选区矩形之并（design/27 §3.6），与绘制一样以
    /// 对齐后的内容盒原点为原点。被块级后代拆开的元素取它在容器所有匿名段落中的区间之并。
    /// </summary>
    void SetInlineRangeBounds(RenderBox b)
    {
        b.InlineBoundsStale = false;
        if (b.Paragraph is not { IsEmpty: false, Ranges: { Length: > 0 } ranges } para) return;
        var tl = para.Layout;
        tl.Layout(b.ContentWidth + TextParagraph.WidthSlack);
        var o = ContentOrigin(b);
        float ox = o.X, oy = o.Y;
        bool split = false;
        for (int i = 0; i < ranges.Length; i++)
        {
            var r = ranges[i];
            if (r.Split)
            {
                split = true;
                continue;
            }
            r.Element.BoundingRect = InlineRangeRect(b, para, r, ox, oy);
        }
        if (split && b.Element is AnonymousBlockElement { Parent.Render.Flow: { } flow }) SetSplitBounds(flow);
    }

    readonly Dictionary<Element, Rect> _splitBounds = new();
    readonly List<InlineFlow> _splitPending = new();

    /// <summary>
    /// 被块级后代拆开的行内元素：边界取它在容器所有匿名段落中的区间之并。不再被拆开、也不在任何段落中的（只剩块级后代或空白）
    /// 边界清空。
    /// </summary>
    void SetSplitBounds(InlineFlow flow)
    {
        flow.SplitPending = false;
        var map = _splitBounds;
        map.Clear();
        foreach (var a in flow.Anonymous)
        {
            if (a.Render is not { HasBox: true, Paragraph: { IsEmpty: false, Ranges: { } ar } ap } abox) continue;
            bool laidOut = false;
            foreach (var x in ar)
            {
                if (!x.Split) continue;
                if (!laidOut)
                {
                    ap.Layout.Layout(abox.ContentWidth + TextParagraph.WidthSlack);
                    laidOut = true;
                }
                var rect = InlineRangeRect(abox, ap, x, abox.Border.X + abox.Geometry.ContentX, abox.Border.Y + abox.Geometry.ContentY);
                map[x.Element] = map.TryGetValue(x.Element, out var u) ? Union(u, rect) : rect;
            }
        }
        var split = flow.SplitElements;
        if (split is not null)
        {
            foreach (var old in split)
                if (!map.ContainsKey(old) && old.Render is { Kind: BoxKind.Inline } && ReferenceEquals(InlineRootOf(old), flow.Container) && !InAnyRange(flow, old))
                    old.BoundingRect = default;
            split.Clear();
        }
        foreach (var kv in map)
        {
            kv.Key.BoundingRect = kv.Value;
            (flow.SplitElements ??= new List<Element>()).Add(kv.Key);
        }
        map.Clear();
    }

    /// <summary>行内元素所在的行内格式化上下文的根：最近的有盒的祖先。</summary>
    static Element? InlineRootOf(Element e)
    {
        var x = e.Parent;
        while (x is not null && x.Render is { Kind: BoxKind.Inline }) x = x.Parent;
        return x;
    }

    static bool InAnyRange(InlineFlow flow, Element e)
    {
        foreach (var a in flow.Anonymous)
            if (a.Render?.Paragraph?.Ranges is { } ranges)
                foreach (var r in ranges)
                    if (ReferenceEquals(r.Element, e)) return true;
        return false;
    }

    /// <summary>区间的选区矩形之并（绝对坐标）；空区间取该处插入点（宽度为 0、行高）。</summary>
    Rect RangeBounds(TextLayout tl, int start, int end, float ox, float oy)
    {
        var rects = _rangeRects;
        rects.Clear();
        if (end > start) tl.GetSelectionRects(new TextRange(start, end), rects);
        if (rects.Count == 0)
        {
            var caret = tl.GetCaretRect(new TextPosition(start));
            return new Rect(ox + caret.X, oy + caret.Y, 0, caret.Height);
        }
        var u = rects[0];
        for (int i = 1; i < rects.Count; i++)
            u = Rect.FromLTRB(Math.Min(u.Left, rects[i].Left), Math.Min(u.Top, rects[i].Top), Math.Max(u.Right, rects[i].Right), Math.Max(u.Bottom, rects[i].Bottom));
        rects.Clear();
        return new Rect(ox + u.X, oy + u.Y, u.Width, u.Height);
    }

    /// <summary>
    /// 原子行内盒的布局节点是匿名段落节点（行内内容）的子节点（可能隔着表格包装盒，其偏移已由 <see cref="AdjustForAnonymousTableBoxes"/> 累加），
    /// 而它在盒树中是容器的子节点：把匿名段落相对容器的偏移累加到节点相对父元素的偏移上。
    /// </summary>
    static void AdjustForInlineContent(LayoutNode node, ref Rect snapped, ref float x, ref float y)
    {
        var p = node.Parent;
        while (p is not null && p.Owner is not RenderBox) p = p.Parent;
        if (p?.Owner is not RenderBox { Element: AnonymousBlockElement }) return;
        var ps = p.SnappedBorderBox;
        snapped = new Rect(snapped.X + ps.X, snapped.Y + ps.Y, snapped.Width, snapped.Height);
        x += p.X;
        y += p.Y;
    }

    /// <summary>
    /// 布局之后：原子盒尺寸变化而重新断行的匿名段落（<see cref="TextParagraph.ArrangeInline"/> 登记）。段落自身的几何可能没变，
    /// 但文字的位置变了：按绘制脏处理（旧墨迹计入损伤、录制缓存失效），行内元素的边界待重算。
    /// </summary>
    void OnParagraphsReflowed()
    {
        foreach (var b in _reflowed)
        {
            if (!b.Element.IsAttached || b.Paragraph is null) continue;
            b.Element.MarkDirtyQuiet(ElementDirtyFlags.Paint);
            if (!b.InlineBoundsStale)
            {
                b.InlineBoundsStale = true;
                _inlineBoundsPending.Add(b);
            }
        }
        _reflowed.Clear();
    }

    // ------------------------------------------------------------ 命中测试

    /// <summary>
    /// 命中段落（<c>text</c> 或容器中的匿名段落）后按字符偏移查元素区间表，返回包含命中字符的最内层行内元素（design/27 §3.6）；
    /// <c>pointer-events: none</c> 或不可见的行内元素让给外层。命中行盒中没有字符的位置时返回表项元素本身。
    /// </summary>
    Element RefineInlineHit(in HitEntry h, Point p)
    {
        var e = h.Element;
        var b = e.Render;
        if (b is null) return e;
        var local = p;
        if (h.Space is { } space && !PassesSpaces(space, p, out local)) return e;
        if (b.Kind == BoxKind.Paragraph) return InlineElementAt(b, e, local) ?? e;
        if (b.Flow is not { } flow) return e;
        foreach (var a in flow.Anonymous)
            if (a.Render is { HasBox: true } ab && ab.Border.Contains(local))
                return InlineElementAt(ab, e, local) ?? e;
        // 行内盒的纵向内边距 / 边框可能伸出匿名段落（第 2 期）
        foreach (var a in flow.Anonymous)
            if (a.Render is { HasBox: true } ab && HasInlineBoxGeometry(ab.Paragraph) && InlineElementAt(ab, e, local) is { } x)
                return x;
        return e;
    }

    Element? InlineElementAt(RenderBox pb, Element root, Point local)
    {
        if (pb.Paragraph is not { IsEmpty: false, Ranges: { Length: > 0 } ranges } para) return null;
        var tl = para.Layout;
        tl.Layout(pb.ContentWidth + TextParagraph.WidthSlack);
        var pt = new Point(local.X - (pb.Border.X + pb.Geometry.ContentX), local.Y - (pb.Border.Y + pb.Geometry.ContentY));
        int offset = CharacterAt(tl, pt);
        Element? best = null;
        int depth = 0;
        if (offset >= 0)
            for (int i = 0; i < ranges.Length; i++)
            {
                var r = ranges[i];
                if (r.Element.IsTextNode || r.Depth <= depth || offset < r.Start || offset >= r.End) continue;
                best = r.Element;
                depth = r.Depth;
            }
        // 点落在更内层行内盒的起止间距或纵向内边距 / 边框上（第 2 期）
        if (InlineBoxAt(pb, para, pt, ref depth) is { } inner) best = inner;
        if (best is null) return null;
        for (var x = best; x is not null && !ReferenceEquals(x, root); x = x.Parent)
            if (x.Render?.Style is { } s && s.PointerEvents != CssPointerEvents.None && s.Visibility == CssVisibility.Visible) return x;
        return null;
    }

    /// <summary>点下方的字符（字素簇的起点）；点不在任何字符的选区矩形内时返回 -1。</summary>
    int CharacterAt(TextLayout tl, Point pt)
    {
        int length = tl.Text.Length;
        if (length == 0) return -1;
        var tp = tl.HitTest(pt);
        var rects = _rangeRects;
        for (int k = 0; k < 2; k++)
        {
            int o = tp.Offset - k;
            if (o < 0 || o >= length) continue;
            var g = tl.GetGraphemeAt(o);
            rects.Clear();
            tl.GetSelectionRects(g, rects);
            foreach (var r in rects)
            {
                if (pt.X >= r.Left && pt.X < r.Right && pt.Y >= r.Top && pt.Y < r.Bottom)
                {
                    rects.Clear();
                    return g.Start;
                }
            }
        }
        rects.Clear();
        return -1;
    }

    /// <summary>
    /// 文本选择用：行内元素或文本节点（没有自己的盒）所在的段落元素——<c>text</c> 段落，或容器中包含它、离 <paramref name="position"/>
    /// 最近的匿名段落。不在段落中时返回 null。
    /// </summary>
    internal Element? InlineParagraphHost(Element inline, Point position)
    {
        var x = inline;
        while (x is not null && x.Render is { Kind: BoxKind.Inline }) x = x.Parent;
        if (x is null || ReferenceEquals(x, inline)) return null;
        if (x.Render?.Flow is not { } flow) return x;
        AnonymousBlockElement? best = null;
        float bestDistance = float.PositiveInfinity;
        nextAnonymous:
        foreach (var a in flow.Anonymous)
        {
            if (a.Render is not { HasBox: true, Paragraph.Ranges: { } ranges } ab) continue;
            for (int ri = 0; ; ri++)
            {
                if (ri == ranges.Length) continue nextAnonymous;
                if (ReferenceEquals(ranges[ri].Element, inline)) break;
            }
            var box = ab.Border;
            float dx = position.X < box.Left ? box.Left - position.X : position.X > box.Right ? position.X - box.Right : 0;
            float dy = position.Y < box.Top ? box.Top - position.Y : position.Y > box.Bottom ? position.Y - box.Bottom : 0;
            float d = dx * dx + dy * dy;
            if (d >= bestDistance) continue;
            bestDistance = d;
            best = a;
        }
        return best ?? x;
    }
}
