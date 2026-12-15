# DevTools, IDE Tooling & Hot Reload

AwAUI ships with an integrated F12 DevTools inspector (`AwAUI.DevTools` + `AwAUI.Diagnostics`), official IDE extensions for **VS Code**, **JetBrains Rider**, and **Visual Studio 2022/2026** backed by the shared `awaui-lsp` (`AwAUI.LanguageServer`), `AwAUI.PreviewWorker`, and `AwAUI.HotReload.Agent`, plus CLI and in-IDE Hot Reload integration.

---

## Agent debugging (Codex and Claude Code)

Run `awaui agent init` at the project root, or use `awaui agent init <directory> --target codex` or `--target claude`. This installs the project skill and appends a short routing hint to `AGENTS.md` and/or `CLAUDE.md`. Restart the agent session to pick it up. Repeating init preserves existing instructions and refuses to replace a different skill. This checkout already includes both integrations.

From the repository root, if the CLI is not on PATH:

```sh
dotnet build src/tools/AwAUI.Cli -f net11.0
# Use this executable for awaui in both terminals:
src/tools/AwAUI.Cli/bin/Debug/net11.0/awaui dev --agent samples/TodoApp -- --software
```

In another terminal, use the same CLI:

```sh
awaui debug snapshot --project samples/TodoApp
awaui debug inspect '.title'
# Change .title font-size in App.awaui.css from 22px to 30px and save.
awaui debug verify '.title' --since <revision> --expect 'font-size=30px'
awaui debug screenshot
awaui debug logs
```

Replace `<revision>` with the full window ID and counter from the snapshot, including the colon. Use `--project` or `--session` to disambiguate windows. Use a unique CSS selector or a window-local `eN` reference. A snapshot is limited to 256 nodes and 48 levels; pass a selector to scope it. Source locations are optional. Use `--json` for structured results. Errors and timeouts return a nonzero exit code.

`verify` waits for a hot reload notification followed by a rendered frame in that same window. A restarted process needs a fresh baseline. The notification does not identify the originating edit: check the result, particularly if multiple people are editing. Each `--expect` checks one exact text, box width/height (logical pixels, no units), or reported computed style. Use `--screenshot` to request a PNG, or `--timeout 30000` to change the 15-second deadline. The watcher can restart for unsupported edits; do not automate restart prompts for a user's session.

Use a trusted local desktop Debug project with diagnostics enabled. Only `dev --agent` opts into the current-user named pipe and watch log. Input is disabled unless the same launch explicitly includes `--allow-input`. Snapshots omit editor values; visible text, screenshots and console logs can still contain sensitive data. PNGs and session files live under the user's local application data directory in `AwAUI/debug-v1`, outside the project. Remove sensitive captures after use.

### Choosing windows and collecting evidence

See the [DevTools and Agent product review (中文)](devtools-debugging-design.zh-CN.md) for diagnostic examples and proposed next steps.

`awaui debug sessions --project <project> --json` lists candidate windows without reading their UI. Add `--probe` to read a bounded snapshot of each and return a first component hint and revision, not the node contents. A failed probe leaves the revision null. The list can be empty. A process can host both the application and its inspector. Select the intended session explicitly; the first component is only a hint.

```sh
awaui debug sessions --project samples/TodoApp --probe --json
# Set sid from the chosen session and rev from the pre-edit snapshot.
awaui debug snapshot --session "$sid" --json
awaui debug metrics --session "$sid" --json
# Example after editing the title, assuming its text should still be Tasks:
awaui debug verify '.title' --session "$sid" --since "$rev" --expect 'text=Tasks' --expect 'font-size=30px' --json
```

All expectations must match the same target on the same verified frame. The first mismatch fails. JSON failures retain `error` and add a `code` such as `multiple_windows`, `session_closed`, `timeout`, `unsupported_metrics` or `expectation_failed`. Use `sessions` to resolve ambiguity, take a new baseline after a restart, and check `status` / `logs` after timeouts.

