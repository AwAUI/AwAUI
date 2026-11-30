# DevTools, IDE Tooling & Hot Reload

AwAUI ships with an integrated F12 DevTools inspector (`AwAUI.DevTools` + `AwAUI.Diagnostics`), a VS Code extension (`tooling/vscode-awaui`) backed by `awaui-lsp` (`AwAUI.LanguageServer`), and Hot Reload integration.

---

## Built-in F12 DevTools (`AwAUI.DevTools`)

Every `UIHost` can attach DevTools in three deployment modes:

1. **Standalone window (`DevToolsPanel`)** — Opens a separate inspector window on **F12** (or `panel.Open()`).
2. **In-window docked (`DevToolsDockHost`)** — Docks the inspector inside the same application window (`Left`, `Right`, or `Bottom`) with a draggable splitter.
3. **Remote WebSocket (`RemoteDevToolsSession`)** — Connects a standalone `DevToolsPanel` to a remote app over WebSocket (e.g. `ws://127.0.0.1:9230/devtools`).

### 1. Standalone Inspector (`DevToolsPanel`)

In desktop apps, press **F12** (or `Ctrl+Shift+C` / `Cmd+Shift+C`) to toggle element picking and open the inspector, or launch with `--devtools`:

```sh
dotnet run --project samples/TodoApp -- --devtools
```

Attach `DevToolsPanel` programmatically to a `UIHost`:

```csharp
using AwAUI.DevTools;

var panel = DevToolsPanel.Attach(host, platform, backend, textEngine);
// Opens automatically on F12, or call panel.Open();
```

### 2. In-Window Docked Inspector (`DevToolsDockHost`)

Wrap your root `Node` in `DevToolsDockHost` to dock DevTools inside the same window rather than opening a second window:

```csharp
using AwAUI.DevTools;

var dock = DevToolsDockHost.Attach(host, rootContent, new DevToolsDockOptions
{
    Position = DockPosition.Right, // Left, Right, or Bottom
    InitialSize = 320f,
    MinSize = 160f,
    MaxSize = 900f,
    OpenInitially = false,
    OpenOnInspect = true, // Opens automatically when F12 pick mode starts
});
```

`DevToolsDockHost` also supports `Open()`, `Close()`, `Toggle()`, `SetPosition(DockPosition)`, and `SetDockSize(float)`.

### 3. Remote Inspector (`RemoteDevToolsSession`)

Connect to an app exposing a DevTools WebSocket endpoint:

```csharp
using AwAUI.DevTools;

await using var session = await RemoteDevToolsSession.ConnectAsync(
    "ws://127.0.0.1:9230/devtools",
    platform,
    backend,
    textEngine,
    openPanel: true);
```

### 4. The `Components` Protocol Domain

`AwAUI.Diagnostics` implements a structured JSON-RPC inspection protocol. In addition to element tree, layout, style, render, and performance domains, `ComponentsDevToolsDomain` (`"Components"`) exposes AwAUI's component layer:

| Method | Description |
|---|---|
| `Components.getTree` | Returns the active `Component` hierarchy (supports `depth` and response node budgets). |
| `Components.getState` | Inspects the reactive `State<T>` / `Computed<T>` values of a component by `componentId`. |
| `Components.getProps` | Inspects component properties by `componentId`. |
| `Components.getSourceLocation` | Returns the `.awaui` or `.cs` source file and line location for a component. |

> [!NOTE]
> `AwAppBuilder` stores `UseDevTools()` in a lazy delegate so that release builds (including NativeAOT) trim `AwAUI.Diagnostics` and `AwAUI.DevTools` completely when DevTools is not enabled.

---

## VS Code Extension & `awaui-lsp`

The VS Code extension lives in `tooling/vscode-awaui` and provides language support for `.awaui` files:

- **TextMate Syntax Highlighting** (`syntaxes/awaui.tmLanguage.json`):
  - Directives (`@using`, `@namespace`, `@inherits`, `@implements`, `@attribute`, `@typeparam`, `@inject`, `@page`, `@code`, `@functions`)
  - Control flow (`@if`, `else`, `@foreach`, `@for`, `@while`, `@switch`, `@case`, `@default`, `@try`, `@catch`, `@finally`)
  - Embedded C# expressions (`@(...)`, `@identifier`) and `@code` blocks delegated to `source.cs`
  - `<style>`, `<style scoped>`, and `<style global>` blocks delegated to `source.css`
  - Intrinsic lowercase tags vs. PascalCase component tags, `@bind-*`, `@on*`, `@ref`, `@key`, and Tailwind `class` / `Class` attributes
- **Completions**: Directives, built-in elements, CSS/Tailwind classes, and ARIA attributes (`aria-*`, `role`, `data-*`).
- **Language Server (`awaui-lsp`)**: Build `src/tools/AwAUI.LanguageServer/AwAUI.LanguageServer.csproj` (which outputs `awaui-lsp`) and point VS Code to it:

```json
{
  "awaui.lsp.path": "/path/to/awaui-lsp",
  "awaui.completion.enabled": true
}
```

### Building & Installing the VS Code Extension Locally

```sh
cd tooling/vscode-awaui
npm install
npm run compile
npm test

# Package and install .vsix
npx @vscode/vsce package
code --install-extension vscode-awaui-0.1.0.vsix
```

---

## Hot Reload

AwAUI integrates with .NET Hot Reload (`dotnet watch`) and reports Hot Reload capability through the DevTools protocol (`DevToolsAppInfo.HotReload`):

- Run your desktop or browser app with `dotnet watch`:

```sh
dotnet watch run --project samples/TodoApp
```

- Because `.awaui` files compile to C# `partial class`es via the `AwAUI.Markup` source generator, edits to `.awaui` markup, `@code` blocks, or `.cs` files are incrementally recompiled.
- For fast CLI verification without a full IDE loop, run:

```sh
awaui check src/
awaui build --check-only
```
