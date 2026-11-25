using System;
using System.Collections.Generic;
using System.Globalization;
using AwAUI.UI;

namespace AwAUI.Shadcn;

/// <summary>
/// Responsive native table and its semantic parts.
/// <para>
/// Why this is not a native table layout: AwAUI's layout engine has no table formatting context. The UA
/// stylesheet gives <c>table</c>, <c>thead</c>, <c>tbody</c>, <c>tfoot</c>, <c>th</c>, <c>td</c> and
/// <c>caption</c> no <c>display</c> (their computed value is the CSS initial <c>inline</c>), and
/// <c>LayoutMapper.MapDisplay</c> maps <c>display: table</c> / <c>table-row-group</c> / <c>table-cell</c> /
/// <c>table-caption</c> to a plain block box while <c>table-row</c> becomes a flex row. Nothing shares column
/// widths between rows, there is no <c>colspan</c> / <c>rowspan</c> geometry and <c>caption-side</c> is never
/// applied by layout. Switching to native table display would therefore collapse (or misalign) the table
/// instead of improving it, so the native elements are kept for semantics and the visual table is approximated:
/// every part carries an explicit display utility (<c>block</c> / <c>grid</c> / <c>flex</c>), each
/// <see cref="TableRow"/> is its own grid with <c>auto-cols-fr</c> plus the optional
/// <c>--aw-table-columns</c> track list from <see cref="Table.Columns"/>, and a cell <c>colspan</c> becomes
/// <c>grid-column: span N</c> so the cells of that row line up. A <c>rowspan</c> cannot cross the independent
/// row grids; it is forwarded as an attribute for assistive technology only. <c>caption-bottom</c> is emitted
/// for class parity, but the caption is laid out in DOM order (before the rows), where the shadcn examples put it.
/// </para>
/// <para>
/// 原生表格（design/27 §5）：所在管线开启了表格布局（<see cref="RenderPipeline.TableLayoutEnabled"/>，<c>AwAppBuilder.UseTableLayout()</c>）时，
/// 各部件改用与 shadcn new-york-v4 逐字相同的类名，不再写 <c>block / grid / flex</c>：display 取表格样式表的 <c>table / table-row / table-cell</c>，
/// 列宽由表格算法跨行对齐，<c>colspan / rowspan</c> 由表格网格处理（不再生成 <c>grid-column</c>），<c>caption-bottom</c> 把标题放在表格下方，
/// 行的 <c>border-b</c> 经 preflight 的 <c>border-collapse: collapse</c> 画成格线（与浏览器相同）。<see cref="Columns"/> 换成
/// <c>&lt;colgroup&gt;</c> 与 <c>table-layout: fixed</c>（见 <see cref="Table.Columns"/>）。开关在部件构建时读取（通常在挂载前设置）；
/// 关闭时保持上面的近似写法，元素与像素不变。
/// </para>
/// </summary>
public sealed partial class Table : Component
{
    const string RootClass = "block w-full caption-bottom text-sm";

    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    /// <summary>
    /// Grid track list for every row (<c>grid-template-columns</c>), for example <c>"200px 1fr"</c> or
    /// <c>"repeat(3, minmax(0, 1fr))"</c>. A bare integer (<c>"3"</c>) is expanded to
    /// <c>repeat(3, minmax(0, 1fr))</c>. Left unset, rows size their columns with <c>auto-cols-fr</c>.
    /// <para>
    /// 原生表格模式下换成固定表格布局（<c>table-fixed</c>）与每列一个 <c>&lt;col&gt;</c>：长度轨道（<c>200px</c>、<c>2.5rem</c>、<c>20%</c>、<c>calc()</c>）
    /// 成为列宽，其余轨道（<c>1fr</c>、<c>minmax(0, 1fr)</c>、<c>auto</c> ...）不设宽度、平分剩余宽度（不同的 fr 权重不区分）；
    /// <c>repeat(n, x)</c> 展开为 n 列。不设置时与浏览器相同，按内容自动分配列宽。
    /// </para>
    /// </summary>
    public string? Columns { get; set; }

