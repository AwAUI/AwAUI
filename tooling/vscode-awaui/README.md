# AwAUI for Visual Studio Code (`vscode-awaui`)

Full IDE tooling for AwAUI (`.awaui`) single-file components in Visual Studio Code, Cursor, and Windsurf.

## Features

- **Dual-Layer Syntax Highlighting**:
  - Updated TextMate grammar (`syntaxes/awaui.tmLanguage.json`) with full C# raw/verbatim/interpolated strings, control-flow `{ }` scoping, `@:` line text, inline `style="..."` CSS, directive attribute C# expressions, and Tailwind variant tokens.
  - AST + Roslyn Semantic Tokens (`textDocument/semanticTokens/full`) highlighting Components vs Intrinsic tags, directive attributes, reactive `State<T>`/`Computed<T>` members, and Tailwind variants.
- **Full-Stack IntelliSense (`awaui-lsp`)**:
  - Automatic `awaui-lsp` binary discovery (configured path → bundled `server/` → workspace build → `PATH`).
  - Project-aware Roslyn C# completions (including `@item.` member access), hover with XML docs, Go-to-Definition (`.awaui` ↔ `.cs` ↔ `.awaui`), Find References, Cross-File Rename, and mapped `CSxxxx` diagnostics.
  - Full CSS4 completions (333 properties, value keywords, named colors, pseudo-classes/elements, `@media`/`@container` features, inline `style="..."`), selector specificity hover, and color pickers.
  - Full project-aware Tailwind v4 completions (with custom `@theme`/`@utility`), hover generated CSS + resolved colors, conflict warnings (`AW5003`), quick-fix conflict removal, and canonical class sorting.
  - `MarkupFormatter` formatting, linked open/close tag editing, folding ranges, document symbols, context-aware comment toggling (`Ctrl+/` / `Cmd+/` across markup `@* ... *@`, `@code` `//`, and `<style>` `/* ... */`), and F7 view switching between `.awaui`, generated C#, and `.awaui.cs` code-behind.
- **Interactive Live Preview (`AwAUI: Open Live Preview`)**:
  - Side-by-side Webview canvas powered by `AwAUI.PreviewWorker` (pure C# SIMD headless renderer).
  - Multi-variant `[AwAuiPreview]` selector, viewport presets, Dark/Light/RTL toggles, Inspect Click-to-Source, Live Props drawer, animation stepping, and live-as-you-type updates.
- **Zero-Config F5 Debug Hot Reload**:
  - Automatically hooks `coreclr` and `netcoredbg` debug launches to inject `AWAUI_HOTRELOAD_ENDPOINT`, `DOTNET_STARTUP_HOOKS` (`AwAUI.HotReload.Agent.dll`), and `DOTNET_MODIFIABLE_ASSEMBLIES=debug`.
  - Saving `.awaui`, `.css`, or pure C# `Component` `.cs` files during debugging pushes instant style patches (<10ms) and collectible-ALC `[UnsafeAccessor]` component patches (with Portable PDB `#line` breakpoints and full `State<T>` preservation).
  - Supports Android / mobile remote hot reload over `UseRemoteDevTools()` without `DOTNET_STARTUP_HOOKS` on non-AOT CoreCLR Debug builds.

## Commands & Settings

- `AwAUI: Open Live Preview` (`awaui.openPreview`)
- `AwAUI: Toggle Markup / Generated / Code-Behind View` (`F7`)
- `AwAUI: Toggle Comment` (`awaui.toggleComment`, `Ctrl+/` / `Cmd+/`)
- `AwAUI: Apply Hot Reload to Running Debug Session` (`awaui.hotReloadApply`)
- `AwAUI: Connect Remote Hot Reload (Android / Mobile)` / `Disconnect Remote Hot Reload`
- `AwAUI: Restart Language Server` (`awaui.restartServer`)
- `awaui.lsp.path`, `awaui.completion.enabled`, `awaui.hotReload.enabled`, `awaui.hotReload.onSave`, `awaui.preview.liveUpdate`

## Verify Locally

```bash
npm test
```
