using System;
using System.Collections.Generic;
using System.Numerics;
using AwAUI.Css;
using AwAUI.Css.Values;
using AwAUI.Graphics;
using AwAUI.Scene;
using AwAUI.Text;

namespace AwAUI.UI;

public sealed partial class RenderPipeline
{
    /// <summary>命中测试表去重的祖先裁剪上下文（<see cref="HitEntry.ClipIndex"/> 索引）。</summary>
    internal readonly struct HitClip
    {
        public HitClip(Rect clip, in RoundRect clipShape)
        {
            Clip = clip;
            ClipShape = clipShape;
        }

        public readonly Rect Clip;
        public readonly RoundRect ClipShape;
    }

    /// <summary>命中测试表去重的非直角圆角半径（<see cref="HitEntry.RadiiIndex"/> 索引，0 表示直角矩形）。</summary>
    internal readonly struct HitRadii
    {
        public HitRadii(Size topLeft, Size topRight, Size bottomRight, Size bottomLeft)
        {
            TopLeft = topLeft;
            TopRight = topRight;
            BottomRight = bottomRight;
            BottomLeft = bottomLeft;
        }

        public readonly Size TopLeft, TopRight, BottomRight, BottomLeft;

        public bool Equals(in HitRadii other) =>
            TopLeft.Equals(other.TopLeft) && TopRight.Equals(other.TopRight)
            && BottomRight.Equals(other.BottomRight) && BottomLeft.Equals(other.BottomLeft);
    }

    /// <summary>命中测试表的一项：按绘制顺序记录，越靠后越在上层。紧凑 48B 布局（原 136B），裁剪与圆角按帧去重索引。</summary>
    internal readonly struct HitEntry
    {
        public HitEntry(Element element, Rect shapeRect, int clipIndex, int radiiIndex, bool pointerEventsNone, HitSpace? space, byte scrollbarAxis = 0)
        {
            Element = element;
            Space = space;
            ShapeRect = shapeRect;
            ClipIndex = clipIndex;
            RadiiIndex = radiiIndex;
            _flags = (byte)((pointerEventsNone ? 1 : 0) | (scrollbarAxis << 1));
        }

        /// <summary>表项所在的坐标空间（变换 / clip-path 的上下文之内）；null 为根空间。形状与裁剪都在这个空间中。</summary>
        public readonly HitSpace? Space;

        public readonly Element Element;
        public readonly Rect ShapeRect;
        public readonly int ClipIndex;
        public readonly int RadiiIndex;
        readonly byte _flags;

        /// <summary><c>pointer-events: none</c>：常规命中测试跳过它，DevTools 的拾取（忽略 pointer-events）仍可选中。</summary>
        public bool PointerEventsNone => (_flags & 1) != 0;

        /// <summary>滚动条命中项：1 横向、2 纵向；0 为元素本身。命中滚动条时 <see cref="HitTestCore"/> 仍返回滚动容器。</summary>
        public byte ScrollbarAxis => (byte)(_flags >> 1);
    }

    /// <summary>
    /// 录制单元的最大嵌套深度。更深的元素直接录进最近的外层单元：既限制光栅器重放嵌套 DisplayList 的递归深度，
    /// 也让极深的树不会产生同样多层的小列表。
    /// </summary>
    const int MaxUnitDepth = 24;

    /// <summary>逃逸检测（<see cref="RenderBox.ClipEscape"/>）沿祖先链的总步数上限；超出时所有层叠上下文按「逐块裁剪」处理（正确但不缓存）。</summary>
    const int MaxEscapeSteps = 4_000_000;

    readonly List<HitEntry> _hits = new();
    readonly List<HitClip> _hitClips = new();
    readonly List<HitRadii> _hitRadii = new();
    int _next3DContextId;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    int CurrentHitClipIndex()
    {
        int n = _hitClips.Count;
        if (n > 0)
        {
            var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_hitClips);
            ref readonly var last = ref span[n - 1];
            if (last.Clip.Equals(_hitClip) && last.ClipShape.Equals(_hitClipShape)) return n - 1;
            int min = Math.Max(0, n - 4);
            for (int i = n - 2; i >= min; i--)
            {
                ref readonly var c = ref span[i];
                if (c.Clip.Equals(_hitClip) && c.ClipShape.Equals(_hitClipShape)) return i;
            }
        }
        _hitClips.Add(new HitClip(_hitClip, in _hitClipShape));
        return n;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    int InternHitRadii(in RoundRect shape)
    {
        if (shape.IsRect) return 0;
        var r = new HitRadii(shape.TopLeft, shape.TopRight, shape.BottomRight, shape.BottomLeft);
        int n = _hitRadii.Count;
        if (n > 0)
        {
            var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_hitRadii);
            int min = Math.Max(0, n - 8);
            for (int i = n - 1; i >= min; i--)
                if (span[i].Equals(in r)) return i + 1;
        }
        _hitRadii.Add(r);
        return n + 1;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    void AddHit(Element element, in RoundRect shape, bool pointerEventsNone, byte scrollbarAxis = 0) =>
        _hits.Add(new HitEntry(element, shape.Rect, CurrentHitClipIndex(), InternHitRadii(in shape), pointerEventsNone, _hitSpace, scrollbarAxis));

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    void AddRectHit(Element element, Rect rect, bool pointerEventsNone, byte scrollbarAxis = 0) =>
        _hits.Add(new HitEntry(element, rect, CurrentHitClipIndex(), 0, pointerEventsNone, _hitSpace, scrollbarAxis));
    bool _has3DHits;
    readonly List<HitMonotonicRange> _hitMonotonicRanges = new();
    readonly List<HitMonotonicRun> _hitRuns = new();
    readonly Stack<List<HitMonotonicRun>> _hitRunScratchPool = new();
    readonly List<Element> _clipChain = new();

    /// <summary>启用单调轴二分剔除的最小子元素数量；更小的容器直接线性遍历，避免额外开销。</summary>
    internal const int MinMonotonicChildren = 16;

    /// <summary>单调轴二分剔除开关（默认开启；关闭用于差分对照测试）。</summary>
    internal bool MonotonicCullingEnabled { get; set; } = true;

    /// <summary>最近一次命中测试实际检查的 <see cref="HitEntry"/> 条目数（性能 / 回归测试用）。</summary>
    internal int LastHitTestChecks { get; private set; }

    /// <summary>命中测试表 <see cref="_hits"/> 中对应单调容器子项的连续区间（按后序排列，<see cref="HitEnd"/> 单调不减）。</summary>
    internal readonly struct HitMonotonicRange
    {
        public HitMonotonicRange(int hitStart, int hitEnd, int runStart, int runEnd, byte axis)
        {
            HitStart = hitStart;
            HitEnd = hitEnd;
            RunStart = runStart;
            RunEnd = runEnd;
            Axis = axis;
        }

        public readonly int HitStart, HitEnd;
        public readonly int RunStart, RunEnd;
        public readonly byte Axis;
    }

    /// <summary>单调容器中单个可见子项写入 <see cref="_hits"/> 的区间与其主轴墨迹范围（Min / Max 均单调不减）。</summary>
    internal readonly struct HitMonotonicRun
    {
        public HitMonotonicRun(int hitStart, int hitEnd, float min, float max)
        {
            HitStart = hitStart;
            HitEnd = hitEnd;
            Min = min;
            Max = max;
        }

        public readonly int HitStart, HitEnd;
        public readonly float Min, Max;
    }

    List<HitMonotonicRun> RentHitRunScratch() => _hitRunScratchPool.Count > 0 ? _hitRunScratchPool.Pop() : new List<HitMonotonicRun>();

    void ReturnHitRunScratch(List<HitMonotonicRun> list)
    {
        list.Clear();
        _hitRunScratchPool.Push(list);
    }
    readonly List<Element> _escapePath = new();
    readonly List<RenderBox> _positionedScratch = new();
    readonly List<Element> _recordedElements = new();

    /// <summary>当前录制目标；为 null 时只遍历（重建命中测试表、记录图片可见性），不录制。</summary>
    DrawingContext? _dc;
    Rect _hitClip;
    RoundRect _hitClipShape;
    int _suppress;

    /// <summary>当前录制单元所在的层叠上下文：它的外部裁剪链在合成时已经施加，单元内部只施加位于它之内的裁剪。</summary>
    Element? _clipScope;

    int _unitDepth;
    int _recordedUnits;
    int _reusedUnits;

    readonly List<HitClip> _materializeClipList = new(4);
    readonly List<int> _materializeClipSrcIdx = new(4);
    readonly List<HitRadii> _materializeRadiiList = new(4);
    readonly List<int> _materializeRadiiSrcIdx = new(4);

    /// <summary>
    /// 一个录制单元的命中表快照。只在以下条件下缓存：录制期间没有发生「只有遍历才会产生的副作用」
    /// （替换内容可见性、背景滤镜读取范围、滚动条快路径候选），且所有条目的坐标空间与裁剪上下文都等于单元开始录制时的值。
    /// 表格以单元的 <see cref="DisplayList"/> 实例为键：缓存列表重录后键随之换新，失效条件与 DisplayList 缓存完全一致。
    /// 底层数组保留在实例上供下次物化复用，避免滚动虚拟化时每帧重复分配 <see cref="HitEntry"/>[] / <see cref="HitClip"/>[] / <see cref="HitRadii"/>[]。
    /// </summary>
    internal sealed class UnitHitCache
    {
        HitEntry[]? _entries;
        HitClip[]? _localClips;
        HitRadii[]? _localRadii;
        HitMonotonicRange[]? _monotonicRanges;
        HitMonotonicRun[]? _monotonicRuns;

        public UnitHitCache(DisplayList forList, Rect startClip, RoundRect startClipShape, int nestedUnits, long layeringSerial)
            => SetMetadata(forList, startClip, startClipShape, nestedUnits, layeringSerial);

        /// <summary>
        /// 改写元数据（每个 <see cref="RenderBox"/> 复用一个实例与底层数组，重录时不再分配）：
        /// 录制时只留下元数据、不复制命中表；单元第一次被复用时才把遍历产生的条目物化进来（见 <see cref="MaterializeHits"/>）。
        /// </summary>
        public void SetMetadata(DisplayList forList, Rect startClip, RoundRect startClipShape, int nestedUnits, long layeringSerial)
        {
            DropEntries();
            ForList = forList;
            StartClip = startClip;
            StartClipShape = startClipShape;
            NestedUnits = nestedUnits;
            LayeringSerial = layeringSerial;
            Origin = default;
            HasInnerClip = false;
            IsComplete = false;
        }

        /// <summary>丢弃已物化的条目（保留元数据与底层数组，清空托管引用避免保留已卸载元素）：下次复用时遍历一次，再按当时的坐标重新物化。</summary>
        public void DropEntries()
        {
            if (EntryCount > 0 && _entries is not null)
                Array.Clear(_entries, 0, EntryCount);
            HasEntries = false;
            EntryCount = 0;
            LocalClipCount = 0;
            LocalRadiiCount = 0;
            MonotonicRangeCount = 0;
            MonotonicRunCount = 0;
        }

        /// <summary>使元数据失效但保留实例与底层数组，供下次录制复用。</summary>
        public void Invalidate()
        {
            DropEntries();
            ForList = null!;
        }

        public bool IsSmall => _entries is not { Length: > 16 } && _localClips is not { Length: > 16 }
            && _localRadii is not { Length: > 16 } && _monotonicRanges is not { Length: > 16 }
            && _monotonicRuns is not { Length: > 16 };

        public HitEntry[] RentEntriesBuffer(int count)
        {
            if (_entries is null || _entries.Length < count)
                _entries = new HitEntry[count];
            else if (count < EntryCount)
                Array.Clear(_entries, count, EntryCount - count);
            return _entries;
        }

        public HitClip[] RentLocalClipsBuffer(int count)
        {
            if (_localClips is null || _localClips.Length < count)
                _localClips = new HitClip[count];
            return _localClips;
        }

        public HitRadii[] RentLocalRadiiBuffer(int count)
        {
            if (_localRadii is null || _localRadii.Length < count)
                _localRadii = new HitRadii[count];
            return _localRadii;
        }

        public HitMonotonicRange[] RentMonotonicRangesBuffer(int count)
        {
            if (_monotonicRanges is null || _monotonicRanges.Length < count)
                _monotonicRanges = new HitMonotonicRange[count];
            return _monotonicRanges;
        }

        public HitMonotonicRun[] RentMonotonicRunsBuffer(int count)
        {
            if (_monotonicRuns is null || _monotonicRuns.Length < count)
                _monotonicRuns = new HitMonotonicRun[count];
            return _monotonicRuns;
        }

        public void CommitEntries(int entryCount, int localClipCount, int localRadiiCount, int monotonicRangeCount, int monotonicRunCount,
            Rect startClip, RoundRect startClipShape, int nestedUnits, long layeringSerial,
            Point origin, bool hasInnerClip, bool isComplete)
        {
            HasEntries = true;
            EntryCount = entryCount;
            LocalClipCount = localClipCount;
            LocalRadiiCount = localRadiiCount;
            MonotonicRangeCount = monotonicRangeCount;
            MonotonicRunCount = monotonicRunCount;
            StartClip = startClip;
            StartClipShape = startClipShape;
            NestedUnits = nestedUnits;
            LayeringSerial = layeringSerial;
            Origin = origin;
            HasInnerClip = hasInnerClip;
            IsComplete = isComplete;
        }

        /// <summary>快照所属的录制结果：只有 <see cref="RenderBox.Cache"/> 仍是这份列表时快照才有效。</summary>
        public DisplayList ForList { get; private set; } = null!;

        /// <summary>是否已物化命中表条目；false 表示尚未物化（第一次复用时填充）。</summary>
        public bool HasEntries { get; private set; }
        public int EntryCount { get; private set; }
        public int LocalClipCount { get; private set; }
        public int LocalRadiiCount { get; private set; }
        public int MonotonicRangeCount { get; private set; }
        public int MonotonicRunCount { get; private set; }

        public ReadOnlySpan<HitEntry> EntriesSpan => _entries is not null ? _entries.AsSpan(0, EntryCount) : ReadOnlySpan<HitEntry>.Empty;
        public ReadOnlySpan<HitClip> LocalClipsSpan => _localClips is not null ? _localClips.AsSpan(0, LocalClipCount) : ReadOnlySpan<HitClip>.Empty;
        public ReadOnlySpan<HitRadii> LocalRadiiSpan => _localRadii is not null ? _localRadii.AsSpan(0, LocalRadiiCount) : ReadOnlySpan<HitRadii>.Empty;
        public ReadOnlySpan<HitMonotonicRange> MonotonicRangesSpan => _monotonicRanges is not null ? _monotonicRanges.AsSpan(0, MonotonicRangeCount) : ReadOnlySpan<HitMonotonicRange>.Empty;
        public ReadOnlySpan<HitMonotonicRun> MonotonicRunsSpan => _monotonicRuns is not null ? _monotonicRuns.AsSpan(0, MonotonicRunCount) : ReadOnlySpan<HitMonotonicRun>.Empty;

        public Rect StartClip { get; private set; }
        public RoundRect StartClipShape { get; private set; }

        /// <summary>物化命中表条目时单元边框盒的绝对原点；局部原点单元滚动平移后可按 (Border - Origin) 增量重放而无需重建。</summary>
        public Point Origin { get; private set; }

        /// <summary>快照中是否存在内部裁剪或滚动条命中项；无内部裁剪时平移重放可精确复用外层裁剪上下文。</summary>
        public bool HasInnerClip { get; private set; }

        /// <summary>物化快照时单元墨迹是否完整落入裁剪视口（没有任何后代被剔除）；完整时才可安全平移重放。</summary>
        public bool IsComplete { get; private set; }

        /// <summary>录制时的层叠结构版本：层叠项顺序、逃逸裁剪等变化后命中表也要重新生成（保守地退回遍历）。</summary>
        public long LayeringSerial { get; private set; }

        /// <summary>录制时该单元子树内的其他录制单元数：重放时它们同样算作复用（FrameTimings）。</summary>
        public int NestedUnits { get; private set; }
    }

    static void SetHitCache(RenderBox b, DisplayList list, Rect startClip, RoundRect startClipShape, int nestedUnits, long layeringSerial)
    {
        if (b.HitCache is { } cache) cache.SetMetadata(list, startClip, startClipShape, nestedUnits, layeringSerial);
        else b.HitCache = new UnitHitCache(list, startClip, startClipShape, nestedUnits, layeringSerial);
    }

    /// <summary>
    /// 树上没有变化、但需要整帧重绘时，命中表可以按录制单元原样重放：见 <see cref="TryReplayHits"/>。
    /// 快照存在 <see cref="RenderBox.HitCache"/> 上，并以 <see cref="UnitHitCache.ForList"/> 与 <see cref="RenderBox.Cache"/>
    /// 的引用相等作为有效条件（等同于以 DisplayList 实例为键，但不需要弱表的句柄分配）。
    /// </summary>
    static UnitHitCache? GetHitCache(RenderBox b)
        => b.Cache is { } list && b.HitCache is { } cache && ReferenceEquals(cache.ForList, list) ? cache : null;

    /// <summary>复用绘制上下文的上限。单元的实现会递归，所以中级单元同时借用的数量与树深有关。</summary>
    const int MaxPooledDrawingContexts = 32;

    readonly Stack<DrawingContext> _dcPool = new();

    /// <summary>
    /// 绘制阶段的单调计数器：遍历被跳过的单元在复用时才需要重放的副作用会让它加一
    /// （替换内容的 <c>NotePainted</c>、滚动条像素搬移的候选命中项）。单元录制前后比较它即可知道子树里有没有副作用。
    /// </summary>
    long _paintSideEffectSerial;

    /// <summary>
    /// 绘制阶段的单调计数器：录制了平移后不能与整树重建逐位相同的绝对坐标内容（变换、clip-path、背景滤镜、带输入范围的滤镜图层），
    /// 或合成了含有这类内容 / 按绝对坐标录制的单元时加一。单元录制前后比较它得到 <see cref="RenderBox.CacheAbsoluteContent"/>。
    /// </summary>
    long _absoluteContentSerial;

    /// <summary>
    /// 绘制阶段的单调计数器：录制了 <c>background-attachment: fixed</c> 的元素（或其所属单元被复用）时加一。
    /// 单元录制前后比较它得到 <see cref="RenderBox.CacheFixedBackground"/>：此类单元在原点或视口变化时不能平移复用。
    /// </summary>
    long _fixedBackgroundSerial;

    /// <summary>当前（下一次）绘制轮次。失效标记 <see cref="RenderBox.DirtySerial"/> 与缓存 <see cref="RenderBox.CacheSerial"/> 都以它计。</summary>
    long _paintSerial = 1;

    /// <summary>缓存世代：缩放变化、<see cref="InvalidateAll"/> 等全局变化时加一，所有元素缓存随之作废。</summary>
    int _cacheEpoch = 1;

    /// <summary>层叠结构（定位、z-index、opacity、元素树结构）的版本；变化后重新收集层叠项并重新做逃逸检测。</summary>
    long _layeringSerial;
    bool _escapeDirty = true;
    bool _escapeEverywhere;

    // 损伤跟踪（逻辑像素）：本轮所有变化的旧、新墨迹之并（包围盒）与它的分解
    Rect _damage;
    bool _damageAll = true;
    readonly List<RenderBox> _damageBoxes = new();
    List<RenderBox>? _outgrownLayerBoxes;

    // A text-only update still records a complete list. Narrow only the raster damage,
    // in the box's own coordinate space, before mapping through ancestor effects.
    Dictionary<RenderBox, float>? _textTailDamage;
    Dictionary<RenderBox, Rect>? _textColorDamage;
    long _paintedSelectionVersion;
    bool _firstTextLayoutPass;

    // 即使背景和边框的声明未变，currentColor 也可能改变整盒像素。
    bool CanLimitColorDamage(ComputedStyle old, ComputedStyle next) =>
        !old.Color.Equals(next.Color) && old.Visibility == next.Visibility
        && PlainInkStyle(old) && PlainInkStyle(next) && old.TextShadow.IsNone && next.TextShadow.IsNone
        && old.BackgroundImage.IsNone && next.BackgroundImage.IsNone
        && old.ResolveColor(old.BackgroundColor).Equals(next.ResolveColor(next.BackgroundColor))
        && ReferenceEquals(old.BackgroundGroup, next.BackgroundGroup) && ReferenceEquals(old.BorderGroup, next.BorderGroup)
        && ReferenceEquals(old.EffectsGroup, next.EffectsGroup) && BoxPainter.GetBorderWidths(next, _scale).IsZero;

    Rect DamageInk(RenderBox b, bool allowRecolor)
    {
        if (allowRecolor && _textColorDamage is { Count: > 0 } && _textColorDamage.TryGetValue(b, out var run)
            && !_scrollRepaint && !_forceRepaint && !_effectsSeen && _root is { Selection.HasSelection: false }
            && _root.Selection.SelectionVersion == _paintedSelectionVersion)
        {
            var rect = b.Ink;
            float pad = 2 / _scale;
            float left = Math.Max(rect.Left, b.ContentX + run.Left - pad);
            float right = Math.Min(rect.Right, b.ContentX + run.Right + pad);
            if (right > left) return Rect.FromLTRB(left, rect.Top, right, rect.Bottom);
        }
        if (_textTailDamage is null || !_textTailDamage.TryGetValue(b, out float top)
            || _scrollRepaint || _forceRepaint || b.HasEffects || b.Element.HasVisualSlotOrOverride
            || b.Paragraph is not { } paragraph || _root is null || _root.Selection.HasSelection
            || _root.Selection.SelectionVersion != _paintedSelectionVersion)
            return InkInRoot(b);

        var ink = b.Ink;
        float y = b.ContentY + top - GlyphExtentEm * paragraph.MaxFontSize - 1;
        if (y <= ink.Top || y >= ink.Bottom) return InkInRoot(b);
        var suffix = Rect.FromLTRB(ink.Left, y, ink.Right, ink.Bottom);
        return _effectsSeen ? MapDamageToRoot(b.Element.Parent, suffix) : suffix;
    }

    /// <summary>损伤分解的最大矩形数；再多就合并浪费最小的一对（宿主与后端逐矩形重放的成本随矩形数线性增长）。</summary>
    const int MaxDamageRects = 4;

    /// <summary>损伤区域的互不相连分解（逻辑像素，至多 <see cref="MaxDamageRects"/> 个）。</summary>
    readonly List<Rect> _damageRects = new(MaxDamageRects);

    Rect? _lastDamage;
    Rect[]? _lastDamageRects;

    static readonly Rect s_noClip = new(-1e9f, -1e9f, 2e9f, 2e9f);

    /// <summary>
    /// 最近一次重录相对上一帧的损伤区域（逻辑像素，已与视口求交，可能为空矩形表示像素没有变化）；为 null 表示整帧都要重画。
    /// 只在 <see cref="FrameVersion"/> 恰好比上次光栅化时大 1 时可用于局部光栅化（<see cref="UIHost"/> 据此给软件后端传 <see cref="RenderOptions.Damage"/>）。
    /// </summary>
    public Rect? LastDamage => _lastDamage;

    /// <summary>
    /// 最近一次重录相对上一帧的损伤分解（逻辑像素，已与视口求交、互不重叠）：宿主应让支持多矩形的后端按这些矩形分别重画，
    /// 而不是按 <see cref="LastDamage"/> 的包围盒重画。为 null 表示按包围盒重画（整帧、单个矩形，
    /// 或存在背景滤镜——背景滤镜读取目标上已有的像素，分解出的空洞会读到上一帧的内容）。只在 <see cref="LastDamage"/>
    /// 同样可用时有效。
    /// </summary>
    public IReadOnlyList<Rect>? LastDamageRects => _lastDamageRects;

    /// <summary>最近一次绘制中重新录制了 DisplayList 的元素（录制单元），按录制完成顺序。DevTools 的重绘闪烁与测试使用。</summary>
    public IReadOnlyList<Element> LastRecordedElements => _recordedElements;

    /// <summary>借用一个绘制上下文：稳态帧复用其 Resources 列表、引用索引与状态栈的后备存储。</summary>
    DrawingContext RentDrawingContext(int initialCapacity)
    {
        if (_dcPool.Count > 0)
        {
            var pooled = _dcPool.Pop();
            pooled.Reset(initialCapacity);
            return pooled;
        }
        return new DrawingContext(initialCapacity);
    }

    /// <summary>归还绘制上下文。保留 <= 4 KB 的小型命令缓冲，避免稳态帧每单元反复向 ArrayPool 租还。</summary>
    void ReturnDrawingContext(DrawingContext dc, int initialCapacity = 0)
    {
        if (_dcPool.Count >= MaxPooledDrawingContexts)
        {
            dc.Dispose();
            return;
        }
        dc.ResetForPool(4096);
        _dcPool.Push(dc);
    }

