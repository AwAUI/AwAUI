using System;
using System.IO;

namespace AwAUI.Platform;

/// <summary>
/// 按应用标识（<see cref="DesktopServices.AppId"/>）分目录的标准位置（design/04「应用目录」）。
/// 目录在首次访问对应属性时创建。平台可通过 <see cref="PlatformBackend.GetService{T}"/> 提供自己的实现（例如移动端沙盒）。
/// <list type="table">
/// <listheader><term>属性</term><description>Windows / macOS / Linux</description></listheader>
/// <item><term><see cref="AppData"/></term><description>%APPDATA%\id、~/Library/Application Support/id、$XDG_DATA_HOME/id</description></item>
/// <item><term><see cref="Cache"/></term><description>%LOCALAPPDATA%\id\Cache、~/Library/Caches/id、$XDG_CACHE_HOME/id</description></item>
/// <item><term><see cref="Config"/></term><description>%LOCALAPPDATA%\id、~/Library/Application Support/id、$XDG_CONFIG_HOME/id（与首选项文件同目录）</description></item>
/// <item><term><see cref="Documents"/></term><description>用户「文档」目录（不追加应用标识）</description></item>
/// <item><term><see cref="Temp"/></term><description>系统临时目录下的 id 子目录</description></item>
/// </list>
/// </summary>
public class AppPaths
{
    static AppPaths? s_default;

    /// <summary>基于 <see cref="DesktopServices.AppId"/> 的默认实现。</summary>
    public static AppPaths Default => s_default ??= new AppPaths(() => DesktopServices.AppId);

    readonly Func<string> _appId;

    /// <summary>使用固定的应用标识。</summary>
    public AppPaths(string appId) : this(() => appId)
    {
        if (string.IsNullOrWhiteSpace(appId)) throw new ArgumentException("AppId must not be null or whitespace.", nameof(appId));
    }

    AppPaths(Func<string> appId) => _appId = appId;

    /// <summary>应用标识对应的目录名（非法字符替换为下划线）。</summary>
    public string AppId => JsonFilePreferencesStore.SanitizePathSegment(_appId().Trim());

    /// <summary>需要随用户漫游 / 备份的应用数据。</summary>
    public virtual string AppData => Ensure(Path.Combine(RoamingBase(), AppId));

    /// <summary>可随时删除、可重新生成的缓存。</summary>
    public virtual string Cache => Ensure(CacheDirectory());

    /// <summary>配置目录（默认首选项文件 <c>preferences.json</c> 所在目录）。</summary>
    public virtual string Config => Ensure(Path.GetDirectoryName(JsonFilePreferencesStore.GetDefaultPath(_appId()))!);

    /// <summary>用户文档目录。</summary>
    public virtual string Documents
    {
        get
        {
            var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            return string.IsNullOrEmpty(docs) ? Path.Combine(Home(), "Documents") : docs;
        }
    }

    /// <summary>应用专属临时目录。</summary>
    public virtual string Temp => Ensure(Path.Combine(Path.GetTempPath(), AppId));

    static string Home()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrEmpty(home) ? Path.GetTempPath() : home;
    }

    static string RoamingBase()
    {
        if (OperatingSystem.IsWindows()) return NonEmpty(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        if (OperatingSystem.IsMacOS()) return Path.Combine(Home(), "Library", "Application Support");
        if (OperatingSystem.IsLinux() || OperatingSystem.IsFreeBSD())
            return Xdg("XDG_DATA_HOME", Path.Combine(Home(), ".local", "share"));
        // 移动端与浏览器：.NET 已把 ApplicationData 映射到应用沙盒
        return NonEmpty(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
    }

    string CacheDirectory()
    {
        if (OperatingSystem.IsWindows())
            return Path.Combine(NonEmpty(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)), AppId, "Cache");
        if (OperatingSystem.IsMacOS()) return Path.Combine(Home(), "Library", "Caches", AppId);
        if (OperatingSystem.IsLinux() || OperatingSystem.IsFreeBSD())
            return Path.Combine(Xdg("XDG_CACHE_HOME", Path.Combine(Home(), ".cache")), AppId);
        return Path.Combine(NonEmpty(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)), AppId, "Cache");
    }

    static string Xdg(string variable, string fallback)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        return !string.IsNullOrWhiteSpace(value) && Path.IsPathRooted(value) ? value : fallback;
    }

    static string NonEmpty(string path) => string.IsNullOrEmpty(path) ? Path.Combine(Home(), ".local", "share") : path;

    static string Ensure(string directory)
    {
        try { Directory.CreateDirectory(directory); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return directory;
    }
}
