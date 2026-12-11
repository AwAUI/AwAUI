# Changelog

All notable changes to **AwAUI for Visual Studio** (`AwAUI.VisualStudio`) will be documented in this file.

## [0.2.0] - 2026-12-11

### Added
- Initial Visual Studio 2022 (17.8+) / 2026 (`amd64` + `arm64`) VSIX release.
- WPF XAML Designer-style Split Editor (`Design | Split | Code`, Horizontal/Vertical toggle, Swap Panes `⇄`) hosting VS's native `IVsCodeWindow` alongside the pure-WPF `AwAuiDesignSurface`.
- Interactive Artboard with zoom (`Fit All` / `25%–400%`), backdrop toggle, draggable resize grips, Design Mode (blue selection adorners, margin/padding guides, Code ↔ Design sync, `F4` Properties Window), Interactive Mode, `[AwAuiPreview]` variants, Live Props, Safe Mode (`Disable Project Code`), and standalone unbuilt single-file preview.
- Dockable `AwAUI Live Preview` ToolWindow (`Ctrl+Alt+P`) with multi-monitor & Pin support.
- Bundled TextMate grammar + `awaui-lsp` (Roslyn C# + CSS4 + Tailwind v4 LSP 3.17) + F5 Debug Hot Reload monitor.
