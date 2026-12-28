using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using AwAUI.Css;
using AwAUI.Css.Values;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Text;

namespace AwAUI.UI;

/// <summary>只读文本段落内的持久高亮区间（如书签、批注、搜索命中底色与文字色），下标为 UTF-16。</summary>
public readonly record struct TextHighlightSpan(int Start, int End, Color? Background = null, Color? Foreground = null);

/// <summary>
/// 只读文本选择（design/05「文本选择」）：非编辑元素（<see cref="Text"/>、<see cref="Span"/>、裸文本）也能用鼠标拖选
/// 或在触摸设备上长按选词并拖动手柄扩展，选中后按主修饰键 + C 复制。选择以「段落 + 字符偏移」表达，可跨段落；
/// <c>user-select: none</c> 的片段不参与（行号、按钮文字等），<c>user-select: all</c> 的片段按下即整段选中。
/// <para>
/// 支持编程式选区（<see cref="Select(Element, int, int)"/> / <see cref="ExtendToPoint"/>）、选区变更事件
/// （<see cref="SelectionChanged"/>）、视口坐标几何查询（<see cref="TryGetSelectionRects"/> / <see cref="GetSelectionBounds"/> /
/// <see cref="TryGetSelectionEndpoints"/>）以及独立于当前选区的只读文本持久高亮（<see cref="SetHighlights"/>）。
/// </para>
/// <para>
/// 与 <see cref="InputElement"/> 的选区相互独立：输入框沿用自身的选区、剪贴板与输入法路径；本类只处理其余文本。
/// 选中区域与持久高亮在段落绘制时画在字形之下，变化只重绘涉及的元素。
/// </para>
/// </summary>
public sealed class TextSelection
{
    const int MultiClickMilliseconds = 500;
    const float MultiClickDistance = 4;
    internal const float TouchHandleRadius = 6f;
    internal const float TouchHandleHitRadius = 16f;

    readonly UIRoot _root;
    readonly List<Fragment> _fragments = new();
    readonly List<Element> _walk = new();
    readonly Dictionary<Element, (int Start, int End)> _ranges = new();
    readonly List<Element> _oldRangeElements = new();
    readonly List<TextRange> _spans = new();
    readonly List<Rect> _scratchRects = new();
    Dictionary<Element, IReadOnlyList<TextHighlightSpan>>? _highlights;

    Element? _anchorElement;
    Element? _focusElement;
    int _anchorOffset;
    int _focusOffset;
    bool _isTouchSelection;

    long _version;
    long _rangesVersion = -1;
    long _emptyCheckedFrame = -1;

    enum SelectionGranularity : byte { Character, Word, Paragraph }

    sealed class DragSession
    {
        public DragSession(long pointerId, Element captureElement, SelectionGranularity granularity,
            Element? anchorElement = null, int wordStart = 0, int wordEnd = 0,
            Element? prevAnchor = null, int prevAnchorOffset = 0, Element? prevFocus = null, int prevFocusOffset = 0,
            bool prevWasTouch = false, bool isTouch = false)
        {
            PointerId = pointerId;
            CaptureElement = captureElement;
            Granularity = granularity;
            AnchorElement = anchorElement;
            WordStart = wordStart;
            WordEnd = wordEnd;
            PrevAnchor = prevAnchor;
            PrevAnchorOffset = prevAnchorOffset;
            PrevFocus = prevFocus;
            PrevFocusOffset = prevFocusOffset;
            PrevWasTouch = prevWasTouch;
            IsTouch = isTouch;
        }

        public readonly long PointerId;
        public readonly Element CaptureElement;
        public readonly SelectionGranularity Granularity;
        public readonly Element? AnchorElement;
        public readonly int WordStart;
        public readonly int WordEnd;
        public readonly Element? PrevAnchor;
        public readonly int PrevAnchorOffset;
        public readonly Element? PrevFocus;
        public readonly int PrevFocusOffset;
        public readonly bool PrevWasTouch;
        public readonly bool IsTouch;
    }

    sealed class TouchHoldSession
    {
        public TouchHoldSession(long pointerId, Element target, Point startPosition, TimeSpan downTimestamp, bool hadSelectionOnDown)
        {
            PointerId = pointerId;
            Target = target;
            StartPosition = startPosition;
            LastPosition = startPosition;
            DownTimestamp = downTimestamp;
            HadSelectionOnDown = hadSelectionOnDown;
        }

        public readonly long PointerId;
        public readonly Element Target;
        public readonly Point StartPosition;
        public Point LastPosition;
        public readonly TimeSpan DownTimestamp;
        public readonly bool HadSelectionOnDown;
        public IDisposable? Timer;
        public bool Cancelled;
    }

    sealed class HandleDragSession
    {
        public HandleDragSession(long pointerId, Element captureElement, bool moveStart, Point offsetToLineCenter)
        {
            PointerId = pointerId;
            CaptureElement = captureElement;
            MoveStart = moveStart;
            OffsetToLineCenter = offsetToLineCenter;
        }

        public readonly long PointerId;
        public readonly Element CaptureElement;
        public readonly bool MoveStart;
        public readonly Point OffsetToLineCenter;
    }

    DragSession? _drag;
    TouchHoldSession? _touchHold;
    HandleDragSession? _handleDrag;
    readonly SelectionDragAutoScroll _autoScroll;

    Element? _lastClickElement;
    Point _lastClickPosition;
    TimeSpan _lastClickTime;
    int _clickCount;

    internal TextSelection(UIRoot root)
    {
        _root = root;
        _autoScroll = new SelectionDragAutoScroll(root, ExtendActiveDrag);
    }

    /// <summary>是否有非空的文本选区。</summary>
    public bool HasSelection => _anchorElement is not null && _focusElement is not null
        && (!ReferenceEquals(_anchorElement, _focusElement) || _anchorOffset != _focusOffset);

    /// <summary>Selection version; incremented on every selection change. The accessibility semantic tree rebuilds when it changes.</summary>
    public long SelectionVersion => _version;

    /// <summary>选区变化时触发（包含指针拖选、触摸长按/手柄扩选、编程式选择、全选、清除及节点移除导致的选区变化）。</summary>
    public event Action? SelectionChanged;

    /// <summary>选区锚点所在段落元素（无非空选区时为 null）。</summary>
    public Element? AnchorElement => HasSelection ? _anchorElement : null;

    /// <summary>选区锚点在 <see cref="AnchorElement"/> 文本中的 UTF-16 偏移。</summary>
    public int AnchorOffset => HasSelection ? _anchorOffset : 0;

    /// <summary>选区焦点所在段落元素（无非空选区时为 null）。</summary>
    public Element? FocusElement => HasSelection ? _focusElement : null;

    /// <summary>选区焦点在 <see cref="FocusElement"/> 文本中的 UTF-16 偏移。</summary>
    public int FocusOffset => HasSelection ? _focusOffset : 0;

    /// <summary>是否启用触摸长按选词与手柄扩选（默认 true）。</summary>
    public bool EnableTouchSelection { get; set; } = true;

    /// <summary>触摸选区激活时是否由框架自动绘制并响应起止选择手柄（默认 true；应用自行绘制手柄时可设为 false）。</summary>
    public bool ShowTouchHandles { get; set; } = true;

