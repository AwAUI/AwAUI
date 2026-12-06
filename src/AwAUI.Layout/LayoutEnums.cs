namespace AwAUI.Layout;

/// <summary>盒的生成方式（<c>display</c>）。</summary>
public enum Display : byte
{
    /// <summary>块级盒，子元素纵向堆叠（简化版块布局：无外边距折叠、无浮动，见 design/08）。</summary>
    Block,
    /// <summary>块级 Flex 容器。</summary>
    Flex,
    /// <summary>
    /// 行内级 Flex 容器。在块流中纵向堆叠，区别只在于 <c>width: auto</c> 时取 fit-content 宽度而不是撑满；
    /// 作为 <see cref="InlineContent"/> 的子节点时是参与行内排版的原子行内盒。
    /// </summary>
    InlineFlex,
    /// <summary>块级网格容器（CSS Grid Layout 1，见 <see cref="LayoutStyle.GridTemplateColumns"/> 等）。</summary>
    Grid,
    /// <summary>行内级网格容器：与 <see cref="InlineFlex"/> 一样在块容器中纵向堆叠，<c>width: auto</c> 时取 fit-content 宽度。</summary>
    InlineGrid,
    /// <summary>不生成盒，整个子树不参与布局，结果全为零。</summary>
    None,
    /// <summary>自身不生成盒，子节点提升到父容器中参与布局；自身的布局结果为零。</summary>
    Contents,
    /// <summary>
    /// 表格包装盒（CSS 2.1 §17.4）：承载外边距、定位与 <see cref="TableCaption"/>，内含一个 <see cref="Table"/> 子节点。
    /// 宽度等于表格盒的宽度（不撑满包含块），标题按 <see cref="LayoutStyle.CaptionSide"/> 放在表格盒上方或下方。
    /// 没有标题时可以省略包装盒，直接把 <see cref="Table"/> 放进父容器（外边距与定位由表格盒自己承载）。
    /// </summary>
    TableWrapper,
    /// <summary>
    /// 表格盒（CSS 2.1 §17、CSS Tables 3）：子节点为行组、行、列、列组（缺失的行与单元格按匿名对象处理，见 LayoutEngine.Table.cs）。
    /// 块级布局中按收缩适应取宽度（不撑满包含块）。
    /// </summary>
    Table,
    /// <summary>表体行组（<c>table-row-group</c>）。</summary>
    TableRowGroup,
    /// <summary>表头行组：第一个排在所有行之前，其余按 <see cref="TableRowGroup"/> 处理。</summary>
    TableHeaderGroup,
    /// <summary>表尾行组：第一个排在所有行之后，其余按 <see cref="TableRowGroup"/> 处理。</summary>
    TableFooterGroup,
    /// <summary>表格行。</summary>
    TableRow,
    /// <summary>表格单元格：内容按块布局，按 <see cref="LayoutStyle.VerticalAlign"/> 在行高内对齐。</summary>
    TableCell,
    /// <summary>列组（<c>table-column-group</c>）：子节点为列；没有列子节点时占 <see cref="LayoutStyle.ColumnSpan"/> 列。</summary>
    TableColumnGroup,
    /// <summary>列（<c>table-column</c>）：占 <see cref="LayoutStyle.ColumnSpan"/> 列，<c>width</c> 作为列宽约束；子节点不参与布局。</summary>
    TableColumn,
    /// <summary>表格标题（<c>table-caption</c>）：<see cref="TableWrapper"/> 的子节点，内容按块布局。</summary>
    TableCaption,
    /// <summary>
    /// 行内块（<c>inline-block</c>，design/27 §3.4）：内部按块布局（与 <see cref="Block"/> 相同）；作为 <see cref="InlineContent"/> 的原子子节点
    /// 参与行内排版，出现在块流中时 <c>width: auto</c> 取 fit-content 宽度而不是撑满。
    /// </summary>
    InlineBlock,
    /// <summary>
    /// 行内内容（design/27 §3.4，行内格式化上下文中的匿名段落）：节点的 <see cref="LayoutNode.Measure"/> 必须是
    /// <see cref="InlineContentMeasure"/>，子节点是原子行内盒（inline-block、inline-flex、替换元素 ...）。测量时由测量对象经
    /// <see cref="InlineLayoutContext"/> 查询子节点的尺寸与基线并断行，完整布局时由它给出子节点的位置。测量对象不是
    /// <see cref="InlineContentMeasure"/> 时按普通叶子处理（子节点被忽略）。
    /// </summary>
    InlineContent,
}

