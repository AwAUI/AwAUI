using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace AwAUI.Platform;

/// <summary>移动端触觉反馈类型。</summary>
public enum HapticFeedbackKind
{
    /// <summary>轻触反馈（普通点击、切换）。</summary>
    Light,

    /// <summary>中等冲击反馈。</summary>
    Medium,

    /// <summary>较强冲击反馈（长按、重要操作）。</summary>
    Heavy,

    /// <summary>选择项变化反馈（滚轮选择器、刻度滑动）。</summary>
    Selection,

    /// <summary>成功提示反馈。</summary>
    Success,

    /// <summary>警告提示反馈。</summary>
    Warning,

    /// <summary>错误提示反馈。</summary>
    Error,
}

/// <summary>
/// 平台触觉反馈服务（Android <c>HapticFeedbackConstants / VibrationEffect</c>、iOS <c>UIFeedbackGenerator</c>）。
/// 经 <see cref="PlatformBackend.GetService{T}"/> 或 <see cref="WindowImpl.GetFeature{T}"/> 查询。
/// </summary>
public interface IHapticsService
{
    /// <summary>平台是否真正提供触觉反馈。</summary>
    bool IsSupported => true;

    /// <summary>触发一次触觉反馈；设备不支持或系统禁用触觉时静默忽略。</summary>
    void Perform(HapticFeedbackKind kind);
}

/// <summary>系统分享面板（Android Sharesheet / iOS <c>UIActivityViewController</c>）的分享负载。</summary>
public sealed class ShareRequest
{
    /// <summary>可选标题（分享面板标题或邮件主题）。</summary>
    public string? Title { get; set; }

    /// <summary>可选纯文本内容。</summary>
    public string? Text { get; set; }

    /// <summary>可选链接 URI。</summary>
    public Uri? Uri { get; set; }

    /// <summary>可选待分享文件列表。</summary>
    public IReadOnlyList<StorageFile> Files { get; set; } = Array.Empty<StorageFile>();

    /// <summary>是否没有任何可分享内容。</summary>
    public bool IsEmpty => string.IsNullOrEmpty(Text) && Uri is null && Files.Count == 0;
}

/// <summary>
/// 系统原生分享服务（Android <c>Intent.ActionSend</c> + Chooser、iOS <c>UIActivityViewController</c>、macOS <c>NSSharingServicePicker</c>、
/// Windows <c>DataTransferManager</c>、浏览器 Web Share；Linux 没有通用分享面板，映射为撰写邮件：xdg-desktop-portal Email，退回 <c>xdg-email</c>）。
/// 经 <see cref="PlatformBackend.GetService{T}"/> 或 <see cref="WindowImpl.GetFeature{T}"/> 查询。
/// </summary>
public interface IShareService
{
    /// <summary>平台是否真正提供系统分享面板。</summary>
    bool IsSupported => true;

    /// <summary>弹出系统分享面板；成功发起分享返回 true，无有效内容或平台不支持返回 false。</summary>
    Task<bool> ShareAsync(ShareRequest request);
}

/// <summary>外部唤起应用的方式（Deep Link、Universal Link、文件关联等）。</summary>
public enum AppActivationKind
{
    /// <summary>通过自定义 URI Scheme / App Link / Universal Link 唤起。</summary>
    Uri,

    /// <summary>通过外部打开关联文件唤起。</summary>
    File,
}

/// <summary>一次外部唤起事件携带的参数。</summary>
public sealed class AppActivationArgs
{
    public AppActivationArgs(AppActivationKind kind, Uri? uri = null, IReadOnlyList<StorageFile>? files = null)
    {
        Kind = kind;
        Uri = uri;
        Files = files ?? Array.Empty<StorageFile>();
    }

    public AppActivationKind Kind { get; }
    public Uri? Uri { get; }
    public IReadOnlyList<StorageFile> Files { get; }
}

/// <summary>
/// 应用外部唤起服务（Android <c>Intent</c> / <c>OnNewIntent</c>、iOS <c>OpenUrl</c> / <c>ContinueUserActivity</c>）。
/// 冷启动时的参数保存在 <see cref="InitialActivation"/>，热启动时在主线程触发 <see cref="Activated"/>。
/// </summary>
public interface IAppActivationService
{
    /// <summary>冷启动时携带的唤起参数；正常点击图标启动时为 null。</summary>
    AppActivationArgs? InitialActivation { get; }

    /// <summary>应用已在运行期间收到新的 URI 或文件唤起（主线程触发）。</summary>
    event Action<AppActivationArgs>? Activated;
}

/// <summary>移动端系统状态栏 / 导航栏的前景内容风格。</summary>
public enum SystemBarStyle
{
    /// <summary>跟随系统或主题默认。</summary>
    Default,

    /// <summary>浅色图标/文字（适用于深色应用背景）。</summary>
    LightContent,

    /// <summary>深色图标/文字（适用于浅色应用背景）。</summary>
    DarkContent,
}

/// <summary>
/// 系统状态栏与导航栏外观控制服务（Android <c>WindowInsetsController</c>、iOS <c>PreferredStatusBarStyle</c>）。
/// 经 <see cref="PlatformBackend.GetService{T}"/> 或 <see cref="WindowImpl.GetFeature{T}"/> 查询。
/// </summary>
public interface ISystemBarsService
{
    /// <summary>当前状态栏风格。</summary>
    SystemBarStyle StatusBarStyle { get; }

    /// <summary>当前导航栏风格（iOS 上忽略）。</summary>
    SystemBarStyle NavigationBarStyle { get; }

    /// <summary>设置状态栏前景图标/文字风格。</summary>
    void SetStatusBarStyle(SystemBarStyle style);

    /// <summary>设置底部导航栏前景图标风格（Android 生效，iOS 空操作）。</summary>
    void SetNavigationBarStyle(SystemBarStyle style);
}
