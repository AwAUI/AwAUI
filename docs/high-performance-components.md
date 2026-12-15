# Building High-Performance Components

AwAUI's declarative `UI = f(state)` model is fast for discrete user interactions, but driving 60Hz animations, continuous pointer drags, or large scrolling lists carelessly can trigger unnecessary VDOM rebuilds, layout thrashing, and GC churn.

This guide covers the core patterns used across AwAUI to keep interactive components locked at 60–120fps with **zero per-frame VDOM rebuilds** and **zero idle timers**.

## Frame Cost Hierarchy

| Stage | Trigger | Relative Cost | Ideal For |
|---|---|---|---|
| **1. Paint-only fast path** | `SetStyleOverride` on `transform`, `opacity`, `clip-path`, or `DrawingSurfaceElement.InvalidatePaint()` | Lowest (skips VDOM + layout) | 60Hz springs, drags, FLIP glides, marquees, progress sweeps, chart hover tooltips |
| **2. Style + Layout only** | `SetStyleOverride` on `width` / `height` (no `State<T>` change) | Low (skips VDOM) | Smooth accordion height springs, morphing pill widths |
| **3. Declarative CSS transitions** | Toggling a class or `data-state` attribute once | Low (0 C# timers) | Hover colors, icon rotations, `scaleX`/`scaleY` fills, overlays |
| **4. VDOM Reconciliation (`Build()`)** | Mutating `State<T>.Value` | Highest (rebuilds subtree) | Discrete structural/semantic state changes |

## 1. Zero-Rebuild 60Hz Updates (`SetStyleOverride` / `SetStyleOverrides`)

Never mutate `State<T>.Value` inside a 16ms `UIClock.Schedule` loop or `OnPointerMove` handler. Instead, keep a `Ref<Element>` and apply visual styles imperatively via `Element.SetStyleOverride(property, value)` or batched `Element.SetStyleOverrides(ReadOnlySpan<KeyValuePair<string, string>>)`:

- Reuse a preallocated `KeyValuePair<string, string>[]` buffer and cache your `Action` tick delegate (`_tickAction ??= OnTick`) for zero per-frame allocations.
- Compute real `dt` from `UIClock.Now` clamped to `[0.001, 0.05]`.
- Pass `null` to `SetStyleOverride(property, null)` once settled to cleanly restore declared CSS/inline styles.

## 2. Zero-Frame-Flash FLIP Animations (`UIRoot.RequestAfterLayout`)

For list/table sort and reorder transitions:

1. Capture current visual bounds before committing state (`Element.BoundingRect` for layout coordinates, or `Element.GetBoundingClientRect()` when capturing live transformed elements such as a dragged card).
2. Commit the new order once (`State<T>.Value = nextOrder`).
3. Inside `Root.RequestAfterLayout(...)` (runs after layout and **before** paint in the exact same frame), measure the new `BoundingRect`, compute `delta = first - last`, and apply `el.SetStyleOverride("transform", $"translate3d({dx}px, {dy}px, 0)")`.
4. Step `delta -> 0` with a damped spring at 60Hz and clear the override when settled.

## 3. Minimize Subscriptions, Allocations, and Idle Timers

- Read `State<T>.Peek()` in event handlers, effects, and timers instead of `.Value`.
- Group multi-state writes inside `Reactive.Batch(() => { ... })`.
- Always provide stable `Key`s on dynamic collections (`Key = item.Id`).
- Prefer GPU-composited `transform` (`translate3d`, `scaleX`, `scaleY`), `opacity`, and `clip-path` over layout-triggering dimensions.
- Use scale-aware spring settle epsilons (`posEps = Math.Max(0.002, span * 0.0005)`) so large-pixel springs stop cleanly without wasting invisible frames.
- Dispose all timers and release pointer captures in `OnUnmount()`.

## 4. High-Frequency Custom Painting (`DrawingSurface`) & GPU Fast Path

- Keep `AlwaysRepaint = false` (default) and trigger repaints imperatively via `DrawingSurfaceElement.InvalidatePaint()`.
- Cache static `VectorPath` geometry and immutable `DisplayList` layers, replaying them with `dc.DrawDisplayList(cached)` before drawing dynamic overlays.
- **Stay on the GPU analytic fast path** (`FrameRecorder` emits GPU SDF quads when CTM is positive scale + translate, and falls back to CPU path rasterization + `MaskAtlas` uploads otherwise):
  - **Avoid rotating or skewing large containers** (even by `< 0.2°`): a non-axis-aligned matrix kicks every child `FillRect`, `FillRoundRect`, `StrokeRoundRect`, `DrawImage`, and `ClipRoundRect` off the GPU fast path. Use pure translation for subtle recoil/sway, and pre-baked periodic sprite strips (`DrawImage` source-rect slices) for continuously spinning parts (fans, screws, dials).
  - **Use analytic shapes instead of `VectorPath` batches or ellipses**: draw circles/rings via `FillRoundRect`/`StrokeRoundRect` with corner radius `r` instead of `FillEllipse`/`StrokePath(VectorPath.FromEllipse(...))`; scale radii by `(1/w, 1/h)` into unit space for unit-gradient `FillRoundRect` instead of wrapping `ClipRoundRect` + `FillRect`; never merge distant axis-aligned rects into a single wide `VectorPath` whose 2× HiDPI bounds exceed `MaskAtlas.PageSize` (1024 px), which forces per-frame transient textures and bypasses `PathMaskCache` — emit `FillRect` calls inside a cached `DisplayList` instead.
  - **Avoid nested rounded clips, uncached `ClipPath`, and animation `PushLayer`s**: pass `antiAlias: false` to axis-aligned viewport `ClipRect` calls when animating sub-pixel coordinates so inner `ClipRoundRect`s remain single-layer analytic SDF clips; pre-render low-frequency curves (e.g., 2 Hz scrolling sparklines) into a reusable `Bitmap` (`GetRow` + `Invalidate()`) and crop with `DrawImage(bmp, srcRect, dstRect)` instead of per-frame `ClipPath`/`StrokePath`; multiply color alpha directly instead of `PushLayer(new LayerOptions(opacity))` when group isolation isn't required.
- **Skip off-screen animation ticks with `GetBoundingClientRect()`** (not `BoundingRect`, which omits scroll container offsets) so scrolled-out surfaces pause cleanly.

## 5. GPU / Render Resource Cache Budgets & Memory Reclamation

On low-VRAM industrial PCs, integrated GPUs, or long-running desktop apps that swap heavy diagrams or media views, cap render caches up front via `AwAppBuilder.UseRenderCacheOptions(...)` and reclaim idle buffers on demand:

```csharp
AwAppBuilder.Create()
    .UsePlatformDetect()
    .UseGpuRenderer()
    .UseRenderCacheOptions(cache =>
    {
        cache.MaxGpuResourceBytes = 32L << 20; // Splits 60% GPU image cache / 40% retained layer cache
        cache.MaxGlyphCacheBytes = 4L << 20;   // Caps glyph mask LRU cache
    })
    .Run<MyApp>(args);
```

- Override `MaxGpuImageCacheBytes`, `MaxGpuLayerCacheBytes`, `MaxRasterImageCacheBytes`, and `MaxGlyphCacheBytes` individually when needed; budgets also apply to deferred-init GPU backends (`D3D11`, `GLES`, `Vulkan`) and independent-thread windows.
- Call `host.TrimMemory(aggressive: false)` on window background/idle or `host.TrimMemory(aggressive: true)` when tearing down a heavy screen to flush retained layers, transient texture pools, and cached image textures.
- Monitor live cache usage vs. configured budgets in DevTools (**F12 → Memory**, `Resources.getMemory`).

## 6. Virtualize Large Data & Verify Performance in CI

- Virtualize collections over ~100 rows (`Virtualizer` / `ItemsRepeater`) and bound any per-row `Ref<Element>` caches.
- Honor `IReducedMotionPreference` by jumping directly to target states with zero timers when reduced motion is active.
- Assert zero per-frame VDOM rebuilds in headless tests by checking `BuildCount` before and after `host.AdvanceClock(...)`, and verify `IsAnimating == false` once settled.
- For GPU-heavy `DrawingSurface` animations, assert 2× DPI `GpuRenderBackend` frame stats (`LastFrameStats.Layers == 0`, minimal `PathMasksRasterized`, and `Statistics.AtlasEvictions == 0`) so accidental CPU-rasterization regressions fail CI immediately.

On Windows, [measure software rasterization and BitBlt separately](win32-software-timing.md) to check whether partial redraws still spend most of their time on whole-window copies.

See also: [WebView Interop & Custom Painting](webview-and-custom-painting.md), [MVVM & Reactive State](mvvm-and-state.md), and [DevTools, IDE & Hot Reload](devtools-and-hotreload.md).
