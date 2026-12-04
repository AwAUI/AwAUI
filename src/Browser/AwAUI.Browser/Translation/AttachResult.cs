using System.Runtime.CompilerServices;

namespace AwAUI.Browser;

/// <summary>成功附加 canvas 后的初始度量与上下文属性。</summary>
internal readonly record struct AttachedCanvas(
    double CssWidth,
    double CssHeight,
    double DevicePixelRatio,
    double DeviceWidth,
    double DeviceHeight,
    bool Alpha,
    bool Visible)
{
    public CanvasMetrics Metrics => CanvasMetrics.Compute(CssWidth, CssHeight, DevicePixelRatio, DeviceWidth, DeviceHeight);
}

/// <summary>找不到该 id 的元素，或它不是 &lt;canvas&gt;。</summary>
internal readonly struct AttachNotFound;

/// <summary>该 canvas 已附加为另一个窗口。</summary>
internal readonly struct AttachAlreadyAttached;

/// <summary>取不到 2D 上下文（canvas 已有 WebGL / bitmaprenderer 上下文，或已 transferControlToOffscreen）。</summary>
internal readonly struct AttachNoContext;

/// <summary>
/// 解析 JS 端 attachCanvas 返回的数字数组（零装箱自定义 C# 15 Union，彻底替代旧 <c>AttachStatus</c> + NaN 哨兵）：
/// 成功为 <see cref="AttachedCanvas"/>；失败为 <see cref="AttachNotFound"/>、<see cref="AttachAlreadyAttached"/> 或 <see cref="AttachNoContext"/>。
/// </summary>
[Union]
internal readonly struct AttachResult
{
    public const double ErrorAlreadyAttached = -1, ErrorNoContext = -2;
    const int Fields = 7;

    const byte TagNotFound = 0, TagAlreadyAttached = 1, TagNoContext = 2, TagOk = 3;

    readonly byte _tag;
    readonly AttachedCanvas _canvas;

    public AttachResult(AttachedCanvas canvas) { _tag = TagOk; _canvas = canvas; }
    public AttachResult(AttachNotFound _) { _tag = TagNotFound; _canvas = default; }
    public AttachResult(AttachAlreadyAttached _) { _tag = TagAlreadyAttached; _canvas = default; }
    public AttachResult(AttachNoContext _) { _tag = TagNoContext; _canvas = default; }

    public bool HasValue => true;

    public object? Value => _tag switch
    {
        TagOk => _canvas,
        TagAlreadyAttached => default(AttachAlreadyAttached),
        TagNoContext => default(AttachNoContext),
        _ => default(AttachNotFound),
    };

    public bool TryGetValue(out AttachedCanvas value)
    {
        if (_tag == TagOk) { value = _canvas; return true; }
        value = default;
        return false;
    }

    public bool TryGetValue(out AttachNotFound value) { value = default; return _tag == TagNotFound; }
    public bool TryGetValue(out AttachAlreadyAttached value) { value = default; return _tag == TagAlreadyAttached; }
    public bool TryGetValue(out AttachNoContext value) { value = default; return _tag == TagNoContext; }

    public static AttachResult Parse(double[]? values, bool requestedAlpha)
    {
        if (values is null || values.Length == 0) return default(AttachNotFound);
        if (values.Length < Fields)
        {
            return values[0] == ErrorAlreadyAttached ? default(AttachAlreadyAttached)
                : values[0] == ErrorNoContext ? default(AttachNoContext)
                : default(AttachNotFound);
        }
        // 未知 / 非法的标志值按调用方请求的透明度与「可见」处理
        bool alpha = values[5] == 1 || (values[5] != 0 && requestedAlpha);
        bool visible = values[6] != 0;
        return new AttachedCanvas(values[0], values[1], values[2], values[3], values[4], alpha, visible);
    }
}
