using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace AwAUI.Layout;

/// <summary>
/// 布局树节点。UI 元素树中每个元素持有一个（design/05「布局」）：保存输入样式、有序子节点、可选的叶子测量，
/// 以及上一次布局的结果与缓存。
/// <para>
/// 结构或样式变化时自动标脏；叶子内容（文本、图片）变化时由持有者调用 <see cref="MarkDirty"/>。
/// 脏标记沿父链上传到根，布局时干净子树按约束命中缓存，不会重新测量。
/// </para>
/// <para>非线程安全：一棵树只能在一个线程上修改与布局。</para>
/// </summary>
public sealed class LayoutNode
{
    static readonly List<LayoutNode> s_noChildren = new(0);

    LayoutStyle _style = LayoutStyle.Default;  // 默认样式不引用包含块尺寸，_basisFlags 初值 0 与之一致
    LayoutNode? _parent;
    List<LayoutNode> _children = s_noChildren;
    LayoutMeasure? _measure;

    // ---- 脏标记、缓存计数与标志位全部压缩在单个 uint 中（节省 ~16 B/节点） ----
    // bit 0: IsDirty, bit 1: Hidden, bit 2: EscValid, bit 3: EscAbs, bit 4: EscFixed,
    // bit 5: HasFinal, bit 6: GeometryDirty, bit 7: HasOwnSize, bits 8-9: BasisFlags,
    // bits 10-11: MCount (0..3), bits 12-15: CacheCount (0..6), bits 16-19: CacheNext (0..5),
    // bit 20: SubtreeNeedsRound, bit 21: SubtreeHasGeometryDirty, bit 22: SingleLeafWidthChanged,
    // bits 23-24: validated single-item flex container / leaf styles
    uint _flags = FlagDirty | FlagSubtreeNeedsRound;
    const uint FlagDirty = 1u << 0;
    const uint FlagHidden = 1u << 1;
    const uint FlagEscValid = 1u << 2;
    const uint FlagEscAbs = 1u << 3;
    const uint FlagEscFixed = 1u << 4;
    const uint FlagHasFinal = 1u << 5;
    const uint FlagGeometryDirty = 1u << 6;
    const uint FlagHasOwnSize = 1u << 7;
    const uint FlagSubtreeNeedsRound = 1u << 20;
    const uint FlagSubtreeHasGeometryDirty = 1u << 21;
    const uint FlagSingleLeafWidthChanged = 1u << 22;
    const uint FlagSingleFlexContainer = 1u << 23;
    const uint FlagSingleFlexLeaf = 1u << 24;

    // 只记本节点的样式条件。换父、增删兄弟、测量约束及几何仍逐次检查。
    internal bool HasSingleFlexContainerStyle => (_flags & FlagSingleFlexContainer) != 0;
    internal bool HasSingleFlexLeafStyle => (_flags & FlagSingleFlexLeaf) != 0;
    internal void NoteSingleFlexContainerStyle() => _flags |= FlagSingleFlexContainer;
    internal void NoteSingleFlexLeafStyle() => _flags |= FlagSingleFlexLeaf;
    void RefreshStyleFlags()
    {
        _flags &= ~(FlagSingleFlexContainer | FlagSingleFlexLeaf);
        _basisFlags = ComputeBasisFlags(_style);
        _hasOwnSize = ComputeHasOwnSize(_style);
    }

