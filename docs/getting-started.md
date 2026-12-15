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
dotnet new install artifacts/packages/AwAUI.Templates.<version>.nupkg
```

Available templates:

| Template (`shortName`) | Description |
|---|---|
| `awaui-app` | Desktop application using `AwAUI` + `AwAUI.Markup` + the OS-specific `AwAUI.Desktop.*` platform package, with a `.awaui` entry component. |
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

`AwAUI.Desktop` is platform-neutral. Desktop applications must reference at least one OS-specific meta-package; each meta-package depends on `AwAUI.Desktop` and bundles the matching windowing and GPU backends:

| Package | OS | Windowing + GPU Backend |
|---|---|---|
| `AwAUI.Desktop.Windows` | Windows | `AwAUI.Win32` + Direct3D 11 (`AwAUI.Rhi.D3D11`) |
| `AwAUI.Desktop.macOS` | macOS | `AwAUI.MacOS` (AppKit) + Metal |
| `AwAUI.Desktop.Linux` | Linux | `AwAUI.X11` + OpenGL ES 3 / EGL |

> **Important:** use AwAUI **0.1.3 or later** and reference these packages with NuGet `PackageReference`. The platform packages use `buildTransitive` assets to inject a small startup registration hook into the application assembly. A plain project reference to the meta-package project does not automatically import those NuGet build assets.

The simplest cross-platform desktop head can reference all three packages. Their startup hooks are guarded by the operating system, so only the backend for the current OS registers itself:

```xml
<PropertyGroup>
  <AwAUIVersion>0.1.3</AwAUIVersion>
</PropertyGroup>

<ItemGroup>
  <PackageReference Include="AwAUI" Version="$(AwAUIVersion)" />
  <PackageReference Include="AwAUI.Desktop.Windows" Version="$(AwAUIVersion)" />
  <PackageReference Include="AwAUI.Desktop.macOS" Version="$(AwAUIVersion)" />
  <PackageReference Include="AwAUI.Desktop.Linux" Version="$(AwAUIVersion)" />
</ItemGroup>
```

To keep the smallest dependency graph, reference exactly one package for the target runtime. The helper below selects by `RuntimeIdentifier` when publishing (for example `-r win-x64`) and falls back to the build machine OS for normal `dotnet run` builds:

```xml
<PropertyGroup>
  <AwAUIVersion>0.1.3</AwAUIVersion>
  <AwAUIDesktopRuntime Condition="'$(RuntimeIdentifier)' != ''">$(RuntimeIdentifier)</AwAUIDesktopRuntime>
  <AwAUIDesktopRuntime Condition="'$(AwAUIDesktopRuntime)' == '' and $([MSBuild]::IsOSPlatform('Windows'))">win</AwAUIDesktopRuntime>
  <AwAUIDesktopRuntime Condition="'$(AwAUIDesktopRuntime)' == '' and $([MSBuild]::IsOSPlatform('OSX'))">osx</AwAUIDesktopRuntime>
  <AwAUIDesktopRuntime Condition="'$(AwAUIDesktopRuntime)' == '' and $([MSBuild]::IsOSPlatform('Linux'))">linux</AwAUIDesktopRuntime>
</PropertyGroup>

<ItemGroup>
  <PackageReference Include="AwAUI" Version="$(AwAUIVersion)" />
  <PackageReference Include="AwAUI.Desktop.Windows" Version="$(AwAUIVersion)"
                    Condition="$([System.String]::Copy('$(AwAUIDesktopRuntime)').StartsWith('win'))" />
  <PackageReference Include="AwAUI.Desktop.macOS" Version="$(AwAUIVersion)"
                    Condition="$([System.String]::Copy('$(AwAUIDesktopRuntime)').StartsWith('osx'))" />
  <PackageReference Include="AwAUI.Desktop.Linux" Version="$(AwAUIVersion)"
                    Condition="$([System.String]::Copy('$(AwAUIDesktopRuntime)').StartsWith('linux'))" />
</ItemGroup>
```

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

- `UsePlatformDetect()` uses the backend registered by the platform package for the current OS. Registration is a direct static call rather than reflection, so it remains trimming- and NativeAOT-friendly.
- `UseGpuRenderer(true)` uses the native GPU backend (D3D11 / Metal / GLES) and automatically falls back to `SoftwareRenderBackend` if GPU initialization fails or is unavailable.
- For a custom or test platform, skip the meta-package and pass an explicit backend with `.UsePlatform(...)`.

#### Opt in to LCD text on Windows

Windows software-rendered windows can opt in to experimental LCD subpixel text antialiasing. Set `TextAntialiasing = TextAntialiasingMode.Auto` in the `WindowOptions` passed to your `Window`, and use `.UseSoftwareRenderer()` on the app builder. The default is `TextAntialiasingMode.Grayscale`.

```csharp
lifetime.MainWindow = new Window(new WindowOptions
{
    TextAntialiasing = TextAntialiasingMode.Auto,
}) { Content = new App() };
```

`Auto` honors the Windows font smoothing setting. It falls back to grayscale when the output or pixel geometry is unsuitable, for example on transparent or system-backdrop windows, rotated displays, or windows spanning monitors. Offscreen rendering and D3D11 are unchanged. This option does not change font metrics or layout, and it does not promise pixel-for-pixel equivalence with ClearType.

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
| `awaui package [options] [project-or-dir]` | `dotnet publish`, then lay out a macOS `.app`, Linux AppDir or Windows app folder + `.manifest` + Inno Setup `.iss`. |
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

**Package a desktop app for distribution:**

```sh
awaui package --target macos --icon App.icns --url-scheme myapp --file-ext mydoc --sign "Developer ID Application: …" --dmg
awaui package --target linux -r linux-x64 --icon icon.png --appimage
awaui package --target windows -r win-x64 --icon App.ico --installer
```

`awaui package` publishes into `obj/awaui-package/…` and writes the package to `bin/<config>/package/<rid>` (override with `-o`).
App metadata defaults to the project's `AssemblyName`, `Version`, `ApplicationTitle`/`Product` and `ApplicationId`
(falling back to `com.example.<assemblyname>`); override with `--app-id`, `--name`, `--version`.
`--url-scheme` and `--file-ext <ext>[=<mime>]` register URL protocols and file associations on every platform
(Info.plist `CFBundleURLTypes`/`CFBundleDocumentTypes`, `.desktop` `MimeType=` + shared-mime-info, HKCU registry entries in the `.iss`).
`codesign`, `hdiutil`, `appimagetool` and `iscc` are only run when their flag is given and the tool is on `PATH`; otherwise the command to run is printed.
Run `awaui package --help` for all options.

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