`metrics` is a point read, not a recording. Top-level `frame` is the last presented frame; `metrics.lastFrame` reports the latest host tick (frameId, rendered, totalMs, buildMs, styleMs, layoutMs, paintMs and rasterMs). An idle tick can have rendered=false. `metrics.droppedFrames` is the cumulative host counter. `metrics.memory` reports process managed, working set and cumulative allocated bytes, target element/component counts, display list and texture bytes when available. Missing readings are null. Sample at equivalent states; one tick is insufficient to infer FPS, P95 or a leak. Reading memory walks the live tree; avoid polling it per frame. This command requires runtime support and does not advance the hot reload revision by itself.

### Recording a frame sequence and comparing memory

Use a runtime and CLI built from the same checkout. These commands require the complete **session** from `awaui debug sessions --probe --json`, not the F12 target name (e.g. `w1`). Set `sid` to that ID. From outside the project also pass `--project <path>`.

```sh
awaui debug trace start --session "$sid" --json
# Reproduce the problem, then stop within 120 seconds.
awaui debug trace stop --session "$sid" --json
awaui debug trace show --session "$sid" --json

awaui debug memory take --session "$sid" --label "Warm baseline" --json
# Repeat the action and return to the same screen.
awaui debug memory take --session "$sid" --label "After ten cycles" --json
awaui debug memory list --session "$sid" --json
# Substitute the two result.snapshot.id values from this same session.
awaui debug memory diff --session "$sid" --baseline 1 --current 2 --json
```

- Successful captures return `{session, project, operation, result}`. Failures exit nonzero and return `{code, error}`. Older runtimes may return `unsupported_capture`. Select the application window, not the inspector. Snapshot IDs are local to a target and should never be carried over to a restarted session.
- `trace stop` and `trace show` return `result.frames`, `summary`, `frameCount`, `observed` and `truncated`. Only the newest 2,048 frames are retained. Summary statistics describe these retained frames. A trace can be empty if the app was idle. Only the recorder that started a trace can stop it. An abandoned CLI recording is discarded after 120 seconds. `trace show` reads the last **completed** recording from either F12 or CLI; it does not stop a running one.
- `memory take` accepts an optional name (1–80 characters). The last 32 snapshots are shared with F12. `memory list` returns `result.snapshots`, and `memory diff` returns `result.diff` including object counts and component type changes. The command never forces a collection. If a snapshot is missing, check the current list. Clearing the list in F12 also removes CLI snapshots.
- `trace_busy` means a recorder is already active. `trace_inactive` means the CLI has no recording to stop. `trace_unavailable` and `snapshot_unavailable` mean there is no matching completed recording or pair of snapshots. Do not switch windows or retry against unrelated data.

### Replaying actions and checking a performance budget

Start a **test** window with input explicitly enabled. The default `--agent` session remains read-only. Actions are sent to the selected window's UI dispatcher. A click or text entry can change application state. Use fixtures with non-sensitive data and reset to the same screen before comparing runs.

```sh
# Terminal 1, from the repository root:
awaui dev --agent --allow-input samples/TodoApp

# Terminal 2: choose the app, not the PanelView inspector.
awaui debug sessions --project samples/TodoApp --probe --json
# Set sid to that session ID. Confirm inputEnabled is true.
awaui debug status --session "$sid" --json
awaui debug replay docs/todo-replay.json --session "$sid" --json > before.json
# Apply the change and restore the original state. Re-select sid if necessary.
awaui debug replay docs/todo-replay.json --session "$sid" --compare before.json --json
awaui debug trace show --session "$sid" --json
```

The [example plan](todo-replay.json) exercises filters and returns to All. Use unique CSS selectors or window-local eN references. Reusable scripts should prefer selectors. The CLI validates all 1–100 steps before acting. A plan must include at least one input step. The supported steps are:

| Op | Fields | Semantics |
| --- | --- | --- |
| `click`, `hover` | `target` | Hit test the center of the target; reject obscured or missing targets. |
| `scroll` | `target`, `deltaY` | Wheel event, nonzero integer between -4000 and 4000. |
| `type` | `target`, `text` | Insert up to 512 characters into the focused editable input. Click it first. |
| `wait` | `target`, optional `expect` | Poll for a unique match and an optional exact check such as `text=Tasks`, `width=300` or `display=flex`. |
| `pause` | `ms` | Delay 1–5000 ms, e.g. for a fixed animation interval. Prefer observable waits. |

