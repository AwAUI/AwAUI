# AwAUIAndroidApp

由 AwAUI Android 模板生成的原生 Android 应用，基于 `.NET Android` (`__AWAUI_TFM__-android`) + `AwAUI.Android.App`（Android 平台、OpenGL ES 渲染器与 `AwAUIActivity`）。

## 目录结构

- `AwAUIAndroidApp.csproj`：.NET Android 应用工程（`__AWAUI_TFM__-android`、`OutputType=Exe`）。
- `AndroidManifest.xml`：Android 清单（`INTERNET` 权限、OpenGL ES 3.0 声明、`hardwareAccelerated`）。
- `MainActivity.cs`：继承 `AwAUIActivity`，重写 `CreateMainView` 提供主页、`Configure` 调整构建器；OpenGL ES 渲染（自动回退软件渲染）、系统字体与 Fluent 主题都是默认值。
- `MainPage.cs`：响应式示例主页面（交互计数器、触觉反馈、深浅色主题切换与设备信息面板）。

## 快速开始

### 1. 检查本机 Android 开发环境

```bash
awaui mobile doctor
```

确保已安装 JDK、Android SDK（`ANDROID_HOME`）与 `.NET android` 工作负载（`dotnet workload install android`）。

### 2. 构建并安装到设备或模拟器

```bash
# 使用 CLI 构建 android-arm64
awaui mobile build --platform android -c Debug

# 通过 adb 安装并启动（需已连接真机或启动模拟器）
adb install -r bin/Debug/__AWAUI_TFM__-android/android-arm64/com.example.awauiandroidapp-Signed.apk
adb shell monkey -p com.example.awauiandroidapp -c android.intent.category.LAUNCHER 1
```

<!--#if (IncludeDevTools)-->
### DevTools 与远程热重载（仅 Debug 构建）

- 应用内面板：停靠在应用视图里（竖屏在底部，横屏在右侧），点右下角按钮或三指同时轻触开关。
- 远程检查：`UseRemoteDevTools()` 在设备回环地址监听端口 9230。电脑上运行 `adb forward tcp:9230 tcp:9230`，再连接 `ws://127.0.0.1:9230/devtools`。应用启动时会在 logcat 打印端点与转发命令。电脑端可以用 AwAUI 仓库中的 `samples/_tools/RemoteDevTools` 连接，自己的工具可调用 `RemoteDevToolsSession.ConnectAsync(...)`。
- 远程热重载（非 AOT CoreCLR Debug 构建）：`UseRemoteDevTools()` 默认在非 AOT Debug 运行时上自动激活热重载通道（无需 `DOTNET_STARTUP_HOOKS`）。启动应用并执行 `adb forward tcp:9230 tcp:9230` 后，可通过以下任一方式在保存 `.awaui`、`.css` 或纯 C# 组件 `.cs` 时直接热更新设备界面并保留组件状态：
  - **终端 CLI**：`awaui dev . --remote ws://127.0.0.1:9230/devtools`（或直接运行 `awaui-lsp --hot-reload --project . --remote ws://127.0.0.1:9230/devtools`）
  - **VS Code**：命令面板执行 `AwAUI: Connect Remote Hot Reload (Android / Mobile)` 并输入 `ws://127.0.0.1:9230/devtools`
- Release / NativeAOT 发布构建会自动裁剪掉 DevTools 与热重载代码，零运行时开销。

<!--#endif-->
### 3. APK / AAB 发布签名

生成发布密钥库（切勿将 `.keystore` 或明文密码提交到仓库）：

```bash
keytool -genkeypair -v -keystore release.keystore -alias release -keyalg RSA -keysize 2048 -validity 10000
```

使用 CLI 发布签名包（Google Play 推荐 `aab`，直接分发可选 `apk`）：

```bash
# 默认发布（android-arm64）
awaui mobile build --platform android --publish -c Release

# 生成签名 AAB
dotnet publish -f __AWAUI_TFM__-android -c Release -r android-arm64 \
  -p:AndroidPackageFormat=aab \
  -p:AndroidKeyStore=true \
  -p:AndroidSigningKeyStore=release.keystore \
  -p:AndroidSigningKeyAlias=release \
  -p:AndroidSigningKeyPass="$ANDROID_KEY_PASSWORD" \
  -p:AndroidSigningStorePass="$ANDROID_STORE_PASSWORD"
```

### 使用 `dotnet new` 创建同类项目

```bash
dotnet new awaui-android-app -n MyAndroidApp --BundleId com.example.myandroidapp --MinSdkVersion 28

# 启用 Android TV（Leanback 启动器、TV Banner 与无触屏声明）
dotnet new awaui-android-app -n MyTvApp --AndroidTv
# 或使用 AwAUI CLI
awaui new MyTvApp -t awaui-android-app --android-tv
```
<!--#if (AndroidTv)-->

### Android TV（Leanback）与遥控器冒烟测试

本项目已启用 Leanback 启动器入口（`CATEGORY_LEANBACK_LAUNCHER`）、`Resources/drawable/tv_banner.xml` 与非必需触屏声明。
运行在 Android TV 上时，AwAUI 会自动检测 `DeviceFormFactor.Tv` 与 `pointer: none` 并开启 D-pad 方向焦点导航、`DPAD_CENTER`（OK）激活、弹层 Back 关闭与 10-foot 焦点环：

```bash
# 在 Android TV 模拟器上通过 Leanback 启动器拉起
adb shell monkey -p com.example.awauiandroidapp -c android.intent.category.LEANBACK_LAUNCHER 1

# 使用 adb 模拟遥控器方向键 / OK / Back
adb shell input keyevent KEYCODE_DPAD_DOWN
adb shell input keyevent KEYCODE_DPAD_RIGHT
adb shell input keyevent KEYCODE_DPAD_CENTER
adb shell input keyevent KEYCODE_BACK
```

- **Overscan 安全边距**：TV 模式下根元素自动提供 `var(--aw-tv-overscan-x)`（48px）与 `var(--aw-tv-overscan-y)`（27px），根容器可直接设置 `padding: var(--aw-tv-overscan-y) var(--aw-tv-overscan-x);`。
- **容器焦点记忆**：在侧栏或横排内容容器上添加 `data-aw-focus-group` 属性，焦点离开后再返回该区域时自动恢复到上次聚焦项。
<!--#endif-->