    protected override Node Build()
    {
        if (TableParts.Native(this)) return BuildNative();
        var table = TableParts.Build("table", "table", RootClass, Class, Children, Rest);
        if (!string.IsNullOrWhiteSpace(Columns))
        {
            table.Style = new StyleValue("--aw-table-columns: " + TableParts.TrackList(Columns!) + "; " + table.Style.Text);
        }
        var container = new Div { Class = "relative w-full overflow-x-auto", Children = [table] };
        container.Attributes["data-slot"] = "table-container";
        return container;
    }

    /// <summary>原生表格：官方类名；<see cref="Columns"/> 换成 colgroup 与固定表格布局。</summary>
    Node BuildNative()
    {
        var children = Children ?? new NodeList();
        string defaults = NativeRootClass;
        if (!string.IsNullOrWhiteSpace(Columns) && TableParts.ColumnWidths(Columns!) is { Count: > 0 } widths)
        {
            defaults += " table-fixed";
            var cols = new NodeList();
            foreach (var w in widths)
            {
                var col = new TableParts.PartElement("col");
                if (w is not null) col.Style = new StyleValue("width: " + w);
                cols.Add(col);
            }
            var colgroup = new TableParts.PartElement("colgroup") { Children = cols };
            // HTML 的内容模型：caption 在前，colgroup 紧随其后
            var list = new NodeList();
            int at = children.Count > 0 && children[0] is TableCaption ? 1 : 0;
            for (int i = 0; i < children.Count; i++)
            {
                if (i == at) list.Add(colgroup);
                list.Add(children[i]);
            }
            if (at >= children.Count) list.Add(colgroup);
            children = list;
        }
        var table = TableParts.Build("table", "table", defaults, Class, children, Rest);
        var container = new Div { Class = "relative w-full overflow-x-auto", Children = [table] };
        container.Attributes["data-slot"] = "table-container";
        return container;
    }

    const string NativeRootClass = "w-full caption-bottom text-sm";
}

public sealed partial class TableHeader : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() =>
        TableParts.Build("thead", "table-header", TableParts.Native(this) ? "[&_tr]:border-b" : "block [&_tr]:border-b", Class, Children, Rest);
}

public sealed partial class TableBody : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => TableParts.Build("tbody", "table-body",
        TableParts.Native(this) ? "[&_tr:last-child]:border-0" : "block [&_tr:last-child]:border-0", Class, Children, Rest);
}

public sealed partial class TableFooter : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => TableParts.Build("tfoot", "table-footer",
        (TableParts.Native(this) ? "" : "block ") + "border-t bg-muted/50 font-medium [&>tr]:last:border-b-0", Class, Children, Rest);
}

public sealed partial class TableRow : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    // "grid grid-flow-col auto-cols-fr grid-cols-[var(--aw-table-columns)]" is the engine approximation of a
    // native table row; the rest is the official new-york-v4 class list (plus the project's
    // has-aria-expanded state, which is already covered by TableTests).
    // 原生表格模式下去掉近似用的 grid 类名，只留官方类名
    protected override Node Build() => TableParts.Build("tr", "table-row",
        (TableParts.Native(this) ? "" : "grid grid-flow-col auto-cols-fr grid-cols-[var(--aw-table-columns)] ") +
        "border-b transition-colors hover:bg-muted/50 data-[state=selected]:bg-muted has-aria-expanded:bg-muted/50",
        Class, Children, Rest);
}

