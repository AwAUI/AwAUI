using System;

namespace AwAUI.Text;

/// <summary>
/// 行内盒在行内方向的起止间距（CSS 的 <c>margin + border + padding</c>，起始侧与结束侧分别给出；逻辑方向，单位为逻辑像素，与字号相同）。
/// 由 <see cref="ParagraphBuilder.PushStyle(TextStyle, InlineBoxEdges)"/> 使用：起始量加在该行内盒的第一个字素簇之前、结束量加在最后一个之后，
/// 占据行内宽度、参与断行宽度，但不产生断点（胶合在相邻字素簇上）。可以为负（负外边距）；NaN 视为 0。
/// </summary>
public readonly struct InlineBoxEdges : IEquatable<InlineBoxEdges>
{
    /// <summary>单侧间距的上限（逻辑像素）。</summary>
    public const float MaxEdge = TextStyle.MaxFontSize * 10;

    /// <param name="start">逻辑起始侧的前进量。</param>
    /// <param name="end">逻辑结束侧的前进量。</param>
    public InlineBoxEdges(float start, float end)
    {
        Start = TextStyle.Sanitize(start, -MaxEdge, MaxEdge);
        End = TextStyle.Sanitize(end, -MaxEdge, MaxEdge);
    }

    /// <summary>没有间距（只标记行内盒的区间，供 <see cref="TextLayout.GetInlineBoxFragments"/> 查询）。</summary>
    public static InlineBoxEdges None => default;

    /// <summary>逻辑起始侧的前进量。</summary>
    public float Start { get; }

    /// <summary>逻辑结束侧的前进量。</summary>
    public float End { get; }

    public bool IsEmpty => Start == 0 && End == 0;

    public bool Equals(InlineBoxEdges other) => Start.Equals(other.Start) && End.Equals(other.End);
    public override bool Equals(object? obj) => obj is InlineBoxEdges e && Equals(e);
    public override int GetHashCode() => HashCodeCompat.Combine(Start.GetHashCode(), End.GetHashCode());
    public static bool operator ==(InlineBoxEdges a, InlineBoxEdges b) => a.Equals(b);
    public static bool operator !=(InlineBoxEdges a, InlineBoxEdges b) => !a.Equals(b);
    public override string ToString() => FormattableString.Invariant($"start={Start} end={End}");
}

/// <summary>占位盒的新尺寸（<see cref="TextLayout.WithPlaceholderSizes"/>）：宽、高与基线；对齐方式沿用构建时的 <see cref="PlaceholderStyle.Alignment"/>。</summary>
public readonly struct PlaceholderSize
{
    /// <param name="width">宽度（逻辑像素）。</param>
    /// <param name="height">高度（逻辑像素）。</param>
    /// <param name="baseline">盒顶部到盒基线的距离；NaN 表示盒底部即基线。</param>
    public PlaceholderSize(float width, float height, float baseline = float.NaN)
    {
        Width = width;
        Height = height;
        Baseline = baseline;
    }

    public float Width { get; }
    public float Height { get; }
    public float Baseline { get; }
}

