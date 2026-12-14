# AwAUI Documentation

Welcome to the **AwAUI** developer documentation. AwAUI is a pure C# cross-platform UI engine featuring declarative single-file components (`.awaui`), a standard CSS cascade and layout engine, a built-in software & GPU renderer, and integrated F12 DevTools.

- **Target platforms**: Windows, macOS, Linux, Android, iOS, and WebAssembly (Browser)
- **Target runtimes**: .NET 10–11 (NativeAOT-ready on desktop and mobile)

---

## Documentation Index

| Guide | What You Will Learn |
|---|---|
| [Getting Started](getting-started.md) | Installing `AwAUI.Templates`, platform packages (`AwAUI.Desktop.*`, `AwAUI.Browser`, `AwAUI.Android`, `AwAUI.iOS`), using the `awaui` CLI (`new`, `init`, `add`, `diff`, `build`), and NativeAOT publishing. |
| [`.awaui` Component Syntax](awaui-syntax.md) | Authoring single-file components with `@using`, `@code`, `@if` / `@foreach`, `@bind` / `@bind-*`, `@on*`, `@ref`, `@key`, `<style>` / `<style scoped>` / `<style global>`, and pure C# component interop. |
| [CSS, Layout & Tailwind v4](css-and-tailwind.md) | CSS engine scope, Flexbox / Grid / Block / Inline / Table layout, `AwAUI.Themes.Fluent` (`FluentTheme`), and `AwAUI.Shadcn` + `AwAUI.Tailwind` v4. |
| [MVVM & Reactive State](mvvm-and-state.md) | Choosing between `State<T>` / `Computed<T>` / `Reactive.Effect` / `AsyncResource<T>` / `QueryClient` and `AwAUI.Mvvm` (`ObservableObject`, `RelayCommand`, `AsyncRelayCommand`, `ObservableStateAdapter`, `CollectionView`, `ViewLocator`, `ViewHost`, `IServiceProvider` DI). |
| [Navigation & Routing (`AwAUI.Router`)](router.md) | Dual-mode navigation framework supporting `go_router`-style code configuration, C#-idiomatic compile-time file-based routing, nested shells & stateful tabs, guards, lazy loading, Browser History API, and DeepLinks. |
| [Multi-Window & Modal Dialogs](multi-window.md) | Building multi-window desktop apps with owned windows, async modal dialogs (`ShowDialogAsync<T>`), `WindowManager`, `ClosingRequested`, `WindowCapabilities`, `WindowPlacement`, `RequestAttention`, and single-view fallback. |
| [WebView Interop & Custom Painting](webview-and-custom-painting.md) | Integrating complex web libraries (ECharts, Monaco Editor) via `AwAUI.WebView` (`app://` offline assets, `window.awaui` bridge, airspace overlay freeze) and building high-performance pure C# controls with `PaintSurface` / `DrawingSurface`. |
| [Building High-Performance Components](high-performance-components.md) | Authoring 60fps+ components with zero per-frame VDOM rebuilds via `SetStyleOverride`, `RequestAfterLayout` FLIP animations, `DrawingSurface` caching, virtualization, and headless performance tests. |
| [Migrating from Avalonia](migrating-from-avalonia.md) | Side-by-side migration guide for Avalonia developers: XAML to `.awaui`, Avalonia Styles to CSS, control mappings (`DataGrid`, `TreeDataGrid`, `ColorPicker`, `ItemsRepeater`), and `AppBuilder` to `AwAppBuilder` / `UIHost`. |
| [DevTools, IDE & Hot Reload](devtools-and-hotreload.md) | Built-in F12 DevTools (`DevToolsPanel`, `DevToolsDockHost`, `RemoteDevToolsSession`, `Components` domain), official IDE extensions (VS Code, Rider, Visual Studio) + `awaui-lsp` / Live Preview, and Hot Reload workflows. |

---

## Architecture Overview

AwAUI separates platform windowing, rendering, CSS/layout, reactive UI, and component libraries into focused assemblies:

| Layer | Packages / Assemblies | Responsibility |
|---|---|---|
| **Core & Graphics** | `AwAUI.Foundation`, `AwAUI.Graphics`, `AwAUI.Render`, `AwAUI.Imaging`, `AwAUI.Text`, `AwAUI.Svg` | Geometry, colors, `DrawingContext` / `DisplayList`, pure C# software renderer, text shaping, PNG/SVG support |
| **CSS & Layout** | `AwAUI.Css`, `AwAUI.Layout`, `AwAUI.Tailwind` | CSS parser, cascade, computed styles, Flexbox/Grid/Block/Inline/Table layout, Tailwind v4 compiler |
| **UI & Markup** | `AwAUI.UI`, `AwAUI.Markup`, `AwAUI.Mvvm` | `Node`, `Component`, `State<T>`, `Computed<T>`, `UIHost`, `.awaui` source generator, MVVM primitives |
| **Controls & Themes** | `AwAUI.Controls`, `AwAUI.Controls.DataGrid`, `AwAUI.Themes.Fluent`, `AwAUI.Shadcn`, `AwAUI.Charts`, `AwAUI.Icons.Lucide` | Standard Fluent controls, `DataGrid` / `TreeDataGrid`, New York v4 Shadcn components |
| **Platform Hosts** | `AwAUI.Desktop`, `AwAUI.Desktop.Windows`, `AwAUI.Desktop.macOS`, `AwAUI.Desktop.Linux`, `AwAUI.Browser`, `AwAUI.Android`, `AwAUI.iOS`, `AwAUI.Headless` | Platform windowing, GPU backends (D3D11 / Metal / GLES / WebGL2), WASM, mobile, and headless testing |
| **Diagnostics & Tooling** | `AwAUI.Diagnostics`, `AwAUI.DevTools`, `AwAUI.Cli`, `AwAUI.LanguageServer` | F12 Inspector protocol, `DevToolsPanel`, `DevToolsDockHost`, `awaui` CLI, `awaui-lsp` |

---

## Reference Samples

The repository includes a progression of runnable samples under `samples/` (see [samples/README.md](../samples/README.md)):

- **`samples/HelloWorld`** — Minimal desktop app with `.awaui`, `AwAppBuilder`, `FluentTheme`, and NativeAOT single-file publishing.
- **`samples/TodoApp`** — `State<T>`, `Computed<T>`, `@bind`, `@key`, `.awaui.cs` code-behind, C# component interop, and F12 DevTools.
- **`samples/DrawingCanvas`** — Direct 2D vector drawing with `DrawingContext` / `DisplayList` on software and GPU backends.
- **`samples/WebViewDemo`** — Cross-platform hybrid WebView hosting custom `app://` assets, `window.awaui` JS ↔ C# messaging, script evaluation, and `AutoFreezeOnOverlay` airspace handling.
- **`samples/ControlCatalog`** — Stack A (Fluent): `AwAUI.Controls`, `DataGrid`, `FluentTheme`, and `AwAUI.Mvvm` across Desktop and Browser.
- **`samples/ShadcnGallery`** — Stack B (Shadcn): `AwAUI.Shadcn` declarative `.awaui` components and Tailwind v4 runtime playground across Desktop and Browser.
- **`samples/WorkspaceApp`** — Full reference application with custom frameless titlebar, multi-window support, and layered CSS across Desktop and Browser.
