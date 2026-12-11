# Changelog

All notable changes to **AwAUI for Visual Studio** (`AwAUI.VisualStudio`) will be documented in this file.

## [0.2.4] - 2026-12-11

### Added & Fixed
- **Full-height side-by-side Split Preview**: Docked `AwAuiRightPreviewMargin` into `PredefinedMarginNames.Right` (full height next to the scrollbar), auto-switches inline editor to `Code Only` on `Pop Out Window`, and defaults to `Fit All` auto-refit zoom.
- **Universal Native Theme Highlighting (`awaui.tmLanguage.tmTheme`)**: Maps all AwAUI tags, C#, CSS4 (`<style>` & inline `style="..."`), and Tailwind scopes to core Visual Studio theme classification types so syntax highlighting works vibrantly even without Web/ASP.NET workloads installed.
- **Single-Process Split-Brain Fix & Self-Healing**: Extended LSP cold-start attach window to 8s, tears down any fallback daemon on native LSP attach with automatic session re-mount (`RpcChannelReattached`), and suppresses startup `SelectionChanged` race conditions so interactive `<Button>` clicks work reliably on first launch.
- **Visual Studio Marketplace Publishing**: Added `publishManifest.json` (`publisher: awaui`) and CI automated publishing via `VsixPublisher.exe`.

## [0.2.3] - 2026-12-11

### Fixed & Improved
- **Single-process `awaui-lsp` lifecycle**: Cleanly shuts down any fallback daemon when VS's native LSP channel attaches, prevents server-side RPC errors from spawning duplicate processes, cleans up half-initialized fallback processes, sets `WorkingDirectory` to the solution root, and disposes the LSP child process cleanly.
- **Interactive & Design Mode reliability**: Mapped WPF keys to DOM key names with `PreviewKeyUp` forwarding and navigation key handling, guarded UI-thread marshaling in `ReloadAsync`, preserved active variant selection across frames, preserved focus in the Live Props panel, added immediate `inspect` on Design Mode clicks without prior hover, added per-command queue timeouts, and rendered accurate CSS box-model margin/padding bands.
- **Native Editor Margin & ToolWindow parity**: Added `F4` Properties Window selection tracking in the inline Split Preview margin, fixed path-normalized source navigation, wired live-as-you-type buffer sync into the pop-out/pinned Preview ToolWindow, and added on-demand package loading for standalone `.awaui` files.
- **F5 Debug Hot Reload & Options**: Detected active debug sessions on late package load, forwarded unsaved buffer text on `Ctrl+Alt+R`, stopped the hot reload hub when debugging ends, scoped the editor context menu command strictly to `.awaui` files, applied custom LSP path changes immediately without restarting VS, and bundled the extension icon (`icon.png`).

## [0.2.0] - 2026-12-11

### Added
- Initial Visual Studio 2022 (17.8+) / 2026 (`amd64` + `arm64`) VSIX release.
- Native Visual Studio Core Text Editor integration with top `Code Only | Split Preview | Pop Out Window` mode bar and side-by-side resizable `AwAuiDesignSurface` preview margin.
- Interactive Artboard with zoom (`Fit All` / `25%–400%`), backdrop toggle, draggable resize grips, Design Mode (blue selection adorners, margin/padding guides, Code ↔ Design sync, `F4` Properties Window), Interactive Mode, `[AwAuiPreview]` variants, Live Props, Safe Mode (`Disable Project Code`), and standalone unbuilt single-file preview.
- Dockable `AwAUI Live Preview` ToolWindow (`Ctrl+Alt+P`) with multi-monitor & Pin support.
- Bundled TextMate grammar + `awaui-lsp` (Roslyn C# + CSS4 + Tailwind v4 LSP 3.17) + F5 Debug Hot Reload monitor.