    /// <summary>当前活动选区是否由触摸交互发起。</summary>
    public bool IsTouchSelection => _isTouchSelection && HasSelection;

    /// <summary>触摸选择手柄颜色（默认与选区蓝色主色一致）。</summary>
    public Color HandleColor { get; set; } = new(0.15f, 0.45f, 0.90f, 1f);

    /// <summary>当前是否登记了任何只读文本持久高亮。</summary>
    internal bool HasHighlights => _highlights is { Count: > 0 };

    /// <summary>
    /// Gets the selection of a paragraph element relative to its text (clamped to the current text length).
    /// Returns false when there is no selection or the element is not part of it. Used for accessibility
    /// TextPattern mapping; input controls expose their own selection through <see cref="InputElement"/>.
    /// </summary>
    public bool TryGetSelectionRange(Element element, out int start, out int end)
    {
        if (element is null)
        {
            start = end = 0;
            return false;
        }
        if (TryGetRange(element, out start, out end)) return true;
        // 容器元素包含匿名段落时，尝试解析其唯一匿名段落的选区范围
        if (ResolveAnonymousTarget(element) is { } anon && !ReferenceEquals(anon, element))
            return TryGetRange(anon, out start, out end);
        return false;
    }

    /// <summary>
    /// 编程式设置单段落的只读文本选区（UTF-16 偏移 <paramref name="start"/>..<paramref name="end"/>）。
    /// 当 <paramref name="start"/> == <paramref name="end"/> 时清除选区并返回 true；元素无效、未挂载或为输入框时返回 false。
    /// </summary>
    public bool Select(Element element, int start, int end)
        => Select(element, start, element, end);

    /// <summary>
    /// 编程式设置只读文本选区（支持跨段落；偏移按对应段落文本长度钳制，支持反向选区）。
    /// 元素无效、未挂载到当前根或为输入框时返回 false。
    /// </summary>
    public bool Select(Element anchorElement, int anchorOffset, Element focusElement, int focusOffset)
    {
        if (anchorElement is null || focusElement is null) return false;
        if (!IsSelectableTarget(anchorElement) || !IsSelectableTarget(focusElement)) return false;

        var resolvedAnchor = ResolveProgrammaticElement(anchorElement);
        var resolvedFocus = ResolveProgrammaticElement(focusElement);
        if (resolvedAnchor is null || resolvedFocus is null) return false;

        int clampedAnchor = ClampProgrammaticOffset(resolvedAnchor, anchorOffset);
        int clampedFocus = ClampProgrammaticOffset(resolvedFocus, focusOffset);

        EndDrag();
        CancelTouchHold();
        EndHandleDrag();

        if (ReferenceEquals(resolvedAnchor, resolvedFocus) && clampedAnchor == clampedFocus)
        {
            Clear();
            return true;
        }

        if (ReferenceEquals(_anchorElement, resolvedAnchor) && ReferenceEquals(_focusElement, resolvedFocus)
            && _anchorOffset == clampedAnchor && _focusOffset == clampedFocus && !_isTouchSelection)
            return true;

        bool prevTouch = _isTouchSelection;
        EnsureRanges();
        _oldRangeElements.Clear();
        _oldRangeElements.AddRange(_ranges.Keys);

        _anchorElement = resolvedAnchor;
        _anchorOffset = clampedAnchor;
        _focusElement = resolvedFocus;
        _focusOffset = clampedFocus;
        _isTouchSelection = false;
        _version++;
        EnsureRanges();
        RepaintChanged(prevTouch || _isTouchSelection);
        RaiseSelectionChanged();
        return true;
    }

    /// <summary>
    /// 将当前选区的起点（<paramref name="moveStart"/> = true）或终点（false）扩展到指定视口坐标对应的文本位置。
    /// 供自定义或内置触摸选择手柄拖拽时使用；当无活动选区或坐标无法解析到文本片段时返回 false。
    /// </summary>
    public bool ExtendToPoint(Point viewportPoint, bool moveStart = false) =>
        ExtendToPointCore(viewportPoint, moveStart, preferNearest: false);

    bool ExtendToPointCore(Point viewportPoint, bool moveStart, bool preferNearest)
    {
        if (!HasSelection || _root.Pipeline is not RenderPipeline pipeline) return false;

        CollectFragments();
        if (_fragments.Count == 0) return false;

        int ai = IndexOf(_anchorElement!), fi = IndexOf(_focusElement!);
        if (ai < 0 || fi < 0) return false;
        int ao = Clamp(_anchorOffset, 0, _fragments[ai].Text.Length);
        int fo = Clamp(_focusOffset, 0, _fragments[fi].Text.Length);
        if (ai > fi || (ai == fi && ao > fo))
        {
            (ai, fi) = (fi, ai);
            (ao, fo) = (fo, ao);
        }

        Element startEl = _fragments[ai].Element;
        int startOff = ao;
        Element endEl = _fragments[fi].Element;
        int endOff = fo;

        var hit = preferNearest ? null : pipeline.HitTest(viewportPoint);
        if (!TryResolve(hit, viewportPoint, forStart: false, out var targetFragment, out int targetOffset))
            return false;

        Element newAnchorEl = moveStart ? endEl : startEl;
        int newAnchorOff = moveStart ? endOff : startOff;
        Element newFocusEl = targetFragment.Element;
        int newFocusOff = targetOffset;

        // 避免拖动手柄时完全折叠成空选区（保留至少 1 个字符宽度以维持手柄可见）
        if (ReferenceEquals(newAnchorEl, newFocusEl) && newAnchorOff == newFocusOff)
            return false;

        if (ReferenceEquals(_anchorElement, newAnchorEl) && ReferenceEquals(_focusElement, newFocusEl)
            && _anchorOffset == newAnchorOff && _focusOffset == newFocusOff)
            return true;

        EnsureRanges();
        _oldRangeElements.Clear();
        _oldRangeElements.AddRange(_ranges.Keys);

        _anchorElement = newAnchorEl;
        _anchorOffset = newAnchorOff;
        _focusElement = newFocusEl;
        _focusOffset = newFocusOff;
        _version++;
        EnsureRanges();
        RepaintChanged(_isTouchSelection);
        RaiseSelectionChanged();
        return true;
    }