    /// <summary>
    /// 绘制阶段：按 CSS 2.1 附录 E 的简化层叠顺序录制。每个层叠上下文内依次是：自身背景与边框 → z 为负的子上下文 →
    /// 常规流内容（按树序，每个元素先背景边框后内容，溢出裁剪作用于其后代）→ z 为 0 / auto 的定位元素与子上下文（树序）→
    /// z 为正的子上下文。层叠上下文由根、z-index 不为 auto 的定位元素或 flex 项、opacity &lt; 1 的元素、fixed / sticky 建立；
    /// opacity 用离屏图层实现。定位元素脱离树序绘制时按其包含块链重新施加祖先的溢出裁剪（绝对定位元素不受包含块之外的祖先裁剪，
    /// fixed 不受任何祖先裁剪）。
    /// <para>
    /// <b>增量录制</b>：每个元素（以及每个层叠上下文的内部）是一个录制单元，DisplayList 按自身边框盒原点的局部坐标缓存，
    /// 由外层单元以「平移 + <see cref="DrawingContext.DrawDisplayList"/>」合成。单元在以下情况重录：自身或后代有绘制脏标记、
    /// 子树内任何元素的局部几何或相对父元素的偏移变化、剔除结果可能不同、全局世代变化。只移动了位置的子树不重录，
    /// 只是外层单元重新合成它。命中测试表每次绘制都重建：对缓存的子树一般只遍历、不录制；上下文与副作用都允许时
    /// 直接把该单元录制时的命中表项拼回（<see cref="TryReplayHits"/>），连遍历也省掉。
    /// </para>
    /// </summary>
    void PaintPass(UIRoot root, bool geometryChanged, bool fullInk = true)
    {
        _visualPaintSerial++;
        var rootEl = root.RootElement;
        _layerTree = null;
        _layerStack.Clear();
        _suppressLayerPush = _buildLayerTree ? 0 : 1;
        bool directFrame = ReuseRootDisplayListBuffer && !_buildLayerTree;
        var dc = RentDrawingContext(directFrame ? 0 : 4096);
        if (directFrame)
        {
            if (!_rootFrameBufToggle) dc.ResetForFrame(ref _rootFrameBufA);
            else dc.ResetForFrame(ref _rootFrameBufB);
        }
        _dc = dc;
        _hits.Clear();
        _hitClips.Clear();
        _stretchSpaceCount = 0;
        _hitRadii.Clear();
        _next3DContextId = 0;
        _has3DHits = false;
        _hitMonotonicRanges.Clear();
        _hitRuns.Clear();
        _recordedElements.Clear();
        _hitClip = s_noClip;
        _hitClipShape = default;
        _hitSpace = null;
        _transformDepth = 0;
        _slotDepth = 0;
        _backdrops.Clear();
        _suppress = 0;
        _unitDepth = 0;
        _recordedUnits = _reusedUnits = 0;
        TextPairsRecorded = 0;
        _clipScope = rootEl;
        _cull = new Rect(0, 0, Math.Max(1, _viewport.Width), Math.Max(1, _viewport.Height));
        if (_escapeDirty) ComputeClipEscapes(rootEl);

        if (!_incremental || SuppressDamageTracking) _damageAll = true;
        // 大批宽度叶子已在布局时登记旧墨迹。没有待合成的变化时，可以在墨迹后序遍历
        // 的入栈阶段登记其余旧损伤并失效缓存，不必再从根单独遍历一次。
        bool fuse = geometryChanged && _compositeChanged.Count == 0 && CanUseDenseInk()
            && (rootEl.DirtyFlags & DirtyMasks.SelfPaint) == 0;
        if (!fuse) InvalidatePaintDirtyCaches(rootEl, geometryChanged);
        // 合成变化会改写祖先的墨迹，因此要先收集旧墨迹。
        ApplyCompositeChanges();
        // 墨迹只取决于布局几何与（会标记绘制脏的）样式变化：没有布局几何变化时（例如 InvalidateAll /
        // 滚动条样式变化触发的整帧重绘）只沿绘制脏路径重算，不再遍历整棵树。合成属性的变化已由
        // ApplyCompositeChanges 就地更新。调用方在 _scrollInkMixed 时把 geometryChanged 置为 true。
        _outgrownLayerBoxes?.Clear();
        ComputeInk(rootEl, dirtyOnly: !geometryChanged || !fullInk, allowMonotonicReuse: !geometryChanged, fuse: fuse);
        CollectNewDamage();
        try
        {
            var rootBox = rootEl.Render;
            if (rootBox?.Style is { } rs && rootBox.HasBox)
            {
                RecordRoot(rootEl, rootBox, rs, dc);
                // 极少数场景：未声明足够 PaintOverflow 的 DrawingSurface(ClipToBounds = false) 位于离屏效果图层内，
                // 录制期间观测到的越界墨迹超出了外层 PushLayer 的既有范围；此处已更新其 Ink 与 LayerInk，
                // 仅作废受影响的图层缓存并重录一次即可在当帧得到完整无裁剪的结果。
                if (_outgrownLayerBoxes is { Count: > 0 } outgrown)
                {
                    for (int i = 0; i < outgrown.Count; i++)
                    {
                        for (var x = outgrown[i]; x is not null; x = x.Element.Parent?.Render)
                        {
                            x.Cache = null;
                            x.HitCache = null;
                            x.LayerCache = null;
                        }
                    }
                    outgrown.Clear();
                    while (_layerStack.Count > 0) PopLayerFrame(resumeParent: false);
                    if (directFrame)
                    {
                        if (!_rootFrameBufToggle)
                        {
                            _ = dc.FinishReusing(ref _rootFrameBufA);
                            dc.ResetForFrame(ref _rootFrameBufA);
                        }
                        else
                        {
                            _ = dc.FinishReusing(ref _rootFrameBufB);
                            dc.ResetForFrame(ref _rootFrameBufB);
                        }
                    }
                    else
                    {
                        dc.Reset(4096);
                    }
                    _hits.Clear();
                    _hitClips.Clear();
                    _stretchSpaceCount = 0;
                    _hitRadii.Clear();
                    _next3DContextId = 0;
                    _has3DHits = false;
                    _hitMonotonicRanges.Clear();
                    _hitRuns.Clear();
                    _recordedElements.Clear();
                    _hitClip = s_noClip;
                    _hitClipShape = default;
                    _hitSpace = null;
                    _transformDepth = 0;
                    _slotDepth = 0;
                    _backdrops.Clear();
                    _suppress = 0;
                    _unitDepth = 0;
                    _recordedUnits = _reusedUnits = 0;
                    _clipScope = rootEl;
                    _shiftCandidateHitIndex = -1;
                    RecordRoot(rootEl, rootBox, rs, dc);
                    outgrown.Clear();
                }
            }
        }
        finally
        {
            while (_layerStack.Count > 1) PopLayerFrame(resumeParent: false);
            _dc = null;
            _clipScope = null;
            _hitSpace = null;
        }
        if (!_damageAll) ExpandBackdropDamage();
        if (directFrame)
        {
            _rootFrameBufToggle = !_rootFrameBufToggle;
            _frame = _rootFrameBufToggle
                ? dc.FinishReusing(ref _rootFrameBufA)
                : dc.FinishReusing(ref _rootFrameBufB);
        }
        else
        {
            _frame = dc.Finish();
        }
        if (_layerStack.Count > 0)
        {
            var finishedRoot = PopLayerFrame(resumeParent: false);
            MaterializeDrawingContextSlices(finishedRoot, 0, dc, _frame);
            _layerTree = BuildLayerDescription(finishedRoot);
        }
        ReturnDrawingContext(dc);
        if (_activeVisualSlotCount != 0) _visualSlots.TouchVersion();
        FinishFrameDamage(root);
        _root?.ImagesOrNull?.AfterPaint();
    }

    void RecordRoot(Element rootEl, RenderBox rootBox, ComputedStyle rs, DrawingContext dc)
    {
        if (_buildLayerTree)
        {
            PushLayerFrame(
                rootEl.UniqueId,
                LayerId.FromElementId(rootEl.UniqueId),
                LayerFrameKind.Content,
                rootBox.Border,
                CompositorProps.Identity,
                clip: null,
                LayerReasons.Root,
                dc,
                dc.CommandByteLength,
                attachToParent: false);
        }
        // 根元素的背景铺满画布（CSS 的画布背景传播）；若根元素使用了 background-blend-mode，则由根的 PaintBackground 在隔离组内绘制画布背景色以便参与混合
        bool rootBlendsCanvasBg = rs.Visibility == CssVisibility.Visible && rs.Display != CssDisplay.Contents
            && rs.Opacity > 0 && !rootBox.EffectsInvisible && BoxPainter.HasBackgroundBlendMode(rs);
        if (!rootBlendsCanvasBg)
        {
            var bg = rs.ResolveColor(rs.BackgroundColor);
            if (!bg.IsTransparent) dc.FillRect(new Rect(0, 0, _viewport.Width, _viewport.Height), bg);
        }
        PaintStackingContext(rootBox, isRoot: true);
        PaintTouchSelectionHandles(dc);
    }

    void CollectNewDamage()
    {
        if (_damageAll) return;
        foreach (var b in _damageBoxes)
            if (b.HasBox && b.Element.IsAttached) AddDamage(DamageInk(b, allowRecolor: true));
    }

    void FinishFrameDamage(UIRoot root)
    {
        _frameVersion++;
        if (_buildLayerTree) FinalizeSceneFrame();
        else
        {
            _sceneFrame = null;
            _lastSceneDiff = null;
            _lastLayerTreeResult = null;
        }
        _forceRepaint = false;
        if (_damageAll)
        {
            _lastDamage = null;
            _lastDamageRects = null;
        }
        else
        {
            var d = _damage.Intersect(_cull);
            _lastDamage = d.Width > 0 && d.Height > 0 ? d : Rect.Empty;
            _lastDamageRects = DecomposeDamage(d);
            // 纯滚动帧：只保留新露出的条带作为损伤，搬移由宿主交给后端（帧缓冲里已有的像素不动）
            TryApplyScrollShift();
            // 纯滚动帧的精确矩形由 LastScrollDamage 给出（设备像素），不再使用这里的逻辑像素分解
            if (LastScrollShift is not null) _lastDamageRects = null;
        }
        _damageAll = false;
        _damage = Rect.Empty;
        _damageBoxes.Clear();
        _textTailDamage?.Clear();
        _paintedSelectionVersion = root.Selection.SelectionVersion;
        _damageRects.Clear();
        _paintSerial++;
    }

    Rect _cull;
    readonly Stack<(Element Element, bool Exit)> _inkStack = new();

    /// <summary>子树的墨迹完全在视口之外时不必录制（命中测试也不可能命中视口外的点）。</summary>
    bool Culled(RenderBox b) => !b.Ink.Intersects(_cull);

    /// <summary>
    /// 自底向上算出每个盒的墨迹范围（显式栈，后序）。<paramref name="dirtyOnly"/> 时只重算带绘制脏标记的路径
    /// （没有布局变化的帧：其余盒的墨迹不变）。
    /// </summary>
    bool _treeHasOverflowClip = true;

    // 行内格式化可能把 DOM 子节点映射到另一组匿名盒，不能直接使用元素的稀疏下标。
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    static List<Element> DirtyBoxBranches(Element e) =>
        e.Render?.Flow?.OwnBoxes ?? e.DirtyBranches ?? e._children;

    bool CanUseDenseInk() => !_damageAll && !_lastGeometryFullWalk && !_forceRepaint && !_scrollRepaint
            && !_scrollInkMixed && !_effectsSeen && !ForceFullGeometryWalk && _damageBoxes.Count >= 128
            && !_hasTableBoxes && _markers.Count == 0 && _generated.Count == 0 && _inlineFilterAtomics.Count == 0;

    void ComputeInk(Element rootEl, bool dirtyOnly, bool allowMonotonicReuse = true, bool fuse = false)
    {
        bool textPairs = _denseTextPaintSerial == _paintSerial && !_hasTableBoxes
            && _generated.Count == 0 && _markers.Count == 0 && _inlineFilterAtomics.Count == 0;
        // 密集的局部尺寸更新有时仍需从根验证布局。普通流子树的几何变化已由
        // WalkGeometry 沿祖先链登记；保留上次的裁剪标志，避免跳过静态裁剪容器时漏报。
        bool dense = !dirtyOnly && CanUseDenseInk();
        if (!dirtyOnly && !dense) _treeHasOverflowClip = false;
        var inkMask = dense ? DirtyMasks.Repaint | ElementDirtyFlags.Layout | ElementDirtyFlags.LiveText : DirtyMasks.Repaint;
        var stack = _inkStack;
        stack.Clear();
        stack.Push((rootEl, false));
        while (stack.Count > 0)
        {
            var (e, exit) = stack.Pop();
            var b = e.Render;
            if (b is null) continue;
            if (!exit)
            {
                if (fuse && ((e.DirtyFlags | e.DescendantDirtyFlags) & DirtyMasks.Repaint) != 0)
                {
                    if (!b.HasBox || b.Kind != BoxKind.Container && e.ChildCount != 0)
                        InvalidatePaintDirtyCaches(e, true, subtree: true);
                    else
                    {
                        b.DirtySerial = _paintSerial;
                        DamageCoversSubtree(e, b, true);
                    }
                }
                b.InkDirty = false;
                if (!b.HasBox || b.Kind == BoxKind.Inline)
                {
                    b.Ink = b.ContentInkLocal = default;
                    b.MonotonicChildAxis = RenderBox.MonotonicNone;
                    continue;
                }
                if (!_treeHasOverflowClip && b.Style is { } clipStyle && ClipsOverflow(clipStyle) && clipStyle.Display != CssDisplay.Contents)
                    _treeHasOverflowClip = true;
                if (dirtyOnly && allowMonotonicReuse && _denseTextPaintSerial != _paintSerial
                    && b.MonotonicChildAxis != RenderBox.MonotonicNone && TryKeepContainerInk(e, b)) continue;
                if (b.Kind != BoxKind.Container && _markers.Count == 0)
                {
                    b.MonotonicChildAxis = RenderBox.MonotonicNone;
                    FinishInk(b, OwnInk(b));
                    continue;
                }
                stack.Push((e, true));
                if (b.Kind == BoxKind.Container)
                {
                    var ch = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(dirtyOnly && allowMonotonicReuse ? DirtyBoxBranches(e) : BoxChildrenOf(e));
                    for (int i = 0; i < ch.Length; i++)
                    {
                        var c = ch[i];
                        if ((dirtyOnly || dense) && ((c.DirtyFlags | c.DescendantDirtyFlags) & inkMask) == 0
                            && c.Render is not { InkDirty: true }) continue;
                        // 普通父子对不含裁剪、变换或其他盒，直接完成后序合并，免去整行压栈再倒序读取。
                        if (!fuse && textPairs && c.Render is { HasBox: true } cb && TryComputeTextPairInk(c, cb)) continue;
                        stack.Push((c, false));
                    }
                    // 伪元素的布局与绘制变化由原始元素的脏标记表示。
                    if (_generated.Count > 0)
                    {
                        var (before, after) = GetGenerated(e);
                        if (before is not null) stack.Push((before, false));
                        if (after is not null) stack.Push((after, false));
                    }
                }
                // 列表标记（outside 标记也可能属于段落列表项）
                if (_markers.Count > 0 && GetMarker(e) is { } marker) stack.Push((marker, false));
                continue;
            }
            // 自身的效果：滤镜外扩、变换映射到父空间（见 RenderPipeline.Effects.cs）
            Rect ink;
            if (b.Kind == BoxKind.Container)
            {
                ink = UnionChildInk(e, b, OwnInk(b));
            }
            else
            {
                b.MonotonicChildAxis = RenderBox.MonotonicNone;
                ink = OwnInk(b);
            }
            if (_markers.Count > 0 && b.Kind != BoxKind.Container && GetMarker(e)?.Render is { HasBox: true } mb) ink = Union(ink, mb.Ink);
            FinishInk(b, ink);
        }
    }

    // 密集更新中常见一个普通流容器包一段动态文字。一次访问同时完成叶子和父盒的后序合并，
    // 保留段落原有的溢出计算。若任一盒存在变换、裁剪、描边、额外内容等则走完整遍历。
    bool TryComputeTextPairInk(Element e, RenderBox b)
    {
        if (b.Kind != BoxKind.Container || e.ChildCount != 1 || b.Flow?.OwnBoxes is not null
            || b.Paragraph is not null || b.DirtySerial != _paintSerial
            || e._children[0] is not TextElement { ChildCount: 0, Render: { Kind: BoxKind.Paragraph,
                HasBox: true, Paragraph: { HasRareState: false, IsEmpty: false, LiveTextSlotId: > 0 } para } child } text
            || (text.DirtyFlags & ElementDirtyFlags.LiveText) == 0 || child.DirtySerial != _paintSerial
            || !IsPlainFlowBox(b) || !IsPlainFlowBox(child)
            || e.Parent?.Render?.TranslationBasis is { Perspective: >= 0 }) return false;

        var ink = IncludeTextInk(child, para, child.Style!, child.Border);
        b.InkDirty = false;
        child.InkDirty = false;
        SetPlainInk(child, ink);
        SetPlainInk(b, Union(b.Border, ink));
        return true;
    }

    static void SetPlainInk(RenderBox box, Rect ink)
    {
        box.MonotonicChildAxis = RenderBox.MonotonicNone;
        box.Ink = ink;
        box.ContentInkLocal = ink.Width <= 0 && ink.Height <= 0 ? default : ink.Offset(-box.Border.X, -box.Border.Y);
    }

    static bool IsPlainFlowBox(RenderBox box)
    {
        if (!box.CanPaintPlainFlow) return false;
        if (box.HasPlainFlowStyle) return true;
        if (box.Style is not { IsAnimatedSample: false, Visibility: CssVisibility.Visible } s
            || s.Display is CssDisplay.None or CssDisplay.Contents || IsTablePartDisplay(s.Display) || MayBeLayered(s)
            || ClipsOverflow(s) || s.OutlineStyle is not (CssLineStyle.None or CssLineStyle.Hidden)
            || !(box.HasPlainDecoration || CheckPlainDecoration(box, s))) return false;
        box.NotePlainFlowStyle();
        return true;
    }

    internal int SparseInkReuses { get; private set; }
    internal int DenseInkReuses { get; private set; }
    internal int UniformTextInkReuses { get; private set; }

    // 原先单调的列表仅有普通文本叶子或子盒未变的小容器重绘时，逐个验证子墨迹不变即可保留父盒并集和剔除轴。
    // 边界扩大或缩小、层叠变化或有额外盒时，原后序遍历负责重新合并。
    bool TryKeepContainerInk(Element e, RenderBox box)
    {
        if (box.Kind != BoxKind.Container || (e.DirtyFlags & DirtyMasks.Repaint) != 0
            || box.Flow?.OwnBoxes is not null
            || _generated.Count != 0 || _markers.Count != 0 || _inlineFilterAtomics.Count != 0) return false;

        if (ReferenceEquals(e, _unchangedTextInk))
        {
            UniformTextInkReuses++;
            DenseInkReuses++;
            return true;
        }

        // 大批改色时稀疏索引会溢出。仍可顺序验证整段叶子，省去入栈、出栈和第二次合并。
        var sparse = e.DirtyBranches;
        if (sparse is null && (e.ChildCount < 64 || (e.DescendantDirtyFlags & DirtyMasks.Repaint) != ElementDirtyFlags.Paint)) return false;
        var branches = sparse ?? e.Children;
        for (int i = 0; i < branches.Count; i++)
        {
            var child = branches[i];
            if (((child.DirtyFlags | child.DescendantDirtyFlags) & DirtyMasks.Repaint) == 0) continue;
            if (child.Render is not { HasBox: true, Style: { } s } row
                || s.Order != 0 || s.Display is CssDisplay.None or CssDisplay.Contents || IsLayered(row)
                || row.HasEffects || child.HasVisualSlotOrOverride || (!_treeHasOverflowClip && ClipsOverflow(s))) return false;
            bool small = row.Kind == BoxKind.Container;
            if (small)
            {
                // 仅在稀疏、几何未改且后代无需重绘时，直接用已验证的子盒墨迹复算这一项。
                // 行内匿名盒、表格、视觉槽、变换及大型子集合沿用完整路径。
                if (sparse is null || _hasTableBoxes || row.InkDirty
                    || row.Flow is { HasInlineContent: true } or { SplitPending: true } or { SplitElements: not null }
                    || row.MonotonicChildAxis != RenderBox.MonotonicNone || child.ChildCount >= MinMonotonicChildren
                    || (child.DescendantDirtyFlags & DirtyMasks.Repaint) != 0) return false;
                for (int j = 0; j < child.ChildCount; j++)
                {
                    var item = child.Children[j];
                    if (item.Render is not { HasBox: true, InkDirty: false } sub || sub.HasEffects
                        || item.HasVisualSlotOrOverride || IsLayered(sub)
                        || ((item.DirtyFlags | item.DescendantDirtyFlags) & DirtyMasks.Repaint) != 0) return false;
                }
            }
            else if (row.Kind != BoxKind.Paragraph || child.ChildCount != 0) return false;
            var previous = row.Ink;
            var own = OwnInk(row);
            FinishInk(row, small && child.ChildCount != 0 ? UnionChildInk(child, row, own) : own);
            if (row.HasEffects || !row.Ink.Equals(previous)) return false;
        }
        if (sparse is null) DenseInkReuses++;
        else SparseInkReuses++;
        return true;
    }

    /// <summary>普通子节点和生成的盒都参与父盒的墨迹，并影响剔除、滤镜输入范围和损伤；同时检测直接子盒墨迹是否沿主轴单调不减。</summary>
    Rect UnionChildInk(Element e, RenderBox box, Rect ink)
    {
        var ch = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(BoxChildrenOf(e));
        int count = ch.Length;
        var (before, after) = _generated.Count > 0 ? GetGenerated(e) : default;
        var marker = _markers.Count > 0 ? GetMarker(e) : null;

        bool checkMono = count >= MinMonotonicChildren && box.Flow is not { HasInlineContent: true }
                         && before is null && after is null
                         && (marker is null || (!marker.Outside && marker.Host is not null));
        bool monoV = checkMono, monoH = checkMono;
        float firstTop = 0, firstBottom = 0, firstLeft = 0, firstRight = 0;
        float prevTop = 0, prevBottom = 0, prevLeft = 0, prevRight = 0;

        for (int i = 0; i < count; i++)
        {
            var cb = ch[i].Render;
            if (cb is { HasBox: true })
            {
                var cink = cb.Ink;
                ink = Union(ink, cink);
                if (monoV || monoH)
                {
                    if (cb.TranslationBasis is not { } cs
                        || cb.Kind is not (BoxKind.Container or BoxKind.Paragraph or BoxKind.Replaced)
                        || cs.Display is CssDisplay.None or CssDisplay.Contents
                        || cs.Order != 0
                        || cb.HasEffects
                        || IsLayered(cb)
                        || !cink.IsFinite)
                    {
                        monoV = monoH = false;
                    }
                    else
                    {
                        float t = cink.Top, bt = cink.Bottom, l = cink.Left, r = cink.Right;
                        if (i == 0)
                        {
                            firstTop = prevTop = t;
                            firstBottom = prevBottom = bt;
                            firstLeft = prevLeft = l;
                            firstRight = prevRight = r;
                        }
                        else
                        {
                            if (monoV)
                            {
                                if (t >= prevTop && bt >= prevBottom) { prevTop = t; prevBottom = bt; }
                                else monoV = false;
                            }
                            if (monoH)
                            {
                                if (l >= prevLeft && r >= prevRight) { prevLeft = l; prevRight = r; }
                                else monoH = false;
                            }
                        }
                    }
                }
            }
            else
            {
                monoV = monoH = false;
            }
        }

        if (before?.Render is { HasBox: true } b) ink = Union(ink, b.Ink);
        if (after?.Render is { HasBox: true } a) ink = Union(ink, a.Ink);
        if (marker?.Render is { HasBox: true } m) ink = Union(ink, m.Ink);

        byte axis = RenderBox.MonotonicNone;
        if (monoV || monoH)
        {
            float spanV = monoV ? (prevTop - firstTop) + (prevBottom - firstBottom) : 0;
            float spanH = monoH ? (prevLeft - firstLeft) + (prevRight - firstRight) : 0;
            if (spanV > 0 && (!monoH || spanV >= spanH)) axis = RenderBox.MonotonicVertical;
            else if (spanH > 0) axis = RenderBox.MonotonicHorizontal;
        }
        box.MonotonicChildAxis = axis;
        return ink;
    }

    static Rect Union(Rect a, Rect b) => a.Width <= 0 && a.Height <= 0 ? b : b.Width <= 0 && b.Height <= 0 ? a
        : Rect.FromLTRB(Math.Min(a.Left, b.Left), Math.Min(a.Top, b.Top), Math.Max(a.Right, b.Right), Math.Max(a.Bottom, b.Bottom));

    static bool ContainsRect(Rect outer, Rect inner) =>
        inner.Left >= outer.Left && inner.Top >= outer.Top && inner.Right <= outer.Right && inner.Bottom <= outer.Bottom;

    /// <summary>字形墨迹相对字号的估计上限（纵向，含上伸与下伸部件）：行高小于它时字形伸出行盒。</summary>
    const float GlyphExtentEm = 1.6f;

    /// <summary>字形向行内方向悬垂的估计上限（斜体、负侧边距），按字号计。</summary>
    const float GlyphOverhangEm = 0.3f;

    /// <summary>外阴影模糊与扩展伸出盒边缘的保守距离（逻辑像素），与 <c>ShadowRasterizer</c> 的 <c>ceil(3σ) + 1</c> 对齐。</summary>
    internal static float BoxShadowReach(in Shadow sh, float scale)
    {
        float blur = MathF.Max(0f, sh.Blur);
        float spread = MathF.Max(0f, sh.Spread);
        float pad = MathF.Max(1f, 2f / MathF.Max(0.25f, scale));
        return MathF.Abs(sh.OffsetX) + MathF.Abs(sh.OffsetY) + MathF.Ceiling(blur * 1.5f) + spread + pad;
    }

