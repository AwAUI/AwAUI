using System;
using AwAUI.Css.Values;

namespace AwAUI.Css.Cascade;

/// <summary>
/// 指定值 → 计算值（CSS Cascade 4 §4.4）：相对长度换算为 px（百分比与含百分比的 calc 保留到布局），
/// <c>font-size</c> 相对父元素，<c>line-height</c> 的数保留为数，<c>currentColor</c> 保留为关键字，
/// <c>light-dark()</c> 按元素的 used color-scheme 选定分支。
/// 同一实例在一次解析中复用，不是线程安全的。
/// </summary>
internal sealed class StyleComputer
{
    public StyleComputer(CssEnvironment environment)
    {
        Environment = environment;
        _scheme = new SchemeSource(this);
        _metrics = new MetricsSource(this);
    }

    public CssEnvironment Environment { get; }

    /// <summary>父元素样式；构造初始样式时为 null。</summary>
    public ComputedStyle? Parent { get; private set; }

    /// <summary>本元素当前的字体大小（em 的基准）：计算 <c>font-size</c> 之前等于父元素的字体大小。</summary>
    public double FontSize { get; set; }

    /// <summary>rem 的基准。</summary>
    public double RootFontSize { get; set; }

    /// <summary>计算 font-size 本身时 rem 的基准（根元素上为初始字体大小）。</summary>
    double _rootFontSizeForFontSize;

    public ComputedStyleFlags Flags { get; set; }

    /// <summary>正在计算的元素（伪元素时为原始元素）：<c>content</c> 中的 <c>attr()</c> 读取它的属性。</summary>
    public Selectors.StyleElement? Element { get; set; }

    /// <summary>本次计算是否读取了元素本身（<c>content</c> 按元素求值）：结果因此不只取决于匹配到的声明与父样式。</summary>
    public bool UsedElement { get; set; }

    /// <summary>容器查询长度单位的基准来源（由级联按元素设置）。</summary>
    public ContainerLengthSource? Containers { get; set; }

    public void Begin(ComputedStyle? parent, bool isRoot)
    {
        Parent = parent;
        UsedElement = false;
        UsedRootFontMetrics = false;
        double initial = Environment.DefaultFontSize;
        FontSize = parent?.FontSize ?? initial;
        if (isRoot || parent is null)
        {
            _rootFontSizeForFontSize = initial;
            RootFontSize = initial;
        }
        else
        {
            _rootFontSizeForFontSize = parent.RootFontSize;
            RootFontSize = parent.RootFontSize;
        }
        LineHeight = parent is null ? double.NaN : parent.LineHeight.Resolve(parent.FontSize);
        RootLineHeight = parent is null || isRoot ? double.NaN : parent.RootLineHeight;
        Flags = ComputedStyleFlags.None;
        ColorScheme = parent?.ColorScheme ?? CssColorScheme.Normal;
        // 字体度量：font-size 中的 ex 等相对父元素的字体；根元素上的根单位相对初始字体（与 rem 相同）
        if (parent is null)
        {
            _family = null;
            _weight = 400;
            _style = CssFontStyle.Normal;
        }
        else
        {
            _family = parent.FontFamily;
            _weight = parent.FontWeight;
            _style = parent.FontStyle;
        }
        _rootFamily = null;
        _rootWeight = 400;
        _rootStyle = CssFontStyle.Normal;
    }

    LengthContext Context => new(FontSize, RootFontSize, Environment, Containers, LineHeight, RootLineHeight, _scheme, _metrics);

    // ================= 字体度量（ex / ch / cap / ic 及根单位） =================

    readonly MetricsSource _metrics;
    FontFamilyList? _family, _rootFamily; // null = 初始字体族
    float _weight, _rootWeight;
    CssFontStyle _style, _rootStyle;

    /// <summary>字体度量的缓存（按族列表、字重、风格、字号；字体变化时由引擎清空）。</summary>
    public FontMetricsCache MetricsCache { get; } = new();

    /// <summary>本次计算是否用到了根元素的字体度量（rex / rch / rcap / ric）。</summary>
    public bool UsedRootFontMetrics { get; set; }

    /// <summary>本元素的字体（font-family / font-weight / font-style 计算之后由级联设置；之前为父元素的字体）。</summary>
    public void SetFont(FontFamilyList family, float weight, CssFontStyle style)
    {
        _family = family;
        _weight = weight;
        _style = style;
    }

