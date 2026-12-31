# AwAUI 项目模板

`dotnet new` 与 `awaui new` 共用同一份 `templates/` 模板目录，全部采用最新最佳实践（各平台入口包与一行组合根、GPU 优先渲染、`Application` 跨端生命周期、`[State]` / `[Computed]`、零重建快路径与可选多端头项目），并默认使用推荐组件库 **AwA.Arc**（`AwAUI.Arc`）。

模板不写死包版本：
- AwAUI 框架包使用占位符 `__AWAUI_VERSION__`（`dotnet pack` 模板包时替换为 `$(Version)`，`awaui new` 替换为 CLI 自身版本）；
- 推荐组件库 AwA.Arc（`AwAUI.Arc`）使用占位符 `__AWAUI_ARC_VERSION__`（统一取仓库根目录 `Directory.Build.props` 中的 `$(AwAUIArcVersion)`）；
- NetWasm 工具链 SDK 使用占位符 `__AWAUI_NETWASM_SDK_VERSION__`（统一取根目录 `Directory.Build.props` 中的 `$(NetWasmSdkVersion)`）。

## 模板一览

### 推荐起步与跨平台模板（默认使用 AwA.Arc）

| shortName | 别名 | 适用场景 |
|---|---|---|
| **`awaui-app`** | — | **默认桌面应用**（Windows / macOS / Linux，`AwAUI.Desktop.App`）：默认使用推荐组件库 **`arc`（AwA.Arc）**，可按 `--ui` / `--UiStack` 切换 `shadcn` / `fluent` + `.awaui` + GPU 渲染 + 可选 F12 DevTools |
| **`awaui-arc`** | `awaui-arc-app` | **推荐独立桌面应用（AwA.Arc）**：开箱即用的 `AwAUI.Arc`（OKLCH 色彩系统、强调色预设、弹簧动效、内置 `ArcIcons`）+ `AwAUI.Tailwind` v4 + 默认开启 Debug F12 DevTools |
| **`awaui-cross`** | `awaui-multi`, `awaui-cross-platform` | **多端跨平台解决方案**：单一共享核心库 + 按需自由勾选目标端（Desktop / Browser / iOS / Android / HarmonyOS）+ 默认 **`arc`（AwA.Arc）** 组件栈（可选 `shadcn` / `fluent`）+ 统一 `.NET` 版本（`net10.0` / `net11.0`）与 iOS 平台版本 + 可选 MVVM 与 Headless 测试 |

### 专题与组件库模板

| shortName | 别名 | 适用场景 |
|---|---|---|
| `awaui-shadcn` | `awaui-shadcn-app` | Shadcn 桌面应用：`AwAUI.Shadcn`（New York v4）+ `AwAUI.Tailwind` v4 + `AwAUI.Icons.Lucide` + `awaui.json` + F12 DevTools |
| `awaui-mvvm` | `awaui-mvvm-app` | 企业桌面 MVVM 应用：Fluent 主题 + 强类型无泄漏 `ObservableStateAdapter.For` + 虚拟化 `ItemsRepeater` |
| `awaui-csharp` | `awaui-code-app` | 纯 C# 代码优先应用（`AwAUIUseMarkup=false`）：`Text.BindFormatted` + `BindVisual` 零重建示例 |
| `awaui-lib` | `awaui-component-lib` | 可复用跨端组件库（`net10.0;net11.0` + `IsAotCompatible` + `<style scoped>`） |

### 单平台最小模板

| shortName | 别名 | 适用场景 |
|---|---|---|
| `awaui-browser-app` | — | WebAssembly 浏览器应用（Mono WASM：`net10.0-browser` / `net11.0-browser` + `AwAUI.Browser.App`） |
| `awaui-netwasm-app` | `awaui-netwasm` | NetWasm 独立 AOT 浏览器应用（`net10.0-netwasm` + `AwAUI.Browser.App`，不含 Mono 运行时与 `dotnet.js`，无需 `wasm-tools` 工作负载） |
| `awaui-ios-app` | `awaui-ios` | iOS / iPadOS 原生应用（`net10.0-ios26.0` / `net11.0-ios27.2`，可自定义 `IosTargetVersion` + `AwAUI.iOS.App`：`IosAppBuilder`、Metal GPU） |
| `awaui-android-app` | `awaui-android` | Android 原生应用（`net10.0-android` / `net11.0-android` + `AwAUI.Android.App`：`AwAUIActivity`、OpenGL ES） |
| `awaui-harmony-app` | `awaui-harmony` | HarmonyOS NEXT 原生应用（NativeAOT `.so` + `AwAUI.HarmonyOS.App`：`OhosAppBuilder` + ArkTS `XComponent` 宿主壳，经 `OhosHostCallbacks` 提供消息框、剪贴板、分享等宿主服务） |

### 项模板（Item Templates / IDE 添加新项）

安装 `AwAUI.Templates` 后，除 `dotnet new` 命令行外，Visual Studio / JetBrains Rider 的“添加新项”也会自动识别以下项模板（Visual Studio 插件 VSIX 亦内置对应 `.vstemplate`）：

