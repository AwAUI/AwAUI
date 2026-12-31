# 平台服务参考

AwAUI 把文件选择器、剪贴板、打开链接、通知、消息框等系统能力封装成平台无关的抽象类与接口（`AwAUI.Platform` 程序集），
每个平台后端提供自己的实现。应用代码通过一个统一入口 `PlatformServices` 使用它们。

Linux 全屏应用、专用会话与自动重启配置见 [Ubuntu kiosk 部署](linux-kiosk.md)。

## 统一入口 `Platform`

| 位置 | 写法 | 对话框挂在 |
|---|---|---|
| 组件里（`.awaui` 或 C# 组件） | `Platform.Clipboard` | 组件所在窗口 |
| 持有 `Window` 时 | `window.Platform.Files` | 该窗口 |
| 应用级 | `Application.Current!.Platform.Launcher` | 当前活动窗口（没有时为主窗口） |
| DI（`UseHosting`） | 构造函数注入 `Clipboard`、`StorageProvider`、`DialogService`、`PlatformServices`…… | 当前活动窗口 |
| 低层宿主 | `host.Platform`（`UIHost`） | 该宿主的窗口 |

规则：

- **属性永不为 `null`。** 平台没有实现时返回占位实现，`IsSupported` 为 `false`，调用返回 `false` / `null` /
  `PickerStatus.Unsupported` / `MessageBoxResult.Unsupported`，不抛异常。
- **解析顺序固定**：窗口级实现 → 平台后端 → 进程级桌面服务。macOS 的应用级菜单栏、移动端的通知这类「只在后端提供」的服务从窗口也能拿到。
- **owner 自动绑定**：从窗口或组件取得的 `Files` / `Dialogs` 会把发起调用的窗口填入 `FilePickerOptions.Owner` / `MessageBoxOptions.Owner`（已显式指定时不覆盖）。
- **扩展点**：`Platform.Get<T>()` 按同样的顺序解析任意可选服务或窗口特性（例如 `IAppearancePreference`、`IAppActivationService`），取代过去的 `GetService` / `GetFeature` 两条通道。
  - 读取并订阅系统深浅色偏好：
    ```csharp
    if (Platform.Get<IAppearancePreference>() is { } appearance)
    {
        bool isDark = appearance.PrefersDark;
        appearance.PrefersDarkChanged += dark => { /* 响应系统切换深浅色 */ };
    }
    ```
  - 需要主动退出桌面应用（如托盘菜单的「退出」按钮）时，通过生命周期触发：
    ```csharp
    ((DesktopApplicationLifetime)Application.Current!.Lifetime!).Shutdown(0);
    // 或允许窗口 Closing 事件取消：TryShutdown(0)
    ```

| 属性 | 类型 | 说明 |
|---|---|---|
| `Clipboard` | `Clipboard` | 文本、HTML、图片、文件、自定义格式 |
| `Files` | `StorageProvider` | 打开 / 保存 / 选择目录 |
| `Launcher` | `Launcher` | 打开 URI、文件、目录；在文件管理器中显示 |
| `Notifications` | `NotificationService` | 系统通知 |
| `Dialogs` | `DialogService` | 原生消息框与确认框 |
| `Paths` | `AppPaths` | 按应用标识分目录的数据、缓存、配置、临时目录 |
| `Screens` | `Screens` | 显示器 |
| `HotKeys` | `GlobalHotKeyService` | 全局快捷键 |
| `Tray` | `TrayIconProvider` | 托盘图标 |
| `MenuBar` | `NativeMenuBar` | 原生菜单栏 |
| `Preferences` | `PreferencesStore` | 键值首选项（无平台实现时退回进程内存，不持久化） |
| `SecureStorage` | `SecureStorage` | 钥匙串 / 凭据管理器 |
| `AutoStart` | `AutoStartService` | 开机自启（Win32 Run 注册表、macOS LaunchAgent、Linux XDG autostart） |
| `Share` | `IShareService` | 系统分享面板 |
| `Haptics` | `IHapticsService` | 触觉反馈（移动端） |
| `Settings` | `PlatformSettings?` | 系统外观与输入设置快照（唯一可为 `null` 的属性） |

