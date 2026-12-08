# WebView Interop & Custom Painted Controls

When integrating rich third-party visualizations or specialized editors (such as **ECharts**, **Monaco Editor**, **Mermaid**, custom CAD/diagram canvases, or .NET charting libraries like **ScottPlot**), AwAUI offers a clear three-tier architecture so you can choose the best balance between ecosystem breadth, NativeAOT footprint, and rendering performance.

## Choosing the Right Approach

| Tier | Mechanism | Best For | Trade-offs |
|---|---|---|---|
| **1. Hybrid WebView** | `AwAUI.WebView` (`WebView` + `WebViewController` + custom `app://` scheme + `window.awaui` bridge) | **ECharts**, **Monaco Editor**, Mermaid, Leaflet, rich web widgets | Uses the OS native WebView (WebView2 / WKWebView / WebKitGTK / Android WebView) with zero bundled browser binary; requires JSON message marshaling across the JS ↔ C# bridge. |
| **2. Web Canvas 2D / ZRender Adapter** | `AwAUI.Canvas2D` (`Canvas2DContext`, `Canvas2DPath`, `<Canvas2D>`, `Canvas2DCommandBuffer` / `Canvas2DHostBridge`) | Porting HTML5 Canvas 2D visualizations, ZRender / Chart.js style batch renderers, lightweight script bridges without a browser runtime | 100% pure C#, zero airspace, NativeAOT-ready, supports `IsPointInPath` / `IsPointInStroke` and single-call batch replay from external JS engines (Jint / QuickJS / V8); does not replace WebView for DOM/IME editors like Monaco. |
| **3. Pure C# Charts, Custom Painting & .NET Adapters** | `AwAUI.Charts` (`ChartBase`, `VectorChartAdapter`, `RasterChartAdapter`, `ChartAxisScale`, `SeriesDecimator`, `ChartViewportController`, `ChartSyncGroup`) + `PaintSurface` / `DrawingSurface` | Native Line/Bar/Pie/Scatter/Candlestick/Streaming charts, 100k+ point telemetry, adapters for pure-.NET libraries (OxyPlot / ScottPlot / LiveCharts2) | Smallest footprint, dual-layer incremental invalidation (zero data re-record on hover), automatic CSS theming, keyboard exploration, and `Portal` + `PopperEngine` tooltips. |

---

## Tier 1: Hosting ECharts, Monaco Editor & JS Libraries with `AwAUI.WebView`

`AwAUI.WebView` wraps the platform's built-in WebView without shipping an embedded Chromium binary, supports local offline assets via custom URI schemes, provides a uniform `window.awaui` bidirectional messaging bridge, and automatically handles airspace overlays (`AutoFreezeOnOverlay = true`).

See the runnable reference sample in [`samples/WebViewDemo`](../samples/WebViewDemo).

### 1. Register a Custom Offline Asset Scheme

