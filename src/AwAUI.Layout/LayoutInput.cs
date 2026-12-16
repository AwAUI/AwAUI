namespace AwAUI.Layout;

internal enum RunMode : byte
{
    /// <summary>只求边框盒尺寸（以及按需的基线），不写入子节点位置。</summary>
    ComputeSize,
    /// <summary>完整布局：确定尺寸并写入所有子孙的位置与尺寸。</summary>
    PerformLayout,
}

internal enum SizingMode : byte
{
    /// <summary>应用节点自身的 width/height/min/max/aspect-ratio。</summary>
    Inherent,
    /// <summary>忽略节点自身的尺寸属性，只求内容决定的尺寸（自动最小尺寸、固有尺寸关键字的求值）。</summary>
    Content,
}

/// <summary>
/// 一次节点计算的输入（约束下传）。尺寸均为边框盒尺度，NaN 表示不确定。
/// 可用空间是给节点外边距盒的。整个结构即缓存键。
/// </summary>
internal struct LayoutInput
{
    public float KnownWidth, KnownHeight;
    /// <summary>包含块尺寸（百分比基准）。</summary>
    public float ParentWidth, ParentHeight;
    float _availW, _availH;
    // bits 0-1: AvailableWidth.Kind, bits 2-3: AvailableHeight.Kind,
    // bit 4: Mode (PerformLayout), bit 5: Sizing (Content),
    // bit 6: RequestBaseline, bit 7: RequestLastBaseline, bit 8: WidthOnly
    ushort _flags;

    const ushort ModeMask = 1 << 4;
    const ushort SizingMask = 1 << 5;
    const ushort ReqBaselineMask = 1 << 6;
    const ushort ReqLastBaselineMask = 1 << 7;
    const ushort WidthOnlyMask = 1 << 8;
    internal const ushort OutputHasLastBaselineMask = 1 << 9;

    internal bool OutputHasLastBaseline
    {
        readonly get => (_flags & OutputHasLastBaselineMask) != 0;
        set => _flags = value ? (ushort)(_flags | OutputHasLastBaselineMask) : (ushort)(_flags & ~OutputHasLastBaselineMask);
    }

    public AvailableSpace AvailableWidth
    {
        readonly get => FromParts((AvailableSpaceKind)(_flags & 3), _availW);
        set { _availW = value.Value; _flags = (ushort)((_flags & ~3) | ((int)value.Kind & 3)); }
    }

    public AvailableSpace AvailableHeight
    {
        readonly get => FromParts((AvailableSpaceKind)((_flags >> 2) & 3), _availH);
        set { _availH = value.Value; _flags = (ushort)((_flags & ~(3 << 2)) | (((int)value.Kind & 3) << 2)); }
    }

    static AvailableSpace FromParts(AvailableSpaceKind kind, float value) => kind switch
    {
        AvailableSpaceKind.Definite => AvailableSpace.Definite(value),
        AvailableSpaceKind.MinContent => AvailableSpace.MinContent,
        _ => AvailableSpace.MaxContent,
    };

    public RunMode Mode
    {
        readonly get => (_flags & ModeMask) != 0 ? RunMode.PerformLayout : RunMode.ComputeSize;
        set => _flags = value == RunMode.PerformLayout ? (ushort)(_flags | ModeMask) : (ushort)(_flags & ~ModeMask);
    }

    public SizingMode Sizing
    {
        readonly get => (_flags & SizingMask) != 0 ? SizingMode.Content : SizingMode.Inherent;
        set => _flags = value == SizingMode.Content ? (ushort)(_flags | SizingMask) : (ushort)(_flags & ~SizingMask);
    }

    public bool RequestBaseline
    {
        readonly get => (_flags & ReqBaselineMask) != 0;
        set => _flags = value ? (ushort)(_flags | ReqBaselineMask) : (ushort)(_flags & ~ReqBaselineMask);
    }

    /// <summary>
    /// 调用方需要最后一条基线（<see cref="LayoutOutput.LastBaseline"/>，行内块在行内排版中的基线，design/27 §3.4）。
    /// 只在求尺寸时有意义；块布局据此向所有在流子节点询问最后基线，叶子调用 <see cref="LayoutMeasure.GetLastBaseline"/>。
    /// </summary>
    public bool RequestLastBaseline
    {
        readonly get => (_flags & ReqLastBaselineMask) != 0;
        set => _flags = value ? (ushort)(_flags | ReqLastBaselineMask) : (ushort)(_flags & ~ReqLastBaselineMask);
    }

    /// <summary>
    /// 调用方只需要宽度（固有宽度查询：min/max-content 贡献、flex 基准尺寸等）。算法在宽度确定后立即返回，
    /// 输出的高度无意义（NaN）。这样固有宽度查询不会触发子孙的「按某个宽度求高度」布局，
    /// 否则每一层的内容尺寸上下文都会派生出一批新的已知宽度，缓存键随深度增长而失效，计算量呈指数增长。
    /// </summary>
    public bool WidthOnly
    {
        readonly get => (_flags & WidthOnlyMask) != 0;
        set => _flags = value ? (ushort)(_flags | WidthOnlyMask) : (ushort)(_flags & ~WidthOnlyMask);
    }

    public readonly bool IsPerform => (_flags & ModeMask) != 0;

    static bool Same(float a, float b) => a == b || (float.IsNaN(a) && float.IsNaN(b));

