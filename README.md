# AwAUI

[简体中文](README.zh-CN.md)

A pure C# cross-platform, self-drawn UI engine featuring declarative components (`.awaui`), standard CSS, a custom rendering pipeline, and built-in F12 DevTools.
Target platforms: Windows, macOS, Linux, Android, iOS, HarmonyOS, and WebAssembly; runtime: .NET 10–11.

Includes standard Fluent controls, DataGrid, Shadcn UI + Tailwind CSS v4, Charts, MVVM, file-based routing, localization, native Media, WebView, and a CLI / IDE language server — with [**AwA.Arc**](https://github.com/AwAUI/AwA.Arc) (`AwAUI.Arc`) as the recommended component library in the default project templates.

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
dotnet new awaui-app -n MyApp          # defaults to AwA.Arc (recommended component library)
# or: dotnet new awaui-arc -n MyApp    # standalone AwA.Arc starter with Debug DevTools
cd MyApp
dotnet run
```

The default templates (`awaui-app`, `awaui-arc`, and `awaui-cross`) use [**AwA.Arc**](https://github.com/AwAUI/AwA.Arc) (`AwAUI.Arc`) + Tailwind CSS v4 as the recommended component library (you can also pass `--UiStack shadcn` or `--UiStack fluent`). A minimal desktop app references `AwAUI.Desktop.App` (plus `AwAUI.Markup` for `.awaui` files). It carries the Windows, macOS and Linux backends; each build keeps only the target platform (the `-r` runtime identifier, or the build machine's OS).

The whole composition root is one line. The platform, GPU rendering (with automatic software fallback), the text engine and the Fluent theme are all defaults; you only call a `Use*` method when you want something different:

```csharp
using AwAUI.Desktop;

return AwAppBuilder.Create().Run<MainPage>(args);   // any component; the window title defaults to the assembly name
```

Apps with several windows, a tray icon or a custom lifetime pass an `Application` subclass instead: `Run<MyApp>(args)`. `--software` forces software rendering; the framework parses it. See [Getting Started](docs/getting-started.md), [Markup & Build Integration](docs/markup.md), and the [0.3 → 0.4 Migration Guide](docs/migration-0.4.md) (Chinese) for defaults, `.awaui` capabilities, and upgrade instructions.

### Entry packages

Every platform has one entry package with the AwAUI runtime, the platform backend, its default renderer (falling back to software rendering) and a builder. All builders share `AppBuilder<TSelf>`, so `UseStyleSheet`, `ConfigureFonts`, `ConfigureHost`, `UseShadcnTheme()` and `UseDevToolsPanel()` read the same everywhere.

| Package | Entry | Default renderer |
|---|---|---|
| `AwAUI.Desktop.App` | `AwAppBuilder.Create().Run<MainPage>(args)` | Direct3D 11 / Metal / OpenGL ES (optional Vulkan on Linux) |
| `AwAUI.Browser.App` | `BrowserAppBuilder.Create().RunAsync<MainPage>(args)` | WebGL2 (`?renderer=software` forces software) |
| `AwAUI.iOS.App` | `IosAppBuilder.Create().Run<MainPage>(args)` | Metal |
| `AwAUI.Android.App` | `MainActivity : AwAUIActivity`, override `CreateMainView` | OpenGL ES 3 (optional Vulkan via `UseVulkanRenderer()`) |
| `AwAUI.HarmonyOS.App` | `OhosAppBuilder.Create().Init<MainPage>(…)` in the exported init function | OpenGL ES 3 |

See [Getting started: other platforms](docs/getting-started.md#3-其他平台).

### Platform services

Components, windows, `UIRoot`, `Application` and `UIHost` expose one entry point, `Platform`. Its services are never `null`: where a platform has no implementation, the service reports `IsSupported == false` and calls return `false`, `null` or `Unsupported` instead of throwing. Dialogs and file pickers taken from a component or window use that window as their owner.

```csharp
// inside a component (Window, Application and UIHost have the same Platform property)
if (await Platform.Dialogs.ConfirmAsync("Show the exported file?"))
    await Platform.Launcher.RevealAsync(exportPath);
if (Platform.Share.IsSupported)
    await Platform.Share.ShareAsync(new ShareRequest { Text = "Report", Uri = new Uri("https://example.com") });
```

The same object provides the clipboard, notifications, message boxes, app paths, tray, global hot keys, menu bar, preferences, secure storage, share and haptics. See [Platform Services](docs/platform-services.md) (Chinese) for the per-platform support matrix.

### DevTools

Templates generated with DevTools (`awaui new … --devtools`, or `--IncludeDevTools true` with `dotnet new`; on by default for `awaui-arc`, `awaui-shadcn`, and `awaui-cross`) reference `AwAUI.DevTools` in Debug builds only, so Release builds and `dotnet publish` output contain no DevTools assemblies:

```csharp
return AwAppBuilder.Create()
#if DEBUG
    .UseDevToolsPanel()
#endif
    .Run<App>(args);
```

- Desktop: a separate panel window. F12 picks an element, `Ctrl+Shift+I` (`Cmd+Option+I` on macOS) toggles the panel, and `--devtools` opens it at startup.
- Browser and mobile: the panel is docked inside the app view (right side on wide landscape screens, bottom otherwise), with a floating button. Mobile toggles it with a three-finger tap; the browser uses `Alt+Shift+D`, or `?devtools` in the page URL.
- `UseRemoteDevTools()` exposes inspection on the device's loopback address (port 9230) for `adb forward`, `hdc fport` or `iproxy`; [`samples/_tools/RemoteDevTools`](samples/_tools/RemoteDevTools) connects from the desktop, and on non-AOT CoreCLR Debug builds (such as Android Debug) `awaui dev --remote ws://127.0.0.1:9230/devtools` enables remote hot reload for `.awaui`, `.css`, and pure C# components.
- Outside Debug, the diagnostics switch `AwAUI.Diagnostics.Enabled` is off for every entry package and `UseDevToolsPanel()` does nothing; `-p:AwAUIDiagnostics=true` keeps it on.

### CLI & `.awaui` Formatting

Install the `awaui` CLI (`dotnet tool install -g AwAUI.Cli`) to scaffold projects, check diagnostics, run hot reload, and format `.awaui` files in pre-commit hooks or CI:

```sh
awaui format                  # format *.awaui under the current directory (skips bin/obj/.git/node_modules)
awaui format --check src/     # verify formatting without modifying files (exit code 2 if changes needed)
awaui format --indent-size 2  # customize indentation (or --use-tabs)
awaui check src/              # run .awaui compiler diagnostics
```

Editor formatting is also integrated via `awaui-lsp` (`textDocument/formatting`) in the VS Code, Rider, and Visual Studio extensions.

## Core Modules

| Assembly | Description |
|---|---|
| `AwAUI.Foundation` | Geometry primitives, colors, and dispatcher abstractions |
| `AwAUI.Graphics`, `AwAUI.Imaging`, `AwAUI.Svg` | `DrawingContext` / `DisplayList`, `VectorPath`, brushes, and `Bitmap`; pure C# image codecs (PNG, JPEG, GIF, WebP, BMP, ICO, animated images) and SVG |
| `AwAUI.Render`, `AwAUI.Rhi.*` | Pure C# software renderer and GPU rendering pipeline (`D3D11`, `Metal`, `Gles`, `Vulkan`, `WebGL`) with anti-aliasing, strokes, gradients, clipping, layers, blend modes, and box shadows |
| `AwAUI.Css`, `AwAUI.Layout`, `AwAUI.Text`, `AwAUI.Unicode` | Standard CSS engine & animations, Flexbox/Grid layout, OpenType text shaping (including `COLRv1`/`COLRv0`/`sbix`/`CBDT` color glyphs), and Unicode segmentation/bidi |
| `AwAUI.UI`, `AwAUI.Markup`, `AwAUI.Generators`, `AwAUI.Canvas2D` | Declarative components, `.awaui` compile-time markup & source generators, `DrawingSurface` custom measurement/drawing/tiled caching, and Canvas2D API |
| `AwAUI.Platform`, `AwAUI.Hosting`, `AwAUI.Headless` | Platform abstractions (windows, input, drag & drop, clipboard, IME, `PlatformServices`), shared `AppBuilder<TSelf>`, and windowless backend for testing and offscreen screenshots |
| `AwAUI.Win32`, `AwAUI.MacOS`, `AwAUI.X11`, `AwAUI.Wayland`, `AwAUI.Linux.Gtk`, `AwAUI.Browser`, `AwAUI.Android`, `AwAUI.iOS`, `AwAUI.HarmonyOS` | Native platform backends with NativeAOT support (including direct AppKit on macOS with no workload dependencies) |
| `AwAUI.Controls`, `AwAUI.Controls.DataGrid`, `AwAUI.Themes.Fluent`, `AwAUI.Shadcn`, `AwAUI.Tailwind`, `AwAUI.Charts`, `AwAUI.Icons.Lucide`, `AwAUI.Mvvm`, `AwAUI.Router`, `AwAUI.Localization`, `AwAUI.Extensions.Hosting` | Fluent standard controls, DataGrid, Shadcn UI + Tailwind CSS v4, Charts, Lucide icons, MVVM bindings, file-based routing, JSON/PO/XML localization, and DI hosting |
| `AwAUI.Media.*`, `AwAUI.WebView.*` | Native audio/video playback (including progressive `IMediaDataSource` streaming/seek) and embedded WebView (`WebView2`, `WKWebView`, `WebKitGTK` / `WPE WebKit`, mobile, and browser) |
| `AwAUI.DevTools`, `AwAUI.Diagnostics`, `AwAUI.Cli`, `AwAUI.LanguageServer` | Built-in F12 DevTools & remote inspection, `awaui` CLI, hot reload, and IDE language server |

## Building and Testing

Requires .NET SDK 11 (see [`global.json`](global.json)).

```sh
dotnet build AwAUI.slnx
dotnet test AwAUI.slnx
```

The [Buildroot ARM32 smoke test](tests/AwAUI.Framebuffer.Smoke/README.md) builds an ARMv7 NativeAOT executable, replays evdev touches and checks fbdev pixels with 62,212 KiB of memory and no swap.

See the [Wayland smoke test](tests/AwAUI.Wayland.Smoke/README.md) for native Linux window layers, input regions, Vulkan and software fallback.

Linux accessibility (AT-SPI) and tray (StatusNotifierItem + DBusMenu) runtime checks run in Docker on macOS or Linux. The script publishes `tests/AwAUI.Linux.Runtime.Smoke`, builds an Ubuntu image with the AT-SPI registry, Xvfb, headless sway and Orca, and writes logs to `artifacts/linux-runtime/<backend>/`:

```sh
build/linux-runtime/run.sh                      # X11 and Wayland
build/linux-runtime/run.sh --backends wayland --no-orca
```

`--desktop "kde gnome kde-fedora"` runs the tray and share checks against real desktop hosts instead (Debian with KDE Plasma 6.3 or GNOME Shell + the AppIndicator extension, and Fedora 43 with Plasma 6.7; xdg-desktop-portal, Thunderbird, Evolution, and `--kmail`). Combine with `--probe-backend gtk|gtk3`, `--flatpak`, or `--snap` to test GTK hosts and sandboxes; it drives the panel with real input and writes logs and screenshots to `artifacts/linux-desktop/<desktop>-<session>/`.

For native Wayland WebViews, see the [WPE WebKit setup and smoke test](tests/AwAUI.WebView.Linux.Smoke/README.md).

Golden images live in `tests/TestFiles/Golden/`. When an image comparison fails, actual output and diff images are written to `tests/TestFiles/Output/`. The GPU parity tests write every scenario to a per-framework folder, `tests/TestFiles/Output/Gpu/net10` or `net11` (`GpuD3D11/` for Direct3D 11), because the net10 and net11 test runs execute in parallel. After verifying that the new output is expected, update the baselines with:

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
- [MobileServices](samples/MobileServices): iOS and Android check page for platform services (message boxes, share, clipboard, haptics, opening links).
- [RemoteDevTools](samples/_tools/RemoteDevTools): Desktop tool that connects to a mobile app's `UseRemoteDevTools()` endpoint and opens the full DevTools panel.

```sh
dotnet run --project samples/HelloWorld                                         # Minimal desktop window
dotnet run --project samples/ShadcnGallery/ShadcnGallery.Desktop                # Shadcn showcase (GPU by default; add -- --software to compare)
dotnet run --project samples/_tools/SamplePreview -- --app WorkspaceApp --out preview.png

# Single-file NativeAOT publish (add -p:AwAUILowMemory=true on macOS for low-memory small-heap apps)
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
