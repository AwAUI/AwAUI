# AwAUI

[English](README.md)

纯 C# 实现的跨平台自绘 UI 引擎：声明式组件（`.awaui`）+ 标准 CSS + 自研渲染器 + 内建 F12 调试。
目标平台：Windows、macOS、Linux、Android、iOS、HarmonyOS、WebAssembly；运行时：.NET 10–11。

内置 Fluent 标准控件、DataGrid、Shadcn 组件与 Tailwind CSS v4、图表、MVVM、文件路由、本地化、原生媒体、WebView 以及 CLI / IDE 语言服务器，默认项目模板推荐使用 [**AwA.Arc**](https://github.com/AwAUI/AwA.Arc)（`AwAUI.Arc`）组件库。

动手教程：[使用 CSS 构建原生应用：AwAUI 桌面开发入门](docs/css-native-app.zh-CN.md)，从一张专注记录卡学会布局、响应式状态和样式调试。

## 界面预览

以下截图均由 AwAUI 纯 C# 渲染引擎直接渲染（对应仓库内 `samples/ShadcnGallery`、`samples/WorkspaceApp` 与 `samples/ControlCatalog` 示例）：

| Shadcn 组件与图表（`.awaui` + Tailwind CSS v4） | 深色桌面工作台（`WorkspaceApp`） |
|---|---|
| ![AwAUI ShadcnGallery 图表展示](docs/images/showcase-shadcn.png) | ![AwAUI WorkspaceApp 深色仪表盘](docs/images/showcase-workspace-dark.png) |

| Fluent 标准控件与 DataGrid（`ControlCatalog`） |
|---|
| ![AwAUI ControlCatalog DataGrid](docs/images/showcase-controls.png) |

## 快速开始

```sh
dotnet new install AwAUI.Templates
dotnet new awaui-app -n MyApp          # 默认使用推荐组件库 AwA.Arc
# 或：dotnet new awaui-arc -n MyApp    # 独立 AwA.Arc 模板（默认带 Debug DevTools）
cd MyApp
dotnet run
```

默认模板（`awaui-app`、`awaui-arc` 与 `awaui-cross`）均默认采用 [**AwA.Arc**](https://github.com/AwAUI/AwA.Arc)（`AwAUI.Arc`）+ Tailwind CSS v4 作为推荐组件库（也可通过 `--UiStack shadcn` / `fluent` 切换）。最小桌面应用只引用 `AwAUI.Desktop.App`（用 `.awaui` 标记时再加 `AwAUI.Markup`），它带有 Windows、macOS、Linux 三个后端，每次构建只保留目标平台（`-r` 指定的 RID，没有时为构建机 OS）。

组合根只有一行。平台、GPU 渲染（不可用时自动回退软件渲染）、文本引擎和 Fluent 主题都是默认值，只有想改的时候才调用对应的 `Use*` 方法：

```csharp
using AwAUI.Desktop;

return AwAppBuilder.Create().Run<MainPage>(args);   // 任何组件；窗口标题默认取程序集名
```

需要多窗口、托盘或自定义生命周期时改为传 `Application` 子类：`Run<MyApp>(args)`。`--software` 强制软件渲染，由框架解析。默认值、`.awaui` 编译器特性与升级步骤见[入门](docs/getting-started.md)、[AwAUI.Markup 编译器与构建集成](docs/markup.md)及[0.3 → 0.4 迁移指南](docs/migration-0.4.md)。

### 入口包

每个平台都有一个入口包，里面是 AwAUI 运行时、平台后端、默认渲染器（不可用时回退软件渲染）和一个构建器。各构建器共用基类 `AppBuilder<TSelf>`，所以 `UseStyleSheet`、`ConfigureFonts`、`ConfigureHost`、`UseShadcnTheme()`、`UseDevToolsPanel()` 在各端写法相同。

| 包 | 入口 | 默认渲染 |
|---|---|---|
| `AwAUI.Desktop.App` | `AwAppBuilder.Create().Run<MainPage>(args)` | Direct3D 11 / Metal / OpenGL ES（Linux 可选 Vulkan） |
| `AwAUI.Browser.App` | `BrowserAppBuilder.Create().RunAsync<MainPage>(args)` | WebGL2（`?renderer=software` 强制软件渲染） |
| `AwAUI.iOS.App` | `IosAppBuilder.Create().Run<MainPage>(args)` | Metal |
| `AwAUI.Android.App` | `MainActivity : AwAUIActivity`，重写 `CreateMainView` | OpenGL ES 3（`UseVulkanRenderer()` 选用 Vulkan） |
| `AwAUI.HarmonyOS.App` | 导出的初始化函数里调用 `OhosAppBuilder.Create().Init<MainPage>(…)` | OpenGL ES 3 |

见[入门：其他平台](docs/getting-started.md#3-其他平台)。

### 平台服务

组件、窗口、`UIRoot`、`Application` 与 `UIHost` 上都有同一个入口 `Platform`。服务属性永不为 `null`：平台没有实现时 `IsSupported == false`，调用返回 `false`、`null` 或 `Unsupported`，不抛异常。从组件或窗口取得的消息框与文件选择器以该窗口为 owner。

```csharp
// 组件里（Window、Application、UIHost 上有同样的 Platform 属性）
if (await Platform.Dialogs.ConfirmAsync("显示导出的文件？"))
    await Platform.Launcher.RevealAsync(exportPath);
if (Platform.Share.IsSupported)
    await Platform.Share.ShareAsync(new ShareRequest { Text = "报告", Uri = new Uri("https://example.com") });
```

同一个对象还提供剪贴板、通知、消息框、应用目录、托盘、全局快捷键、菜单栏、首选项、安全存储、分享与触觉反馈。各平台支持情况见[平台服务参考](docs/platform-services.md)。

### DevTools

带 DevTools 生成的模板项目（`awaui new … --devtools`，或 `dotnet new` 加 `--IncludeDevTools true`；`awaui-arc`、`awaui-shadcn` 与 `awaui-cross` 默认开启）只在 Debug 构建引用 `AwAUI.DevTools`，Release 构建与 `dotnet publish` 的输出里没有 DevTools 程序集：

```csharp
return AwAppBuilder.Create()
#if DEBUG
    .UseDevToolsPanel()
#endif
    .Run<App>(args);
```

- 桌面：独立的面板窗口。F12 进入元素拾取，`Ctrl+Shift+I`（macOS 为 `Cmd+Option+I`）开关面板，`--devtools` 让面板随窗口一起打开。
- 浏览器与移动端：面板停靠在应用视图里（宽屏横向在右侧，其余在底部），带一个浮动按钮。移动端三指轻触开关面板；浏览器用 `Alt+Shift+D`，或在页面地址加 `?devtools`。
- `UseRemoteDevTools()` 在设备回环地址（端口 9230）上开放检查，电脑经 `adb forward`、`hdc fport` 或 `iproxy` 转发后，用 [`samples/_tools/RemoteDevTools`](samples/_tools/RemoteDevTools) 连接；在非 AOT CoreCLR Debug 构建（如 Android Debug）上还可通过 `awaui dev --remote ws://127.0.0.1:9230/devtools` 热更新 `.awaui` / `.css` / 纯 C# 组件。
- Debug 以外的配置中，所有入口包的诊断开关 `AwAUI.Diagnostics.Enabled` 默认关闭，`UseDevToolsPanel()` 什么也不做；`-p:AwAUIDiagnostics=true` 保留诊断。

### CLI 与 `.awaui` 格式化

安装 `awaui` 命令行工具（`dotnet tool install -g AwAUI.Cli`）即可创建项目、运行热重载、检查诊断，并在 pre-commit 或 CI 中格式化 `.awaui` 文件：

```sh
awaui format                  # 格式化当前目录下的 *.awaui（自动跳过 bin/obj/.git/node_modules）
awaui format --check src/     # 仅检查不改写（有未格式化文件时退出码为 2）
awaui format --indent-size 2  # 自定义缩进空格数（或使用 --use-tabs）
awaui check src/              # 检查 .awaui 编译诊断
```

VS Code、Rider 与 Visual Studio 插件均通过 `awaui-lsp`（`textDocument/formatting`）直接集成同一格式化器。

## 核心模块

| 程序集 | 内容 |
|---|---|
| `AwAUI.Foundation` | 几何、颜色、调度器抽象 |
| `AwAUI.Graphics`、`AwAUI.Imaging`、`AwAUI.Svg` | 录制 API `DrawingContext` / `DisplayList`、`VectorPath`、画刷与 `Bitmap`；纯 C# 图像编解码（PNG / JPEG / GIF / WebP / BMP / ICO 与动图）及 SVG |
| `AwAUI.Render`、`AwAUI.Rhi.*` | 纯 C# 软件渲染器与 GPU 渲染管线（`D3D11` / `Metal` / `Gles` / `Vulkan` / `WebGL`），支持抗锯齿、描边、渐变、裁剪、图层、混合模式与盒阴影 |
| `AwAUI.Css`、`AwAUI.Layout`、`AwAUI.Text`、`AwAUI.Unicode` | 标准 CSS 引擎与动画、Flexbox / Grid 布局、OpenType 文本整形（含 `COLRv1` / `COLRv0` / `sbix` / `CBDT` 彩色字形）与 Unicode 分词/双向排版 |
| `AwAUI.UI`、`AwAUI.Markup`、`AwAUI.Generators`、`AwAUI.Canvas2D` | 声明式组件、`.awaui` 编译期标记与源生成器、`DrawingSurface` 自定义测量/绘制/分块缓存及 Canvas2D API |
| `AwAUI.Platform`、`AwAUI.Hosting`、`AwAUI.Headless` | 平台抽象（窗口、输入、拖放、剪贴板、输入法与统一入口 `PlatformServices`）、跨端构建器基类 `AppBuilder<TSelf>` 及无窗口测试/截图后端 |
| `AwAUI.Win32`、`AwAUI.MacOS`、`AwAUI.X11`、`AwAUI.Wayland`、`AwAUI.Linux.Gtk`、`AwAUI.Browser`、`AwAUI.Android`、`AwAUI.iOS`、`AwAUI.HarmonyOS` | 各端原生平台后端，支持 NativeAOT（其中 macOS 直接驱动 AppKit，无 workload 依赖） |
| `AwAUI.Controls`、`AwAUI.Controls.DataGrid`、`AwAUI.Themes.Fluent`、`AwAUI.Shadcn`、`AwAUI.Tailwind`、`AwAUI.Charts`、`AwAUI.Icons.Lucide`、`AwAUI.Mvvm`、`AwAUI.Router`、`AwAUI.Localization`、`AwAUI.Extensions.Hosting` | Fluent 标准控件、DataGrid、Shadcn 组件与 Tailwind CSS v4、图表、Lucide 图标、MVVM 绑定、文件路由、JSON / PO / XML 本地化与 DI 宿主集成 |
| `AwAUI.Media.*`、`AwAUI.WebView.*` | 原生音视频播放（含渐进式 `IMediaDataSource` 流式播放与 Seek）及内嵌 WebView（`WebView2` / `WKWebView` / `WebKitGTK` 与 `WPE WebKit` / 移动端 / 浏览器） |
| `AwAUI.DevTools`、`AwAUI.Diagnostics`、`AwAUI.Cli`、`AwAUI.LanguageServer` | 内建 F12 DevTools 与远程检查、`awaui` CLI、热重载与 IDE 语言服务器 |

## 构建与测试

需要 .NET SDK 11（见 `global.json`）。

```sh
dotnet build AwAUI.slnx
dotnet test AwAUI.slnx
```

[Buildroot ARM32 冒烟测试](tests/AwAUI.Framebuffer.Smoke/README.md) 使用 NativeAOT 交叉编译 ARMv7 程序，在 62,212 KiB、无交换空间的环境中回放 evdev 触摸并回读 fbdev 像素。

原生 Linux 分层窗口、输入区域、Vulkan 呈现与软件回退的验证步骤见 [Wayland 冒烟测试](tests/AwAUI.Wayland.Smoke/README.md)。

Linux 无障碍（AT-SPI）与托盘（StatusNotifierItem + DBusMenu）的运行时检查在 Docker 中进行，macOS 与 Linux 上都能运行。脚本发布 `tests/AwAUI.Linux.Runtime.Smoke`，构建带 AT-SPI 注册表、Xvfb、无头 sway 与 Orca 的 Ubuntu 镜像，日志写到 `artifacts/linux-runtime/<后端>/`：

```sh
build/linux-runtime/run.sh                      # X11 与 Wayland
build/linux-runtime/run.sh --backends wayland --no-orca
```

`--desktop "kde gnome kde-fedora"` 改为对真实桌面宿主检查托盘与分享（Debian 上的 KDE Plasma 6.3 / GNOME Shell + AppIndicator 扩展与 Fedora 43 上的 Plasma 6.7，搭配 xdg-desktop-portal、Thunderbird、Evolution 及 `--kmail`），可组合 `--probe-backend gtk|gtk3`、`--flatpak` 或 `--snap` 测试 GTK 宿主与沙箱。脚本用真实输入操作面板，日志与截图写到 `artifacts/linux-desktop/<桌面>-<会话>/`。

原生 Wayland 内嵌网页的依赖、配置与验证步骤见 [WPE WebKit 冒烟测试](tests/AwAUI.WebView.Linux.Smoke/README.md)。

黄金图像在 `tests/TestFiles/Golden/`。比对失败时实际输出与差异图写入 `tests/TestFiles/Output/`。GPU 一致性测试把每个场景按目标框架写到 `tests/TestFiles/Output/Gpu/net10` 或 `net11`（Direct3D 11 为 `GpuD3D11/`），因为 net10 与 net11 的测试进程并行运行。
确认新输出正确后，用 `AWAUI_UPDATE_GOLDEN=1 dotnet test` 更新期望图片。

## 发布 NuGet

包通过 **NuGet.org Trusted Publishing**（GitHub OIDC）发布，不保存长期 API key。
一次性配置、包清单与发布步骤见 [.github/PUBLISHING.md](.github/PUBLISHING.md)。

## 运行示例

完整索引与多端说明见 [samples/README.md](samples/README.md)：

- [HelloWorld](samples/HelloWorld)：最小桌面程序与 NativeAOT 单文件发布示例。
- [TodoApp](samples/TodoApp)：`State<T>` / `Computed<T>`、`.awaui` 与纯 C# 组件互操作、F12 内嵌 DevTools。
- [DrawingCanvas](samples/DrawingCanvas)：直接使用 `DrawingContext` / `DisplayList` 的底层 2D 与 GPU 绘制示例。
- [ControlCatalog](samples/ControlCatalog)：Fluent 标准控件、`DataGrid` 与 `AwAUI.Mvvm` 多端总览（Desktop + Browser）。
- [ShadcnGallery](samples/ShadcnGallery)：Shadcn 组件声明式 `.awaui` 同源展示与 Tailwind v4 运行时 Playground（Desktop + Browser）。
- [WorkspaceApp](samples/WorkspaceApp)：产品级参考应用（自定义标题栏、多窗口、三层 CSS、平台服务；Desktop + Browser）。
- [MobileServices](samples/MobileServices)：iOS 与 Android 的平台服务验收页（消息框、分享、剪贴板、触觉反馈、打开链接）。
- [RemoteDevTools](samples/_tools/RemoteDevTools)：桌面连接工具，连到移动端应用的 `UseRemoteDevTools()` 端点并打开完整的 DevTools 面板。

```sh
dotnet run --project samples/HelloWorld                                         # 最小桌面窗口
dotnet run --project samples/ShadcnGallery/ShadcnGallery.Desktop                # Shadcn 总览（默认 GPU；加 -- --software 对比软件渲染）
dotnet run --project samples/_tools/SamplePreview -- --app WorkspaceApp --out preview.png

# NativeAOT 单文件发布（macOS 小堆应用可追加 -p:AwAUILowMemory=true）
dotnet publish samples/HelloWorld -c Release -r osx-arm64 -p:NativeAot=true -p:SizeOptimized=true -o artifacts/hello-aot
```

## 最小用法

```csharp
var dc = new DrawingContext();
dc.DrawBoxShadow(new RoundRect(new Rect(20, 20, 200, 120), 12), new BoxShadow(0, 6, 16, 0, Color.Parse("#00000055")));
dc.FillRoundRect(new RoundRect(new Rect(20, 20, 200, 120), 12), Color.White);
dc.StrokePath(VectorPath.FromEllipse(new Rect(60, 40, 80, 80)), Color.Parse("#4f46e5"), new Stroke(4));
DisplayList list = dc.Finish();

using var backend = new SoftwareRenderBackend();
var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(480, 320), scale: 2);
target.Render(list, new RenderOptions(Color.Parse("#f3f4f6")));
PngCodec.Save(target.Bitmap, "out.png");
```

## 高频自绘

在组件中使用 `AwAUI.UI.DrawingSurface`。回调里的 `DrawingContext` 由框架管理，不要对它调用 `Finish()`、`Reset()` 或 `Dispose()`。例如，一条折线及其标记只需两次批量调用：

```csharp
using System;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.UI;

var stroke = new Stroke(2);
var ink = Color.FromRgb(26, 114, 216);
var surface = new DrawingSurface(ctx =>
{
    var box = ctx.ContentBox;
    ReadOnlySpan<Point> points = [
        new(box.X + 8, box.Y + 48), new(box.X + 64, box.Y + 12),
        new(box.X + 120, box.Y + 32)];
    ctx.DrawingContext.DrawPolyline(points, ink, stroke);
    ctx.DrawingContext.FillCircles(points, 3, ink);
}) { Style = "width: 128px; height: 64px;" };
```

- **整面变化**：用 `Draw` 和 `InvalidatePaint()`。同画刷的矩形用 `FillRects`，同画刷、同半径的圆用 `FillCircles`。单个圆或椭圆可直接用 `FillCircle` 或 `FillEllipse`。
- **只有局部变化**：设置 `DrawTile` 和 `TileSize`（默认 256 逻辑像素），调用 `DrawingSurfaceElement.InvalidatePaint(Rect)`。脏区和块矩形与 `LastContentBox` 同坐标系。移动图元时同时标记旧位置和新位置。缓存复用的是绘制命令，后端仍可能绘制整帧。
- **自己管理命令列表**：需要长期保存时用 `Finish()`。只在能保证上一次读取已结束时，才用 `ResetForFrame(ref slot)` 和 `FinishReusing(ref slot)` 直写同一个帧槽。

参见[完整的散点、柱图和热力图示例](tests/AwAUI.DrawingPerformance/Program.cs)与[帧耗时、P95、FPS 和托管分配对照](tests/AwAUI.DrawingPerformance/README.md)。只测命令录制时使用 [DrawingContextBenchmarks](tests/AwAUI.Performance/DrawingContextBenchmarks.cs)。