    /// <summary>除运行模式外完全相同（PerformLayout 的结果可以回答同键的 ComputeSize）。</summary>
    public readonly bool SameKey(in LayoutInput o)
    {
        // 先排除可用空间类型 / 尺寸模式不匹配。已算出的基线可复用，完整结果也能回答只求宽度的查询。
        const int exact = 0x0F | SizingMask;
        const int baselines = ReqBaselineMask | ReqLastBaselineMask;
        if (((_flags ^ o._flags) & exact) != 0 || (o._flags & ~_flags & baselines) != 0 ||
            (_flags & ~o._flags & WidthOnlyMask) != 0) return false;

        return Same(KnownWidth, o.KnownWidth) && Same(KnownHeight, o.KnownHeight) &&
            Same(ParentWidth, o.ParentWidth) && Same(ParentHeight, o.ParentHeight) &&
            ((_flags & 3) != (int)AvailableSpaceKind.Definite || Same(_availW, o._availW)) &&
            (((_flags >> 2) & 3) != (int)AvailableSpaceKind.Definite || Same(_availH, o._availH));
    }

    public readonly bool SameAs(in LayoutInput o) => Mode == o.Mode && SameKey(o) && RequestBaseline == o.RequestBaseline
        && RequestLastBaseline == o.RequestLastBaseline;
}

/// <summary>一次节点计算的输出（尺寸上报）。</summary>
internal struct LayoutOutput
{
    public float Width, Height;
    /// <summary>第一条基线到边框盒顶部的距离，没有时为 NaN。</summary>
    public float Baseline;

    /// <summary>
    /// 最后一条基线到边框盒顶部的距离（只在 <see cref="HasLastBaseline"/> 时有效，见 <see cref="LayoutInput.RequestLastBaseline"/>）。
    /// </summary>
    public float LastBaseline;
    public bool HasLastBaseline;

    public LayoutOutput(float width, float height, float baseline)
    {
        Width = width;
        Height = height;
        Baseline = baseline;
        LastBaseline = float.NaN;
        HasLastBaseline = false;
    }

    /// <summary>最后基线；没有单独计算时取第一条基线（flex、网格、表格的基线集合只提供第一条）。</summary>
    public readonly float Last => HasLastBaseline ? LastBaseline : Baseline;
}

internal struct CacheEntry
{
    public LayoutInput Input;
    public float Width, Height, Baseline, LastBaseline;

    public CacheEntry(in LayoutInput input, in LayoutOutput output)
    {
        Input = input;
        Input.OutputHasLastBaseline = output.HasLastBaseline;
        Width = output.Width;
        Height = output.Height;
        Baseline = output.Baseline;
        LastBaseline = output.LastBaseline;
    }

    public readonly LayoutOutput Output => new()
    {
        Width = Width,
        Height = Height,
        Baseline = Baseline,
        LastBaseline = LastBaseline,
        HasLastBaseline = Input.OutputHasLastBaseline,
    };
}

/// <summary>节点样式尺寸解析结果（边框盒尺度）。</summary>
internal struct StyleSizes
{
    /// <summary>未经 min/max 钳制的 width/height，auto 或不确定时为 NaN。</summary>
    public float Width, Height;
    /// <summary>不小于 padding + border；auto 为 padding + border。</summary>
    public float MinWidth, MinHeight;
    /// <summary>none 为正无穷。</summary>
    public float MaxWidth, MaxHeight;
    /// <summary><see cref="Height"/> 是由确定的宽度经 aspect-ratio 推出的（用于非替换元素的自动最小高度）。</summary>
    public bool HeightFromRatio;

    public readonly float ClampedWidth => float.IsNaN(Width) ? float.NaN : LayoutMath.Clamp(Width, MinWidth, MaxWidth);
    public readonly float ClampedHeight => float.IsNaN(Height) ? float.NaN : LayoutMath.Clamp(Height, MinHeight, MaxHeight);

    public static StyleSizes Unconstrained(float pbW, float pbH) => new()
    {
        Width = float.NaN,
        Height = float.NaN,
        MinWidth = pbW,
        MinHeight = pbH,
        MaxWidth = float.PositiveInfinity,
        MaxHeight = float.PositiveInfinity,
    };
}

internal static class LayoutMath
{
    /// <summary>CSS 的钳制顺序：先 max 后 min（min 胜出）。</summary>
    public static float Clamp(float v, float min, float max) => System.Math.Max(min, System.Math.Min(v, max));

    public static float Or(float a, float b) => float.IsNaN(a) ? b : a;

    public static bool IsDef(float v) => !float.IsNaN(v);

    /// <summary>
    /// 长度的绝对值上限（逻辑像素）。样式与测量给出的有限长度都被钳制到这个范围，
    /// 使「大量子节点的尺寸求和」「伸缩因子 × 基准尺寸」等中间量不会溢出为无穷并进一步产生 NaN。
    /// </summary>
    public const float MaxLength = 1e9f;

    /// <summary>伸缩因子（flex-grow / flex-shrink）的上限，理由同 <see cref="MaxLength"/>。</summary>
    public const float MaxFactor = 1e9f;

    /// <summary>把有限值钳制到 ±<see cref="MaxLength"/>；NaN 与无穷原样返回（由调用方按 auto / 0 处理）。</summary>
    public static float Lim(float v) =>
        float.IsInfinity(v) ? v : v > MaxLength ? MaxLength : v < -MaxLength ? -MaxLength : v;
}