    /// <summary>
    /// 获取指定元素上活动选区的视口坐标矩形列表（与 <see cref="Element.GetBoundingClientRect"/> 同坐标系，可直接用于浮层定位）。
    /// 支持段落元素及包含行内匿名段落的块容器元素。
    /// </summary>
    public bool TryGetSelectionRects(Element element, List<Rect> destination)
    {
        if (element is null) throw new ArgumentNullException(nameof(element));
        if (destination is null) throw new ArgumentNullException(nameof(destination));
        if (!HasSelection || _root.Pipeline is not RenderPipeline pipeline) return false;

        int before = destination.Count;
        AppendElementSelectionRects(pipeline, element, destination);
        if (destination.Count == before && element is not AnonymousBlockElement)
        {
            var children = RenderPipeline.BoxChildrenOf(element);
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] is AnonymousBlockElement anon)
                    AppendElementSelectionRects(pipeline, anon, destination);
            }
        }
        return destination.Count > before;
    }

    /// <summary>
    /// 获取当前活动选区在视口坐标系中的联合包围矩形（可直接传给 <c>Popup.AnchorRect</c> 定位自定义操作气泡）。
    /// 无活动选区或选区当前不可见时返回 null。
    /// </summary>
    public Rect? GetSelectionBounds()
    {
        if (!HasSelection || _root.Pipeline is not RenderPipeline pipeline) return null;
        EnsureRanges();
        if (_ranges.Count == 0) return null;

        CollectFragments();
        bool hasAny = false;
        Rect union = default;
        var rects = _scratchRects;
        for (int i = 0; i < _fragments.Count; i++)
        {
            var el = _fragments[i].Element;
            if (!_ranges.ContainsKey(el)) continue;
            rects.Clear();
            AppendElementSelectionRects(pipeline, el, rects);
            for (int r = 0; r < rects.Count; r++)
            {
                var rect = rects[r];
                if (!rect.IsFinite) continue;
                union = hasAny ? union.Union(rect) : rect;
                hasAny = true;
            }
        }
        rects.Clear();
        return hasAny ? union : null;
    }

    /// <summary>
    /// 获取当前活动选区首尾两个端点在视口坐标系中的零宽光标矩形：<paramref name="startCaret"/> 是选区第一个字符之前的插入点，
    /// <paramref name="endCaret"/> 是最后一个字符之后的插入点（从右到左的文字中分别在字符的右侧与左侧），可用于定位触摸选择手柄或锚定弹出气泡。
    /// </summary>
    public bool TryGetSelectionEndpoints(out Rect startCaret, out Rect endCaret)
    {
        startCaret = endCaret = default;
        if (!HasSelection || _root.Pipeline is not RenderPipeline pipeline) return false;
        EnsureRanges();
        if (_ranges.Count == 0) return false;

        CollectFragments();
        Element? first = null, last = null;
        var rects = _scratchRects;
        for (int i = 0; i < _fragments.Count; i++)
        {
            var el = _fragments[i].Element;
            if (!_ranges.ContainsKey(el)) continue;
            rects.Clear();
            AppendElementSelectionRects(pipeline, el, rects);
            bool visible = false;
            for (int r = 0; r < rects.Count && !visible; r++) visible = rects[r].IsFinite && rects[r].Height > 0;
            if (!visible) continue;
            first ??= el;
            last = el;
        }
        rects.Clear();
        return first is not null && TryGetElementEndpoint(pipeline, first, atEnd: false, out startCaret)
            && TryGetElementEndpoint(pipeline, last!, atEnd: true, out endCaret);
    }

    /// <summary>元素内选区的逻辑起点或终点处的插入点（视口坐标）。</summary>
    bool TryGetElementEndpoint(RenderPipeline pipeline, Element element, bool atEnd, out Rect caret)
    {
        caret = default;
        if (!TryGetRange(element, out int start, out int end)) return false;
        if (element.Render is not { HasBox: true, Paragraph: { IsEmpty: false } para } box) return false;
        if (para.Ranges is not null && pipeline.GetSelectableSpans(element, para, start, end, _spans))
        {
            if (_spans.Count > 0) (start, end) = (_spans[0].Min, _spans[^1].Max);
            _spans.Clear();
        }
        caret = para.Layout.GetCaretRect(atEnd ? new TextPosition(end, TextAffinity.Upstream) : new TextPosition(start))
            .Offset(box.ContentX, box.ContentY);
        var transform = pipeline.GetElementTransform(element);
        if (!transform.IsIdentity) caret = caret.TransformBounds(transform);
        return caret.IsFinite;
    }

    // ------------------------------------------------------------ 只读文本持久高亮

    /// <summary>
    /// 为指定只读文本元素（或其包含匿名段落的容器）设置持久高亮区间列表；传入 null 或空列表时清除该元素的持久高亮。
    /// 高亮独立于当前选区绘制，仅标脏覆盖层重绘，不触发重新布局或段落重排。
    /// </summary>
    public void SetHighlights(Element element, IReadOnlyList<TextHighlightSpan>? highlights)
    {
        if (element is null) throw new ArgumentNullException(nameof(element));
        if (highlights is null || highlights.Count == 0)
        {
            ClearHighlights(element);
            return;
        }
        if (!element.IsAttached || !ReferenceEquals(element.Root, _root)) return;

        _highlights ??= new Dictionary<Element, IReadOnlyList<TextHighlightSpan>>();
        if (_highlights.TryGetValue(element, out var existing) && HighlightSpansEqual(existing, highlights))
            return;

        _highlights[element] = highlights;
        MarkHighlightsDirty(element);
    }

    /// <summary>获取为指定元素登记的只读持久高亮（不含通过 <see cref="TextElement.HighlightSpans"/> 声明的高亮；无则为空）。</summary>
    public IReadOnlyList<TextHighlightSpan> GetHighlights(Element element)
    {
        if (element is not null && _highlights is not null && _highlights.TryGetValue(element, out var spans))
            return spans;
        return Array.Empty<TextHighlightSpan>();
    }

    /// <summary>清除指定元素的只读持久高亮。</summary>
    public void ClearHighlights(Element element)
    {
        if (element is null || _highlights is null || !_highlights.Remove(element)) return;
        MarkHighlightsDirty(element);
    }

    /// <summary>清除全部通过 <see cref="SetHighlights"/> 登记的只读持久高亮。</summary>
    public void ClearAllHighlights()
    {
        if (_highlights is null || _highlights.Count == 0) return;
        var elements = new List<Element>(_highlights.Count);
        foreach (var el in _highlights.Keys) elements.Add(el);
        _highlights.Clear();
        for (int i = 0; i < elements.Count; i++) MarkHighlightsDirty(elements[i]);
    }

    /// <summary>绘制阶段查询段落盒的有效持久高亮列表（优先 <see cref="SetHighlights"/>，再查匿名段落宿主及 <see cref="TextElement.HighlightSpans"/>）。</summary>
    internal bool TryGetHighlightsForBox(Element boxElement, out IReadOnlyList<TextHighlightSpan>? first, out IReadOnlyList<TextHighlightSpan>? second)
    {
        first = null;
        second = null;
        if (_highlights is { Count: > 0 })
        {
            if (_highlights.TryGetValue(boxElement, out var direct) && direct.Count > 0)
                first = direct;
            else if (boxElement is AnonymousBlockElement { Parent: { } host } && _highlights.TryGetValue(host, out var hostSpans) && hostSpans.Count > 0)
                first = hostSpans;
        }
        if (boxElement is TextElement { HighlightSpans: { Count: > 0 } elemSpans })
        {
            if (first is null) first = elemSpans;
            else second = elemSpans;
        }
        return first is not null;
    }

    internal static bool HighlightSpansEqual(IReadOnlyList<TextHighlightSpan>? a, IReadOnlyList<TextHighlightSpan>? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null || a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (a[i] != b[i]) return false;
        return true;
    }

    /// <summary>选中的文本。同一行内的片段直接相连，不同行之间插入换行。</summary>
    public string SelectedText
    {
        get
        {
            CollectFragments();
            if (_anchorElement is null || _focusElement is null) return "";
            int ai = IndexOf(_anchorElement), fi = IndexOf(_focusElement);
            if (ai < 0 || fi < 0) return "";
            int ao = Clamp(_anchorOffset, 0, _fragments[ai].Text.Length);
            int fo = Clamp(_focusOffset, 0, _fragments[fi].Text.Length);
            if (ai > fi || (ai == fi && ao > fo))
            {
                (ai, fi) = (fi, ai);
                (ao, fo) = (fo, ao);
            }

            var sb = new StringBuilder();
            int lastContributed = -1;
            var pipeline = _root.Pipeline as RenderPipeline;
            var spans = _spans;
            for (int i = ai; i <= fi; i++)
            {
                var fragment = _fragments[i];
                int start = i == ai ? ao : 0;
                int end = i == fi ? fo : fragment.Text.Length;
                if (start >= end) continue;
                // 段落中 user-select: none 的行内元素（开启行内格式化时并入匿名段落）的文字不复制
                bool partial = pipeline is not null && fragment.Box.Paragraph is { } para
                    && pipeline.GetSelectableSpans(fragment.Element, para, start, end, spans);
                if (partial && spans.Count == 0) continue;
                if (lastContributed >= 0 && !OnSameLine(_fragments[lastContributed], fragment)) sb.Append('\n');
                if (!partial) sb.Append(fragment.Text, start, end - start);
                else foreach (var r in spans) sb.Append(fragment.Text, r.Start, r.End - r.Start);
                lastContributed = i;
            }
            spans.Clear();
            return sb.ToString();
        }
    }

    /// <summary>清除选区（会重绘原来选中的段落）。</summary>
    public void Clear()
    {
        EndDrag();
        CancelTouchHold();
        EndHandleDrag();
        if (_anchorElement is null && _focusElement is null && !_isTouchSelection) return;
        bool hadSelection = HasSelection;
        bool wasTouch = _isTouchSelection;
        EnsureRanges();
        _oldRangeElements.Clear();
        _oldRangeElements.AddRange(_ranges.Keys);

        _anchorElement = _focusElement = null;
        _anchorOffset = _focusOffset = 0;
        _isTouchSelection = false;
        _version++;
        EnsureRanges();
        RepaintChanged(wasTouch);
        if (hadSelection || wasTouch) RaiseSelectionChanged();
    }

    /// <summary>选中根下全部可选择文本。</summary>
    public void SelectAll()
    {
        EndDrag();
        CancelTouchHold();
        EndHandleDrag();
        CollectFragments();
        if (_fragments.Count == 0)
        {
            Clear();
            return;
        }
        bool prevTouch = _isTouchSelection;
        EnsureRanges();
        _oldRangeElements.Clear();
        _oldRangeElements.AddRange(_ranges.Keys);

        _anchorElement = _fragments[0].Element;
        _anchorOffset = 0;
        _focusElement = _fragments[_fragments.Count - 1].Element;
        _focusOffset = _fragments[_fragments.Count - 1].Text.Length;
        _isTouchSelection = false;
        _version++;
        EnsureRanges();
        RepaintChanged(prevTouch);
        RaiseSelectionChanged();
    }

    /// <summary>键盘默认动作（主修饰键 + C / A、Esc）；返回是否已处理。</summary>
    internal bool HandleKey(in RawKeyEvent raw, string? logicalKey)
    {
        if (raw.Type != RawKeyEventType.Down) return false;
        if (raw.Key == PhysicalKey.Escape)
        {
            if (!HasSelection) return false;
            Clear();
            return true;
        }
        if (!Shortcuts.IsPrimaryShortcut(raw.Modifiers)) return false;
        switch (Shortcuts.ShortcutKey(raw.Key, logicalKey))
        {
            case PhysicalKey.KeyA:
                SelectAll();
                return true;
            case PhysicalKey.KeyC:
                if (!HasSelection) return false;
                Copy(_root.Input.Clipboard);
                return true;
            default:
                return false;
        }
    }

    void Copy(Clipboard? clipboard)
    {
        if (clipboard is null) return;
        var task = clipboard.SetTextAsync(SelectedText);
        if (task.IsCompleted)
        {
            _ = task.Exception;
            return;
        }
        task.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
    }

    // ------------------------------------------------------------ 触摸手柄命中与拖拽

    internal static Point HandleCenter(in Rect caret, bool isStart)
        => new(isStart ? caret.Left - TouchHandleRadius : caret.Right + TouchHandleRadius,
            caret.Bottom + TouchHandleRadius);

    /// <summary>在滚动系统与常规派发之前检查触摸按下/移动/抬起是否命中内置触摸选择手柄；若消费则返回 true。</summary>
    internal bool PreviewTouchHandlePointer(in RawPointerEvent raw)
    {
        if (_handleDrag is { } active && raw.PointerId == active.PointerId)
        {
            switch (raw.Type)
            {
                case RawPointerEventType.Move:
                {
                    var point = raw.Position - active.OffsetToLineCenter;
                    ExtendToPoint(point, moveStart: active.MoveStart);
                    if ((_focusElement ?? _anchorElement) is { } origin)
                        _autoScroll.Update(origin, point);
                    return true;
                }
                case RawPointerEventType.Up:
                case RawPointerEventType.Cancel:
                    EndHandleDrag();
                    return true;
                default:
                    return true;
            }
        }

        if (raw.Type != RawPointerEventType.Down || raw.Device != PointerType.Touch) return false;
        if (!EnableTouchSelection || !ShowTouchHandles || !IsTouchSelection) return false;
        if (!TryGetSelectionEndpoints(out var startCaret, out var endCaret)) return false;

        var startCenter = HandleCenter(startCaret, isStart: true);
        var endCenter = HandleCenter(endCaret, isStart: false);
        float dStart = DistanceSquared(raw.Position, startCenter);
        float dEnd = DistanceSquared(raw.Position, endCenter);
        float maxDistSq = TouchHandleHitRadius * TouchHandleHitRadius;
        if (dStart > maxDistSq && dEnd > maxDistSq) return false;

        bool moveStart = dStart <= dEnd;
        var caret = moveStart ? startCaret : endCaret;
        var lineCenter = new Point(caret.X, caret.Top + caret.Height * 0.5f);
        var offsetToLineCenter = raw.Position - lineCenter;

        CancelTouchHold();
        EndDrag();
        var captureTarget = _anchorElement is { IsAttached: true } anchor ? anchor
            : _focusElement is { IsAttached: true } focus ? focus
            : _root.RootElement;
        if (captureTarget.IsTextNode && captureTarget.Parent is { IsAttached: true } parent) captureTarget = parent;
        _handleDrag = new HandleDragSession(raw.PointerId, captureTarget, moveStart, offsetToLineCenter);
        if (captureTarget.IsAttached) _root.Input.SetCapture(raw.PointerId, captureTarget);
        return true;
    }

    void EndHandleDrag()
    {
        _autoScroll.Stop();
        if (_handleDrag is not { } drag) return;
        _handleDrag = null;
        _root.Input.ReleaseCapture(drag.PointerId, drag.CaptureElement);
    }

    // ------------------------------------------------------------ 指针

    /// <summary>指针按下（调用方已确认目标不是可获得焦点的控件）：开始选择、Shift 扩展、触摸长按等待或清除。</summary>
    internal void PointerDown(in RawPointerEvent raw, Element target)
    {
        if (raw.Device == PointerType.Touch)
        {
            StartTouchHold(raw, target);
            return;
        }
        if (raw.Device == PointerType.Mouse && raw.ChangedButton != PointerButtons.Left) return;
        if (_root.Pipeline is not RenderPipeline pipeline)
        {
            Clear();
            return;
        }

        EndDrag();
        CancelTouchHold();
        EndHandleDrag();

        Element? prevAnchor = _anchorElement;
        int prevAnchorOffset = _anchorOffset;
        Element? prevFocus = _focusElement;
        int prevFocusOffset = _focusOffset;
        bool prevWasTouch = _isTouchSelection;
        bool hadSelectionBefore = HasSelection;

        EnsureRanges();
        _oldRangeElements.Clear();
        _oldRangeElements.AddRange(_ranges.Keys);

        if (!TryResolve(target, raw.Position, forStart: true, out var fragment, out int offset))
        {
            Clear();
            return;
        }

        int clickCount = NextClickCount(raw, fragment.Element);
        bool shift = (raw.Modifiers & KeyModifiers.Shift) != 0;
        var granularity = SelectionGranularity.Character;
        Element? dragAnchor = null;
        int dragWordStart = 0, dragWordEnd = 0;

        if (shift && _anchorElement is not null)
        {
            _focusElement = fragment.Element;
            _focusOffset = offset;
        }
        else if (pipeline.GetUsedUserSelect(fragment.Element) != CssUserSelect.All && fragment.Box.Paragraph is { } para
            && pipeline.InlineFormattingEnabled && (target.IsTextNode ? target.Parent : target) is { Render.Kind: BoxKind.Inline } inline
            && pipeline.TryGetUserSelectAllRange(inline, para, out int allStart, out int allEnd))
        {
            // 段落中 user-select: all 的行内元素：按下即选中该元素的整个区间；拖动时与双击选词相同，以该区间为不可分的单位扩展
            _anchorElement = _focusElement = fragment.Element;
            _anchorOffset = dragWordStart = allStart;
            _focusOffset = dragWordEnd = allEnd;
            granularity = SelectionGranularity.Word;
            dragAnchor = fragment.Element;
        }
        else if (pipeline.GetUsedUserSelect(fragment.Element) == CssUserSelect.All)
        {
            // user-select: all：按下即选中整段（再拖动由 PointerMove 继续扩展）
            _anchorElement = _focusElement = fragment.Element;
            _anchorOffset = 0;
            _focusOffset = fragment.Text.Length;
            granularity = SelectionGranularity.Paragraph;
            dragAnchor = fragment.Element;
        }
        else
        {
            switch (clickCount)
            {
                case 2:
                {
                    var (ws, we) = TextEditing.WordAt(fragment.Text, offset);
                    _anchorElement = _focusElement = fragment.Element;
                    _anchorOffset = dragWordStart = ws;
                    _focusOffset = dragWordEnd = we;
                    granularity = SelectionGranularity.Word;
                    dragAnchor = fragment.Element;
                    break;
                }
                case 3:
                    _anchorElement = _focusElement = fragment.Element;
                    _anchorOffset = 0;
                    _focusOffset = fragment.Text.Length;
                    granularity = SelectionGranularity.Paragraph;
                    dragAnchor = fragment.Element;
                    break;
                default:
                    _anchorElement = _focusElement = fragment.Element;
                    _anchorOffset = _focusOffset = offset;
                    break;
            }
        }

        _isTouchSelection = false;
        _version++;
        EnsureRanges();
        RepaintChanged(prevWasTouch);
        if (hadSelectionBefore || HasSelection) RaiseSelectionChanged();

        // 行内格式化：按在段落中的行内元素上时由它捕获（随后的 click 合成到它上面，链接可以点击）；
        // 匿名段落不在元素树中，否则由它的容器捕获
        var capture = pipeline.InlineFormattingEnabled && target.Render is { Kind: BoxKind.Inline } && !target.IsTextNode ? target
            : fragment.Element is AnonymousBlockElement { Parent: { } container } ? container : fragment.Element;
        _drag = new DragSession(raw.PointerId, capture, granularity, dragAnchor, dragWordStart, dragWordEnd,
            prevAnchor, prevAnchorOffset, prevFocus, prevFocusOffset, prevWasTouch, isTouch: false);
        if (capture.IsAttached) _root.Input.SetCapture(raw.PointerId, capture);
    }

    void StartTouchHold(in RawPointerEvent raw, Element target)
    {
        CancelTouchHold();
        if (!EnableTouchSelection) return;
        if (_root.Pipeline is not RenderPipeline) return;

        bool hadSelection = HasSelection;
        if (!TryResolve(target, raw.Position, forStart: true, out _, out _))
        {
            if (hadSelection) Clear();
            return;
        }

        var session = new TouchHoldSession(raw.PointerId, target, raw.Position, raw.Timestamp, hadSelection);
        _touchHold = session;
        if (_root.Clock is { } clock)
        {
            var duration = GestureSettings.Default.LongPressDuration;
            session.Timer = clock.Schedule(duration, () =>
            {
                session.Timer = null;
                if (session.Cancelled || !ReferenceEquals(_touchHold, session)) return;
                ActivateTouchHold(session);
            });
        }
    }

    void ActivateTouchHold(TouchHoldSession session)
    {
        if (session.Cancelled || !ReferenceEquals(_touchHold, session)) return;
        _touchHold = null;
        session.Timer?.Dispose();
        session.Timer = null;
        if (_root.Input.IsGestureClaimingTextSelection(session.PointerId)) return;
        if (_root.Pipeline is not RenderPipeline pipeline) return;
        if (!session.Target.IsAttached || !ReferenceEquals(session.Target.Root, _root)) return;

        var hit = pipeline.HitTest(session.LastPosition) ?? session.Target;
        if (!TryResolve(hit, session.LastPosition, forStart: true, out var fragment, out int offset))
            return;

        Element? prevAnchor = _anchorElement;
        int prevAnchorOffset = _anchorOffset;
        Element? prevFocus = _focusElement;
        int prevFocusOffset = _focusOffset;
        bool prevWasTouch = _isTouchSelection;

        EnsureRanges();
        _oldRangeElements.Clear();
        _oldRangeElements.AddRange(_ranges.Keys);

        SelectionGranularity granularity;
        int startOff, endOff;
        if (pipeline.GetUsedUserSelect(fragment.Element) == CssUserSelect.All)
        {
            granularity = SelectionGranularity.Paragraph;
            startOff = 0;
            endOff = fragment.Text.Length;
        }
        else
        {
            granularity = SelectionGranularity.Word;
            (startOff, endOff) = TextEditing.WordAt(fragment.Text, offset);
            if (startOff == endOff && fragment.Text.Length > 0)
            {
                startOff = Clamp(offset, 0, fragment.Text.Length - 1);
                endOff = startOff + 1;
            }
        }

        if (startOff >= endOff) return;

        _anchorElement = _focusElement = fragment.Element;
        _anchorOffset = startOff;
        _focusOffset = endOff;
        _isTouchSelection = true;
        _version++;
        EnsureRanges();
        RepaintChanged(includeRootOverlay: true);
        RaiseSelectionChanged();

        var capture = fragment.Element is AnonymousBlockElement { Parent: { } container } ? container : fragment.Element;
        _drag = new DragSession(session.PointerId, capture, granularity, fragment.Element, startOff, endOff,
            prevAnchor, prevAnchorOffset, prevFocus, prevFocusOffset, prevWasTouch, isTouch: true);
        if (capture.IsAttached) _root.Input.SetCapture(session.PointerId, capture);
    }

    void CancelTouchHold()
    {
        if (_touchHold is not { } hold) return;
        hold.Cancelled = true;
        hold.Timer?.Dispose();
        hold.Timer = null;
        _touchHold = null;
    }

    /// <summary>指针移动：更新触摸长按判定，或在拖动时把插入点移到指针处的文本位置。</summary>
    internal void PointerMove(in RawPointerEvent raw)
    {
        if (_touchHold is { } hold && raw.PointerId == hold.PointerId)
        {
            hold.LastPosition = raw.Position;
            float slop = GestureSettings.Default.SlopFor(PointerType.Touch);
            if (DistanceSquared(hold.StartPosition, raw.Position) > slop * slop)
            {
                CancelTouchHold();
            }
            else if (hold.Timer is null && raw.Timestamp > TimeSpan.Zero && hold.DownTimestamp > TimeSpan.Zero
                && raw.Timestamp - hold.DownTimestamp >= GestureSettings.Default.LongPressDuration)
            {
                ActivateTouchHold(hold);
            }
            return;
        }

        if (_drag is not { } drag || raw.PointerId != drag.PointerId) return;
        if (raw.Device == PointerType.Mouse && raw.Buttons == PointerButtons.None)
        {
            EndDrag();
            return;
        }
        if (_anchorElement is null) return;
        ExtendDrag(raw.Position, preferNearest: false);
        _autoScroll.Update(_anchorElement, raw.Position);
    }

    internal void StopAutoScroll() => _autoScroll.Stop();

    /// <summary>拖选进行中把焦点端移到视口坐标处。滚动后的跟随扩展用最近文本片段，避免命中表仍停在上一帧。</summary>
    void ExtendActiveDrag(Point position)
    {
        if (_handleDrag is { } handle)
        {
            ExtendToPointCore(position, moveStart: handle.MoveStart, preferNearest: true);
            return;
        }
        if (_drag is null) return;
        ExtendDrag(position, preferNearest: true);
    }

    void ExtendDrag(Point position, bool preferNearest)
    {
        if (_drag is not { } drag || _root.Pipeline is not RenderPipeline pipeline || _anchorElement is null) return;
        var hit = preferNearest ? null : pipeline.HitTest(position);
        if (!TryResolve(hit, position, forStart: false, out var fragment, out int offset)) return;

        int anchorOffset = _anchorOffset;
        int focusOffset = offset;
        Element anchorElement = _anchorElement;
        Element focusElement = fragment.Element;
        if (drag.Granularity == SelectionGranularity.Word && ReferenceEquals(fragment.Element, drag.AnchorElement))
        {
            // 双击或长按后拖动：按词扩展（与输入框一致）
            if (offset < drag.WordStart)
            {
                focusElement = anchorElement = fragment.Element;
                anchorOffset = drag.WordEnd;
                focusOffset = TextEditing.WordAt(fragment.Text, offset).Start;
            }
            else
            {
                focusOffset = Math.Max(drag.WordEnd, TextEditing.WordAt(fragment.Text, Math.Max(0, offset - 1)).End);
            }
        }
        else if (drag.Granularity == SelectionGranularity.Paragraph && ReferenceEquals(fragment.Element, drag.AnchorElement))
        {
            // 三击后拖动：整段成为选区
            anchorOffset = 0;
            focusOffset = fragment.Text.Length;
        }

        if (ReferenceEquals(_anchorElement, anchorElement) && ReferenceEquals(_focusElement, focusElement)
            && _anchorOffset == anchorOffset && _focusOffset == focusOffset) return;

        EnsureRanges();
        _oldRangeElements.Clear();
        _oldRangeElements.AddRange(_ranges.Keys);

        _anchorElement = anchorElement;
        _anchorOffset = anchorOffset;
        _focusElement = focusElement;
        _focusOffset = focusOffset;
        _version++;
        EnsureRanges();
        RepaintChanged(_isTouchSelection);
        RaiseSelectionChanged();
    }

    internal void PointerUp(long pointerId)
    {
        if (_touchHold is { } hold && hold.PointerId == pointerId)
        {
            bool shouldClear = hold.HadSelectionOnDown;
            CancelTouchHold();
            if (shouldClear) Clear();
            return;
        }
        if (_drag is { } drag && pointerId == drag.PointerId) EndDrag();
        if (_handleDrag is { } hd && pointerId == hd.PointerId) EndHandleDrag();
    }

    /// <summary>
    /// 指针被手势竞技场（如 Swipe / Pan）或滚动系统接管时调用：中止该指针上的拖选或触摸长按，
    /// 并撤销本次未完成拖动产生的误选区。
    /// </summary>
    internal void CancelDrag(long pointerId)
    {
        if (_touchHold is { } hold && hold.PointerId == pointerId)
            CancelTouchHold();

        if (_handleDrag is { } hd && hd.PointerId == pointerId)
            EndHandleDrag();

        if (_drag is not { } drag || drag.PointerId != pointerId) return;
        EndDrag();

        // 若本次拖动已经修改了选区，恢复拖动前的选区状态（避免滑动翻页/拖拽手势残留误选文本）
        bool changed = !ReferenceEquals(_anchorElement, drag.PrevAnchor)
            || !ReferenceEquals(_focusElement, drag.PrevFocus)
            || _anchorOffset != drag.PrevAnchorOffset
            || _focusOffset != drag.PrevFocusOffset
            || _isTouchSelection != drag.PrevWasTouch;
        if (!changed) return;

        bool prevTouch = _isTouchSelection;
        EnsureRanges();
        _oldRangeElements.Clear();
        _oldRangeElements.AddRange(_ranges.Keys);

        _anchorElement = drag.PrevAnchor is { IsAttached: true } pa && ReferenceEquals(pa.Root, _root) ? pa : null;
        _focusElement = drag.PrevFocus is { IsAttached: true } pf && ReferenceEquals(pf.Root, _root) ? pf : null;
        _anchorOffset = _anchorElement is not null ? drag.PrevAnchorOffset : 0;
        _focusOffset = _focusElement is not null ? drag.PrevFocusOffset : 0;
        _isTouchSelection = _anchorElement is not null && _focusElement is not null && drag.PrevWasTouch;
        _version++;
        EnsureRanges();
        RepaintChanged(prevTouch || _isTouchSelection);
        RaiseSelectionChanged();
    }

    internal void OnSubtreeRemoved(Element removed)
    {
        if (_touchHold is { } hold && removed.IsInclusiveAncestorOf(hold.Target))
            CancelTouchHold();
        if (_highlights is { Count: > 0 })
        {
            List<Element>? toRemove = null;
            foreach (var el in _highlights.Keys)
            {
                if (removed.IsInclusiveAncestorOf(el))
                    (toRemove ??= new List<Element>()).Add(el);
            }
            if (toRemove is not null)
            {
                for (int i = 0; i < toRemove.Count; i++) _highlights.Remove(toRemove[i]);
            }
        }
        if (_anchorElement is not null && removed.IsInclusiveAncestorOf(_anchorElement)
            || _focusElement is not null && removed.IsInclusiveAncestorOf(_focusElement))
            Clear();
    }

    /// <summary>选中段落的内容变化：偏移失效，按浏览器的做法取消选区。</summary>
    internal void OnTextChanged(Element changed)
    {
        if (_anchorElement is null || _focusElement is null) return;
        if (Scope(_anchorElement).IsInclusiveAncestorOf(changed) || Scope(_focusElement).IsInclusiveAncestorOf(changed))
            Clear();

        // 匿名段落的内容是容器的行内后代（不是它的子孙）：按容器判断
        static Element Scope(Element e) => e is AnonymousBlockElement { Parent: { } container } ? container : e;
    }

    void EndDrag()
    {
        _autoScroll.Stop();
        if (_drag is not { } drag) return;
        _drag = null;
        _root.Input.ReleaseCapture(drag.PointerId, drag.CaptureElement);
    }

    void RaiseSelectionChanged() => SelectionChanged?.Invoke();

    int NextClickCount(in RawPointerEvent raw, Element element)
    {
        // 双击 / 三击参数来自平台设置；没有平台服务时用 DefaultPlatformSettings 的默认值（500 ms / 4 px）
        var settings = _root.PlatformSettings;
        var interval = settings?.DoubleClickTime ?? TimeSpan.FromMilliseconds(MultiClickMilliseconds);
        double distance = settings?.DoubleClickDistance ?? MultiClickDistance;
        bool repeat = ReferenceEquals(_lastClickElement, element) && raw.Timestamp > TimeSpan.Zero && _lastClickTime > TimeSpan.Zero
            && raw.Timestamp - _lastClickTime >= TimeSpan.Zero
            && raw.Timestamp - _lastClickTime <= interval
            && Math.Abs(raw.Position.X - _lastClickPosition.X) <= distance
            && Math.Abs(raw.Position.Y - _lastClickPosition.Y) <= distance;
        _clickCount = repeat ? Math.Min(_clickCount + 1, 3) : 1;
        _lastClickElement = element;
        _lastClickTime = raw.Timestamp;
        _lastClickPosition = raw.Position;
        return _clickCount;
    }

    // ------------------------------------------------------------ 片段与命中

    readonly struct Fragment
    {
        public Fragment(Element element, RenderBox box, TextLayout layout)
        {
            Element = element;
            Box = box;
            Layout = layout;
            Text = layout.Text;
        }

        public readonly Element Element;
        public readonly RenderBox Box;
        public readonly TextLayout Layout;
        public readonly string Text;
    }

    bool IsSelectableTarget(Element element)
        => element.IsAttached && ReferenceEquals(element.Root, _root)
           && element is not InputElement && element is not GeneratedContentElement
           && AncestorInput(element) is null;

    Element? ResolveProgrammaticElement(Element element)
    {
        if (element.IsTextNode && element.Parent is { } parent) element = parent;
        if (element.Render is { Paragraph: { IsEmpty: false } }) return element;
        if (ResolveAnonymousTarget(element) is { } anon) return anon;
        return element;
    }

    static Element? ResolveAnonymousTarget(Element element)
    {
        var children = RenderPipeline.BoxChildrenOf(element);
        for (int i = 0; i < children.Count; i++)
            if (children[i] is AnonymousBlockElement { Render.Paragraph.IsEmpty: false } anon)
                return anon;
        return null;
    }

    static int ClampProgrammaticOffset(Element element, int offset)
    {
        if (offset < 0) return 0;
        if (element.Render?.Paragraph is { } para)
            return Clamp(offset, 0, para.Layout.Text.Length);
        return offset;
    }

    void AppendElementSelectionRects(RenderPipeline pipeline, Element element, List<Rect> destination)
    {
        if (!TryGetRange(element, out int start, out int end)) return;
        var box = element.Render;
        if (box is not { HasBox: true, Paragraph: { IsEmpty: false } para }) return;
        var tl = para.Layout;
        var localRects = new List<Rect>();
        if (para.Ranges is not null && pipeline.GetSelectableSpans(element, para, start, end, _spans))
        {
            for (int i = 0; i < _spans.Count; i++) tl.GetSelectionRects(_spans[i], localRects);
            _spans.Clear();
        }
        else
        {
            tl.GetSelectionRects(new TextRange(start, end), localRects);
        }
        if (localRects.Count == 0) return;

        var transform = pipeline.GetElementTransform(element);
        bool hasTransform = !transform.IsIdentity;
        for (int i = 0; i < localRects.Count; i++)
        {
            var r = localRects[i].Offset(box.ContentX, box.ContentY);
            if (hasTransform) r = r.TransformBounds(transform);
            destination.Add(r);
        }
    }

    /// <summary>帧管线绘制段落之前取本元素的选区（相对段落文本的偏移，已按当前文本长度截断）。</summary>
    internal bool TryGetRange(Element element, out int start, out int end)
    {
        start = end = 0;
        if (!HasSelection) return false;
        EnsureRanges();
        if (!_ranges.TryGetValue(element, out var range)) return false;
        int length = element.Render?.Paragraph?.Layout.Text.Length ?? 0;
        start = Clamp(range.Start, 0, length);
        end = Clamp(range.End, start, length);
        return start < end;
    }

    void EnsureRanges()
    {
        if (_rangesVersion == _version)
        {
            // 选区还在，但所有片段都暂时不可见（display:none 的子树）：每帧再试一次，重新可见时恢复高亮；
            // 同一帧内只重算一次，避免每个段落各遍历一遍整棵树
            if (_ranges.Count > 0 || _anchorElement is null || _emptyCheckedFrame == _root.FrameNumber) return;
            _emptyCheckedFrame = _root.FrameNumber;
        }
        _rangesVersion = _version;
        _ranges.Clear();
        if (!HasSelection) return;

        CollectFragments();
        int ai = IndexOf(_anchorElement!), fi = IndexOf(_focusElement!);
        if (ai < 0 || fi < 0) return;
        int ao = Clamp(_anchorOffset, 0, _fragments[ai].Text.Length);
        int fo = Clamp(_focusOffset, 0, _fragments[fi].Text.Length);
        if (ai > fi || (ai == fi && ao > fo))
        {
            (ai, fi) = (fi, ai);
            (ao, fo) = (fo, ao);
        }
        for (int i = ai; i <= fi; i++)
        {
            int start = i == ai ? ao : 0;
            int end = i == fi ? fo : _fragments[i].Text.Length;
            if (start < end) _ranges[_fragments[i].Element] = (start, end);
        }
    }

    int IndexOf(Element element)
    {
        for (int i = 0; i < _fragments.Count; i++)
            if (ReferenceEquals(_fragments[i].Element, element)) return i;
        return -1;
    }

    static bool OnSameLine(in Fragment a, in Fragment b)
    {
        float at = a.Box.ContentY, ab = at + a.Box.ContentHeight;
        float bt = b.Box.ContentY, bb = bt + b.Box.ContentHeight;
        return bt < ab - 0.5f && bb > at + 0.5f;
    }

    /// <summary>收集根下可选择、已布局的段落（文档顺序）。</summary>
    void CollectFragments()
    {
        _fragments.Clear();
        if (_root.Pipeline is not RenderPipeline pipeline) return;
        _walk.Clear();
        _walk.Add(_root.RootElement);
        while (_walk.Count > 0)
        {
            var e = _walk[_walk.Count - 1];
            _walk.RemoveAt(_walk.Count - 1);
            if (!e.IsAttached) continue;
            var box = e.Render;
            if (box is { HasBox: true, Paragraph: { IsEmpty: false } para }
                && e is not InputElement && e is not GeneratedContentElement
                && box.Style is { } style && style.Display != CssDisplay.None && style.Visibility == CssVisibility.Visible)
            {
                var access = pipeline.GetUsedUserSelect(e);
                if (access is CssUserSelect.Text or CssUserSelect.All)
                {
                    _fragments.Add(new Fragment(e, box, para.Layout));
                    continue; // 段落的后代是行内 run，没有独立的盒
                }
            }
            // 盒树子节点：行内格式化上下文的根取匿名段落与块级盒
            var children = RenderPipeline.BoxChildrenOf(e);
            for (int i = children.Count - 1; i >= 0; i--) _walk.Add(children[i]);
        }
    }

    /// <summary>
    /// 将指针位置解析为片段与偏移。<paramref name="forStart"/> 为 true 时遵循 <c>user-select: none</c>（不从不允许的元素开始选择）；
    /// 拖动时总是取最近的文本片段（可以拖出原始段落、越过行号与内边距）。
    /// </summary>
    bool TryResolve(Element? hit, Point position, bool forStart, out Fragment fragment, out int offset)
    {
        fragment = default;
        offset = 0;
        CollectFragments();
        if (_fragments.Count == 0) return false;
        var pipeline = (RenderPipeline)_root.Pipeline!;

        if (hit is not null)
        {
            if (hit.IsTextNode && hit.Parent is { } parent) hit = parent;
            if (hit is InputElement || AncestorInput(hit) is not null) return false;
            if (forStart && pipeline.GetUsedUserSelect(hit) == CssUserSelect.None) return false;
            // 行内格式化：命中的行内元素没有自己的盒，换成包含它的段落（text 或匿名段落）
            if (pipeline.InlineFormattingEnabled && hit.Render is { Kind: BoxKind.Inline } && pipeline.InlineParagraphHost(hit, position) is { } host)
                hit = host;
            for (var e = hit; e is not null; e = e.Parent)
            {
                for (int i = 0; i < _fragments.Count; i++)
                {
                    if (!ReferenceEquals(_fragments[i].Element, e)) continue;
                    fragment = _fragments[i];
                    offset = OffsetAt(pipeline, fragment, position);
                    return true;
                }
            }
        }

        int best = Nearest(pipeline, position);
        if (best < 0) return false;
        fragment = _fragments[best];
        // 按在非文本元素上（按钮似的 Div、图标）：只有当它包含最近的文本片段时才允许从空白处开始选择。
        // 否则不抢指针捕获 —— 否则随后的 click 会被合成到相邻的文本元素上，目标控件永远收不到点击。
        if (hit is not null && !ReferenceEquals(fragment.Element, hit) && !hit.IsInclusiveAncestorOf(fragment.Element))
            return false;
        offset = OffsetAt(pipeline, fragment, position);
        return true;
    }

    static InputElement? AncestorInput(Element element)
    {
        for (var e = element; e is not null; e = e.Parent)
            if (e is InputElement input) return input;
        return null;
    }

    static int OffsetAt(RenderPipeline pipeline, in Fragment fragment, Point position)
    {
        Point mapped = position;
        if (!pipeline.TryMapToElement(fragment.Element, position, out mapped)) mapped = position;
        var local = new Point(mapped.X - fragment.Box.ContentX, mapped.Y - fragment.Box.ContentY);
        var tp = fragment.Layout.HitTest(local);
        return Clamp(tp.Offset, 0, fragment.Text.Length);
    }

    /// <summary>离点最近的片段（按到内容盒的欧氏距离）。</summary>
    int Nearest(RenderPipeline pipeline, Point position)
    {
        int best = -1;
        float bestDistance = float.PositiveInfinity;
        for (int i = 0; i < _fragments.Count; i++)
        {
            var b = _fragments[i].Box;
            var rect = pipeline.MapRectToWindow(_fragments[i].Element, new Rect(b.ContentX, b.ContentY, b.ContentWidth, b.ContentHeight));
            float dx = position.X < rect.Left ? rect.Left - position.X
                : position.X > rect.Right ? position.X - rect.Right : 0;
            float dy = position.Y < rect.Top ? rect.Top - position.Y
                : position.Y > rect.Bottom ? position.Y - rect.Bottom : 0;
            float distance = dx * dx + dy * dy;
            if (distance >= bestDistance) continue;
            bestDistance = distance;
            best = i;
        }
        return best;
    }

    void RepaintChanged(bool includeRootOverlay = false)
    {
        // 原来与新选中的片段集合可能重叠：重复标脏无副作用（标记是幂等的）
        foreach (var element in _oldRangeElements) MarkSelectionDirty(element);
        foreach (var element in _ranges.Keys) MarkSelectionDirty(element);
        if (includeRootOverlay && _root.RootElement.IsAttached)
            _root.RootElement.MarkDirty(ElementDirtyFlags.Overlay);
        _oldRangeElements.Clear();
    }

    static void MarkHighlightsDirty(Element element)
    {
        MarkSelectionDirty(element);
        if (element is not AnonymousBlockElement)
        {
            var children = RenderPipeline.BoxChildrenOf(element);
            for (int i = 0; i < children.Count; i++)
                if (children[i] is AnonymousBlockElement anon)
                    anon.MarkDirty(ElementDirtyFlags.Overlay);
        }
    }

    static void MarkSelectionDirty(Element element)
    {
        // 选区与持久高亮画在字形之下（独立的矩形），不改变段落：只重录绘制，不重建段落
        element.MarkDirty(ElementDirtyFlags.Overlay);
        // 匿名文本（与行内格式化的匿名段落）由父元素的录制单元绘制（容器遍历子节点调用 PaintParagraph）
        if ((element.IsTextNode || element is AnonymousBlockElement) && element.Parent is { } parent) parent.MarkDirty(ElementDirtyFlags.Overlay);
    }

    static float DistanceSquared(Point a, Point b)
    {
        float dx = a.X - b.X, dy = a.Y - b.Y;
        return dx * dx + dy * dy;
    }

    static int Clamp(int value, int min, int max) => value < min ? min : value > max ? max : value;
}
