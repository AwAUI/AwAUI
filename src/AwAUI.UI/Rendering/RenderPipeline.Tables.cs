using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using AwAUI.Css;
using AwAUI.Css.Cascade;
using AwAUI.Css.Values;
using AwAUI.Layout;

namespace AwAUI.UI;

/// <summary>
/// 表格布局开启时（<see cref="RenderPipeline.TableLayoutEnabled"/>）附加的默认样式（HTML 表格元素的 UA 样式），以 UserAgent 来源加入级联。
/// 开关关闭时不加入：<c>table</c> 等标签保持 CSS 初始值 <c>display: inline</c>，现有界面不受影响。
/// </summary>
public static class TableStyleSheet
{
    /// <summary>
    /// CSS 文本（HTML §15.3.9 的表格部分；<c>vertical-align: middle</c> 写在行组上，经 <c>inherit</c> 传到行与单元格）。
    /// HTML 解析器会把 <c>&lt;table&gt;</c> 下直接的 <c>&lt;tr&gt;</c>（以及散落的 <c>&lt;td&gt;</c>）放进隐式的 <c>tbody</c>；这里没有解析器，
    /// 不改元素树，只用 <c>table &gt; tr</c> 等规则补上 tbody 带来的 <c>vertical-align: middle</c>（作者样式里的 <c>tbody &gt; tr</c> 之类选择器仍不会匹配它们）。
    /// </summary>
    public const string Text = """
        table { display: table; border-spacing: 2px; border-collapse: separate; text-indent: 0; }
        caption { display: table-caption; text-align: center; }
        colgroup { display: table-column-group; }
        col { display: table-column; }
        thead { display: table-header-group; vertical-align: middle; }
        tbody { display: table-row-group; vertical-align: middle; }
        tfoot { display: table-footer-group; vertical-align: middle; }
        tr { display: table-row; vertical-align: inherit; }
        td, th { display: table-cell; vertical-align: inherit; padding: 1px; }
        table > tr, table > td, table > th { vertical-align: middle; }
        th { font-weight: bold; text-align: center; }
        """;

    static readonly Lazy<StyleSheet> s_sheet = new(() => StyleSheet.Parse(Text, "AwAUI table stylesheet"));

    /// <summary>解析后的样式表（进程内共享，不可变，线程安全）。</summary>
    public static StyleSheet Sheet => s_sheet.Value;
}

/// <summary>
/// 表格布局的 UI 层接入（design/27 §5.1，第 0 期）：
/// <list type="bullet">
/// <item><b>表格包装盒</b>：<c>display: table / inline-table</c> 的元素映射为 <see cref="Display.Table"/>（表格盒，承载边框、内边距、border-spacing），
/// 外边距、定位、flex / grid 项目属性移到匿名的 <see cref="Display.TableWrapper"/>；父容器的布局子节点列表中用包装盒代替表格盒，
/// 表格的 <c>table-caption</c> 子元素是包装盒的子节点。<c>inline-table</c> 暂按原子行内盒的现有处理（与 inline-block 一样在块流中纵向堆叠、
/// 收缩适应），进入行内格式化上下文留给行内 P1 之后。</item>
/// <item><b>匿名表格对象</b>（CSS 2.1 §17.2.1）：表格 / 行组 / 行中两侧都是表格内部盒（或在边上）的纯空白文本丢弃；行中连续的非单元格内容包进匿名单元格，
/// 行组中连续的非行内容包进匿名行，表格中连续的非行、非行组、非列内容包进匿名行；普通容器中连续的表格内部盒包进匿名表格（含匿名包装盒）。
/// 匿名盒只是布局节点（<see cref="LayoutNode.Owner"/> 为内部标记），按父元素保存、按出现顺序复用，结构不变时布局缓存不失效；
/// 几何遍历把它们的偏移累加到所含元素上（<see cref="AdjustForAnonymousTableBoxes"/>）。</item>
/// <item><b>表现提示</b>：单元格的 <c>colspan / rowspan</c>、列与列组的 <c>span</c> 属性进入布局样式（HTML 的解析规则，colspan ≤ 1000，rowspan ≤ 65534，
/// rowspan = 0 表示延伸到行组末尾）。</item>
/// </list>
/// 绘制沿用元素自身的盒绘制：单元格、行、行组各自的背景与边框按元素顺序绘制（表格 → 列组 / 列 → 行组 → 行 → 单元格，与 CSS 2.1 §17.5.1 的分层一致；
/// 行与行组的背景画在自身盒上，而不是按单元格切分）。<c>border-collapse: collapse</c>、<c>empty-cells</c> 与 <c>visibility: collapse</c>
/// 见 RenderPipeline.TableCollapse.cs（第 1 期）。
/// </summary>
public sealed partial class RenderPipeline
{
    bool _tableLayout;
    CascadeStyleSheet? _tableSheet;