Serve bundled HTML/JS/CSS (such as `echarts.min.js` or Monaco's AMD/ESM build) directly from embedded resources or a local folder—no local HTTP server or open localhost port required:

```csharp
using AwAUI;
using AwAUI.Desktop;
using AwAUI.WebView;
using AwAUI.WebView.Desktop;

AwAppBuilder.Create()
    .UsePlatformDetect()
    .UseWebView(wv =>
    {
        // Option A: Bundle assets into the assembly (single-file & NativeAOT friendly)
        wv.RegisterCustomScheme(
            "app",
            new EmbeddedAssemblyResourceHandler(
                typeof(Program).Assembly,
                resourcePrefix: "MyApp.WebAssets",
                defaultDocument: "index.html"));

        // Option B: Serve from a local directory with path-traversal & symlink protection
        // wv.RegisterCustomScheme("app", new StaticFolderResourceHandler(assetsDir));
    })
    .UseDefaultTextEngine()
    .Run<MyApp>(args);
```

### 2. Configure `WebViewController` and Allowed Origins

Create a `WebViewController` with the custom scheme and an explicit `AllowedMessageOrigins` whitelist, and dispose it in `OnUnmount()`:

```csharp
using System.Text.Json;
using AwAUI.UI;
using AwAUI.WebView;
using WebViewControl = AwAUI.WebView.WebView;

public sealed class EChartsPanel : Component
{
    readonly WebViewController _controller;
    readonly State<string> _selectedPoint = new("None");

    public EChartsPanel()
    {
        var options = new WebViewCreationOptions
        {
            EnableDevTools = true, // disable in production builds if desired
        };
        options.CustomSchemes.Add(new CustomSchemeRegistration("app"));
        options.AllowedMessageOrigins.Add("app://charts");

        _controller = new WebViewController(options);
        _controller.NavigationCompleted += e =>
        {
            if (e.IsSuccess) PushChartOptions();
        };
        _controller.WebMessageReceived += e =>
        {
            // Receive structured events (e.g. chart click, Monaco content changed)
            _selectedPoint.Value = e.Message;
        };
    }

    public void PushChartOptions()
    {
        // For NativeAOT, serialize using a [JsonSerializable] JsonSerializerContext
        string payload = """{"type":"setOption","option":{"xAxis":{"type":"category","data":["Mon","Tue","Wed"]},"yAxis":{"type":"value"},"series":[{"type":"line","data":[120,200,150]}]}}""";
        _controller.PostWebMessage(payload);
    }

    protected override void OnUnmount() => _controller.Dispose();

    protected override Node Build() => new Div
    {
        Style = "display: flex; flex-direction: column; width: 100%; height: 100%;",
        Children =
        [
            new Text($"Selected: {_selectedPoint.Value}") { Style = "padding: 8px 12px;" },
            new WebViewControl
            {
                Controller = _controller,
                Source = new Uri("app://charts/index.html"),
                AutoFreezeOnOverlay = true, // freezes snapshot automatically under Portal modals/popovers
                Style = "flex: 1; width: 100%; min-height: 320px;",
            },
        ],
    };
}
```

### 3. Wire the Page Side with `window.awaui`

`AwAUI.WebView` injects `window.awaui` at document start so the same JS glue works identically across Windows, macOS, Linux, Android, and iOS:

```html
<!doctype html>
<html>
<head>
  <meta charset="utf-8" />
  <style>html, body, #chart { margin: 0; width: 100%; height: 100%; overflow: hidden; }</style>
  <script src="app://charts/echarts.min.js"></script>
</head>
<body>
  <div id="chart"></div>
  <script>
    const chart = echarts.init(document.getElementById('chart'));
    window.addEventListener('resize', () => chart.resize());

    chart.on('click', params => {
      window.awaui?.postMessage(JSON.stringify({
        type: 'pointClick',
        name: params.name,
        value: params.value,
      }));
    });

    window.awaui?.addEventListener(raw => {
      const msg = JSON.parse(raw);
      if (msg.type === 'setOption') {
        chart.setOption(msg.option, { notMerge: true });
      }
    });
  </script>
</body>
</html>
```

The exact same pattern applies to **Monaco Editor**: bundle `monaco-editor` under `app://editor/`, send `{ type: "setModel", language, value, theme }` via `PostWebMessage`, debounce `editor.onDidChangeModelContent` back through `window.awaui.postMessage(...)`, and sync light/dark theme tokens whenever your AwAUI theme changes.

### Airspace & Overlay Handling

Native WebViews live in a native child surface, which can obscure overlays in desktop toolkits. Setting `AutoFreezeOnOverlay = true` on `WebView` lets `UIHost` detect when a `Portal` modal, menu, or popover intersects the WebView bounds, automatically capture a static snapshot while the overlay is open, and seamlessly restore the live WebView when the overlay closes.

---

## Tier 2: HTML5 Canvas 2D / ZRender Adapter (`AwAUI.Canvas2D`)

Reference the optional pure-C# `AwAUI.Canvas2D` package when porting Canvas 2D drawing code or bridging lightweight JS renderers (such as ZRender or Chart.js) without shipping a browser runtime:

```csharp
using AwAUI.Canvas2D;

new Canvas2D
{
    Width = 480,
    Height = 260,
    Draw = ctx =>
    {
        var grad = ctx.CreateLinearGradient(0, 0, 480, 0)
            .AddColorStop(0f, "#3b82f6")
            .AddColorStop(1f, "#10b981");
        ctx.FillStyle = grad;
        ctx.BeginPath();
        ctx.RoundRect(16, 16, 448, 228, 12f);
        ctx.Fill();

        ctx.Font = "bold 18px sans-serif";
        ctx.FillStyle = "#ffffff";
        ctx.TextAlign = CanvasTextAlign.Center;
        ctx.TextBaseline = CanvasTextBaseline.Middle;
        ctx.FillText("AwAUI Canvas 2D", 240, 130);
    },
};
```

- Implements HTML5 CTM-frozen current path semantics, `Canvas2DPath` (`Path2D`), gradients, tiled `CanvasPattern`, dashes, shadows, clipping, `MeasureText`/`FillText`, `DrawImage`, and pure-C# `IsPointInPath` / `IsPointInStroke` for ZRender picking.
- For external JS engines (Jint / QuickJS / V8), derive from `Canvas2DHostBridge` and encode a full frame into `Canvas2DCommandBuffer` so `Canvas2DCommandPlayer.Replay(...)` crosses the JS ↔ C# boundary once per frame.

---

## Tier 3: Pure C# Charts, Custom Painting & .NET Adapters (`AwAUI.Charts` + `DrawingSurface`)

When you need zero WebView overhead, 60/120fps interactivity, or seamless CSS/overlay compositing, author a custom painted control directly on AwAUI's `DrawingContext` pipeline.

### Lightweight Vector Painting: `PaintSurface`

Use `PaintSurface` when a control has a CSS-driven size (or fixed `Width`/`Height`) and repaints whenever its owning component rebuilds:

```csharp
new PaintSurface
{
    Style = "width: 100%; height: 220px; border-radius: 8px; overflow: hidden;",
    Draw = (dc, bounds) =>
    {
        dc.FillRect(bounds, new SolidBrush(Color.FromRgb(15, 23, 42)));
        dc.DrawLine(
            new Point(bounds.Left + 16, bounds.Bottom - 24),
            new Point(bounds.Right - 16, bounds.Top + 24),
            new Pen(Color.FromRgb(56, 189, 248), 2.5f));
    },
}
```

### High-Performance Layout, Multi-Layer Caching & IME: `DrawingSurface`

For interactive editors, complex charts, or virtualized canvases, use `DrawingSurface`:

- **Constraint-aware layout (`Measure`)**: receives `DrawingSurfaceMeasureContext` (`Constraints`, `TextEngine`, `Scale`, `Style`) during layout so content wraps and sizes accurately on the first frame.
- **Versioned & imperative invalidation**: `AlwaysRepaint` defaults to `false`; parent rebuilds skip re-recording unless `PaintVersion` changes, or you call `DrawingSurfaceElement.InvalidatePaint()` / `InvalidateLayout()` directly via `@ref`—ideal for splitting static gridlines, data series, and a live crosshair/caret into separate layers.
- **Custom IME (`TextInputClient`)**: attach an `ITextInputClient` directly to `DrawingSurface.TextInputClient` for custom code editors or canvas text boxes.

```csharp
public sealed class SparklineCanvas : Component
{
    readonly State<float[]> _series;
    readonly State<int?> _hoverIndex = new((int?)null);
    DrawingSurfaceElement? _surface;
    int _paintVersion;

    public SparklineCanvas(State<float[]> series) => _series = series;

    protected override Node Build()
    {
        var values = _series.Value;
        int? hover = _hoverIndex.Value;
        _paintVersion++;

        return new DrawingSurface
        {
            Style = "width: 100%; height: 140px; border-radius: 8px;",
            PaintVersion = _paintVersion,
            Ref = el => _surface = el as DrawingSurfaceElement,
            OnPointerMove = e =>
            {
                if (_surface is null || values.Length < 2) return;
                float w = _surface.LastContentBox.Width;
                if (w <= 0) return;
                int idx = Math.Clamp((int)MathF.Round(e.LocalPosition.X / w * (values.Length - 1)), 0, values.Length - 1);
                _hoverIndex.Value = idx;
            },
            OnPointerLeave = _ => _hoverIndex.Value = null,
            Draw = ctx =>
            {
                var dc = ctx.DrawingContext;
                var box = ctx.ContentBox;
                if (values.Length < 2) return;

                float max = 1f;
                for (int i = 0; i < values.Length; i++) max = MathF.Max(max, values[i]);

                var pen = new Pen(Color.FromRgb(59, 130, 246), 2f);
                for (int i = 1; i < values.Length; i++)
                {
                    float x0 = box.Left + (i - 1) * box.Width / (values.Length - 1);
                    float y0 = box.Bottom - values[i - 1] / max * (box.Height - 16) - 8;
                    float x1 = box.Left + i * box.Width / (values.Length - 1);
                    float y1 = box.Bottom - values[i] / max * (box.Height - 16) - 8;
                    dc.DrawLine(new Point(x0, y0), new Point(x1, y1), pen);
                }

                if (hover is int hi)
                {
                    float hx = box.Left + hi * box.Width / (values.Length - 1);
                    float hy = box.Bottom - values[hi] / max * (box.Height - 16) - 8;
                    dc.FillEllipse(new Rect(hx - 4, hy - 4, 8, 8), new SolidBrush(Color.FromRgb(239, 68, 68)));
                }
            },
        };
    }
}
```

### Adapting Pure-.NET Chart Libraries (`VectorChartAdapter` & `RasterChartAdapter`)

`AwAUI.Charts` provides ready-made dual-layer adapter base classes (built on `DrawingSurface`, `ChartViewportController`, `ChartSyncGroup`, keyboard exploration, and `Portal` + `PopperEngine` tooltips):

1. **Path 3A — `VectorChartAdapter` (recommended)**: derive from `VectorChartAdapter` and bridge the third-party library's render context (e.g., OxyPlot `IRenderContext`) onto `DrawingSurfacePaintContext.DrawingContext` inside `RenderVectorChart(...)`. Hovering and crosshairs render on the independent overlay layer without re-recording the chart geometry.
2. **Path 3B — `RasterChartAdapter` (raster fallback)**: derive from `RasterChartAdapter` for bitmap-oriented engines (such as ScottPlot). Override `RenderToPixels(Span<byte> rgbaBuffer, int pixelWidth, int pixelHeight, float scale)`—the base class automatically manages a DPI-scaled reusable `Bitmap`, premultiplies straight RGBA, disposes it on unmount, and keeps interactive crosshairs/tooltips at 60/120fps on the native vector overlay layer.

For pure-C# native visualizations, `AwAUI.Charts` also ships dual-layer `LineChart` (with `MaxRenderPoints` Min-Max decimation and `ChartViewportController`), `BarChart`, `PieChart`, `ScatterChart` (with `ChartSpatialIndex`), `CandlestickChart`, and `StreamingLineChart` (with zero-allocation `RingBufferSeries`).

---

## Related Guides & Samples

- [`samples/WebViewDemo`](../samples/WebViewDemo) — Custom `app://` scheme, `window.awaui` JS ↔ C# messaging, `EvaluateScriptAsync`, zoom, theme sync, and `Portal` airspace freezing.
- [`samples/DrawingCanvas`](../samples/DrawingCanvas) — Direct 2D vector drawing with `DrawingContext` / `DisplayList` on GPU and software backends.
- [`docs/mvvm-and-state.md`](mvvm-and-state.md) — Combining reactive `State<T>`, `AsyncResource<T>`, and `QueryClient` with WebView or custom painted controls.
