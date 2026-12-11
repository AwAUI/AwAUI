# Changelog

All notable changes to the **AwAUI for Visual Studio Code** extension (`awaui.vscode-awaui`) will be documented in this file.

## [0.2.4] - 2026-12-11

### Added
- **Auto-Fit & Manual Preview Zoom**: Added `−` / `Fit | 25%..200%` / `+` zoom toolbar controls, `Ctrl/Cmd + Wheel` zooming, `ResizeObserver` auto-refit, and scaled pointer/inspect coordinate mapping so large viewports (`1280×800`, `768×1024`, `375×812`) fit cleanly without clipping.
- **Automatic File Nesting**: Automatically folds `*.awaui.cs`, `*.awaui.css`, and `*.awaui.global.css` under their matching `*.awaui` file in the Explorer (`awaui.fileNesting.enabled`).
- **Enhanced C# / CSS4 / Tag / Tailwind Highlighting**: Upgraded `source.awaui` TextMate grammar and full Roslyn token-by-token LSP semantic tokens across `@code`, `@()`, `@if`/`@foreach`, `@onclick`, `<style>`, inline `style="..."`, and Tailwind `class="..."` variants/arbitrary values.
- **Extension Icon & Keybindings**: Added official AwAUI icon (`icon.png`), `Ctrl+K V` / `Cmd+K V` preview shortcut, and `Alt+F10` / `Cmd+Alt+R` hot reload shortcut.

### Fixed
- Fixed false `CS0029` diagnostics on `@bind` targeting `State<T>` and false `CS1061` errors on `<Button IsAccent="true">` in both LSP diagnostics and Live Preview / F5 Hot Reload patching.
- Fixed multi-target `<TargetFrameworks>` MSBuild project evaluation (e.g. `net10.0;net11.0` projects such as `ShadcnGallery`).
- Automatically registers `ShadcnTheme` / `Application.Initialize()` during Live Preview and prevents unmounted sessions from overwriting error banners with blank white frames.

## [0.2.0] - 2026-12-11

### Added
- **Unified Roslyn + CSS4 + Tailwind v4 Language Server (`awaui-lsp`, LSP 3.17)** bundled directly inside the extension:
  - Full `.awaui` Markup, embedded C# (`@code`, `@(...)`, `@foreach`, `@switch`, `@bind`), CSS4, and Tailwind v4 completions, hover documentation, diagnostics, go-to-definition, references, rename, linked tag editing, formatting, folding, document symbols, document colors, and semantic tokens.
- **Interactive Headless Live Preview (`AwAUI: Open Live Preview`)**:
  - Powered by the bundled pure-C# SIMD `AwAUI.PreviewWorker` with automatic system & project font loading.
  - Real-time unsaved-buffer hot updates preserving component `State<T>`.
  - Interactive mouse, wheel, and keyboard forwarding, `[AwAuiPreview]` variant switcher, viewport presets, `1x`/`2x` DPR, Dark / High Contrast / RTL toggles, Inspect-to-Source box overlay, and Live Props drawer.
- **Zero-Config F5 Debug Hot Reload**:
  - Automatically injects `AwAUI.HotReload.Agent` via `DOTNET_STARTUP_HOOKS` when debugging `.NET` apps (`coreclr` / `netcoredbg`).
  - Channel 1 instant CSS hot-swap (~10ms) and Channel 2 collectible-ALC `.awaui` component hot-swap (~70ms warm) with Portable PDB `#line` breakpoint preservation and state-preserving slots.
- **Syntax Highlighting**:
  - Rewritten TextMate grammar (`source.awaui`) with embedded C# and CSS scopes, `@` directives, `@event` / `@bind` / `@key` / `@ref` attributes, and auto-closing tag/bracket rules.

## [0.1.0] - 2026-12-07

### Added
- Initial `.awaui` TextMate syntax highlighting and basic LSP integration.