/// <summary><c>table-layout</c>。</summary>
public enum TableLayout : byte
{
    /// <summary>自动表格布局：列宽由所有单元格的内容决定（CSS 2.1 §17.5.2.2）。</summary>
    Auto,
    /// <summary>固定表格布局（表格宽度不是 auto 时才生效）：只看列与第一行（CSS 2.1 §17.5.2.1）。</summary>
    Fixed,
}

/// <summary><c>caption-side</c>。</summary>
public enum CaptionSide : byte
{
    Top,
    Bottom,
}

/// <summary>表格单元格的 <c>vertical-align</c>（其余取值按 baseline 处理，CSS 2.1 §17.5.3）。</summary>
public enum CellVerticalAlign : byte
{
    Baseline,
    Top,
    Middle,
    Bottom,
}

/// <summary>
/// 折叠边框模型（<c>border-collapse: collapse</c>）中参与冲突解决的边框样式。枚举值按 CSS 2.1 §17.6.2.1 的优先级从低到高排列
/// （none 最低；<see cref="Hidden"/> 单独处理：它压制所有其他边框）。
/// </summary>
public enum TableBorderStyle : byte
{
    None,
    Inset,
    Groove,
    Outset,
    Ridge,
    Dotted,
    Dashed,
    Solid,
    Double,
    Hidden,
}

/// <summary>折叠边框的来源（CSS 2.1 §17.6.2.1 第 4 条：宽度与样式都相同时，按 单元格 &gt; 行 &gt; 行组 &gt; 列 &gt; 列组 &gt; 表格 取胜）。</summary>
public enum TableBorderOrigin : byte
{
    Table,
    ColumnGroup,
    Column,
    RowGroup,
    Row,
    Cell,
}

/// <summary>盒的物理边（上、右、下、左；与 CSS 简写顺序一致）。</summary>
public enum TableBorderSide : byte
{
    Top,
    Right,
    Bottom,
    Left,
}

/// <summary>表格部件四条边的边框样式（折叠边框模型的冲突解决用；宽度在 <see cref="LayoutStyle.Border"/>）。</summary>
public readonly record struct TableBorderStyles(TableBorderStyle Top, TableBorderStyle Right, TableBorderStyle Bottom, TableBorderStyle Left)
{
    /// <summary>第 <paramref name="side"/> 条边的样式。</summary>
    public TableBorderStyle this[TableBorderSide side] => side switch
    {
        TableBorderSide.Top => Top,
        TableBorderSide.Right => Right,
        TableBorderSide.Bottom => Bottom,
        _ => Left,
    };
}

/// <summary>定位方案（<c>position</c>）。</summary>
public enum Position : byte
{
    Static,
    /// <summary>按常规流布局后再按 inset 偏移，不影响其他盒；同时成为绝对定位后代的包含块。</summary>
    Relative,
    /// <summary>脱离常规流，相对最近的已定位祖先的内边距盒定位；没有则相对初始包含块（视口）。</summary>
    Absolute,
    /// <summary>目前按「相对初始包含块（视口）的绝对定位」处理。</summary>
    Fixed,
    /// <summary>
    /// 按常规流布局（占据静态空间、不影响兄弟），滚动时在最近的滚动容器视口内按 inset 粘附。
    /// 布局引擎不施加偏移：视觉偏移由 UI 层在几何阶段按滚动偏移计算（design/08），只有滚动时才变化，不触发重排。
    /// 与 relative 一样建立包含块（供绝对定位后代使用）。
    /// </summary>
    Sticky,
}

