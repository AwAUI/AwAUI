using AwAUI;
using AwAUI.Svg;
using StreamMark.AwAUI.Extensions;

namespace StreamMark.Mermaid;

/// <summary>
/// 原生纯托管 Mermaid 图表渲染器：内置 24 种 Mermaid 图表解析、Sugiyama 分层布局与矢量 SVG 生成，
/// 经由 <see cref="SvgDocument"/> 原生解析并绘制到 AwAUI，零第三方依赖、零 Skia、零浏览器，100% NativeAOT &amp; NetWasm 安全。
/// </summary>
public sealed class MermaidDiagramRenderer : IDiagramRenderer
{
    private const int CacheCapacity = 32;

    private readonly record struct CacheKey(
        string Code,
        MermaidTheme Theme,
        bool IsDark,
        Color Foreground,
        Color Background,
        Color Accent,
        string? FontFamily,
        double FontSize);

    private sealed record CachedDiagram(CacheKey Key, SvgDiagramResult Result);

    private readonly object _cacheGate = new();
    private readonly Dictionary<CacheKey, LinkedListNode<CachedDiagram>> _cacheMap = new();
    private readonly LinkedList<CachedDiagram> _cacheLru = new();

    public MermaidTheme Theme { get; init; } = MermaidTheme.Native;

    public Func<MermaidRenderOptions, DiagramRenderContext, MermaidRenderOptions>? ConfigureOptions { get; init; }

    public Action<string, Exception>? ErrorReported { get; init; }

    public bool CanRender(string? language) =>
        string.Equals(language?.Trim(), "mermaid", StringComparison.OrdinalIgnoreCase);

    public Task<DiagramResult?> RenderAsync(string language, string code, DiagramRenderContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(code);
        ArgumentNullException.ThrowIfNull(context);
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<DiagramResult?>(cancellationToken);
        }

        return Task.Run(() => Render(code, context, cancellationToken), cancellationToken);
    }

    public DiagramResult? Render(string code, DiagramRenderContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        CacheKey cacheKey = default;
        var canCache = ConfigureOptions is null;
        if (canCache)
        {
            cacheKey = new CacheKey(code, Theme, context.IsDark, context.Foreground, context.Background, context.Accent, context.FontFamily, context.FontSize);
            lock (_cacheGate)
            {
                if (_cacheMap.TryGetValue(cacheKey, out var node))
                {
                    _cacheLru.Remove(node);
                    _cacheLru.AddFirst(node);
                    return node.Value.Result;
                }
            }
        }

        string svg;
        try
        {
            svg = BuildSvg(code, context);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Report(ex.Message, ex);
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var doc = SvgDocument.Parse(svg, SvgDiagramResult.SharedParseOptions);
            var size = doc.IntrinsicSize;
            if (size.Width <= 0 || size.Height <= 0)
            {
                size = new Size(doc.ViewBox.Width, doc.ViewBox.Height);
            }
            if (size.Width <= 0 || size.Height <= 0)
            {
                Report("Mermaid diagram is empty.", null);
                return null;
            }

            var diagramResult = new SvgDiagramResult(doc, size, svg, warning: null);
            cancellationToken.ThrowIfCancellationRequested();
            diagramResult.Prepare();
            if (canCache)
            {
                lock (_cacheGate)
                {
                    if (_cacheMap.TryGetValue(cacheKey, out var existing))
                    {
                        return existing.Value.Result;
                    }
                    var node = _cacheLru.AddFirst(new CachedDiagram(cacheKey, diagramResult));
                    _cacheMap[cacheKey] = node;
                    while (_cacheMap.Count > CacheCapacity && _cacheLru.Last is { } last)
                    {
                        _cacheLru.RemoveLast();
                        _cacheMap.Remove(last.Value.Key);
                    }
                }
            }
            return diagramResult;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Report(ex.Message, ex);
            return null;
        }
    }

    internal string BuildSvg(string code, DiagramRenderContext context)
    {
        var options = CreateOptions(context, Theme);
        if (ConfigureOptions is { } configure)
        {
            options = configure(options, context);
        }
        return MermaidRenderer.RenderSvg(code, options);
    }

    public static string ResolveSvg(string svg) => CssColorResolver.Resolve(svg);

    public static MermaidRenderOptions CreateOptions(DiagramRenderContext context, MermaidTheme theme = MermaidTheme.Native)
    {
        ArgumentNullException.ThrowIfNull(context);
        var bg = OpaqueBackground(context);
        var fg = DiagramRenderContext.Flatten(context.Foreground, bg);
        if (context.Foreground.A <= 0.001f)
        {
            fg = context.IsDark ? Color.FromRgb(0xD4, 0xD4, 0xD4) : Color.FromRgb(0x27, 0x27, 0x2A);
        }

        string? accentHex = context.Accent.A > 0.001f
            ? CssColorResolver.Format(DiagramRenderContext.Flatten(context.Accent, bg))
            : null;
        string font = ToCssFontFamily(context.FontFamily) ?? "Inter, -apple-system, BlinkMacSystemFont, sans-serif";
        double fontSize = context.FontSize > 0 && double.IsFinite(context.FontSize) ? context.FontSize : 14.0;

        if (theme == MermaidTheme.Native)
        {
            return new MermaidRenderOptions
            {
                IsDark = context.IsDark,
                Theme = theme,
                Bg = CssColorResolver.Format(bg),
                Fg = CssColorResolver.Format(fg),
                Accent = accentHex,
                Font = font,
                FontSize = fontSize,
                Transparent = true,
            };
        }

        return new MermaidRenderOptions
        {
            IsDark = context.IsDark,
            Theme = theme,
            Bg = CssColorResolver.Format(bg),
            Font = font,
            FontSize = fontSize,
            Transparent = true,
        };
    }

    private static Color OpaqueBackground(DiagramRenderContext context)
    {
        var fallback = context.IsDark ? Color.FromRgb(0x1E, 0x1E, 0x1E) : Color.White;
        return DiagramRenderContext.Flatten(context.Background, fallback);
    }

    internal static string? ToCssFontFamily(string? family)
    {
        if (string.IsNullOrWhiteSpace(family)) return null;

        foreach (var raw in family.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var name = raw;
            var hash = name.LastIndexOf('#');
            if (hash >= 0) name = name[(hash + 1)..];
            name = name.Trim().Trim('\'', '"');
            if (name.Length == 0 || name.StartsWith('$') || name.IndexOfAny(['\'', '"', '<', '>', '&', ';', '{', '}']) >= 0)
            {
                continue;
            }
            return name;
        }

        return null;
    }

    private void Report(string message, Exception? ex)
    {
        try
        {
            ErrorReported?.Invoke(message, ex ?? new InvalidOperationException(message));
        }
        catch
        {
        }
    }
}
