# AwAUI

纯 C# 实现的跨平台自绘 UI 引擎：声明式组件（`.awaui`）+ 标准 CSS + 自研渲染器 + 内建 F12 调试。
目标平台：Windows、macOS、Linux、Android、iOS、WebAssembly；运行时：.NET Framework 4.7.2+、.NET 8–11。

组件库正在推进首批标准控件和 Shadcn 组件。

## 已经可以用的部分

| 程序集 | 内容 |
|---|---|
| `AwAUI.Foundation` | 几何、颜色、调度器抽象 |
| `AwAUI.Graphics` | 录制 API `DrawingContext`、DisplayList 格式、`VectorPath`、画刷、`Bitmap`、渲染后端抽象 |
| `AwAUI.Render` | 纯 C# 软件渲染器（解析式抗锯齿、描边、渐变、裁剪、图层、混合模式、盒阴影） |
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

黄金图像在 `tests/TestFiles/Golden/`。比对失败时实际输出与差异图写入 `tests/TestFiles/Output/`；
确认新输出正确后，用 `AWAUI_UPDATE_GOLDEN=1 dotnet test` 更新期望图片。

在 macOS 上编译 .NET Framework 测试目标（只编译，运行需要 Windows）：

```sh
dotnet build AwAUI.slnx -p:IncludeNetFx=true
```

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
dotnet run --project samples/ShadcnGallery/ShadcnGallery.Desktop -- --gpu       # GPU 加速运行 Shadcn 总览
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
