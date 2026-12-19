# AwAUI Samples

本目录展示 AwAUI 的完整使用方式，按「入门阶梯 → 双栈多端组件总览 → 参考应用 → 底层 2D 绘制」组织，所有示例严格遵守单向依赖原则（核心库与单元测试不反向依赖 `samples/`）。

## 示例清单

| 示例 | 定位 | 宿主头 | 运行命令 |
|---|---|---|---|
| [HelloWorld](HelloWorld) | 最小桌面程序：单文件 `.awaui`、`AwAppBuilder`、Fluent 主题、NativeAOT 发布 | Desktop | `dotnet run --project samples/HelloWorld` |
| [TitleBarDemo](TitleBarDemo) | `ExtendClientArea` 最小标题栏与 Win11 手工验收清单，含系统标题栏对照 | Desktop | `dotnet run --project samples/TitleBarDemo` |
| [TodoApp](TodoApp) | 入门进阶：`State<T>` / `Computed<T>`、`@bind`、`@key`、`.awaui.cs`、纯 C# 组件互操作、F12 DevTools | Desktop | `dotnet run --project samples/TodoApp` |
| [PureCSharpTodo](PureCSharpTodo) | **纯 C# 专题**：完全不使用 `.awaui` / XAML，`Component.Build()` + `State<T>` / `Computed<T>` + Context + `Ref` + 标准 CSS + `AwAUI.Controls` 的完整 Todo 应用 | Desktop | `dotnet run --project samples/PureCSharpTodo` |
| [MarkupCookbook](MarkupCookbook) | **Markup 专题实战库**：10 个端到端案例覆盖直绑、`@bind:event`、控制流、具名插槽、泛型模板、`@attributes`、`::deep`、内联 SVG、`_Imports.awaui` 与 MVVM 互操作 | Desktop | `dotnet run --project samples/MarkupCookbook` |
| [DrawingCanvas](DrawingCanvas) | 底层 2D 矢量绘制：直接使用 `DrawingContext` / `DisplayList` 与 Software/GPU 后端 | Desktop | `dotnet run --project samples/DrawingCanvas` |
| [WebViewDemo](WebViewDemo) | 跨平台混合 WebView：自定义 `app://` 协议、`window.awaui` 双向桥、脚本求值与浮层快照冻结（适配 ECharts / Monaco 等 Web 库） | Desktop | `dotnet run --project samples/WebViewDemo` |
| [ControlCatalog](ControlCatalog) | **Stack A（Fluent）**：`AwAUI.Controls` 全家桶、`DataGrid`、`FluentTheme`、`AwAUI.Mvvm`（零 Tailwind/Shadcn） | Desktop + Browser | `dotnet run --project samples/ControlCatalog/ControlCatalog.Desktop` |
| [ShadcnGallery](ShadcnGallery) | **Stack B（Shadcn）**：`AwAUI.Shadcn` 声明式 `.awaui` 同源示例、AI Elements、Tailwind v4 运行时 Playground（零 Fluent） | Desktop + Browser | `dotnet run --project samples/ShadcnGallery/ShadcnGallery.Desktop` |
| [WorkspaceApp](WorkspaceApp) | 产品级参考应用：自定义无边框标题栏、多窗口、平台服务、三层 CSS、完整 CRUD + 校验 + Toast | Desktop + Browser | `dotnet run --project samples/WorkspaceApp/WorkspaceApp.Desktop` |
| [RouterDemo](RouterDemo) | `AwAUI.Router` 文件路由：`Pages/` 目录约定、`_Layout` 布局、动态段 `Users/_Id`、分组标签页 `_Tabs_`、未匹配页 `_NotFound` 与登录保护页；用 `Application` 子类同时支持桌面窗口与单视图生命周期 | Desktop | `dotnet run --project samples/RouterDemo` |
| [MobileBench](MobileBench) | 移动端渲染基准：同一套场景在 iOS / Android / HarmonyOS 上逐帧统计 build / style / layout / paint / raster 耗时与分配，输出 P50 / P95 / P99 | iOS + Android + HarmonyOS | `dotnet build samples/MobileBench/iOS` / `samples/MobileBench/Android`；HarmonyOS 见 `samples/MobileBench/HarmonyOS` |
| [HarmonyShowcase](HarmonyShowcase) | HarmonyOS 专项：ArkTS 子窗口背景材质、ArkWeb 浮层与 AVPlayer 视频槽位，界面由 C# AwAUI 绘制；使用自己的宿主回调结构，不走 `awaui-harmony-app` 模板 | HarmonyOS | 见 `samples/HarmonyShowcase/App`（DevEco / hvigor 构建） |
| [MobileServices](MobileServices) | 移动端平台服务验收页：`Platform.Dialogs` 消息框、分享面板、剪贴板、触觉反馈与打开链接，结果以 `[AWAUI_SERVICES]` 前缀写入日志；入口与 `awaui-ios-app` / `awaui-android-app` 模板相同 | iOS + Android | `dotnet build samples/MobileServices/iOS`（模拟器）/ `dotnet build samples/MobileServices/Android` |