`Window.StorageProvider`、`Window.Launcher`、`Window.Notifications`、`Window.MenuBar`、`UIRoot.StorageProvider`、`UIRoot.Launcher`
已标记为 `[Obsolete]`，转发到 `Platform`：`StorageProvider` 改用 `Platform.Files`，其余改用 `Platform` 上的同名属性。`PlatformBackend` / `WindowImpl` 上的同名成员是后端 SPI，保留不变。

## 文件选择器 `Platform.Files`

```csharp
var options = new FilePickerOptions { Title = "打开文档", AllowMultiple = true };
var text = new FilePickerFileType("文本文件");
text.Patterns.Add("*.txt");
text.Patterns.Add("*.md");
options.FileTypes.Add(text);

var result = await Platform.Files.PickFilesAsync(options, cancellationToken);
switch (result.Status)
{
    case PickerStatus.Ok:
        foreach (var file in result.Value!)
        {
            await using var stream = await file.OpenReadAsync();
            // ...
        }
        break;
    case PickerStatus.Cancelled: break;
    case PickerStatus.Unsupported: ShowHint("当前桌面环境没有文件选择器"); break;
    case PickerStatus.Failed: Log(result.Error); break;
}

var save = await Platform.Files.PickSaveFileAsync(new FilePickerOptions { SuggestedFileName = "note.md" });
var folder = await Platform.Files.PickFolderAsync(new FilePickerOptions { Title = "选择文件夹" });
```

- `Pick*Async` 区分「完成 / 取消 / 不支持 / 失败」。旧的 `OpenFilesAsync` / `SaveFileAsync` / `OpenFolderAsync` 仍可用，取消时返回空列表或 `null`。
- `Files.Capabilities` 说明能否多选、保存、选目录；缺少某项能力时对应调用返回 `Unsupported`。
- 取消令牌触发时抛出 `OperationCanceledException`；系统对话框本身可能仍显示到用户关闭为止。
- 在部分平台上 `await` 之后不在 UI 线程，更新界面前请切回 UI 线程。

## 剪贴板 `Platform.Clipboard`

```csharp
await Platform.Clipboard.SetTextAsync("Hello");
string? text = await Platform.Clipboard.GetTextAsync();

// 应用自定义格式（可同时附带纯文本，供其他程序粘贴）
if (Platform.Clipboard.SupportedFormats.HasFlag(ClipboardFormats.Custom))
    await Platform.Clipboard.SetDataAsync("application/x-myapp-node", bytes, text: plain);
byte[]? data = await Platform.Clipboard.GetDataAsync("application/x-myapp-node");
```

`SupportedFormats` 声明支持的格式。HTML、图片、文件与自定义格式在不支持的平台上返回 `null` / `false`。

## 打开链接与文件 `Platform.Launcher`

```csharp
await Platform.Launcher.LaunchUriAsync(new Uri("https://example.com"));
await Platform.Launcher.RevealAsync(path);   // 在资源管理器 / Finder / 文件管理器中选中
```

## 消息框 `Platform.Dialogs`

```csharp
bool delete = await Platform.Dialogs.ConfirmAsync("删除 3 个文件？", "此操作不可撤销",
    confirm: "删除", cancel: "取消", destructive: true);
await Platform.Dialogs.ShowMessageAsync("导出完成", kind: MessageBoxKind.Info);
```

需要更多控制时用 `ShowAsync(new MessageBoxOptions { Buttons = MessageBoxButtons.YesNoCancel, ... })`，结果为 `MessageBoxResult`。

## 应用目录 `Platform.Paths`

