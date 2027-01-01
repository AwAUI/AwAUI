using System;
using System.Collections.Generic;
using System.Diagnostics;
using AwAUI.Css;
using AwAUI.Css.Cascade;
using AwAUI.Css.Values;
using AwAUI.Graphics;
using AwAUI.Layout;
using AwAUI.Platform;
using AwAUI.Text;

namespace AwAUI.UI;

/// <summary>一帧中帧管线各阶段的耗时与工作量（毫秒为墙钟时间，用 <see cref="Stopwatch"/> 测得）。</summary>
public readonly struct FrameTimings
{
    public FrameTimings(double styleMs, double layoutMs, double paintMs, int styledElements, int paragraphsBuilt, bool layoutRan, bool repainted, int commandCount)
        : this(styleMs, layoutMs, paintMs, styledElements, paragraphsBuilt, layoutRan, repainted, commandCount, 0, 0)
    {
    }

    /// <param name="recordedElements">本帧重新录制的元素（录制单元）数。</param>
    /// <param name="reusedElements">本帧直接复用缓存 DisplayList 的录制单元数（只在合成时平移）。</param>
    public FrameTimings(double styleMs, double layoutMs, double paintMs, int styledElements, int paragraphsBuilt, bool layoutRan, bool repainted, int commandCount,
        int recordedElements, int reusedElements)
    {
        RecordedElements = recordedElements;
        ReusedElements = reusedElements;
        StyleMs = styleMs;
        LayoutMs = layoutMs;
        PaintMs = paintMs;
        StyledElements = styledElements;
        ParagraphsBuilt = paragraphsBuilt;
        LayoutRan = layoutRan;
        Repainted = repainted;
        CommandCount = commandCount;
    }

    /// <summary>样式阶段（级联与差异）。</summary>
    public double StyleMs { get; }

    /// <summary>布局阶段（同步布局树、重建段落、布局计算、像素对齐与绝对几何）。</summary>
    public double LayoutMs { get; }

    /// <summary>绘制阶段（录制 DisplayList 与命中测试表）。</summary>
    public double PaintMs { get; }

    /// <summary>本帧重新计算了样式的元素数。</summary>
    public int StyledElements { get; }

    /// <summary>本帧重建的段落数。</summary>
    public int ParagraphsBuilt { get; }

    /// <summary>本帧是否执行了布局计算（布局树或视口有变化）。</summary>
    public bool LayoutRan { get; }

    /// <summary>本帧是否重录了 DisplayList（为 false 时 <see cref="RenderPipeline.Frame"/> 沿用上一帧）。</summary>
    public bool Repainted { get; }

    /// <summary>帧 DisplayList 的命令数（只计顶层列表；嵌入的元素列表各自计数）。</summary>
    public int CommandCount { get; }

    /// <summary>本帧重新录制 DisplayList 的元素数（增量绘制：只有绘制变化或局部几何变化的元素及其祖先单元重录）。</summary>
    public int RecordedElements { get; }

    /// <summary>本帧复用缓存 DisplayList 的元素数（子树没有变化，或只是整体移动了位置）。</summary>
    public int ReusedElements { get; }

    public override string ToString() =>
        FormattableString.Invariant($"style {StyleMs:F2} ms ({StyledElements} el), layout {LayoutMs:F2} ms ({ParagraphsBuilt} para{(LayoutRan ? "" : ", cached")}), paint {PaintMs:F2} ms ({CommandCount} cmds, {RecordedElements} recorded / {ReusedElements} reused{(Repainted ? "" : ", frame reused")})");
}

/// <summary>
/// 标准帧管线（design/05「帧内流程」的 Style → Layout → Paint 部分）：把元素树经 CSS 级联、布局引擎与盒绘制器变成一帧
/// <see cref="DisplayList"/>，并维护命中测试表。设置到 <see cref="UIRoot.Pipeline"/> 后由 <see cref="UIRoot.RunFrame"/> 调用；
/// 不引用任何渲染后端（design/01 规则 1），由宿主把 <see cref="Frame"/> 交给 <see cref="RenderTarget"/>。
/// <para>
/// 每个阶段只处理脏集合：
/// <list type="bullet">
/// <item><b>样式</b>：只重算带 Style 标记的元素；class / id / 属性 / 伪状态的变化按 <see cref="StyleInvalidation"/> 判断是否需要
/// 连带子树或兄弟；继承分组或自定义属性变化时子元素重算。新旧计算样式经 <see cref="ComputedStyle.Diff"/> 转成布局 / 绘制脏标记。</item>
/// <item><b>布局</b>：只同步带 Layout / Paint 标记的路径（结构变化重建布局子节点列表、样式变化重新映射 <see cref="LayoutStyle"/>、
/// 文本变化重建段落）；布局引擎自身按节点缓存，干净子树不重算。</item>
/// <item><b>绘制</b>：没有任何布局或绘制变化时沿用上一帧的 DisplayList（<see cref="FrameVersion"/> 不变，宿主据此跳过光栅化）；
/// 否则重新合成帧：元素级 DisplayList 缓存（design/18「不提升为层的元素通过 DrawDisplayList 嵌入」）只重录绘制变化或局部几何变化的元素
/// 及包含它们的外层单元，只移动了位置的子树在合成时平移；同时给出相对上一帧的损伤区域 <see cref="LastDamage"/>。</item>
/// </list>
/// </para>
/// <para>只能在 UI 线程上使用；一个实例服务一个 <see cref="UIRoot"/>。</para>
/// </summary>
public sealed partial class RenderPipeline : FramePipeline
{
    readonly StyleEngine _engine;
    readonly LayoutEngine _layoutEngine = new() { RecordUsedTracks = false };
    readonly StyleInvalidation _invalidation = new();
    readonly TextStyleMapper _textStyles = new();
    Dictionary<string, CssInlineStyle> _inlineStyles = new(StringComparer.Ordinal);
    Dictionary<string, CssInlineStyle> _inlineStylesPrev = new(StringComparer.Ordinal);
    readonly HashSet<Element> _stickyElements = new();
    readonly PipelineObserver _observer;
    readonly HitTester _hitTester;
    readonly List<CssDiagnostic> _inlineDiagnostics = new();
    CssInlineStyle? _lastInlineTemplate;
    const int MaxInlineStyleCacheEntries = 2048;
    const int InlineStyleGenCapacity = MaxInlineStyleCacheEntries / 2;

    UIRoot? _root;
    Size _viewport = new(800, 600);
    float _scale = 1;
    bool _invalidationDirty = true;
    bool _fullRestyle = true;
    bool _viewportChanged = true;
    bool _forceRepaint = true;
    DisplayList _frame = DisplayList.Empty;
    DrawingContext.FrameBuffer _rootFrameBufA;
    DrawingContext.FrameBuffer _rootFrameBufB;
    bool _rootFrameBufToggle;

    /// <summary>
    /// 启用整帧根 <see cref="DisplayList"/> 命令字节双缓冲复用（由 <see cref="UIHost"/> 桌面实时循环开启，消除每帧 &gt;85 KB LOH 分配与清零）。
    /// 默认关闭，保证离线单测中跨多帧保留旧 <see cref="Frame"/> 引用时的完全不可变性。
    /// </summary>
    internal bool ReuseRootDisplayListBuffer { get; set; }
    long _frameVersion;

    /// <param name="textEngine">文本引擎（字体、整形、段落布局）。由应用的组合根选择，测试可传 <c>TestTextEngine</c>。</param>
    /// <param name="environment">CSS 环境（媒体特性等）；为 null 时新建。视口尺寸由 <see cref="SetViewport"/> 维护。</param>
    /// <param name="includeDefaultStyleSheet">是否加入 <see cref="DefaultStyleSheet"/>（UserAgent 来源）。</param>
    public RenderPipeline(TextEngine textEngine, CssEnvironment? environment = null, bool includeDefaultStyleSheet = true)
    {
        TextEngine = textEngine ?? throw new ArgumentNullException(nameof(textEngine));
        _engine = new StyleEngine(environment) { TrackVariablePlans = true };
        // ex / ch / cap / ic 按文本引擎匹配到的真实字体换算（宿主已提供度量来源时沿用）
        _engine.Environment.FontMetrics ??= new TextEngineFontMetrics(textEngine);
        if (includeDefaultStyleSheet) _engine.AddStyleSheet(DefaultStyleSheet.Sheet, CascadeOrigin.UserAgent);
        _includeDefaultStyleSheet = includeDefaultStyleSheet;
        _observer = new PipelineObserver(this);
        _hitTester = new GeneratedAwareHitTester(this);
        // 新布局（行内格式化上下文 + 表格布局）默认开启；环境变量 AWAUI_NEW_LAYOUT=0 可回退到旧行为，
        // 单个管线实例仍可通过属性显式覆盖
        if (NewLayoutFromEnvironment)
        {
            TableLayoutEnabled = true;
            InlineFormattingEnabled = true;
        }
    }

    readonly bool _includeDefaultStyleSheet;

