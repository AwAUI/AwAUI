using System;
using System.IO;
using System.Reflection;

namespace AwAUI.Platform;

/// <summary>
/// 桌面进程级系统服务枢纽（design/59，D94–D97）。
/// <para>
/// 外部激活、首选项与安全存储天然是「每进程一份」的：多 UI 线程模式下每条线程各有一个 <see cref="PlatformBackend"/>，
/// 若各自持有一份 <see cref="JsonFilePreferencesStore"/> 会出现缓存不一致。因此桌面后端的
/// <see cref="PlatformBackend.GetService{T}"/> 统一委托到这里的进程级单例。
/// </para>
/// <para>应用可在启动前替换任意一项（例如注入自定义的 <see cref="PreferencesStore"/> 或基于 D-Bus Secret Service 的
/// <see cref="Platform.SecureStorage"/>），后端随即返回替换后的实例。</para>
/// </summary>
public static class DesktopServices
{
    static readonly object Gate = new();
    static string? s_appId;
    static string? s_appDisplayName;
    static string? s_appIconUri;
    static DesktopAppActivationService? s_activation;
    static PreferencesStore? s_preferences;
    static SecureStorage? s_secureStorage;
    static AutoStartService? s_autoStart;

    /// <summary>
    /// 应用标识（推荐反向 DNS，例如 <c>com.example.app</c>）：决定首选项目录、钥匙串服务名、凭据管理器前缀、
    /// 单实例通道与 Windows 未打包应用的通知 AUMID。未设置时取入口程序集名称。应在首次访问
    /// <see cref="Preferences"/> / <see cref="SecureStorage"/> / 系统通知之前设置。
    /// </summary>
    public static string AppId
    {
        get
        {
            lock (Gate) return s_appId ??= ComputeDefaultAppId();
        }
        set
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new ArgumentException("AppId must not be null or whitespace.", nameof(value));
            lock (Gate) s_appId = value.Trim();
        }
    }

    /// <summary>
    /// 可选的应用显示名称（例如 Windows 未打包应用通知在注册表中写入的 <c>DisplayName</c>）。
    /// 为 null 时回退到入口程序集 / 进程名或 <see cref="AppId"/>。
    /// </summary>
    public static string? AppDisplayName
    {
        get
        {
            lock (Gate) return s_appDisplayName;
        }
        set
        {
            lock (Gate) s_appDisplayName = string.IsNullOrWhiteSpace(value) ? null : value!.Trim();
        }
    }

    /// <summary>
    /// 可选的应用图标文件路径或 URI（例如 Windows 未打包应用通知在注册表中写入的 <c>IconUri</c>）。
    /// </summary>
    public static string? AppIconUri
    {
        get
        {
            lock (Gate) return s_appIconUri;
        }
        set
        {
            lock (Gate) s_appIconUri = string.IsNullOrWhiteSpace(value) ? null : value!.Trim();
        }
    }

    /// <summary>进程级外部激活服务（Deep Link / 文件关联 / 单实例转发）。</summary>
    public static DesktopAppActivationService Activation
    {
        get
        {
            lock (Gate) return s_activation ??= new DesktopAppActivationService();
        }
    }

    /// <summary>进程级首选项存储；默认是位于系统规范配置目录下的 <see cref="JsonFilePreferencesStore"/>。</summary>
    public static PreferencesStore Preferences
    {
        get
        {
            lock (Gate) return s_preferences ??= new JsonFilePreferencesStore(JsonFilePreferencesStore.GetDefaultPath(AppIdLocked()));
        }
        set
        {
            lock (Gate) s_preferences = value ?? throw new ArgumentNullException(nameof(value));
        }
    }

    /// <summary>
    /// 显式替换的安全存储；为 null 时由各平台后端提供系统实现（Windows Credential Manager、macOS Keychain、
    /// Linux 用户隔离文件）。
    /// </summary>
    public static SecureStorage? SecureStorage
    {
        get
        {
            lock (Gate) return s_secureStorage;
        }
        set
        {
            lock (Gate) s_secureStorage = value;
        }
    }

    /// <summary>
    /// 显式替换的开机自启服务；为 null 时默认使用 <see cref="DesktopAutoStartService"/>。
    /// </summary>
    public static AutoStartService? AutoStart
    {
        get
        {
            lock (Gate) return s_autoStart;
        }
        set
        {
            lock (Gate) s_autoStart = value;
        }
    }

    /// <summary>
    /// 供桌面后端在 <see cref="PlatformBackend.GetService{T}"/> 中调用：命中激活 / 首选项 / 安全存储时返回进程级实例。
    /// </summary>
    /// <param name="platform">发起查询的后端；首个后端的调度器会被用作激活事件的派发线程。</param>
    /// <param name="secureStorageFactory">平台默认安全存储工厂；进程内只调用一次，参数为 <see cref="AppId"/>。</param>
    public static T? GetService<T>(PlatformBackend platform, Func<string, SecureStorage>? secureStorageFactory = null) where T : class
    {
        if (typeof(T) == typeof(IAppActivationService) || typeof(T) == typeof(DesktopAppActivationService))
        {
            var activation = Activation;
            if (platform is not null) activation.AttachDispatcher(platform.Dispatcher);
            return activation as T;
        }
        if (typeof(T) == typeof(PreferencesStore))
            return Preferences as T;
        if (typeof(T) == typeof(SecureStorage))
        {
            lock (Gate)
            {
                s_secureStorage ??= secureStorageFactory is not null
                    ? secureStorageFactory(AppIdLocked())
                    : new UserIsolatedFileSecureStorage(UserIsolatedFileSecureStorage.GetDefaultPath(AppIdLocked()));
                return s_secureStorage as T;
            }
        }
        if (typeof(T) == typeof(AutoStartService))
        {
            lock (Gate)
            {
                s_autoStart ??= new DesktopAutoStartService(AppIdLocked());
                return s_autoStart as T;
            }
        }
        return null;
    }

    /// <summary>清空进程级缓存（测试使用）。</summary>
    public static void ResetForTesting()
    {
        lock (Gate)
        {
            s_appId = null;
            s_appDisplayName = null;
            s_appIconUri = null;
            s_activation = null;
            s_preferences = null;
            s_secureStorage = null;
            s_autoStart = null;
        }
    }

    static string AppIdLocked() => s_appId ??= ComputeDefaultAppId();

    static string ComputeDefaultAppId()
    {
        string? name = null;
        try { name = Assembly.GetEntryAssembly()?.GetName().Name; } catch { }
        if (string.IsNullOrWhiteSpace(name))
        {
            try { name = Path.GetFileNameWithoutExtension(Environment.ProcessPath); } catch { }
        }
        return string.IsNullOrWhiteSpace(name) ? "AwAUI.App" : name!;
    }
}