    Rect OwnInk(RenderBox b)
    {
        var r = b.Border;
        var s = b.Kind == BoxKind.AnonymousText ? b.Element.Parent?.Render?.Style : b.Style;
        if (s is null) return r;
        float grow = 0;
        if (!s.BoxShadow.IsNone)
        {
            foreach (var sh in s.BoxShadow.Shadows)
                if (!sh.Inset && !s.ResolveColor(sh.Color).IsTransparent)
                    grow = Math.Max(grow, BoxShadowReach(in sh, _scale));
        }
        if (s.OutlineStyle is not (CssLineStyle.None or CssLineStyle.Hidden))
            grow = Math.Max(grow, Math.Abs(s.OutlineOffset.Resolve(0)) + s.OutlineWidth);
        // border-image-outset：边框图像画在外扩后的区域
        if (BoxPainter.HasBorderImage(s)) grow = Math.Max(grow, BoxPainter.BorderImageReach(s, _scale));
        // 折叠边框的表格：后面的行更宽的两侧格线、格线交点可能伸出边框盒
        if (_tableLayout && b.Kind == BoxKind.Container) grow = Math.Max(grow, CollapsedBorderReach(b));
        if (!(grow >= 0) || float.IsInfinity(grow)) grow = 1e6f;
        if (grow > 0) r = r.Inflate(grow + 1);
        if (b.Kind == BoxKind.Replaced && b.Replaced is { } replaced
            && replaced.TryGetPaintOverflow(out float ol, out float ot, out float or, out float ob))
        {
            var content = LocalContentRect(b);
            if (content.Width > 0 && content.Height > 0)
            {
                float pad = MathF.Max(1f, 2f / MathF.Max(0.25f, _scale));
                float cl = b.Border.X + content.Left - (ol > 0f ? ol + pad : 0f);
                float ct = b.Border.Y + content.Top - (ot > 0f ? ot + pad : 0f);
                float cr = b.Border.X + content.Right + (or > 0f ? or + pad : 0f);
                float cb = b.Border.Y + content.Bottom + (ob > 0f ? ob + pad : 0f);
                r = Union(r, Rect.FromLTRB(cl, ct, cr, cb));
            }
        }
        if (b.Paragraph is { IsEmpty: false } para)
        {
            r = IncludeTextInk(b, para, s, r);
            // 行内盒的背景 / 边框（纵向内边距可能伸出段落）、阴影与 outline（RenderPipeline.InlineDecorations.cs）
            if (para.Decorations is not null) r = Union(r, InlineDecorationInk(b, para));
            // 行内元素的滤镜外扩（RenderPipeline.InlineEffects.cs）
            if (para.Effects is { HasFilter: true }) r = Union(r, InlineEffectsInk(b, para));
        }
        return r;
    }

    static Rect IncludeTextInk(RenderBox b, TextParagraph para, ComputedStyle s, Rect r)
    {
        // 段落文本可能溢出内容盒（nowrap、不可断的长词）
        var tl = para.Layout;
        tl.Layout(b.ContentWidth + TextParagraph.WidthSlack);
        // 对齐方式可能让溢出的行向任一侧伸出：两侧都按溢出量外扩
        float over = Math.Max(0, tl.Width - b.ContentWidth);
        // 字形可能伸出行盒：line-height 小于字体内容区（约 1–1.5 em）时上下各伸出差值的一半；斜体与负侧边距向两侧悬垂
        float em = para.MaxFontSize;
        // 单行布局的段落高度正好是这一行的行高，无需构造完整 LineMetrics。
        float height = tl.Height;
        int lines = tl.LineCount;
        float minLine = lines == 1 ? height : float.PositiveInfinity;
        if (lines > 1)
            for (int i = 0; i < lines; i++) minLine = Math.Min(minLine, tl.GetLine(i).Height);
        if (float.IsInfinity(minLine)) minLine = 0;
        // 含原子行内盒的段落：行盒的高度由原子盒撑开，文字在自己的行内盒（段落的 line-height）中，字形伸出的是那个盒，
        // 而不是行盒（例如 line-height 小于字号的文字与高图片同行，文字落在行盒底部时下伸部件伸出段落）
        if (para.Atomics is not null) minLine = Math.Min(minLine, LineHeightOf(s));
        float glyphY = Math.Max(0, (GlyphExtentEm * em - minLine) / 2);
        float glyphX = GlyphOverhangEm * em;
        if (!(glyphY < 1e6f)) glyphY = 1e6f;
        if (!(glyphX < 1e6f)) glyphX = 1e6f;
        r = Union(r, new Rect(b.ContentX - over - glyphX - 1, b.ContentY - glyphY - 1, b.ContentWidth + 2 * (over + glyphX) + 2,
            Math.Max(height, b.ContentHeight) + 2 * glyphY + 2));
        return r;
    }

    /// <summary>计算样式的行高（px；normal 按 1.2 倍字号）。</summary>
    static float LineHeightOf(ComputedStyle s) => s.LineHeight.Kind switch
    {
        LineHeightKind.Number => s.LineHeight.Value * s.FontSize,
        LineHeightKind.Length => s.LineHeight.Value,
        _ => 1.2f * s.FontSize,
    };

    // ------------------------------------------------------------ 损伤

