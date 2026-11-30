# Getting Started with AwAUI

This guide covers installing AwAUI project templates, choosing platform packages, using the `awaui` CLI, running multi-target apps (Desktop, Browser, Android, iOS), and publishing with NativeAOT.

---

## Prerequisites

- **.NET SDK 11** (or .NET 8–10 depending on your target; the AwAUI repository specifies its SDK in `global.json`).
- **Desktop**: Windows (Win32 + Direct3D 11), macOS (AppKit + Metal, no workload required), or Linux (X11 + OpenGL ES 3 / EGL).
- **Browser (WebAssembly)**: `wasm-tools` workload (`Microsoft.NET.Sdk.WebAssembly`, `net10.0-browser`).
- **Mobile**: `android` / `ios` workloads (`net10.0-android`, `net10.0-ios`).

---

## Project Templates (`AwAUI.Templates`)

Install the `AwAUI.Templates` NuGet package to scaffold new projects with `dotnet new`:

```sh
# From a published NuGet feed:
dotnet new install AwAUI.Templates

# Or pack and install directly from the AwAUI repository:
dotnet pack templates/AwAUI.Templates.csproj -o artifacts/packages
dotnet new install artifacts/packages/AwAUI.Templates.0.1.0.nupkg
```

Available templates:

| Template (`shortName`) | Description |
|---|---|
| `awaui-app` | Desktop application using `AwAUI` + `AwAUI.Markup`, selecting `AwAUI.Win32` / `AwAUI.MacOS` / `AwAUI.X11` by OS, with a `.awaui` entry component. |
| `awaui-browser-app` | WebAssembly browser application using `AwAUI.Browser`, rendering to an HTML `<canvas>`. |

Create a project:

```sh
dotnet new awaui-app -n MyApp
cd MyApp
dotnet run
```

---

## Platform Packages

AwAUI keeps your UI code platform-neutral and wires the platform backend in the host head project.

### Desktop

Reference `AwAUI.Desktop` along with the OS-specific meta-packages (which bundle windowing and GPU backends):

| Package | OS | Windowing + GPU Backend |
|---|---|---|
| `AwAUI.Desktop.Windows` | Windows | `AwAUI.Win32` + Direct3D 11 (`AwAUI.Rhi.D3D11`) |
| `AwAUI.Desktop.macOS` | macOS | `AwAUI.MacOS` (AppKit) + Metal |
| `AwAUI.Desktop.Linux` | Linux | `AwAUI.X11` + OpenGL ES 3 / EGL |

In `Program.cs`, assemble the app with `AwAppBuilder`:

```csharp
using System;
using AwAUI.Desktop;
using AwAUI.Platform;
using AwAUI.Themes.Fluent;
using AwAUI.UI;

bool preferGpu = Array.IndexOf(args, "--software") < 0;

return AwAppBuilder.Create()
    .UsePlatformDetect()
    .UseGpuRenderer(preferGpu)
    .UseDefaultTextEngine()
    .ConfigureHost(host => host.UseFluentTheme())
    .Run<MyApplication>(args);
```

- `UsePlatformDetect()` automatically selects the backend for the current OS without pulling other OS backends into the dependency graph.
- `UseGpuRenderer(true)` uses the native GPU backend (D3D11 / Metal / GLES) and automatically falls back to `SoftwareRenderBackend` if GPU initialization fails or is unavailable.

### Browser (WebAssembly)

Add a `.Browser` head project targeting `net10.0-browser` with `Microsoft.NET.Sdk.WebAssembly` and reference `AwAUI.Browser`. Mount the exact same `Application` class via `SingleViewApplicationLifetime`:

```csharp
public override void OnFrameworkInitializationCompleted()
{
    switch (Lifetime)
    {
        case DesktopApplicationLifetime desktop:
            desktop.MainWindow = new Window(new WindowOptions
            {
                Title = "My App",
                Size = new Size(960, 640),
            })
            {
                Content = new App(),
            };
            break;

        case SingleViewApplicationLifetime singleView:
            singleView.MainView = new App();
            break;
    }
}
```

Publish for the web:

```sh
dotnet publish MyApp.Browser -c Release -o artifacts/wasm
```

Serve `artifacts/wasm/wwwroot` with any static file server. Append `?renderer=webgl` to use the WebGL2 backend.