```csharp
string data = Platform.Paths.AppData;   // %APPDATA%\id、~/Library/Application Support/id、$XDG_DATA_HOME/id
string cache = Platform.Paths.Cache;
string config = Platform.Paths.Config;  // 默认首选项文件所在目录
```

目录名来自 `DesktopServices.AppId`（默认是入口程序集名），首次访问时创建。

## 通知 `Platform.Notifications`

```csharp
var notifications = Platform.Notifications;
if (notifications.IsSupported && await notifications.RequestPermissionAsync() == NotificationPermission.Granted)
    await notifications.ShowAsync(new NotificationRequest { Title = "完成", Body = "导出已完成" });
```

Windows 未打包（非 MSIX）桌面应用在访问 `Platform.Notifications` 时会自动使用 `DesktopServices.AppId`（可通过 `AwAppBuilder.UseAppId(appId, displayName, iconUri)` 或 `DesktopServices.AppId` / `AppDisplayName` / `AppIconUri` 提前设置）在 `HKCU\Software\Classes\AppUserModelId\<aumid>` 注册 `DisplayName`、`CustomActivator`（以及可选的 `IconUri`），并经 `CoRegisterClassObject` 注册进程内 `INotificationActivationCallback` 以接收 Toast 点击事件。建议在应用启动阶段调用 `UseAppId(appId, displayName)` 并提前访问一次 `Platform.Notifications`（例如订阅 `Activated`），确保 Windows 操作中心在首条通知发出前已读取到应用显示名。

## 依赖注入

`UseHosting(...)` 构建的内置容器默认注册上表中的全部服务（`AwAuiHostBuilder.RegisterPlatformServices`，默认 `true`）；
自行注册的同类型服务优先。自己组装内置容器（`AwAuiServiceCollection`）时调用 `services.AddPlatformServices()`；
经 `UseServiceProvider` 接入外部容器时，按同样方式用工厂注册，例如 `_ => Application.Current!.Platform.Clipboard`。`UseHosting` / `UseServiceProvider` 对所有平台的构建器
（`AwAppBuilder`、`BrowserAppBuilder`、`IosAppBuilder`、`AndroidAppBuilder`、`OhosAppBuilder`）都可用。

## 各平台支持情况

✅ 已实现；— 未实现，属性返回 `IsSupported == false` 的占位服务（调用返回 `null` / `false` / `Unsupported`，不抛异常）。

| 服务 | Windows | macOS | Linux X11 | Linux Wayland | Linux GTK 宿主 | Browser | iOS / Android / HarmonyOS |
|---|---|---|---|---|---|---|---|
| `Clipboard` 文本 / HTML | ✅ | ✅ | ✅ | ✅ | — | ✅ | ✅ |
| `Clipboard` 图片 | ✅ | ✅ | ✅ | — | — | ✅ | — |
| `Clipboard` 文件 | ✅ | ✅ | ✅ | — | — | — | — |
| `Clipboard` 自定义格式 | ✅ | ✅ | ✅ | ✅ | — | — | — |
| `StorageProvider` | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ iOS / Android；HarmonyOS 选择结果尚不回传，返回空结果 |
| `Launcher` | ✅ | ✅ | ✅ | ✅ | — | ✅ | ✅ |
| `Launcher.RevealAsync` | ✅ 资源管理器选中 | ✅ Finder 选中 | ✅ FileManager1，退回打开父目录 | ✅（同左） | — | — | — |
| `DialogService` | ✅ MessageBox | ✅ NSAlert（有窗口时为 sheet） | ✅ zenity / kdialog | ✅（同左） | ✅（同左） | ✅ alert / confirm | ✅ iOS UIAlertController、Android AlertDialog、HarmonyOS showDialog |
| `NotificationService` | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| `Screens` | ✅ | ✅ | ✅ | ✅ | — | ✅ | ✅ |
| `PlatformSettings` | ✅ | ✅ | ✅ XSETTINGS | ✅ portal Settings（含变更事件） | — | ✅ | ✅ |
| `TrayIconProvider` | ✅ | ✅ | ✅ | ✅ | ✅ | — | HarmonyOS PC / 2-in-1 ✅（托盘状态交给 ArkTS 页面渲染）；iOS / Android — |
| `GlobalHotKeyService` | ✅ | ✅ | ✅ XGrabKey | ✅ portal GlobalShortcuts | ✅ portal GlobalShortcuts | — | — |
| `AppPaths` | ✅ | ✅ | ✅ | ✅ | ✅ | ✅（虚拟文件系统） | ✅ |
| `IShareService`（`Platform.Share`） | ✅ DataTransferManager（文本、链接） | ✅ NSSharingServicePicker | ✅ portal Email，退回 xdg-email | ✅（同左） | ✅（同左） | ✅ Web Share（文本、链接） | ✅ |
| `IHapticsService`（`Platform.Haptics`） | — | — | — | — | — | — | ✅ |