    internal bool _isDirty { get => (_flags & FlagDirty) != 0; set => _flags = value ? _flags | FlagDirty : _flags & ~FlagDirty; }
    internal bool _hidden { get => (_flags & FlagHidden) != 0; set => _flags = value ? _flags | FlagHidden : _flags & ~FlagHidden; }
    internal bool _escValid { get => (_flags & FlagEscValid) != 0; set => _flags = value ? _flags | FlagEscValid : _flags & ~FlagEscValid; }
    internal bool _escAbs { get => (_flags & FlagEscAbs) != 0; set => _flags = value ? _flags | FlagEscAbs : _flags & ~FlagEscAbs; }
    internal bool _escFixed { get => (_flags & FlagEscFixed) != 0; set => _flags = value ? _flags | FlagEscFixed : _flags & ~FlagEscFixed; }
    internal bool _hasFinal { get => (_flags & FlagHasFinal) != 0; set => _flags = value ? _flags | FlagHasFinal : _flags & ~FlagHasFinal; }
    internal bool _geometryDirty { get => (_flags & FlagGeometryDirty) != 0; set => _flags = value ? _flags | FlagGeometryDirty : _flags & ~FlagGeometryDirty; }
    internal bool _hasOwnSize { get => (_flags & FlagHasOwnSize) != 0; set => _flags = value ? _flags | FlagHasOwnSize : _flags & ~FlagHasOwnSize; }
    internal bool _subtreeNeedsRound
    {
        get => (_flags & FlagSubtreeNeedsRound) != 0;
        set => _flags = value ? (_flags | FlagSubtreeNeedsRound) & ~FlagSingleLeafWidthChanged
            : _flags & ~(FlagSubtreeNeedsRound | FlagSingleLeafWidthChanged);
    }
    internal bool SingleLeafWidthChanged => (_flags & FlagSingleLeafWidthChanged) != 0;

    // 在干净的单项 Flex 容器上只登记一次。普通布局、脏标记和下一次取整都会清除此提示。
    internal void NoteSingleLeafWidthChange(LayoutNode leaf)
    {
        if (!_subtreeNeedsRound && !leaf._subtreeNeedsRound)
            _flags |= FlagSubtreeNeedsRound | FlagSingleLeafWidthChanged;
        else
            _subtreeNeedsRound = true;
        leaf._subtreeNeedsRound = true;
    }
    internal bool _subtreeHasGeometryDirty { get => (_flags & FlagSubtreeHasGeometryDirty) != 0; set => _flags = value ? _flags | FlagSubtreeHasGeometryDirty : _flags & ~FlagSubtreeHasGeometryDirty; }
    internal byte _basisFlags { get => (byte)((_flags >> 8) & 3u); set => _flags = (_flags & ~(3u << 8)) | (((uint)value & 3u) << 8); }
    internal int _mCount { get => (int)((_flags >> 10) & 3u); set => _flags = (_flags & ~(3u << 10)) | (((uint)value & 3u) << 10); }
    internal int _cacheCount { get => (int)((_flags >> 12) & 0xFu); set => _flags = (_flags & ~(0xFu << 12)) | (((uint)value & 0xFu) << 12); }
    internal int _cacheNext { get => (int)((_flags >> 16) & 0xFu); set => _flags = (_flags & ~(0xFu << 16)) | (((uint)value & 0xFu) << 16); }

    internal CacheEntry[]? _cache;
    internal LayoutInput _finalInput;
    // Definite 经 AvailableSpace.Definite 归一化到非负区间，负值可无损表示两种固有尺寸。
    // 每槽用 8 B 键替代 16 B 的 MeasureConstraints，保留三次测量结果与原有淘汰顺序。
    internal readonly struct MeasureKey(in MeasureConstraints constraints)
    {
        readonly float _width = Encode(constraints.Width);
        readonly float _height = Encode(constraints.Height);

        static float Encode(AvailableSpace space) => space.Kind switch
        {
            AvailableSpaceKind.Definite => space.Value,
            AvailableSpaceKind.MinContent => -1,
            _ => -2,
        };

        public bool Matches(in MeasureKey other) => _width == other._width && _height == other._height;
    }

    MeasureKey _mk0, _mk1, _mk2;
    Size _mv0, _mv1, _mv2;

    // ---- 样式是否引用包含块尺寸（百分比/calc/fit-content）；不引用时缓存键忽略对应的包含块尺寸 ----
    internal const byte UsesParentWidth = 1, UsesParentHeight = 2;

