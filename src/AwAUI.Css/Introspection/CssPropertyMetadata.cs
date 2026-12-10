using System;
using AwAUI.Css.Values;

namespace AwAUI.Css.Introspection;

/// <summary>
/// 属性值种类（IDE 用的粗分类）：只描述“这个属性期望什么样的值”，不参与运行时解析。
/// 由 <c>Properties.json</c> 的 <c>type</c> 字段在生成期映射得到（见 CssPropertyGen 的 ValueKinds）。
/// </summary>
public enum CssValueKind : byte
{
    /// <summary>无法归类（未知类型）。</summary>
    Unknown,
    /// <summary>关键字/枚举值（如 <c>display: flex</c>）。</summary>
    Keyword,
    /// <summary>长度、百分比或尺寸关键字（如 <c>width: 12px</c>、<c>width: auto</c>）。</summary>
    Length,
    /// <summary>数值（如 <c>opacity: .5</c>）。</summary>
    Number,
    /// <summary>整数（如 <c>z-index: 3</c>）。</summary>
    Integer,
    /// <summary>颜色（命名色、<c>rgb()</c>、<c>oklch()</c>、<c>color-mix()</c> 等）。</summary>
    Color,
    /// <summary>图像或背景图层（如 <c>url()</c>、渐变）。</summary>
    Image,
    /// <summary>阴影列表。</summary>
    Shadow,
    /// <summary>字体族列表。</summary>
    FontFamily,
    /// <summary>变换（<c>translate</c>、<c>rotate</c>、<c>matrix()</c> 等）。</summary>
    Transform,
    /// <summary>滤镜列表。</summary>
    Filter,
    /// <summary>裁剪路径。</summary>
    ClipPath,
    /// <summary>网格轨道/区域语法。</summary>
    Grid,
    /// <summary>位置（<c>left 10px top 20%</c>）。</summary>
    Position,
    /// <summary>宽高比（<c>16 / 9</c>）。</summary>
    Ratio,
    /// <summary>时间（<c>200ms</c>）。</summary>
    Time,
    /// <summary>缓动函数（<c>ease</c>、<c>cubic-bezier()</c>）。</summary>
    Easing,
    /// <summary>内容或计数器语法（<c>counter()</c>、引号等）。</summary>
    Content,
    /// <summary>自定义标识符（动画名、过渡属性名等）。</summary>
    CustomIdent,
    /// <summary>原样透传的语法（如 mask 系列）。</summary>
    Raw,
    /// <summary>简写属性（展开为长属性）。</summary>
    Shorthand,
}

/// <summary>清单中 <c>flags</c> 字段对应的位标志（与解析器的 <c>ValueFlags</c> 一一对应）。</summary>
[Flags]
public enum CssPropertyFlags : byte
{
    /// <summary>无额外关键字。</summary>
    None = 0,
    /// <summary>接受 <c>auto</c>。</summary>
    AllowAuto = 1 << 0,
    /// <summary>接受 <c>none</c>。</summary>
    AllowNone = 1 << 1,
    /// <summary>接受 <c>normal</c>。</summary>
    AllowNormal = 1 << 2,
    /// <summary>接受 <c>min-content</c> / <c>max-content</c> / <c>fit-content</c>。</summary>
    AllowIntrinsic = 1 << 3,
    /// <summary>接受 <c>content</c>。</summary>
    AllowContent = 1 << 4,
    /// <summary>数值不得为负。</summary>
    NonNegative = 1 << 5,
}

/// <summary>
/// 单个属性的内省元数据（由 <c>Properties.json</c> 生成）：供 IDE 的补全、悬浮与取值校验使用。
/// 只读结构，关键字来自静态数组，查询不分配内存。
/// </summary>
public readonly struct CssPropertyMetadata
{
    readonly string[]? _keywords;

    internal CssPropertyMetadata(CssPropertyId id, string name, CssValueKind kind, bool inherited, bool acceptsVar,
        bool acceptsCalc, CssPropertyFlags flags, string? initial, string[]? keywords)
    {
        Id = id;
        Name = name;
        Kind = kind;
        Inherited = inherited;
        AcceptsVar = acceptsVar;
        AcceptsCalc = acceptsCalc;
        Flags = flags;
        InitialText = initial;
        _keywords = keywords;
    }

    /// <summary>属性 ID（与 <see cref="CssPropertyId"/> 对应）。</summary>
    public CssPropertyId Id { get; }

    /// <summary>属性名（kebab-case，ASCII 小写）。</summary>
    public string Name { get; }

    /// <summary>值种类。</summary>
    public CssValueKind Kind { get; }

    /// <summary>是否继承。</summary>
    public bool Inherited { get; }

    /// <summary>是否接受 <c>var()</c>（CSS 自定义属性替换；所有属性均为真）。</summary>
    public bool AcceptsVar { get; }

    /// <summary>是否接受 <c>calc()</c> 等数学函数。</summary>
    public bool AcceptsCalc { get; }

    /// <summary>清单中声明的关键字标志。</summary>
    public CssPropertyFlags Flags { get; }

    /// <summary>初始值的 CSS 文本；简写或未知时为 null。</summary>
    public string? InitialText { get; }

    /// <summary>是否为简写属性。</summary>
    public bool IsShorthand => Kind == CssValueKind.Shorthand;

    /// <summary>该属性接受的关键字/枚举值（不含 CSS 全局关键字）；没有时为空。</summary>
    public ReadOnlySpan<string> Keywords => _keywords is null ? ReadOnlySpan<string>.Empty : _keywords;

    /// <summary>是否接受某个关键字（ASCII 大小写不敏感）。</summary>
    public bool HasKeyword(string value)
    {
        if (value is null) return false;
        foreach (var keyword in Keywords)
            if (string.Equals(keyword, value, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public override string ToString() => Name;
}
