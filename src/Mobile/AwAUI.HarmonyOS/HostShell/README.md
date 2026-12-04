# AwAUI.HarmonyOS — ArkTS / NAPI 宿主壳与构建指南

`AwAUI.HarmonyOS` 为 **HarmonyOS NEXT / OpenHarmony（API 12+）** 提供原生平台后端，遵守 AwAUI 严格的分层架构（仅引用 `AwAUI.Foundation`、`AwAUI.Graphics` 与 `AwAUI.Platform`）。

## 架构概览

```
ArkTS UIAbility (EntryAbility.ets + Index.ets XComponent)
        │  生命周期 / 安全区 / 返回手势 / Want DeepLink / 软键盘 / 剪贴板 / Picker
        ▼
C++ NAPI 胶水层 (cpp/awaui_ohos_napi.cpp)
        │  OH_NativeXComponent_Callback (SurfaceCreated/Changed/Destroyed, Touch/Mouse/Key)
        │  直接调用 C ABI 导出函数 awaui_ohos_*
        ▼
C# NativeAOT 共享库 (libAwAUIApp.so: AwAUI.HarmonyOS + AwAUI.Rhi.Gles + App)
        │  OHNativeWindow* ──▶ AwAUI.Rhi.Gles (libEGL.so + libGLESv3.so, GPU 零拷贝)
        │                  └── OH_NativeWindow Software 回退 (libnative_window.so)
        │  OH_NativeVSync  ──▶ 60/120Hz 帧钟 (libnative_vsync.so)
        ▼
AwAUI.UI / AwAUI.Render / AwAUI.Text (自动扫描 /system/fonts 与 HarmonyOS Sans)
```

## 目录内容

- `cpp/awaui_ohos_napi.cpp`：极薄 C++ NAPI + `OH_NativeXComponent` 胶水层，把表面、触摸、鼠标、按键、安全区与生命周期转发至 `OhosNativeHost` 的 `[UnmanagedCallersOnly]` 导出符号。
- `cpp/CMakeLists.txt`：DevEco Studio `entry/src/main/cpp/CMakeLists.txt` 示例，链接 OpenHarmony NDK 图形/窗口库与 NativeAOT 生成的 `libAwAUIApp.so`。
- `ets/EntryAbility.ets`：`UIAbility` 宿主示例（安全区避让监听、前后台生命周期、Want URI 唤起、低内存通知）。
- `ets/Index.ets`：全屏 `XComponent` 托管页面与系统返回手势拦截示例。

## NativeAOT 交叉编译步骤（OpenHarmony NDK）

1. 在应用项目中引用 `AwAUI.HarmonyOS` 与 `AwAUI.Rhi.Gles`，并导出一个应用启动入口（例如 `[UnmanagedCallersOnly(EntryPoint = "awaui_ohos_app_init")]`），内部创建 `OhosPlatform`、注册 `OhosNativeHost.Attach(platform)` 并启动 `UIHost` + `GlesRenderBackend`。
2. 配置 OpenHarmony NDK 工具链（`OHOS_NDK_HOME`），以 NativeAOT 编译为原生共享库（`Shared`）：
   ```bash
   dotnet publish MyHarmonyApp.csproj -c Release -r linux-bionic-arm64 \
     -p:PublishAot=true \
     -p:NativeLib=Shared \
     -p:CppCompilerAndLinker="$OHOS_NDK_HOME/native/llvm/bin/clang"
   ```
   > 若使用社区 `ohos-arm64` NativeAOT RID，可直接将 `-r` 替换为 `ohos-arm64`。
3. 将产物 `libMyHarmonyApp.so` 重命名为 `libAwAUIApp.so` 放入 DevEco Studio 工程的 `entry/libs/arm64-v8a/` 目录，并拷贝本目录的 `cpp/` 与 `ets/` 文件即可在真机或 DevEco HarmonyOS 模拟器运行。
