# AwAUI for JetBrains Rider (`rider-awaui`)

Official JetBrains Rider plugin for AwAUI (`.awaui`) single-file components. Shares 100% of the semantic analysis, CSS4/Tailwind v4 engine, Live Preview renderer, and F5 Debug Hot Reload engine with VS Code via the unified `.NET` tooling binaries (`awaui-lsp`, `awaui-preview`, `AwAUI.HotReload.Agent`).

## Features

- **Native Syntax Highlighting & Editor Ergonomics**: Stateful `AwAuiLexer`, Rider color-scheme–aware `AwAuiSyntaxHighlighter`, color settings page, brace matching, `@* ... *@` commenting, native Reformat Code for `.awaui` files, and F7 navigation across `.awaui`, generated C#, and code-behind.
- **Full-Stack IntelliSense (`awaui-lsp`)**: Project-aware Roslyn C# completions/hover/go-to-definition/rename/diagnostics + CSS4 (333 properties, values, pseudo-classes, specificity) + Tailwind v4 (variants, project `@theme`, conflict diagnostics, class sorting, color swatches) + `MarkupFormatter`.
- **Interactive Split-Editor Live Preview**: `Code | Split | Preview` native Rider editor powered by `AwAUI.PreviewWorker` (`HeadlessPlatform` + SIMD `SoftwareRenderBackend`) with pointer/wheel/keyboard interaction, Dark/Light/RTL/Viewport presets, and Inspect Click-to-Source.
- **F5 Debug Hot Reload**: `AwAuiHotReloadService` listens to Rider debug sessions and `.awaui`/`.css`/pure C# `Component` `.cs` saves, pushing instant style patches and collectible-ALC `[UnsafeAccessor]` component patches (with Portable PDB `#line` breakpoints and state preservation).

## Build & Run (requires JDK 21 & Gradle 8+)

First build the shared .NET tooling binaries from the repository root:

```bash
dotnet build src/tools/AwAUI.LanguageServer/AwAUI.LanguageServer.csproj -c Release
dotnet build src/tools/AwAUI.HotReload.Agent/AwAUI.HotReload.Agent.csproj -c Release
dotnet build src/tools/AwAUI.PreviewWorker/AwAUI.PreviewWorker.csproj -c Release
```

Then build or launch Rider sandbox with the plugin:

```bash
cd tooling/rider-awaui
gradle runIde        # Launch JetBrains Rider with AwAUI plugin installed
gradle buildPlugin   # Build distributable .zip under build/distributions/
```

## Debugging with Hot Reload in Rider

When launching a `.NET` Debug Run Configuration in Rider, `AwAuiHotReloadService` exposes the required environment variables (or configure them once in your Run Configuration template):

- `DOTNET_MODIFIABLE_ASSEMBLIES=debug`
- `AWAUI_HOTRELOAD=1` (the runtime still reads the older mixed-case `AwAUI_HOTRELOAD` for compatibility)
- `DOTNET_STARTUP_HOOKS=<path-to>/AwAUI.HotReload.Agent.dll`
- `AWAUI_HOTRELOAD_ENDPOINT=<coordinator-ws-url>`

Saving any `.awaui` or `.css` file (or pressing `Ctrl+Alt+R` / **Debug → Apply AwAUI Hot Reload**) pushes the patch immediately without restarting the debug session.