    /// <summary>
    /// 是否启用 CSS 表格布局（默认开启；可通过环境变量 <c>AWAUI_NEW_LAYOUT=0</c> 或显式设为 <c>false</c> 回退）。开启时加入 <see cref="TableStyleSheet"/>，
    /// <c>display: table*</c> 按表格算法布局，并生成匿名表格对象；关闭时保持原来的近似（表格、行组、单元格按块，<c>table-row</c> 近似为横向 flex）。
    /// 通常在第一帧之前设置；运行中切换会全量重算样式与布局。
    /// </summary>
    public bool TableLayoutEnabled
    {
        get => _tableLayout;
        set
        {
            if (_tableLayout == value) return;
            _tableLayout = value;
            if (value) _tableSheet = _engine.AddStyleSheet(TableStyleSheet.Sheet, CascadeOrigin.UserAgent);
            else if (_tableSheet is not null)
            {
                _engine.RemoveStyleSheet(_tableSheet);
                _tableSheet = null;
            }
            StyleSheetsChanged();
            // 映射结果取决于开关：所有元素重新映射布局样式、重建布局子节点列表
            _forceParagraphRebuild = true;
            if (_root is { } root) MarkLayoutStylesDirty(root.RootElement);
        }
    }

    static void MarkLayoutStylesDirty(Element rootEl)
    {
        var stack = new Stack<Element>();
        stack.Push(rootEl);
        while (stack.Count > 0)
        {
            var e = stack.Pop();
            if (e.Render is { } b) b.LayoutStyleDirty = true;
            var ch = e.Children;
            for (int i = 0; i < ch.Count; i++) stack.Push(ch[i]);
        }
        rootEl.MarkDirty(ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
    }

    /// <summary>匿名表格盒的 <see cref="LayoutNode.Owner"/> 标记。</summary>
    static readonly object s_anonymousTableBox = new();

    static bool IsAnonymousTableBox(LayoutNode n) => ReferenceEquals(n.Owner, s_anonymousTableBox);

    /// <summary>按元素保存的表格相关布局节点：包装盒与标题（表格元素）、本元素生成的匿名盒（按出现顺序复用）、丢弃的子节点的隐藏容器。</summary>
    sealed class TableBoxes
    {
        public LayoutNode? Wrapper;
        public readonly List<LayoutNode> Captions = new();
        public readonly List<LayoutNode> Pool = new();
        public int Used;
        public LayoutNode? Trash;
        public readonly List<LayoutNode> Dropped = new();
        /// <summary>上次整理时纯空白的文本子节点（文本在空白 / 非空白之间切换时重建匿名对象，见 <see cref="TableWhitespaceChanged"/>）。</summary>
        public readonly HashSet<Element> WhitespaceTexts = new();
    }

    readonly ConditionalWeakTable<Element, TableBoxes> _tableBoxes = new();
    bool _hasTableBoxes;
    readonly List<LayoutNode> _tableOut = new();
    readonly List<LayoutNode> _tableRun = new();

    TableBoxes GetTableBoxes(Element e)
    {
        _hasTableBoxes = true;
        return _tableBoxes.GetValue(e, static _ => new TableBoxes());
    }

    static LayoutNode NewAnonymousNode() => new() { Owner = s_anonymousTableBox };

    enum TableRole : byte
    {
        /// <summary>普通内容（块、行内、文本 ...）。</summary>
        Other,
        /// <summary>不生成盒（display: none / contents）：原样留在当前位置，不打断也不触发匿名对象。</summary>
        Transparent,
        /// <summary>纯空白的文本节点。</summary>
        Whitespace,
        Table,
        RowGroup,
        Row,
        Cell,
        Column,
        ColumnGroup,
        Caption,
    }

    static TableRole RoleOf(LayoutNode n)
    {
        if (n.Owner is not RenderBox b) return TableRole.Other;
        if (b.Kind == BoxKind.AnonymousText)
            return b.Element is TextNodeElement t && IsCssWhitespace(t.Text) ? TableRole.Whitespace : TableRole.Other;
        var s = b.Style;
        if (s is null) return TableRole.Other;
        return s.Display switch
        {
            CssDisplay.None or CssDisplay.Contents => TableRole.Transparent,
            CssDisplay.Table or CssDisplay.InlineTable => TableRole.Table,
            CssDisplay.TableRowGroup or CssDisplay.TableHeaderGroup or CssDisplay.TableFooterGroup => TableRole.RowGroup,
            CssDisplay.TableRow => TableRole.Row,
            CssDisplay.TableCell => TableRole.Cell,
            CssDisplay.TableColumn => TableRole.Column,
            CssDisplay.TableColumnGroup => TableRole.ColumnGroup,
            CssDisplay.TableCaption => TableRole.Caption,
            _ => TableRole.Other,
        };
    }

    /// <summary>表格内部盒或标题（空白丢弃规则中的「表格盒」邻居）。</summary>
    static bool IsTabular(TableRole r) => r is TableRole.RowGroup or TableRole.Row or TableRole.Cell or TableRole.Column or TableRole.ColumnGroup or TableRole.Caption;

    static bool IsCssWhitespace(string s)
    {
        for (int i = 0; i < s.Length; i++)
            if (s[i] is not (' ' or '\t' or '\n' or '\r' or '\f')) return false;
        return true;
    }

    // ------------------------------------------------------------ SyncChildren 的后处理

    /// <summary>
    /// <see cref="SyncChildren"/> 的表格后处理：按 CSS 2.1 §17.2.1 整理布局子节点列表 <paramref name="desired"/>（原地改写）——
    /// 表格元素换成包装盒、生成匿名表格对象、丢弃表格内的空白文本。普通容器的子节点里没有表格相关的盒时直接返回（不分配）。
    /// </summary>
    void FixupTableChildren(Element e, List<LayoutNode> desired)
    {
        var style = e.Render?.Style;
        if (style is null) return;
        var display = style.Display;
        bool tabular = display is CssDisplay.Table or CssDisplay.InlineTable or CssDisplay.TableRowGroup or CssDisplay.TableHeaderGroup
            or CssDisplay.TableFooterGroup or CssDisplay.TableRow or CssDisplay.TableColumn or CssDisplay.TableColumnGroup;
        _tableBoxes.TryGetValue(e, out var boxes);
        if (!tabular)
        {
            bool any = false;
            for (int i = 0; i < desired.Count && !any; i++) any = RoleOf(desired[i]) is not (TableRole.Other or TableRole.Transparent or TableRole.Whitespace);
            if (!any)
            {
                if (boxes is not null)
                {
                    ReleaseUnused(boxes, 0);
                    boxes.Used = 0;
                    boxes.WhitespaceTexts.Clear();
                    if (boxes.Trash is { ChildCount: > 0 } t) t.ClearChildren();
                }
                return;
            }
        }
        boxes ??= GetTableBoxes(e);
        boxes.WhitespaceTexts.Clear();
        for (int i = 0; i < desired.Count; i++)
            if (RoleOf(desired[i]) == TableRole.Whitespace && desired[i].Owner is RenderBox wb) boxes.WhitespaceTexts.Add(wb.Element);
        boxes.Used = 0;
        boxes.Dropped.Clear();
        var output = _tableOut;
        output.Clear();
        switch (display)
        {
            case CssDisplay.Table:
            case CssDisplay.InlineTable:
            {
                var captions = new List<LayoutNode>();
                BuildTabular(boxes, style, TableRole.Table, desired, 0, desired.Count, output, captions);
                // 标题是包装盒的子节点：包装盒 = [表格盒, 标题...]
                if (!SameNodes(boxes.Captions, captions))
                {
                    boxes.Captions.Clear();
                    boxes.Captions.AddRange(captions);
                }
                if (e.Render?.Layout is { } tableNode && boxes.Wrapper is { } wrapper) SetWrapperChildren(wrapper, tableNode, boxes.Captions);
                break;
            }
            case CssDisplay.TableRowGroup:
            case CssDisplay.TableHeaderGroup:
            case CssDisplay.TableFooterGroup:
                BuildTabular(boxes, style, TableRole.RowGroup, desired, 0, desired.Count, output, null);
                break;
            case CssDisplay.TableRow:
                BuildTabular(boxes, style, TableRole.Row, desired, 0, desired.Count, output, null);
                break;
            case CssDisplay.TableColumnGroup:
                // 列组只含列；其余子节点不生成盒
                for (int i = 0; i < desired.Count; i++)
                {
                    var r = RoleOf(desired[i]);
                    if (r is TableRole.Column or TableRole.Transparent) output.Add(desired[i]);
                    else boxes.Dropped.Add(desired[i]);
                }
                break;
            case CssDisplay.TableColumn:
                // 列的子节点不生成盒
                boxes.Dropped.AddRange(desired);
                break;
            default:
                BuildFlow(boxes, style, desired, 0, desired.Count, output);
                break;
        }
        if (boxes.Dropped.Count > 0)
        {
            // 丢弃的子节点放进一个 display:none 的匿名容器：布局引擎把它们清零，几何遍历照常访问（零尺寸）
            boxes.Trash ??= NewAnonymousNode();
            SetAnonymousStyle(boxes.Trash, s_hiddenStyle);
            SetNodeChildren(boxes.Trash, boxes.Dropped);
            output.Add(boxes.Trash);
        }
        else if (boxes.Trash is { ChildCount: > 0 } trash) trash.ClearChildren();
        ReleaseUnused(boxes, boxes.Used);
        desired.Clear();
        desired.AddRange(output);
        output.Clear();
    }

    static readonly LayoutStyle s_hiddenStyle = LayoutStyle.Default with { Display = Display.None };

    /// <summary>未再使用的匿名盒放开它们的子节点（子节点可能已经移到别处；不放开会让已删除的子树存活）。</summary>
    static void ReleaseUnused(TableBoxes boxes, int used)
    {
        for (int i = used; i < boxes.Pool.Count; i++)
            if (boxes.Pool[i].ChildCount > 0) boxes.Pool[i].ClearChildren();
    }

    /// <summary>
    /// 整理表格容器（<paramref name="container"/> 为 Table / RowGroup / Row）的子节点 [from, to)：合格的子节点原样输出，
    /// 其余连续的一段包进匿名行 / 单元格；空白在两侧都是表格盒（或在边上）时丢弃。
    /// </summary>
    void BuildTabular(TableBoxes boxes, ComputedStyle parent, TableRole container, List<LayoutNode> src, int from, int to,
        List<LayoutNode> output, List<LayoutNode>? captions)
    {
        int i = from;
        while (i < to)
        {
            var n = src[i];
            var r = RoleOf(n);
            if (r == TableRole.Whitespace && WhitespaceDropped(src, from, to, i))
            {
                boxes.Dropped.Add(n);
                i++;
                continue;
            }
            if (r == TableRole.Transparent || Proper(container, r))
            {
                if (r == TableRole.Caption && captions is not null) captions.Add(n);
                else output.Add(n);
                i++;
                continue;
            }
            // 一段不合格的子节点：到下一个合格的子节点为止（其间的 display:none / contents 一并包进去）
            int start = i;
            // （段内两侧都是表格盒的空白由下面对这一段的整理丢弃）
            while (i < to && !Proper(container, RoleOf(src[i]))) i++;
            if (container == TableRole.Row)
            {
                var cell = RentAnonymous(boxes, AnonymousStyle(parent, Display.TableCell));
                var kids = new List<LayoutNode>();
                BuildFlow(boxes, parent, src, start, i, kids);
                SetNodeChildren(cell, kids);
                output.Add(cell);
            }
            else
            {
                // 表格 / 行组中的单元格与其他内容：匿名行（行内再按单元格整理）
                var row = RentAnonymous(boxes, AnonymousStyle(parent, Display.TableRow));
                var kids = new List<LayoutNode>();
                BuildTabular(boxes, parent, TableRole.Row, src, start, i, kids, null);
                SetNodeChildren(row, kids);
                output.Add(row);
            }
        }
    }

    /// <summary>容器的合格子节点：表格 → 行组、行、列、列组、标题；行组 → 行；行 → 单元格。</summary>
    static bool Proper(TableRole container, TableRole child) => container switch
    {
        TableRole.Table => child is TableRole.RowGroup or TableRole.Row or TableRole.Column or TableRole.ColumnGroup or TableRole.Caption,
        TableRole.RowGroup => child == TableRole.Row,
        _ => child == TableRole.Cell,
    };

    /// <summary>空白文本两侧（跳过不生成盒的子节点）都是表格内部盒 / 标题或没有兄弟时丢弃（CSS 2.1 §17.2.1 第 1 步）。</summary>
    static bool WhitespaceDropped(List<LayoutNode> src, int from, int to, int i)
    {
        return Side(-1) && Side(1);

        bool Side(int dir)
        {
            for (int j = i + dir; j >= from && j < to; j += dir)
            {
                var r = RoleOf(src[j]);
                if (r is TableRole.Transparent or TableRole.Whitespace) continue;
                return IsTabular(r);
            }
            return true;
        }
    }

    /// <summary>
    /// 整理普通（非表格）容器的子节点 [from, to)：表格元素换成它的包装盒；连续的表格内部盒（及其间的空白）包进匿名表格。
    /// </summary>
    void BuildFlow(TableBoxes boxes, ComputedStyle parent, List<LayoutNode> src, int from, int to, List<LayoutNode> output)
    {
        int i = from;
        while (i < to)
        {
            var n = src[i];
            var r = RoleOf(n);
            if (r == TableRole.Table && n.Owner is RenderBox tb)
            {
                output.Add(TableWrapperOf(tb, n));
                i++;
                continue;
            }
            if (!IsTabular(r))
            {
                output.Add(n);
                i++;
                continue;
            }
            // 错位的表格内部盒：连续的一段（含其间的空白与不生成盒的子节点）组成匿名表格
            int start = i;
            int end = i;
            while (i < to)
            {
                var ri = RoleOf(src[i]);
                if (IsTabular(ri)) end = i + 1;
                else if (ri is not (TableRole.Whitespace or TableRole.Transparent)) break;
                i++;
            }
            i = end;
            var table = RentAnonymous(boxes, AnonymousTableStyle(parent));
            var wrapper = RentAnonymous(boxes, AnonymousStyle(parent, Display.TableWrapper));
            var kids = new List<LayoutNode>();
            var caps = new List<LayoutNode>();
            BuildTabular(boxes, parent, TableRole.Table, src, start, end, kids, caps);
            SetNodeChildren(table, kids);
            caps.Insert(0, table);
            SetNodeChildren(wrapper, caps);
            output.Add(wrapper);
        }
    }

    LayoutNode RentAnonymous(TableBoxes boxes, LayoutStyle style)
    {
        LayoutNode node;
        if (boxes.Used < boxes.Pool.Count) node = boxes.Pool[boxes.Used];
        else
        {
            node = NewAnonymousNode();
            boxes.Pool.Add(node);
        }
        boxes.Used++;
        SetAnonymousStyle(node, style);
        return node;
    }

    static void SetAnonymousStyle(LayoutNode node, LayoutStyle style)
    {
        if (!node.Style.Equals(style)) node.Style = style;
    }

    /// <summary>匿名盒的样式：只继承方向（与表格相关的继承属性由表格盒自己承载）。</summary>
    static LayoutStyle AnonymousStyle(ComputedStyle parent, Display display) => LayoutStyle.Default with
    {
        Display = display,
        Direction = parent.Direction == CssDirection.Rtl ? Direction.Rtl : Direction.Ltr,
    };

    /// <summary>匿名表格：<c>border-spacing</c> 与 <c>border-collapse</c> 是继承属性，取父元素的计算值（collapse 时间距按 0）。</summary>
    static LayoutStyle AnonymousTableStyle(ComputedStyle parent)
    {
        bool collapse = parent.BorderCollapse == CssBorderCollapse.Collapse;
        return AnonymousStyle(parent, Display.Table) with
        {
            BorderSpacingX = collapse ? 0 : parent.BorderSpacing.Horizontal,
            BorderSpacingY = collapse ? 0 : parent.BorderSpacing.Vertical,
            BorderCollapse = collapse,
        };
    }

    static bool SameNodes(List<LayoutNode> a, List<LayoutNode> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (!ReferenceEquals(a[i], b[i])) return false;
        return true;
    }

    /// <summary>把节点的子节点列表设为 <paramref name="kids"/>（相同时不修改，不标脏）。</summary>
    static void SetNodeChildren(LayoutNode node, List<LayoutNode> kids)
    {
        bool same = node.ChildCount == kids.Count;
        for (int i = 0; same && i < kids.Count; i++)
            if (!ReferenceEquals(node.GetChild(i), kids[i])) same = false;
        if (same) return;
        node.ClearChildren();
        foreach (var k in kids)
        {
            k.Parent?.RemoveChild(k);
            node.AddChild(k);
        }
    }

    static void SetWrapperChildren(LayoutNode wrapper, LayoutNode table, List<LayoutNode> captions)
    {
        bool same = wrapper.ChildCount == captions.Count + 1 && ReferenceEquals(wrapper.GetChild(0), table);
        for (int i = 0; same && i < captions.Count; i++)
            if (!ReferenceEquals(wrapper.GetChild(i + 1), captions[i])) same = false;
        if (same) return;
        wrapper.ClearChildren();
        table.Parent?.RemoveChild(table);
        wrapper.AddChild(table);
        foreach (var c in captions)
        {
            c.Parent?.RemoveChild(c);
            wrapper.AddChild(c);
        }
    }

    /// <summary>表格元素的包装盒（首次使用时创建并按表格的计算样式映射）；子节点为表格盒与标题。</summary>
    LayoutNode TableWrapperOf(RenderBox table, LayoutNode tableNode)
    {
        var boxes = GetTableBoxes(table.Element);
        if (boxes.Wrapper is null)
        {
            table.LayoutStyleDirty = true;
            MapLayoutStyle(table, tableNode);
            boxes.Wrapper ??= NewAnonymousNode();
        }
        SetWrapperChildren(boxes.Wrapper, tableNode, boxes.Captions);
        return boxes.Wrapper;
    }

    // ------------------------------------------------------------ 布局样式

    /// <summary>
    /// <see cref="MapLayoutStyle"/> 的表格部分：单元格的 <c>colspan / rowspan</c>、列与列组的 <c>span</c>；表格盒的外层属性移到包装盒
    /// （外边距、定位与偏移、flex / grid 项目属性、order），表格盒保留边框、内边距、尺寸与 border-spacing。
    /// </summary>
    LayoutStyle MapTableParts(RenderBox box, LayoutStyle mapped)
    {
        var e = box.Element;
        switch (mapped.Display)
        {
            case Display.TableCell:
            {
                int colSpan = ParseSpan(e.GetAttribute("colspan"), 1, LayoutEngine.MaxTableColumnSpan, zeroAllowed: false);
                int rowSpan = ParseSpan(e.GetAttribute("rowspan"), 1, LayoutEngine.MaxTableRowSpan, zeroAllowed: true);
                return colSpan == 1 && rowSpan == 1 ? mapped : mapped with { ColumnSpan = colSpan, RowSpan = rowSpan };
            }
            case Display.TableColumn:
            case Display.TableColumnGroup:
            {
                int span = ParseSpan(e.GetAttribute("span"), 1, LayoutEngine.MaxTableColumnSpan, zeroAllowed: false);
                return span == 1 ? mapped : mapped with { ColumnSpan = span };
            }
            case Display.Table:
            {
                var boxes = GetTableBoxes(e);
                boxes.Wrapper ??= NewAnonymousNode();
                var wrapperStyle = LayoutStyle.Default with
                {
                    Display = Display.TableWrapper,
                    Direction = mapped.Direction,
                    Position = mapped.Position,
                    Inset = mapped.Inset,
                    Margin = mapped.Margin,
                    FlexGrow = mapped.FlexGrow,
                    FlexShrink = mapped.FlexShrink,
                    FlexBasis = mapped.FlexBasis,
                    AlignSelf = mapped.AlignSelf,
                    JustifySelf = mapped.JustifySelf,
                    Order = mapped.Order,
                    GridRowStart = mapped.GridRowStart,
                    GridRowEnd = mapped.GridRowEnd,
                    GridColumnStart = mapped.GridColumnStart,
                    GridColumnEnd = mapped.GridColumnEnd,
                };
                SetAnonymousStyle(boxes.Wrapper, wrapperStyle);
                return mapped with
                {
                    Position = Position.Static,
                    Inset = new Edges<LengthPercentageAuto>(LengthPercentageAuto.Auto),
                    Margin = default,
                    FlexGrow = 0,
                    FlexShrink = 1,
                    FlexBasis = default,
                    AlignSelf = AlignSelf.Auto,
                    JustifySelf = JustifySelf.Auto,
                    Order = 0,
                    GridRowStart = default,
                    GridRowEnd = default,
                    GridColumnStart = default,
                    GridColumnEnd = default,
                };
            }
            default:
                return mapped;
        }
    }

    /// <summary>
    /// HTML「解析非负整数」（跳过前导空白，至少一位数字，忽略其后的内容）；无效或（不允许 0 时）为 0 时取 <paramref name="fallback"/>，再夹取到上限。
    /// </summary>
    internal static int ParseSpan(string? s, int fallback, int max, bool zeroAllowed)
    {
        if (s is null) return fallback;
        int i = 0;
        while (i < s.Length && s[i] is ' ' or '\t' or '\n' or '\f' or '\r') i++;
        if (i < s.Length && s[i] == '+') i++;
        if (i >= s.Length || s[i] is < '0' or > '9') return fallback;
        long v = 0;
        for (; i < s.Length && s[i] is >= '0' and <= '9'; i++)
            if (v <= max) v = v * 10 + (s[i] - '0');
        if (v == 0 && !zeroAllowed) return fallback;
        return (int)Math.Min(v, max);
    }

    /// <summary>colspan / rowspan / span 属性变化：重新映射布局样式。</summary>
    internal void OnTableSpanAttributeChanged(Element element)
    {
        if (!_tableLayout || element.Render is not { } box) return;
        box.LayoutStyleDirty = true;
        element.MarkDirty(ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
    }

    /// <summary>
    /// 计算值的 display 变化可能改变父元素的匿名表格对象与包装盒：父元素重建布局子节点列表。
    /// </summary>
    void OnDisplayChangedForTables(Element e, ComputedStyle? old, ComputedStyle next)
    {
        if (_tableLayout && old is not null && old.Display != next.Display) e.Parent?.MarkDirty(ElementDirtyFlags.Layout);
    }

    // ------------------------------------------------------------ 几何

    /// <summary>
    /// 几何遍历：元素的布局节点在匿名表格盒中（包装盒、匿名行 / 单元格 / 表格）时，把这些匿名祖先的偏移累加到节点相对父元素的偏移上。
    /// 表格标题的父元素（表格）本身也在包装盒中：两者到最近的共同非匿名祖先的偏移相减。快速路径（布局父节点不是匿名盒）不做任何事。
    /// </summary>
    void AdjustForAnonymousTableBoxes(Element e, LayoutNode node, ref Rect snapped, ref float x, ref float y)
    {
        var p = node.Parent;
        if (p is null || !IsAnonymousTableBox(p)) return;
        float sx = snapped.X, sy = snapped.Y, ux = x, uy = y;
        while (p is not null && IsAnonymousTableBox(p))
        {
            var ps = p.SnappedBorderBox;
            sx += ps.X;
            sy += ps.Y;
            ux += p.X;
            uy += p.Y;
            p = p.Parent;
        }
        var parentNode = e.Parent?.Render?.Layout;
        if (parentNode is not null && p is not null && !ReferenceEquals(parentNode, p))
        {
            float qsx = 0, qsy = 0, qux = 0, quy = 0;
            var q = parentNode;
            while (q is not null && !ReferenceEquals(q, p))
            {
                var qs = q.SnappedBorderBox;
                qsx += qs.X;
                qsy += qs.Y;
                qux += q.X;
                quy += q.Y;
                q = q.Parent;
                // 只穿过匿名盒；遇到别的元素节点说明不在同一个匿名结构中，放弃修正
                if (q is not null && !ReferenceEquals(q, p) && !IsAnonymousTableBox(q)) q = null;
            }
            if (q is not null)
            {
                sx -= qsx;
                sy -= qsy;
                ux -= qux;
                uy -= quy;
            }
        }
        snapped = new Rect(sx, sy, snapped.Width, snapped.Height);
        x = ux;
        y = uy;
    }
}