/// <summary>
/// 一个区间（或行内盒）在某一行上的一个视觉片段（<see cref="TextLayout.GetRangeFragments"/>、<see cref="TextLayout.GetInlineBoxFragments"/>）。
/// 坐标为逻辑像素，原点在布局盒左上角。同一行内双向文本可能有多个片段。
/// </summary>
public readonly struct LineFragment
{
    internal LineFragment(int line, TextRange range, float left, float right, float startEdge, float endEdge, bool rightToLeft,
        float lineTop, float lineBottom, float baseline, float top, float bottom, float contentTop, float contentBottom, bool isStart, bool isEnd)
    {
        Line = line;
        Range = range;
        Left = left;
        Right = right;
        StartEdge = startEdge;
        EndEdge = endEdge;
        IsRightToLeft = rightToLeft;
        LineTop = lineTop;
        LineBottom = lineBottom;
        Baseline = baseline;
        Top = top;
        Bottom = bottom;
        ContentTop = contentTop;
        ContentBottom = contentBottom;
        IsStart = isStart;
        IsEnd = isEnd;
    }

    /// <summary>所在行的序号。</summary>
    public int Line { get; }

    /// <summary>片段覆盖的文本范围（逻辑偏移的最小 / 最大值；只有间距的片段为其锚点处的空范围）。</summary>
    public TextRange Range { get; }

    /// <summary>水平范围的左沿（含片段上属于该区间的起止间距）。</summary>
    public float Left { get; }

    /// <summary>水平范围的右沿。</summary>
    public float Right { get; }

    public float Width => Right - Left;

    /// <summary>片段上的起始间距宽度（逻辑起始侧；不在本片段时为 0）。</summary>
    public float StartEdge { get; }

    /// <summary>片段上的结束间距宽度（逻辑结束侧；不在本片段时为 0）。</summary>
    public float EndEdge { get; }

    /// <summary>片段的方向：为 true 时逻辑起始侧在视觉右侧（起始间距在 <see cref="Right"/> 一侧）。</summary>
    public bool IsRightToLeft { get; }

    /// <summary>视觉左侧的间距宽度（<see cref="StartEdge"/> 或 <see cref="EndEdge"/>，按方向）。</summary>
    public float LeftEdge => IsRightToLeft ? EndEdge : StartEdge;

    /// <summary>视觉右侧的间距宽度。</summary>
    public float RightEdge => IsRightToLeft ? StartEdge : EndEdge;

    /// <summary>行盒的上沿。</summary>
    public float LineTop { get; }

    /// <summary>行盒的下沿。</summary>
    public float LineBottom { get; }

    /// <summary>行的基线。</summary>
    public float Baseline { get; }

    /// <summary>行内盒的上沿（CSS 2.1 §10.8.1：按片段样式的首选字体上升 + 半行距，含基线偏移）。</summary>
    public float Top { get; }

    /// <summary>行内盒的下沿（下降 + 半行距）。</summary>
    public float Bottom { get; }

    /// <summary>内容区的上沿（CSS 2.1 §10.6.1：上升，不含半行距；行内元素的背景与纵向内边距从这里算起）。</summary>
    public float ContentTop { get; }

    /// <summary>内容区的下沿（下降）。</summary>
    public float ContentBottom { get; }

    /// <summary>是否是区间在逻辑上的起始片段（行内盒的起始侧边框画在这里）。</summary>
    public bool IsStart { get; }

    /// <summary>是否是区间在逻辑上的结束片段。</summary>
    public bool IsEnd { get; }

    public override string ToString() =>
        FormattableString.Invariant($"line {Line} {Range} x=[{Left}, {Right}] edges={StartEdge}/{EndEdge}{(IsRightToLeft ? " rtl" : "")} y=[{Top}, {Bottom}]{(IsStart ? " start" : "")}{(IsEnd ? " end" : "")}");
}

/// <summary>构建器记录的行内盒（<see cref="ParagraphBuilder.PushStyle(TextStyle, InlineBoxEdges)"/>）。</summary>
readonly struct InlineBoxRun
{
    public InlineBoxRun(int start, int end, InlineBoxEdges edges, TextStyle style, int parent, int subtreeEnd, int startSeq, int endSeq)
    {
        Start = start;
        End = end;
        Edges = edges;
        Style = style;
        Parent = parent;
        SubtreeEnd = subtreeEnd;
        StartSeq = startSeq;
        EndSeq = endSeq;
    }

    public int Start { get; }
    /// <summary>结束偏移；构建器中尚未弹出时为 -1。</summary>
    public int End { get; }
    public InlineBoxEdges Edges { get; }
    public TextStyle Style { get; }
    /// <summary>最近的外层行内盒（-1：没有）。</summary>
    public int Parent { get; }
    /// <summary>最后一个后代的序号（后代按先序编号，序号连续；没有后代时等于自身）。</summary>
    public int SubtreeEnd { get; }
    /// <summary>起点 / 终点事件在构建器中的先后序号（同一偏移处的多个事件按它排出逻辑顺序）。</summary>
    public int StartSeq { get; }
    public int EndSeq { get; }

    public InlineBoxRun Close(int end, int subtreeEnd, int endSeq) => new(Start, end, Edges, Style, Parent, subtreeEnd, StartSeq, endSeq);

    public InlineBoxRun WithEdges(InlineBoxEdges edges) => new(Start, End, edges, Style, Parent, SubtreeEnd, StartSeq, EndSeq);

    public bool SameLayout(in InlineBoxRun o) =>
        Start == o.Start && End == o.End && Edges.Equals(o.Edges) && Parent == o.Parent && SubtreeEnd == o.SubtreeEnd
        && StartSeq == o.StartSeq && EndSeq == o.EndSeq && TextLayout.LayoutEquivalent(Style, o.Style);
}
