# Changelog

All notable changes to the **AwAUI for Visual Studio Code** extension (`awaui.vscode-awaui`) will be documented in this file.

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
