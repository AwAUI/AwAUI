# AwAUI.HarmonyOS — ArkTS / NAPI 宿主壳与构建指南

`AwAUI.HarmonyOS` 为 **HarmonyOS NEXT / OpenHarmony（API 12+）** 提供原生平台后端（支持手机、平板与 2-in-1 / PC 自由多窗与多物理显示器设备），遵守 AwAUI 严格的分层架构（仅引用 `AwAUI.Foundation`、`AwAUI.Graphics` 与 `AwAUI.Platform`）。

> **SDK 说明**：C# NativeAOT 与 C++ NAPI 层仅依赖**纯 OpenHarmony NDK**；默认 ArkTS 宿主模板（`awaui-harmony-app` 的 `App/`）以 **HarmonyOS NEXT SDK（DevEco Studio，5.0.0 / API 12+，含 HMS Kit）** 为目标，仅在系统分享（`EntryAbility.ets`）中引用了一处 `@hms.collaboration.systemShare`。使用纯 OpenHarmony SDK 构建且不需要系统分享时，可参见下方「纯 OpenHarmony 宿主（移除 HMS 系统分享）」。

## 架构概览

```
ArkTS UIAbility (EntryAbility.ets + Index.ets XComponent)
        │  生命周期 / 安全区 / 设备形态 / 深浅色与字体缩放 / 返回手势 / Want DeepLink
        │  多物理显示器 (@ohos.display getAllDisplays + add/remove/change -> notifyDisplaysChanged)
        │  NativeViewHost 槽位覆盖层 (AppStorage 'nativeViewSlots' 定位 + 裁剪 + 圆角 + zOrder)
        │  窗口装饰(无边框/透明/毛玻璃/拖动/最小化/最大化/置顶) / 指针样式 / 浮动编辑菜单 / 剪贴板 / 震动
        │  跨应用拖放 (UDMF + dragController) / 文件选择器 (DocumentViewPicker) / 系统分享 (systemShare)
        ▼
C++ NAPI 胶水层 (cpp/awaui_ohos_napi.cpp)
        │  uv_async 主线程调度 + OH_NativeXComponent_Callback (Surface/Touch+HistoricalPoints/Mouse+Modifiers+Hover/AxisWheel/Key+CapsLock)
        │  纯 C NDK libohinputmethod.so (OH_TextEditorProxy: 提交/预编辑/删除/光标周围文本/选区/扩展动作/光标矩形, UTF-16 <-> UTF-8)
        │  真实 ArkUI_AccessibilityProvider 原生无障碍树查询 + 跨应用拖放 + 多显示器 + NativeViewHost 双向回调
        │  直接调用 C ABI 导出函数 awaui_ohos_*
        ▼
C# NativeAOT 共享库 (libAwAUIApp.so: AwAUI.HarmonyOS + AwAUI.Rhi.Gles + App)
        │  OHNativeWindow* ──▶ AwAUI.Rhi.Gles (libEGL.so + libGLESv3.so, GPU 零拷贝)
        │                  └── OH_NativeWindow Software 回退 (libnative_window.so)
        │  OH_DisplaySoloist ──▶ 120Hz LTPO 自适应帧钟 (libnative_display_soloist.so)
        │  OH_NativeVSync   ──▶ 60/120Hz 帧钟回退 (libnative_vsync.so)
        ▼
AwAUI.UI / AwAUI.Render / AwAUI.Text (自动扫描 /system/fonts 与 HarmonyOS Sans)
```

## 目录内容

项目模板 `templates/awaui-harmony-app` 的 `App/entry/src/main/` 使用本目录的同一份文件（`cpp/awaui_ohos_napi.cpp`、`cpp/CMakeLists.txt`、
`cpp/types/libawaui_ohos/index.d.ts`、`ets/EntryAbility.ets` → `ets/entryability/`、`ets/Index.ets` → `ets/pages/`），
`AwAUI.Mobile.UnitTests` 校验两边逐字节相同：修改这里后把文件复制到模板。

C# 侧：宿主把回调表 `OhosHostCallbacks*`（`Interop/OhosHostCallbacks.cs`，与 C++ 结构体逐字段对应）传给 `awaui_ohos_app_init`，
应用入口写一行 `OhosAppBuilder.Create().Init<MainPage>(width, height, density, callbacks)`，平台经 `OhosHostCallbacksBridge`
把消息框、剪贴板、分享、`Launcher`、触觉反馈、系统栏、软键盘、文本编辑菜单、窗口装饰、原生子视图、拖放、菜单栏 / 托盘与系统通知
路由到下面的 ArkTS 处理器。宿主没有提供的函数指针（null）对应的服务按不支持处理。

