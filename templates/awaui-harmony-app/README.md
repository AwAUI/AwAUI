# AwAUIHarmonyApp

由 AwAUI HarmonyOS NEXT 模板生成的原生鸿蒙应用（支持 Phone / Tablet / 2-in-1 PC），使用 `.NET NativeAOT` + `AwAUI.HarmonyOS.App` + ArkTS `XComponent` 架构。

## 目录结构

- `Native/AwAUIHarmonyApp.csproj`：NativeAOT 共享库工程（`__AWAUI_TFM__`，输出 `libAwAUIApp.so`）。
- `Native/AppEntry.cs`：导出 `awaui_ohos_app_init` 入口，一行 `OhosAppBuilder.Create()…Init(…)` 挂载主页；OpenGL ES 渲染（自动回退软件渲染）、系统字体与 Fluent 主题都是默认值。
- `Native/MainPage.cs`：响应式示例主页面（计数器、深浅色主题切换、HarmonyOS 设备形态信息）。
- `App/`：DevEco Studio / Hvigor Stage 模型宿主工程（ArkTS `EntryAbility.ets`、`Index.ets` 与 C++ N-API 桥 `awaui_ohos_napi.cpp`）。
  这些文件与 `AwAUI.HarmonyOS` 仓库中的参考宿主 `src/Mobile/AwAUI.HarmonyOS/HostShell` 完全相同，升级框架时可从那里整体替换。

## 宿主服务

`awaui_ohos_napi.cpp` 把宿主回调表 `OhosHostCallbacks*` 传给 `awaui_ohos_app_init`，`AppEntry` 原样交给 `OhosAppBuilder`，
不需要额外配置就能使用：

- `DialogService` 消息框（ArkTS `promptAction.showDialog`）、`Clipboard` 文本读写（`@ohos.pasteboard`）、`Platform.Share`（`systemShare`）、
  `Launcher` 打开链接（`openLink`）、触觉反馈（`@ohos.vibrator`，`module.json5` 已声明 `ohos.permission.VIBRATE`）、系统栏、软键盘与文本编辑菜单；
- 系统通知（`notificationManager`）、PC / 2-in-1 的窗口装饰、菜单栏与托盘状态（发布到 `AppStorage`，由页面自行渲染）、跨应用拖放、多显示器。

限制：读取系统剪贴板需要受限权限 `ohos.permission.READ_PASTEBOARD`（需在 AppGallery Connect 申请后在 `module.json5` 声明），
没有权限时读取结果为 `null`。文件选择器支持打开、另存和选择目录，结果通过 `StorageProvider` 返回 C#。
文件访问受系统临时授权限制，重启后可能需要重新选择。默认宿主工程目标为含 HMS Kit 的
HarmonyOS NEXT SDK（`5.0.0(12)+`）；若仅使用纯 OpenHarmony SDK 且不需要系统分享，可从 `EntryAbility.ets` 删除
`@hms.collaboration.systemShare` 导入与 `registerHostHandlers` 中的 `share` 回调（`HostHandlers.share` 为可选，未注册时
NAPI 会自动将 `Share` 回调置空，C# 侧 `Platform.Share.IsSupported` 与 `ShareAsync` 返回 `false`），并将 `App/build-profile.json5` 的
`runtimeOS` 与签名类型按 OpenHarmony SDK 要求调整。同时请按本机纯 OpenHarmony SDK 的系统能力（SysCap）定义核对
`App/entry/src/main/module.json5` 中的 `deviceTypes`：模板默认为 HarmonyOS NEXT 常用的 `["phone", "tablet", "2in1"]`，
部分纯 OpenHarmony SDK（例如 API 20 / 6.0 Beta）仅提供 `default`、`tablet`、`2in1` 的系统能力集合，若 `SyscapTransform`
报找不到 `phone` 的系统能力定义，请将 `"phone"` 改为 `"default"`（即 `["default", "tablet", "2in1"]`）。

## 快速开始

### 1. 检查本机鸿蒙工具链

```bash
awaui harmony doctor
```

### 2. 初始化签名配置（首次打包 HAP 前）

```bash
awaui harmony sign-init
```

随后按需运行 `./signing/generate-dev-cert.sh` 生成本地调试证书，或在 DevEco Studio 中启用自动签名。

### 3. 编译 NativeAOT `.so` 并打包 HAP

```bash
# 编译 arm64-v8a 并打包 HAP
awaui harmony build --hap

# 同时编译真机 (arm64-v8a) 与模拟器 (x86_64) 并启用系统 ICU
awaui harmony build --abi all --icu system --hap
```
<!--#if (IncludeDevTools)-->

### DevTools（仅 Debug 构建）

`awaui harmony build` 默认是 Release，不含 DevTools；调试时加 `-c Debug`：

```bash
awaui harmony build -c Debug --hap
```

- 应用内面板：停靠在应用视图里（竖屏在底部，横屏在右侧），点右下角按钮或三指同时轻触开关。
- 远程检查：`UseRemoteDevTools()` 在设备回环地址监听端口 9230。电脑上运行 `hdc fport tcp:9230 tcp:9230`，再连接 `ws://127.0.0.1:9230/devtools`。电脑端可以用 AwAUI 仓库中的 `samples/_tools/RemoteDevTools` 连接，自己的工具可调用 `RemoteDevToolsSession.ConnectAsync(...)`。
<!--#endif-->

### 使用 `dotnet new` 创建同类项目

```bash
dotnet new awaui-harmony-app -n MyHarmonyApp --BundleId com.example.myharmonyapp --IcuMode invariant
```