说明：

- **Wayland**：剪贴板按 MIME 收发（文本、`text/html` 与任意自定义 MIME）；`Launcher` 先用 `xdg-open`，非文件 URI 失败时退回
  portal `OpenURI`；光标用 `wp_cursor_shape_v1`（合成器不支持时保持默认箭头）；外观设置通过 portal `Settings` 读取并订阅
  `SettingChanged`（深色模式、强调色、高对比度、动画开关）。设置 `AWAUI_NO_PORTAL=1` 可跳过 portal。
- **全局快捷键（Wayland / GTK）**：portal 会弹出由桌面环境控制的授权对话框；用户拒绝或桌面不实现 GlobalShortcuts 时注册失败。
- **Linux 托盘**（X11 / Wayland / GTK 共用）：StatusNotifierItem + DBusMenu，经会话总线上的 `org.kde.StatusNotifierWatcher` 注册（KDE Plasma 自带；GNOME 需要 AppIndicator 扩展）。先申请 `org.kde.StatusNotifierItem-<pid>-<n>` 名字，申请不到时（例如 Flatpak 沙箱没有 `--own-name=org.kde.*` 权限）改用连接的唯一名注册，沙箱里只需要 `--talk-name=org.kde.StatusNotifierWatcher`。
- **托盘右键**：设置了 `TrayIcon.Menu` 时弹出原生菜单；`Menu` 为 `null` 时触发 `ContextRequested`，应用可以显示自绘的菜单。Linux 上此时 SNI 的 `Menu` 属性改报 `/NO_DBUSMENU`（切换时发 `NewMenu`），KDE Plasma 等面板才会调用 `ContextMenu`；Plasma 上用户右键过之后再设置 `Menu`，面板会立刻弹出一次该菜单（Plasma 自身的行为），所以尽量不要在运行中从自绘菜单切换到原生菜单；GNOME 的 AppIndicator 扩展不通知右键，且会隐藏 `/NO_DBUSMENU` 的图标，所以在 GNOME / Unity 上保持 `/MenuBar`，`ContextRequested` 不会触发，请同时提供 `Clicked`（在 GNOME 上是双击）或窗口内的入口。HarmonyOS 的托盘由 ArkTS 页面自行渲染，不触发此事件。
- **Linux 消息框**依赖 `zenity` 或 `kdialog`（KDE 会话优先 kdialog）；两者都没有时 `IsSupported == false`。
- **自定义剪贴板格式**：格式名在 Windows 上是注册的剪贴板格式名，在 macOS 上是 UTI / pasteboard 类型，在 X11 / Wayland 上是
  目标原子 / MIME 类型；建议统一用 `application/x-<应用>-<类型>` 形式。