- `cpp/awaui_ohos_napi.cpp`：完整的 C++ NAPI + `OH_NativeXComponent` 胶水层：
  - `uv_async` 跨线程主循环唤醒与 `awaui_ohos_drain_dispatcher`
  - 纯 C NDK **`libohinputmethod.so`**（`OH_TextEditorProxy` + `OH_InputMethodController_Attach` / `Detach` / `OH_InputMethodProxy_NotifyCursorUpdate`），完整支持文本提交（`awaui_ohos_ime_commit`）、预编辑组合态（`awaui_ohos_ime_composing` / `finish_composing`）、前后删除（`delete_backward` / `delete_forward`）、回车动作（`editor_action`）、光标周围文本读取（`get_left_text` / `get_right_text` / `get_cursor_index`）、光标移动（`move_cursor`）、选区设置（`set_selection`）与剪切/复制/粘贴/全选扩展动作（`extend_action`），并在 C++ 侧无外部依赖完成 UTF-16 ↔ UTF-8 互转；若 NDK 不可用或附着失败则自动回退到 ArkTS `@ohos.inputMethod`
  - 多显示器拓扑导出 `notifyDisplaysChanged(displaysArray)`，直接调用 C ABI `awaui_ohos_displays_changed(OhosNativeDisplayInfo*, int)`，并在引擎初始化前自动缓存回放
  - `NativeViewHost` 宿主回调（`AttachNativeView` / `CommitNativeViewLayouts` / `FocusNativeView` / `BlurNativeView` / `DetachNativeView`），将单帧槽位布局批次一次性推送到 ArkTS `commitNativeViewLayouts`
  - 鼠标合成触摸过滤（避免 2-in-1/PC 双触发）与 `OH_NativeXComponent_GetHistoricalPoints` 高采样率触摸轨迹
  - 鼠标修饰键（`OH_NativeXComponent_GetMouseEventModifierKeyStates`）、悬停离开（`DispatchHoverEvent` → `awaui_ohos_mouse_hover`）与精确滚轮（`DispatchAxisEventCB` / `notifyWheel` → `awaui_ohos_wheel`）
  - 实体键盘修饰键与 CapsLock（`awaui_ohos_key_ex`）
  - 真实 `ArkUI_AccessibilityProvider` 回调实现（对接 `awaui_ohos_a11y_get_node_info` / `get_children` / `get_text` / `find_by_text` / `find_focused` / `find_next_focus` / `clear_focus`）
  - 跨应用拖放 NAPI 导出（`notifyDragEnter` / `notifyDragOver` / `notifyDragLeave` / `notifyDragDrop` / `notifyDragEnded`）与 `StartDragDrop` 宿主回调
- `cpp/types/libawaui_ohos/index.d.ts`：NAPI 导出的 ArkTS 类型声明（含 `registerHostHandlers` 的 `HostHandlers` 接口）。
- `cpp/CMakeLists.txt`：DevEco Studio `entry/src/main/cpp/CMakeLists.txt` 模板，链接 `libohinputmethod.so`、`libnative_display_soloist.so`、`libnative_vsync.so`、`libnative_window.so`、`libEGL.so`、`libGLESv3.so`、`libuv.so` 与 NativeAOT 生成的 `libAwAUIApp.so`。
- `ets/EntryAbility.ets`：`UIAbility` 宿主模板：
  - `@ohos.display` 多物理显示器同步（`display.getAllDisplays()` + `display.on('add' | 'remove' | 'change')` → `awaui.notifyDisplaysChanged`）
  - `NativeViewHost` 槽位生命周期与布局批处理（`attachNativeView` / `commitNativeViewLayouts` / `focusNativeView` / `blurNativeView` / `detachNativeView` → `AppStorage.setOrCreate('nativeViewSlots', ...)`）
  - 设备形态、系统配置、Deep Link、多窗事件、指针样式、IME 回退、浮动文本编辑菜单、`DocumentViewPicker`、`systemShare` 与 UDMF 跨应用拖放
