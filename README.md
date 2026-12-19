# AwAUI

[简体中文](README.zh-CN.md)

A pure C# cross-platform, self-drawn UI engine featuring declarative components (`.awaui`), standard CSS, a custom rendering pipeline, and built-in F12 DevTools.
Target platforms: Windows, macOS, Linux, Android, iOS, and WebAssembly; runtime: .NET 10–11.

Standard Fluent controls and Shadcn component libraries are actively developed alongside the core engine.

## Showcase

All screenshots below are rendered directly by AwAUI's pure C# engine (`samples/ShadcnGallery`, `samples/WorkspaceApp`, and `samples/ControlCatalog`):

| Shadcn UI & Charts (`.awaui` + Tailwind CSS v4) | Dark Desktop Workspace (`WorkspaceApp`) |
|---|---|
| ![AwAUI ShadcnGallery Charts Showcase](docs/images/showcase-shadcn.png) | ![AwAUI WorkspaceApp Dark Dashboard](docs/images/showcase-workspace-dark.png) |

| Fluent Controls & DataGrid (`ControlCatalog`) |
|---|
| ![AwAUI ControlCatalog DataGrid](docs/images/showcase-controls.png) |

## Quick Start

```sh
dotnet new install AwAUI.Templates
dotnet new awaui-app -n MyApp
cd MyApp
dotnet run
```

