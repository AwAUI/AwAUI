using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using AwAUI.Platform;

namespace AwAUI.HarmonyOS;

/// <summary>鸿蒙软键盘激活配置（通过宿主桥传递给 ArkTS <c>@ohos.inputMethod</c>）。</summary>
public readonly struct OhosSoftKeyboardConfig
{
    public OhosSoftKeyboardConfig(
        OhosKeyboardType keyboardType,
        OhosEnterKeyType enterKeyType,
        TextInputOptions options,
        Rect cursorRect)
    {
        KeyboardType = keyboardType;
        EnterKeyType = enterKeyType;
        Options = options;
        CursorRect = cursorRect;
    }

    public OhosKeyboardType KeyboardType { get; }
    public OhosEnterKeyType EnterKeyType { get; }
    public TextInputOptions Options { get; }
    public Rect CursorRect { get; }
}

/// <summary>鸿蒙文本上下文菜单请求（通过宿主桥显示 ArkUI 浮动复制/粘贴菜单）。</summary>
public readonly struct OhosTextEditMenuRequest
{
    public OhosTextEditMenuRequest(Rect anchor, bool canCut, bool canCopy, bool canPaste, bool canSelectAll)
    {
        Anchor = anchor;
        CanCut = canCut;
        CanCopy = canCopy;
        CanPaste = canPaste;
        CanSelectAll = canSelectAll;
    }

    public Rect Anchor { get; }
    public bool CanCut { get; }
    public bool CanCopy { get; }
    public bool CanPaste { get; }
    public bool CanSelectAll { get; }
}

/// <summary>鸿蒙系统栏外观与可见性请求（通过宿主桥映射到 ArkTS <c>window.Window.setWindowSystemBarProperties</c>）。</summary>
public readonly struct OhosSystemBarsState
{
    public OhosSystemBarsState(
        SystemBarStyle statusBarStyle,
        SystemBarStyle navigationBarStyle,
        bool isStatusBarVisible,
        bool isNavigationBarVisible)
    {
        StatusBarStyle = statusBarStyle;
        NavigationBarStyle = navigationBarStyle;
        IsStatusBarVisible = isStatusBarVisible;
        IsNavigationBarVisible = isNavigationBarVisible;
    }

    public SystemBarStyle StatusBarStyle { get; }
    public SystemBarStyle NavigationBarStyle { get; }
    public bool IsStatusBarVisible { get; }
    public bool IsNavigationBarVisible { get; }
}

/// <summary>
/// HarmonyOS / OpenHarmony ArkTS/NAPI 宿主桥抽象基类（遵守 AwAUI 架构规范：公开扩展点使用抽象类而非接口）。
/// <para>
/// NDK 原生层无法直接访问的 ArkTS Kit 能力（剪贴板 <c>@ohos.pasteboard</c>、文件选择器 <c>@ohos.file.picker</c>、
/// 链接拉起 <c>UIAbilityContext.openLink</c>、软键盘 <c>@ohos.inputMethod</c>、系统分享 <c>systemShare</c>、
/// 震动 <c>@ohos.vibrator</c> 与系统栏设置）均通过本桥路由到 ArkTS 宿主，同时在桌面单元测试中可直接派生替身实现。
/// </para>
/// </summary>
public abstract class OhosHostBridge
{
    /// <summary>为 true 时跳过 <c>OH_NativeVSync</c>，改为调用 <see cref="RequestVSync"/> 由宿主主线程（例如 ArkTS DisplaySync 或 uv_async）驱动帧钟。</summary>
    public virtual bool PreferHostVSync => false;

    /// <summary>请求唤醒鸿蒙主线程消息循环（例如 NAPI <c>uv_async_send</c>），使宿主尽快调用 <see cref="OhosPlatform.DrainDispatcher"/>。</summary>
    public virtual void RequestWakeup() { }

    /// <summary>请求下一帧 VSync（当 <c>libnative_vsync.so</c> 不可用或由 ArkTS DisplaySync 驱动时使用）。</summary>
    public virtual void RequestVSync() { }

    /// <summary>请求退出当前 UIAbility（对应 <c>UIAbilityContext.terminateSelf()</c>）。</summary>
    public virtual void ExitApplication() { }