- `ets/Index.ets`：全屏 `XComponent` 托管页面，响应透明背景与毛玻璃材质、UDMF 拖放提取、`@StorageProp('nativeViewSlots')` 原生子视图定位裁剪覆盖容器以及 `@StorageProp('textEditMenu')` 浮动编辑菜单；同时在 `XComponent` 上绑定 `.focusOnTouch(true)`、`.onFocus(() => { this.syncSurfaceScreenOrigin(); awaui.notifyFocusChanged(true); })` 与 `.onBlur(() => awaui.notifyFocusChanged(false))`。在同窗混合 ArkUI 控件（例如原生 `TextInput` 与 AwAUI `XComponent` 并排）时，宿主页面必须保留这些回调，以便画布失焦时解绑 IME、切回时重新附着输入法（避免 `OH_InputMethodProxy` 处于 `IME_ERR_DETACHED`）。

## 菜单栏、托盘与系统通知

`OhosHostCallbacks` 结构体在末尾**追加**了以下字段（既有字段偏移不变；C# 镜像 `Interop/OhosHostCallbacks.cs` 按相同顺序追加，单元测试逐字段核对两边的顺序与签名）：

| 结构体字段 | C# `OhosHostBridge` 虚方法 | ArkTS 处理器 |
| --- | --- | --- |
| `SetTrayIconImage(trayId, w, h, rgba, len)` | `SetTrayIconImage` | `setTrayIconImage`（RGBA_8888 → `image.createPixelMap`） |
| `QueryNotificationPermission(requestId)` | `GetNotificationPermissionAsync`（同样经 `OhosNotificationPermissionRequests` 异步完成） | `queryNotificationPermission` |
| `RequestNotificationPermission(requestId)` | `RequestNotificationPermissionAsync`（配合 `OhosNotificationPermissionRequests.Begin/Complete`） | `requestNotificationPermission` |
| `PublishNotification(json, len, iconW, iconH, rgba, rgbaLen)` | `PublishNotification(OhosNotificationPayload)` | `publishNotification`（`@ohos.notificationManager`） |
| `CancelNotification(nativeId)` / `CancelAllNotifications()` | `CancelNotification` / `CancelAllNotifications` | `cancelNotification` / `cancelAllNotifications` |

ArkTS → C# 回调（NAPI 导出 → C ABI）：

- `onNotificationPermissionResult(requestId, status)` → `awaui_ohos_notification_permission_result`（status：0 不支持 / 1 未决定 / 2 拒绝 / 3 授权）
- `onNotificationActivated(nativeId, id, action, payload)` → `awaui_ohos_notification_activated`（点击主体时 action 为空串）
- `onNotificationDismissed(nativeId, reason)` → `awaui_ohos_notification_dismissed`（reason 对应 `NotificationDismissReason`）

要点：

- 点击 / 按钮通过 `wantAgent` 拉起 `EntryAbility`，参数 `awaui.notification.nativeId/id/action/payload` 在 `onCreate`（冷启动）与 `onNewWant` 中转发，载荷随 Want 携带，进程重建后不丢失。
- 用户删除通知通过 `commonEventManager` 订阅 `com.awaui.notification.DISMISS` 回传。
- 系统最多显示 3 个操作按钮（`OhosNotificationService.MaxActions`）。
- 鸿蒙未向三方应用开放系统状态栏托盘 API：托盘状态（图标、提示、菜单 JSON）发布到 `AppStorage('awaui_tray_icons')`，菜单栏发布到 `AppStorage('awaui_menu_bar_{windowId}')`，由宿主页面（或 PC 形态的自定义标题栏 / 侧边栏）自行渲染。

## 原生消息框

`DialogService`（`OhosDialogService`）经同一结构体继续**追加**的两个字段调用 ArkTS `UIContext.getPromptAction().showDialog`：

| 结构体字段 | C# `OhosHostBridge` 成员 | ArkTS 处理器 |
| --- | --- | --- |
| `ShowMessageBox(json, len)` → `uint8_t` | `SupportsMessageBox`（函数指针非空即可返回 true）/ `ShowMessageBox(OhosMessageBoxRequest)`（传 `request.ToJson()`） | `showMessageBox(json): boolean` |
| `DismissMessageBox(requestId)` | `DismissMessageBox(int)` | `dismissMessageBox`（空操作，见下） |