## 常用选项

### 桌面端选项（`*.Desktop` / `HelloWorld` / `TodoApp` / `PureCSharpTodo` / `DrawingCanvas`）

- `--software`：强制使用 CPU 软件渲染后端（默认优先启用平台原生 GPU 后端：macOS Metal / Windows D3D11 / Linux GLES，不可用时自动回退软件渲染）
- `--devtools`：启动时立即打开 DevTools 面板窗口（只对调用了 `UseDevToolsPanel()` 的示例生效，例如 `TodoApp`、`MarkupCookbook` 与各 `*.Desktop`）；运行中按 **F12** 进入元素拾取，`Ctrl+Shift+I`（macOS 为 `Cmd+Option+I`）开关面板
- `--dark` / `--rtl` / `--page <id>`：按指定主题、方向与初始页面启动

### 浏览器端（`*.Browser`）

每个多端示例的 `.Browser` 项目使用 `Microsoft.NET.Sdk.WebAssembly`（`net10.0-browser`），经 `AwAUI.Browser.App` 的 `BrowserAppBuilder` 挂载与桌面相同的 `Application`。默认 WebGL2 渲染，不可用时回退软件渲染：

```sh
dotnet publish samples/ShadcnGallery/ShadcnGallery.Browser -c Release -o artifacts/wasm-shadcn
# 用任意静态服务器托管 artifacts/wasm-shadcn/wwwroot，地址加 ?renderer=software 强制软件渲染
```

`ControlCatalog.Browser` 的 Debug 构建带停靠在画布里的 DevTools 面板：右下角按钮或 `Alt+Shift+D` 开关，地址加 `?devtools` 随页面打开（Release 与发布输出里没有它）。

### 统一无头截图预览（`samples/_tools/SamplePreview`）

无头截图逻辑集中放在 `_tools/SamplePreview`，不污染各示例的 `Program.cs`：

```sh
dotnet run --project samples/_tools/SamplePreview -- --app ShadcnGallery --page buttons --dark --out artifacts/shadcn-dark.png
dotnet run --project samples/_tools/SamplePreview -- --app ControlCatalog --page datagrid --theme light --out artifacts/datagrid.png
dotnet run --project samples/_tools/SamplePreview -- --app WorkspaceApp --page dashboard --out artifacts/workspace.png
```

### 远程 DevTools 连接工具（`samples/_tools/RemoteDevTools`）

移动端应用调用 `UseRemoteDevTools()` 后，在设备回环地址的 9230 端口开放 DevTools 协议。先把端口转发到电脑（Android `adb forward tcp:9230 tcp:9230`，HarmonyOS `hdc fport tcp:9230 tcp:9230`，iOS 真机 `iproxy 9230 9230`，iOS 模拟器不需要），再运行连接工具；它会反复尝试连接，连上后打开完整的面板窗口，断线自动重连：

```sh
dotnet run --project samples/_tools/RemoteDevTools                       # 默认 ws://127.0.0.1:9230/devtools
dotnet run --project samples/_tools/RemoteDevTools -- ws://127.0.0.1:9230/devtools --token <配对令牌>
```

### NativeAOT 单文件发布

```sh
dotnet publish samples/HelloWorld -c Release -r osx-arm64 -p:NativeAot=true -p:SizeOptimized=true -o artifacts/hello-aot
```

## 关于 `samples/Directory.Build.props` 与 `.targets`

仓库内使用 `ProjectReference` 时，MSBuild 不会像 NuGet `PackageReference` 那样自动导入 `buildTransitive/*.props|targets`。
`samples/Directory.Build.props` 与 `samples/Directory.Build.targets` 仅用于在仓库内模拟这一行为，让每个示例 `.csproj` 保持简洁；
外部项目直接引用 `AwAUI`、`AwAUI.Markup` 等 NuGet 包时开箱即用，无需这些文件。
