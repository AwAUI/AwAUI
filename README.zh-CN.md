# AwAUI

[English](README.md)

纯 C# 实现的跨平台自绘 UI 引擎：声明式组件（`.awaui`）+ 标准 CSS + 自研渲染器 + 内建 F12 调试。
目标平台：Windows、macOS、Linux、Android、iOS、WebAssembly；运行时：.NET 10–11。

组件库正在推进首批标准控件和 Shadcn 组件。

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
dotnet new awaui-app -n MyApp
cd MyApp
dotnet run
```

桌面应用只引用一个包 `AwAUI.Desktop.App`（用 `.awaui` 标记时再加 `AwAUI.Markup`）。它带有 Windows、macOS、Linux 三个后端，每次构建只保留目标平台（`-r` 指定的 RID，没有时为构建机 OS）。

其他平台也一样：`AwAUI.Browser.App`（`BrowserAppBuilder`）、`AwAUI.iOS.App`（`IosAppBuilder`）、`AwAUI.Android.App`（`AwAUIActivity`）、`AwAUI.HarmonyOS.App`（`OhosAppBuilder`）各自带上运行时、平台后端和默认渲染器，见[入门](docs/getting-started.md#3-其他平台)。

组合根只有一行。平台、GPU 渲染（不可用时自动回退软件渲染）、文本引擎和 Fluent 主题都是默认值，只有想改的时候才调用对应的 `Use*` 方法：

```csharp
using AwAUI.Desktop;

return AwAppBuilder.Create().Run<MainPage>(args);   // 任何组件；窗口标题默认取程序集名
```

需要多窗口、托盘或自定义生命周期时改为传 `Application` 子类：`Run<MyApp>(args)`。

`--software` 强制软件渲染，`--devtools` 启动时打开 DevTools 面板，两者都由框架解析。默认值和覆盖方式见[入门](docs/getting-started.md)；文件选择器、剪贴板、打开链接、通知等见[平台服务参考](docs/platform-services.md)。

## 已经可以用的部分

| 程序集 | 内容 |
|---|---|
| `AwAUI.Foundation` | 几何、颜色、调度器抽象 |
| `AwAUI.Graphics` | 录制 API `DrawingContext`、DisplayList 格式、`VectorPath`、画刷、`Bitmap`、渲染后端抽象 |
| `AwAUI.UI` | 声明式组件、布局与绘制管线，支持 `DrawingSurface` 自定义测量、绘制和分块缓存 |
| `AwAUI.Render` | 纯 C# 软件渲染器与 GPU 渲染管线（抗锯齿、描边、渐变、裁剪、图层、混合模式、盒阴影） |
| `AwAUI.Imaging` | PNG 编解码 |
| `AwAUI.Platform` | 平台抽象（窗口、输入） |
| `AwAUI.Headless` | 无窗口平台（测试、截图） |
| `AwAUI.MacOS` | macOS 窗口（直接驱动 AppKit，无 workload 依赖，支持 NativeAOT） |

## 构建与测试

需要 .NET SDK 11（见 `global.json`）。

```sh
dotnet build AwAUI.slnx
dotnet test AwAUI.slnx
```

原生 Linux 分层窗口、输入区域、Vulkan 呈现与软件回退的验证步骤见 [Wayland 冒烟测试](tests/AwAUI.Wayland.Smoke/README.md)。

原生 Wayland 内嵌网页的依赖、配置与验证步骤见 [WPE WebKit 冒烟测试](tests/AwAUI.WebView.Linux.Smoke/README.md)。

黄金图像在 `tests/TestFiles/Golden/`。比对失败时实际输出与差异图写入 `tests/TestFiles/Output/`；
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

```sh
dotnet run --project samples/HelloWorld                                         # 最小桌面窗口
dotnet run --project samples/ShadcnGallery/ShadcnGallery.Desktop                # Shadcn 总览（默认 GPU；加 -- --software 对比软件渲染）
dotnet run --project samples/_tools/SamplePreview -- --app WorkspaceApp --out preview.png

# NativeAOT 单文件发布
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