- **macOS 消息框**：默认按钮文字取 AppKit 自己的字符串表，与系统面板同一种语言——跟随应用声明的本地化（`CFBundleLocalizations` / `*.lproj`）与用户的语言偏好，例如声明了 `zh-Hans` 的应用为「是 / 否 / 取消」「好 / 取消」，没有 `.app` 包或只有英文的程序为英文。是 / 否所在的表不是公开 API，某个系统版本缺少时改用共享内置表（与移动端同一份），整对替换，不与系统的好 / 取消混成两种语言。
- **移动端消息框**：iOS 用 `UIAlertController`，Android 用 `AlertDialog`（好 / 取消取系统本地化字符串，是 / 否系统没有可用的本地化版本，按界面语言取共享内置表，未收录的语言为英文；返回键或点外部关闭时，有取消按钮记为 `Cancel`，否则为 `None`）。HarmonyOS 经宿主桥调用 ArkTS `UIContext.getPromptAction().showDialog`：确认按钮在最右，破坏性确认按钮用警示色，默认按钮文字由宿主按系统语言填写，返回手势或点遮罩关闭的结果同 Android；`showDialog` 不能由代码关闭，取消 `CancellationToken` 会立即结束等待，但对话框留到用户关闭；没有 `Kind` 图标。
- **HarmonyOS 宿主服务**：消息框、剪贴板、分享、`Launcher`、触觉反馈、系统栏、系统通知与托盘都要 ArkTS 宿主配合。`awaui-harmony-app` 模板的 `App/` 与 `src/Mobile/AwAUI.HarmonyOS/HostShell` 是同一份 NAPI / ArkTS 代码，把回调表 `OhosHostCallbacks*` 传给 `awaui_ohos_app_init`；入口把它交给 `OhosAppBuilder.Init(…, callbacks, …)`，平台经 `OhosHostCallbacksBridge` 使用这些服务，无需额外配置。只传唤醒回调的 `Init(…, wakeup, …)` 重载用于只做渲染的最小宿主，此时 `DialogService.IsSupported` 与 `Share.IsSupported` 为 false，剪贴板与分享返回 `null` / `false`。若使用纯 OpenHarmony SDK（不含 HMS `@hms.collaboration.systemShare`）但仍需保留其余宿主服务，可在自定义宿主的 `EntryAbility.ets` 中删除 `@hms.collaboration.systemShare` 导入和 `registerHostHandlers` 的 `share` 回调（`HostHandlers.share` 为可选，未注册时 NAPI 自动将 `OhosHostCallbacks.Share` 置空，C# 侧 `Share.IsSupported` 与 `ShareAsync` 返回 `false`），并按纯 OpenHarmony SDK 调整 `build-profile.json5` 以及核对 `module.json5` 的 `deviceTypes`（部分纯 OpenHarmony SDK 不提供 `phone` 的系统能力定义，按本机 SDK SysCap 将 `"phone"` 改为 `"default"`）。默认宿主通过带请求号的 `hostRequest` 和 `onHostRequestResult` 读写文本及 HTML、清空剪贴板。写入 HTML 会同时提供纯文本。模板未声明受限的 `ohos.permission.READ_PASTEBOARD` 权限，系统拒绝读取时返回 `null`。文件和目录可通过 `Launcher.LaunchFileAsync` 和 `LaunchFolderAsync` 交给系统应用打开，目录需要支持 `inode/directory` 的处理程序。
- **HarmonyOS 文件选择**支持单选、多选、另存和选目录。模板通过 `DocumentViewPicker` 返回本次获准访问的本地路径，C# 端可使用 `StorageFile` 读写或用 `StorageFolder` 枚举子项。取消返回 `PickerStatus.Cancelled`，系统调用错误返回 `PickerStatus.Failed`，错误码见 `Error`。请在当前授权有效期内使用结果，保存路径不会延长授权。
- **移动端分享文件**：iOS 按路径直接交给 `UIActivityViewController`。Android 的分享目标只能读 `content://` URI：`content://` 路径（如文件选择器的结果）原样分享；应用缓存、文件、外部缓存、外部文件目录（`Context.CacheDir` / `FilesDir` / `ExternalCacheDir` / `GetExternalFilesDir(null)`，`Path.GetTempPath()` 与 `LocalApplicationData` 都在其中）下的普通路径或 `file://` URI 经 AwAUI 自带的只读 `AwAUIFileProvider`（授权名 `<applicationId>.awaui.fileprovider`，不导出，清单条目在构建应用时自动并入，不需要 AndroidX，也不会与应用自己的 FileProvider 冲突）转成 `content://` URI；其他位置的文件（以及没有路径、只能 `OpenReadAsync` 的文件）先复制到缓存目录的 `awaui-share/` 再分享，超过一天的副本在下次分享时清理。目标通过 `FLAG_GRANT_READ_URI_PERMISSION` 与 `ClipData` 获得只读临时授权。多个文件用 `ACTION_SEND_MULTIPLE`；Intent 类型按扩展名推断（全部相同取该类型，主类型相同取 `image/*` 这类通配，否则 `*/*`，未知扩展名为 `*/*`）；文本与链接放进 `EXTRA_TEXT`。任何一个文件不存在或无法读取、复制时不弹面板，返回 false。
- **桌面分享**：macOS 在当前窗口顶部弹出系统分享菜单；Windows 10+ 在活动窗口上打开系统分享面板（WinRT `DataTransferManager`），只分享文本与链接，附带的文件会被忽略，只有文件时返回 false；没有标题时依次取链接主机名、正文第一行。Linux（X11 / Wayland / GTK 宿主）没有通用分享面板，分享映射为撰写邮件：优先 xdg-desktop-portal 的 `org.freedesktop.portal.Email`（标题 → 主题，没有标题时同样依次取链接主机名、正文第一行、第一个附件的文件名；文本在前、链接单独一行作为正文；文件以只读 fd 经 `attachment_fds` 传递；父窗口取活动窗口的 `x11:` / `wayland:` 句柄），portal 或其 Email 接口不可用、或总线不支持传 fd 而请求带文件时，运行 xdg-utils 的 `xdg-email`（附件按路径传递）；两者都没有时 `IsSupported` 为 false。portal 响应 0 返回 true，用户取消（1）或其他结束（2）返回 false，portal 已接受的请求不再退回 xdg-email；xdg-email 退出码 0 返回 true，这只表示邮件程序已启动，无法得知用户是否真的发送（10 秒内未退出也视为已启动）。设置 `AWAUI_NO_PORTAL=1` 时只用 xdg-email。Flatpak 与 Snap 沙箱里，应用私有路径（例如沙箱的 `/tmp`，即 `Path.GetTempPath()`；snap 的 `/tmp` 同样是私有的）下的附件在宿主上不存在，portal 由 fd 反查不到文件，以 `InvalidArgument`（"Invalid attachment fd passed"）拒绝请求；这时把附件复制到沙箱内外路径相同、应用可写的目录——Flatpak 为应用缓存目录 `$XDG_CACHE_HOME`（即 `~/.var/app/<应用 id>/cache`），snap（`snap run` 设置了 `$SNAP`）为 `$SNAP_USER_COMMON`（即 `~/snap/<快照名>/common`，严格约束的 snap 不能写 `~/.cache` 这类隐藏目录）——的 `awaui-share/` 下，再经 portal 发送一次，副本留给邮件程序读取，超过一天的在下次复制时清理。xdg-desktop-portal 经 `snap routine portal-info` 识别 snap 应用，快照没有桌面文件（`meta/gui/<应用>.desktop`）时 portal 以 AccessDenied（"Key file does not have key “DesktopFile” in group “Snap Info”"）拒绝一切请求，`ShareAsync` 返回 false，所以以 snap 分发的应用要带桌面文件。邮件程序实际收到什么取决于 portal 后端与 xdg-utils，在真实桌面上观察到的第三方行为：xdg-desktop-portal-gtk（GNOME 等桌面的 Email 后端）把附件写进 `mailto:` URI 的 `attachment=` 参数，Thunderbird 忽略 `mailto:` 里的附件，所以 GNOME + Thunderbird 经 portal 分享只有主题与正文（Evolution 能收到附件）；KDE 上的 xdg-email 在没有 KDE 邮件配置（`emaildefaults`）时用 `kde-open` 打开带 `attach=` 的 `mailto:`，Thunderbird 同样丢掉附件；xdg-desktop-portal-kde 6.3 及更早版本在撰写窗口成功打开后回应 1（取消），此时 `ShareAsync` 返回 false，Plasma 6.4 起回应 0（在 portal-kde 6.7.6 上确认返回 true）；Flatpak 运行时（org.freedesktop.Platform）自带的 `xdg-email` 是 flatpak-xdg-utils 的实现，同样转发给 Email portal，它拒绝含非 ASCII 字符的参数（"Invalid byte sequence in conversion input"）并以 1 退出，所以沙箱里设置 `AWAUI_NO_PORTAL=1` 时，主题或正文含非 ASCII 字符的分享返回 false；snap 里的 `xdg-email` 来自基础快照（core24），只是 `snapctl user-open` 的垫片，不认 `--subject` / `--body` / `--attach` 并以 1 退出，所以 snap 里设置 `AWAUI_NO_PORTAL=1`（或没有 Email portal）时分享返回 false；KMail（24.12 与 26.04 上观察到）先对整个 `mailto:` URI 做百分号解码再拆查询参数，portal-kde 与 xdg-email 都把正文里的 `&`、`=` 正确编码为 `%26`、`%3D`，但正文中含 `&键=值` 的部分（例如链接 `https://example.com/?a=1&b=2` 的 `&b=2`）会被当成新参数截掉，主题与附件不受影响；Evolution 对 `~/.var/app/` 下（隐藏目录）的附件显示“隐藏文件”提醒。浏览器的 Web Share 需要安全上下文和用户手势。