    void AddDamage(Rect r)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        _damage = Union(_damage, r);
        // 保留完整根空间包围盒（背景滤镜仍可能采样屏外内容）。分解只服务于视口，
        // 视口改变会置 _damageAll；旧、新墨迹仍分别处理，不能跳过屏外元素的更新。
        if (r.Right > 0 && r.Bottom > 0 && r.Left < _viewport.Width && r.Top < _viewport.Height)
            AddDamageRect(r);
    }

    /// <summary>
    /// 把矩形并入损伤分解：与已有矩形相交或并集浪费很小时合并（选中行 / 悬停行这类两小块损伤保持为两个矩形，
    /// 不会膨胀成两者之间的整块包围盒）。数量超过 <see cref="MaxDamageRects"/> 时合并浪费最小的一对：
    /// 几处互不相干的小动画同时进行（侧栏、页签、时间线、输入框）时，仍只重画各自附近，而不是把整个窗口圈进包围盒。
    /// </summary>
    void AddDamageRect(Rect r)
    {
        int count = _damageRects.Count;
        if (count == 0)
        {
            _damageRects.Add(r);
            return;
        }
        // 与已有矩形相交：并集不浪费任何面积，直接合并
        for (int i = 0; i < count; i++)
        {
            if (!_damageRects[i].Intersects(r)) continue;
            _damageRects[i] = _damageRects[i].Union(r);
            MergeIntersectingDamageRects();
            return;
        }
        // 不相交：找并集浪费最小的矩形。浪费小于新矩形面积的一半时并入（相邻行、同一元素的外扩边），
        // 否则保留为独立矩形（相隔较远的旧 / 新选中行）。
        int best = 0;
        float bestWaste = DamageMergeWaste(_damageRects[0], r);
        for (int i = 1; i < count; i++)
        {
            float waste = DamageMergeWaste(_damageRects[i], r);
            if (waste < bestWaste) { bestWaste = waste; best = i; }
        }
        if (bestWaste <= r.Width * r.Height * 0.5f)
        {
            _damageRects[best] = _damageRects[best].Union(r);
            MergeIntersectingDamageRects();
            return;
        }
        if (count >= MaxDamageRects)
        {
            // 数量已满：新矩形并入最近的一个，或者先合并已有矩形里浪费更小的一对、给它腾出位置
            int a = -1, b = -1;
            for (int i = 0; i < count; i++)
                for (int j = i + 1; j < count; j++)
                {
                    float waste = DamageMergeWaste(_damageRects[i], _damageRects[j]);
                    if (waste < bestWaste) { bestWaste = waste; a = i; b = j; }
                }
            if (a < 0) _damageRects[best] = _damageRects[best].Union(r);
            else
            {
                _damageRects[a] = _damageRects[a].Union(_damageRects[b]);
                _damageRects[b] = r;
            }
            MergeIntersectingDamageRects();
            return;
        }
        _damageRects.Add(r);
    }

    /// <summary>两个矩形的并集比它们各自面积之和多出的面积（相交时小于 0）。</summary>
    static float DamageMergeWaste(Rect a, Rect b)
    {
        var u = a.Union(b);
        return u.Width * u.Height - a.Width * a.Height - b.Width * b.Height;
    }

    /// <summary>合并后可能产生新的相交：反复合并直到没有相交的矩形对（至多 <see cref="MaxDamageRects"/> 个，成本可忽略）。</summary>
    void MergeIntersectingDamageRects()
    {
        for (int i = 0; i < _damageRects.Count; i++)
        {
            for (int j = i + 1; j < _damageRects.Count; j++)
            {
                if (!_damageRects[i].Intersects(_damageRects[j])) continue;
                _damageRects[i] = _damageRects[i].Union(_damageRects[j]);
                _damageRects.RemoveAt(j);
                j = _damageRects.Count; // 结束内层循环
                i = -1;                 // 从头重新检查
                break;
            }
        }
    }

    /// <summary>
    /// 把本轮的损伤分解转换成宿主可分别重画的矩形。以下情况退回包围盒（返回 null）：只剩一个矩形、
    /// 与视口求交后不覆盖包围盒（例如背景滤镜直接扩大了 <see cref="_damage"/>），或存在背景滤镜。
    /// </summary>
    Rect[]? DecomposeDamage(Rect bbox)
    {
        if (_damageRects.Count <= 1) return null;
        // 背景滤镜读取目标上已有的像素：分解出的空洞没有重画，会读到上一帧的内容，只在整体重画时安全
        if (_backdrops.Count != 0) return null;
        if (bbox.Width <= 0 || bbox.Height <= 0) return null;
        Span<Rect> rects = stackalloc Rect[MaxDamageRects];
        int count = 0;
        var cover = Rect.Empty;
        for (int i = 0; i < _damageRects.Count; i++)
        {
            var r = _damageRects[i].Intersect(_cull);
            if (r.Width <= 0 || r.Height <= 0) continue;
            rects[count++] = r;
            cover = Union(cover, r);
        }
        // 分解必须覆盖包围盒；否则包围盒里有些像素只在 _damage 中（直接扩容的路径），按分解重画会漏掉它们
        if (count <= 1 || cover != bbox) return null;
        // 两组数组轮换：上一帧的结果在本帧仍可读，逐帧动画不为分解分配
        _damageRectToggle = !_damageRectToggle;
        ref var buffer = ref _damageRectBuffers[count * 2 + (_damageRectToggle ? 1 : 0)];
        buffer ??= new Rect[count];
        rects.Slice(0, count).CopyTo(buffer);
        return buffer;
    }

    readonly Rect[]?[] _damageRectBuffers = new Rect[]?[(MaxDamageRects + 1) * 2];
    bool _damageRectToggle;

    /// <summary>几何变化或自身绘制变化：旧墨迹现在计入损伤，新墨迹在本轮墨迹重算后计入。</summary>
    void DamageBox(RenderBox b, bool allowRecolor = false)
    {
        if (_damageAll || b.DamageSerial == _paintSerial) return;
        b.DamageSerial = _paintSerial;
        // 墨迹位于父元素的空间：经祖先的变换 / 滤镜映射到根空间
        AddDamage(DamageInk(b, allowRecolor));
        _damageBoxes.Add(b);
    }

    internal int GroupedTextDamage { get; private set; }

    // 父盒的损伤覆盖子树，但不能跳过子树的持久缓存失效。
    bool DamageCoversSubtree(Element e, RenderBox b, bool geometryChanged)
    {
        // 只有子元素集合变化（Children）的容器不计入自身墨迹：插入的子元素自带绘制脏、移除与移动在观察者里各自计入损伤。
        // 段落与替换元素自己绘制子内容，子元素的任何变化都按自身重绘
        bool self = (e.DirtyFlags & DirtyMasks.SelfPaint) != 0
                    || (b.Kind is BoxKind.Paragraph or BoxKind.Replaced && ((e.DirtyFlags | e.DescendantDirtyFlags) & DirtyMasks.Repaint) != 0)
                    // empty-cells: hide 的单元格：内容变化可能让它在「空 / 非空」之间切换，背景与边框随之出现或消失
                    || (_tableLayout && b.Style is { Display: CssDisplay.TableCell, EmptyCells: CssEmptyCells.Hide }
                        && ((e.DirtyFlags | e.DescendantDirtyFlags) & DirtyMasks.Repaint) != 0);
        // 无几何变化时父墨迹已包含所有行的旧、新墨迹。仍须逐行失效缓存，
        // 但无需把每个屏外行加入两次损伤映射和矩形分解。
        if (!self && ReferenceEquals(e, _unchangedTextInk) && !geometryChanged && !_scrollRepaint
            && !_effectsSeen && !b.HasEffects && !b.HasVisualMatrix && b.HasBox && b.Ink.IsFinite
            && b.MonotonicChildAxis != RenderBox.MonotonicNone && b.Flow?.OwnBoxes is null
            && _inlineFilterAtomics.Count == 0 && (e.DirtyFlags & DirtyMasks.Repaint) == 0)
        {
            GroupedTextDamage++;
            DamageBox(b);
            return true;
        }
        if (self)
        {
            DamageBox(b, allowRecolor: !geometryChanged);
            // 行内元素（开启行内格式化时）没有自己的盒与墨迹：它的像素在所在匿名段落里（段落自己计入损伤），
            // 它的块中行内片段、原子盒与定位后代却是各自成盒、挂在别处的。元素变成别的角色（例如切换为绝对定位）时
            // 这些盒的旧位置也必须计入损伤（design/27 §3.1）。样式阶段已经改了角色，所以按"上一帧没有墨迹"判断
            if (_inlineFormatting && (b.Kind == BoxKind.Inline || (b.Ink.Width <= 0 && b.Ink.Height <= 0))) DamageInlineDescendants(e);
            return true;
        }
        return false;
    }

    /// <summary>
    /// 本帧的脏元素是否全部位于 display:none 的子树里。只沿脏路径走，遇到第一个在画面里的脏元素就返回 false，所以普通帧几乎没有开销。
    /// 这些元素的录制缓存在收起时已经作废（<see cref="HideSubtree"/>），隐藏期间插入的元素没有缓存：重新显示时画的是最新内容。
    /// </summary>
    bool OnlyHiddenChanges(Element rootEl)
    {
        var stack = _layoutStack;
        stack.Clear();
        stack.Push(rootEl);
        while (stack.Count > 0)
        {
            var e = stack.Pop();
            if (e.Render is { HasBox: false, Style.Display: CssDisplay.None }) continue;
            if (e.DirtyFlags != ElementDirtyFlags.None)
            {
                stack.Clear();
                return false;
            }
            var ch = e.DirtyBranches ?? e.Children;
            for (int i = 0; i < ch.Count; i++)
                if ((ch[i].DirtyFlags | ch[i].DescendantDirtyFlags) != ElementDirtyFlags.None) stack.Push(ch[i]);
            // 行内格式化上下文的匿名段落不在元素子节点中，标记直接打在它们自己身上
            if (e.Render?.Flow is { } flow)
                foreach (var a in flow.Anonymous)
                    if (a.DirtyFlags != ElementDirtyFlags.None) stack.Push(a);
        }
        return true;
    }

    /// <summary>行内元素的后代中各自成盒的元素：记录它们的旧墨迹（盒的墨迹已覆盖其子树，不再深入）。</summary>
    void DamageInlineDescendants(Element inline)
    {
        var stack = _inlineDamageStack;
        stack.Clear();
        stack.Push(inline);
        while (stack.Count > 0)
        {
            var ch = stack.Pop().Children;
            for (int i = 0; i < ch.Count; i++)
            {
                var c = ch[i];
                if (c.Render is not { } cb) continue;
                if (cb.Kind == BoxKind.Inline || !cb.HasBox) stack.Push(c);
                else DamageBox(cb);
            }
        }
    }

    readonly Stack<Element> _inlineDamageStack = new();

    /// <summary>
    /// 把本轮的绘制脏标记转成持久的缓存失效（<see cref="RenderBox.DirtySerial"/>）：脏标记在帧末清除，而本轮没有录制的元素
    /// （被剔除、位于 opacity:0 之下、所在上下文逃逸或嵌套超过 <see cref="MaxUnitDepth"/> 而直接录进外层单元）的旧缓存
    /// 必须在它下次被合成时仍然判定为失效。只沿绘制脏路径走。
    /// </summary>
    void InvalidatePaintDirtyCaches(Element rootEl, bool geometryChanged, bool subtree = false)
    {
        if (((rootEl.DirtyFlags | rootEl.DescendantDirtyFlags) & DirtyMasks.Repaint) == 0) return;
        if (!subtree && (rootEl.DirtyFlags & DirtyMasks.SelfPaint) != 0) _damageAll = true;
        var stack = _layoutStack;
        stack.Clear();
        stack.Push(rootEl);
        // 深度优先：栈回到进入已覆盖子树时的深度后，重新收集兄弟的损伤。
        int coveredAt = -1;
        while (stack.Count > 0)
        {
            if (stack.Count == coveredAt) coveredAt = -1;
            var e = stack.Pop();
            var b = e.Render;
            if (b is not null) b.DirtySerial = _paintSerial;
            if (!_damageAll && coveredAt < 0 && (b is null || DamageCoversSubtree(e, b, geometryChanged)))
                coveredAt = stack.Count;
            if ((e.DescendantDirtyFlags & DirtyMasks.Repaint) == 0) continue;
            if ((_damageAll || coveredAt >= 0) && ReferenceEquals(e, _unchangedTextInk) && b?.Flow?.OwnBoxes is null) continue;
            var ch = DirtyBoxBranches(e);
            for (int i = 0; i < ch.Count; i++)
                if (((ch[i].DirtyFlags | ch[i].DescendantDirtyFlags) & DirtyMasks.Repaint) != 0) stack.Push(ch[i]);
        }
    }

    /// <summary>布局阶段报告的几何变化：<paramref name="self"/> 为局部几何（尺寸、内容盒）变化，否则为相对父元素的偏移变化。</summary>
    void OnGeometryChanged(RenderBox b, bool self)
    {
        // 整体移位：全部像素随之移动，新旧墨迹都计入。只是尺寸变化：自身没有任何随尺寸变化的外观时不计入整个墨迹——
        // 移动了的子元素各自报告几何变化，插入 / 移除的子元素各自计入损伤（往长列表追加一行时，列表容器变高不再整屏重画）
        _textTailDamage?.Remove(b);
        if (!self || SizeChangeRepaintsSelf(b)) DamageBox(b);
        var target = self ? b : b.Element.Parent?.Render;
        if (target is not null) InvalidateCache(target);
        MarkInkDirty(b);
    }

    static void MarkInkDirty(RenderBox b)
    {
        for (RenderBox? x = b; x is not null; x = x.Element.Parent?.Render)
        {
            if (x.InkDirty) break;
            x.InkDirty = true;
        }
    }

    /// <summary>
    /// 盒相对父盒的偏移在浮点上变了，但设备像素偏移没变：新旧偏移与两端（盒与父盒）的绝对坐标在设备空间都接近整数
    /// （容差同 <see cref="MatrixExtensions.PreTranslate"/>），且新旧偏移取整后相等。
    /// <para>
    /// 偏移由两个对齐后的绝对坐标相减（k / 缩放在二进制里不精确），分数缩放下父盒与子盒整体平移同一个整数设备像素增量时
    /// 差值的末位也会变（8 算成 7.999999）。这样的变化不改变任何像素：父单元在局部坐标录制，子单元按绝对坐标合成
    /// （<c>Translate(子盒原点)</c>），两次平移的设备增量都是整数，经 <c>PreTranslate</c> 精确累加，平移复用的父单元与整树重建逐位相同。
    /// 设备像素偏移真的变了（子盒按绝对位置对齐，小数内缩使它与父盒的取整不同）时返回 false，父单元照旧重录。
    /// </para>
    /// </summary>
    bool SameDeviceOffset(float oldX, float oldY, float newX, float newY, float absX, float absY, float parentX, float parentY)
    {
        float s = _scale;
        return SameDevice(oldX, newX, absX, parentX, s) && SameDevice(oldY, newY, absY, parentY, s);

        static bool SameDevice(float oldOff, float newOff, float abs, float parent, float s)
            => MatrixExtensions.IsNearInteger(abs * s, out _) && MatrixExtensions.IsNearInteger(parent * s, out _)
               && MatrixExtensions.IsNearInteger(oldOff * s, out float o) && MatrixExtensions.IsNearInteger(newOff * s, out float n) && o == n;
    }

    /// <summary>
    /// 盒的偏移变化能否按末位噪声处理（<see cref="OnOffsetNoise"/>）：盒本身不能有按绝对坐标录制在外层单元里的效果
    /// （变换矩阵、裁剪路径、背景滤镜、滤镜图层都按它的绝对位置算出），它的缓存也不能含有这类内容或按绝对坐标录制——
    /// 这些都要求外层单元按新的绝对坐标重录，照旧走 <see cref="OnGeometryChanged"/>。
    /// </summary>
    static bool ToleratesOffsetNoise(RenderBox b) =>
        !b.HasEffects && (b.Cache is null || b.CacheLocalOrigin && !b.CacheAbsoluteContent);

    /// <summary>
    /// 偏移只有末位噪声（<see cref="SameDeviceOffset"/>）时代替 <see cref="OnGeometryChanged"/>：不计入损伤（像素不变），
    /// 不作废只含平移无关内容的局部原点单元，只处理不容忍浮点噪声的缓存。从父盒向上直到本帧已作废的单元（通常就是子元素真正移动了的
    /// 那个祖先，它与更上层都会重录）：
    /// 按绝对坐标录制（变换之内）或含有绝对坐标内容（<see cref="RenderBox.CacheAbsoluteContent"/>）的单元连同祖先链作废——
    /// 平移复用它们与整树重建在末位上不同（设计说明见 <c>PaintUnit</c> 中「变换之内」一段）；
    /// 原位复用的单元的命中表快照按绝对坐标记录，原位重放会重放旧坐标，丢弃条目后遍历一次重新物化（已移动的单元本帧本来就遍历）。
    /// </summary>
    void OnOffsetNoise(RenderBox? parent)
    {
        for (var x = parent; x is not null; x = x.Element.Parent?.Render)
        {
            if (x.DirtySerial == _paintSerial) return;
            if (x.Cache is null) continue;
            if (!x.CacheLocalOrigin || x.CacheAbsoluteContent)
            {
                InvalidateCache(x);
                return;
            }
            if (x.CacheOrigin.X == x.Border.X && x.CacheOrigin.Y == x.Border.Y) GetHitCache(x)?.DropEntries();
        }
    }

    /// <summary>
    /// 尺寸变化是否改变元素自身绘制的像素：除了没有背景、边框、阴影、轮廓、标记，不裁剪溢出、不建立效果上下文（变换的原点、
    /// 滤镜、clip-path 等都与尺寸有关）的普通容器之外，一律保守地返回 true。根元素（画布背景）与段落、替换元素总是 true。
    /// </summary>
    static bool SizeChangeRepaintsSelf(RenderBox b)
    {
        if (b.Kind != BoxKind.Container || b.Style is not { } s || b.Element.Parent is null) return true;
        // 折叠边框的表格：格线（含表格外缘的一半）由表格绘制
        if (b.Layout?.CollapsedBorders is not null) return true;
        if (!s.ResolveColor(s.BackgroundColor).IsTransparent || !s.BackgroundImage.IsNone || !s.MaskImage.IsNone) return true;
        if (!s.BoxShadow.IsNone || BoxPainter.HasBorderImage(s)) return true;
        if (HasVisibleBorder(s.BorderTopWidth, s.BorderTopStyle) || HasVisibleBorder(s.BorderRightWidth, s.BorderRightStyle)
            || HasVisibleBorder(s.BorderBottomWidth, s.BorderBottomStyle) || HasVisibleBorder(s.BorderLeftWidth, s.BorderLeftStyle)) return true;
        if (HasVisibleBorder(s.OutlineWidth, s.OutlineStyle)) return true;
        if (s.OverflowX != CssOverflow.Visible || s.OverflowY != CssOverflow.Visible) return true;
        if (s.Display == CssDisplay.ListItem) return true;
        return CreatesEffectContext(s);

        static bool HasVisibleBorder(float width, CssLineStyle style) => width > 0 && style is not (CssLineStyle.None or CssLineStyle.Hidden);
    }

    /// <summary>作废一个元素及其全部祖先的缓存（祖先的 DisplayList 引用了它的列表或包含它的录制内容）。</summary>
    void InvalidateCache(RenderBox b)
    {
        for (RenderBox? x = b; x is not null; x = x.Element.Parent?.Render)
        {
            if (x.DirtySerial == _paintSerial) break;
            x.DirtySerial = _paintSerial;
        }
    }

    /// <summary>元素子树被移除：旧墨迹计入损伤。</summary>
    void OnSubtreeRemoved(Element child) => OnSubtreeRemoved(child.Parent, child);

    /// <summary>元素子树从 <paramref name="parent"/> 下移除：旧墨迹（位于父元素的空间）映射到根空间后计入损伤。</summary>
    void OnSubtreeRemoved(Element? parent, Element child)
    {
        if (child.Render is { } b && !_damageAll)
        {
            if (_effectsSeen && parent is null) _damageAll = true;
            // 行内元素没有自己的盒（墨迹为空）：它子树中的盒（块中行内的块级后代等）各自计入
            else AddDamageIn(parent, b.Kind == BoxKind.Inline && _inlineFormatting ? InlineSubtreeInk(child) : b.Ink);
        }
        // 移除普通流中的静态子树（列表行）不改变层叠结构：不必作废全部命中表、重算逃逸
        if (SubtreeHasLayered(child)) LayeringChanged();
    }

    /// <summary>子元素被移动（顺序变化）：几何不变时层叠顺序仍可能变化（重叠的定位元素），新旧墨迹计入损伤。</summary>
    void OnChildMovedDamage(Element child)
    {
        if (child.Render is { HasBox: true } b) DamageBox(b);
        // 行内元素没有自己的盒：它子树中的盒（块中行内的块级后代、绝对定位的后代）的绘制顺序随之变化
        else if (_inlineFormatting && child.Render is { Kind: BoxKind.Inline } && !_damageAll) AddDamageIn(child.Parent, InlineSubtreeInk(child));
    }

    void LayeringChanged()
    {
        _layeringSerial++;
        _escapeDirty = true;
    }

    // ------------------------------------------------------------ 层叠

    static bool IsPositioned(ComputedStyle s) => s.Position != CssPosition.Static;

    static bool ClipsOverflow(ComputedStyle s) => s.OverflowX != CssOverflow.Visible || s.OverflowY != CssOverflow.Visible;

    /// <summary>z-index 只对定位元素与 flex / grid 项生效；不生效或为 auto 时返回 null。</summary>
    static int? ZIndexOf(RenderBox b)
    {
        var s = b.Style!;
        if (s.ZIndex.IsAuto) return null;
        if (IsPositioned(s)) return s.ZIndex.Value;
        var parent = b.Element.Parent?.Render?.Style;
        // flex 与 grid 项目都接受 z-index
        if (parent is not null && parent.Display is CssDisplay.Flex or CssDisplay.InlineFlex or CssDisplay.Grid or CssDisplay.InlineGrid)
            return s.ZIndex.Value;
        return null;
    }

    /// <summary>根、z-index 生效的元素、opacity &lt; 1，以及 fixed / sticky 定位（与浏览器一致，即使 z-index 为 auto）建立层叠上下文。</summary>
    static bool IsStackingContext(RenderBox b) =>
        b.Element.Parent is null || ZIndexOf(b) is not null || b.Style!.Opacity < 1f
        || b.Style.Position is CssPosition.Fixed or CssPosition.Sticky || CreatesEffectContext(b.Style)
        || b.Element.HasVisualSlotOrOverride;

    /// <summary>是否脱离常规流的树序、由所在层叠上下文统一安排绘制顺序。</summary>
    static bool IsLayered(RenderBox b) =>
        b.Kind is BoxKind.Container or BoxKind.Paragraph or BoxKind.Replaced && b.Style is { } s && (IsPositioned(s) || IsStackingContext(b));

    /// <summary>
    /// 新元素（第一次得到样式）是否可能成为层叠项或改变层叠结构：定位、z-index、opacity &lt; 1、建立效果上下文、几何效果或 order。
    /// 普通流中的静态元素（列表行等）不影响层叠结构：它的父元素因子元素变化重录，其余单元的命中表与逃逸计算都不受影响。
    /// </summary>
    static bool MayBeLayered(ComputedStyle s) =>
        s.Position != CssPosition.Static || !s.ZIndex.IsAuto || s.Opacity < 1f || s.Order != 0
        || CreatesEffectContext(s) || HasGeometryEffects(s);

    readonly Stack<Element> _layeredScan = new();

    /// <summary>子树中（含 ::before / ::after 盒）是否有层叠项（按已有的样式）：移除或移动这样的子树才改变层叠结构。</summary>
    internal bool SubtreeHasLayered(Element top)
    {
        var stack = _layeredScan;
        stack.Clear();
        stack.Push(top);
        while (stack.Count > 0)
        {
            var e = stack.Pop();
            if (e.Render is { } b && (b.Style is null || IsLayered(b))) { stack.Clear(); return true; }   // 没有样式：保守处理
            if (_generated.Count > 0)
            {
                var (before, after) = GetGenerated(e);
                if (before is not null) stack.Push(before);
                if (after is not null) stack.Push(after);
            }
            var ch = e.Children;
            for (int i = 0; i < ch.Count; i++)
                if (!ch[i].IsTextNode) stack.Push(ch[i]);
        }
        return false;
    }

    /// <summary>样式变化是否影响层叠结构（层叠项的收集与排序）。</summary>
    static bool AffectsLayering(ComputedStyle? a, ComputedStyle b) =>
        a is null ? MayBeLayered(b) : !a.ZIndex.Equals(b.ZIndex) || (a.Opacity < 1f) != (b.Opacity < 1f) || a.Position != b.Position || a.Display != b.Display
        || ClipsOverflow(a) != ClipsOverflow(b) || a.Order != b.Order
        || a.TransformStyle != b.TransformStyle || FlattensPreserve3D(a) != FlattensPreserve3D(b)
        || CreatesEffectContext(a) != CreatesEffectContext(b) || HasGeometryEffects(a) != HasGeometryEffects(b);

    /// <summary>
    /// 逃逸检测（M1 评审遗留的边界情况）：对每个绝对 / 固定定位的元素 B，沿祖先链走到它的包含块 L（固定定位走到根）；
    /// 路径上严格位于 B 与 L 之间的层叠上下文 M，若 M 与 L 之间（不含两端）有溢出裁剪的祖先，则 B 不受该祖先裁剪，
    /// 而 M 的外部裁剪链却包含它：M 标记为 <see cref="RenderBox.ClipEscape"/>，绘制时不把外部裁剪链整体施加于 M。
    /// 总步数有上限（<see cref="MaxEscapeSteps"/>），超出时退化为所有上下文都逐块裁剪。
    /// </summary>
    void ComputeClipEscapes(Element rootEl)
    {
        _escapeDirty = false;
        _escapeEverywhere = false;
        var positioned = _positionedScratch;
        positioned.Clear();
        var stack = _layoutStack;
        stack.Clear();
        stack.Push(rootEl);
        while (stack.Count > 0)
        {
            var e = stack.Pop();
            var b = e.Render;
            if (b is null) continue;
            b.ClipEscape = false;
            if (!b.HasBox || b.Style is null || b.Kind is BoxKind.Inline or BoxKind.AnonymousText) continue;
            if (b.Style.Position is CssPosition.Absolute or CssPosition.Fixed) positioned.Add(b);
            if (b.Kind != BoxKind.Container) continue;
            var ch = BoxChildrenOf(e);
            for (int i = 0; i < ch.Count; i++) stack.Push(ch[i]);
            var (before, after) = GetGenerated(e);
            if (before is not null) stack.Push(before);
            if (after is not null) stack.Push(after);
        }
        long steps = 0;
        var path = _escapePath;
        foreach (var b in positioned)
        {
            bool fixedPos = b.Style!.Position == CssPosition.Fixed;
            path.Clear();
            for (var p = b.Element.Parent; p is not null; p = p.Parent)
            {
                if (!fixedPos && p.Render?.Style is { } ps && ps.Position != CssPosition.Static) break;
                path.Add(p);
                if (++steps > MaxEscapeSteps)
                {
                    _escapeEverywhere = true;
                    positioned.Clear();
                    path.Clear();
                    return;
                }
            }
            bool clipAbove = false;
            for (int i = path.Count - 1; i >= 0; i--)
            {
                var mb = path[i].Render;
                if (mb is not { HasBox: true, Style: { } ms }) continue;
                // 有变换 / clip-path / filter 的上下文是其全部后代的包含块与裁剪作用域，不逃逸（整体施加外部裁剪链）
                if (clipAbove && mb.Element.Parent is not null && IsStackingContext(mb) && !HasGeometryEffects(ms)) mb.ClipEscape = true;
                if (ClipsScrollContent(path[i], ms)) clipAbove = true;
            }
        }
        positioned.Clear();
        path.Clear();
    }

    // ------------------------------------------------------------ 录制单元

    /// <summary>缓存的 DisplayList 能否原样复用（只在合成时平移）。</summary>
    bool CanReuse(RenderBox b, bool isContext)
    {
        if (b.Cache is null || b.CacheIsContext != isContext || b.CacheEpoch != _cacheEpoch || b.DirtySerial > b.CacheSerial) return false;
        // 按绝对坐标录制的单元（变换之内）只在原点不变时可用；局部原点的单元平移即可复用
        bool local = _transformDepth == 0;
        if (b.CacheLocalOrigin != local || !local && (b.CacheOrigin.X != b.Border.X || b.CacheOrigin.Y != b.Border.Y)) return false;
        // 含有 background-attachment: fixed 的单元相对视口定位：元素移动或视口尺寸变化时不能平移复用
        if (b.CacheFixedBackground && (b.CacheOrigin.X != b.Border.X || b.CacheOrigin.Y != b.Border.Y || !b.CacheCullLocal.Equals(LocalCull(b))))
            return false;
        var e = b.Element;
        if (((e.DirtyFlags | e.DescendantDirtyFlags) & DirtyMasks.Repaint) != 0) return false;
        // 剔除：录制时已完整包含整个子树（没有裁剪掉任何后代）时，即便后续滚出视口边缘也可直接复用缓存，
        // 避免卡片进出视口边界时每帧反复重录；未完整录制的单元（如长列表容器）仅在相对视口位置未变时复用。
        if (b.CacheComplete) return true;
        return b.CacheCullLocal.Equals(LocalCull(b));
    }

    Rect LocalCull(RenderBox b) => new(_cull.X - b.Border.X, _cull.Y - b.Border.Y, _cull.Width, _cull.Height);

    /// <summary>当前能否把元素作为独立的录制单元（缓存其 DisplayList）。</summary>
    bool CanBeUnit() => _incremental && _snapshotExclude is null && _dc is not null && _suppress == 0 && _unitDepth < MaxUnitDepth;

    IReadOnlySet<Element>? _snapshotExclude;

    /// <summary>
    /// 隔离录制单个元素子树到相对其自身边框盒原点 (0, 0) 的独立 <see cref="DisplayList"/>，
    /// 可选跳过 <paramref name="exclude"/> 集合内的子元素（供透明离屏截图、黑洞吸入、撕页、粒子消散使用）。
    /// </summary>
    public DisplayList? TryRecordSubtreeDisplayList(Element element, IReadOnlySet<Element>? exclude, out Rect bounds)
    {
        bounds = Rect.Empty;
        if (element?.Render is not { HasBox: true, Style: not null } b) return null;
        if (b.Border.IsEmpty || !b.Border.IsFinite) return null;
        bounds = b.Border;

        var savedDc = _dc;
        var savedCull = _cull;
        var savedSuppress = _suppress;
        var savedExclude = _snapshotExclude;
        var savedHitSpace = _hitSpace;
        var savedHitClip = _hitClip;
        var savedHitClipShape = _hitClipShape;
        var savedIncremental = _incremental;
        var savedSnapshot = _recordingSnapshot;
        var savedSlotDepth = _slotDepth;
        try
        {
            _recordingSnapshot = true;
            using var dc = new DrawingContext(256);
            _dc = dc;
            _cull = s_noClip;
            _suppress = 0;
            _incremental = false;
            _snapshotExclude = exclude is { Count: > 0 } ? exclude : null;
            _hitSpace = null;
            _hitClip = s_noClip;
            _hitClipShape = default;

            dc.Translate(-b.Border.X, -b.Border.Y);
            if (IsStackingContext(b))
                PaintStackingContext(b, isRoot: false);
            else
                PaintElementBody(b);

            return dc.Finish();
        }
        finally
        {
            _dc = savedDc;
            _cull = savedCull;
            _suppress = savedSuppress;
            _snapshotExclude = savedExclude;
            _hitSpace = savedHitSpace;
            _hitClip = savedHitClip;
            _hitClipShape = savedHitClipShape;
            _incremental = savedIncremental;
            _recordingSnapshot = savedSnapshot;
            _slotDepth = savedSlotDepth;
        }
    }

    bool _incremental = true;

    /// <summary>
    /// 是否增量绘制（默认开启）：元素级 DisplayList 缓存与损伤跟踪。关闭时每次重绘都整帧平铺录制、<see cref="LastDamage"/> 为 null
    /// （对照测试与性能比较用）。切换后下一帧整帧重录。
    /// </summary>
    public bool IncrementalPaint
    {
        get => _incremental;
        set
        {
            if (_incremental == value) return;
            _incremental = value;
            _cacheEpoch++;
            _damageAll = true;
            _forceRepaint = true;
            _root?.RootElement.MarkDirty(ElementDirtyFlags.Paint);
        }
    }

    /// <summary>
    /// 把一个录制单元合成进当前录制：缓存有效时直接引用；命中表快照可重放时连子树的遍历也跳过
    /// （见 <see cref="TryReplayHits"/>），否则遍历子树以重建命中测试表。缓存无效时录制新的局部 DisplayList。
    /// </summary>
    void PaintUnit(RenderBox b, bool isContext)
    {
        var parent = _dc!;
        var activeLayer = CurrentLayer;
        if (CanReuse(b, isContext))
        {
            b.PaintChurn = 0;
            bool hasLayerCache = activeLayer is not null && b.LayerCache is { } lc && ReferenceEquals(lc.ForList, b.Cache);
            if (hasLayerCache)
            {
                PauseLayerSegment(activeLayer);
                ReplayUnitLayerCache(activeLayer!, b.LayerCache!, b);
                Compose(parent, b);
                ResumeLayerSegment(activeLayer, parent, activeLayer!.IsLocalUnit, activeLayer.UnitOrigin);
            }
            else
            {
                Compose(parent, b);
            }
            _reusedUnits++;
            if (!b.CacheLocalOrigin || b.CacheAbsoluteContent) _absoluteContentSerial++;
            if (b.CacheFixedBackground) _fixedBackgroundSerial++;
            if (TryReplayHits(b)) return;
            // 首次复用：完整遍历一次，再按需把命中表物化进缓存（录制时只留下元数据，不复制数组）
            int reuseHitStart = _hits.Count;
            int reuseRangeStart = _hitMonotonicRanges.Count;
            int reuseBackdropStart = _backdrops.Count;
            long reuseSideEffectStart = _paintSideEffectSerial;
            int reuseUnitsStart = _recordedUnits + _reusedUnits;
            Rect reuseStartClip = _hitClip;
            RoundRect reuseStartClipShape = _hitClipShape;
            bool reuseStartSpaceNull = _hitSpace is null;
            _dc = null;
            try
            {
                PaintBody(b, isContext);
            }
            finally
            {
                _dc = parent;
            }
            MaterializeHits(b, reuseHitStart, reuseRangeStart, reuseBackdropStart, reuseSideEffectStart, reuseUnitsStart,
                reuseStartClip, reuseStartClipShape, reuseStartSpaceNull);
            return;
        }
        // 未完整露出的单元下帧会因相对裁剪区变化而再次失效，直接写入父流。
        // 完整单元仍缓存整行，新进入的后代随它录制。已有子缓存先按上面的常规路径复用。
        if (LastFrameScrolled && ReuseRootDisplayListBuffer && !_buildLayerTree && _transformDepth == 0
            && ((_unitDepth != 0 && b.Cache is null) || !ContainsRect(_cull, b.Ink)))
        {
            MarkDirectlyRecorded(b);
            PaintBody(b, isContext);
            return;
        }
        if (activeLayer is not null) PauseLayerSegment(activeLayer);
        // 统计元素与层叠上下文的连续帧缓存抖动：连续 3 帧都刚录完下一帧又失效，则下帧起暂时平铺直录进父单元，
        // 避免高频动态仪表盘（含 contain: layout size 单元格）白白分配上千个命中率为 0% 的短命 DisplayList。
        if (activeLayer is null)
        {
            bool dirtyNow = b.DirtySerial == _paintSerial
                || ((b.Element.DirtyFlags | b.Element.DescendantDirtyFlags) & DirtyMasks.Repaint) != 0;
            if (dirtyNow && b.Cache is not null && b.CacheSerial == _paintSerial - 1)
            {
                byte churn = b.PaintChurn;
                if (churn < 15) b.PaintChurn = (byte)(churn + 1);
            }
            else
            {
                b.PaintChurn = 0;
            }
        }
        bool savedIsLocal = activeLayer?.IsLocalUnit ?? false;
        Point savedUnitOrigin = activeLayer?.UnitOrigin ?? default;
        int itemsBefore = activeLayer?.Items.Count ?? 0;

        // 大型重复录制单元直接写入最终列表，绝不改写仍可能被渲染线程读取的旧缓存。
        int previousBytes = b.Cache?.CommandBytes.Length ?? 0;
        var child = RentDrawingContext(previousBytes > 4096 ? 0 : 256);
        if (previousBytes > 4096) child.ResetForRetained(previousBytes);
        // 变换之内不用「平移到局部原点 + 合成时平移回来」：非轴对齐的变换下这对平移在浮点中不能精确抵消，
        // 结果会与整帧录制（不分单元）差 1/255。这时按绝对坐标录制，元素移动时重录
        bool local = _transformDepth == 0;
        if (local) child.Translate(-b.Border.X, -b.Border.Y);
        _dc = child;
        _unitDepth++;
        if (activeLayer is not null)
            ResumeLayerSegment(activeLayer, child, isLocalUnit: local, unitOrigin: new Point(b.Border.X, b.Border.Y));
        // 录制前快照：命中表条目只要全部处在同一个（未变换、未裁剪的）空间里，并且录制期间没有发生
        // 只有遍历才会产生的副作用，就可以在之后复用单元时原样拼回去，不必再遍历子树。
        int hitStart = _hits.Count;
        int backdropStart = _backdrops.Count;
        long sideEffectStart = _paintSideEffectSerial;
        long absoluteStart = _absoluteContentSerial;
        long fixedBgStart = _fixedBackgroundSerial;
        int unitsStart = _recordedUnits + _reusedUnits;
        Rect startClip = _hitClip;
        RoundRect startClipShape = _hitClipShape;
        bool startSpaceNull = _hitSpace is null;
        DisplayList list;
        try
        {
            PaintBody(b, isContext);
        }
        finally
        {
            if (activeLayer is not null) PauseLayerSegment(activeLayer);
            _unitDepth--;
            _dc = parent;
            list = child.FinishKeepingBuffer();
        }
        int hitEnd = _hits.Count;
        if (startSpaceNull && sideEffectStart == _paintSideEffectSerial && backdropStart == _backdrops.Count
            && HitsAreReusable(b, hitStart, hitEnd, startClip, startClipShape))
        {
            // 只记录元数据：条目在单元第一次被复用时才复制进缓存（见 MaterializeHits）。
            // 每帧都重录的单元因此不会为永远不会重放的快照分配 HitEntry[]。
            SetHitCache(b, list, startClip, startClipShape, _recordedUnits + _reusedUnits - unitsStart, _layeringSerial);
        }
        else b.HitCache?.Invalidate();
        b.Cache = list;
        b.CacheLocalOrigin = local;
        b.CacheAbsoluteContent = absoluteStart != _absoluteContentSerial;
        if (!local || b.CacheAbsoluteContent) _absoluteContentSerial++;
        b.CacheFixedBackground = fixedBgStart != _fixedBackgroundSerial;
        if (b.CacheFixedBackground) _fixedBackgroundSerial++;
        b.CacheOrigin = new Point(b.Border.X, b.Border.Y);
        b.CacheIsContext = isContext;
        b.CacheSerial = _paintSerial;
        b.CacheEpoch = _cacheEpoch;
        b.CacheCullLocal = LocalCull(b);
        b.CacheComplete = ContainsRect(_cull, b.Ink);
        _recordedUnits++;
        _recordedElements.Add(b.Element);

        if (activeLayer is not null)
        {
            if (HasChildLayerItems(activeLayer.Items, itemsBefore))
            {
                MaterializeDrawingContextSlices(activeLayer, itemsBefore, child, list);
                b.LayerCache = new UnitLayerCache(list, new Point(b.Border.X, b.Border.Y),
                    SnapshotUnitItems(activeLayer, itemsBefore));
                Compose(parent, b);
                ResumeLayerSegment(activeLayer, parent, savedIsLocal, savedUnitOrigin);
            }
            else
            {
                if (activeLayer.Items.Count > itemsBefore)
                    activeLayer.Items.RemoveRange(itemsBefore, activeLayer.Items.Count - itemsBefore);
                b.LayerCache = null;
                ResumeLayerSegment(activeLayer, parent, savedIsLocal, savedUnitOrigin);
                Compose(parent, b);
            }
        }
        else
        {
            b.LayerCache = null;
            Compose(parent, b);
        }

        // 列表已拥有独立的字节与资源副本，绘制上下文可以立即归还池（异常路径也不滞留租用的缓冲）。
        ReturnDrawingContext(child);
    }

    /// <summary>命中表条目是否可随单元原样重放：不含变换空间、未逃逸外层裁剪时，单元内部自身的溢出与圆角裁剪在原位复用时完全确定。</summary>
    bool HitsAreReusable(RenderBox b, int hitStart, int hitEnd, Rect startClip, RoundRect startClipShape)
    {
        if (b.ClipEscape || _escapeEverywhere) return false;
        var hits = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_hits);
        var clips = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_hitClips);
        int lastClipIdx = -1;
        for (int i = hitStart; i < hitEnd; i++)
        {
            ref readonly var h = ref hits[i];
            if (h.Space is not null) return false;
            if (h.ClipIndex != lastClipIdx)
            {
                lastClipIdx = h.ClipIndex;
                ref readonly var hc = ref clips[lastClipIdx];
                if (!hc.Clip.IsEmpty && !ContainsRect(startClip, hc.Clip)) return false;
            }
        }
        return true;
    }

    /// <summary>
    /// 单元第一次被复用（缓存里只有元数据）时，把刚才完整遍历产生的命中表条目复制进缓存。
    /// 只有遍历产生的条目与录制时处于同一坐标空间 / 裁剪上下文、且没有只有遍历才会触发的副作用时才物化；
    /// 之后该单元的复用就能直接重放，不再遍历子树。
    /// </summary>
    void MaterializeHits(RenderBox b, int hitStart, int rangeStart, int backdropStart, long sideEffectStart, int unitsStart,
        Rect startClip, RoundRect startClipShape, bool startSpaceNull)
    {
        if (GetHitCache(b) is not { } cache) return;
        // 纯滚动帧里已有快照的单元每帧都在平移：不要每帧重新物化制造垃圾，等停滚后再按静止位置物化；
        // 首次物化（!HasEntries）仍照常执行，让无内部裁剪的局部原点单元在下一滚动帧立即走平移重放快路径。
        // 增删定位行会推进层叠版本。旧版本已经无法重放，完整遍历后就地刷新它，
        // 否则快速滚动中的同一批可见行会一直回退到子树遍历。
        if (_scrollRepaint && cache.HasEntries
            && ((cache.IsComplete && cache.LayeringSerial == _layeringSerial) || !ContainsRect(_cull, b.Ink)))
            return;
        // 若缓存已物化且坐标、裁剪与层叠代数均未变化则无需重复物化；滚动平移后允许按新原点重新物化，使停滚后恢复 O(1) 重放。
        if (cache.HasEntries
            && cache.Origin.X == b.Border.X && cache.Origin.Y == b.Border.Y
            && cache.LayeringSerial == _layeringSerial
            && startClip.Equals(cache.StartClip)
            && startClipShape.Equals(cache.StartClipShape))
            return;
        int hitEnd = _hits.Count;
        if (!startSpaceNull || sideEffectStart != _paintSideEffectSerial || backdropStart != _backdrops.Count
            || !HitsAreReusable(b, hitStart, hitEnd, startClip, startClipShape)) return;

        var hits = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_hits);
        var clips = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_hitClips);
        var radii = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_hitRadii);
        bool hasInnerClip = false;
        int checkedClipIdx = -1;
        for (int i = hitStart; i < hitEnd; i++)
        {
            ref readonly var h = ref hits[i];
            if (h.ScrollbarAxis != 0) { hasInnerClip = true; break; }
            if (h.ClipIndex != checkedClipIdx)
            {
                checkedClipIdx = h.ClipIndex;
                ref readonly var hc = ref clips[checkedClipIdx];
                if (!hc.Clip.Equals(startClip) || !hc.ClipShape.Equals(startClipShape))
                {
                    hasInnerClip = true;
                    break;
                }
            }
        }

        int count = hitEnd - hitStart;
        var entries = count > 0 ? cache.RentEntriesBuffer(count) : null;
        var localClipList = _materializeClipList;
        var localClipSrcIdx = _materializeClipSrcIdx;
        var localRadiiList = _materializeRadiiList;
        var localRadiiSrcIdx = _materializeRadiiSrcIdx;
        localClipList.Clear();
        localClipSrcIdx.Clear();
        localRadiiList.Clear();
        localRadiiSrcIdx.Clear();
        int lastSrcClip = -1, lastDstClip = 0;
        int lastSrcRadii = 0, lastDstRadii = 0;

        for (int i = 0; i < count; i++)
        {
            ref readonly var h = ref hits[hitStart + i];
            int localClipIdx = 0;
            if (hasInnerClip)
            {
                if (h.ClipIndex == lastSrcClip)
                {
                    localClipIdx = lastDstClip;
                }
                else
                {
                    int found = -1;
                    for (int c = 0; c < localClipSrcIdx.Count; c++)
                        if (localClipSrcIdx[c] == h.ClipIndex) { found = c; break; }
                    if (found < 0)
                    {
                        found = localClipList.Count;
                        localClipList.Add(clips[h.ClipIndex]);
                        localClipSrcIdx.Add(h.ClipIndex);
                    }
                    lastSrcClip = h.ClipIndex;
                    lastDstClip = found;
                    localClipIdx = found;
                }
            }

            int localRadiiIdx = 0;
            if (h.RadiiIndex != 0)
            {
                if (h.RadiiIndex == lastSrcRadii)
                {
                    localRadiiIdx = lastDstRadii;
                }
                else
                {
                    int found = -1;
                    for (int r = 0; r < localRadiiSrcIdx.Count; r++)
                        if (localRadiiSrcIdx[r] == h.RadiiIndex) { found = r + 1; break; }
                    if (found < 0)
                    {
                        localRadiiList.Add(radii[h.RadiiIndex - 1]);
                        localRadiiSrcIdx.Add(h.RadiiIndex);
                        found = localRadiiList.Count;
                    }
                    lastSrcRadii = h.RadiiIndex;
                    lastDstRadii = found;
                    localRadiiIdx = found;
                }
            }

            entries![i] = new HitEntry(h.Element, h.ShapeRect, localClipIdx, localRadiiIdx, h.PointerEventsNone, h.Space, h.ScrollbarAxis);
        }

        int localClipCount = localClipList.Count;
        if (localClipCount > 0)
        {
            var dst = cache.RentLocalClipsBuffer(localClipCount);
            System.Runtime.InteropServices.CollectionsMarshal.AsSpan(localClipList).CopyTo(dst);
        }
        int localRadiiCount = localRadiiList.Count;
        if (localRadiiCount > 0)
        {
            var dst = cache.RentLocalRadiiBuffer(localRadiiCount);
            System.Runtime.InteropServices.CollectionsMarshal.AsSpan(localRadiiList).CopyTo(dst);
        }

        int rangeCount = _hitMonotonicRanges.Count - rangeStart;
        int totalRuns = 0;
        if (rangeCount > 0)
        {
            for (int i = 0; i < rangeCount; i++)
            {
                var r = _hitMonotonicRanges[rangeStart + i];
                totalRuns += r.RunEnd - r.RunStart;
            }
            var cachedRanges = cache.RentMonotonicRangesBuffer(rangeCount);
            var cachedRuns = totalRuns > 0 ? cache.RentMonotonicRunsBuffer(totalRuns) : null;
            int runDst = 0;
            for (int i = 0; i < rangeCount; i++)
            {
                var r = _hitMonotonicRanges[rangeStart + i];
                int dstStart = runDst;
                for (int k = r.RunStart; k < r.RunEnd; k++)
                {
                    var run = _hitRuns[k];
                    cachedRuns![runDst++] = new HitMonotonicRun(run.HitStart - hitStart, run.HitEnd - hitStart, run.Min, run.Max);
                }
                cachedRanges[i] = new HitMonotonicRange(r.HitStart - hitStart, r.HitEnd - hitStart, dstStart, runDst, r.Axis);
            }
        }

        // 条目是本次遍历按当前层叠结构产生的：元数据以本次为准，下次即可直接重放。
        bool isComplete = ContainsRect(_cull, b.Ink);
        cache.CommitEntries(count, localClipCount, localRadiiCount, rangeCount, totalRuns,
            startClip, startClipShape, _recordedUnits + _reusedUnits - unitsStart, _layeringSerial,
            new Point(b.Border.X, b.Border.Y), hasInnerClip, isComplete);
    }

    int AppendHitClips(ReadOnlySpan<HitClip> localClips)
    {
        int baseIdx = _hitClips.Count;
        System.Runtime.InteropServices.CollectionsMarshal.SetCount(_hitClips, baseIdx + localClips.Length);
        localClips.CopyTo(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_hitClips).Slice(baseIdx));
        return baseIdx;
    }

    int AppendHitRadii(ReadOnlySpan<HitRadii> localRadii)
    {
        int baseIdx = _hitRadii.Count;
        System.Runtime.InteropServices.CollectionsMarshal.SetCount(_hitRadii, baseIdx + localRadii.Length);
        localRadii.CopyTo(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_hitRadii).Slice(baseIdx));
        return baseIdx;
    }

    // 定高列表行常用 overflow:clip。仅单元本身使用外部裁剪，全部后代共用完整的矩形边框盒。
    // 仅在新旧边框均完整可见时平移。保留滚动条命中、圆角、多层及局部裁剪的遍历路径。
    bool CanMoveBorderClip(RenderBox b, UnitHitCache cache, float dx, float dy)
    {
        if (cache.LocalClipCount != 2 || !_hitClipShape.IsRect || !ClipsOverflow(b.Style!)
            || !ContainsRect(_hitClip, b.Border) || !ContainsRect(_cull, b.Ink)) return false;
        var clips = cache.LocalClipsSpan;
        ref readonly var inner = ref clips[1];
        if (!clips[0].Clip.Equals(_hitClip) || !clips[0].ClipShape.IsRect || !inner.ClipShape.IsRect
            || !inner.Clip.Offset(dx, dy).Equals(b.Border)) return false;
        var entries = cache.EntriesSpan;
        if (entries.Length < 2 || !ReferenceEquals(entries[0].Element, b.Element)
            || entries[0].ClipIndex != 0 || entries[0].ScrollbarAxis != 0) return false;
        // 分数缩放下，旧位置加滚动差值可能与重新取整的边界相差一个浮点单位。
        // 即使绘制像素相同，恰落在边界的指针也可能命中不同元素。
        for (int i = 1; i < entries.Length; i++)
        {
            ref readonly var hit = ref entries[i];
            if (hit.ClipIndex != 1 || hit.ScrollbarAxis != 0
                || !hit.ShapeRect.Offset(dx, dy).Equals(hit.Element.BoundingRect)) return false;
        }
        return true;
    }

    /// <summary>
    /// 复用录制单元时直接拼回缓存的命中表项。只有条目全部位于单元开始时的命中空间与裁剪上下文里，
    /// 且当前上下文与之相同（<see cref="_hitSpace"/> 为 null、裁剪矩形与圆角裁剪相等）时才可重放；
    /// 局部原点、无内部裁剪、无绝对内容且完整物化的单元在滚动平移后可直接按偏移增量重放，避免每帧遍历子树与重分配命中数组。
    /// </summary>
    bool TryReplayHits(RenderBox b)
    {
        if (GetHitCache(b) is not { } cache) return false;
        // 尚未物化（录制时只留下元数据）：调用方完整遍历一次，再由 MaterializeHits 填充缓存。
        if (!cache.HasEntries) return false;
        var replay = cache.EntriesSpan;
        if (cache.LayeringSerial != _layeringSerial) return false;
        if (_hitSpace is not null || !_hitClip.Equals(cache.StartClip) || !_hitClipShape.Equals(cache.StartClipShape)) return false;
        float dx = b.Border.X - cache.Origin.X;
        float dy = b.Border.Y - cache.Origin.Y;
        bool moved = dx != 0f || dy != 0f;
        if (moved && (!b.CacheLocalOrigin || b.CacheAbsoluteContent || !cache.IsComplete
            || cache.HasInnerClip && !CanMoveBorderClip(b, cache, dx, dy))) return false;
        // 滚动条像素搬移快路径需要知道候选容器在命中表中的位置：与遍历时一样，取第一个属于它的普通条目。
        if (_shiftCandidateHitIndex < 0 && _shiftCandidate is { } sc)
        {
            for (int i = 0; i < replay.Length; i++)
            {
                ref readonly var h = ref replay[i];
                if (h.ScrollbarAxis == 0 && ReferenceEquals(h.Element, sc.Element))
                {
                    _shiftCandidateHitIndex = _hits.Count + i;
                    break;
                }
            }
        }
        int hitBase = _hits.Count;
        if (cache.MonotonicRangeCount > 0)
        {
            var cr = cache.MonotonicRangesSpan;
            var cRuns = cache.MonotonicRunsSpan;
            if (!moved)
            {
                int runBase = _hitRuns.Count;
                for (int i = 0; i < cRuns.Length; i++)
                {
                    var run = cRuns[i];
                    _hitRuns.Add(new HitMonotonicRun(run.HitStart + hitBase, run.HitEnd + hitBase, run.Min, run.Max));
                }
                for (int i = 0; i < cr.Length; i++)
                {
                    var r = cr[i];
                    _hitMonotonicRanges.Add(new HitMonotonicRange(r.HitStart + hitBase, r.HitEnd + hitBase, r.RunStart + runBase, r.RunEnd + runBase, r.Axis));
                }
            }
            else
            {
                for (int i = 0; i < cr.Length; i++)
                {
                    var r = cr[i];
                    float delta = r.Axis == RenderBox.MonotonicVertical ? dy : dx;
                    int dstStart = _hitRuns.Count;
                    for (int k = r.RunStart; k < r.RunEnd; k++)
                    {
                        var run = cRuns[k];
                        _hitRuns.Add(new HitMonotonicRun(run.HitStart + hitBase, run.HitEnd + hitBase, run.Min + delta, run.Max + delta));
                    }
                    _hitMonotonicRanges.Add(new HitMonotonicRange(r.HitStart + hitBase, r.HitEnd + hitBase, dstStart, _hitRuns.Count, r.Axis));
                }
            }
        }
        bool hasLocalClips = cache.LocalClipCount > 0;
        int clipBase = hasLocalClips ? AppendHitClips(cache.LocalClipsSpan) : CurrentHitClipIndex();
        if (moved && hasLocalClips)
            _hitClips[clipBase + 1] = new HitClip(b.Border, default);
        int radiiBase = cache.LocalRadiiCount > 0 ? AppendHitRadii(cache.LocalRadiiSpan) : 0;
        int oldCount = _hits.Count;
        System.Runtime.InteropServices.CollectionsMarshal.SetCount(_hits, oldCount + replay.Length);
        var dstSpan = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_hits).Slice(oldCount);
        if (!moved)
        {
            for (int i = 0; i < replay.Length; i++)
            {
                ref readonly var h = ref replay[i];
                int ci = hasLocalClips ? clipBase + h.ClipIndex : clipBase;
                int ri = h.RadiiIndex == 0 ? 0 : radiiBase + h.RadiiIndex;
                dstSpan[i] = new HitEntry(h.Element, h.ShapeRect, ci, ri, h.PointerEventsNone, h.Space, h.ScrollbarAxis);
            }
        }
        else
        {
            for (int i = 0; i < replay.Length; i++)
            {
                ref readonly var h = ref replay[i];
                int ri = h.RadiiIndex == 0 ? 0 : radiiBase + h.RadiiIndex;
                dstSpan[i] = new HitEntry(h.Element, h.ShapeRect.Offset(dx, dy), clipBase + h.ClipIndex, ri, h.PointerEventsNone, null, 0);
            }
        }
        _reusedUnits += cache.NestedUnits;
        return true;
    }

    static void Compose(DrawingContext dc, RenderBox b)
    {
        var list = b.Cache!;
        if (list.IsEmpty) return;
        if (!b.CacheLocalOrigin)
        {
            dc.DrawDisplayList(list);
            return;
        }
        dc.Save();
        dc.Translate(b.Border.X, b.Border.Y);
        dc.DrawDisplayList(list);
        dc.Restore();
    }

    void PaintBody(RenderBox b, bool isContext)
    {
        // 上下文单元不含它自己的组（不透明度 / 滤镜 / 混合模式在单元之外，见 PaintStackingContext）
        if (isContext) PaintContextBody(b, isRoot: false, escape: false, group: false);
        else PaintElementBody(b);
    }

    // ------------------------------------------------------------ 层叠上下文

    void PaintStackingContext(RenderBox ctx, bool isRoot)
    {
        if (!StackGuard.HasSufficientStack()) return;
        if (!isRoot && Culled(ctx))
        {
            // 离屏被剔除的 VisualSlot 元素提前分配槽位（但不刷新 VisualRecordedPaintSerial）：
            // 后续离屏动画走纯合成快路径零回退，一旦平移进视口即触发剔除守卫纳入 DisplayList。
            if (ctx.Element.HasVisualSlotOrOverride)
                SyncVisualSlotForPaint(ctx, out _, out _);
            return;
        }
        if (_snapshotExclude is not null && _snapshotExclude.Contains(ctx.Element)) return;
        bool escape = !isRoot && (_escapeEverywhere || ctx.ClipEscape) && !HasGeometryEffects(ctx.Style!) && !ctx.Element.HasVisualSlotOrOverride;
        var scope = default(EffectsScope);
        if (isRoot)
        {
            if (UsedPreserve3D(ctx))
            {
                if (_dc is { } dc3d)
                {
                    _suppressLayerPush++;
                    dc3d.Save();
                    try { Paint3DRenderingContextBody(ctx, isRoot: true); }
                    finally
                    {
                        dc3d.Restore();
                        _suppressLayerPush--;
                    }
                }
                else
                {
                    Paint3DRenderingContextBody(ctx, isRoot: true);
                }
                return;
            }
            if (_dc is { } dc)
            {
                PauseLayerSegment(CurrentLayer);
                int rootBeforeSave = dc.CommandByteLength;
                dc.Save();
                if (EnterEffects(ctx, ref scope, out int fxStart, out int fxEnd))
                {
                    var s = ctx.Style!;
                    var blend = ToBlendMode(s.MixBlendMode);
                    var filter = ReferenceEquals(ctx.EffectsStyle, s) ? ctx.Filter : null;
                    bool hasRootEffects = ctx.HasTransform || ctx.HasPerspectiveTransform || fxEnd > fxStart || s.Opacity < 1f || filter is not null || blend != BlendMode.SrcOver || !s.MaskImage.IsNone;
                    if (ctx.HasPerspectiveTransform)
                    {
                        var rootLayer = CurrentLayer;
                        if (rootLayer is not null)
                        {
                            rootLayer.ActiveDc = dc;
                            rootLayer.SegmentStartByte = rootBeforeSave;
                        }
                        _suppressLayerPush++;
                        bool layer = BeginGroup(ctx, scope.PerspectiveLayerPushed);
                        try
                        {
                            PaintContextBody(ctx, isRoot: true, escape: false, group: false);
                        }
                        finally
                        {
                            EndGroup(ctx, layer);
                            _suppressLayerPush--;
                        }
                        LeaveEffects(scope);
                        dc.Restore();
                        return;
                    }
                    if (hasRootEffects)
                    {
                        bool layer = BeginGroup(ctx, scope.PerspectiveLayerPushed);
                        LayerFrame? outerFxFrame = null;
                        LayerFrame? innerFrame = null;
                        if (s.Opacity > 0 && _suppressLayerPush == 0)
                        {
                            var transform = ctx.HasTransform ? ctx.Transform : Matrix3x2.Identity;
                            float opacity = ClampOpacity(s.Opacity);
                            bool isEffect = layer && (opacity < 1f || filter is not null || blend != BlendMode.SrcOver);
                            if (fxEnd > fxStart)
                            {
                                outerFxFrame = PushLayerFrame(
                                    ctx.Element.UniqueId,
                                    SyntheticId(ctx.Element.UniqueId, SyntheticGroupContent, 0),
                                    LayerFrameKind.Content,
                                    ctx.Border,
                                    CompositorProps.Identity.WithTransform(transform),
                                    clip: null,
                                    LayerReasons.None,
                                    isEffect ? null : dc,
                                    isEffect ? -1 : dc.CommandByteLength,
                                    prefixDc: dc,
                                    prefixStartByte: fxStart,
                                    prefixEndByte: fxEnd);
                                if (isEffect)
                                {
                                    innerFrame = PushLayerFrame(
                                        ctx.Element.UniqueId,
                                        SyntheticId(ctx.Element.UniqueId, SyntheticGroupContent, 1),
                                        LayerFrameKind.Effect,
                                        ctx.ContentInk,
                                        CompositorProps.Identity.WithOpacity(opacity),
                                        clip: null,
                                        LayerReasons.None,
                                        dc,
                                        dc.CommandByteLength,
                                        filter,
                                        blend);
                                }
                            }
                            else
                            {
                                innerFrame = PushLayerFrame(
                                    ctx.Element.UniqueId,
                                    SyntheticId(ctx.Element.UniqueId, SyntheticGroupContent, 0),
                                    isEffect ? LayerFrameKind.Effect : LayerFrameKind.Content,
                                    (isEffect || !s.MaskImage.IsNone) ? ctx.ContentInk : ctx.Border,
                                    isEffect ? CompositorProps.Identity.WithTransform(transform).WithOpacity(opacity)
                                             : CompositorProps.Identity.WithTransform(transform),
                                    clip: null,
                                    LayerReasons.None,
                                    dc,
                                    dc.CommandByteLength,
                                    filter,
                                    blend);
                            }
                        }
                        try
                        {
                            PaintContextBody(ctx, isRoot: true, escape: false, group: false);
                        }
                        finally
                        {
                            if (innerFrame is not null) PopLayerFrame();
                            if (outerFxFrame is not null) PopLayerFrame();
                            EndGroup(ctx, layer);
                        }
                    }
                    else
                    {
                        ResumeLayerSegment(CurrentLayer, dc);
                        PaintContextBody(ctx, isRoot: true, escape: false, group: true);
                        PauseLayerSegment(CurrentLayer);
                    }
                }
                LeaveEffects(scope);
                dc.Restore();
                ResumeLayerSegment(CurrentLayer, dc);
            }
            else
            {
                if (EnterEffects(ctx, ref scope)) PaintContextBody(ctx, isRoot: true, escape: false, group: true);
                LeaveEffects(scope);
            }
            return;
        }
        if (escape)
        {
            if (_dc is { } dc && _suppressLayerPush == 0)
            {
                PauseLayerSegment(CurrentLayer);
                bool layer = BeginGroup(ctx);
                LayerFrame? innerFrame = null;
                if (ctx.Style!.Opacity > 0)
                {
                    var s = ctx.Style;
                    var blend = ToBlendMode(s.MixBlendMode);
                    var filter = ReferenceEquals(ctx.EffectsStyle, s) ? ctx.Filter : null;
                    float opacity = ClampOpacity(s.Opacity);
                    var reasons = ComputeContextReasons(ctx, isRoot: false);
                    bool isEffect = layer && (opacity < 1f || filter is not null || blend != BlendMode.SrcOver);
                    innerFrame = PushLayerFrame(
                        ctx.Element.UniqueId,
                        LayerId.FromElementId(ctx.Element.UniqueId),
                        isEffect ? LayerFrameKind.Effect : LayerFrameKind.Content,
                        (isEffect || !s.MaskImage.IsNone) ? ctx.ContentInk : ctx.Border,
                        isEffect ? CompositorProps.Identity.WithOpacity(opacity) : CompositorProps.Identity,
                        clip: null,
                        reasons,
                        dc,
                        dc.CommandByteLength,
                        filter,
                        blend);
                }
                else
                {
                    PushLayerFrame(ctx.Element.UniqueId, LayerId.FromElementId(ctx.Element.UniqueId),
                        LayerFrameKind.Content, ctx.Border, CompositorProps.Identity, null, ComputeContextReasons(ctx, false), null, -1);
                    PopLayerFrame();
                }
                try
                {
                    PaintContextBody(ctx, isRoot: false, escape: true, group: false);
                }
                finally
                {
                    if (innerFrame is not null) PopLayerFrame();
                    EndGroup(ctx, layer);
                }
                ResumeLayerSegment(CurrentLayer, dc, CurrentLayer?.IsLocalUnit ?? false, CurrentLayer?.UnitOrigin ?? default);
            }
            else
            {
                PaintContextBody(ctx, isRoot, escape, group: true);
            }
            return;
        }
        var savedClip = (_hitClip, _hitClipShape, _hitSpace, _cull);
        if (UsedPreserve3D(ctx))
        {
            if (_dc is { } pdc && _suppressLayerPush == 0)
            {
                var outerLayer = CurrentLayer;
                bool outerLocal = outerLayer?.IsLocalUnit ?? false;
                Point outerOrigin = outerLayer?.UnitOrigin ?? default;
                PauseLayerSegment(outerLayer);
                int beforeSaveByte = pdc.CommandByteLength;
                pdc.Save();
                int clipStart = pdc.CommandByteLength;
                ApplyClipChain(ctx);
                int clipEnd = pdc.CommandByteLength;
                LayerFrame? clipWrapper = null;
                if (clipEnd > clipStart)
                {
                    clipWrapper = PushLayerFrame(
                        ctx.Element.UniqueId,
                        SyntheticId(ctx.Element.UniqueId, SyntheticClip, 0),
                        LayerFrameKind.Content,
                        ctx.Border,
                        CompositorProps.Identity,
                        clip: null,
                        LayerReasons.None,
                        dc: null,
                        startByte: -1,
                        isLocalUnit: outerLocal,
                        unitOrigin: outerOrigin,
                        prefixDc: pdc,
                        prefixStartByte: clipStart,
                        prefixEndByte: clipEnd,
                        isClipWrapper: true);
                }
                var targetLayer = clipWrapper ?? outerLayer;
                if (targetLayer is not null)
                {
                    targetLayer.ActiveDc = pdc;
                    targetLayer.IsLocalUnit = outerLocal;
                    targetLayer.UnitOrigin = outerOrigin;
                    targetLayer.SegmentStartByte = clipWrapper is not null ? clipEnd : beforeSaveByte;
                }
                _suppressLayerPush++;
                try
                {
                    Paint3DRenderingContextBody(ctx, isRoot: false);
                }
                finally
                {
                    _suppressLayerPush--;
                }
                if (clipWrapper is not null)
                {
                    PopLayerFrame(resumeParent: false);
                    pdc.Restore();
                    ResumeLayerSegment(outerLayer, pdc, outerLocal, outerOrigin);
                }
                else
                {
                    pdc.Restore();
                }
            }
            else
            {
                _dc?.Save();
                ApplyClipChain(ctx);
                Paint3DRenderingContextBody(ctx, isRoot: false);
                _dc?.Restore();
            }
            (_hitClip, _hitClipShape, _hitSpace, _cull) = savedClip;
            return;
        }
        if (_dc is { } ndc && _suppressLayerPush == 0)
        {
            var outerLayer = CurrentLayer;
            bool outerLocal = outerLayer?.IsLocalUnit ?? false;
            Point outerOrigin = outerLayer?.UnitOrigin ?? default;
            PauseLayerSegment(outerLayer);
            int beforeSaveByte = ndc.CommandByteLength;
            ndc.Save();
            int clipStart = ndc.CommandByteLength;
            ApplyClipChain(ctx);
            int clipEnd = ndc.CommandByteLength;
            LayerFrame? clipWrapper = null;
            if (clipEnd > clipStart)
            {
                clipWrapper = PushLayerFrame(
                    ctx.Element.UniqueId,
                    SyntheticId(ctx.Element.UniqueId, SyntheticClip, 0),
                    LayerFrameKind.Content,
                    ctx.Border,
                    CompositorProps.Identity,
                    clip: null,
                    LayerReasons.None,
                    dc: null,
                    startByte: -1,
                    isLocalUnit: outerLocal,
                    unitOrigin: outerOrigin,
                    prefixDc: ndc,
                    prefixStartByte: clipStart,
                    prefixEndByte: clipEnd,
                    isClipWrapper: true);
            }
            // 变换、clip-path、背景滤镜与组（不透明度、filter、混合模式）都在录制单元之外施加：只改变它们时单元的缓存仍然有效（只重新合成）
            bool inlineClipPath = false;
            if (EnterEffects(ctx, ref scope, out int fxStart, out int fxEnd))
            {
                if (ctx.ClipPath is not null || ctx.HasPerspectiveTransform || ctx.HasVisualSlot)
                {
                    inlineClipPath = true;
                    // clip-path 与 3D 透视层无法用 2D LayerDescription 表达：不提升为层（整棵子树留在当前层命令流中，由整帧路径施加）。
                    var targetLayer = clipWrapper ?? outerLayer;
                    if (targetLayer is not null)
                    {
                        targetLayer.ActiveDc = ndc;
                        targetLayer.IsLocalUnit = outerLocal;
                        targetLayer.UnitOrigin = outerOrigin;
                        targetLayer.SegmentStartByte = clipWrapper is not null ? clipEnd : beforeSaveByte;
                    }
                    _suppressLayerPush++;
                    bool layer = BeginGroup(ctx, scope.PerspectiveLayerPushed);
                    try
                    {
                        if (CanBeUnit() && ctx.Style!.Opacity > 0) PaintUnit(ctx, isContext: true);
                        else PaintContextBody(ctx, isRoot: false, escape: false, group: false);
                    }
                    finally
                    {
                        EndGroup(ctx, layer);
                        _suppressLayerPush--;
                    }
                }
                else
                {
                    bool layer = BeginGroup(ctx, scope.PerspectiveLayerPushed);
                    LayerFrame? outerFxFrame = null;
                    LayerFrame? innerFrame = null;
                    if (ctx.Style!.Opacity > 0)
                    {
                        var s = ctx.Style;
                        var transform = ctx.HasTransform ? ctx.Transform : Matrix3x2.Identity;
                        var blend = ToBlendMode(s.MixBlendMode);
                        var filter = ReferenceEquals(ctx.EffectsStyle, s) ? ctx.Filter : null;
                        float opacity = ClampOpacity(s.Opacity);
                        var reasons = ComputeContextReasons(ctx, isRoot: false);
                        bool isEffect = layer && (opacity < 1f || filter is not null || blend != BlendMode.SrcOver);

                        if (fxEnd > fxStart)
                        {
                            outerFxFrame = PushLayerFrame(
                                ctx.Element.UniqueId,
                                LayerId.FromElementId(ctx.Element.UniqueId),
                                LayerFrameKind.Content,
                                ctx.Border,
                                CompositorProps.Identity.WithTransform(transform),
                                clip: null,
                                reasons,
                                isEffect ? null : ndc,
                                isEffect ? -1 : ndc.CommandByteLength,
                                isLocalUnit: outerLocal,
                                unitOrigin: outerOrigin,
                                prefixDc: ndc,
                                prefixStartByte: fxStart,
                                prefixEndByte: fxEnd);
                            if (isEffect)
                            {
                                innerFrame = PushLayerFrame(
                                    ctx.Element.UniqueId,
                                    SyntheticId(ctx.Element.UniqueId, SyntheticGroupContent, 0),
                                    LayerFrameKind.Effect,
                                    ctx.ContentInk,
                                    CompositorProps.Identity.WithOpacity(opacity),
                                    clip: null,
                                    LayerReasons.None,
                                    ndc,
                                    ndc.CommandByteLength,
                                    filter,
                                    blend,
                                    isLocalUnit: outerLocal,
                                    unitOrigin: outerOrigin);
                            }
                        }
                        else
                        {
                            innerFrame = PushLayerFrame(
                                ctx.Element.UniqueId,
                                LayerId.FromElementId(ctx.Element.UniqueId),
                                isEffect ? LayerFrameKind.Effect : LayerFrameKind.Content,
                                (isEffect || !s.MaskImage.IsNone) ? ctx.ContentInk : ctx.Border,
                                isEffect ? CompositorProps.Identity.WithTransform(transform).WithOpacity(opacity)
                                         : CompositorProps.Identity.WithTransform(transform),
                                clip: null,
                                reasons,
                                ndc,
                                ndc.CommandByteLength,
                                filter,
                                blend,
                                isLocalUnit: outerLocal,
                                unitOrigin: outerOrigin);
                        }
                    }
                    else
                    {
                        PushLayerFrame(ctx.Element.UniqueId, LayerId.FromElementId(ctx.Element.UniqueId),
                            LayerFrameKind.Content, ctx.Border, CompositorProps.Identity, null, ComputeContextReasons(ctx, false), null, -1);
                        PopLayerFrame();
                    }
                    try
                    {
                        if (CanBeUnit() && ctx.Style!.Opacity > 0) PaintUnit(ctx, isContext: true);
                        else PaintContextBody(ctx, isRoot: false, escape: false, group: false);
                    }
                    finally
                    {
                        if (innerFrame is not null) PopLayerFrame();
                        if (outerFxFrame is not null) PopLayerFrame();
                        EndGroup(ctx, layer);
                    }
                }
            }
            LeaveEffects(scope);
            if (clipWrapper is not null)
            {
                PopLayerFrame(resumeParent: false);
                ndc.Restore();
                ResumeLayerSegment(outerLayer, ndc, outerLocal, outerOrigin);
            }
            else
            {
                ndc.Restore();
                if (!inlineClipPath)
                    ResumeLayerSegment(outerLayer, ndc, outerLocal, outerOrigin);
            }
        }
        else
        {
            bool hasClip = HasClipChain(ctx);
            EnsureEffects(ctx);
            bool translation = ctx.Style is { IsAnimatedSample: true } && CanRecordTranslation(ctx);
            // Push/PopVisualSlot 已经保护矩阵；外部裁剪仍需独立的 Save/Restore。
            bool needSave = hasClip || (!translation && (ctx.HasEffects || ctx.Element.HasVisualSlotOrOverride));
            if (needSave)
            {
                _dc?.Save();
                if (hasClip) ApplyClipChain(ctx);
            }
            if (EnterEffects(ctx, ref scope, out _, out _, translation))
            {
                if (!_buildLayerTree && (translation || ctx.AnimatedLeaf is not null || ctx.Style!.Opacity < 1f) && TryPaintSimpleLeafWithFoldedOpacity(ctx))
                {
                    // 纯背景直接写入父表面，平移槽内不再嵌套本地坐标和子列表。
                }
                else
                {
                    bool layer = BeginGroup(ctx, scope.PerspectiveLayerPushed);
                    try
                    {
                        if (CanBeUnit() && ctx.Style!.Opacity > 0)
                        {
                            // 与 PaintElement 同款的自适应抖动平铺：高频刷新（如 contain: layout size 仪表盘单元格）
                            // 连续 3 帧缓存命中率为 0% 时直接平铺录进父流，消除每帧数百个短命子 DisplayList 分配。
                            if (ctx.PaintChurn >= 3 && CurrentLayer is null)
                            {
                                bool dirtyNow = ctx.DirtySerial == _paintSerial
                                    || ((ctx.Element.DirtyFlags | ctx.Element.DescendantDirtyFlags) & DirtyMasks.Repaint) != 0;
                                if (dirtyNow)
                                {
                                    if (ctx.Cache is not null) { ctx.Cache = null; ctx.HitCache = null; }
                                    ctx.CacheSerial = _paintSerial;
                                    PaintContextBody(ctx, isRoot: false, escape: false, group: false);
                                }
                                else
                                {
                                    ctx.PaintChurn = 0;
                                    PaintUnit(ctx, isContext: true);
                                }
                            }
                            else
                            {
                                PaintUnit(ctx, isContext: true);
                            }
                        }
                        else PaintContextBody(ctx, isRoot: false, escape: false, group: false);
                    }
                    finally
                    {
                        EndGroup(ctx, layer);
                    }
                }
            }
            LeaveEffects(scope);
            if (needSave) _dc?.Restore();
        }
        (_hitClip, _hitClipShape, _hitSpace, _cull) = savedClip;
    }

    /// <summary>
    /// 非层树模式下（<c>!_buildLayerTree</c>），满足「无子盒、无伪元素、无边框/轮廓/阴影/背景图、SrcOver、无滤镜/遮罩/隔离」的纯色背景叶子节点：
    /// 其组内只有单个不自交的背景形状，将 <c>opacity</c> 直接折算进背景色 alpha 与开启离屏图层合成在光学上等价，
    /// 可消除数百个并发半透明元素逐帧分配离屏表面与切换 GPU 渲染通道的开销。
    /// </summary>
    bool CanFoldLeaf(RenderBox ctx, ComputedStyle s)
    {
        if (ctx.HasPerspectiveTransform || BoxPainter.HasBorderImage(s)) return false;
        if (ToBlendMode(s.MixBlendMode) != BlendMode.SrcOver) return false;
        if ((ReferenceEquals(ctx.EffectsStyle, s) ? ctx.Filter : null) is not null) return false;
        if (s.Isolation == CssIsolation.Isolate || !s.MaskImage.IsNone) return false;
        if (s.Display == CssDisplay.Contents || s.Visibility != CssVisibility.Visible) return false;
        if (_tableLayout && (IsTablePartDisplay(s.Display) || ctx.Layout is { TableCellClipped: true } or { CollapsedBorders: not null })) return false;
        if (ctx.Kind != BoxKind.Container) return false;
        if (BoxChildrenOf(ctx.Element).Count != 0) return false;
        var (before, after) = GetGenerated(ctx.Element);
        if (before is not null || after is not null) return false;
        if (!s.BoxShadow.IsNone || !s.BackgroundImage.IsNone) return false;
        if (s.OutlineStyle is not (CssLineStyle.None or CssLineStyle.Hidden)) return false;
        if (ScrollAxes(ctx.Element) != 0 && ctx.Element._scroll is not null) return false;
        var widths = BoxPainter.GetBorderWidths(s, _scale);
        if (!widths.IsZero) return false;
        var clipKind = s.BackgroundClip.GetRepeated(0);
        return clipKind is CssBackgroundClip.BorderBox or CssBackgroundClip.PaddingBox;
    }

    bool TryPaintSimpleLeafWithFoldedOpacity(RenderBox ctx)
    {
        var s = ctx.Style!;
        var leaf = ctx.AnimatedLeaf;
        float opacity = leaf?.Values.Opacity ?? s.Opacity;
        if (!(opacity > 0f && opacity <= 1f) || !CanFoldLeaf(ctx, s)) return false;
        var outer = BoxPainter.OuterShape(s, ctx.Border);
        if (_suppress == 0 && _dc is { } dc && (ctx.Border.Width > 0 || ctx.Border.Height > 0))
        {
            var bg = s.ResolveColor(leaf?.Values.BackgroundColor ?? s.BackgroundColor);
            if (!bg.IsTransparent)
            {
                float alpha = bg.A * ClampOpacity(opacity);
                if (alpha > 0f)
                {
                    var folded = new Color(bg.R, bg.G, bg.B, alpha);
                    if (ctx.Border.X == 0 && ctx.Border.Y == 0)
                    {
                        dc.FillRoundRect(outer, folded);
                    }
                    else if (_transformDepth > 0
                        || (MathF.Floor(ctx.Border.X) == ctx.Border.X && MathF.Floor(ctx.Border.Y) == ctx.Border.Y))
                    {
                        dc.FillRoundRect(outer, folded);
                        _absoluteContentSerial++;
                    }
                    else
                    {
                        dc.Save();
                        dc.Translate(ctx.Border.X, ctx.Border.Y);
                        dc.FillRoundRect(BoxPainter.OuterShape(s, new Rect(0, 0, ctx.Border.Width, ctx.Border.Height)), folded);
                        dc.Restore();
                        _absoluteContentSerial++;
                    }
                }
            }
        }
        AddHit(ctx.Element, in outer, s.PointerEvents == CssPointerEvents.None);
        if (_shiftCandidateHitIndex < 0 && _shiftCandidate is { } sc && ReferenceEquals(ctx.Element, sc.Element))
        {
            _shiftCandidateHitIndex = _hits.Count - 1;
            _paintSideEffectSerial++;
        }
        return true;
    }

    /// <summary>
    /// 层叠上下文的内部。非逃逸时外部裁剪链已由调用方施加，内部以本上下文为裁剪作用域；
    /// 逃逸时（<see cref="RenderBox.ClipEscape"/>）自身的背景、内容与轮廓各自施加自身的裁剪链，层叠项各自施加它们的裁剪链。
    /// </summary>
    /// <summary>
    /// 层叠上下文的组：组透明度、filter、mix-blend-mode 与 isolation 共用一个隔离组——先滤镜，再以不透明度与混合模式合成（Filter Effects 1、
    /// Compositing 1）。滤镜的输入范围是内容墨迹（滤镜图层不受外层裁剪限制，范围要有界）。opacity: 0 时不录制（只遍历）。
    /// 返回是否开启了图层（交给 <see cref="EndGroup"/>）。
    /// </summary>
    bool BeginGroup(RenderBox ctx, bool insidePerspectiveLayer = false)
    {
        var s = ctx.Style!;
        float opacity = s.Opacity;
        if (opacity <= 0)
        {
            _suppress++;
            return false;
        }
        var blend = ToBlendMode(s.MixBlendMode);
        var filter = ReferenceEquals(ctx.EffectsStyle, s) ? ctx.Filter : null;
        bool mask = !s.MaskImage.IsNone;
        if (insidePerspectiveLayer)
        {
            // PushPerspectiveLayer 已自带隔离表面、opacity 与 mix-blend-mode：仅存在 filter 或 mask 时开启内层 PushLayer
            if (filter is not null || mask)
            {
                if (_suppress == 0)
                    _dc?.PushLayer(new LayerOptions(1f, BlendMode.SrcOver, LayerInkBounds(ctx), filter));
                _absoluteContentSerial++;
                return true;
            }
            return false;
        }
        if (opacity < 1 || filter is not null || blend != BlendMode.SrcOver || s.Isolation == CssIsolation.Isolate || mask)
        {
            // 非根元素的组墨迹完全由 ContentInk 界定（与 SceneFlattener 的 EffectLayer.Bounds 一致），
            // 避免 opacity < 1 或混合模式退化为分配整屏尺寸的离屏表面
            bool bounded = filter is not null || mask || (ctx.Element.Parent is not null && (opacity < 1 || blend != BlendMode.SrcOver));
            if (_suppress == 0 && _dc is { } dc)
            {
                if (!bounded) ctx.LayerInk = null;
                dc.PushLayer(new LayerOptions(Math.Min(1, opacity), blend, bounded ? RecordLayerInk(ctx) : null, filter));
            }
            // 带输入范围的图层以绝对坐标墨迹定界
            if (bounded) _absoluteContentSerial++;
            return true;
        }
        return false;
    }

    /// <summary>
    /// 即将录制按内容墨迹定界的离屏图层：记下并返回它的范围（绝对坐标）。纯合成帧不重录，靠这份记录判断后代移动后是否仍在范围内
    /// （<see cref="RecomputeInkUpward"/>）。同一元素的内层组与 mask 用 <see cref="LayerInkBounds"/> 取同一范围。
    /// </summary>
    static Rect RecordLayerInk(RenderBox b)
    {
        b.LayerInk = b is { LayerInkOutgrown: true, LayerInk: { } grown } ? Union(grown, b.ContentInkLocal) : b.ContentInkLocal;
        b.LayerInkOutgrown = false;
        return LayerInkBounds(b);
    }

    static Rect LayerInkBounds(RenderBox b) =>
        b.LayerInk is not { } ink ? b.ContentInk
        : ink.Width <= 0 && ink.Height <= 0 ? default : ink.Offset(b.Border.X, b.Border.Y);

    void EndGroup(RenderBox ctx, bool layer)
    {
        var s = ctx.Style!;
        if (s.Opacity <= 0) _suppress--;
        else if (layer && _suppress == 0 && _dc is { } dc)
        {
            // css-masking-1：mask 在 filter/clip-path 之后、整组 opacity 合成之前作用于元素整组。
            // 它作为组内容末尾的一个 DstIn 子层录制，弹出外层效果组时结果再统一按 opacity/blend 合成。
            if (!s.MaskImage.IsNone)
            {
                var images = BackgroundImagesFor(ctx, s);
                var bg = new BackgroundContext(LocalContentRect(ctx), images, _cull);
                float rootFontSize = _root?.RootElement.Render?.Style?.FontSize ?? s.FontSize;
                var lengths = new LengthContext(s.FontSize, rootFontSize, _engine.Environment);
                BoxPainter.PaintCssMask(dc, s, BoxPainter.OuterShape(s, ctx.Border), BoxPainter.GetBorderWidths(s, _scale),
                    _scale, bg, LayerInkBounds(ctx), lengths);
            }
            dc.PopLayer();
        }
    }

    void PaintContextBody(RenderBox ctx, bool isRoot, bool escape, bool group)
    {
        var savedScope = _clipScope;
        if (!escape) _clipScope = ctx.Element;
        bool layer = group && BeginGroup(ctx);
        try
        {
            EnsureLayered(ctx);
            var negative = ctx.Negative;
            var zero = ctx.Zero;
            var positive = ctx.Positive;

            if (escape) PaintOwnPiece(ctx, 0, isRoot);
            else PaintDecorations(ctx, isRoot);
            if (negative is not null)
                foreach (var item in negative) PaintStackingContext(item.Box, false);
            if (escape) PaintOwnPiece(ctx, 1, isRoot);
            else PaintContent(ctx);
            if (zero is not null)
            {
                for (int i = 0; i < zero.Count; i++)
                {
                    var item = zero[i];
                    if (IsStackingContext(item))
                    {
                        PaintStackingContext(item, false);
                        PaintDeferredScrollbars(ctx, item, phase: 0, i);
                        continue;
                    }

                    // 合并共享完全相同裁剪链（同父元素且同定位类型、均非层叠上下文）的连续兄弟项，
                    // 例如虚拟化列表中的数十个 position:absolute 行，避免每行重复发射 Save + ClipRoundRect + Restore。
                    var groupParent = item.Element.Parent;
                    var groupPos = item.Style?.Position ?? CssPosition.Static;
                    int end = i;
                    if (groupParent is not null && groupPos != CssPosition.Fixed)
                    {
                        while (end + 1 < zero.Count)
                        {
                            var next = zero[end + 1];
                            if (IsStackingContext(next)
                                || !ReferenceEquals(next.Element.Parent, groupParent)
                                || (next.Style?.Position ?? CssPosition.Static) != groupPos)
                            {
                                break;
                            }
                            end++;
                        }
                    }

                    if (end == i)
                    {
                        PaintPositioned(item);
                    }
                    else
                    {
                        PaintPositionedBatch(zero, i, end);
                    }
                    // 滚动容器的定位后代画完之后再画它的滚动条（同父兄弟之间绝不会触发推迟滚动条，仅在批次末尾检查）
                    PaintDeferredScrollbars(ctx, zero[end], phase: 0, end);
                    i = end;
                }
            }
            if (positive is not null)
            {
                for (int i = 0; i < positive.Count; i++)
                {
                    var item = positive[i].Box;
                    PaintStackingContext(item, false);
                    PaintDeferredScrollbars(ctx, item, phase: 1, i);
                }
            }
            if (escape) PaintOwnPiece(ctx, 2, isRoot);
            else
            {
                PaintScrollbars(ctx);
                PaintOutline(ctx);
            }
        }
        finally
        {
            if (group) EndGroup(ctx, layer);
            _clipScope = savedScope;
        }
    }

    /// <summary>逃逸上下文自身的一块（0 背景边框、1 内容、2 轮廓），在自身的裁剪链下绘制。</summary>
    void PaintOwnPiece(RenderBox ctx, int piece, bool isRoot)
    {
        var savedClip = (_hitClip, _hitClipShape, _hitSpace, _cull);
        _dc?.Save();
        ApplyClipChain(ctx);
        if (piece == 0) PaintDecorations(ctx, isRoot);
        else if (piece == 1) PaintContent(ctx);
        else
        {
            PaintScrollbars(ctx);
            PaintOutline(ctx);
        }
        _dc?.Restore();
        (_hitClip, _hitClipShape, _hitSpace, _cull) = savedClip;
    }

    /// <summary>层叠项按 <see cref="_layeringSerial"/> 缓存在上下文上；层叠结构变化后重新收集。</summary>
    void EnsureLayered(RenderBox ctx)
    {
        if (ctx.LayerSerial == _layeringSerial) return;
        ctx.LayerSerial = _layeringSerial;
        ctx.Negative?.Clear();
        ctx.Zero?.Clear();
        ctx.Positive?.Clear();
        var negative = ctx.Negative;
        var zero = ctx.Zero;
        var positive = ctx.Positive;
        CollectLayered(ctx, ref negative, ref zero, ref positive);
        if (negative is not null) SortByZ(negative);
        if (positive is not null) SortByZ(positive);
        ctx.Negative = negative is { Count: > 0 } ? negative : null;
        ctx.Zero = zero is { Count: > 0 } ? zero : null;
        ctx.Positive = positive is { Count: > 0 } ? positive : null;
        if (ctx.Zero is not null || ctx.Positive is not null) MarkDeferredScrollbars(ctx, ctx.Zero, ctx.Positive);
    }

    static void SortByZ(List<(RenderBox Box, int Z, int Order)> list) =>
        list.Sort((a, b) => a.Z != b.Z ? a.Z.CompareTo(b.Z) : a.Order.CompareTo(b.Order));

    /// <summary>
    /// 收集属于 <paramref name="ctx"/> 的层叠项：子层叠上下文（不进入其内部）与 z 为 auto 的定位元素（进入其内部，
    /// 因为它的定位后代仍属于本上下文）。按绘制顺序（flex / grid 容器的子元素按 order 修正后的文档顺序，
    /// 见 <see cref="LayoutMapper.PaintOrder"/>）编号以便稳定排序，z 相同的项与常规流的绘制顺序一致。
    /// </summary>
    readonly Stack<Element> _collectLayeredStack = new();

    void CollectLayered(RenderBox ctx, ref List<(RenderBox, int, int)>? negative, ref List<RenderBox>? zero, ref List<(RenderBox, int, int)>? positive)
    {
        if (ctx.Kind != BoxKind.Container) return;
        var stack = _collectLayeredStack;
        stack.Clear();
        var scratch = RentOrderScratch();
        try
        {
            var ch0 = LayoutMapper.PaintOrder(ctx.Element, scratch);
            for (int i = ch0.Count - 1; i >= 0; i--) stack.Push(ch0[i]);
            int order = 0;
            while (stack.Count > 0)
            {
                var e = stack.Pop();
                var b = e.Render;
                if (b is null || !b.HasBox || b.Style is null || b.Kind is BoxKind.AnonymousText or BoxKind.Inline) continue;
                if (IsLayered(b))
                {
                    if (IsStackingContext(b))
                    {
                        int z = ZIndexOf(b) ?? 0;
                        if (z < 0) (negative ??= new()).Add((b, z, order++));
                        else if (z > 0) (positive ??= new()).Add((b, z, order++));
                        else (zero ??= new()).Add(b);
                        continue;
                    }
                    (zero ??= new()).Add(b);
                }
                if (b.Kind != BoxKind.Container) continue;
                var ch = LayoutMapper.PaintOrder(e, scratch);
                for (int i = ch.Count - 1; i >= 0; i--) stack.Push(ch[i]);
            }
        }
        finally
        {
            stack.Clear();
            ReturnOrderScratch(scratch);
        }
    }

    /// <summary>
    /// <see cref="LayoutMapper.PaintOrder"/> 的缓冲池：<see cref="PaintContent"/> 递归绘制子元素时外层的排序结果仍在使用，
    /// 每层各自租用一个列表（异常时未归还的列表只是交给 GC）。
    /// </summary>
    readonly Stack<List<Element>> _orderScratchPool = new();

    List<Element> RentOrderScratch() => _orderScratchPool.Count > 0 ? _orderScratchPool.Pop() : new List<Element>();

    void ReturnOrderScratch(List<Element> list)
    {
        list.Clear();
        _orderScratchPool.Push(list);
    }

    void PaintPositioned(RenderBox b)
    {
        if (Culled(b)) return;
        var savedClip = (_hitClip, _hitClipShape, _hitSpace, _cull);
        _dc?.Save();
        ApplyClipChain(b);
        PaintElement(b);
        _dc?.Restore();
        (_hitClip, _hitClipShape, _hitSpace, _cull) = savedClip;
    }

    void PaintPositionedBatch(List<RenderBox> zero, int start, int end)
    {
        // 若批次内所有项均在视口/损伤区外则完全跳过裁剪发射
        int firstVisible = -1;
        for (int k = start; k <= end; k++)
        {
            if (!Culled(zero[k])) { firstVisible = k; break; }
        }
        if (firstVisible < 0) return;

        var savedClip = (_hitClip, _hitClipShape, _hitSpace, _cull);
        _dc?.Save();
        ApplyClipChain(zero[firstVisible]);
        // 虚拟列表只平移仍在视口内的完整录制单元。命中表也必须能按同一位移重放；
        // 新进入、脏行、变换或独立合成层继续走 PaintElement，保留原来的叠放顺序。
        bool translate = LastFrameScrolled && _denseTextPaintSerial != _paintSerial
            && CurrentLayer is null && _transformDepth == 0 && CanBeUnit()
            && StackGuard.HasSufficientStack();
        for (int k = firstVisible; k <= end; k++)
        {
            var b = zero[k];
            if (Culled(b)) continue;
            if (translate && b.CacheComplete && b.CacheLocalOrigin && !b.CacheAbsoluteContent && !b.CacheFixedBackground
                && CanReuse(b, isContext: false) && TryReplayHits(b))
            {
                b.PaintChurn = 0;
                Compose(_dc!, b);
                _reusedUnits++;
            }
            else PaintElement(b);
        }
        _dc?.Restore();
        (_hitClip, _hitClipShape, _hitSpace, _cull) = savedClip;
    }

    // ------------------------------------------------------------ 元素

    /// <summary>常规流中的一个元素（或 z 为 auto 的非上下文定位元素）：作为录制单元，或直接录进当前单元。</summary>
    void PaintElement(RenderBox b)
    {
        if (!StackGuard.HasSufficientStack() || Culled(b)) return;
        if (_snapshotExclude is not null && _snapshotExclude.Contains(b.Element)) return;
        if (CanBeUnit())
        {
            // 自适应防抖动：连续 ≥3 帧都在刚录完后的紧邻帧立即失效、且本帧再次标脏的普通元素直接平铺录进父单元，
            // 省去子 DrawingContext 租借、DisplayList/数组分配与嵌套 Save/Translate/DrawDisplayList/Restore。
            // 一旦本帧不再脏（动画/刷新停止），立刻清零 PaintChurn 并恢复单元缓存。
            // 密集更新时，比例文本和等宽文本可交替使同一父单元失效。脏单元直录，干净单元仍走缓存。
            if ((b.PaintChurn >= 3 || (_denseTextPaintSerial == _paintSerial
                && ((b.Element.DirtyFlags | b.Element.DescendantDirtyFlags) & ElementDirtyFlags.LiveText) != 0))
                && CurrentLayer is null)
            {
                bool dirtyNow = b.DirtySerial == _paintSerial
                    || ((b.Element.DirtyFlags | b.Element.DescendantDirtyFlags) & DirtyMasks.Repaint) != 0;
                if (dirtyNow)
                {
                    int clipIndex = -1;
                    if (_denseTextPaintSerial == _paintSerial && TryPaintTextPair(b, ref clipIndex)) return;
                    MarkDirectlyRecorded(b);
                    PaintElementBody(b);
                    return;
                }
                b.PaintChurn = 0;
            }
            PaintUnit(b, isContext: false);
        }
        else PaintElementBody(b);
    }

    static void MarkDirectlyRecorded(RenderBox b)
    {
        // 无缓存时序号没有读者，写它反而会给每个直录盒分配一个缓存对象。
        if (b.Cache is null) return;
        b.Cache = null;
        // 进出滚动裁剪边缘时会反复直录和重新物化。清除旧列表和命中元素引用，
        // 保留小行的命中缓冲，避免在下一次完整露出时重建；大子树直接释放。
        if (b.HitCache is { } hits && hits.IsSmall) hits.Invalidate();
        else b.HitCache = null;
    }

    // 两个盒都将直接录入当前单元时，省去单子树的层叠扫描、裁剪和缓存分派。
    // 同一组兄弟共享祖先裁剪，命中顺序仍是父在前、文字在后。高亮、选区仍走 PaintParagraph。
    internal int TextPairsRecorded { get; private set; }

    bool TryPaintTextPair(RenderBox b, ref int clipIndex)
    {
        if (!b.HasPlainFlowStyle || !b.CanPaintPlainFlow || b.Kind != BoxKind.Container || b.Paragraph is not null
            || b.Element.ChildCount != 1 || b.Flow?.OwnBoxes is not null || _hasTableBoxes
            || _markers.Count != 0 || _generated.Count != 0 || _shiftCandidate is not null
            || b.Element._children[0] is not TextElement { ChildCount: 0, Render: { HasBox: true, Kind: BoxKind.Paragraph,
                HasPlainFlowStyle: true, CanPaintPlainFlow: true } child } text
            || child.DirtySerial != _paintSerial || (text.DirtyFlags & ElementDirtyFlags.LiveText) == 0)
            return false;
        if (Culled(b)) return true;
        TextPairsRecorded++;
        MarkDirectlyRecorded(b);
        if (clipIndex < 0) clipIndex = CurrentHitClipIndex();
        PaintPlainDecoration(b, b.Style!, _dc!, clipIndex);
        if (!Culled(child))
        {
            MarkDirectlyRecorded(child);
            PaintPlainDecoration(child, child.Style!, _dc!, clipIndex);
            if (child.Paragraph is { HasRareState: false, IsEmpty: false, LiveTextSlotId: > 0 } para
                && text.HasTextBinding && ReuseRootDisplayListBuffer && !_buildLayerTree && !_recordingSnapshot
                && _transformDepth == 0 && _root?.Selection is { HasSelection: false } selection
                && text.HighlightSpans is not { Count: > 0 }
                && (!selection.HasHighlights || !selection.TryGetHighlightsForBox(text, out _, out _)))
            {
                para.Layout.Layout(child.ContentWidth + TextParagraph.WidthSlack);
                if (TryDrawLiveTextSlot(para, ContentOrigin(child))) return true;
            }
            PaintParagraph(child, child.Style!);
        }
        return true;
    }

    /// <summary>背景边框 → 内容（段落文本、替换内容或子元素）→ 轮廓。</summary>
    void PaintElementBody(RenderBox b)
    {
        PaintDecorations(b, false);
        PaintContent(b);
        PaintScrollbars(b);
        PaintOutline(b);
    }

    static bool CheckPlainDecoration(RenderBox b, ComputedStyle s)
    {
        if (!(s.BackgroundImage.IsNone && s.BoxShadow.IsNone
            && s.BorderTopStyle is CssLineStyle.None or CssLineStyle.Hidden
            && s.BorderRightStyle is CssLineStyle.None or CssLineStyle.Hidden
            && s.BorderBottomStyle is CssLineStyle.None or CssLineStyle.Hidden
            && s.BorderLeftStyle is CssLineStyle.None or CssLineStyle.Hidden
            && !BoxPainter.HasBorderImage(s)
            && s.BorderTopLeftRadius.IsZero && s.BorderTopRightRadius.IsZero
            && s.BorderBottomRightRadius.IsZero && s.BorderBottomLeftRadius.IsZero
            && s.BackgroundClip.GetRepeated(0) is CssBackgroundClip.BorderBox or CssBackgroundClip.PaddingBox)) return false;
        if (!s.IsAnimatedSample) b.NotePlainDecoration();
        return true;
    }

    void PaintDecorations(RenderBox b, bool isRoot)
    {
        var s = b.Style!;
        if (s.Display == CssDisplay.Contents) return;
        bool visible = s.Visibility == CssVisibility.Visible;
        // 极速直出快路径（覆盖绝大多数纯色矩形盒与无背景文本/容器节点）：
        // 跳过 BackgroundImagesFor / ScrollAxes / BackgroundContext / OuterShape / BoxPainter.PaintBox 全链路检查。
        if (!isRoot && visible && _suppress == 0
            && (!_tableLayout || !IsTablePartDisplay(s.Display))
            && _dc is { } fastDc
            && (b.HasPlainDecoration || CheckPlainDecoration(b, s)))
        {
            PaintPlainDecoration(b, s, fastDc, CurrentHitClipIndex());
            if (_shiftCandidateHitIndex < 0 && _shiftCandidate is { } sc && ReferenceEquals(b.Element, sc.Element))
            {
                _shiftCandidateHitIndex = _hits.Count - 1;
                _paintSideEffectSerial++;
            }
            return;
        }
        PaintComplexDecorations(b, s, isRoot, visible);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    void PaintPlainDecoration(RenderBox b, ComputedStyle s, DrawingContext dc, int clipIndex)
    {
        var bgColor = s.ResolveColor(s.BackgroundColor);
        if (!bgColor.IsTransparent && !bgColor.IsOpaque)
        {
            PaintComplexDecorations(b, s, false, true);
            return;
        }
        var border = b.Border;
        if (!bgColor.IsTransparent && (border.Width > 0 || border.Height > 0))
            dc.FillRect(border, bgColor);
        _hits.Add(new HitEntry(b.Element, border, clipIndex, 0, s.PointerEvents == CssPointerEvents.None, _hitSpace));
    }

    // 分离复杂背景、表格与圆角的临时结构，纯色短路径无需为它们预留栈空间。
    void PaintComplexDecorations(RenderBox b, ComputedStyle s, bool isRoot, bool visible)
    {
        RoundRect cachedOuter = default;
        bool hasCachedOuter = false;
        if (visible && _suppress == 0)
        {
            // url() 背景图：录制与只遍历都登记并上报可见性（动画背景只在可见时换帧）；含动画时包含它的单元不做命中表缓存
            var images = BackgroundImagesFor(b, s);
            if (images is not null && images.NotePainted()) _paintSideEffectSerial++;
            if (_dc is { } dc)
            {
                var viewport = new Rect(0, 0, _viewport.Width, _viewport.Height);
                var canvas = isRoot ? viewport : (Rect?)null;
                int scrollAxes = ScrollAxes(b.Element);
                bool isScroll = !isRoot && scrollAxes != 0;
                var scrollOffset = scrollAxes != 0 ? AppliedOf(b.Element) : default;
                var bg = new BackgroundContext(LocalContentRect(b), images, _cull, canvas, viewport, scrollOffset, isScroll);
                if (BoxPainter.HasFixedAttachment(s))
                {
                    _fixedBackgroundSerial++;
                    _absoluteContentSerial++;
                }
                // background-clip: text 的文字遮罩（RenderPipeline.TextClip.cs）
                if (BoxPainter.HasTextClip(s)) bg = bg.WithTextMask(this, b);
                // 表格部件：折叠边框模型只画背景（格线由表格画）、行 / 列不画边框、empty-cells（RenderPipeline.TableCollapse.cs）
                bool skipBgColor = isRoot && !BoxPainter.HasBackgroundBlendMode(s);
                if (!isRoot)
                {
                    cachedOuter = BoxPainter.OuterShape(s, b.Border);
                    hasCachedOuter = true;
                }
                if (!_tableLayout || !PaintTablePartBox(dc, b, s, bg))
                {
                    if (hasCachedOuter) BoxPainter.PaintBox(dc, s, b.Border, in cachedOuter, _scale, skipBackgroundColor: skipBgColor, bg);
                    else BoxPainter.PaintBox(dc, s, b.Border, _scale, skipBackgroundColor: skipBgColor, bg);
                }
            }
        }
        if (visible)
        {
            var shape = isRoot ? new RoundRect(new Rect(0, 0, _viewport.Width, _viewport.Height), 0)
                : (hasCachedOuter ? cachedOuter : BoxPainter.OuterShape(s, b.Border));
            AddHit(b.Element, in shape, s.PointerEvents == CssPointerEvents.None);
            // 纯滚动快路径：记下滚动容器的绘制位置，绘制结束后据此检查它之上有没有别的内容
            if (_shiftCandidateHitIndex < 0 && _shiftCandidate is { } sc && ReferenceEquals(b.Element, sc.Element))
            {
                _shiftCandidateHitIndex = _hits.Count - 1;
                // 该副作用只在遍历时发生：让包含它的单元不做命中表缓存，复用单元时照旧遍历子树
                _paintSideEffectSerial++;
            }
        }
    }

    void PaintOutline(RenderBox b)
    {
        var s = b.Style!;
        if (_suppress != 0 || _dc is null || s.Display == CssDisplay.Contents || s.Visibility != CssVisibility.Visible) return;
        if (s.OutlineStyle is CssLineStyle.None or CssLineStyle.Hidden) return;
        BoxPainter.PaintOutline(_dc, s, b.Border, _scale);
    }

    void PaintContent(RenderBox b)
    {
        var s = b.Style!;
        // 跨越 visibility: collapse 的行 / 列的单元格：内容裁剪到单元格（CSS 2.1 §17.5.5）
        bool clip = ClipsScrollContent(b.Element, s) || (_tableLayout && b.Layout is { TableCellClipped: true });
        if (clip)
            PaintClippedContent(b, s);
        else
            PaintContentBody(b, s);
        // 折叠边框模型的表格：所有单元格之后按格线画边框
        if (_tableLayout && b.Kind == BoxKind.Container) PaintCollapsedTableBorders(b);
    }

    // 独立成非内联方法，避免深层非裁剪子树递归时在 PaintContent 栈帧上保留大量裁剪/图层局部变量。
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    void PaintClippedContent(RenderBox b, ComputedStyle s)
    {
        var savedClip = (_hitClip, _hitClipShape, _hitSpace, _cull);
        LayerFrame? scrollOrClipFrame = null;
        LayerFrame? scrollInnerFrame = null;
        bool pausedParent = false;
        if (_dc is { } dc)
        {
            bool isRootStretch = _suppressLayerPush == 0 && b.Element.Parent is null && b.Element._scroll is { HasStretch: true };
            bool isScroll = _suppressLayerPush == 0 && b.Element.Parent is not null && ScrollAxes(b.Element) != 0 && b.Element._scroll is not null;
            bool isClipLayer = _suppressLayerPush == 0 && !isScroll && b.Element.Parent is not null && CreatesClipLayer(b.Element, b);
            if ((isScroll || isClipLayer || isRootStretch) && CurrentLayer is { } cur)
            {
                PauseLayerSegment(cur);
                pausedParent = true;
                dc.Save();
                var stretch = ClipToPaddingBox(b);
                if (isRootStretch)
                {
                    var viewport = ScrollViewportRect(b.Element);
                    scrollOrClipFrame = PushLayerFrame(
                        b.Element.UniqueId,
                        SyntheticId(b.Element.UniqueId, SyntheticClip, 0),
                        LayerFrameKind.Content,
                        viewport,
                        CompositorProps.Identity,
                        new RoundRect(viewport, 0),
                        LayerReasons.None,
                        dc: null,
                        startByte: -1,
                        isLocalUnit: cur.IsLocalUnit,
                        unitOrigin: cur.UnitOrigin);
                    scrollInnerFrame = PushLayerFrame(
                        b.Element.UniqueId,
                        SyntheticId(b.Element.UniqueId, SyntheticGroupContent, 0),
                        LayerFrameKind.Content,
                        viewport,
                        CompositorProps.Identity.WithTransform(stretch),
                        clip: null,
                        LayerReasons.None,
                        dc,
                        dc.CommandByteLength,
                        isLocalUnit: cur.IsLocalUnit,
                        unitOrigin: cur.UnitOrigin);
                }
                else if (isScroll)
                {
                    var paddingClip = PaddingBox(b.Element, 0, 0);
                    var clipReasons = !paddingClip.IsRect ? LayerReasons.ClipWithRadius : LayerReasons.None;
                    var controller = b.Element._scroll!;
                    float appliedX = (float)controller._appliedX;
                    float appliedY = (float)controller._appliedY;
                    bool inner = appliedX != 0 || appliedY != 0 || !stretch.IsIdentity;
                    var contentSize = controller._hasMetrics ? controller.ContentSize : b.Border.Size;
                    scrollOrClipFrame = PushLayerFrame(
                        b.Element.UniqueId,
                        SyntheticId(b.Element.UniqueId, SyntheticScroll, 0),
                        LayerFrameKind.Scroll,
                        b.Border,
                        CompositorProps.Identity.WithScrollOffset(new Point(appliedX, appliedY)),
                        paddingClip,
                        LayerReasons.Scroll | clipReasons,
                        dc: inner ? null : dc,
                        startByte: inner ? -1 : dc.CommandByteLength,
                        contentSize: contentSize,
                        isLocalUnit: cur.IsLocalUnit,
                        unitOrigin: cur.UnitOrigin);
                    if (inner)
                    {
                        scrollInnerFrame = PushLayerFrame(
                            b.Element.UniqueId,
                            SyntheticId(b.Element.UniqueId, SyntheticGroupContent, 0),
                            LayerFrameKind.Content,
                            b.Border,
                            CompositorProps.Identity.WithTransform(stretch * Matrix3x2.CreateTranslation(appliedX, appliedY)),
                            clip: null,
                            LayerReasons.None,
                            dc,
                            dc.CommandByteLength,
                            isLocalUnit: cur.IsLocalUnit,
                            unitOrigin: cur.UnitOrigin);
                    }
                }
                else
                {
                    var paddingClip = PaddingBox(b.Element, 0, 0);
                    var clipReasons = !paddingClip.IsRect ? LayerReasons.ClipWithRadius : LayerReasons.None;
                    var clipLayerId = IsStackingContext(b)
                        ? SyntheticId(b.Element.UniqueId, SyntheticClip, 0)
                        : LayerId.FromElementId(b.Element.UniqueId);
                    scrollOrClipFrame = PushLayerFrame(
                        b.Element.UniqueId,
                        clipLayerId,
                        LayerFrameKind.Content,
                        b.Border,
                        CompositorProps.Identity,
                        paddingClip,
                        clipReasons,
                        dc,
                        dc.CommandByteLength,
                        isLocalUnit: cur.IsLocalUnit,
                        unitOrigin: cur.UnitOrigin);
                }
            }
            else
            {
                dc.Save();
                ClipToPaddingBox(b);
            }
        }
        else
        {
            ClipToPaddingBox(b);
        }
        PaintContentBody(b, s);
        if (scrollInnerFrame is not null) PopLayerFrame();
        if (scrollOrClipFrame is not null) PopLayerFrame();
        _dc?.Restore();
        if (pausedParent && _dc is { } dcEnd)
            ResumeLayerSegment(CurrentLayer, dcEnd, CurrentLayer?.IsLocalUnit ?? false, CurrentLayer?.UnitOrigin ?? default);
        (_hitClip, _hitClipShape, _hitSpace, _cull) = savedClip;
    }

    void PaintContentBody(RenderBox b, ComputedStyle s)
    {
        if (b.Kind == BoxKind.Paragraph)
        {
            // 段落列表项的 outside 标记（容器列表项的标记经 LayoutMapper.PaintOrder 绘制）
            if (_markers.Count > 0 && GetMarker(b.Element) is { Outside: true, Render: { HasBox: true, Style: not null } mb }) PaintElement(mb);
            PaintParagraph(b, s);
        }
        else if (b.Kind == BoxKind.Replaced)
        {
            PaintReplaced(b, s);
        }
        else
        {
            byte monoAxis = MonotonicCullingEnabled ? b.MonotonicChildAxis : RenderBox.MonotonicNone;
            if (monoAxis != RenderBox.MonotonicNone)
            {
                PaintMonotonicChildren(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(b.Element._children), monoAxis);
            }
            else
            {
                // 0 或 1 个盒树子节点且无伪元素/标记时跳过 order 排序缓冲租借
                var boxChildren = BoxChildrenOf(b.Element);
                int rawCount = boxChildren.Count;
                if (rawCount == 0 && _markers.Count == 0 && _generated.Count == 0)
                {
                    // 空容器直接跳过
                }
                else if (rawCount == 1 && _markers.Count == 0 && _generated.Count == 0)
                {
                    var cb = boxChildren[0].Render;
                    if (cb is not null && cb.HasBox && cb.Style is not null)
                    {
                        if (cb.Kind == BoxKind.AnonymousText)
                        {
                            if (!Culled(cb))
                            {
                                PaintParagraph(cb, s);
                                if (cb.Paragraph is { Atomics: not null } ap && (ap.Effects is not null || HasInlineOutlines(ap)))
                                    FinishAtomicParagraph(cb);
                            }
                        }
                        else if (!IsLayered(cb))
                        {
                            PaintElement(cb);
                        }
                    }
                }
                else
                {
                    // flex / grid 容器的子元素按 order 修正后的文档顺序绘制（CSS Display 3 §3），与布局排列项目的顺序一致；
                    // 命中测试按绘制记录的逆序进行，所以随之一致
                    var scratch = RentOrderScratch();
                    var ch = LayoutMapper.PaintOrder(b.Element, scratch);
                    // 含原子行内盒的匿名段落：行内盒的 outline 画在其后的原子行内盒之后（design/27 §3.5）；图层组（第 3 期）画在 outline 之后，
                    // 组内的原子行内盒由组绘制（RenderPipeline.InlineEffects.cs）
                    RenderBox? pending = null;
                    int atomicCursor = 0;
                    bool pairs = _denseTextPaintSerial == _paintSerial && CanBeUnit() && CurrentLayer is null;
                    int clipIndex = -1;
                    for (int i = 0; i < ch.Count; i++)
                    {
                        var cb = ch[i].Render;
                        if (pending is not null && cb?.FlowRole != (byte)FlowRole.Atomic)
                        {
                            FinishAtomicParagraph(pending);
                            pending = null;
                        }
                        if (cb is null || !cb.HasBox || cb.Style is null) continue;
                        if (cb.Kind == BoxKind.AnonymousText)
                        {
                            if (Culled(cb)) continue;
                            PaintParagraph(cb, s);
                            if (cb.Paragraph is { Atomics: not null } ap && (ap.Effects is not null || HasInlineOutlines(ap)))
                            {
                                pending = cb;
                                atomicCursor = 0;
                            }
                            continue;
                        }
                        if (pairs && pending is null && cb.DirtySerial == _paintSerial && TryPaintTextPair(cb, ref clipIndex)) continue;
                        if (IsLayered(cb)) continue;
                        if (pending?.Paragraph is { Effects: not null } pp && AtomicLabelOf(pp, cb, ref atomicCursor) >= 0) continue;
                        PaintElement(cb);
                    }
                    if (pending is not null) FinishAtomicParagraph(pending);
                    ReturnOrderScratch(scratch);
                }
            }
        }
    }

    /// <summary>
    /// 单调容器常规流子元素的 O(log N + K) 二分剔除绘制：
    /// 纵向（<see cref="RenderBox.MonotonicVertical"/>）所有子盒的 <c>Ink.Top</c> 与 <c>Ink.Bottom</c> 均单调不减，
    /// 二分跳过所有 <c>Ink.Bottom &lt;= _cull.Top</c> 的前缀，遇到首个 <c>Ink.Top &gt;= _cull.Bottom</c> 即立即终止；
    /// 横向（<see cref="RenderBox.MonotonicHorizontal"/>）同理。
    /// 根空间中同步记录子项命中区间供 <see cref="HitTestCore"/> 二分加速。
    /// </summary>
    void PaintMonotonicChildren(ReadOnlySpan<Element> ch, byte axis)
    {
        int count = ch.Length;
        int start;
        if (axis == RenderBox.MonotonicVertical)
        {
            float cullTop = _cull.Top;
            int lo = 0, hi = count;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (ch[mid].Render!.Ink.Bottom <= cullTop) lo = mid + 1;
                else hi = mid;
            }
            start = lo;
        }
        else
        {
            float cullLeft = _cull.Left;
            int lo = 0, hi = count;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (ch[mid].Render!.Ink.Right <= cullLeft) lo = mid + 1;
                else hi = mid;
            }
            start = lo;
        }

        if (start >= count) return;

        bool recordHitRuns = _hitSpace is null;
        bool pairs = _denseTextPaintSerial == _paintSerial && CanBeUnit() && CurrentLayer is null;
        int clipIndex = -1;
        int rangeHitStart = _hits.Count;
        List<HitMonotonicRun>? localRuns = recordHitRuns ? RentHitRunScratch() : null;
        try
        {
            if (axis == RenderBox.MonotonicVertical)
            {
                float cullBottom = _cull.Bottom;
                for (int i = start; i < count; i++)
                {
                    var cb = ch[i].Render!;
                    var ink = cb.Ink;
                    if (ink.Top >= cullBottom) break;
                    int childHitStart = _hits.Count;
                    if (!pairs || cb.DirtySerial != _paintSerial || !TryPaintTextPair(cb, ref clipIndex)) PaintElement(cb);
                    if (localRuns is not null && _hits.Count > childHitStart)
                        localRuns.Add(new HitMonotonicRun(childHitStart, _hits.Count, ink.Top, ink.Bottom));
                }
            }
            else
            {
                float cullRight = _cull.Right;
                for (int i = start; i < count; i++)
                {
                    var cb = ch[i].Render!;
                    var ink = cb.Ink;
                    if (ink.Left >= cullRight) break;
                    int childHitStart = _hits.Count;
                    if (!pairs || cb.DirtySerial != _paintSerial || !TryPaintTextPair(cb, ref clipIndex)) PaintElement(cb);
                    if (localRuns is not null && _hits.Count > childHitStart)
                        localRuns.Add(new HitMonotonicRun(childHitStart, _hits.Count, ink.Left, ink.Right));
                }
            }

            if (localRuns is not null && localRuns.Count >= MinMonotonicChildren && _hits.Count > rangeHitStart)
            {
                int runStart = _hitRuns.Count;
                for (int i = 0; i < localRuns.Count; i++) _hitRuns.Add(localRuns[i]);
                _hitMonotonicRanges.Add(new HitMonotonicRange(rangeHitStart, _hits.Count, runStart, _hitRuns.Count, axis));
            }
        }
        finally
        {
            if (localRuns is not null) ReturnHitRunScratch(localRuns);
        }
    }

    readonly List<Rect> _selectionRects = new();
    readonly List<TextRange> _selectionSpans = new();

    /// <summary>含原子行内盒的匿名段落在其原子盒之后的部分：不在组中的 outline，再画图层组（只遍历时也要遍历组内的原子盒）。</summary>
    void FinishAtomicParagraph(RenderBox b)
    {
        var para = b.Paragraph!;
        var fx = para.Effects;
        PaintInlineOutlines(b, fx?.DecoLabels, -1);
        if (fx is not null) PaintInlineGroups(b, para, fx, -1);
    }

    bool TryDrawLiveTextSlot(TextParagraph para, Point origin)
    {
        var liveSlot = _visualSlots.GetTextSlot(para.LiveTextSlotId);
        if (!para.Layout.TryWriteLiveTextSlot(origin, liveSlot)) return false;
        para.LiveTextOrigin = origin;
        _dc!.DrawLiveTextSlot(para.LiveTextSlotId, para.LiveTextSlotGeneration, liveSlot.LocalBounds.Offset(liveSlot.Origin.X, liveSlot.Origin.Y));
        return true;
    }

    void PaintParagraph(RenderBox b, ComputedStyle style)
    {
        var para = b.Paragraph;
        if (para is null || _suppress != 0 || _dc is null) return;
        if (style.Visibility != CssVisibility.Visible) return;
        if (b.Element is InputElement input)
        {
            // 输入框：选区、预编辑文本、插入点与水平滚动（Input/RenderPipeline.Input.cs）
            PaintInput(b, style, para, input);
            return;
        }
        var tl = para.Layout;
        var origin = ContentOrigin(b);
        if (!para.IsEmpty)
        {
            tl.Layout(b.ContentWidth + TextParagraph.WidthSlack);
            // 列表标记的图像（list-style-image，RenderPipeline.MarkerImages.cs）：标记自己的段落只有图像；承载 inside 标记的段落在文字之后补画
            var markerImage = _markers.Count > 0 ? ParagraphMarkerImage(b) : null;
            if (markerImage is not null && ReferenceEquals(markerImage, b.Element))
            {
                PaintMarkerImage(_dc, tl, origin, markerImage);
                return;
            }
            // 列表标记的 disc / circle / square 画成图形（RenderPipeline.Markers.cs）
            if (b.Element is GeneratedContentElement { Symbol: > 0 } marker)
            {
                PaintMarkerSymbol(tl, origin, style, marker.Symbol);
                return;
            }
            // 行内盒的背景 / 边框 / 阴影在选区与文字之下，outline 在文字（与原子行内盒）之上（RenderPipeline.InlineDecorations.cs）
            var fx = para.Effects;
            // ::first-line 的背景在所有行内盒之下（RenderPipeline.FirstLine.cs）
            if (para.FirstLine is not null) PaintFirstLineBackground(para, tl, origin);
            if (para.Decorations is not null) PaintInlineBoxes(b, para, origin, fx?.DecoLabels, -1);
            bool hasHighlights = TryGetParagraphHighlights(b.Element, out var hlFirst, out var hlSecond);
            bool hasSelection = _root?.Selection is { } activeSel && activeSel.TryGetRange(b.Element, out _, out _);
            if (fx is null
                && !hasHighlights
                && !hasSelection
                && markerImage is null
                && !para.HasRareState
                && b.Element is TextElement liveTe
                && liveTe.HasTextBinding
                && liveTe.ChildCount == 0
                && _incremental
                && ReuseRootDisplayListBuffer
                && !_buildLayerTree
                && !_recordingSnapshot
                && _transformDepth == 0)
            {
                if (para.LiveTextSlotId == 0)
                    para.LiveTextSlotId = _visualSlots.AllocateTextSlot(out para.LiveTextSlotGeneration);
                if (TryDrawLiveTextSlot(para, origin)) return;
                _visualSlots.FreeTextSlot(para.LiveTextSlotId);
                para.LiveTextSlotId = 0;
                para.LiveTextSlotGeneration = 0;
            }
            else if (para.LiveTextSlotId != 0)
            {
                _visualSlots.FreeTextSlot(para.LiveTextSlotId);
                para.LiveTextSlotId = 0;
                para.LiveTextSlotGeneration = 0;
            }
            if (hasHighlights) PaintTextHighlightsBackground(tl, origin, hlFirst, hlSecond);
            PaintTextSelection(b, tl, origin);
            // 带 opacity / filter / mix-blend-mode 的行内元素的文字在各自的图层中（RenderPipeline.InlineEffects.cs）
            if (fx is null)
            {
                if (_unitDepth == 0 && _transformDepth == 0 && (_scale == 1f || _scale == 2f))
                    tl.PaintDirect(_dc, origin);
                else
                    tl.Paint(_dc, origin);
            }
            else tl.Paint(_dc, origin, fx.Breaks, fx.SegmentLabels, -1);
            if (hasHighlights) PaintTextHighlightsForeground(tl, origin, hlFirst, hlSecond);
            if (markerImage is not null) PaintMarkerImage(_dc, tl, origin, markerImage);
            if (para.Atomics is null)
            {
                if (para.Decorations is not null) PaintInlineOutlines(b, fx?.DecoLabels, -1);
                if (fx is not null) PaintInlineGroups(b, para, fx, -1);
            }
        }
    }

    /// <summary>只读文本选区（<see cref="UIRoot.Selection"/>）：画在字形之下，与输入框的选区使用同一颜色。</summary>
    void PaintTextSelection(RenderBox b, TextLayout tl, Point origin)
    {
        if (_root?.Selection is not { } selection || !selection.TryGetRange(b.Element, out int start, out int end)) return;
        _selectionRects.Clear();
        // 段落中 user-select: none 的行内元素的区间不画选区（RenderPipeline.UserSelect.cs）
        if (b.Paragraph is { Ranges: not null } para && GetSelectableSpans(b.Element, para, start, end, _selectionSpans))
        {
            foreach (var r in _selectionSpans) tl.GetSelectionRects(r, _selectionRects);
            _selectionSpans.Clear();
        }
        else tl.GetSelectionRects(new TextRange(start, end), _selectionRects);
        if (_selectionRects.Count == 0) return;
        // 与字形一样在段落的局部坐标中录制（见 TextLayout.Paint）：选区矩形的小数坐标不随段落的绝对位置舍入
        var dc = _dc!;
        dc.Save();
        dc.Translate(origin.X, origin.Y);
        foreach (var r in _selectionRects) dc.FillRect(r, SelectionColor);
        dc.Restore();
    }

    bool TryGetParagraphHighlights(Element element, out IReadOnlyList<TextHighlightSpan>? first, out IReadOnlyList<TextHighlightSpan>? second)
    {
        if (_root?.Selection is { } selection)
            return selection.TryGetHighlightsForBox(element, out first, out second);
        if (element is TextElement { HighlightSpans: { Count: > 0 } spans })
        {
            first = spans;
            second = null;
            return true;
        }
        first = second = null;
        return false;
    }

    void PaintTextHighlightsBackground(TextLayout tl, Point origin, IReadOnlyList<TextHighlightSpan>? first, IReadOnlyList<TextHighlightSpan>? second)
    {
        var dc = _dc!;
        int textLen = tl.Text.Length;
        if (textLen == 0) return;
        bool saved = false;
        PaintHighlightListBackground(dc, tl, origin, textLen, first, ref saved);
        if (second is not null) PaintHighlightListBackground(dc, tl, origin, textLen, second, ref saved);
        if (saved) dc.Restore();
    }

    void PaintHighlightListBackground(DrawingContext dc, TextLayout tl, Point origin, int textLen, IReadOnlyList<TextHighlightSpan>? spans, ref bool saved)
    {
        if (spans is null) return;
        for (int i = 0; i < spans.Count; i++)
        {
            var span = spans[i];
            if (span.Background is not { IsTransparent: false } bg) continue;
            int hs = Math.Clamp(span.Start, 0, textLen);
            int he = Math.Clamp(span.End, hs, textLen);
            if (hs == he) continue;
            _selectionRects.Clear();
            tl.GetSelectionRects(new TextRange(hs, he), _selectionRects);
            if (_selectionRects.Count == 0) continue;
            if (!saved)
            {
                dc.Save();
                dc.Translate(origin.X, origin.Y);
                saved = true;
            }
            for (int r = 0; r < _selectionRects.Count; r++) dc.FillRect(_selectionRects[r], bg);
        }
    }

    void PaintTextHighlightsForeground(TextLayout tl, Point origin, IReadOnlyList<TextHighlightSpan>? first, IReadOnlyList<TextHighlightSpan>? second)
    {
        var dc = _dc!;
        int textLen = tl.Text.Length;
        if (textLen == 0) return;
        bool saved = false;
        PaintHighlightListForeground(dc, tl, origin, textLen, first, ref saved);
        if (second is not null) PaintHighlightListForeground(dc, tl, origin, textLen, second, ref saved);
        if (saved) dc.Restore();
    }

    void PaintHighlightListForeground(DrawingContext dc, TextLayout tl, Point origin, int textLen, IReadOnlyList<TextHighlightSpan>? spans, ref bool saved)
    {
        if (spans is null) return;
        for (int i = 0; i < spans.Count; i++)
        {
            var span = spans[i];
            if (span.Foreground is not { IsTransparent: false } fg) continue;
            int hs = Math.Clamp(span.Start, 0, textLen);
            int he = Math.Clamp(span.End, hs, textLen);
            if (hs == he) continue;
            _selectionRects.Clear();
            tl.GetSelectionRects(new TextRange(hs, he), _selectionRects);
            if (_selectionRects.Count == 0) continue;
            if (!saved)
            {
                dc.Save();
                dc.Translate(origin.X, origin.Y);
                saved = true;
            }
            var paint = new Paint(fg);
            for (int r = 0; r < _selectionRects.Count; r++)
            {
                dc.Save();
                dc.ClipRect(_selectionRects[r]);
                tl.Paint(dc, default, paint);
                dc.Restore();
            }
        }
    }

    void PaintTouchSelectionHandles(DrawingContext dc)
    {
        if (_root?.Selection is not { IsTouchSelection: true, ShowTouchHandles: true } selection) return;
        if (!selection.TryGetSelectionEndpoints(out var startCaret, out var endCaret)) return;
        var color = selection.HandleColor;
        if (color.IsTransparent) return;
        PaintTouchHandle(dc, startCaret, isStart: true, color);
        PaintTouchHandle(dc, endCaret, isStart: false, color);
    }

    static void PaintTouchHandle(DrawingContext dc, Rect caret, bool isStart, Color color)
    {
        const float stemWidth = 2f;
        float r = TextSelection.TouchHandleRadius;
        float stemX = caret.X - stemWidth * 0.5f;
        dc.FillRect(new Rect(stemX, caret.Top, stemWidth, MathF.Max(1f, caret.Height)), color);
        var center = TextSelection.HandleCenter(caret, isStart);
        var knob = new Rect(center.X - r, center.Y - r, r * 2f, r * 2f);
        dc.FillRoundRect(new RoundRect(knob, r), color);
    }

    /// <summary>替换元素（图片、SVG）：内容画在内容盒内，裁剪到内容盒。只遍历时也记录可见性（动画图片只在可见时推进）。</summary>
    void PaintReplaced(RenderBox b, ComputedStyle style)
    {
        var content = b.Replaced;
        if (content is null || style.Visibility != CssVisibility.Visible || _suppress != 0) return;
        var rect = LocalContentRect(b);
        if (rect.Width <= 0 || rect.Height <= 0) return;
        if (content.HasPaintSideEffect)
        {
            content.NotePainted();
            // 动画图片的可见性只在遍历时上报：包含这类替换内容的单元因此不做命中表缓存（复用时要真的遍历子树）
            _paintSideEffectSerial++;
        }
        if (_dc is null) return;
        PaintReplacedLocal(_dc, content, b, style, 0, 0);
    }

    /// <summary>
    /// 替换内容在内容盒局部坐标中录制（与盒装饰相同，见 <see cref="ReplacedContent.Paint"/>）：平移到对齐后的内容盒原点，
    /// 尺寸取局部绘制几何（不由两个绝对坐标相减）。<paramref name="shiftX"/> / <paramref name="shiftY"/> 是层树录制的祖先滚动平移。
    /// </summary>
    void PaintReplacedLocal(DrawingContext dc, ReplacedContent content, RenderBox b, ComputedStyle style, float shiftX, float shiftY)
    {
        var rect = LocalContentRect(b);
        if (rect.Width <= 0 || rect.Height <= 0) return;
        int backdropBefore = dc.BackdropCommandCount;
        dc.Save();
        dc.Translate(b.Border.X + rect.X + shiftX, b.Border.Y + rect.Y + shiftY);
        var contentBox = new Rect(0, 0, rect.Width, rect.Height);
        if (content.TracksOverflow)
        {
            var startCtm = dc.CurrentTransform;
            var savedBounds = dc.BeginBoundsCapture();
            Rect captured;
            try
            {
                content.Paint(dc, contentBox, style, _scale);
            }
            finally
            {
                captured = dc.EndBoundsCapture(savedBounds);
                dc.Restore();
            }
            UpdateReplacedOverflow(b, content, contentBox, captured, in startCtm);
        }
        else
        {
            content.Paint(dc, contentBox, style, _scale);
            dc.Restore();
        }
        if (dc.BackdropCommandCount > backdropBefore)
        {
            // 自定义 DrawingSurface 内部调用了 DrawBackdrop：登记背板脏区，确保背景动画能触发重采样
            var read = rect.Offset(b.Border.X, b.Border.Y).Inflate(72f);
            AddBackdrop(b.Element, read);
        }
    }

    void UpdateReplacedOverflow(RenderBox b, ReplacedContent content, Rect contentBox, Rect captured, in Matrix3x2 startCtm)
    {
        if (_recordingSnapshot) return;
        float ol = 0f, ot = 0f, or = 0f, ob = 0f;
        if (!captured.IsEmpty && captured.IsFinite)
        {
            Rect local;
            if (startCtm.M12 == 0f && startCtm.M21 == 0f && startCtm.M11 == 1f && startCtm.M22 == 1f)
            {
                local = captured.Offset(-startCtm.M31, -startCtm.M32);
            }
            else if (Matrix3x2.Invert(startCtm, out var inv) && IsFinite(in inv))
            {
                local = captured.TransformBounds(inv);
            }
            else
            {
                return;
            }
            if (local.IsFinite)
            {
                ol = MathF.Max(0f, contentBox.Left - local.Left);
                ot = MathF.Max(0f, contentBox.Top - local.Top);
                or = MathF.Max(0f, local.Right - contentBox.Right);
                ob = MathF.Max(0f, local.Bottom - contentBox.Bottom);
            }
        }
        if (!content.UpdateObservedOverflow(ol, ot, or, ob)) return;

        var oldInk = b.Ink;
        FinishInk(b, OwnInk(b));
        if (b.Ink.Equals(oldInk)) return;

        if (b.LayerInk is { } rec && b.Style is { } bs
            && (bs.Opacity < 1f || !bs.Filter.IsNone || !bs.MaskImage.IsNone || bs.MixBlendMode != CssBlendMode.Normal
                || b.HasPerspectiveTransform || IsParentPreserve3D(b))
            && !ContainsRect(rec, b.ContentInkLocal))
        {
            b.LayerInk = Union(rec, b.ContentInkLocal);
            b.LayerInkOutgrown = true;
            (_outgrownLayerBoxes ??= new()).Add(b);
        }
        if (b.Element.Parent is { } parent)
            RecomputeInkUpward(parent, checkLayers: true, outgrown: _outgrownLayerBoxes ??= new());

        if (!_damageAll && !ContainsRect(oldInk, b.Ink))
            AddDamage(InkInRoot(b));
    }

    float Snap(float v) => (float)Math.Floor(v * _scale + 0.5f) / _scale;

    /// <summary>
    /// 对齐设备像素的内容盒，相对边框盒原点（<see cref="PaintGeometry"/>：由布局的内缩直接对齐得到，与盒的位置无关）。
    /// 绘制只能经由它（或 <see cref="ContentOrigin"/>）使用内容盒：录制结果因此只依赖缓存校验的局部几何，
    /// 单元平移复用与整树重建逐位相同。
    /// </summary>
    static Rect LocalContentRect(RenderBox b)
    {
        var g = b.Geometry;
        return Rect.FromLTRB(g.ContentX, g.ContentY, g.ContentRight, g.ContentBottom);
    }

    /// <summary>对齐设备像素的内容盒左上角（绝对）：边框盒原点 + <see cref="LocalContentRect"/> 的偏移。段落文字的原点。</summary>
    static Point ContentOrigin(RenderBox b) => new(b.Border.X + b.Geometry.ContentX, b.Border.Y + b.Geometry.ContentY);


    /// <summary>
    /// 元素的 url() 背景图层与 url() 边框图像的登记（按计算样式对账）；都没有 url 也没有旧登记时为 null。
    /// 没有边框图像的元素只多一次对初始值单例的引用比较（<see cref="ImageList.None"/>）。
    /// </summary>
    BackgroundImageSet? BackgroundImagesFor(RenderBox b, ComputedStyle s)
    {
        var e = b.Element;
        var border = s.BorderImageSource;
        if (e.BackgroundImages is null && !BackgroundImageSet.HasUrl(s.BackgroundImage) && !BackgroundImageSet.HasUrl(s.MaskImage)
            && (ReferenceEquals(border, ImageList.None) || !BackgroundImageSet.HasUrl(border))) return null;
        return BackgroundImageSet.Update(e, s.BackgroundImage, border, s.MaskImage, _root?.Images);
    }

    /// <summary>裁剪到内边距盒（溢出裁剪作用于内边距盒，圆角取内缘半径）。</summary>
    static bool ClipsScrollContent(Element e, ComputedStyle style) =>
        style.Display != CssDisplay.Contents && (ClipsOverflow(style) || (e.Parent is null && e._scroll is { HasStretch: true }));

    Matrix3x2 ClipToPaddingBox(RenderBox b)
    {
        if (b.Element.Parent is null && b.Element._scroll is { HasStretch: true } rootScroll)
        {
            var viewport = ScrollViewportRect(b.Element);
            _dc?.ClipRect(viewport);
            _hitClip = _hitClip.Intersect(viewport);
            return StretchContent(rootScroll, viewport);
        }
        var s = b.Style!;
        var outer = BoxPainter.OuterShape(s, b.Border);
        var inner = BoxPainter.InnerShape(outer, BoxPainter.GetBorderWidths(s, _scale));
        if (_dc is { } dc)
        {
            if (inner.IsRect) dc.ClipRect(inner.Rect);
            else ClipRoundRectLocal(dc, s, b);
        }
        _hitClip = _hitClip.Intersect(inner.Rect);
        if (_hitClip.IsEmpty) _hitClip = default;
        if (!inner.IsRect) _hitClipShape = inner;
        return b.Element._scroll is { HasStretch: true } c ? StretchContent(c, inner.Rect) : Matrix3x2.Identity;
    }

    /// <summary>
    /// 圆角的内边距盒裁剪在盒局部坐标中构造（与 <see cref="BoxPainter"/> 的装饰相同）：裁剪蒙版的抗锯齿边缘不随盒的绝对位置舍入。
    /// 裁剪要留在调用方的状态里，所以不用 Save / Restore，而是平移回来（设备空间的整数增量精确抵消）。
    /// </summary>
    void ClipRoundRectLocal(DrawingContext dc, ComputedStyle s, RenderBox b)
    {
        var border = b.Border;
        var inner = BoxPainter.InnerShape(BoxPainter.OuterShape(s, new Rect(0, 0, border.Width, border.Height)), BoxPainter.GetBorderWidths(s, _scale));
        dc.Translate(border.X, border.Y);
        dc.ClipRoundRect(inner);
        dc.Translate(-border.X, -border.Y);
    }

    /// <summary>
    /// 脱离树序绘制的元素：沿包含块链向上，收集会裁剪它的祖先（static/relative 的包含块链是父元素；absolute 是最近的定位祖先；
    /// fixed 是视口，不受祖先裁剪），从外到内施加。只收集到当前裁剪作用域 <see cref="_clipScope"/> 为止（含作用域自身的溢出裁剪）：
    /// 作用域之外的裁剪已在合成作用域时施加。链在作用域之上落地时（绝对定位跳出了作用域）也就此停止——
    /// 这种情况下作用域没有被它跳过的外部裁剪（否则作用域已标记为逃逸，见 <see cref="ComputeClipEscapes"/>）。
    /// </summary>
    bool HasClipChain(RenderBox item)
    {
        if (!_treeHasOverflowClip && _root?.RootElement._scroll is not { HasStretch: true }) return false;
        var scope = _clipScope;
        var cur = item.Element;
        while (true)
        {
            var cs = cur.Render?.Style;
            if (cs is null || cs.Position == CssPosition.Fixed) return false;
            var next = cur.Parent;
            if (cs.Position == CssPosition.Absolute)
            {
                while (next is not null && (next.Render?.Style is not { } ns || ns.Position == CssPosition.Static))
                {
                    if (ReferenceEquals(next, scope)) return false;
                    next = next.Parent;
                }
            }
            if (next is null) return false;
            if (next.Render is { HasBox: true, Style: { } nextStyle } && ClipsScrollContent(next, nextStyle))
                return true;
            if (ReferenceEquals(next, scope)) return false;
            cur = next;
        }
    }

    void ApplyClipChain(RenderBox item)
    {
        var scope = _clipScope;
        var chain = _clipChain;
        chain.Clear();
        var cur = item.Element;
        while (true)
        {
            var cs = cur.Render?.Style;
            if (cs is null || cs.Position == CssPosition.Fixed) break;
            var next = cur.Parent;
            if (cs.Position == CssPosition.Absolute)
            {
                while (next is not null && (next.Render?.Style is not { } ns || ns.Position == CssPosition.Static))
                {
                    if (ReferenceEquals(next, scope))
                    {
                        next = null;
                        break;
                    }
                    next = next.Parent;
                }
            }
            if (next is null) break;
            if (next.Render is { HasBox: true, Style: { } nextStyle } && ClipsScrollContent(next, nextStyle))
                chain.Add(next);
            if (ReferenceEquals(next, scope)) break;
            cur = next;
        }
        for (int i = chain.Count - 1; i >= 0; i--) ClipToPaddingBox(chain[i].Render!);
        chain.Clear();
    }

    // ------------------------------------------------------------ 命中测试

    Element? HitTestCore(Point p, bool ignorePointerEvents = false)
    {
        _hitQuery++;
        LastHitTestChecks = 0;
        if (MonotonicCullingEnabled && _hitMonotonicRanges.Count > 0)
            return HitTestSpan(0, _hits.Count, _hitMonotonicRanges.Count - 1, p, ignorePointerEvents);
        var hits = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_hits);
        for (int i = hits.Length - 1; i >= 0; i--)
        {
            LastHitTestChecks++;
            ref readonly var h = ref hits[i];
            if (h.PointerEventsNone && !ignorePointerEvents) continue;
            if (!HitsEntry(in h, p)) continue;
            if (!h.Element.IsAttached || !ReferenceEquals(h.Element.Root, _root)) continue;
            if (_has3DHits && h.Space is { Context3DId: > 0 })
                return ResolveHit3D(i, p, ignorePointerEvents);
            // 行内格式化：命中段落时细化到字符下方的行内元素（RenderPipeline.Inline.cs）
            return _inlineFormatting ? RefineInlineHit(in h, p) : h.Element;
        }
        return null;
    }

    /// <summary>
    /// 在 <c>preserve-3d</c> 3D 渲染上下文中按最近相机深度 <c>HitZ</c> 裁决命中（同深度保持后绘制者优先，确保子元素优先于父背景）。
    /// </summary>
    Element ResolveHit3D(int hitIndex, Point p, bool ignorePointerEvents)
    {
        var hits = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_hits);
        var best = hits[hitIndex];
        int ctxId = best.Space!.Context3DId;
        float bestZ = GetHitZForContext(best.Space!, ctxId);
        for (int j = hitIndex - 1; j >= 0; j--)
        {
            ref readonly var h = ref hits[j];
            if (h.Space is not { } sp || !BelongsTo3DContext(sp, ctxId)) break;
            LastHitTestChecks++;
            if (h.PointerEventsNone && !ignorePointerEvents) continue;
            if (!HitsEntry(in h, p)) continue;
            if (!h.Element.IsAttached || !ReferenceEquals(h.Element.Root, _root)) continue;
            float z = GetHitZForContext(sp, ctxId);
            if (z > bestZ + 1e-4f)
            {
                bestZ = z;
                best = h;
            }
        }
        return _inlineFormatting ? RefineInlineHit(in best, p) : best.Element;
    }

    static bool BelongsTo3DContext(HitSpace space, int ctxId)
    {
        for (var s = space; s is not null; s = s.Parent)
            if (s.Context3DId == ctxId) return true;
        return false;
    }

    static float GetHitZForContext(HitSpace space, int ctxId)
    {
        for (var s = space; s is not null; s = s.Parent)
            if (s.Context3DId == ctxId && s.HasInverse3D) return s.HitZ;
        return space.HitZ;
    }

    /// <summary>
    /// 在 <see cref="_hits"/>[<paramref name="start"/>..<paramref name="end"/>) 中逆序命中测试：
    /// 遇到单调容器区间时按主轴坐标二分定位包含点 <paramref name="p"/> 的窄区间（O(log K)），跳过所有不覆盖 <paramref name="p"/> 的兄弟项。
    /// </summary>
    Element? HitTestSpan(int start, int end, int maxRangeIdx, Point p, bool ignorePointerEvents)
    {
        var ranges = _hitMonotonicRanges;
        var runs = _hitRuns;
        int r = maxRangeIdx;
        int i = end - 1;
        while (i >= start)
        {
            while (r >= 0 && ranges[r].HitEnd > i + 1) r--;
            if (r >= 0 && ranges[r].HitEnd - 1 == i && ranges[r].HitStart >= start)
            {
                var mr = ranges[r];
                float coord = mr.Axis == RenderBox.MonotonicVertical ? p.Y : p.X;

                // 二分查找最后一个 Min <= coord 的子项；其后所有子项满足 Min > coord，必不命中
                int lo = mr.RunStart, hi = mr.RunEnd;
                while (lo < hi)
                {
                    int mid = lo + ((hi - lo) >> 1);
                    if (runs[mid].Min <= coord) lo = mid + 1;
                    else hi = mid;
                }
                int last = lo - 1;

                bool hasInner = r > 0 && ranges[r - 1].HitEnd > mr.HitStart;
                for (int k = last; k >= mr.RunStart; k--)
                {
                    var run = runs[k];
                    // Max 同样单调不减：一旦 run.Max <= coord，更前面的所有子项也满足 Max <= coord，必不命中
                    if (run.Max <= coord) break;
                    if (hasInner)
                    {
                        int innerR = FindRangeAtOrBefore(r - 1, run.HitEnd);
                        if (innerR >= 0 && ranges[innerR].HitStart >= run.HitStart)
                        {
                            var nested = HitTestSpan(run.HitStart, run.HitEnd, innerR, p, ignorePointerEvents);
                            if (nested is not null) return nested;
                            continue;
                        }
                    }
                    var hitsSpan = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_hits);
                    for (int j = run.HitEnd - 1; j >= run.HitStart; j--)
                    {
                        LastHitTestChecks++;
                        ref readonly var h = ref hitsSpan[j];
                        if (h.PointerEventsNone && !ignorePointerEvents) continue;
                        if (!HitsEntry(in h, p)) continue;
                        if (!h.Element.IsAttached || !ReferenceEquals(h.Element.Root, _root)) continue;
                        return _inlineFormatting ? RefineInlineHit(in h, p) : h.Element;
                    }
                }

                i = mr.HitStart - 1;
                r = hasInner ? FindRangeAtOrBefore(r - 1, mr.HitStart) : r - 1;
                continue;
            }

            LastHitTestChecks++;
            ref readonly var entry = ref System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_hits)[i];
            if ((!entry.PointerEventsNone || ignorePointerEvents)
                && HitsEntry(in entry, p)
                && entry.Element.IsAttached
                && ReferenceEquals(entry.Element.Root, _root))
            {
                if (_has3DHits && entry.Space is { Context3DId: > 0 })
                    return ResolveHit3D(i, p, ignorePointerEvents);
                return _inlineFormatting ? RefineInlineHit(in entry, p) : entry.Element;
            }
            i--;
        }
        return null;
    }

    /// <summary>在 <see cref="_hitMonotonicRanges"/>[0..maxIdx] 中二分查找最后一个 <c>HitEnd &lt;= limit</c> 的下标（无则 -1）。</summary>
    int FindRangeAtOrBefore(int maxIdx, int limit)
    {
        int lo = 0, hi = maxIdx + 1;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (_hitMonotonicRanges[mid].HitEnd <= limit) lo = mid + 1;
            else hi = mid;
        }
        return lo - 1;
    }

    /// <summary>
    /// 点（根空间）是否命中表项：先经表项所在空间链的逆变换与各层裁剪（含 clip-path），再在表项空间中检查形状与裁剪。
    /// 调用前 <see cref="_hitQuery"/> 要为本次查询递增（空间按它缓存变换后的点）。
    /// </summary>
    bool HitsEntry(in HitEntry h, Point p) => HitsEntry(in h, p, out _);

    bool HitsEntry(in HitEntry h, Point p, out Point local)
    {
        local = p;
        if (h.Space is { } space && !PassesSpaces(space, p, out local)) return false;
        if (!h.ShapeRect.Contains(local)) return false;
        ref readonly var clip = ref System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_hitClips)[h.ClipIndex];
        if (!clip.Clip.Contains(local)) return false;
        if (!clip.ClipShape.IsRect && !Contains(clip.ClipShape, local)) return false;
        if (h.RadiiIndex == 0) return true;
        ref readonly var r = ref System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_hitRadii)[h.RadiiIndex - 1];
        return ContainsRadii(h.ShapeRect, in r, local);
    }

    static bool ContainsRadii(Rect r, in HitRadii rr, Point p) =>
        InCorner(p, r.Left + rr.TopLeft.Width, r.Top + rr.TopLeft.Height, rr.TopLeft, -1, -1)
        && InCorner(p, r.Right - rr.TopRight.Width, r.Top + rr.TopRight.Height, rr.TopRight, 1, -1)
        && InCorner(p, r.Right - rr.BottomRight.Width, r.Bottom - rr.BottomRight.Height, rr.BottomRight, 1, 1)
        && InCorner(p, r.Left + rr.BottomLeft.Width, r.Bottom - rr.BottomLeft.Height, rr.BottomLeft, -1, 1);

    /// <summary>点是否在圆角矩形内（角上按椭圆判断）。</summary>
    static bool Contains(in RoundRect rr, Point p)
    {
        var r = rr.Rect;
        if (!r.Contains(p)) return false;
        if (rr.IsRect) return true;
        return InCorner(p, r.Left + rr.TopLeft.Width, r.Top + rr.TopLeft.Height, rr.TopLeft, -1, -1)
               && InCorner(p, r.Right - rr.TopRight.Width, r.Top + rr.TopRight.Height, rr.TopRight, 1, -1)
               && InCorner(p, r.Right - rr.BottomRight.Width, r.Bottom - rr.BottomRight.Height, rr.BottomRight, 1, 1)
               && InCorner(p, r.Left + rr.BottomLeft.Width, r.Bottom - rr.BottomLeft.Height, rr.BottomLeft, -1, 1);
    }

    static bool InCorner(Point p, float cx, float cy, Size radius, int sx, int sy)
    {
        if (radius.Width <= 0 || radius.Height <= 0) return true;
        float dx = p.X - cx, dy = p.Y - cy;
        if (dx * sx <= 0 || dy * sy <= 0) return true; // 不在该角的象限内
        float nx = dx / radius.Width, ny = dy / radius.Height;
        return nx * nx + ny * ny <= 1;
    }

    sealed class PipelineHitTester : HitTester
    {
        readonly RenderPipeline _p;

        public PipelineHitTester(RenderPipeline p) => _p = p;

        public override Element? HitTest(Point position) => _p.HitTestCore(position);
    }
}