    /// <summary>设置窗口标题（平板/2-in-1 自由多窗模式）。</summary>
    public virtual void SetWindowTitle(string title) { }

    /// <summary>切换沉浸式全屏状态。</summary>
    public virtual void SetFullScreen(bool fullScreen) { }

    /// <summary>应用状态栏/导航栏前景色与可见性。</summary>
    public virtual void ApplySystemBars(OhosSystemBarsState state) { }

    /// <summary>弹出或更新软键盘配置。</summary>
    public virtual void ShowSoftKeyboard(OhosSoftKeyboardConfig config) { }

    /// <summary>隐藏软键盘。</summary>
    public virtual void HideSoftKeyboard() { }

    /// <summary>更新当前输入光标矩形（逻辑像素），用于系统 IME 候选框与编辑菜单定位。</summary>
    public virtual void UpdateCursorRect(Rect cursorRect) { }

    /// <summary>显示文本长按编辑菜单（剪切/复制/粘贴/全选）。</summary>
    public virtual void ShowTextEditMenu(OhosTextEditMenuRequest request) { }

    /// <summary>隐藏文本编辑菜单。</summary>
    public virtual void HideTextEditMenu() { }

    /// <summary>从系统剪贴板读取纯文本。</summary>
    public virtual Task<string?> GetClipboardTextAsync() => Task.FromResult<string?>(null);

    /// <summary>向系统剪贴板写入纯文本。</summary>
    public virtual Task<bool> SetClipboardTextAsync(string text) => Task.FromResult(false);

    /// <summary>从系统剪贴板读取 HTML 片段。</summary>
    public virtual Task<string?> GetClipboardHtmlAsync() => Task.FromResult<string?>(null);

    /// <summary>向系统剪贴板写入 HTML 片段。</summary>
    public virtual Task<bool> SetClipboardHtmlAsync(string html) => Task.FromResult(false);

    /// <summary>清空系统剪贴板。</summary>
    public virtual Task<bool> ClearClipboardAsync() => Task.FromResult(false);

    /// <summary>拉起系统文件选择器（<c>DocumentViewPicker.select</c>）。</summary>
    public virtual Task<IReadOnlyList<StorageFile>> OpenFilesAsync(FilePickerOptions options) =>
        Task.FromResult<IReadOnlyList<StorageFile>>(Array.Empty<StorageFile>());

    /// <summary>拉起系统保存文件选择器（<c>DocumentViewPicker.save</c>）。</summary>
    public virtual Task<StorageFile?> SaveFileAsync(FilePickerOptions options) =>
        Task.FromResult<StorageFile?>(null);

    /// <summary>拉起系统目录选择器。</summary>
    public virtual Task<StorageFolder?> OpenFolderAsync(FilePickerOptions options) =>
        Task.FromResult<StorageFolder?>(null);

    /// <summary>使用系统默认应用打开已校验的 URI（<c>UIAbilityContext.openLink</c>）。</summary>
    public virtual Task<bool> LaunchUriAsync(Uri uri) => Task.FromResult(false);

    /// <summary>使用系统默认应用打开文件。</summary>
    public virtual Task<bool> LaunchFileAsync(StorageFile file) => Task.FromResult(false);

    /// <summary>使用文件管理器打开目录。</summary>
    public virtual Task<bool> LaunchFolderAsync(StorageFolder folder) => Task.FromResult(false);

    /// <summary>触发触觉反馈（<c>@ohos.vibrator</c>）。</summary>
    public virtual void PerformHaptics(HapticFeedbackKind kind) { }

    /// <summary>拉起系统分享面板（<c>systemShare.ShareController</c>）。</summary>
    public virtual Task<bool> ShareAsync(ShareRequest request) => Task.FromResult(false);

    /// <summary>屏幕朗读播报（无障碍 LiveRegion 通知）。</summary>
    public virtual void AnnounceAccessibility(string text, bool assertive) { }

    /// <summary>通知 ArkUI 无障碍树已更新。</summary>
    public virtual void NotifyAccessibilityTreeChanged() { }
}