    static bool Pct(DimensionKind k) => k is DimensionKind.Percent or DimensionKind.Calc or DimensionKind.CalcSize;

    static byte ComputeBasisFlags(LayoutStyle s)
    {
        bool w = Pct(s.Width.Kind) || Pct(s.MinWidth.Kind) || Pct(s.MaxWidth.Kind) ||
                 s.Width.Kind == DimensionKind.FitContent || s.MinWidth.Kind == DimensionKind.FitContent ||
                 s.MaxWidth.Kind == DimensionKind.FitContent ||
                 Pct(s.Padding.Left.Kind) || Pct(s.Padding.Right.Kind) || Pct(s.Padding.Top.Kind) || Pct(s.Padding.Bottom.Kind) ||
                 Pct(s.Margin.Left.Kind) || Pct(s.Margin.Right.Kind) || Pct(s.Margin.Top.Kind) || Pct(s.Margin.Bottom.Kind);
        bool h = Pct(s.Height.Kind) || Pct(s.MinHeight.Kind) || Pct(s.MaxHeight.Kind);
        // 宽高比会把一个轴的百分比传递到另一个轴
        if (s.AspectRatio is not null && (w || h)) w = h = true;
        // 表格包装盒把包含块尺寸原样传给表格盒（表格的百分比宽高相对包装盒的包含块）
        if (s.Display == Display.TableWrapper) w = h = true;
        return (byte)((w ? UsesParentWidth : 0) | (h ? UsesParentHeight : 0));
    }

    static bool ComputeHasOwnSize(LayoutStyle s) =>
        !s.Width.IsAuto || !s.Height.IsAuto || !s.MinWidth.IsAuto || !s.MinHeight.IsAuto
        || !s.MaxWidth.IsAuto || !s.MaxHeight.IsAuto || s.AspectRatio is not null
        || s.Display == Display.TableWrapper;

    // ---- 结果 ----
    internal float _x, _y, _w, _h;
    internal float _baseline = float.NaN;
    internal float _scrollW, _scrollH;
    internal BoxEdges _margin, _padding, _border;

    // ---- 只有部分节点用到的状态（绝对定位的静态位置、网格包含块、表格单元格、DevTools 的轨道）放在按需分配的附加对象里：
    //      多数节点（普通块、flex 项目、文本叶子）从不写入它们，原来每个节点都常驻约 100 字节。
    //      下面的属性保持原来的字段名与读写方式：读取时没有附加对象即为默认值，写入默认值不分配 ----
    LayoutNodeExtra? _extra;

    LayoutNodeExtra Extra => _extra ??= new LayoutNodeExtra();

    /// <summary>+0（按位为零）：写入它等同于默认值，不必分配附加对象（-0 仍按值保存，结果逐位不变）。</summary>
    static bool IsPositiveZero(float v) => v == 0 && 1 / v > 0;

    // ---- 绝对定位的静态位置：相对盒父节点边框盒的矩形 + 每轴对齐（0 起始、1 居中、2 末端） ----
    internal float _staticX { get => _extra?.StaticX ?? 0; set { if (_extra is not null || !IsPositiveZero(value)) Extra.StaticX = value; } }
    internal float _staticY { get => _extra?.StaticY ?? 0; set { if (_extra is not null || !IsPositiveZero(value)) Extra.StaticY = value; } }
    internal float _staticW { get => _extra?.StaticW ?? 0; set { if (_extra is not null || !IsPositiveZero(value)) Extra.StaticW = value; } }
    internal float _staticH { get => _extra?.StaticH ?? 0; set { if (_extra is not null || !IsPositiveZero(value)) Extra.StaticH = value; } }
    internal byte _staticAlignX { get => _extra?.StaticAlignX ?? 0; set { if (_extra is not null || value != 0) Extra.StaticAlignX = value; } }
    internal byte _staticAlignY { get => _extra?.StaticAlignY ?? 0; set { if (_extra is not null || value != 0) Extra.StaticAlignY = value; } }