    /// <summary>
    /// 新布局（<see cref="InlineFormattingEnabled"/> 与 <see cref="TableLayoutEnabled"/>）的进程级默认值（进程启动时读取一次）：
    /// 默认开启（<c>true</c>）；设置环境变量 <c>AWAUI_NEW_LAYOUT=0</c>（或 <c>false</c>）时关闭，用于排查与对比测试。
    /// </summary>
    internal static readonly bool NewLayoutFromEnvironment = ParseNewLayoutDefault(Environment.GetEnvironmentVariable("AWAUI_NEW_LAYOUT"));

    internal static bool ParseNewLayoutDefault(string? value) =>
        !string.Equals(value, "0", StringComparison.Ordinal)
        && !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);

    /// <summary>文本引擎。</summary>
    public TextEngine TextEngine { get; }

    /// <summary>CSS 级联引擎（只读访问；增删样式表请用 <see cref="AddStyleSheet(StyleSheet, CascadeOrigin)"/>，以便重算样式）。</summary>
    public StyleEngine StyleEngine => _engine;

    /// <summary>DevTools 挂载或关闭 Layout/Overlay 域时按需开关 flex / grid 轨道记录。</summary>
    internal void SetRecordUsedTracks(bool enabled, UIRoot root)
    {
        if (enabled) EnableUsedTracks(root);
        else _layoutEngine.RecordUsedTracks = false;
    }

    /// <summary>DevTools 挂载时开启 flex / grid 轨道记录，并对已存在树补标一次布局以产出轨道信息。</summary>
    internal void EnableUsedTracks(UIRoot root)
    {
        if (_layoutEngine.RecordUsedTracks) return;
        _layoutEngine.RecordUsedTracks = true;
        if (root.RootElement.Render?.Layout is not null)
        {
            MarkLayoutSubtreeDirty(root.RootElement);
            root.RootElement.MarkDirty(ElementDirtyFlags.Layout);
        }

        static void MarkLayoutSubtreeDirty(Element e)
        {
            e.Render?.Layout?.MarkDirty();
            var ch = e._children;
            for (int i = 0; i < ch.Count; i++) MarkLayoutSubtreeDirty(ch[i]);
        }
    }

    /// <summary>视口（客户区）尺寸，逻辑像素。</summary>
    /// <summary>当前视口尺寸（逻辑像素）。</summary>
    public Size Viewport => _viewport;

    /// <summary>当前安全区边距（含移动端软键盘占位，逻辑像素）。</summary>
    internal Thickness SafeAreaInsets => new(
        _engine.Environment.SafeAreaInsetLeft,
        _engine.Environment.SafeAreaInsetTop,
        _engine.Environment.SafeAreaInsetRight,
        _engine.Environment.SafeAreaInsetBottom);

    /// <summary>逻辑像素到设备像素的缩放（DPI）。布局结果按它对齐到设备像素。</summary>
    public float Scale => _scale;

    /// <summary>最近一帧的 DisplayList（逻辑像素坐标）。还没有执行过帧时为空列表。</summary>
    public DisplayList Frame => _frame;

    /// <summary>每次重录 DisplayList 加一；宿主比较它决定是否需要重新光栅化。</summary>
    public long FrameVersion => _frameVersion;

    /// <summary>最近一帧各阶段的耗时。</summary>
    public FrameTimings LastTimings { get; private set; }

    /// <summary>基于最近一帧布局与绘制顺序的命中测试；挂接时设置到 <see cref="InputManager.HitTester"/>。</summary>
    public HitTester HitTester => _hitTester;

    /// <summary>客户区坐标处最上层的可命中元素（遵循 <c>pointer-events</c>、<c>visibility</c>、溢出裁剪与层叠顺序）。</summary>
    public Element? HitTest(Point position) => _hitTester.HitTest(position);

    /// <summary>
    /// 命中测试；<paramref name="ignorePointerEvents"/> 为 true 时也考虑 <c>pointer-events: none</c> 的元素（DevTools 拾取，与浏览器的检查器一致）。
    /// </summary>
    public Element? HitTest(Point position, bool ignorePointerEvents) => MapGeneratedHit(HitTestCore(position, ignorePointerEvents));

    /// <summary>加入应用样式表（默认 Author 来源）。下一帧全量重算样式。</summary>
    public CascadeStyleSheet AddStyleSheet(StyleSheet sheet, CascadeOrigin origin = CascadeOrigin.Author)
    {
        var cs = _engine.AddStyleSheet(sheet, origin);
        StyleSheetsChanged();
        StyleSheetAdded?.Invoke(cs);
        return cs;
    }

    /// <summary>解析 CSS 文本并加入（Author 来源）。解析诊断见返回对象的 <see cref="CascadeStyleSheet.Diagnostics"/> 与 <see cref="StyleSheet.Diagnostics"/>。</summary>
    public CascadeStyleSheet AddStyleSheet(string css, string? sourceName = null) => AddStyleSheet(StyleSheet.Parse(css, sourceName));

    /// <summary>移除样式表（热重载、DevTools 编辑）。</summary>
    public bool RemoveStyleSheet(CascadeStyleSheet sheet)
    {
        if (!_engine.RemoveStyleSheet(sheet)) return false;
        StyleSheetsChanged();
        StyleSheetRemoved?.Invoke(sheet);
        return true;
    }

    /// <summary>
    /// 原位替换样式表（沿用其来源与级联位置），下一帧重算受影响的样式，无法限定范围时回退全量。<paramref name="sheet"/> 未注册时返回 null。
    /// </summary>
    public CascadeStyleSheet? ReplaceStyleSheet(CascadeStyleSheet sheet, StyleSheet replacement)
    {
        int previousGeneration = _engine.InputGeneration;
        var cs = _engine.ReplaceStyleSheet(sheet, replacement, out bool sameFeatures);
        if (cs is null) return null;
        _invalidationDirty |= !sameFeatures;
        if (!TryInvalidateRules(sheet.Sheet, replacement, previousGeneration, sameFeatures)) RequestFullRestyle();
        StyleSheetReplaced?.Invoke(sheet, cs);
        return cs;
    }

    /// <summary>样式表被 <see cref="ReplaceStyleSheet"/> 原位替换（旧, 新）。DevTools 据此更新样式表 id 的映射。</summary>
    internal event Action<CascadeStyleSheet, CascadeStyleSheet>? StyleSheetReplaced;

    /// <summary>样式表被加入（含组件样式表）。</summary>
    internal event Action<CascadeStyleSheet>? StyleSheetAdded;

    /// <summary>样式表被移除。</summary>
    internal event Action<CascadeStyleSheet>? StyleSheetRemoved;

    /// <summary>元素的计算样式在样式阶段换成了新对象（DevTools 推送 <c>Css.computedStyleInvalidated</c>）。</summary>
    internal Action<Element>? ComputedStyleChanged;

    // ------------------------------------------------------------ 组件样式表

    UIRoot? _componentSheetsRoot;
    readonly Dictionary<ComponentStyleSheet, CascadeStyleSheet> _componentSheetMap = new();

    public override void OnComponentStyleSheet(UIRoot root, ComponentStyleSheet sheet)
    {
        if (root is null) throw new ArgumentNullException(nameof(root));
        AddPendingComponentSheets(root);
    }

    /// <summary>热重载替换或移除组件样式表；替换保持原级联位置，因此组件样式之间的覆盖顺序不变。</summary>
    public override void OnComponentStyleSheetUpdated(UIRoot root, ComponentStyleSheet previous, ComponentStyleSheet? replacement)
    {
        if (root is null) throw new ArgumentNullException(nameof(root));
        if (previous is null) throw new ArgumentNullException(nameof(previous));

        if (!_componentSheetMap.TryGetValue(previous, out var existing))
        {
            if (replacement is not null) AddComponentStyleSheet(root, replacement);
            return;
        }

        if (replacement is null)
        {
            _componentSheetMap.Remove(previous);
            RemoveStyleSheet(existing);
            return;
        }

        var parsed = StyleSheet.Parse(replacement.Text, replacement.SourceName);
        var replaced = ReplaceStyleSheet(existing, parsed);
        _componentSheetMap.Remove(previous);
        if (replaced is not null)
        {
            _componentSheetMap[replacement] = replaced;
            foreach (var d in parsed.Diagnostics) ReportSheetDiagnostic(root, replacement, d);
            foreach (var d in replaced.Diagnostics) ReportSheetDiagnostic(root, replacement, d);
        }
        else
        {
            AddComponentStyleSheet(root, replacement);
        }
    }

    /// <summary>把根上尚未加入的组件样式表按登记顺序加入（Author 来源）。解析诊断报告到 <see cref="UIRoot.Diagnostic"/>。</summary>
    void AddPendingComponentSheets(UIRoot root)
    {
        if (!ReferenceEquals(_componentSheetsRoot, root))
        {
            _componentSheetsRoot = root;
            _componentSheetMap.Clear();
        }
        // 应用样式表（Tailwind 等）先于组件样式表：它的 @layer 声明（theme, base, components, utilities）要先确立层顺序
        AddPendingAppStyleSheets(root);
        var list = root.ComponentStyleSheets;
        foreach (var cs in list)
        {
            if (_componentSheetMap.ContainsKey(cs)) continue;
            AddComponentStyleSheet(root, cs);
        }
    }

    void AddComponentStyleSheet(UIRoot root, ComponentStyleSheet cs)
    {
        var parsed = StyleSheet.Parse(cs.Text, cs.SourceName);
        var added = AddStyleSheet(parsed);
        _componentSheetMap[cs] = added;
        foreach (var d in parsed.Diagnostics) ReportSheetDiagnostic(root, cs, d);
        foreach (var d in added.Diagnostics) ReportSheetDiagnostic(root, cs, d);
    }

    static void ReportSheetDiagnostic(UIRoot root, ComponentStyleSheet sheet, CssDiagnostic d) =>
        root.ReportDiagnostic(new UIDiagnostic(d.Code,
            d.Severity == CssDiagnosticSeverity.Error ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
            "组件样式（" + sheet.SourceName + "）：" + d.Message, null));

    void StyleSheetsChanged()
    {
        _invalidationDirty = true;
        RequestFullRestyle();
    }

    void RequestFullRestyle()
    {
        _fullRestyle = true;
        _root?.RootElement.MarkDirty(ElementDirtyFlags.Style);
    }

    /// <summary>设置视口尺寸与缩放（窗口尺寸或 DPI 变化）。下一帧重新布局；媒体查询与视口单位随之重算。</summary>
    public void SetViewport(Size size, float scale)
    {
        if (!(scale > 0) || float.IsInfinity(scale)) scale = 1;
        float w = Sanitize(size.Width), h = Sanitize(size.Height);
        if (w == _viewport.Width && h == _viewport.Height && scale == _scale) return;
        bool sizeChanged = w != _viewport.Width || h != _viewport.Height;
        // 缩放变化：边框宽度的设备像素对齐随之变化，所有盒都要重新映射布局样式（DPI 变化很少发生）
        if (scale != _scale)
        {
            _forceParagraphRebuild = true;
            _cacheEpoch++;
        }
        _damageAll = true;
        _viewport = new Size(w, h);
        _scale = scale;
        _viewportChanged = true;
        var media = _engine.Environment.Media;
        media.Width = w;
        media.Height = h;
        media.Resolution = scale;
        int previousGeneration = _engine.InputGeneration;
        if (_engine.EnvironmentChanged())
            _fullRestyle = true;
        else if (sizeChanged)
        {
            _viewportRestyle = true;
            // 无 @media 结果变化时，仅重算依赖视口单位（vw/vh/env）与容器查询的元素；容器尺寸随后的变化由布局之后的
            // ContainerQueryPasses 处理。显式记录 _targetedGeneration 避免 EnvironmentChanged() 递增 _inputGeneration 后误触全树重算。
            if (!_fullRestyle
                && (previousGeneration == _resolvedInputGeneration || previousGeneration == _targetedGeneration))
            {
                _targetedGeneration = _engine.InputGeneration;
            }
        }
        _root?.RootElement.MarkDirty(ElementDirtyFlags.Style | ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
    }

    /// <summary>设置安全区（<c>env(safe-area-inset-*)</c>）。变化时重新计算样式与布局。</summary>
    public void SetSafeArea(Thickness insets)
    {
        var env = _engine.Environment;
        if (env.SafeAreaInsetTop == insets.Top && env.SafeAreaInsetRight == insets.Right &&
            env.SafeAreaInsetBottom == insets.Bottom && env.SafeAreaInsetLeft == insets.Left) return;
        env.SafeAreaInsetTop = insets.Top;
        env.SafeAreaInsetRight = insets.Right;
        env.SafeAreaInsetBottom = insets.Bottom;
        env.SafeAreaInsetLeft = insets.Left;
        _engine.EnvironmentChanged();
        _fullRestyle = true;
        _root?.RootElement.MarkDirty(ElementDirtyFlags.Style | ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
    }

    bool _viewportRestyle;

    static float Sanitize(float v) => float.IsNaN(v) || v < 0 ? 0 : Math.Min(v, 1e6f);

    /// <summary>
    /// 强制下一帧重算样式并重绘（例如主题或全局视觉效果变化后）。
    /// <para>
    /// 样式表、环境或媒体条件没有变化时（<see cref="StyleEngine.InputGeneration"/> 未变），重算的结果与上一帧相同，
    /// 因此只失效绘制缓存并全帧重绘，不重复做选择器匹配与级联。
    /// 文本布局与文本样式缓存总是保留：段落只在它自己的样式或内容变化时重建。字体注册、字体回退等改变了
    /// 字形来源的变化请改用 <see cref="InvalidateTextLayout"/>，否则旧段落会继续使用按旧字体形状的布局。
    /// </para>
    /// </summary>
    public void InvalidateAll()
    {
        if (_engine.InputGeneration != _resolvedInputGeneration && _engine.InputGeneration != _targetedGeneration) _fullRestyle = true;
        _forceRepaint = true;
        _cacheEpoch++;
        _damageAll = true;
        LayeringChanged();
        // 样式输入变化时由 _fullRestyle 驱动全量重算，不需要再把根标脏样式
        _root?.RootElement.MarkDirty(ElementDirtyFlags.Paint);
    }

    /// <summary>
    /// 强制下一帧重建全部文本段落与文本样式缓存（字体集合或字体回退变化后）。
    /// 比 <see cref="InvalidateAll"/> 贵得多：所有段落重新 shaping 与断行。
    /// </summary>
    public void InvalidateTextLayout()
    {
        // 字体度量随字体集合变化：用到 ex / ch / cap / ic 的样式要重算
        if (_engine.FontMetricsChanged())
        {
            _fontMetricsRestyle = true;
            _root?.RootElement.MarkDirty(ElementDirtyFlags.Style);
        }
        _textStyles.Clear();
        _forceParagraphRebuild = true;
        _forceRepaint = true;
        _cacheEpoch++;
        _damageAll = true;
        _root?.RootElement.MarkDirty(ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
    }

    bool _forceParagraphRebuild;

    /// <summary>字体集合变化后，下一次样式阶段重算依赖字体度量的元素（<see cref="ComputedStyleFlags.DependsOnFontMetrics"/>）。</summary>
    bool _fontMetricsRestyle;

    /// <summary>上一次样式阶段看到的全局样式输入代号（见 <see cref="StyleEngine.InputGeneration"/>）。</summary>
    int _resolvedInputGeneration;

    // ------------------------------------------------------------ 帧

    /// <summary>宿主不消费滚动像素搬移（如 GPU 交换链整帧重绘）时由宿主置 true，跳过绘制阶段的搬移安全检查遍历。</summary>
    internal bool SuppressScrollShift { get; set; }

    /// <summary>宿主不消费局部损伤矩形（如 GPU 交换链整帧重绘）时由宿主置 true，跳过损伤收集、祖先映射与矩形分解。</summary>
    internal bool SuppressDamageTracking { get; set; }

    /// <summary>每帧最多触发 <see cref="UIRoot.LayoutCompleted"/> 的轮数（每轮之后重算样式与布局）。</summary>
    public const int MaxLayoutCompletedRounds = 3;

    public override void Run(UIRoot root)
    {
        if (root is null) throw new ArgumentNullException(nameof(root));
        Attach(root);
        AddPendingAppStyleSheets(root);
        PruneGeneratedContent();
        LastFramePureComposite = false;
        // 上一帧的纯滚动候选与快路径结果不跨帧
        ResetScrollShiftState();
        // 滚动动画、惯性与回弹按帧时钟推进（偏移在布局阶段之后施加到几何上）
        LastFrameScrolled = false;
        _scrollManager?.BeginFrame();
        long sw = Stopwatch.GetTimestamp();
        // CSS 动画与过渡：读取帧时钟，推进只有时间变化的元素（Animation/RenderPipeline.Animation.cs）
        BeginAnimationFrame(root);
        // 驱动 VSync 连续数组 MotionEngine（在 Build 之后、样式/合成之前推进高频动画轨道）
        root.ProcessDirtyVisualBindings();
        int preparedParagraphs = 0;
        if (root.HasDirtyComposite || root.HasDirtyLiveText)
        {
            var dirtyComposite = root.HasDirtyComposite ? root.SwapDirtyComposite() : null;
            var dirtyLiveText = root.HasDirtyLiveText ? root.SwapDirtyLiveText() : null;
            if (TryRunPureCompositePass(root, dirtyComposite, dirtyLiveText, sw))
            {
                root.MarkLayoutCompletedHandled();
                EndAnimationFrame(root);
                _scrollManager?.EndFrame();
                return;
            }
            if (dirtyComposite is not null) FallbackDirtyCompositeToPaint(dirtyComposite);
            if (dirtyLiveText is not null) preparedParagraphs = FallbackDirtyLiveTextToLayoutPaint(dirtyLiveText);
        }
        int styled = StylePass(root);
        double styleMs = FrameClock.ElapsedMs(sw);
        sw = Stopwatch.GetTimestamp();
        // A second layout callback may replace more than the suffix seen by the first one.
        _textTailDamage?.Clear();
        _firstTextLayoutPass = true;
        int paragraphs = preparedParagraphs + LayoutPass(root, out bool layoutRan, out bool geometryChanged);
        // 容器查询：查询容器的尺寸由布局给出，依赖它的元素在布局之后重算样式并再布局（有上限，RenderPipeline.Containers.cs）。
        // 不只在本帧布局过时检查：上一帧布局完成事件之后的再布局也可能改变了容器尺寸（只比较登记的容器，开销与容器数成正比）
        paragraphs += ContainerQueryPasses(root, ref styled, ref layoutRan, ref geometryChanged);
        // 布局完成（UIRoot.LayoutCompleted）：处理器（浮层定位、自动聚焦）改变的样式在本帧内重算并布局，最多若干轮。
        // 处理器没有改变任何样式（也没有新的一次性回调）时不再重复：稳定状态下每帧只触发一次、没有额外的样式与布局遍历
        for (int round = 0; round < MaxLayoutCompletedRounds && root.HasLayoutCompletedWork; round++)
        {
            // Leave one callback round to observe the new geometry and defer any further builds.
            bool rebuilt = root.RunLayoutCallbacksAndRebuild(allowRebuild: round + 1 < MaxLayoutCompletedRounds);
            bool restyle = ((root.RootElement.DirtyFlags | root.RootElement.DescendantDirtyFlags) & ElementDirtyFlags.Style) != 0;
            if (!rebuilt && !restyle && !root.HasPendingAfterLayout) break;
            if (!rebuilt && !restyle) continue;
            if (restyle) styled += StylePass(root);
            paragraphs += LayoutPass(root, out bool lr, out bool gc);
            layoutRan |= lr;
            geometryChanged |= gc;
            if (rebuilt) paragraphs += ContainerQueryPasses(root, ref styled, ref layoutRan, ref geometryChanged);
        }
        double layoutMs = FrameClock.ElapsedMs(sw);
        sw = Stopwatch.GetTimestamp();
        // 布局或 LayoutCompleted 可能触发了滚动度量变更或新的 VisualBinding / SetVisualOverride，绘制前先就地求值
        root.ProcessDirtyVisualBindings();
        var dirty = root.RootElement.DirtyFlags | root.RootElement.DescendantDirtyFlags;
        bool repaint = geometryChanged || _forceRepaint || _scrollRepaint || dirty != ElementDirtyFlags.None;
        // 只有 display:none 之内有变化（保活的隐藏页签里还在转的状态指示器）：画面、墨迹与命中测试都不变，不重录也不出新帧
        if (repaint && !geometryChanged && !_forceRepaint && !_scrollRepaint && OnlyHiddenChanges(root.RootElement))
        {
            repaint = false;
            ApplyCompositeChanges();
        }
        // 纯滚动帧：只有滚动偏移变化，没有样式 / 布局 / 绘制变化，滚动条外观也没变。绘制之后若能证明安全，
        // PaintPass 会把损伤缩小到新露出的条带并提供帧缓冲位块搬移（design/18）。
        _allowScrollShift = ScrollShiftOptimization && !SuppressScrollShift && !geometryChanged && !_forceRepaint && !_scrollInkMixed
                            && !_scrollbarVisualChanged && dirty == ElementDirtyFlags.None && _shiftCandidate is not null;
        // 传给绘制阶段的几何标记只表示「墨迹可能变了」：纯 _forceRepaint（InvalidateAll、滚动条样式变化等）
        // 不改几何，墨迹沿用上一帧，只沿绘制脏路径重算即可。
        if (layoutRan || geometryChanged || root.HasDirtyComposite)
        {
            _unchangedTextInk = null;
            _textColorDamage?.Clear();
        }
        if (repaint && !layoutRan && !geometryChanged && !_forceRepaint && dirty == ElementDirtyFlags.None
            && !root.HasDirtyComposite && TryReuseTranslationFrame())
        {
            if (SuppressDamageTracking) _damageAll = true;
            CollectNewDamage();
            FinishFrameDamage(root);
        }
        else if (repaint)
        {
            // _lastGeometryFullWalk 仅描述最近一次布局遍历，不能把旧值带到后续纯滚动帧。
            PaintPass(root, geometryChanged || _scrollInkMixed,
                fullInk: layoutRan || _scrollPerspectiveMoved || (geometryChanged && _lastGeometryFullWalk) || ForceFullGeometryWalk);
        }
        else
        {
            _recordedUnits = _reusedUnits = 0;
            _recordedElements.Clear();
        }
        _unchangedTextInk = null;
        _textColorDamage?.Clear();
        if (root.HasDirtyComposite) ClearCompositeQueueFlags(root.SwapDirtyComposite());
        if (root.HasDirtyLiveText) ClearLiveTextQueueFlags(root.SwapDirtyLiveText());
        _scrollRepaint = _scrollInkMixed = _scrollPerspectiveMoved = false;
        _scrollbarVisualChanged = false;
        ClearAllFlags(root.RootElement);
        // 动画事件与下一帧的请求（继续采样进行中的动画，或为延迟阶段安排定时器）
        EndAnimationFrame(root);
        double paintMs = FrameClock.ElapsedMs(sw);
        LastTimings = new FrameTimings(styleMs, layoutMs, paintMs, styled, paragraphs, layoutRan, repaint, _frame.CommandCount, _recordedUnits, _reusedUnits);
        // 每帧最多一次的 scroll / scrollend（处理器可能写 State，下一帧生效）
        _scrollManager?.EndFrame();
    }

    void Attach(UIRoot root)
    {
        if (ReferenceEquals(_root, root)) return;
        if (_root is not null)
        {
            _root.RemoveObserver(_observer);
            if (ReferenceEquals(_root.Input.HitTester, _hitTester)) _root.Input.HitTester = null;
            if (ReferenceEquals(_root.Input.Scrolling, _scrollManager)) _root.Input.Scrolling = null;
        }
        if (_generated.Count > 0 || _markers.Count > 0 || _inlinePseudo.Count > 0) _pruneGenerated = true;
        _countersDirty = true;
        _stickyElements.Clear();
        _root = root;
        _ruleTargets?.Forget();
        root.AddObserver(_observer);
        _layerTree = null;
        _sceneFrame = null;
        _lastSceneDiff = null;
        _lastLayerTreeResult = null;
        _layerTreeBuilder.Reset();
        root.Input.HitTester = _hitTester;
        Scroll.Attach(root);
        root.Input.Scrolling = Scroll;
        AddPendingComponentSheets(root);
        _fullRestyle = true;
        _forceRepaint = true;
        _viewportChanged = true;
        _cacheEpoch++;
        _damageAll = true;
        LayeringChanged();
    }

    /// <summary>帧末清除剩余的脏标记（段落内部元素的布局 / 绘制标记、语义标记等）。只沿脏路径走。</summary>
    readonly Stack<Element> _clearStack = new();

    void ClearAllFlags(Element rootElement)
    {
        if ((rootElement.DirtyFlags | rootElement.DescendantDirtyFlags) == ElementDirtyFlags.None) return;
        var stack = _clearStack;
        stack.Clear();
        stack.Push(rootElement);
        while (stack.Count > 0)
        {
            var e = stack.Pop();
            if (e.DescendantDirtyFlags == ElementDirtyFlags.None)
            {
                e.ClearDirty(ElementDirtyFlags.All);
                continue;
            }
            var ch = e.DirtyBranches ?? e._children;
            e.ClearDirty(ElementDirtyFlags.All);
            for (int i = ch.Count - 1; i >= 0; i--)
            {
                var c = ch[i];
                if ((c.DirtyFlags | c.DescendantDirtyFlags) != ElementDirtyFlags.None) stack.Push(c);
            }
            // 行内格式化上下文的匿名段落（不在元素子节点中，标记由布局阶段与文本选择打上）
            if (e.Render?.Flow is { } flow)
                foreach (var a in flow.Anonymous)
                    if (a.DirtyFlags != ElementDirtyFlags.None) stack.Push(a);
        }
    }

    // ------------------------------------------------------------ 内联样式

    /// <summary>
    /// 按文本缓存解析后的内联样式（同样的 <c>Style</c> 文本只解析一次）。
    /// <paramref name="cacheable"/> 为 false（如运行时高频 <see cref="Element.SetStyleOverride"/> 产生的动态坐标字符串）时，
    /// 先尝试命中全局表与元素单槽缓存，未命中则只缓存于元素自身而不污染全局 2048 槽缓存（design/39 P0）。
    /// </summary>
    internal CssInlineStyle GetInlineStyle(string text, Element element, bool cacheable = true)
    {
        if (_inlineStyles.TryGetValue(text, out var style)) return style;
        if (_inlineStylesPrev.TryGetValue(text, out style))
        {
            if (cacheable)
            {
                if (_inlineStyles.Count >= InlineStyleGenCapacity) RotateInlineStyleCache();
                _inlineStyles[text] = style;
            }
            return style;
        }
        if (element.TryGetCachedDynamicInlineStyle(text, out var dyn) && dyn is not null) return dyn;
        // 仅位置不同的长样式通常只被当前元素使用。保留到该元素卸载即可，无须在全局表存入每一行。
        if (_lastInlineTemplate?.WithPixelOffset(text) is { } offset)
        {
            element.SetCachedDynamicInlineStyle(text, offset);
            return offset;
        }
        _inlineDiagnostics.Clear();
        style = CssInlineStyle.Parse(text, _inlineDiagnostics);
        if (_inlineDiagnostics.Count == 0 && style.Declarations.Count > 1 && text.Length <= 256)
            _lastInlineTemplate = style;
        if (cacheable)
        {
            if (_inlineStyles.Count >= InlineStyleGenCapacity) RotateInlineStyleCache();
            _inlineStyles[text] = style;
        }
        else
        {
            element.SetCachedDynamicInlineStyle(text, style);
        }
        if (_inlineDiagnostics.Count > 0 && _root is not null)
        {
            foreach (var d in _inlineDiagnostics)
                _root.ReportDiagnostic(new UIDiagnostic(d.Code,
                    d.Severity == CssDiagnosticSeverity.Error ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
                    "内联样式（" + element + "）：" + d.Message, element.Owner));
        }
        return style;
    }

    void RotateInlineStyleCache()
    {
        _inlineStylesPrev.Clear();
        (_inlineStyles, _inlineStylesPrev) = (_inlineStylesPrev, _inlineStyles);
    }

    // ------------------------------------------------------------ 样式

    struct StyleWork
    {
        public Element Element;
        public ComputedStyle? Parent;
        /// <summary>0：只在自身有标记时重算；1：重算自身；2：重算整棵子树；3：仅继承变量变化。</summary>
        public byte Mode;
        // 全量重算宽列表时只压入首项。非零表示尚未提交的下一个兄弟下标。
        public int NextSibling;
    }

    readonly Stack<StyleWork> _styleStack = new();

    /// <summary>样式阶段：重算脏元素的样式与伪元素，之后按树序求出计数器与依赖它们的生成文字（RenderPipeline.Counters.cs）。</summary>
    int StylePass(UIRoot root)
    {
        int count = StylePassCore(root);
        EvaluateCounters();
        return count;
    }

    int StylePassCore(UIRoot root)
    {
        if (_invalidationDirty)
        {
            _invalidation.Rebuild(_engine);
            _invalidationDirty = false;
        }
        var rootEl = root.RootElement;
        if (_viewportRestyle)
        {
            _viewportRestyle = false;
            if (!_fullRestyle) MarkDependent(rootEl, ComputedStyleFlags.DependsOnViewport | ComputedStyleFlags.DependsOnEnvironment | ComputedStyleFlags.DependsOnContainer);
        }
        if (_fontMetricsRestyle)
        {
            _fontMetricsRestyle = false;
            if (!_fullRestyle) MarkDependent(rootEl, ComputedStyleFlags.DependsOnFontMetrics);
        }
        // 只有本管线已标脏的连续规则替换可跳过全量重算。外部输入变化或容器查询仍走原路径。
        bool inputsChanged = _engine.InputGeneration != _resolvedInputGeneration;
        _resolvedInputGeneration = _engine.InputGeneration;
        if (inputsChanged) CounterStylesMayHaveChanged();
        bool full = _fullRestyle || (inputsChanged && (_targetedGeneration != _resolvedInputGeneration || (_targetedRules && _engine.HasContainerQueries)));
        _targetedGeneration = null;
        _targetedRules = false;
        if (full) _variableChildren?.Clear();
        _fullRestyle = false;
        if (!full && ((rootEl.DirtyFlags | rootEl.DescendantDirtyFlags) & ElementDirtyFlags.Style) == 0) return 0;

        int count = 0;
        var stack = _styleStack;
        stack.Clear();
        stack.Push(new StyleWork { Element = rootEl, Parent = null, Mode = full ? (byte)2 : (byte)0 });
        // 一次重算批次：:has() 的结果在批次内按 (选择器, 元素) 缓存
        // 同构的中间容器只透传变量。相同旧样式与同一新映射得到同一个不可变副本。
        // 只活到本轮样式遍历结束，不持有节点或跨帧的变量表。
        ComputedStyle? mapSource = null, mapResult = null;
        var batch = _engine.BeginRecalcBatch();
        try
        {
            while (stack.Count > 0)
            {
                var w = stack.Pop();
                var e = w.Element;
                var box = RenderBox.Get(e);
                if (e.IsTextNode)
                {
                    UpdateTextNodeStyle(e, box, w.Parent);
                    e.ClearDirty(ElementDirtyFlags.Style);
                    if (w.NextSibling != 0) PushNextSibling(w);
                    continue;
                }

                byte childMode = w.Mode == 2 || box.RestyleSubtree ? (byte)2 : (byte)0;
                bool changed = false;
                bool variablesOnly = false;
                bool self = w.Mode != 0 || box.RestyleSubtree || box.Style is null || (e.DirtyFlags & ElementDirtyFlags.Style) != 0;
                if (!self) box.ObservableStyle();
                if (self)
                {
                    var old = box.MaterializeLeaf();
                    bool repeatPaint = false;
                    bool inlineFastUsed = false;
                    bool widthOnly = false, widthDelta = false;
                    var previousBasis = box.WidthVariant ? box.BaseStyleNoInline : null;
                    bool inlineOnlyDirty = box.InlineStyleOnlyDirty;
                    box.InlineStyleOnlyDirty = false;
                    if (w.Mode != 0 || box.RestyleSubtree || full)
                        box.BaseStyleNoInline = null;
                    ComputedStyle next;
                    try
                    {
                        if (w.Mode == 3 && old is not null && box.VariablePlan is null)
                        {
                            var map = w.Parent!.CustomProperties;
                            if (ReferenceEquals(mapSource, old) && mapResult is not null && ReferenceEquals(mapResult.CustomProperties, map))
                                next = mapResult;
                            else
                            {
                                next = mapResult = old.WithInheritedMap(map);
                                mapSource = old;
                            }
                        }
                        else if ((inlineOnlyDirty || e.IsDynamicInlineStyle) && w.Mode == 0 && !box.RestyleSubtree && !full
                            && old is not null && w.Parent is not null
                            && box.InlineOverride is null && !e.HasStyleOverrides
                            && !_invalidation.UsesStyleAttribute
                            && _cssAnimations.Count == 0 && ComputedStyleChanged is null
                            && box.VariablePlan is null
                            && box.Before is null && box.After is null
                            && !_invalidation.MayGenerateContent(e)
                            && !HasCounterOps(old)
                            && e.InlineStyle is { Length: > 0 } rawInline
                            && TryResolveSimpleInlineOnly(e, box, w.Parent, rawInline, out var inlineNext))
                        {
                            count++;
                            // 严格语法已由 CSS 引擎验证；只标记规范的单条 width，不猜测复合声明。
                            widthOnly = rawInline.StartsWith("width:", StringComparison.Ordinal)
                                && rawInline.AsSpan(0, rawInline.Length - 1).IndexOf(';') < 0;
                            widthDelta = widthOnly && previousBasis is not null && ReferenceEquals(previousBasis, box.BaseStyleNoInline)
                                && inlineOnlyDirty && e.ChildCount == 0 && box.Kind == BoxKind.Container;
                            next = (widthDelta ? old.Width.Equals(inlineNext.Width) : ComputedStyle.ValueEquals(old, inlineNext)) ? old : inlineNext;
                            inlineFastUsed = true;
                        }
                        else
                        {
                            count++;
                            var replay = w.Mode == 3 && old is not null && box.VariablePlan is { } plan
                                ? _engine.ReplayVariables(plan, box.GetView(this), old, w.Parent!) : null;
                            if (replay is not null) next = replay;
                            else
                            {
                                next = ResolveStyle(e, box, w.Parent, out var basePlan);
                                NoteVariablePlan(e, box, next, basePlan, full);
                            }
                        }
                    }
                    catch (InsufficientExecutionStackException ex)
                    {
                        // 选择器匹配在极深的树上可能耗尽栈：保留旧样式（或继承父样式），报告后继续
                        root.ReportDiagnostic(new UIDiagnostic("AW0001", DiagnosticSeverity.Error, "样式计算失败：" + ex.Message, e.Owner));
                        next = old ?? w.Parent ?? ComputedStyle.Initial;
                        box.VariablePlan = StyleEngine.VariablePlan.Recalculate;
                        ForgetVariableChildren(e.Parent);
                    }
                    box.StyledClasses = e.Classes;
                    if (widthDelta && !ReferenceEquals(old, next))
                    {
                        bool mapped = !box.LayoutStyleDirty && ReferenceEquals(box.MappedStyle, old);
                        box.Style = next;
                        box.NoteWidthVariant(mapped);
                        ApplyStyleDifference(e, box, StyleDifference.Layout, old, next);
                    }
                    else if (!ReferenceEquals(old, next))
                    {
                        changed = true;
                        box.Style = next;
                        if (next.Display != CssDisplay.None) box.HiddenSettled = false;
                        if (next.Position == CssPosition.Sticky) _stickyElements.Add(e);
                        else if (old?.Position == CssPosition.Sticky) _stickyElements.Remove(e);
                        ComputedStyleChanged?.Invoke(e);
                        var diff = ComputedStyle.Diff(old, next);
                        ApplyStyleDifference(e, box, diff, old, next);
                        if (AffectsLayering(old, next)) LayeringChanged();
                        else if (w.NextSibling != 0 && old is not null && diff == StyleDifference.Paint && box.VariablePlan is null
                            && e is TextElement && e.Children.Count == 0)
                            repeatPaint = true;
                        variablesOnly = old is not null && diff == StyleDifference.CustomProperties && childMode == 0
                            && !box.RestyleChildren && (e.DescendantDirtyFlags & ElementDirtyFlags.Style) == 0
                            && CanDispatchVariables(old, next);
                        if (!variablesOnly && (old is null || InheritedChanged(old, next))) childMode = Math.Max(childMode, (byte)1);
                        // 子元素的块级化（CSS Display 3 §2.7）取决于本元素是不是 flex / grid 容器：变了时子元素的计算 display 随之变化
                        else if (old is not null && BlockifiesChildren(old.Display) != BlockifiesChildren(next.Display)) childMode = Math.Max(childMode, (byte)1);
                        // 祖先的 display:none 切换会停止或重启后代的动画，包括暂停和延迟的动画。其余后代的计算样式不受影响，不重算。
                        if (old is not null && childMode < 2 && (old.Display == CssDisplay.None) != (next.Display == CssDisplay.None))
                            MarkAnimatedDescendants(e);
                        if (old is not null && (DecorationChanged(old, next) || (_inlineFormatting && (DecorationColorChanged(old, next) || DecorationBarrierChanged(old, next)))))
                            MarkDecoratedText(e);
                    }
                    if (widthOnly && !widthDelta) box.NoteWidthVariant(false);
                    if (!inlineFastUsed)
                    {
                        // 伪元素（::before / ::after / ::marker / ::placeholder / ::selection）随原始元素一起重算（RenderPipeline.Pseudo.cs）
                        UpdatePseudoElements(e, box);
                        // 计数器：元素是否参与、参与的输入是否变化（RenderPipeline.Counters.cs）
                        UpdateCounterMembership(e, box, old);
                    }
                    if (repeatPaint && w.Parent is not null)
                    {
                        int consumed = ApplySiblingPaintStyles(box, w.Parent, old!, next, w.NextSibling);
                        count += consumed;
                        w.NextSibling += consumed;
                    }
                }
                // 必须先放回兄弟，再压入当前节点的子树，保持原有深度优先顺序。
                if (w.NextSibling != 0) PushNextSibling(w);
                box.RestyleSubtree = false;
                byte directMode = childMode;
                if (box.RestyleChildren) directMode = Math.Max(directMode, box.RestyleChildSubtrees ? (byte)2 : (byte)1);
                box.RestyleChildren = box.RestyleChildSubtrees = false;
                bool descend = directMode != 0 || changed || (e.DescendantDirtyFlags & ElementDirtyFlags.Style) != 0;
                var ch = directMode == 0 && !changed ? e.DirtyBranches ?? e.Children : e.Children;
                e.ClearDirty(ElementDirtyFlags.Style);
                if (!descend) continue;
                if (variablesOnly)
                {
                    count += DispatchVariables(box, box.Style!);
                    continue;
                }
                if (directMode != 0) box.DeferredChildMaps = false;
                var parentStyle = box.Style;
                if (full && directMode == 2 && ch.Count >= 17 && ch[0] is TextElement { Render.Style: not null }
                    && ComputedStyleChanged is null)
                {
                    stack.Push(new StyleWork { Element = ch[0], Parent = parentStyle, Mode = 2, NextSibling = 1 });
                    continue;
                }
                for (int i = ch.Count - 1; i >= 0; i--)
                {
                    var c = ch[i];
                    // 文本节点共享父元素的样式对象：父样式换了实例就要同步（便宜，只比较几个分组）
                    if (c.IsTextNode && changed)
                    {
                        stack.Push(new StyleWork { Element = c, Parent = parentStyle, Mode = directMode });
                        continue;
                    }
                    // 子元素对非继承属性用了 inherit：父样式换了实例（可能只是非继承分组变化）就要重算它
                    if (directMode == 0 && changed && c.Render?.Style is { } cs && (cs.Flags & ComputedStyleFlags.InheritsNonInherited) != 0)
                    {
                        stack.Push(new StyleWork { Element = c, Parent = parentStyle, Mode = 1 });
                        continue;
                    }
                    if (directMode == 0 && ((c.DirtyFlags | c.DescendantDirtyFlags) & ElementDirtyFlags.Style) == 0
                        && c.Render is { } cb && (cb.Style is not null || c.IsTextNode) && !cb.RestyleSubtree && !cb.RestyleChildren)
                        continue;
                    stack.Push(new StyleWork { Element = c, Parent = parentStyle, Mode = directMode });
                }
            }
        }
        finally
        {
            batch.Dispose();
        }
        return count;
    }

    internal long BatchedPaintLeaves { get; private set; }

    /// <summary>
    /// 仅内联样式变化时的增量直用快路径：首次命中动态内联样式元素时缓存其不含内联样式的基础 <see cref="ComputedStyle"/>
    /// （同类元素通过 <see cref="StyleEngine"/> 匹配缓存共享同一实例），后续帧直接将简单定位/尺寸/不透明度内联声明
    /// 写时复制叠加到基础样式，跳过选择器索引匹配、级联与完整计算值求值。
    /// </summary>
    bool TryResolveSimpleInlineOnly(Element e, RenderBox box, ComputedStyle parent, string rawInline, out ComputedStyle result)
    {
        result = null!;
        if (!e.IsDynamicInlineStyle) return false;
        var baseStyle = box.BaseStyleNoInline;
        if (baseStyle is null || !ReferenceEquals(box.BaseStyleParent, parent) || box.BaseStyleGen != _resolvedInputGeneration)
        {
            baseStyle = _engine.ResolveBaseWithoutInline(box.GetView(this), parent);
            if (baseStyle is null
                || Css.Animation.CssAnimator.HasAnimationDeclarations(baseStyle)
                || HasCounterOps(baseStyle))
            {
                box.BaseStyleNoInline = null;
                return false;
            }
            box.BaseStyleNoInline = baseStyle;
            box.BaseStyleParent = parent;
            box.BaseStyleGen = _resolvedInputGeneration;
        }
        return _engine.TryApplySimpleInlineFast(baseStyle, rawInline, out result);
    }

    void PushNextSibling(StyleWork work)
    {
        var siblings = work.Element.Parent!.Children;
        if (work.NextSibling >= siblings.Count) return;
        work.Element = siblings[work.NextSibling++];
        _styleStack.Push(work);
    }

    // 普通共享键已覆盖标签、类名和属性。与本批无关的伪元素规则不应禁用整个窗口的批处理。
    // 遇到不能共享的行即停，调用者从该行继续普通遍历。
    int ApplySiblingPaintStyles(RenderBox first, ComputedStyle parent, ComputedStyle old, ComputedStyle next, int start)
    {
        var siblings = first.Element.Parent!.Children;
        if (siblings.Count - start < 16 || ComputedStyleChanged is not null || _cssAnimations.Count != 0 || old.IsAnimatedSample || next.IsAnimatedSample
            || _engine.HasContainerQueries || _invalidation.MayGenerateContent(first.Element)
            || _markers.Count != 0 || _inlinePseudo.Count != 0 || _invalidation.UsesFirstLine || _invalidation.UsesFirstLetter
            || old.Display != next.Display || next.Display == CssDisplay.ListItem || IsTablePartDisplay(next.Display)
            || next.ContainerType != CssContainerType.Normal || HasCounterOps(old) || HasCounterOps(next)
            || CompositeOnlyChange(old, next) || !_engine.CanRepeatPaintStyle(first, parent, next)) return 0;

        bool checkGutter = _gutterBoxes.Count != 0 || EffectiveScrollbarStyle == ScrollbarStyle.Classic;
        int count = 0;
        for (int i = start; i < siblings.Count; i++)
        {
            if (siblings[i] is not TextElement e || e.Children.Count != 0
                || !ReferenceEquals(e.Parent, first.Element.Parent)
                || e.Render is not { RestyleSubtree: false, RestyleChildren: false, VariablePlan: null } box
                || !ReferenceEquals(box.Style, old) || !StyleEngine.SamePlainKey(first, box.GetView(this))
                || (_generated.Count != 0 && (box.Before is not null || box.After is not null))
                || (_counterNodes.Count != 0 && _counterNodes.Contains(e))) break;
            box.StyledClasses = e.Classes;
            box.Style = next;
            box.DeferredChildMaps = false;
            if (checkGutter && GutterStale(e, box))
            {
                box.LayoutStyleDirty = true;
                e.MarkDirty(ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
            }
            else if (_root!.TrackInvalidation) e.MarkDirty(ElementDirtyFlags.Paint);
            else e.MarkDirtyQuiet(ElementDirtyFlags.Paint);
            e.ClearDirty(ElementDirtyFlags.Style);
            count++;
        }
        BatchedPaintLeaves += count;
        return count;
    }

    /// <summary>容器的子元素是否被块级化（与 StyleEngine 的块级化条件一致）。</summary>
    static bool BlockifiesChildren(CssDisplay d) =>
        d is CssDisplay.Flex or CssDisplay.InlineFlex or CssDisplay.Grid or CssDisplay.InlineGrid or CssDisplay.WebkitBox or CssDisplay.WebkitInlineBox;

    /// <summary>
    /// 子元素的计算值可能随之变化：继承分组、自定义属性，以及沿树传递的根字号 / 根行高（rem、rlh）。
    /// 样式引擎在结果不变时沿用旧的分组实例（StyleBuilder.ShareEqualGroups），所以引用相同即内容相同；
    /// 根字号不在分组里，中间元素自己设置了 font-size 时它的字体分组不变，必须单独比较。
    /// </summary>
    static bool InheritedChanged(ComputedStyle a, ComputedStyle b) =>
        !ReferenceEquals(a.FontGroup, b.FontGroup) || !ReferenceEquals(a.TextGroup, b.TextGroup)
        || !ReferenceEquals(a.InteractionGroup, b.InteractionGroup) || !ReferenceEquals(a.CustomProperties, b.CustomProperties)
        || a.RootFontSize != b.RootFontSize || a.RootLineHeight != b.RootLineHeight;

    void ApplyStyleDifference(Element e, RenderBox box, Css.Values.StyleDifference diff, ComputedStyle? old, ComputedStyle next)
    {
        const Css.Values.StyleDifference layout = Css.Values.StyleDifference.Structure | Css.Values.StyleDifference.Layout;
        const Css.Values.StyleDifference paint = Css.Values.StyleDifference.Paint | Css.Values.StyleDifference.Composite;
        // 表格部件：visibility: collapse 影响布局，折叠边框的格线由表格绘制（RenderPipeline.TableCollapse.cs）
        if (_tableLayout && old is not null) OnTablePartStyleChanged(e, box, old, next);
        if ((diff & layout) != 0)
        {
            box.LayoutStyleDirty = true;
            e.MarkDirty(ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
            OnDisplayChangedForTables(e, old, next);
        }
        else if ((diff & paint) != 0)
        {
            // 只改了变换 / 不透明度 / 滤镜等合成属性：元素自己的录制单元仍然有效（见 RenderPipeline.Effects.cs）
            if (!OnCompositeOnlyChange(e, box, old, next)) e.MarkDirty(ElementDirtyFlags.Paint);
        }
    }

    /// <summary>文本节点没有自己的样式：与父元素共享计算样式，只在影响文本的部分变化时标脏。</summary>
    static void UpdateTextNodeStyle(Element e, RenderBox box, ComputedStyle? parent)
    {
        var old = box.Style;
        if (ReferenceEquals(old, parent)) return;
        box.Style = parent;
        if (old is null || parent is null)
        {
            e.MarkDirty(ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
            return;
        }
        bool layout = !ReferenceEquals(old.FontGroup, parent.FontGroup) && !old.FontGroup.Equals(parent.FontGroup);
        bool paint = false;
        if (!ReferenceEquals(old.TextGroup, parent.TextGroup))
        {
            var a = old.TextGroup;
            var b = parent.TextGroup;
            if (a.TextAlign != b.TextAlign || a.WhiteSpace != b.WhiteSpace || a.WordBreak != b.WordBreak || a.OverflowWrap != b.OverflowWrap
                || TextLayoutChanged(a, b))
                layout = true;
            else if (!a.Color.Equals(b.Color) || a.Visibility != b.Visibility || TextPaintChanged(a, b))
                paint = true;
        }
        // 文本装饰不继承但传播到后代的文本（父元素的装饰变化要重建段落），行数截断属于父元素的盒
        if (!ReferenceEquals(old.EffectsGroup, parent.EffectsGroup) && DecorationChanged(old, parent)) paint = true;
        if (old.WebkitLineClamp != parent.WebkitLineClamp || old.Display != parent.Display || old.WebkitBoxOrient != parent.WebkitBoxOrient) layout = true;
        if (old.TextOverflow != parent.TextOverflow || old.OverflowX != parent.OverflowX) layout = true;
        if (layout) e.MarkDirty(ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
        else if (paint) e.MarkDirty(ElementDirtyFlags.Paint);
    }

    /// <summary>
    /// <paramref name="e"/> 的 <c>display: none</c> 切换后，标记子树中声明了动画或有动画 / 过渡状态的元素（含 ::before / ::after 的原始元素）。
    /// 只在样式阶段处理 <paramref name="e"/> 时调用：标记止于 <paramref name="e"/>，随后由同一遍历处理并清除。
    /// </summary>
    void MarkAnimatedDescendants(Element e)
    {
        var stack = _clearStack;
        stack.Clear();
        var children = e.Children;
        for (int i = children.Count - 1; i >= 0; i--) stack.Push(children[i]);
        try
        {
            while (stack.Count > 0)
            {
                var c = stack.Pop();
                // 没有样式的元素由样式阶段首次解析
                if (c.IsTextNode || c.Render is not { Style: { } style } box) continue;
                if (IsAnimated(c, style)
                    || (_generated.Count != 0 && (IsAnimatedPseudo(box.Before) || IsAnimatedPseudo(box.After))))
                {
                    e.NoteDescendantDirtyQuiet(ElementDirtyFlags.Style);
                    c.MarkDirtyQuiet(ElementDirtyFlags.Style);
                }
                // 自身已隐藏：后代本来就不渲染，祖先切换不改变它们
                if (style.Display == CssDisplay.None) continue;
                var ch = c.Children;
                for (int i = ch.Count - 1; i >= 0; i--) stack.Push(ch[i]);
            }
        }
        finally
        {
            stack.Clear();
        }
    }

    // 只声明了过渡而没有运行中的过渡时不受祖先切换影响：过渡只看元素自身样式的前后差异。
    bool IsAnimated(Element e, ComputedStyle style)
    {
        if (_cssAnimations.Count != 0 && _cssAnimations.ContainsKey(e)) return true;
        var names = style.AnimationName;
        for (int i = 0; i < names.Count; i++)
            if (names[i].Length > 0) return true;
        return false;
    }

    bool IsAnimatedPseudo(Element? pseudo) => pseudo?.Render?.Style is { } style && IsAnimated(pseudo, style);

    /// <summary>视口尺寸变化但媒体查询结果未变（或字体集合变化）：只重算带有 <paramref name="flags"/> 中依赖标记的元素。</summary>
    void MarkDependent(Element rootEl, ComputedStyleFlags flags)
    {
        var stack = _clearStack;
        stack.Clear();
        stack.Push(rootEl);
        try
        {
            while (stack.Count > 0)
            {
                var e = stack.Pop();
                if (e.Render?.Style is { } s && !e.IsTextNode && (s.Flags & flags) != 0)
                    e.MarkDirty(ElementDirtyFlags.Style);
                var ch = e.Children;
                for (int i = ch.Count - 1; i >= 0; i--) stack.Push(ch[i]);
            }
        }
        finally
        {
            stack.Clear();
        }
    }

    // ------------------------------------------------------------ 失效（元素树观察者）

    /// <summary>
    /// 把选择器输入的变化翻译成样式失效范围：只影响自身（元素的 Style 标记已由元素打上）、影响子树，或影响兄弟。
    /// </summary>
    sealed class PipelineObserver : ElementTreeObserver
    {
        readonly RenderPipeline _p;

        public PipelineObserver(RenderPipeline p) => _p = p;

        StyleInvalidation Inv => _p.EnsureInvalidation();

        void InvalidateHas(StyleInvalidation inv, Element element, bool inclusive)
        {
            // of :has(...) 的锚点未必是本次匹配的主体。只对可能影响 :has 的输入回退。
            if (inv.HasRelationalNthFilter || inv.HasAmbiguousAnchor) _p._fullRestyle = true;
            inv.InvalidateHas(element, inclusive);
        }

        static void Deep(Element e, RestyleScope scope)
        {
            if (scope == RestyleScope.Self) return;
            if (e.Render is { } box) box.RestyleSubtree = true;
            if (scope >= RestyleScope.NextSibling) RestyleSiblings(e, scope == RestyleScope.NextSibling);
        }

        static void RestyleSiblings(Element e, bool adjacent)
        {
            if (e.Parent is not { } parent) return;
            if (adjacent)
            {
                e.NextElementSibling?.MarkDirty(ElementDirtyFlags.Style);
                return;
            }
            var pb = RenderBox.Get(parent);
            pb.RestyleChildren = pb.RestyleChildSubtrees = true;
            parent.MarkDirty(ElementDirtyFlags.Style);
        }

        public override void OnClassesChanged(Element element)
        {
            _p._ruleTargets?.Forget();
            var old = element.Render?.StyledClasses;
            var now = element.Classes;
            var inv = Inv;
            if (inv.HasRelevantClassChange(old, now) || inv.Has.IsRelevantAttribute("class")) InvalidateHas(inv, element, inclusive: false);
            // ::before / ::after 的候选键可能变化：元素自身已标记样式失效，伪元素随之重算
            // 下标遍历：对 IReadOnlyList 用 foreach 会为每次 class 变化分配枚举器
            // 一次可能同时移除和添加多个键。先合并它们的范围，避免第一个局部键掩盖后面的兄弟依赖。
            var scope = inv.AttributeScope("class");
            if (old is not null)
            {
                for (int i = 0; i < old.Count && scope != RestyleScope.Siblings; i++)
                {
                    var effect = inv.ClassScope(old[i]);
                    if (effect > scope && !element.HasClass(old[i])) scope = effect;
                }
            }
            nextClass:
            for (int n = 0; n < now.Count && scope != RestyleScope.Siblings; n++)
            {
                var c = now[n];
                var effect = inv.ClassScope(c);
                if (effect <= scope) continue;
                if (old is not null)
                    for (int i = 0; i < old.Count; i++)
                        if (string.Equals(old[i], c, StringComparison.Ordinal)) continue nextClass;
                scope = effect;
            }
            Deep(element, scope);
        }

        public override void OnIdChanged(Element element, string? oldId)
        {
            _p._ruleTargets?.Forget();
            var inv = Inv;
            var scope = inv.AttributeScope("id");
            var removed = inv.IdScope(oldId);
            var added = inv.IdScope(element.Id);
            if (removed > scope) scope = removed;
            if (added > scope) scope = added;
            Deep(element, scope);
            if (inv.Has.IsRelevantId(oldId) || inv.Has.IsRelevantId(element.Id) || inv.Has.IsRelevantAttribute("id")) InvalidateHas(inv, element, inclusive: false);
        }

        public override void OnAttributeChanged(Element element, string name, string? oldValue) => AttributeOrProperty(element, name);

        public override void OnPropertyChanged(Element element, string name) => AttributeOrProperty(element, name);

        public override void OnInlineStyleChanged(Element element)
        {
            // [style] 读取内联样式文本。普通动态样式更新不需要传播到其他元素。
            var inv = Inv;
            if (inv.UsesStyleAttribute) Deep(element, inv.AttributeScope("style"));
            if (inv.Has.IsRelevantAttribute("style")) InvalidateHas(inv, element, inclusive: false);
        }

        void AttributeOrProperty(Element element, string name)
        {
            var inv = Inv;
            var scope = inv.AttributeScope(name);
            // attr() 读取的属性：反射字段（输入框的 value 等）变化时元素本身也要重算（普通属性的变化已由元素标记）
            if (scope != RestyleScope.Self || inv.IsAttrFunctionName(name)) element.MarkDirty(ElementDirtyFlags.Style);
            // 状态伪类可能只出现在 :has() 参数中，和普通选择器的依赖分开收集。
            bool state = (inv.UsesStatePseudoClasses || inv.Has.UsesStatePseudoClasses) && StyleInvalidation.IsStateAttribute(name);
            // 状态伪类（:invalid、:read-write ...）：属性或输入框的值变化后元素自身重算；用在非主体位置时连带子树
            if (state && inv.UsesStatePseudoClasses)
            {
                element.MarkDirty(ElementDirtyFlags.Style);
                if (inv.StateScope > scope) scope = inv.StateScope;
            }
            bool inHas = inv.Has.IsRelevantAttribute(name);
            // 后代也继承 :lang() / :dir()，当前元素自身可能就是 :has() 的锚点。
            bool inherited = inHas && (name.Equals("dir", StringComparison.OrdinalIgnoreCase)
                || name.Equals("lang", StringComparison.OrdinalIgnoreCase));
            if (inherited && scope == RestyleScope.Self)
            {
                element.MarkDirty(ElementDirtyFlags.Style);
                scope = RestyleScope.Subtree;
            }
            Deep(element, scope);
            if (inHas || (state && inv.Has.UsesStatePseudoClasses)) InvalidateHas(inv, element, inclusive: inherited);
            // 表格的 colspan / rowspan / span 是布局样式的表现提示（RenderPipeline.Tables.cs）
            if (name is "colspan" or "rowspan" or "span") _p.OnTableSpanAttributeChanged(element);
            // 表格元素的 width / height 属性是表现提示（ElementStyleView.TableHintText）
            else if (name is "width" or "height") _p.OnTableSizeAttributeChanged(element);
        }

        public override void OnPseudoStatesChanged(Element element, PseudoStates oldStates)
        {
            var changed = oldStates ^ element.States;
            var inv = Inv;
            if (inv.StateChangeAffectsDeep(element, changed) && element.Render is { } box)
            {
                box.RestyleSubtree = true;
                element.MarkDirty(ElementDirtyFlags.Style);
            }
            if (inv.StateChangeAffectsSibling(element, changed)) RestyleSiblings(element, inv.OnlyAdjacentSibling);
            if ((changed & (PseudoStates)(int)inv.Has.States) != 0) InvalidateHas(inv, element, inclusive: false); // 两个枚举的位定义相同
            // 输入框的光标由绘制阶段按焦点画出：即使没有任何 :focus 规则（计算样式不变）也要重绘
            if (element is InputElement && (changed & PseudoStates.Focus) != 0) element.MarkDirty(ElementDirtyFlags.Overlay);
        }

        public override void OnTextChanged(Element element)
        {
            var inv = Inv;
            if (inv.Has.UsesStructural && (element.IsTextNode ? element.Parent : element) is { } host)
            {
                InvalidateHas(inv, host, inclusive: true);
                inv = Inv; // 帧外同步回调可能改变样式表
            }
            if (!inv.UsesEmpty) return;
            var target = element.IsTextNode ? element.Parent : element;
            target?.MarkDirty(ElementDirtyFlags.Style);
            if (target is not null) Deep(target, Inv.EmptyScope);
        }

        void Structure(Element parent)
        {
            if (Inv.EmptyScope != RestyleScope.Self)
            {
                parent.MarkDirty(ElementDirtyFlags.Style);
                Deep(parent, Inv.EmptyScope);
            }
            if (ReferenceEquals(_p._structureBatchParent, parent))
            {
                _p._structureBatchDirty = true;
                return;
            }
            Inv.InvalidateStructure(parent);
        }

        public override void OnChildInserted(Element parent, Element child)
        {
            _p._ruleTargets?.Forget();
            _p.ForgetVariableChildren(parent);
            _p.ForgetVariableChildren(parent.Parent);
            _p.OnCounterStructureChanged(child, inserted: true);
            UnsettleHidden(parent);
            // 新子树还没有样式：是否影响层叠结构由样式阶段对每个新元素判断（AffectsLayering(null, 新样式)）
            Structure(parent);
            if (Inv.Has.UsesHas) InvalidateHas(Inv, child, inclusive: false);
        }

        public override void OnChildRemoved(Element parent, Element child)
        {
            _p._ruleTargets?.Forget();
            _p.ForgetVariableChildren(parent);
            _p.ForgetVariableChildren(parent.Parent);
            if (Inv.Has.UsesHas) InvalidateHas(Inv, parent, inclusive: true);
            _p.OnSubtreeRemoved(parent, child);
            // ::first-line / ::first-letter 的容器登记（_inlinePseudo）也在这里清理：页面可能只有这两种伪元素、没有 ::before / ::marker
            if (_p._generated.Count > 0 || _p._markers.Count > 0 || _p._inlinePseudo.Count > 0) _p._pruneGenerated = true;
            _p.OnCounterStructureChanged(child, inserted: false);
            _p.PruneRemovedSubtreeRegistrations(child);
            _p._scrollManager?.OnSubtreeRemoved(child);
            ReplacedContent.ReleaseSubtree(child);
            if (_p._inlineFormatting) _p.DetachAnonymousBlocks(child);
            Structure(parent);
        }

        public override void OnChildMoved(Element parent, Element child, Element? before)
        {
            _p.ForgetVariableChildren(parent);
            _p.OnCounterStructureChanged(child, inserted: false);
            _p.OnChildMovedDamage(child);
            if (_p.SubtreeHasLayered(child)) _p.LayeringChanged();
            Structure(parent);
            if (Inv.Has.HasSiblingRelative || Inv.Has.UsesStructural) InvalidateHas(Inv, parent, inclusive: true);
        }
    }

    Element? _structureBatchParent;
    bool _structureBatchDirty;

    /// <summary>协调器批量同步同一父元素的子节点期间合并结构失效，避免 N 次插删触发 O(N²·R) 扫描。</summary>
    internal void BeginStructureBatch(Element parent)
    {
        _structureBatchParent = parent;
        _structureBatchDirty = false;
    }

    internal void EndStructureBatch()
    {
        var p = _structureBatchParent;
        bool dirty = _structureBatchDirty;
        _structureBatchParent = null;
        _structureBatchDirty = false;
        if (dirty && p is not null) _invalidation.InvalidateStructure(p);
    }

    /// <summary>
    /// 伪状态变化是否需要重算元素自身的样式（见 <see cref="StyleInvalidation.StateChangeAffectsSelf"/>）；
    /// 匹配非主体位置（后代依赖）的状态也需要标记自身以便样式阶段向子树传播。
    /// </summary>
    internal bool PseudoStatesAffectStyle(UIRoot root, Element element, PseudoStates changed)
    {
        if (!ReferenceEquals(_root, root)) return true;
        var inv = EnsureInvalidation();
        return inv.StateChangeAffectsSelf(element, changed) || inv.StateChangeAffectsDeep(element, changed);
    }

    StyleInvalidation EnsureInvalidation()
    {
        if (_invalidationDirty)
        {
            _invalidation.Rebuild(_engine);
            _invalidationDirty = false;
        }
        return _invalidation;
    }
}