/// <summary>默认空操作宿主桥（提供内存剪贴板回退，适合纯 NDK 最小启动或离线测试）。</summary>
public sealed class DefaultOhosHostBridge : OhosHostBridge
{
    readonly object _clipboardLock = new();
    string? _text;
    string? _html;

    public override Task<string?> GetClipboardTextAsync()
    {
        lock (_clipboardLock) return Task.FromResult(_text);
    }

    public override Task<bool> SetClipboardTextAsync(string text)
    {
        lock (_clipboardLock)
        {
            _text = text;
            _html = null;
        }
        return Task.FromResult(true);
    }

    public override Task<string?> GetClipboardHtmlAsync()
    {
        lock (_clipboardLock) return Task.FromResult(_html);
    }

    public override Task<bool> SetClipboardHtmlAsync(string html)
    {
        lock (_clipboardLock)
        {
            _html = html;
            _text = html;
        }
        return Task.FromResult(true);
    }

    public override Task<bool> ClearClipboardAsync()
    {
        lock (_clipboardLock)
        {
            _text = null;
            _html = null;
        }
        return Task.FromResult(true);
    }
}

/// <summary>基于 HarmonyOS 沙箱路径或自定义流委托的 <see cref="StorageFile"/> 实现。</summary>
public sealed class OhosStorageFile : StorageFile
{
    readonly Func<Task<Stream>>? _openRead;
    readonly Func<Task<Stream>>? _openWrite;
    readonly Func<Task<long>>? _getSize;

    public OhosStorageFile(
        string path,
        string? name = null,
        Func<Task<Stream>>? openRead = null,
        Func<Task<Stream>>? openWrite = null,
        Func<Task<long>>? getSize = null)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Path cannot be empty.", nameof(path));
        Path = path;
        Name = string.IsNullOrEmpty(name) ? System.IO.Path.GetFileName(path) : name;
        _openRead = openRead;
        _openWrite = openWrite;
        _getSize = getSize;
    }

    public override string Name { get; }
    public override string Path { get; }

    public override Task<Stream> OpenReadAsync()
    {
        if (_openRead is not null) return _openRead();
        return Task.FromResult<Stream>(File.OpenRead(Path));
    }

    public override Task<Stream> OpenWriteAsync()
    {
        if (_openWrite is not null) return _openWrite();
        return Task.FromResult<Stream>(File.Create(Path));
    }

    public override Task<long> GetSizeAsync()
    {
        if (_getSize is not null) return _getSize();
        try
        {
            var info = new FileInfo(Path);
            return Task.FromResult(info.Exists ? info.Length : -1L);
        }
        catch
        {
            return Task.FromResult(-1L);
        }
    }
}

/// <summary>基于 HarmonyOS 沙箱目录路径的 <see cref="StorageFolder"/> 实现。</summary>
public sealed class OhosStorageFolder : StorageFolder
{
    public OhosStorageFolder(string path, string? name = null)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Path cannot be empty.", nameof(path));
        Path = path;
        Name = string.IsNullOrEmpty(name)
            ? System.IO.Path.GetFileName(path.TrimEnd('/', '\\'))
            : name;
    }

    public override string Name { get; }
    public override string Path { get; }

    public override Task<IReadOnlyList<StorageFile>> GetFilesAsync()
    {
        if (!Directory.Exists(Path))
            return Task.FromResult<IReadOnlyList<StorageFile>>(Array.Empty<StorageFile>());

        var result = new List<StorageFile>();
        foreach (string file in Directory.EnumerateFiles(Path))
            result.Add(new OhosStorageFile(file));
        return Task.FromResult<IReadOnlyList<StorageFile>>(result);
    }

    public override Task<IReadOnlyList<StorageFolder>> GetFoldersAsync()
    {
        if (!Directory.Exists(Path))
            return Task.FromResult<IReadOnlyList<StorageFolder>>(Array.Empty<StorageFolder>());

        var result = new List<StorageFolder>();
        foreach (string dir in Directory.EnumerateDirectories(Path))
            result.Add(new OhosStorageFolder(dir));
        return Task.FromResult<IReadOnlyList<StorageFolder>>(result);
    }
}