    // ---- 绝对定位的网格子节点：网格容器为包含块时的网格区域（网格容器边框盒坐标），由网格的完整布局写入 ----
    internal LayoutNode? _gridCbOwner { get => _extra?.GridCbOwner; set { if (_extra is not null || value is not null) Extra.GridCbOwner = value; } }
    internal float _gridCbX { get => _extra?.GridCbX ?? 0; set { if (_extra is not null || !IsPositiveZero(value)) Extra.GridCbX = value; } }
    internal float _gridCbY { get => _extra?.GridCbY ?? 0; set { if (_extra is not null || !IsPositiveZero(value)) Extra.GridCbY = value; } }
    internal float _gridCbW { get => _extra?.GridCbW ?? 0; set { if (_extra is not null || !IsPositiveZero(value)) Extra.GridCbW = value; } }
    internal float _gridCbH { get => _extra?.GridCbH ?? 0; set { if (_extra is not null || !IsPositiveZero(value)) Extra.GridCbH = value; } }

    // ---- 表格单元格：内容的纵向偏移（vertical-align），由表格的完整布局在布局单元格之前写入 ----
    internal float _cellShift { get => _extra?.CellShift ?? 0; set { if (_extra is not null || !IsPositiveZero(value)) Extra.CellShift = value; } }

    // ---- 折叠边框模型（border-collapse: collapse）：单元格布局用的边框宽度（所在格线胜出边框宽度的一半），由表格在测量单元格之前写入；
    //      表格的格线与各段胜出的边框（供绘制）。见 LayoutEngine.TableCollapse.cs ----
    internal BoxEdges _collapsedBorder { get => _extra?.CollapsedBorder ?? default; set => Extra.CollapsedBorder = value; }
    internal bool _hasCollapsedBorder { get => _extra?.HasCollapsedBorder ?? false; set { if (_extra is not null || value) Extra.HasCollapsedBorder = value; } }
    internal TableCollapsedBorders? _collapsedBorders { get => _extra?.CollapsedBorders; set { if (_extra is not null || value is not null) Extra.CollapsedBorders = value; } }

    // ---- 单元格跨越了 visibility: collapse 的行 / 列（尺寸被缩短，内容应裁剪到单元格），由表格的完整布局写入 ----
    internal bool _tableCellClipped { get => _extra?.TableCellClipped ?? false; set { if (_extra is not null || value) Extra.TableCellClipped = value; } }

    // ---- 像素对齐结果 ----
    internal float _snapX, _snapY, _snapW, _snapH;
    internal float _roundAbsX = float.NaN, _roundAbsY = float.NaN, _roundScale;
    /// <summary>上次像素对齐时内容盒相对边框盒的内缩（边框 + 内边距），用于 <see cref="GeometryDirty"/>。</summary>
    internal BoxEdges _roundInsets;

    /// <summary>
    /// 本次像素对齐后，本节点子树内是否有对齐边框盒（相对父盒）或内容盒的内缩（边框 + 内边距）发生变化。
    /// 由 <see cref="LayoutEngine.RoundToPixels"/> 每轮布局重新计算：为 false 的子树在父元素没有整体平移时，
    /// 绝对几何与上一帧完全相同，帧管线可以整棵跳过它。
    /// </summary>
    public bool GeometryDirty => _geometryDirty;

    /// <summary>本节点子树内是否有仅局部重排、尚未完成设备像素对齐的节点。</summary>
    public bool SubtreeNeedsRound => _subtreeNeedsRound;