The CLI waits for a host tick after each input. A tick confirms dispatch, not the intended application result: add `wait` to check a postcondition. The scenario uses the existing `--timeout` deadline (default 15 seconds). A failed step aborts the remaining actions and stops the trace. Previous input is not rolled back.

`budget` accepts `p95Ms`, `maxMs`, `droppedFrames`, `minFrames` (default 1), and `tolerancePercent` (default 10). Upper bounds are inclusive. A comparison requires a passing report with the same normalized steps and checks P95 against baseline P95 × (1 + tolerancePercent / 100) in addition to the absolute limits. `performance_regression` and `insufficient_samples` return nonzero with `result.violations`. Truncated traces cannot pass. Use a stable device, build, viewport and warm-up procedure. The short example is a smoke check; increase minFrames and scenario length for performance gates.

### Understanding a layout or a slow frame

In **Elements → Styles → Why this size?**, compare the selected border and content boxes with parent space, padding, bounds and the applied declarations. The most recent invalidation identifies the last recorded trigger, not necessarily the root cause. No parent or constraint data is inferred when a target cannot report it.

In **Performance**, turn on **Link events** before reproducing an issue. Pin a bar or review a recording. The timeline joins retained Network requests overlapping the frame and Console entries from 100 ms before frame start to 100 ms after frame end. Offsets are relative to frame end. Click a row to inspect the request or filter the console. Network capture is opt-in and stops when leaving these views. Only events in the panel's bounded history are available; old traces do not restore evicted events. Proximity does not imply causation.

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

### 5. Performance & Memory Diagnostics (`Perf` / `Resources`)

In **Performance**, stop a recording to review its peak. Use **Previous** and **Next** for pages of 60 frames, **Recording peak** to find the slowest retained frame, and **Back to live** to leave the recording. **Last recording** loads the last completed recording, including one captured by the CLI. In the live view, click a bar or **Pin slowest** to hold a frame's details while new samples arrive. **Follow latest** releases it. The chart covers up to 60 recent samples; P95 covers up to 120. The 16.7 ms line is a 60 Hz reference. Over-budget and dropped are separate signals. Idle apps can have low observed FPS.

In **Memory**, choose **Capture baseline**, exercise the app, return to the same screen, and choose **Capture & compare**. Name a snapshot in the toolbar. Each new capture compares the latest pair unless **Lock baseline** is on. Choose **Refresh** to see new snapshots taken by the CLI. Select **Base** and **Diff** for another pair. Sustained growth is a lead, not proof of a leak.

**Copy for Agent** uses the platform clipboard on Elements, Performance and Memory. It copies the selected element reference, frame timings or selected memory differences and the target hint. It omits user-entered text, snapshot labels, logs, screenshots and network contents.

The built-in **Performance** and **Memory** tabs consume the `Perf` and `Resources` protocol domains:

- `Perf.getMetrics` / `Perf.startRecording` / `Perf.stopRecording` track 1s sliding-window FPS, average/P95/max frame time, stage timings, and process CPU usage.
- `Resources.getMemory` reports managed heap, working set, GC Gen0/1/2 counts, allocation rate, live `Element`/`Component`/`Bitmap` counts, `displayListBytes`, `textureBytes`, and per-cache usage/budgets in `breakdown` (`renderImageCache` / `renderImageCacheBudget`, `gpuLayerCache` / `gpuLayerCacheBudget`, `glyphCache` / `glyphCacheBudget` — reflecting `AwAppBuilder.UseRenderCacheOptions(...)`).
- `Resources.takeMemorySnapshot`, `Resources.diffMemorySnapshots`, and `Resources.forceGc` support before/after leak triage directly from the F12 Memory panel.

> [!NOTE]
> `AwAppBuilder` stores `UseDevTools()` in a lazy delegate so that release builds (including NativeAOT) trim `AwAUI.Diagnostics` and `AwAUI.DevTools` completely when DevTools is not enabled.

---

## IDE Extensions (VS Code, JetBrains Rider, Visual Studio) & `awaui-lsp`

All three official IDE extensions share one unified backend (`AwAUI.LanguageServer`, `AwAUI.PreviewWorker`, and `AwAUI.HotReload.Agent`) so diagnostics, Roslyn IntelliSense, live preview, and zero-restart hot reload stay consistent across editors:

