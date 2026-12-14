using System;
using AwAUI.Browser.Interop;
using AwAUI.Platform;

namespace AwAUI.Browser;

/// <summary>
/// 浏览器 History API（<c>pushState</c> / <c>replaceState</c> / <c>go</c> / <c>popstate</c> / <c>hashchange</c>）实现。
/// 通过 <see cref="BrowserPlatform.LocationHistory"/> 或 <c>GetService&lt;LocationHistoryService&gt;()</c> 取得，
/// 配合 <c>AwAUI.Router.PlatformRouterHistory</c> 实现浏览器地址栏双向同步。
/// </summary>
public sealed class BrowserLocationHistoryService : LocationHistoryService
{
    bool _initialized;

    /// <inheritdoc />
    public override string CurrentLocation
    {
        get
        {
            EnsureInitialized();
            return BrowserInterop.HistoryGetLocation() ?? "/";
        }
    }

    /// <inheritdoc />
    public override event Action<string>? LocationChanged;

    /// <inheritdoc />
    public override void Push(string location)
    {
        EnsureInitialized();
        BrowserInterop.HistoryPush(location ?? "/");
    }

    /// <inheritdoc />
    public override void Replace(string location)
    {
        EnsureInitialized();
        BrowserInterop.HistoryReplace(location ?? "/");
    }

    /// <inheritdoc />
    public override void Go(int delta)
    {
        EnsureInitialized();
        BrowserInterop.HistoryGo(delta);
    }

    internal void EnsureInitialized()
    {
        if (_initialized) return;
        _initialized = true;
        BrowserInterop.HistoryInit();
    }

    internal void HandleExternalLocationChanged(string location) =>
        LocationChanged?.Invoke(string.IsNullOrEmpty(location) ? "/" : location);
}