Linux 在 Wayland 可用时默认使用 Wayland 后端；合成器不提供服务端窗口装饰（例如 GNOME）且有 XWayland 时回退到 X11。用 `AWAUI_LINUX_BACKEND=wayland` 或 `x11` 显式指定。GTK 后端的定位是**嵌入宿主**，不是第三个通用 Linux 后端：只在 Wayland 上需要承载 WebKitGTK 等 GTK 原生控件时使用（`UseWebView()` 检测到 Wayland 会自动切换，`AWAUI_LINUX_BACKEND` 显式指定时不切换），也可以用 `UsePlatform(new GtkPlatform())` 手动选择。它与 Wayland / X11 共用 Linux 共享层的文件选择、通知、托盘、全局快捷键（portal）、消息框与分享（Email portal），但不提供剪贴板、Launcher、屏幕信息和系统设置。新能力优先加在 Wayland / X11 与共享层上，GTK 只补嵌入所需的部分。

运行时验证范围：Linux 的 AT-SPI 与托盘（SNI + DBusMenu）在 `build/linux-runtime/` 的 Docker 环境中对 X11 与 Wayland 验证；真实桌面宿主用 `build/linux-runtime/run.sh --desktop "kde gnome kde-fedora"` 验证：Debian 13 容器里的 KDE Plasma 6.3（plasmashell 系统托盘，kwin_x11 与嵌套在 Xvfb 里的 kwin_wayland）与 GNOME Shell 48 + AppIndicator 扩展（X11 与嵌套 Wayland 会话），以及 Fedora 43 容器里的 KDE Plasma 6.7（kwin_x11 与嵌套 kwin_wayland）上，X11、Wayland 与 GTK 宿主后端（`--probe-backend gtk`，即 `UsePlatform(new GtkPlatform())`；GTK 4.18，Debian 的 KDE 与 GNOME 会话里另以 GTK 3.24 运行，GNOME 上用 `--probe-backend gtk3` 只对探针进程屏蔽 GTK 4，GNOME Shell 照常使用 GTK 4）的托盘图标都显示在面板上，经 xdotool 的真实点击触发 Activate，面板绘制的菜单显示标签、勾选与不可用状态，选择菜单项（包括运行中新增的项）都回到应用的回调；分享经真实的 xdg-desktop-portal 1.20（-kde 6.3.5 / 6.7.6、-gtk 1.15.3）与 xdg-email（xdg-utils 1.2.1）打开 Thunderbird（153 ESR / 158）与 Evolution（3.56 / 3.58）的撰写窗口，KDE 上另用 `run.sh --desktop "kde kde-fedora" --kmail` 以 KMail（24.12.3 / 26.04.3，Akonadi 用 SQLite 存储，预置一个身份）为 mailto 默认程序，经 portal-kde 与 xdg-email 打开它的撰写窗口，主题、正文与附件经 AT-SPI 读出核对，portal-kde 6.7.6 上 `ShareAsync` 返回 true（第三方的限制见上文「桌面分享」）。Flatpak 沙箱用 `run.sh --desktop "kde gnome kde-fedora" --flatpak` 验证：探针打成 org.freedesktop.Platform 26.08 上的最小 Flatpak（Flatpak 1.16.6，只给显示、DRI 与 `--talk-name=org.kde.StatusNotifierWatcher` 权限，文件系统不开放），在上述三个桌面的 X11 与 Wayland 会话里，托盘以唯一名注册后显示在面板上并可操作，分享经 Email portal 以 fd 传附件（沙箱 `/tmp` 下的附件先被 portal 拒绝，复制到应用缓存目录后重试）打开 Thunderbird 与 Evolution 的撰写窗口（容器放宽 seccomp / systempaths 并加 CAP_SYS_ADMIN、CAP_NET_ADMIN，bubblewrap 才能创建命名空间）。Snap 沙箱用 `run.sh --desktop "gnome kde" --snap` 验证：容器以 systemd 为 PID 1 运行 snapd 2.78，探针打成基础快照 core24 上 `confinement: strict` 的最小 snap（desktop / desktop-legacy / x11 / wayland / unity7 / opengl 接口，带桌面文件，`snap install --dangerous`），在 Debian 13 的 GNOME Shell 48 与 KDE Plasma 6.3 的 X11 与 Wayland 会话里，托盘显示在面板上并可操作；xdg-desktop-portal 经 `snap routine portal-info` 把探针识别为 snap 应用，分享经 Email portal 以 fd 传附件（snap 私有 `/tmp` 下的附件先被 portal 拒绝，复制到 `$SNAP_USER_COMMON` 后重试）打开 Thunderbird 与 Evolution 的撰写窗口。容器内核（Docker Desktop 的 LinuxKit）没有 AppArmor，snapd 报告 partial 约束：mount 命名空间、私有 `/tmp`、seccomp 与 cgroup 跟踪生效，AppArmor 负责的 D-Bus 与文件访问规则不生效。iOS 与 Android 的消息框、分享、剪贴板、触觉反馈与打开链接在模拟器上用 `samples/MobileServices` 验证，Android 覆盖 API 24、26、28、29 与 35（arm64 Google APIs 模拟器，含经 `AwAUIFileProvider` 分享文件）。尚未在真实环境中验证：HarmonyOS 真机、真实硬件上的 KDE / GNOME 会话（容器里的 Wayland 合成器是嵌套运行的）、启用 AppArmor 的系统（例如 Ubuntu 主机）上的 Snap 约束（容器内核没有 AppArmor，snap 的 D-Bus 名字与文件访问规则没有经过检验）、Fedora 上的 Snap、以 snap 安装的邮件程序（例如 Ubuntu 默认的 Thunderbird snap）、Thunderbird / Evolution / KMail 以外的邮件客户端；沙箱里经 `xdg-email` 的回退只观察到失败（Flatpak 运行时的实现拒绝非 ASCII 参数，core24 的是 `snapctl user-open` 垫片）。

`NotificationRequest`、`NotificationPermission` 等类型的完整成员见 `src/AwAUI.Platform/Notifications.cs`。