ArkTS → C#：`onMessageBoxResult(requestId, buttonIndex)` → `awaui_ohos_message_box_result`（buttonIndex 为 JSON `buttons` 下标，-1 表示被关闭）。

要点：

- JSON：`{"requestId","title","message","kind","buttons":[{"text","role":"ok|cancel|yes|no","destructive","primary"}]}`，按钮从左到右，确认按钮在最右（鸿蒙弹窗习惯）。
- `text` 为空串时由宿主按 `i18n.System.getSystemLanguage()` 填默认文字（`defaultMessageBoxLabels`，内置简 / 繁中文与英文，可自行扩充）；`showDialog` 没有系统本地化的默认按钮文字。
- 破坏性确认按钮用 `sys.color.ohos_id_color_warning`，其余用 `sys.color.ohos_id_color_text_primary_activated`；`primary`（API 12+）决定回车默认按钮，破坏性操作时落在取消上。
- 返回手势 / 点遮罩关闭时 `showDialog` 的 Promise 被拒绝，回传 -1，C# 侧有取消按钮记为 `Cancel`，否则为 `None`。
- `showDialog` 没有关闭接口：C# `CancellationToken` 取消时等待立即以取消结束，对话框留到用户关闭，之后的回传被忽略。
- 消息框显示在主窗口（`mainWin`）上；主窗口尚未创建时 `showMessageBox` 返回 false，C# 侧结果为 `Unsupported`。

## 剪贴板

默认宿主通过 `hostRequest(id, operation, value)` 访问系统剪贴板。调用 `awaui.onHostRequestResult(id, result)`
时传入原请求号，读取成功返回文本，写入或清空成功返回空字符串，失败或没有对应格式时返回 `null`。
同一格式的并发读取合并为一次，文本与 HTML 分别处理。超时（默认 5 秒）的请求会被移除，迟到的结果不影响后续读取。
HTML 写入同时保存原始片段和用 `StyledString.fromHtml` 提取的纯文本。写入及清空都等待系统操作完成。

模板未声明受限的 `ohos.permission.READ_PASTEBOARD` 权限，系统拒绝读取时返回 `null`。
只实现 `RequestClipboardText` 的自定义宿主仍经 `awaui_ohos_clipboard_text_result` 返回文本。
这个接口没有请求号，超时后需要等原回调返回才能再发起读取。新宿主请使用带请求号的接口。

## 文件和目录选择器

文件和目录选择器复用回调表中的 `OpenFiles`、`SaveFile`、`OpenFolder`。自定义宿主在回调内同步调用
`awaui.beginFilePicker()` 领取请求号，再调用系统选择器。选中后用 `fileUri.FileUri` 取得本地路径，
通过 `awaui.onFilePickerResult(id, JSON.stringify(paths), 0)` 返回。取消时传空数组，失败时传非零错误码。
同一时间只能打开一个选择器。更新已有宿主时一并更新 ArkTS、NAPI 和托管库，避免漏掉结果回调。

选择器授予的文件访问权限有时限。需要跨进程使用文件时，请遵守系统授权规则，单独保存路径不能延长授权。

## 用系统应用打开文件和目录

`LaunchFileAsync` 和 `LaunchFolderAsync` 只接收应用可访问、类型匹配的本地绝对路径。
默认宿主用 `fileUri.getUriFromPath` 生成 URI，向系统发送 `ohos.want.action.viewData`。
文件只授予临时读取权限，由系统选择打开方式。目录使用 `inode/directory`，需要设备上的文件管理器注册该类型。
系统接受启动请求后返回 `true`，不表示目标应用已显示内容。路径无效、没有处理程序、启动被拒绝或超时则返回 `false`。

## 纯 OpenHarmony 宿主（移除 HMS 系统分享）

`EntryAbility.ets` 的系统导入中，只有 `@hms.collaboration.systemShare` 属于 HMS 专有模块，其余均为标准 `@ohos.*` 模块；C# / C++ NAPI 层也完全基于 OpenHarmony NDK。若需在纯 OpenHarmony SDK 下构建且不使用系统分享，同时保留剪贴板、消息框、通知、触觉反馈、链接拉起等其余宿主服务：

