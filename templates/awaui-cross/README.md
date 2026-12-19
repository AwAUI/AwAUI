# AwAUICrossApp

跨平台多端 AwAUI 解决方案：所有界面与状态逻辑位于共享核心库 `src/AwAUICrossApp/`，只包含你选择的目标平台头项目。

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
# 桌面端热重载开发
awaui dev src/AwAUICrossApp.Desktop/AwAUICrossApp.Desktop.csproj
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