/// <summary><c>box-sizing</c>：width/height 等尺寸属性度量的是哪一个盒。</summary>
public enum BoxSizing : byte
{
    ContentBox,
    BorderBox,
}

/// <summary>行内基础方向（<c>direction</c>）。影响 row 方向的主轴、column 方向的交叉轴以及块布局中的水平对齐。</summary>
public enum Direction : byte
{
    Ltr,
    Rtl,
}

/// <summary><c>overflow-x</c> / <c>overflow-y</c>。布局只用它判断是否为滚动容器（影响 flex 项目的自动最小尺寸）。</summary>
public enum Overflow : byte
{
    Visible,
    Hidden,
    Clip,
    Scroll,
    Auto,
}

/// <summary><c>flex-direction</c>。</summary>
public enum FlexDirection : byte
{
    Row,
    RowReverse,
    Column,
    ColumnReverse,
}

/// <summary><c>flex-wrap</c>。</summary>
public enum FlexWrap : byte
{
    NoWrap,
    Wrap,
    WrapReverse,
}

/// <summary>Box Alignment 溢出保护修饰符位掩码（与各对齐枚举按位或组合，低 6 位为对齐方式）。</summary>
public static class LayoutAlignment
{
    public const byte ValueMask = 0x3F;
    public const byte SafeFlag = 0x40;
    public const byte UnsafeFlag = 0x80;
    public const byte OverflowMask = SafeFlag | UnsafeFlag;
}

/// <summary><c>justify-content</c>（flex 容器中 <c>normal</c> 与 <c>stretch</c> 等同 <c>flex-start</c>；可与 <see cref="Safe"/> / <see cref="Unsafe"/> 按位或组合）。</summary>
public enum JustifyContent : byte
{
    Normal,
    FlexStart,
    FlexEnd,
    /// <summary>书写方向的起始侧（与 flex-direction 的反转无关）。</summary>
    Start,
    /// <summary>书写方向的结束侧。</summary>
    End,
    Center,
    SpaceBetween,
    SpaceAround,
    SpaceEvenly,
    Stretch,
    Baseline,
    LastBaseline,
    /// <summary><c>safe</c> 溢出保护：内容溢出容器时回退到书写方向起始侧（<c>start</c>）。</summary>
    Safe = LayoutAlignment.SafeFlag,
    /// <summary><c>unsafe</c> 溢出修饰符。</summary>
    Unsafe = LayoutAlignment.UnsafeFlag,
}

/// <summary><c>align-content</c>（flex 容器中 <c>normal</c> 等同 <c>stretch</c>；单行容器上无效果；可与 <see cref="Safe"/> / <see cref="Unsafe"/> 按位或组合）。</summary>
public enum AlignContent : byte
{
    Normal,
    FlexStart,
    FlexEnd,
    Start,
    End,
    Center,
    SpaceBetween,
    SpaceAround,
    SpaceEvenly,
    Stretch,
    Baseline,
    LastBaseline,
    Safe = LayoutAlignment.SafeFlag,
    Unsafe = LayoutAlignment.UnsafeFlag,
}

/// <summary><c>align-items</c>（flex 容器中 <c>normal</c> 等同 <c>stretch</c>；可与 <see cref="Safe"/> / <see cref="Unsafe"/> 按位或组合）。</summary>
public enum AlignItems : byte
{
    Normal,
    Stretch,
    FlexStart,
    FlexEnd,
    Start,
    End,
    Center,
    Baseline,
    LastBaseline,
    Safe = LayoutAlignment.SafeFlag,
    Unsafe = LayoutAlignment.UnsafeFlag,
}

/// <summary><c>align-self</c>。<see cref="Auto"/> 取父容器的 <c>align-items</c>；可与 <see cref="Safe"/> / <see cref="Unsafe"/> 按位或组合。</summary>
public enum AlignSelf : byte
{
    Auto,
    Normal,
    Stretch,
    FlexStart,
    FlexEnd,
    Start,
    End,
    Center,
    Baseline,
    LastBaseline,
    Safe = LayoutAlignment.SafeFlag,
    Unsafe = LayoutAlignment.UnsafeFlag,
}