    /// <summary>根元素的字体（根单位的基准；未设置时为初始字体）。</summary>
    public void SetRootFont(FontFamilyList? family, float weight, CssFontStyle style)
    {
        _rootFamily = family;
        _rootWeight = weight;
        _rootStyle = style;
    }

    sealed class MetricsSource : FontMetricsSource
    {
        readonly StyleComputer _owner;

        public MetricsSource(StyleComputer owner) => _owner = owner;

        public override double Measure(CssLengthUnit unit, in LengthContext context)
        {
            var o = _owner;
            // 依赖标记与是否有度量来源无关：来源之后才设置时，宿主经 FontMetricsChanged 重算这些元素
            o.Flags |= ComputedStyleFlags.DependsOnFontMetrics;
            bool root = unit >= CssLengthUnit.Rex;
            if (root) o.UsedRootFontMetrics = true;
            double size = root ? context.RootFontSize : context.FontSize;
            if (o.Environment.FontMetrics is not { } provider || !(size > 0) || double.IsInfinity(size)) return Fallback(unit, size);
            var family = (root ? o._rootFamily : o._family) ?? ComputedStyle.Initial.FontFamily;
            var m = o.MetricsCache.Get(provider, family, root ? o._rootWeight : o._weight, root ? o._rootStyle : o._style, (float)size);
            return Pick(unit, m, size);
        }
    }

    // ================= color-scheme =================

    readonly SchemeSource _scheme;
    CssColorScheme _colorScheme;
    int _dark = -1; // -1 = 尚未求值（Begin 与设置 ColorScheme 时重置；Flags 也只在 Begin 中清空，所以缓存期间依赖标记不会丢）

    /// <summary>是否有样式用到过系统颜色（粘滞；宿主据此决定强制颜色模式或强调色变化时是否重算）。</summary>
    public bool UsedSystemColors { get; private set; }

    /// <summary>本元素 <c>color-scheme</c> 的计算值（级联在其他属性之前设置，<c>light-dark()</c> 据此选分支）。</summary>
    public CssColorScheme ColorScheme
    {
        get => _colorScheme;
        set
        {
            _colorScheme = value;
            _dark = -1;
        }
    }

    /// <summary>
    /// used color-scheme 是否为深色（CSS Color Adjust 1 §2）：只支持深色（或只列出 dark）时为深色；只支持浅色时为浅色；
    /// 同时列出两者，或为 <c>normal</c>（本引擎按环境偏好处理）时取环境的 <c>prefers-color-scheme</c>，并把样式标记为依赖环境。
    /// </summary>
    public bool UsesDarkColorScheme
    {
        get
        {
            if (_dark < 0)
            {
                bool light = (_colorScheme & CssColorScheme.Light) != 0, dark = (_colorScheme & CssColorScheme.Dark) != 0;
                bool result;
                if (light != dark) result = dark;
                else
                {
                    Flags |= ComputedStyleFlags.DependsOnEnvironment;
                    result = Environment.Media.ColorScheme == Media.MediaColorScheme.Dark;
                }
                _dark = result ? 1 : 0;
            }
            return _dark == 1;
        }
    }

    /// <summary>
    /// 选定颜色中 <c>light-dark()</c> 的分支，并把系统颜色换成环境中的取值（CSS Color 4 §6.2：随元素的 used color-scheme 变化）。
    /// 用到系统颜色时样式标记为依赖环境（强制颜色、强调色与平台覆盖变化后需要重算）。
    /// </summary>
    public CssColor ResolveColorScheme(CssColor color)
    {
        if (!color.DependsOnColorScheme) return color;
        if (color.UsesSystemColor)
        {
            Flags |= ComputedStyleFlags.DependsOnEnvironment;
            UsedSystemColors = true;
        }
        return color.ResolveColorScheme(new ColorSchemeContext(UsesDarkColorScheme, Environment));
    }

    sealed class SchemeSource : ColorSchemeSource
    {
        readonly StyleComputer _owner;

        public SchemeSource(StyleComputer owner) => _owner = owner;

        public override bool IsDark => _owner.UsesDarkColorScheme;

        public override CssColor Resolve(CssColor color) => _owner.ResolveColorScheme(color);
    }

    /// <summary><c>lh</c> 的基准（本元素的行高，计算 line-height 之前为父元素的行高）；NaN 表示按 1.2 倍字体大小。</summary>
    public double LineHeight { get; set; } = double.NaN;