1. 在 `EntryAbility.ets` 中删除 `import systemShare from '@hms.collaboration.systemShare';` 及 `awaui.registerHostHandlers({...})` 中的 `share` 属性（`HostHandlers.share` 在 `index.d.ts` 中为可选字段，无需修改 `index.d.ts` 或 C++ 胶水层）；
2. `RegisterHostHandlers` 检测到未提供 `share` 函数时会自动将 `OhosHostCallbacks.Share` 置空，C# 侧 `Platform.Share.IsSupported` 返回 `false`，`ShareAsync(...)` 返回 `false`；
3. 按目标 OpenHarmony SDK 调整 `App/build-profile.json5` 中的 `runtimeOS`（改为 `"OpenHarmony"`）与 SDK 版本字段（以及签名配置的 `type`）；
4. 按本机纯 OpenHarmony SDK 的系统能力（SysCap）定义核对 `App/entry/src/main/module.json5` 中的 `deviceTypes`：模板默认面向 HarmonyOS NEXT 使用 `["phone", "tablet", "2in1"]`，部分纯 OpenHarmony SDK（如 API 20 / 6.0 Beta）不包含 `phone` 的系统能力集合，若 `SyscapTransform` 报缺少 `phone` 定义，请将 `"phone"` 替换为 `"default"`（`["default", "tablet", "2in1"]`）；在命令行直接调用 Hvigor 构建 HAP 时，若子进程提示找不到 `java`，请确保将 JDK 的 `bin` 目录加入 `PATH`。

## 零配置 NativeAOT 交叉编译（`AwAUI.HarmonyOS.targets`）

`AwAUI.HarmonyOS` NuGet 包内置 `build/AwAUI.HarmonyOS.targets`（同时打包到 `build/` 与 `buildTransitive/`）和 `build/ohos-clang-link.sh`，支持 **arm64-v8a 真机** 与 **x86_64 鸿蒙模拟器** 零配置交叉链接：

1. 自动探测 OpenHarmony NDK 路径（优先级：`OHOS_NDK_HOME` → `$DEVECO_SDK_HOME/default/openharmony/native` → macOS 默认 `/Applications/DevEco-Studio.app/Contents/sdk/default/openharmony/native`）。
2. 当 `PublishAot=true` 且满足以下任一条件时自动激活（普通 Linux musl 构建在无 OpenHarmony NDK 的机器上不受任何影响）：
   - 显式设置 `-p:AwAUIHarmonyOS=true`；或
   - `-r linux-musl-arm64` / `-r linux-musl-x64`、未设置 `-p:AwAUIHarmonyOSAutoLink=false`，且本机已安装 OpenHarmony NDK。
3. 自动完成全部 NativeAOT 链接配置：
   - 设置 `CppCompilerAndLinker` 为 `ohos-clang-link.sh`（自动将 `--target=aarch64-linux-musl` → `--target=aarch64-linux-ohos`、`--target=x86_64-linux-musl` → `--target=x86_64-linux-ohos`、`-fuse-ld=bfd` → `-fuse-ld=lld`，并注入 `--sysroot=$NDK/sysroot`）
   - 自动设置 `ObjCopyName=$NDK/llvm/bin/llvm-objcopy`、`LinkerFlavor=lld`、`NativeLib=Shared`
   - 自动导出 `<UnmanagedEntryPointsAssembly Include="AwAUI.HarmonyOS" />` 与 `-Wl,-soname,lib$(AssemblyName).so`

### 一行命令编译 `arm64-v8a`（真机 / 平板 / 2-in-1）

```bash
dotnet publish MyHarmonyApp.csproj -c Release -r linux-musl-arm64 -p:PublishAot=true
```

### 一行命令编译 `x86_64`（DevEco Studio 模拟器）

```bash
dotnet publish MyHarmonyApp.csproj -c Release -r linux-musl-x64 -p:PublishAot=true
```

> 若要在装有 OpenHarmony NDK 的开发机上构建标准 Linux musl 产物，传入 `-p:AwAUIHarmonyOSAutoLink=false` 即可关闭自动重链接。
> 将产物 `libAwAUIApp.so` 放入 DevEco Studio 工程的 `entry/libs/arm64-v8a/` 或 `entry/libs/x86_64/` 目录，并拷贝本目录的 `cpp/` 与 `ets/` 文件即可运行；
> 更省事的做法是用 `dotnet new awaui-harmony-app` 生成工程，`App/` 已经包含这些文件。触觉反馈需要在 `module.json5` 声明 `ohos.permission.VIBRATE`（模板已声明）。