    // ---- 最近一次完整布局使用的轨道（逻辑像素；不含间距）----
    // 供 DevTools 的布局网格叠加（Layout.getLayoutInfo / Overlay.setShowOptions）读取。不参与缓存键，也不改变增量布局的判定：
    // 只在真正执行完整布局时覆盖，下一次完整布局可以复用存储。只记录实际有轨道的方向：flex 容器只写主轴
    // （row -> X，column -> Y），grid 容器写两轴。
    internal IReadOnlyList<float>? _usedTracksX { get => _extra?.UsedTracksX; set { if (_extra is not null || value is not null) Extra.UsedTracksX = value; } }
    internal IReadOnlyList<float>? _usedTracksY { get => _extra?.UsedTracksY; set { if (_extra is not null || value is not null) Extra.UsedTracksY = value; } }
    // 各轨道起点（相对容器内容盒左上角），与 _usedTracksX / _usedTracksY 的下标一一对应。
    internal IReadOnlyList<float>? _usedTrackPositionsX { get => _extra?.UsedTrackPositionsX; set { if (_extra is not null || value is not null) Extra.UsedTrackPositionsX = value; } }
    internal IReadOnlyList<float>? _usedTrackPositionsY { get => _extra?.UsedTrackPositionsY; set { if (_extra is not null || value is not null) Extra.UsedTrackPositionsY = value; } }

    // 固定轨道数时直接使用数组；长度改变后才启用带容量的缓冲区。
    // 写入前设置逻辑长度，避免对外暴露上一次布局的尾部。
    internal static IReadOnlyList<float> PrepareTracks(IReadOnlyList<float>? previous, int count, out Span<float> values)
    {
        if (previous is float[] array && array.Length == count)
        {
            values = array;
            return array;
        }
        if (previous is null || count == 0)
        {
            var initial = count == 0 ? Array.Empty<float>() : new float[count];
            values = initial;
            return initial;
        }

        // 大网格缩小后释放峰值容量。返回的 Span 只在本次记录期间写入，不跨越扩容。
        if (previous is not List<float> buffer || (buffer.Capacity > 1024 && buffer.Capacity / 4 > count))
            buffer = [with(capacity: count)];
        CollectionsMarshal.SetCount(buffer, count);
        values = CollectionsMarshal.AsSpan(buffer);
        return buffer;
    }

    public LayoutNode() { }

    public LayoutNode(LayoutStyle style)
    {
        _style = style ?? throw new ArgumentNullException(nameof(style));
        RefreshStyleFlags();
    }

    /// <summary>持有者（通常是 UI 元素）的反向引用，引擎不使用。</summary>
    public object? Owner { get; set; }

    /// <summary>输入样式。设置为不相等的样式时标脏。</summary>
    public LayoutStyle Style
    {
        get => _style;
        set
        {
            if (value is null) throw new ArgumentNullException(nameof(value));
            if (ReferenceEquals(value, _style)) return;
            bool changed = !value.Equals(_style);
            _style = value;
            RefreshStyleFlags();
            if (changed) MarkDirty();
        }
    }

    /// <summary>帧管线独占的动画尺寸缓存。首帧分离布局样式，此后仅在映射被替换时重新分离。</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public struct AnimatedSize
    {
        internal LayoutStyle? Owned;
    }

    /// <summary>仅用于独占布局树的帧管线。缓存生效期间，Style 是借用的实时值，不可作为快照或共享给其他节点。</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public void SetAnimatedSize(ref AnimatedSize cache, Dimension width, Dimension height)
    {
        if (_style.Width.Equals(width) && _style.Height.Equals(height)) return;
        if (!ReferenceEquals(cache.Owned, _style)) cache.Owned = _style = _style with { };
        _style.SetAnimatedSize(width, height);
        RefreshStyleFlags();
        MarkDirty();
    }