public sealed partial class TableHead : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    /// <summary>Number of grid columns this header cell spans (the native <c>colspan</c> attribute).</summary>
    public int? ColSpan { get; set; }

    /// <summary>
    /// Forwarded as the native <c>rowspan</c> attribute. The engine's per-row grids cannot span rows, so this is
    /// semantic metadata for assistive technology; it does not change layout.
    /// </summary>
    public int? RowSpan { get; set; }

    protected override Node Build()
    {
        // "flex items-center" approximates the native table cell's vertical centering (align-middle is a no-op in
        // the block/flex approximation); the remaining classes are the official new-york-v4 list.
        // 原生表格模式下单元格本身按 align-middle 垂直居中，不需要 flex
        bool native = TableParts.Native(this);
        var node = TableParts.Build("th", "table-head",
            (native ? "h-10 " : "flex h-10 items-center ") + "px-2 text-left align-middle font-medium whitespace-nowrap text-foreground " +
            "[&:has([role=checkbox])]:pr-0 [&>[role=checkbox]]:translate-y-[2px]",
            Class, Children, Rest);
        TableParts.ApplySpan(node, ColSpan, RowSpan, native);
        return node;
    }
}

public sealed partial class TableCell : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    /// <summary>Number of grid columns this cell spans (the native <c>colspan</c> attribute).</summary>
    public int? ColSpan { get; set; }

    /// <summary>
    /// Forwarded as the native <c>rowspan</c> attribute. The engine's per-row grids cannot span rows, so this is
    /// semantic metadata for assistive technology; it does not change layout.
    /// </summary>
    public int? RowSpan { get; set; }

    protected override Node Build()
    {
        // "block" is required because the UA stylesheet gives td no display; the rest is the official
        // new-york-v4 class list.
        bool native = TableParts.Native(this);
        var node = TableParts.Build("td", "table-cell",
            (native ? "" : "block ") + "p-2 align-middle whitespace-nowrap [&:has([role=checkbox])]:pr-0 [&>[role=checkbox]]:translate-y-[2px]",
            Class, Children, Rest);
        TableParts.ApplySpan(node, ColSpan, RowSpan, native);
        return node;
    }
}

public sealed partial class TableCaption : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => TableParts.Build("caption", "table-caption",
        (TableParts.Native(this) ? "" : "block ") + "mt-4 text-sm text-muted-foreground", Class, Children, Rest);
}

static class TableParts
{
    /// <summary>所在管线是否开启了表格布局（原生 <c>display: table*</c>）。在构建时读取：组件已挂到根上（Build 之前设置 Root）。</summary>
    public static bool Native(Component component) => component.Root?.Pipeline is RenderPipeline { TableLayoutEnabled: true };

    public static ElementNode Build(string tag, string slot, string defaults, string? classes, NodeList? children, AttributeDictionary? rest)
    {
        var node = new TableElement(tag) { Children = children ?? new NodeList() };
        node.Attributes["data-slot"] = slot;
        node.MergeAttributes(rest);
        node.Class = Tailwind.TailwindMerge.Cn(defaults, node.Class.Text, classes);
        return node;
    }

