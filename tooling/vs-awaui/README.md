# AwAUI for Visual Studio (VS 2022 / VS 2026)

Official Visual Studio extension for **AwAUI (`.awaui`)** single-file components, integrating directly with Visual Studio's native Core Text Editor and WPF tooling.

## Features

- **Native Editor + Side-by-Side Split Live Preview (`Code Only | Split Preview | Pop Out Window`)**: Double-click any `.awaui` file to edit in Visual Studio's 100% native Core Text Editor (full IME, IntelliSense, Copilot, breakpoints, undo/redo) with a resizable live preview margin docked on the right, or toggle instantly to pure `Code Only` mode.
- **Interactive Artboard & Adorner Layer**:
  - Zoom (`Fit All`, `25%–400%`, `Ctrl + MouseWheel`), artboard backdrop (`Checker / Light / Dark`), draggable edge/corner resize grips, and Dark / High Contrast / RTL / DPR toggles.
  - **Design Mode**: Click any element to inspect blue selection borders, CSS box-model margin/padding bands, bidirectional Code ↔ Design sync, and live editing inside Visual Studio's native **Properties Window (`F4`)**.
  - **Interactive Mode**: Forward live mouse, wheel, keyboard, and IME input directly to the running AwAUI component.
  - **Live-as-you-type Updates**: Stream unsaved `.awaui` and `.css` buffer edits (150ms debounce, preserving `State<T>`) to both the inline Split Preview and the dockable ToolWindow.
  - **Safe Mode (`Disable Project Code`)** & **Standalone Unbuilt Single-File Preview**: Preview new `.awaui` files even before building, or render markup safely if `@code` throws.
- **Dockable Preview ToolWindow (`Ctrl+Alt+P`)**: Pop out or dock the preview on a second monitor and **Pin** a parent page while editing child components or CSS with live updates.
- **Roslyn C# + CSS4 + Tailwind v4 LSP 3.17**: Zero-latency TextMate highlighting + full bundled `awaui-lsp` IntelliSense, diagnostics, hover, go-to-definition, rename, and formatting.
- **F5 Debug Hot Reload (`Ctrl+Alt+R`)**: Channel 1 instant CSS hot-swap (~10ms) and Channel 2 collectible-ALC `.awaui` component hot-swap (~70ms) with state preservation, supporting both save-on-F5 and manual unsaved-buffer apply while coexisting safely with Visual Studio's built-in .NET Hot Reload (EnC).

## Options

Configure defaults under **Tools → Options → AwAUI → General**:
- **Custom `awaui-lsp` Path** (applies immediately without restarting VS)
- **Default Editor Layout** (`SplitPreview` or `CodeOnly`)
- **Live Update While Typing**
- **Sync Code Caret & Design Selection**
- **Auto Hot Reload on Save During F5 Debug**

## Building on Windows

1. Publish the shared `.NET 11` server bundle into `tooling/vs-awaui/server/`:
   ```powershell
   dotnet publish src/tools/AwAUI.LanguageServer/AwAUI.LanguageServer.csproj -c Release -f net11.0 --no-self-contained -p:UseAppHost=false -p:SatelliteResourceLanguages=en -p:DebugType=none -o tooling/vs-awaui/server
   dotnet publish src/tools/AwAUI.PreviewWorker/AwAUI.PreviewWorker.csproj -c Release -f net11.0 --no-self-contained -p:UseAppHost=false -p:SatelliteResourceLanguages=en -p:DebugType=none -o tooling/vs-awaui/server
   dotnet publish src/tools/AwAUI.HotReload.Agent/AwAUI.HotReload.Agent.csproj -c Release -f net11.0 --no-self-contained -p:DebugType=none -o tooling/vs-awaui/server
   ```
2. Build the `.vsix` using Visual Studio MSBuild:
   ```powershell
   msbuild tooling/vs-awaui/AwAUI.VisualStudio.csproj /t:Restore /v:minimal
   msbuild tooling/vs-awaui/AwAUI.VisualStudio.csproj /t:Build /p:Configuration=Release /p:DeployExtension=false
   ```