A desktop app references one package, `AwAUI.Desktop.App` (plus `AwAUI.Markup` for `.awaui` files). It carries the Windows, macOS and Linux backends; each build keeps only the target platform (the `-r` runtime identifier, or the build machine's OS).

The other platforms follow the same pattern: `AwAUI.Browser.App` (`BrowserAppBuilder`), `AwAUI.iOS.App` (`IosAppBuilder`), `AwAUI.Android.App` (`AwAUIActivity`) and `AwAUI.HarmonyOS.App` (`OhosAppBuilder`) each bundle the runtime, the platform backend and its default renderer. See [Getting started](docs/getting-started.md#3-其他平台).

The whole composition root is one line. The platform, GPU rendering (with automatic software fallback), the text engine and the Fluent theme are all defaults; you only call a `Use*` method when you want something different:

```csharp
using AwAUI.Desktop;

return AwAppBuilder.Create().Run<MainPage>(args);   // any component; the window title defaults to the assembly name
```

Apps with several windows, a tray icon or a custom lifetime pass an `Application` subclass instead: `Run<MyApp>(args)`.

`--software` forces software rendering and `--devtools` opens the DevTools panel at startup; the framework parses both. See [Getting Started](docs/getting-started.md) (Chinese) for the defaults and how to override them, and [Platform Services](docs/platform-services.md) for file pickers, clipboard, launcher and notifications.

## Core Modules

| Assembly | Description |
|---|---|
| `AwAUI.Foundation` | Geometry primitives, colors, and dispatcher abstractions |
| `AwAUI.Graphics` | `DrawingContext` recording API, `DisplayList` format, `VectorPath`, brushes, `Bitmap`, and render backend abstractions |
| `AwAUI.UI` | Declarative components, layout and paint pipeline, including `DrawingSurface` custom measurement, drawing, and tiled caching |
| `AwAUI.Render` | Pure C# software renderer and GPU rendering pipeline (anti-aliasing, strokes, gradients, clipping, layers, blend modes, box shadows) |
| `AwAUI.Imaging` | Image decoding/encoding (PNG, etc.) |
| `AwAUI.Platform` | Platform abstractions (windows, input, drag & drop, clipboard, IME) |
| `AwAUI.Headless` | Windowless platform backend for testing and offscreen screenshots |
| `AwAUI.MacOS` | macOS window backend driving AppKit directly with no workload dependencies and full NativeAOT support |

## Building and Testing

Requires .NET SDK 11 (see [`global.json`](global.json)).

```sh
dotnet build AwAUI.slnx
dotnet test AwAUI.slnx
```

See the [Wayland smoke test](tests/AwAUI.Wayland.Smoke/README.md) for native Linux window layers, input regions, Vulkan and software fallback.

For native Wayland WebViews, see the [WPE WebKit setup and smoke test](tests/AwAUI.WebView.Linux.Smoke/README.md).

Golden images live in `tests/TestFiles/Golden/`. When an image comparison fails, actual output and diff images are written to `tests/TestFiles/Output/`. After verifying that the new output is expected, update the baselines with:

```sh
AWAUI_UPDATE_GOLDEN=1 dotnet test
```

## Publishing to NuGet

Packages are published through **NuGet.org Trusted Publishing** (GitHub OIDC) without storing long-lived API keys.
See [`.github/PUBLISHING.md`](.github/PUBLISHING.md) for one-time setup, package inventory, and release steps.

## Running Samples

See [`samples/README.md`](samples/README.md) for the full sample index and multi-platform instructions:

- [HelloWorld](samples/HelloWorld): Minimal desktop application and single-file NativeAOT publish example.
- [TodoApp](samples/TodoApp): `State<T>` / `Computed<T>`, `.awaui` and pure C# component interoperability, and built-in F12 DevTools.
- [DrawingCanvas](samples/DrawingCanvas): Low-level 2D and GPU rendering directly via `DrawingContext` / `DisplayList`.
- [ControlCatalog](samples/ControlCatalog): Fluent standard controls, `DataGrid`, and `AwAUI.Mvvm` showcase (Desktop + Browser).
- [ShadcnGallery](samples/ShadcnGallery): Declarative `.awaui` Shadcn component showcase and Tailwind v4 runtime playground (Desktop + Browser).
- [WorkspaceApp](samples/WorkspaceApp): Reference desktop/browser application with custom title bar, multi-window support, layered CSS, and platform services.

```sh
dotnet run --project samples/HelloWorld                                         # Minimal desktop window
dotnet run --project samples/ShadcnGallery/ShadcnGallery.Desktop                # Shadcn showcase (GPU by default; add -- --software to compare)
dotnet run --project samples/_tools/SamplePreview -- --app WorkspaceApp --out preview.png

# Single-file NativeAOT publish
dotnet publish samples/HelloWorld -c Release -r osx-arm64 -p:NativeAot=true -p:SizeOptimized=true -o artifacts/hello-aot
```

## Minimal Example

```csharp
var dc = new DrawingContext();
dc.DrawBoxShadow(new RoundRect(new Rect(20, 20, 200, 120), 12), new BoxShadow(0, 6, 16, 0, Color.Parse("#00000055")));
dc.FillRoundRect(new RoundRect(new Rect(20, 20, 200, 120), 12), Color.White);
dc.StrokePath(VectorPath.FromEllipse(new Rect(60, 40, 80, 80)), Color.Parse("#4f46e5"), new Stroke(4));
DisplayList list = dc.Finish();

using var backend = new SoftwareRenderBackend();
var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(480, 320), scale: 2);
target.Render(list, new RenderOptions(Color.Parse("#f3f4f6")));
PngCodec.Save(target.Bitmap, "out.png");
```

## High-Frequency Custom Drawing

Use `AwAUI.UI.DrawingSurface` inside components. The framework owns the callback's `DrawingContext`—do not call `Finish()`, `Reset()`, or `Dispose()` on it. For example, a polyline and its markers only need two batched draw calls:

```csharp
using System;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.UI;

var stroke = new Stroke(2);
var ink = Color.FromRgb(26, 114, 216);
var surface = new DrawingSurface(ctx =>
{
    var box = ctx.ContentBox;
    ReadOnlySpan<Point> points = [
        new(box.X + 8, box.Y + 48), new(box.X + 64, box.Y + 12),
        new(box.X + 120, box.Y + 32)];
    ctx.DrawingContext.DrawPolyline(points, ink, stroke);
    ctx.DrawingContext.FillCircles(points, 3, ink);
}) { Style = "width: 128px; height: 64px;" };
```

- **Full-surface updates**: Use `Draw` and `InvalidatePaint()`. Batch rectangles sharing a brush with `FillRects`, and circles sharing a brush and radius with `FillCircles`. For a single circle or ellipse, call `FillCircle` or `FillEllipse` directly.
- **Localized updates**: Set `DrawTile` and `TileSize` (default `256` logical pixels) and call `DrawingSurfaceElement.InvalidatePaint(Rect)`. Dirty rects and tile rects share the same coordinate space as `LastContentBox`. When moving a primitive, invalidate both its old and new bounds. Tile caching reuses recorded draw commands; the backend may still render the full frame.
- **Manual display list management**: Call `Finish()` when keeping a display list long-term. Only use `ResetForFrame(ref slot)` and `FinishReusing(ref slot)` to write directly into a reusable frame slot when you can guarantee the previous read has completed.

See the [scatter, bar, and heatmap drawing benchmark](tests/AwAUI.DrawingPerformance/Program.cs) and [frame-time, P95, FPS, and managed allocation notes](tests/AwAUI.DrawingPerformance/README.md). To benchmark command recording alone, see [DrawingContextBenchmarks](tests/AwAUI.Performance/DrawingContextBenchmarks.cs).