| shortName | 别名 | 说明 |
|---|---|---|
| `awaui-component` | `awaui-control` | `.awaui` 自定义组件 / 控件（含 `<style>` 作用域样式与强类型属性） |
| `awaui-page` | — | `.awaui` 页面模板（含 `[State]` 响应式状态、布局骨架与作用域样式） |
| `awaui-cscomponent` | `awaui-cs-component` | 纯 C# `Component` 组件（继承 `Component`、重写 `Build()`，并内置 `[AwAuiPreview]` 支持 IDE 实时预览） |

```bash
dotnet new awaui-component -n StatusBadge
dotnet new awaui-page -n SettingsPage
dotnet new awaui-cscomponent -n MetricCard --namespace MyApp.Components
```

## DevTools 只进 Debug 构建

`awaui-app`、`awaui-browser-app`、`awaui-ios-app`、`awaui-android-app`、`awaui-harmony-app` 用 `--devtools`（`awaui new`）或 `--IncludeDevTools true`（`dotnet new`）加入 DevTools，`awaui-arc`、`awaui-shadcn` 与 `awaui-cross` 默认加入（`--no-devtools` 或 `--IncludeDevTools false` 去掉）。生成的项目只在 Debug 引用 `AwAUI.DevTools`，入口用 `#if DEBUG` 包住 `UseDevToolsPanel()`，Release 构建与 `dotnet publish` 输出里没有 DevTools 程序集：

- 桌面：独立的面板窗口，F12 进入元素拾取，`Ctrl+Shift+I`（macOS 为 `Cmd+Option+I`）开关面板。
- 浏览器：面板停靠在页面画布里，右下角按钮或 `Alt+Shift+D` 开关，地址加 `?devtools` 随页面打开。
- iOS / Android / HarmonyOS：面板停靠在应用视图里，右下角按钮或三指轻触开关；入口同时调用 `UseRemoteDevTools()`，电脑经端口转发后可用仓库中的 `samples/_tools/RemoteDevTools` 连接 `ws://127.0.0.1:9230/devtools`。在非 AOT CoreCLR Debug 构建（如 Android Debug）上，还可通过 `awaui dev . --remote ws://127.0.0.1:9230/devtools`（或 VS Code 的 `Connect Remote Hot Reload` 命令）直接热更新 `.awaui` / `.css` / 纯 C# 组件。`awaui harmony build` 默认 Release，调试 DevTools 时加 `-c Debug`。

## NativeAOT 发布与 `.awaui` 格式化

桌面模板已通过 `Directory.Build.props` 将项目级 `-p:NativeAot=true` 安全映射到 `PublishAot=true`（避免污染 `netstandard2.0` 源生成器或跨端非桌面头项目）：

```bash
# 单文件 NativeAOT 发布（可按需追加 -p:SizeOptimized=true；macOS 小堆应用可追加 -p:AwAUILowMemory=true）
dotnet publish -c Release -r osx-arm64 -p:NativeAot=true -p:SizeOptimized=true

# 格式化或检查项目中的 .awaui 文件
awaui format
awaui format --check
```

## 自由选择目标平台的跨端用法

只生成你真正要发布的端，不强制全端打包（默认使用推荐组件库 **AwA.Arc**）：

```bash
# 使用 awaui CLI（--platforms 自由组合：desktop, browser, netwasm, ios, android, harmony 或 all）
awaui new -i                                                             # 启动交互式项目创建向导
awaui new MyWebApp -t awaui-netwasm-app                                  # 独立 NetWasm 浏览器应用（net10.0-netwasm）
awaui new MyProduct -t awaui-cross --platforms desktop,netwasm           # 桌面 + NetWasm 跨端方案
awaui new MyProduct -t awaui-cross --platforms desktop,browser
awaui new MyMobileSuite -t awaui-cross --platforms desktop,ios,android --mvvm --bundle-id com.acme.suite
awaui new MyShadcnSuite -t awaui-cross --platforms desktop,browser --ui shadcn
awaui new MyAllInOne -t awaui-cross --platforms all --ui fluent --framework net11.0
awaui new --list

# 或安装 dotnet new 模板包后使用完全一致的参数
dotnet pack templates/AwAUI.Templates.csproj -o artifacts/packages
dotnet new install artifacts/packages/AwAUI.Templates.<版本>.nupkg
dotnet new awaui-cross -n MyProduct --Desktop true --Browser true --Ios false --Android false --Harmony false
dotnet new awaui-cross -n MyShadcnApp --Desktop true --Browser true --UiStack shadcn --Framework net11.0
dotnet new awaui-cross -n MyMobileSuite --Desktop true --Browser false --Ios true --Android true --IncludeMvvm true --BundleId com.acme.suite
```

## 其他模板常用命令

```bash
awaui new MyApp                                          # 默认桌面应用（推荐组件库 AwA.Arc）
awaui new MyArcApp -t awaui-arc                          # 独立 AwA.Arc + Tailwind v4（默认含 Debug DevTools）
awaui new MyFluentApp --ui fluent                        # 桌面应用（Fluent 主题）
awaui new MySaas -t awaui-shadcn                         # Shadcn + Tailwind v4
awaui new MyEnterprise -t awaui-mvvm                     # Fluent + MVVM + 虚拟化列表
awaui new MyPureCode -t awaui-csharp                     # 100% 纯 C# 无 .awaui
awaui new MySharedUi -t awaui-lib                        # 跨端可复用组件库
awaui mobile new MyMobileApp --platform all --bundle-id com.example.mymobileapp
awaui harmony new MyHarmonyApp --bundle-id com.example.myharmonyapp --icu invariant
```
