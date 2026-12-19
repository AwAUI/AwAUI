# 平台服务参考

AwAUI 把文件选择器、剪贴板、打开链接、通知等系统能力封装成平台无关的抽象类（`AwAUI.Platform` 程序集），
每个平台后端提供自己的实现。应用代码只面向这些抽象类编程。

> 本页描述当前代码的实际状态。获取方式在后续版本会收敛到统一入口（见架构评审报告第 3 阶段），届时这里会同步更新。

## 从哪里拿到服务

优先从**窗口**取：窗口级实例会把对话框挂到正确的父窗口上。

| 位置 | 写法 |
|---|---|
| 组件里（`.awaui` 或 C# 组件） | `Root?.StorageProvider`、`Root?.Launcher`；其他服务用 `Root?.Host?.Window.Clipboard` 等 |
| 持有 `Window` 时 | `window.StorageProvider`、`window.Launcher`、`window.Notifications`、`window.Screens`、`window.MenuBar`、`window.PlatformSettings` |
| 持有平台后端时 | `platform.Clipboard`、`platform.StorageProvider`、`platform.Launcher`、`platform.Notifications`、`platform.Screens`，或 `platform.GetService<T>()` |
| 应用级存储 | `DesktopServices.Preferences`、`DesktopServices.SecureStorage`、`DesktopServices.Activation` |

所有服务属性都可能返回 `null`，表示当前平台没有实现。调用前要判空。

## 文件选择器 `StorageProvider`

```csharp
var storage = Root?.StorageProvider;
if (storage is null) return;

var options = new FilePickerOptions { Title = "打开文档", AllowMultiple = true };
var text = new FilePickerFileType("文本文件");
text.Patterns.Add("*.txt");
text.Patterns.Add("*.md");
options.FileTypes.Add(text);

IReadOnlyList<StorageFile> files = await storage.OpenFilesAsync(options);
foreach (var file in files)
{
    await using var stream = await file.OpenReadAsync();
    // ...
}

StorageFile? target = await storage.SaveFileAsync(new FilePickerOptions { SuggestedFileName = "note.md" });
StorageFolder? folder = await storage.OpenFolderAsync(new FilePickerOptions { Title = "选择文件夹" });
```

- 用户取消时 `OpenFilesAsync` 返回空列表，`SaveFileAsync` / `OpenFolderAsync` 返回 `null`。
- 在部分平台上 `await` 之后不在 UI 线程（结果在线程池上完成），更新界面前请通过窗口的调度器切回 UI 线程。
- Linux 依次尝试 xdg-desktop-portal、zenity、kdialog；三者都不可用时返回空结果，不会抛异常。

## 剪贴板 `Clipboard`

```csharp
var clipboard = Root?.Host?.Window.Clipboard;
if (clipboard is not null)
{
    await clipboard.SetTextAsync("Hello");
    string? text = await clipboard.GetTextAsync();
}
```

文本是所有平台都支持的格式。`GetHtmlAsync` / `SetHtmlAsync`、`GetImageAsync` / `SetImageAsync`、`GetFilesAsync` / `SetFilesAsync`
在不支持的平台上返回 `null` / `false`。

## 打开链接与文件 `Launcher`

```csharp
if (Root?.Launcher is { } launcher)
    await launcher.LaunchUriAsync(new Uri("https://example.com"));
```

`LaunchFileAsync` / `LaunchFolderAsync` 用系统默认程序打开文件或文件夹。

## 通知 `NotificationService`

```csharp
if (window.Notifications is { } notifications
    && await notifications.RequestPermissionAsync() == NotificationPermission.Granted)
{
    await notifications.ShowAsync(new NotificationRequest { Title = "完成", Body = "导出已完成" });
}
```

## 各平台支持情况

✅ 已实现，— 当前返回 `null`。

| 服务 | Windows | macOS | Linux X11 | Linux Wayland | Linux GTK 宿主 | Browser |
|---|---|---|---|---|---|---|
| `Clipboard` | ✅ | ✅ | ✅ | ✅（仅文本） | — | ✅ |
| `StorageProvider` | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| `Launcher` | ✅ | ✅ | ✅ | — | — | ✅ |
| `NotificationService` | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| `Screens` | ✅ | ✅ | ✅ | ✅ | — | ✅ |
| `PlatformSettings` | ✅ | ✅ | — | — | — | ✅ |
| `TrayIconProvider` | ✅ | ✅ | ✅ | ✅ | ✅ | — |
| `GlobalHotKeyService` | ✅ | ✅ | ✅（Linux 上不支持注册） | ✅（同左） | ✅（同左） | — |

Linux 在 Wayland 可用时默认使用 Wayland 后端；合成器不提供服务端窗口装饰（例如 GNOME）且有 XWayland 时回退到 X11。用 `AWAUI_LINUX_BACKEND=wayland` 或 `x11` 显式指定。GTK 宿主只在 Wayland 上承载 WebKitGTK 等原生控件时使用。

`NotificationRequest`、`NotificationPermission` 等类型的完整成员见 `src/AwAUI.Platform/Notifications.cs`。