| IDE | Source Directory | Artifact | Official Marketplace |
|---|---|---|---|
| **VS Code / Cursor / Windsurf** | `tooling/vscode-awaui` | `awaui-vscode-<version>.vsix` | Visual Studio Marketplace (`awaui.awaui-vscode`) & Open VSX |
| **JetBrains Rider (2025.1+)** | `tooling/rider-awaui` | `awaui-rider-<version>.zip` | JetBrains Marketplace (`com.awaui.rider`) |
| **Visual Studio 2022 / 2026** | `tooling/vs-awaui` | `AwAUI.VisualStudio-<version>.vsix` | Visual Studio Marketplace (`awaui.AwAUI-VisualStudio`) |

### Shared Capabilities

- **Syntax Highlighting**: Directives (`@using`, `@namespace`, `@inherits`, `@implements`, `@attribute`, `@typeparam`, `@inject`, `@page`, `@code`, `@functions`, `@model`, `@layout`, `@preservewhitespace`), control flow (`@if`, `else`, `@foreach`, `@for`, `@while`, `@switch`, `@case`, `@default`, `@try`, `@catch`, `@finally`), embedded C# (`@(...)`, `@identifier`, `@code`), `<style>` / `<style scoped>` / `<style global>`, intrinsic vs. PascalCase component tags, `@bind-*`, `@on*`, `@ref`, `@key`, and Tailwind `class` / `Class` attributes.
- **Roslyn + CSS + Tailwind LSP (`awaui-lsp`)**: Incremental Roslyn compilations with cached syntax trees, go-to-definition, hover, rename, completion, document symbols, code actions, semantic tokens, CSS/Tailwind completions, and cross-file diagnostics.
- **Interactive Live Preview (`AwAUI.PreviewWorker`)**: Split-pane live rendering with hover highlight, click-to-inspect source sync, zoom/fit, theme switching, DPI scale, width/height presets, interactive input forwarding (mouse, wheel, keyboard, text), live prop overrides, and instant patching of unsaved `.awaui` / `.awaui.css` buffers without recompiling.
- **In-IDE Hot Reload (`AwAUI.HotReload.Agent`)**: Loopback WebSocket hot patching of `.awaui` components, sidecar `.awaui.css`, and Tailwind styles directly into debugged processes (supporting both `net10.0` and `net11.0`) while preserving reactive `State<T>` values.

### Building & Installing Locally

```sh
# 1. Build the shared server bundle
dotnet publish src/tools/AwAUI.LanguageServer/AwAUI.LanguageServer.csproj -c Release -o artifacts/ide-server
dotnet publish src/tools/AwAUI.PreviewWorker/AwAUI.PreviewWorker.csproj -c Release -o artifacts/ide-server
dotnet publish src/tools/AwAUI.HotReload.Agent/AwAUI.HotReload.Agent.csproj -c Release -f net10.0 --no-self-contained -o artifacts/ide-server/agent-net10.0
dotnet publish src/tools/AwAUI.HotReload.Agent/AwAUI.HotReload.Agent.csproj -c Release -f net11.0 --no-self-contained -o artifacts/ide-server/agent-net11.0

# 2. VS Code extension (bundles server/ automatically when staged)
cd tooling/vscode-awaui
npm ci && npm run compile && npm test
npx @vscode/vsce package
code --install-extension awaui-vscode-*.vsix
```

You can also point VS Code at a custom local server build via settings:

```json
{
  "awaui.lsp.path": "/path/to/AwAUI.LanguageServer.dll",
  "awaui.preview.autoOpen": false,
  "awaui.hotReload.enabled": true
}
```

For JetBrains Rider (`cd tooling/rider-awaui && ./gradlew buildPlugin`) and Visual Studio (`msbuild tooling/vs-awaui/AwAUI.VisualStudio.csproj /t:Restore` then `/t:Build /p:Configuration=Release`), pre-built packages and `awaui-ide-SHA256SUMS.txt` are also published on [GitHub Releases](https://github.com/AwAUI/AwAUI/releases). See [`.github/PUBLISHING.md`](../.github/PUBLISHING.md) for CI marketplace publishing details.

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