### Mobile (`AwAUI.Android` & `AwAUI.iOS`)

- **`AwAUI.Android`**: Targets `net10.0-android` (`SupportedOSPlatformVersion` 24), `IsAotCompatible=true`, `IsTrimmable=true`.
- **`AwAUI.iOS`**: Targets `net10.0-ios` (`SupportedOSPlatformVersion` 15.0), `IsAotCompatible=true`, `IsTrimmable=true`.

Both mobile backends implement `AwAUI.Platform` and host your shared `Application` through `SingleViewApplicationLifetime`.

---

## Using the `awaui` CLI

The `awaui` CLI (`src/tools/AwAUI.Cli`) provides project scaffolding, Shadcn component installation, `.awaui` diagnostics, formatting, and build checks.

### Command Reference

| Command | Purpose |
|---|---|
| `awaui new [options] <name>` | Create a new project from a template (defaults to `awaui-app`). |
| `awaui init [options] [dir]` | Initialize `awaui.json`, default stylesheet (`Styles/app.css`), and component output directory (`Components/Ui`). |
| `awaui add [options] [components...]` | Install Shadcn/AwAUI components into your project's component directory. |
| `awaui diff [options] [components...]` | Compare local component files against the registry (exits `1` if differences exist, `0` if clean). |
| `awaui build [options] [project-or-dir]` | Run `.awaui` + CSS checks, then invoke `dotnet build`. |
| `awaui compile [options] <paths...>` | Compile `.awaui` files into generated C# (stdout by default, or `-o <dir>`). |
| `awaui format [--check] <paths...>` | Format `.awaui` files (`--check` exits with code `2` if any file needs formatting). |
| `awaui check <paths...>` | Compile `.awaui` files and report all diagnostics (exits `1` on errors). |

### Common CLI Workflows

**Create a new project without installing `dotnet new` templates globally:**

```sh
awaui new MyApp --templates templates
awaui new MyWebApp --template awaui-browser-app --templates templates
```

Options for `awaui new`:
- `-o, --output <dir>` — Output directory (default: current directory)
- `-t, --template <name>` — Template short name (default: `awaui-app`)
- `--templates <dir>` — Template root directory
- `-f, --force` — Overwrite existing files if target is non-empty

**Initialize configuration and add Shadcn components:**

```sh
awaui init --yes
awaui add --list
awaui add button dialog input
awaui add --all --overwrite
awaui diff button
```

Options for `awaui init`:
- `-d, --dir <dir>` — Target project directory
- `--style <name>` — Theme style (default: `new-york`)
- `--css <path>` — Tailwind CSS entry path (default: `Styles/app.css`)
- `--components <dir>` — Component output directory (default: `Components/Ui`)
- `--registry <source>` — Component registry (`builtin`, local JSON path, or URL)
- `-f, --force` — Overwrite existing `awaui.json` and CSS entry
- `-y, --yes` — Accept defaults non-interactively

**Check and build:**

```sh
awaui build --check-only
awaui build -c Release --no-restore
```

---

## NativeAOT Single-File Publishing

AwAUI is designed from the ground up for NativeAOT without runtime reflection or XAML parsing overhead:

- `.awaui` markup is compiled to C# at build time by `AwAUI.Markup`.
- `AwAppBuilder` keeps `UseDevTools()` in a lazy delegate so diagnostics/protocol assemblies are trimmed out in release builds unless explicitly enabled.

Publish a NativeAOT desktop binary:

```sh
# macOS Apple Silicon
dotnet publish samples/HelloWorld -c Release -r osx-arm64 -p:NativeAot=true -p:SizeOptimized=true -o artifacts/hello-aot

# Windows x64
dotnet publish samples/HelloWorld -c Release -r win-x64 -p:NativeAot=true -p:SizeOptimized=true -o artifacts/hello-aot

# Linux x64
dotnet publish samples/HelloWorld -c Release -r linux-x64 -p:NativeAot=true -p:SizeOptimized=true -o artifacts/hello-aot
```

---

## Next Steps

- Learn how `.awaui` files work in [`.awaui` Component Syntax](awaui-syntax.md).
- Explore styling and themes in [CSS, Layout & Tailwind v4](css-and-tailwind.md).
- Check out [MVVM & Reactive State](mvvm-and-state.md) for managing application state.
