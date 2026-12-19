# AwAUIIosApp

由 AwAUI iOS 模板生成的原生 iOS / iPadOS 应用，基于 `.NET iOS` (`__AWAUI_TFM__-ios`) + `AwAUI.iOS.App`（iOS 平台、Metal 渲染器与 `IosAppBuilder`）。

## 目录结构

<!--#if (HasCustomIosTargetVersion)-->
- `AwAUIIosApp.csproj`：.NET iOS 应用工程（`__AWAUI_TFM__-ios__AWAUI_CUSTOM_IOS_VER__`、`OutputType=Exe`）。
<!--#else-->
- `AwAUIIosApp.csproj`：.NET iOS 应用工程（`__AWAUI_TFM__-ios__AWAUI_DEFAULT_IOS_VER__`、`OutputType=Exe`）。
<!--#endif-->
- `Info.plist`：iOS 应用清单（Bundle ID、显示名称、Scene 生命周期委托 `AwAUISceneDelegate` 与屏幕方向支持）。
- `Program.cs`：`IosAppBuilder.Create()…Run(args, …)` 启动 UIKit 主循环并挂载主页；Metal 渲染（自动回退软件渲染）、系统字体与 Fluent 主题都是默认值。
- `MainPage.cs`：响应式示例主页面（交互计数器、触觉反馈、深浅色主题切换与设备信息面板）。

## 快速开始

### 1. 检查本机 iOS 开发环境

```bash
awaui mobile doctor
```

确保已安装 Xcode 与 `.NET ios` 工作负载（`dotnet workload install ios`）。

### 2. 在 iOS 模拟器构建并运行

```bash
# 使用 CLI 构建模拟器包 (iossimulator-arm64)
awaui mobile build --platform ios --simulator -c Debug

# 启动模拟器并安装运行（先在 Xcode 或 simctl 中启动一台模拟器）
<!--#if (HasCustomIosTargetVersion)-->
xcrun simctl install booted bin/Debug/__AWAUI_TFM__-ios__AWAUI_CUSTOM_IOS_VER__/iossimulator-arm64/AwAUIIosApp.app
<!--#else-->
xcrun simctl install booted bin/Debug/__AWAUI_TFM__-ios__AWAUI_DEFAULT_IOS_VER__/iossimulator-arm64/AwAUIIosApp.app
<!--#endif-->
xcrun simctl launch --console booted com.example.awauiiosapp
```

### 3. 真机构建与 TestFlight 发布

```bash
# 发布构建（ios-arm64）
awaui mobile build --platform ios --publish -c Release

# 生成签名 .ipa（配置 Apple 开发者证书与描述文件）
<!--#if (HasCustomIosTargetVersion)-->
dotnet publish -f __AWAUI_TFM__-ios__AWAUI_CUSTOM_IOS_VER__ -c Release -r ios-arm64 \
<!--#else-->
dotnet publish -f __AWAUI_TFM__-ios__AWAUI_DEFAULT_IOS_VER__ -c Release -r ios-arm64 \
<!--#endif-->
  -p:ArchiveOnBuild=true \
  -p:CodesignKey="Apple Distribution: Your Name (TEAMID)" \
  -p:CodesignProvision="Your_AppStore_Provisioning_Profile"
```

生成的 `.ipa` 可通过 Apple Transporter 或 `xcrun altool` / `xcrun notarytool` 上传至 App Store Connect / TestFlight。
<!--#if (IncludeDevTools)-->

### DevTools（仅 Debug 构建）

- 应用内面板：停靠在应用视图里（竖屏在底部，横屏在右侧），点右下角按钮或三指同时轻触开关。
- 远程检查：`UseRemoteDevTools()` 在设备回环地址监听 `ws://127.0.0.1:9230/devtools`。模拟器与电脑共用回环地址，直接连接；真机先运行 `iproxy 9230 9230`（libimobiledevice）。应用启动时会在控制台打印端点与转发命令。电脑端可以用 AwAUI 仓库中的 `samples/_tools/RemoteDevTools` 连接，自己的工具可调用 `RemoteDevToolsSession.ConnectAsync(...)`。
- Release 构建与发布输出里没有 DevTools 程序集。
<!--#endif-->

### 使用 `dotnet new` 创建同类项目

```bash
dotnet new awaui-ios-app -n MyIosApp --BundleId com.example.myiosapp --MinIosVersion 16.0
```