    /// <summary>
    /// Expands a bare column count (<c>"3"</c>) to <c>repeat(3, minmax(0, 1fr))</c>; any other value is used as
    /// the track list verbatim.
    /// </summary>
    public static string TrackList(string columns)
    {
        string value = columns.Trim();
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int count) && count > 0)
            return "repeat(" + count.ToString(CultureInfo.InvariantCulture) + ", minmax(0, 1fr))";
        return value;
    }

    /// <summary>
    /// Applies <c>colspan</c> / <c>rowspan</c>. A colspan greater than one also gets <c>grid-column: span N</c>
    /// so the row's grid approximation leaves the right number of tracks; rowspan is attribute-only because the
    /// rows are independent grids.
    /// </summary>
    /// <param name="native">原生表格：跨列跨行由表格网格按属性处理，不写 <c>grid-column</c>。</param>
    public static void ApplySpan(ElementNode node, int? colSpan, int? rowSpan, bool native = false)
    {
        int? columns = Span(colSpan, node.Attributes["colspan"]);
        if (columns is { } n)
        {
            node.Attributes["colspan"] = n.ToString(CultureInfo.InvariantCulture);
            if (n > 1 && !native)
            {
                node.Style = new StyleValue("grid-column: span " + n.ToString(CultureInfo.InvariantCulture) +
                                            "; " + node.Style.Text);
            }
        }

        int? rows = Span(rowSpan, node.Attributes["rowspan"]);
        if (rows is { } r) node.Attributes["rowspan"] = r.ToString(CultureInfo.InvariantCulture);
    }

    static int? Span(int? explicitValue, object? attribute)
    {
        if (explicitValue is { } value) return value > 0 ? value : null;
        if (attribute is null) return null;
        return int.TryParse(Convert.ToString(attribute, CultureInfo.InvariantCulture), NumberStyles.None,
            CultureInfo.InvariantCulture, out int parsed) && parsed > 0
            ? parsed
            : null;
    }

    /// <summary>
    /// 原生表格模式下 <see cref="Table.Columns"/> 的每列宽度（null 表示不设宽度、平分剩余宽度）：按顶层空白拆分轨道，
    /// <c>repeat(n, x)</c> 展开；长度、百分比与 <c>calc()</c> 原样作为宽度，其余（fr、minmax、auto、min-content ...）为 null。
    /// 裸整数 n 表示 n 个等宽列。无法识别时返回空列表（不生成 colgroup）。
    /// </summary>
    public static List<string?> ColumnWidths(string columns)
    {
        var result = new List<string?>();
        string value = columns.Trim();
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int count))
        {
            for (int i = 0; i < Math.Min(count, MaxColumns); i++) result.Add(null);
            return result;
        }
        foreach (var track in SplitTracks(value))
        {
            if (track.StartsWith("repeat(", StringComparison.OrdinalIgnoreCase) && track.EndsWith(")", StringComparison.Ordinal))
            {
                string inner = track.Substring(7, track.Length - 8);
                int comma = inner.IndexOf(',');
                if (comma < 0 || !int.TryParse(inner.Substring(0, comma).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int n)) return new List<string?>();
                var parts = SplitTracks(inner.Substring(comma + 1));
                for (int i = 0; i < n && result.Count < MaxColumns; i++)
                    foreach (var p in parts) result.Add(WidthOf(p));
            }
            else result.Add(WidthOf(track));
            if (result.Count >= MaxColumns) break;
        }
        return result;
    }

    const int MaxColumns = 1000;

    static string? WidthOf(string track)
    {
        if (track.StartsWith("calc(", StringComparison.OrdinalIgnoreCase)) return track;
        int i = 0;
        while (i < track.Length && (char.IsDigit(track[i]) || track[i] == '.')) i++;
        if (i == 0) return null;
        string unit = track.Substring(i).ToLowerInvariant();
        return unit is "px" or "rem" or "em" or "%" or "ch" or "vw" or "pt" ? track : null;
    }

    /// <summary>按顶层（括号外）的空白拆分轨道列表。</summary>
    static List<string> SplitTracks(string value)
    {
        var tracks = new List<string>();
        int depth = 0, start = -1;
        for (int i = 0; i <= value.Length; i++)
        {
            char c = i < value.Length ? value[i] : ' ';
            if (c == '(') depth++;
            else if (c == ')') depth--;
            if (char.IsWhiteSpace(c) && depth <= 0)
            {
                if (start >= 0) tracks.Add(value.Substring(start, i - start));
                start = -1;
            }
            else if (start < 0) start = i;
        }
        return tracks;
    }

    sealed class TableElement(string tag) : ElementNode
    {
        protected override Element CreateElement() => new(tag);
    }

    /// <summary>没有 data-slot 的表格结构元素（原生模式的 <c>colgroup / col</c>）。</summary>
    public sealed class PartElement(string tag) : ElementNode
    {
        protected override Element CreateElement() => new(tag);
    }
}
