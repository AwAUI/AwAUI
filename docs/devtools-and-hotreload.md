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

AwAUI's development loop is productized as `awaui dev` (`awaui watch` is an alias):

```sh
# Run the TodoApp sample with the hot-reload development loop
awaui dev samples/TodoApp

# HelloWorld, passing arguments through to the application
awaui watch samples/HelloWorld -- --software
```

Useful options:

```text
-c, --configuration <配置>  Build configuration (Debug/Release)
-f, --framework <框架>      Target framework for multi-targeted projects
    --no-restore            Skip NuGet restore
    --no-hot-reload         Disable .NET Hot Reload (rebuild + restart on changes)
    --no-check              Skip the startup .awaui/CSS validation pass
    --non-interactive       Run dotnet watch without console input handling
    --verbose               Enable verbose dotnet watch output
```

### What the command does

1. Resolves the target directory to its single `.csproj` (or accepts an explicit project file).
2. Runs the same `.awaui` markup and CSS validation as `awaui build --check-only` before starting.
3. Starts `dotnet watch` for the project. `AwAUI.Markup.targets` contributes `.awaui`, `.awaui.css`, Tailwind entry/import files, and project global stylesheets to `dotnet watch`'s file set, so changes are incrementally rebuilt.
4. Watches the project tree independently to print AwAUI-specific, type-aware terminal messages:
   - `.css` → stylesheet hot replacement in the cascading style engine;
   - `.awaui` → incremental generator rebuild and hot UI reconstruction;
   - `.cs` / `.awaui.cs` → .NET Hot Reload when the edit is supported, otherwise restart;
   - `.csproj` / `.props` / `.targets` → project re-evaluation and restart.
5. Preserves `dotnet watch` output and adds concise `[awaui]` summaries for successful incremental builds, MSBuild errors, applied hot updates, and edits that cannot be hot-applied.

### Runtime behavior

The runtime pieces are already part of `AwAUI.UI`:

- Every `UIRoot` is weakly registered with `HotReloadManager`, so the registry does not keep closed windows alive.
- `AwAuiMetadataUpdateHandler` receives .NET Hot Reload metadata updates on .NET 8+ and invalidates the live UI roots on their UI dispatchers. Mounted components are rebuilt while their `State<T>` objects and element state are preserved where the reconciler can retain them.
- Component-scoped styles (`<style>` or `.awaui.css`) are compiled into the component partial class as hot-reloadable static properties. After a metadata update, live roots re-read the component style hooks and replace the affected component stylesheet in place in the cascade, preserving its ordering relative to other sheets.
- Project global stylesheets and Tailwind output are registered in `AppStyleSheets`. Generated registration types are marked with `AwAuiHotReloadStylesAttribute`; after a metadata update, the handler invokes their `Register()` method again. `AppStyleSheets.RegisterOrUpdate` then replaces the existing stylesheet in every live render pipeline on the next frame.
- Unsupported C# edits follow standard `dotnet watch` behavior: the app is rebuilt and restarted. `--no-hot-reload` forces this behavior for all edits.

### Manual end-to-end verification

The following steps verify the complete loop in the bundled samples:

1. Build the CLI:

   ```sh
   dotnet build src/tools/AwAUI.Cli/AwAUI.Cli.csproj
   ```

2. Start TodoApp:

   ```sh
   dotnet run --project src/tools/AwAUI.Cli/AwAUI.Cli.csproj -- dev samples/TodoApp
   ```

3. While it is running, edit `samples/TodoApp/App.awaui.css` (for example, change a color or padding value). Expected terminal output includes a line like:

   ```text
   [awaui] 检测到变更 App.awaui.css → 样式表：增量编译后热替换级联样式，保留组件状态
   [awaui] 热更新已应用到运行中的应用。
   ```

   dotnet watch may also print a normal incremental-build success block (and AwAUI's `[awaui] 增量构建成功。` summary) depending on which files the edit caused MSBuild to emit. The already-open TodoApp window should update without losing the current todo-list state.

4. Edit `samples/TodoApp/App.awaui` (for example, change visible text or add a small element). Expected output classifies the change as `markup`; the open window should rebuild the affected UI without a full process restart when the edit is supported by .NET Hot Reload.

5. Stop the first loop with `Ctrl+C`, then run the second sample:

   ```sh
   dotnet run --project src/tools/AwAUI.Cli/AwAUI.Cli.csproj -- watch samples/HelloWorld -- --software
   ```

   Edit `samples/HelloWorld/App.awaui` and confirm the same detection/build/hot-update sequence. Restore sample edits after verification.

6. To verify diagnostics, temporarily introduce an invalid `.awaui` document or unbalanced CSS braces. Startup validation should fail before the watch process starts; editing into an invalid state during a running session should show the original MSBuild diagnostic plus an `[awaui] 错误诊断:` / `[awaui] 构建失败:` summary.


### Troubleshooting

- On repository samples, project references intentionally have `Watch=false` by default (see `samples/Directory.Build.targets`) so dotnet watch does not treat every framework source file as part of the inner loop. Set MSBuild property or environment variable `AwAUIWatchFrameworkSources=true` when developing the framework itself through a sample app.
- The .NET 11 SDK can print repeated project-graph warnings such as duplicated output paths or missing metadata references for the multi-targeted framework references while loading the sample graph. They are a known dotnet-watch/MSBuild evaluation noise issue (dotnet/sdk#53985); they do not prevent the sample from building or hot-reloading.
- If a change is a C# rude edit (for example, changing a type shape rather than a method body), dotnet watch's restart message is expected. AwAUI cannot hot-apply edits that the runtime itself rejects.

For fast non-interactive validation without opening the full IDE loop, run:

```sh
awaui check src/
awaui build --check-only
```
