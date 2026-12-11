# AwAUI for Visual Studio (VS 2022 / VS 2026)

Official Visual Studio extension for **AwAUI (`.awaui`)** single-file components, modeled after Visual Studio's native **WPF XAML Designer**.

## Features

- **WPF-Style Split Designer (`Design | Split | Code`)**: Double-click any `.awaui` file to open Visual Studio's native code editor side-by-side (or top/bottom, swappable `⇄`) with the pure-WPF AwAUI Live Design Surface.
- **Interactive Artboard & Adorner Layer**:
  - Zoom (`Fit All`, `25%–400%`, `Ctrl + MouseWheel`), artboard backdrop (`Checker / Light / Dark`), and draggable edge/corner resize grips.
  - **Design Mode**: Click any element to see blue selection borders, margin/padding box-model guides, bidirectional Code ↔ Design sync, and live editing inside Visual Studio's native **Properties Window (`F4`)**.
  - **Interactive Mode**: Forward live mouse, wheel, keyboard, and IME input directly to the running AwAUI component.
  - **Safe Mode (`Disable Project Code`)** & **Standalone Unbuilt Single-File Preview**: Preview new `.awaui` files even before building, or strip crashing `@code` blocks safely.
- **Dockable Preview ToolWindow (`Ctrl+Alt+P`)**: Drag preview onto a second monitor and **Pin** a parent page while editing child components or CSS.
- **Roslyn C# + CSS4 + Tailwind v4 LSP 3.17**: Zero-latency TextMate highlighting + full bundled `awaui-lsp` IntelliSense, diagnostics, hover, go-to-definition, rename, and formatting.
- **F5 Debug Hot Reload**: Channel 1 instant CSS hot-swap (~10ms) and Channel 2 collectible-ALC `.awaui` component hot-swap (~70ms) with state preservation, coexisting safely alongside Visual Studio's built-in .NET Hot Reload (EnC).

## Building on Windows

1. Publish the shared `.NET 11` server bundle into `tooling/vs-awaui/server/`:
   ```powershell
   dotnet publish src/tools/AwAUI.LanguageServer/AwAUI.LanguageServer.csproj -c Release -f net11.0 --no-self-contained -p:UseAppHost=false -p:SatelliteResourceLanguages=en -p:DebugType=none -o tooling/vs-awaui/server
   dotnet publish src/tools/AwAUI.PreviewWorker/AwAUI.PreviewWorker.csproj -c Release -f net11.0 --no-self-contained -p:UseAppHost=false -p:SatelliteResourceLanguages=en -p:DebugType=none -o tooling/vs-awaui/server
   dotnet publish src/tools/AwAUI.HotReload.Agent/AwAUI.HotReload.Agent.csproj -c Release -f net11.0 --no-self-contained -p:DebugType=none -o tooling/vs-awaui/server
   ```
2. Build the `.vsix` using Visual Studio MSBuild:
   ```powershell
   msbuild tooling/vs-awaui/AwAUI.VisualStudio.csproj /t:Restore,Build /p:Configuration=Release
   ```