    /// <summary>
    /// 仅用于独占布局树的帧管线：原地更新动态内联样式修改的尺寸与 <c>Inset</c>（首帧分离一次 ~600 B <see cref="LayoutStyle"/> 副本，
    /// 后续帧零分配原地覆写）。返回值指示实际值是否发生变化；调用方可在 <paramref name="markDirty"/> 为 false 时配合
    /// <see cref="LayoutEngine.TryRelayoutCleanAbsoluteLeaf"/> 局部重排，失败再补调 <see cref="MarkDirty"/>。
    /// </summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public bool SetDynamicBox(
        ref LayoutStyle? owned,
        Dimension width, Dimension height,
        Dimension minWidth, Dimension minHeight,
        Dimension maxWidth, Dimension maxHeight,
        Edges<LengthPercentageAuto> inset,
        bool markDirty = true)
    {
        if (_style.Width.Equals(width) && _style.Height.Equals(height)
            && _style.MinWidth.Equals(minWidth) && _style.MinHeight.Equals(minHeight)
            && _style.MaxWidth.Equals(maxWidth) && _style.MaxHeight.Equals(maxHeight)
            && _style.Inset.Equals(inset))
            return false;
        if (!ReferenceEquals(owned, _style)) owned = _style = _style with { };
        _style.SetDynamicBox(width, height, minWidth, minHeight, maxWidth, maxHeight, inset);
        RefreshStyleFlags();
        if (markDirty) MarkDirty();
        return true;
    }

    /// <summary>叶子测量。非 null 时节点按叶子处理，子节点被忽略（布局结果为零）。</summary>
    public LayoutMeasure? Measure
    {
        get => _measure;
        set
        {
            if (ReferenceEquals(value, _measure)) return;
            _measure = value;
            MarkDirty();
        }
    }

    public LayoutNode? Parent => _parent;
    public int ChildCount => _children.Count;
    public LayoutNode GetChild(int index) => _children[index];
    internal List<LayoutNode> ChildList => _children;

    public void AddChild(LayoutNode child) => InsertChild(_children.Count, child);

    public void InsertChild(int index, LayoutNode child)
    {
        if (child is null) throw new ArgumentNullException(nameof(child));
        if (child._parent is not null) throw new InvalidOperationException("节点已有父节点，请先移除。");
        for (var p = this; p is not null; p = p._parent)
            if (ReferenceEquals(p, child)) throw new InvalidOperationException("不能把祖先节点加为子节点。");
        if (ReferenceEquals(_children, s_noChildren)) _children = new List<LayoutNode>(2);
        _children.Insert(index, child);
        child._parent = this;
        MarkDirty();
    }

    public void RemoveChildAt(int index)
    {
        var child = _children[index];
        _children.RemoveAt(index);
        child._parent = null;
        MarkDirty();
    }

    public bool RemoveChild(LayoutNode child)
    {
        int i = _children.IndexOf(child);
        if (i < 0) return false;
        RemoveChildAt(i);
        return true;
    }

    public void ClearChildren()
    {
        if (_children.Count == 0) return;
        foreach (var c in _children) c._parent = null;
        _children.Clear();
        MarkDirty();
    }

    /// <summary>上次布局后是否有影响本节点的变化。</summary>
    public bool IsDirty => _isDirty;

    /// <summary>
    /// 使本节点及所有祖先的布局缓存失效（叶子内容变化时调用）。代价为树深度；同级兄弟的缓存不受影响。
    /// </summary>
    public void MarkDirty()
    {
        _mCount = 0;
        for (var n = this; n is not null; n = n._parent)
        {
            n._isDirty = true;
            n._subtreeNeedsRound = true;
            n._cacheCount = 0;
            n._hasFinal = false;
            n._escValid = false;
        }
    }

    // ---------------- 布局结果 ----------------

    /// <summary>边框盒左上角相对父节点边框盒的 x（父节点为 display:contents 时，contents 节点自身位于 (0,0)）。</summary>
    public float X => _x;
    /// <summary>边框盒左上角相对父节点边框盒的 y。</summary>
    public float Y => _y;
    /// <summary>边框盒宽度。</summary>
    public float Width => _w;
    /// <summary>边框盒高度。</summary>
    public float Height => _h;
    /// <summary>边框盒（相对父节点边框盒）。</summary>
    public Rect BorderBox => new(_x, _y, _w, _h);
    /// <summary>已解析的外边距（含 auto 外边距分到的空间）。</summary>
    public BoxEdges Margin => _margin;
    public BoxEdges Padding => _padding;
    public BoxEdges Border => _border;

    /// <summary>内边距盒，相对自身边框盒。</summary>
    public Rect PaddingBox => new(_border.Left, _border.Top,
        Math.Max(0, _w - _border.Horizontal), Math.Max(0, _h - _border.Vertical));

    /// <summary>内容盒，相对自身边框盒。</summary>
    public Rect ContentBox => new(_border.Left + _padding.Left, _border.Top + _padding.Top,
        Math.Max(0, _w - _border.Horizontal - _padding.Horizontal), Math.Max(0, _h - _border.Vertical - _padding.Vertical));

    /// <summary>
    /// 可滚动溢出区域尺寸：从内边距盒左上角量起，覆盖内边距盒与所有子孙盒（溢出可见的子节点连同其溢出）
    /// 以及末端内边距。不小于内边距盒。
    /// </summary>
    public Size ScrollSize => new(_scrollW, _scrollH);

    /// <summary>
    /// 内容在行内起点一侧的最小横向偏移（相对边框盒左边缘，通常 ≤ 0）。LTR 的起点在左，向左的溢出不可滚到，
    /// 一般不需要它；RTL 的起点在右，向左溢出的内容才是行内末尾，滚动容器用 <c>ScrollSize.Width - InlineStartOverflow()</c>
    /// 得到完整的可滚动宽度。
    /// </summary>
    public float InlineStartOverflow()
    {
        float min = 0;
        var children = _children;
        for (int i = 0; i < children.Count; i++)
        {
            var c = children[i];
            if (c._hidden) continue;
            float x = c._x - c._margin.Left + c.InlineStartOverflow();
            if (x < min) min = x;
        }
        return min;
    }

    /// <summary>
    /// 折叠边框模型的表格（<see cref="LayoutStyle.BorderCollapse"/>）最近一次完整布局解决的格线边框；其他节点（含分离边框模型的表格、
    /// 已不再是表格的节点）为 null。
    /// </summary>
    public TableCollapsedBorders? CollapsedBorders => _style.Display == Display.Table ? _collapsedBorders : null;

    /// <summary>表格单元格跨越了 <c>visibility: collapse</c> 的行或列：尺寸已缩短，绘制时内容应裁剪到单元格（CSS 2.1 §17.5.5）。</summary>
    public bool TableCellClipped => _tableCellClipped;

    /// <summary>第一条基线到边框盒顶部的距离；没有基线时为 NaN。</summary>
    public float Baseline => _baseline;

    /// <summary><see cref="LayoutEngine.RoundToPixels"/> 之后的边框盒（相对父节点对齐后的边框盒）。</summary>
    public Rect SnappedBorderBox => new(_snapX, _snapY, _snapW, _snapH);

    /// <summary>
    /// 最近一次完整布局使用的 X 轴轨道尺寸（逻辑像素，不含间距）；不是 flex / grid 容器或尚未完成完整布局时为 null。
    /// 只读视图仅在下一次布局前有效，调用方不应修改。
    /// </summary>
    public IReadOnlyList<float>? UsedTracksX => _usedTracksX;

    /// <summary>最近一次完整布局使用的 Y 轴轨道尺寸（逻辑像素，不含间距）；含义同 <see cref="UsedTracksX"/>。</summary>
    public IReadOnlyList<float>? UsedTracksY => _usedTracksY;

    /// <summary>与 <see cref="UsedTracksX"/> 对应的各轨道起点（相对内容盒左边缘）；没有轨道数据时为 null。</summary>
    public IReadOnlyList<float>? UsedTrackPositionsX => _usedTrackPositionsX;

    /// <summary>与 <see cref="UsedTracksY"/> 对应的各轨道起点（相对内容盒上边缘）；没有轨道数据时为 null。</summary>
    public IReadOnlyList<float>? UsedTrackPositionsY => _usedTrackPositionsY;

    /// <summary>清除最近一次布局使用的轨道数据（布局不再是 flex / grid 容器时调用）。</summary>
    internal void ClearUsedTracks()
    {
        if (_extra is not { } x) return;
        x.UsedTracksX = x.UsedTracksY = null;
        x.UsedTrackPositionsX = x.UsedTrackPositionsY = null;
    }

    internal void ZeroLayout()
    {
        _x = _y = _w = _h = 0;
        _scrollW = _scrollH = 0;
        _baseline = float.NaN;
        _margin = _padding = _border = default;
    }

    // ---------------- 缓存 ----------------

    internal const int CacheSize = 6;

    /// <summary>
    /// 四槽覆盖固有尺寸及三个不同的视口宽度，避免第三种宽度引发整批节点扩容。
    /// </summary>
    internal const int InitialCacheSize = 4;

    internal bool TryGetCached(in LayoutInput input, out LayoutOutput output)
    {
        if (_hasFinal && _finalInput.SameKey(input))
        {
            output = new LayoutOutput(_w, _h, _baseline);
            return true;
        }
        var cache = _cache;
        int count = _cacheCount;
        for (int i = 0; i < count; i++)
        {
            if (cache![i].Input.SameKey(input))
            {
                output = cache[i].Output;
                return true;
            }
        }
        output = default;
        return false;
    }

    internal void StoreCache(in LayoutInput input, in LayoutOutput output)
    {
        int slot;
        int count = _cacheCount;
        if (count < CacheSize)
        {
            // 定宽测量叶子通常只缓存一次求高；遇到固有宽度、其他约束仍扩到完整容量。
            if (_cache is null) _cache = new CacheEntry[_measure is not null && !float.IsNaN(input.KnownWidth)
                && float.IsNaN(input.KnownHeight) && !input.WidthOnly ? 1 : InitialCacheSize];
            else if (count == _cache.Length) Array.Resize(ref _cache, CacheSize);
            slot = count;
            _cacheCount = count + 1;
        }
        else
        {
            slot = _cacheNext;
            _cacheNext = (slot + 1) % CacheSize;
        }
        _cache![slot] = new CacheEntry(input, output);
    }

    internal bool TryGetMeasured(in MeasureKey key, out Size size)
    {
        int count = _mCount;
        if (count > 0 && _mk0.Matches(key)) { size = _mv0; return true; }
        if (count > 1 && _mk1.Matches(key)) { size = _mv1; return true; }
        if (count > 2 && _mk2.Matches(key)) { size = _mv2; return true; }
        size = default;
        return false;
    }

    internal void StoreMeasured(in MeasureKey key, Size size)
    {
        // 最近使用的放在 0 号槽；3 槽内联缓存覆盖 min-content / max-content / definite-width 三探测且零额外堆分配
        _mk2 = _mk1; _mv2 = _mv1;
        _mk1 = _mk0; _mv1 = _mv0;
        _mk0 = key; _mv0 = size;
        int count = _mCount;
        if (count < 3) _mCount = count + 1;
    }

    public override string ToString() =>
        FormattableString.Invariant($"LayoutNode {_style.Display} [{_x}, {_y}, {_w}x{_h}]");
}

/// <summary><see cref="LayoutNode"/> 中只有部分节点用到的状态（按需分配）。各字段含义见 LayoutNode 中同名的属性。</summary>
sealed class LayoutNodeExtra
{
    public float StaticX, StaticY, StaticW, StaticH;
    public byte StaticAlignX, StaticAlignY;
    public LayoutNode? GridCbOwner;
    public float GridCbX, GridCbY, GridCbW, GridCbH;
    public float CellShift;
    public BoxEdges CollapsedBorder;
    public bool HasCollapsedBorder;
    public TableCollapsedBorders? CollapsedBorders;
    public bool TableCellClipped;
    public IReadOnlyList<float>? UsedTracksX, UsedTracksY;
    public IReadOnlyList<float>? UsedTrackPositionsX, UsedTrackPositionsY;
}
