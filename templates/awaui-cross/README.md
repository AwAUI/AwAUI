# AwAUICrossApp

跨平台多端 AwAUI 解决方案：所有界面与状态逻辑位于共享核心库 `src/AwAUICrossApp/`，只包含你选择的目标平台头项目。
<!--#if (UseArc)-->

当前 UI 组件栈为推荐组件库 **AwA.Arc**（`AwAUI.Arc` + `AwAUI.Tailwind` v4）。
<!--#endif-->
<!--#if (UseShadcn)-->

当前 UI 组件栈为 `AwAUI.Shadcn`（New York v4）+ `AwAUI.Tailwind` v4 + `AwAUI.Icons.Lucide`。
<!--#endif-->
<!--#if (UseFluent)-->

当前 UI 组件栈为 `AwAUI.Controls` + Fluent 主题。
<!--#endif-->

## 目录结构

- `src/AwAUICrossApp/` — 跨端共享 UI 核心（`App.cs`、`Pages/MainPage.awaui`）
<!--#if (Desktop)-->
- `src/AwAUICrossApp.Desktop/` — Windows / macOS / Linux 桌面端（GPU 优先 + 自动软件回退）
<!--#endif-->
<!--#if (Browser)-->
- `src/AwAUICrossApp.Browser/` — WebAssembly 浏览器端（WebGL / Software）
<!--#endif-->
<!--#if (Ios)-->
- `src/AwAUICrossApp.iOS/` — iOS / iPadOS 原生端（Metal GPU）
<!--#endif-->
<!--#if (Android)-->
- `src/AwAUICrossApp.Android/` — Android 原生端（OpenGL ES 3.0）
<!--#endif-->
<!--#if (Harmony)-->
- `src/AwAUICrossApp.HarmonyOS/` — HarmonyOS NEXT NativeAOT 共享库（`libAwAUIApp.so`）；ArkTS / NAPI 宿主工程用 `dotnet new awaui-harmony-app` 生成的 `App/`（与 `AwAUI.HarmonyOS` 的 HostShell 相同），消息框、剪贴板、分享等服务经宿主回调表提供
<!--#endif-->
<!--#if (IncludeTests)-->
- `tests/AwAUICrossApp.Tests/` — `AwAUI.Headless` 无头 CI 测试
<!--#endif-->

## 常用命令

```bash
<!--#if (Desktop)-->
# 运行桌面端
dotnet run --project src/AwAUICrossApp.Desktop/AwAUICrossApp.Desktop.csproj
# 桌面端热重载开发与 .awaui 格式化
awaui dev src/AwAUICrossApp.Desktop/AwAUICrossApp.Desktop.csproj
awaui format
# 桌面端 NativeAOT 单文件发布（macOS 小堆应用可追加 -p:AwAUILowMemory=true）
dotnet publish src/AwAUICrossApp.Desktop/AwAUICrossApp.Desktop.csproj -c Release -r osx-arm64 -p:NativeAot=true -p:SizeOptimized=true
<!--#endif-->
<!--#if (Browser)-->
# 运行浏览器 WebAssembly 端（首次需安装 workload：dotnet workload install wasm-tools）
dotnet run --project src/AwAUICrossApp.Browser/AwAUICrossApp.Browser.csproj
<!--#endif-->
<!--#if (Ios)-->
# 构建 iOS 端（macOS + Xcode + ios workload）
<!--#if (HasCustomIosTargetVersion)-->
dotnet build src/AwAUICrossApp.iOS/AwAUICrossApp.iOS.csproj -f __AWAUI_TFM__-ios__AWAUI_CUSTOM_IOS_VER__
<!--#else-->
dotnet build src/AwAUICrossApp.iOS/AwAUICrossApp.iOS.csproj -f __AWAUI_TFM__-ios__AWAUI_DEFAULT_IOS_VER__
<!--#endif-->
<!--#endif-->
<!--#if (Android)-->
# 构建 Android 端（android workload）
dotnet build src/AwAUICrossApp.Android/AwAUICrossApp.Android.csproj -f __AWAUI_TFM__-android
<!--#endif-->
<!--#if (Harmony)-->
# 交叉编译 HarmonyOS NativeAOT（需配置 OHOS_NDK_HOME）
dotnet publish src/AwAUICrossApp.HarmonyOS/Native/AwAUICrossApp.HarmonyOS.csproj -c Release -r linux-musl-arm64
<!--#endif-->
<!--#if (IncludeTests)-->
# 运行无头单元测试
dotnet test tests/AwAUICrossApp.Tests/AwAUICrossApp.Tests.csproj
<!--#endif-->
```
<!--#if (IncludeDevTools)-->

## DevTools（仅 Debug 构建）

各平台头项目只在 Debug 引用 `AwAUI.DevTools`，Release 与发布输出里没有它。

<!--#if (Desktop)-->
- 桌面：F12 拾取元素，`Ctrl+Shift+I`（macOS 为 `Cmd+Option+I`）开关独立的面板窗口。
<!--#endif-->
<!--#if (Browser)-->
- 浏览器：面板停靠在页面画布里，点右下角按钮或按 `Alt+Shift+D` 开关，地址加 `?devtools` 随页面打开。
<!--#endif-->
<!--#if (Ios || Android || Harmony)-->
- 移动端：面板停靠在应用视图里，点右下角按钮或三指同时轻触开关。`UseRemoteDevTools()` 在设备回环地址监听 `ws://127.0.0.1:9230/devtools`，电脑经端口转发后连接：
<!--#endif-->
<!--#if (Ios)-->
  - iOS：模拟器与电脑共用回环地址，直接连接；真机先运行 `iproxy 9230 9230`。
<!--#endif-->
<!--#if (Android)-->
  - Android：`adb forward tcp:9230 tcp:9230`（非 AOT CoreCLR Debug 构建下还可用 `awaui dev src/AwAUICrossApp.Android --remote ws://127.0.0.1:9230/devtools` 开启远程热重载）。
<!--#endif-->
<!--#if (Harmony)-->
  - 鸿蒙：`hdc fport tcp:9230 tcp:9230`；`awaui harmony build` 默认 Release，调试 DevTools 时加 `-c Debug`。
<!--#endif-->
<!--#if (Ios || Android || Harmony)-->
  - 电脑端可以用 AwAUI 仓库中的 `samples/_tools/RemoteDevTools` 连接，自己的工具可调用 `RemoteDevToolsSession.ConnectAsync(...)`。
<!--#endif-->
<!--#endif-->
