# AwAUIHarmonyApp

由 AwAUI HarmonyOS NEXT 模板生成的原生鸿蒙应用（支持 Phone / Tablet / 2-in-1 PC），使用 `.NET NativeAOT` + `AwAUI.HarmonyOS.App` + ArkTS `XComponent` 架构。

## 目录结构

- `Native/AwAUIHarmonyApp.csproj`：.NET 10 NativeAOT 共享库工程（输出 `libAwAUIApp.so`）。
- `Native/AppEntry.cs`：导出 `awaui_ohos_app_init` 入口，一行 `OhosAppBuilder.Create()…Init(…)` 挂载主页；OpenGL ES 渲染（自动回退软件渲染）、系统字体与 Fluent 主题都是默认值。
- `Native/MainPage.cs`：响应式示例主页面（计数器、深浅色主题切换、HarmonyOS 设备形态信息）。
- `App/`：DevEco Studio / Hvigor Stage 模型宿主工程（ArkTS `EntryAbility.ets`、`Index.ets` 与 C++ N-API 桥 `awaui_ohos_napi.cpp`）。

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

### 使用 `dotnet new` 创建同类项目

```bash
dotnet new awaui-harmony-app -n MyHarmonyApp --BundleId com.example.myharmonyapp --IcuMode invariant
```