    /// <summary><c>rlh</c> 的基准。</summary>
    public double RootLineHeight { get; set; } = double.NaN;

    /// <summary>当前的长度上下文（已注册自定义属性的长度换算用）。</summary>
    internal LengthContext CurrentContext => Context;

    CalcResult Eval(CalcNode node, in LengthContext context)
    {
        if (node.UsesViewport) Flags |= ComputedStyleFlags.DependsOnViewport;
        return node.Compute(context);
    }

    LengthPercentage LengthPercentage(CalcNode node, bool nonNegative)
    {
        var r = Eval(node, Context);
        var lp = r.ToLengthPercentage();
        // 负值钳制：calc() 的结果超出属性允许范围时按规范钳制（只对不含百分比的值在此处处理，其余在布局时处理）
        if (nonNegative && lp.IsFixed && lp.Length < 0) return Values.LengthPercentage.Zero;
        return lp;
    }

    // ================= 生成代码调用的计算函数 =================

    public int Keyword(CssValue v) => ((KeywordValue)v).Value;

    public SizeValue ComputeSize(CssValue v)
    {
        var s = (SizeSpecifiedValue)v;
        if (s.HasPrecomputed) return s.Precomputed;
        if (s.Kind == SizeKind.CalcSize)
        {
            var cs = s.CalcSize!;
            if (cs.UsesViewport) Flags |= ComputedStyleFlags.DependsOnViewport;
            return SizeValue.FromCalcSize(cs.Compute(Context));
        }
        return SizeValue.From(LengthPercentage(s.Node!, s.NonNegative));
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    public LengthPercentage ComputeLengthPercentage(CssValue v, bool nonNegative)
    {
        var nv = (NumericValue)v;
        return nv.TryGetPrecomputedLengthPercentage(nonNegative, out var pre) ? pre : LengthPercentage(nv.Node, nonNegative);
    }

    /// <summary>绝对长度（px，非负），如边框宽度。</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    public float ComputeLength(CssValue v)
    {
        var nv = (NumericValue)v;
        if (nv.TryGetPrecomputedLength(out float pre)) return pre;
        var r = Eval(nv.Node, Context);
        return Math.Max(0, CalcMath.Finite(r.Px));
    }

    public CssColor ComputeColor(CssValue v) => ResolveColorScheme(((ColorValue)v).Color);

    /// <summary>数。<paramref name="nonNegative"/> 时 calc() 的负结果钳制为 0（CSS Values 4 §10.12：超出属性允许范围的计算结果被钳制）。</summary>
    public float ComputeNumber(CssValue v, bool nonNegative)
    {
        var nv = (NumericValue)v;
        if (nv.TryGetPrecomputedNumber(nonNegative, out float pre)) return pre;
        float n = CalcMath.Finite(Eval(nv.Node, Context).Number);
        return nonNegative && n < 0 ? 0 : n;
    }

    public float ComputeAlpha(CssValue v) => (float)CalcMath.Clamp(ComputeNumber(v, nonNegative: false), 0, 1);

    public IntegerOrAuto ComputeIntegerOrAuto(CssValue v)
    {
        var node = ((IntegerOrAutoValue)v).Node;
        if (node is null) return IntegerOrAuto.Auto;
        double d = Math.Round(CalcMath.FiniteDouble(Eval(node, Context).Number), MidpointRounding.AwayFromZero);
        return new IntegerOrAuto((int)CalcMath.Clamp(d, int.MinValue, int.MaxValue));
    }

    public CornerRadius ComputeRadius(CssValue v)
    {
        var r = (RadiusValue)v;
        if (r.HasPrecomputed) return r.Precomputed;
        var h = LengthPercentage(r.Horizontal, nonNegative: true);
        var vert = ReferenceEquals(r.Horizontal, r.Vertical) ? h : LengthPercentage(r.Vertical, nonNegative: true);
        return new CornerRadius(h, vert);
    }

    public ImageList ComputeImageList(CssValue v)
    {
        var list = (ImageListValue)v;
        if (list.Computed is not null) return list.Computed;
        var ctx = Context;
        var layers = new CssImage?[list.Layers.Count];
        for (int i = 0; i < layers.Length; i++)
        {
            var l = list.Layers[i];
            if (l is null) continue;
            if (l.IsContextDependent) Flags |= ComputedStyleFlags.DependsOnViewport;
            layers[i] = l.Compute(ctx);
        }
        return new ImageList(layers);
    }

    public ShadowList ComputeShadowList(CssValue v)
    {
        var list = (ShadowListValue)v;
        if (list.Computed is { } cached) return cached;
        var ctx = Context;
        var result = new Shadow[list.Shadows.Length];
        for (int i = 0; i < result.Length; i++)
        {
            ref readonly var s = ref list.Shadows[i];
            float x = CalcMath.Finite(Eval(s.X, ctx).Px);
            float y = CalcMath.Finite(Eval(s.Y, ctx).Px);
            float blur = s.Blur is null ? 0 : Math.Max(0, CalcMath.Finite(Eval(s.Blur, ctx).Px));
            float spread = s.Spread is null ? 0 : CalcMath.Finite(Eval(s.Spread, ctx).Px);
            result[i] = new Shadow(x, y, blur, spread, ResolveColorScheme(s.Color), s.Inset);
        }
        return new ShadowList(result);
    }

    public FontFamilyList ComputeFontFamily(CssValue v) => ((FontFamilyValue)v).List;

    /// <summary><c>&lt;position&gt;</c>：相对长度换算为 px，百分比保留。</summary>
    public PositionValue ComputePosition(CssValue v)
    {
        var p = (PositionSpecifiedValue)v;
        var ctx = Context;
        return new PositionValue(Eval(p.X, ctx).ToLengthPercentage(), Eval(p.Y, ctx).ToLengthPercentage());
    }

    /// <summary><c>background-position-x / -y</c>：每层的相对长度换算为 px，百分比保留（相对「定位区 − 图像尺寸」）。</summary>
    public CssList<LengthPercentage> ComputeBackgroundPositionList(CssValue v)
    {
        var p = (BackgroundPositionListValue)v;
        if (p.Computed is { } computed) return computed;
        var ctx = Context;
        var items = new LengthPercentage[p.Items.Length];
        for (int i = 0; i < items.Length; i++) items[i] = Eval(p.Items[i], ctx).ToLengthPercentage();
        return new CssList<LengthPercentage>(items);
    }

    /// <summary><c>background-size</c>：每层的相对长度换算为 px（非负），百分比保留到绘制时相对定位区解析。</summary>
    public CssList<CssBackgroundSize> ComputeBackgroundSizeList(CssValue v)
    {
        var s = (BackgroundSizeListValue)v;
        if (s.Computed is { } computed) return computed;
        foreach (var item in s.Items)
            if (item.UsesViewport) Flags |= ComputedStyleFlags.DependsOnViewport;
        return BackgroundSizeListValue.Compute(s.Items, Context);
    }

    /// <summary><c>aspect-ratio</c>：比值的两项算成数（calc 的负结果钳制为 0，即退化比值）；省略的后项为 1。</summary>
    public AspectRatioValue ComputeAspectRatio(CssValue v)
    {
        var a = (AspectRatioSpecifiedValue)v;
        if (a.Width is null) return AspectRatioValue.Auto;
        var ctx = Context;
        float w = Math.Max(0, CalcMath.Finite(Eval(a.Width, ctx).Number));
        float h = a.Height is null ? 1 : Math.Max(0, CalcMath.Finite(Eval(a.Height, ctx).Number));
        return new AspectRatioValue(a.IsAuto, w, h);
    }

    /// <summary><c>&lt;integer&gt;</c>（<c>order</c>）：calc() 的结果四舍五入（远离零）并钳制到 int 范围。</summary>
    public int ComputeInteger(CssValue v)
    {
        double d = Math.Round(CalcMath.FiniteDouble(Eval(((NumericValue)v).Node, Context).Number), MidpointRounding.AwayFromZero);
        return (int)CalcMath.Clamp(d, int.MinValue, int.MaxValue);
    }

    /// <summary>轨道列表：不依赖上下文的值在解析时已算好，其余按本元素的字体大小与视口换算长度。</summary>
    public CssGridTrackList ComputeGridTrackList(CssValue v)
    {
        var t = (GridTrackListValue)v;
        if (t.Computed is not null) return t.Computed;
        if (t.UsesViewport) Flags |= ComputedStyleFlags.DependsOnViewport;
        return t.Compute(Context);
    }

    public CssGridLine ComputeGridLine(CssValue v) => ((GridLineSpecifiedValue)v).Value;

    // ================= 第九批：不依赖上下文的值与依赖字体/视口的值 =================

    /// <summary>解析时即已算好的值（含 <c>light-dark()</c> 的颜色在此按 color-scheme 选定；泛型特化零装箱）。</summary>
    public T Pre<T>(CssValue v)
    {
        var p = (PrecomputedValue<T>)v;
        var val = p.Value;
        if (!p.DependsOnColorScheme) return val;
        if (typeof(T) == typeof(CssAutoColor))
        {
            var a = System.Runtime.CompilerServices.Unsafe.As<T, CssAutoColor>(ref val);
            var r = new CssAutoColor(ResolveColorScheme(a.Color));
            return System.Runtime.CompilerServices.Unsafe.As<CssAutoColor, T>(ref r);
        }
        if (typeof(T) == typeof(CssSvgPaint))
        {
            var s = System.Runtime.CompilerServices.Unsafe.As<T, CssSvgPaint>(ref val);
            var r = new CssSvgPaint(s.Kind, ResolveColorScheme(s.Color), s.Url);
            return System.Runtime.CompilerServices.Unsafe.As<CssSvgPaint, T>(ref r);
        }
        if (typeof(T) == typeof(CssScrollbarColor))
        {
            var s = System.Runtime.CompilerServices.Unsafe.As<T, CssScrollbarColor>(ref val);
            var r = new CssScrollbarColor(ResolveColorScheme(s.Thumb), ResolveColorScheme(s.Track));
            return System.Runtime.CompilerServices.Unsafe.As<CssScrollbarColor, T>(ref r);
        }
        return val;
    }

    /// <summary>依赖上下文（em、视口、容器单位）的值：保守地标记依赖视口。</summary>
    LengthContext DependentContext()
    {
        Flags |= ComputedStyleFlags.DependsOnViewport;
        return Context;
    }

    public CssTransformList ComputeTransformList(CssValue v)
    {
        var t = (TransformParsers.TransformListValue)v;
        return t.Computed ?? TransformParsers.Compute(t.Functions, DependentContext());
    }

    public CssTranslate ComputeTranslate(CssValue v) => TransformParsers.ComputeTranslate(v, ContextFor(v));

    public CssTransformOrigin ComputeTransformOrigin(CssValue v) => TransformParsers.ComputeOrigin(v, ContextFor(v));

    /// <summary><c>perspective</c>：px，none 为 -1。</summary>
    public float ComputePerspective(CssValue v)
    {
        var node = ((NumericValue)v).Node;
        if (node.Category == CalcCategory.Number) return -1;
        return Math.Max(0, CalcMath.Finite(Eval(node, Context).Px));
    }

    public CssFilterList ComputeFilterList(CssValue v)
    {
        var f = (FilterParsers.FilterListValue)v;
        return f.Computed ?? FilterParsers.Compute(f.Filters, DependentContext());
    }

    public CssClipPath ComputeClipPath(CssValue v)
    {
        var c = (ClipPathParsers.ClipPathValue)v;
        return c.Computed ?? ClipPathParsers.Compute(v, DependentContext());
    }

    public CssContent ComputeContent(CssValue v)
    {
        var c = (ContentParsers.ContentValue)v;
        if (c.Computed is { } computed) return computed;
        UsedElement = true;
        return ContentParsers.Compute(c.Items, c.Alt, Element, Context);
    }

    public CssVerticalAlign ComputeVerticalAlign(CssValue v) => TextParsers.ComputeVerticalAlign(v, ContextFor(v));

    /// <summary>可为负的长度（px），如 letter-spacing、scroll-margin。</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    public float ComputeSignedLength(CssValue v) => CalcMath.Finite(Eval(((NumericValue)v).Node, Context).Px);

    public CssTextIndent ComputeTextIndent(CssValue v) => TextParsers.ComputeTextIndent(v, ContextFor(v));

    public CssTabSize ComputeTabSize(CssValue v) => TextParsers.ComputeTabSize(v, ContextFor(v));

    public CssDecorationThickness ComputeDecorationThickness(CssValue v) => TextParsers.ComputeDecorationThickness(v, ContextFor(v));

    public CssBorderSpacing ComputeBorderSpacing(CssValue v) => TextParsers.ComputeBorderSpacing(v, ContextFor(v));

    /// <summary>border-image-width / border-image-outset。</summary>
    public CssBorderImageSides ComputeBorderImageSides(CssValue v) => BorderImageParsers.ComputeSides(v, ContextFor(v));

    /// <summary>值中含视口或容器单位时标记依赖视口（em 只依赖本元素的字体大小，不需要标记）。</summary>
    LengthContext ContextFor(CssValue v)
    {
        if (UsesViewport(v)) Flags |= ComputedStyleFlags.DependsOnViewport;
        return Context;
    }

    static bool UsesViewport(CssValue v) => v switch
    {
        TransformParsers.TranslateValue t => (t.X?.UsesViewport ?? false) || (t.Y?.UsesViewport ?? false) || (t.Z?.UsesViewport ?? false),
        TransformParsers.OriginValue o => o.X.UsesViewport || o.Y.UsesViewport || (o.Z?.UsesViewport ?? false),
        TextParsers.LengthKeywordValue l => l.Node?.UsesViewport ?? false,
        TextParsers.PairValue p => p.A.UsesViewport || p.B.UsesViewport,
        BorderImageParsers.SidesValue b => b.UsesViewport,
        NumericValue n => n.Node.UsesViewport,
        KeywordValue or PrecomputedValue or CssWideKeywordValue or ColorValue or IntegerOrAutoValue
            or FontFamilyValue or FontWeightValue or GridLineSpecifiedValue or GridAreasSpecifiedValue => false,
        SizeSpecifiedValue or RadiusValue or FontSizeValue or LineHeightValue or ImageListValue or ShadowListValue
            or PositionSpecifiedValue or AspectRatioSpecifiedValue or FilterParsers.FilterListValue
            or TransformParsers.TransformListValue or BackgroundPositionListValue or BackgroundSizeListValue
            or GridTrackListValue or ClipPathParsers.ClipPathValue or ContentParsers.ContentValue
            or UnparsedValue or PendingSubstitutionValue or CustomPropertyValue => true,
    };

    public CssGridTemplateAreas ComputeGridAreas(CssValue v) => ((GridAreasSpecifiedValue)v).Value;

    /// <summary>font-size：em 与百分比相对父元素字体大小，rem 相对根元素（根元素自身相对初始字体大小）。</summary>
    public float ComputeFontSize(CssValue v)
    {
        var f = (FontSizeValue)v;
        double parent = Parent?.FontSize ?? Environment.DefaultFontSize;
        double size;
        switch (f.Kind)
        {
            case FontSizeValue.SizeKind.Absolute: size = f.Factor * Environment.DefaultFontSize; break;
            case FontSizeValue.SizeKind.Larger:
            case FontSizeValue.SizeKind.Smaller: size = parent * f.Factor; break;
            default:
            {
                var ctx = new LengthContext(parent, _rootFontSizeForFontSize, Environment, null, double.NaN, double.NaN, null, _metrics);
                var lp = Eval(f.Node!, ctx).ToLengthPercentage();
                size = lp.Resolve((float)parent);
                break;
            }
        }
        return Math.Max(0, CalcMath.Finite(size));
    }

    /// <summary>font-weight：bolder/lighter 按 CSS Fonts 4 §2.2 的表相对父元素。</summary>
    public float ComputeFontWeight(CssValue v)
    {
        var w = (FontWeightValue)v;
        if (w.Relative == 0) return (float)CalcMath.Clamp(Eval(w.Node!, Context).Number, 1, 1000);
        double p = Parent?.FontWeight ?? 400;
        if (w.Relative > 0) return p < 350 ? 400 : p < 550 ? 700 : p < 900 ? 900 : (float)p;
        return p < 100 ? (float)p : p < 550 ? 100 : p < 750 ? 400 : 700;
    }

    public float ComputeFontStretch(CssValue v)
    {
        var r = Eval(((NumericValue)v).Node, Context);
        return Math.Max(0, CalcMath.Finite(r.Pct));
    }

    /// <summary>line-height：数保留为数（子元素按各自字体大小相乘）；长度与百分比换算为 px。</summary>
    public LineHeight ComputeLineHeight(CssValue v)
    {
        var l = (LineHeightValue)v;
        switch (l.Kind)
        {
            case LineHeightKind.Number: return Values.LineHeight.FromNumber(Math.Max(0, CalcMath.Finite(Eval(l.Node!, Context).Number)));
            case LineHeightKind.Length:
            {
                var lp = Eval(l.Node!, Context).ToLengthPercentage();
                return Values.LineHeight.FromPx(Math.Max(0, lp.Resolve((float)FontSize)));
            }
            default: return Values.LineHeight.Normal;
        }
    }
}
