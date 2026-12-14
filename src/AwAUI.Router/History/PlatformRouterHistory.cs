using System;
using AwAUI.Platform;

namespace AwAUI.Router;

/// <summary>浏览器 / 平台地址栏 URL 映射模式。</summary>
public enum RouterHistoryMode : byte
{
    /// <summary>HTML5 History API 路径模式（例如 <c>/users/42?tab=posts</c>），支持可选 <c>BasePath</c> 前缀。</summary>
    Path,

    /// <summary>Hash 模式（例如 <c>#/users/42?tab=posts</c>），适合无需服务端 SPA 回退配置的静态部署。</summary>
    Hash,
}

/// <summary>
/// 桥接平台 <see cref="LocationHistoryService"/>（如浏览器 <c>window.history</c>）的路由器历史适配器。
/// 支持 <see cref="RouterHistoryMode.Path"/>（含可选 <c>basePath</c> 子路径前缀）与 <see cref="RouterHistoryMode.Hash"/> 两种模式。
/// </summary>
public sealed class PlatformRouterHistory : RouterHistory, IDisposable
{
    readonly LocationHistoryService _service;
    readonly RouterHistoryMode _mode;
    readonly string _basePath;
    bool _disposed;

    /// <summary>创建基于指定平台地址栏服务的历史适配器。</summary>
    public PlatformRouterHistory(
        LocationHistoryService service,
        RouterHistoryMode mode = RouterHistoryMode.Path,
        string? basePath = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _mode = mode;
        _basePath = NormalizeBasePath(basePath);
        _service.LocationChanged += OnServiceLocationChanged;
    }

    /// <summary>
    /// 按当前平台后端自动选择历史适配器：若平台提供 <see cref="LocationHistoryService"/>（例如浏览器 WASM），
    /// 则返回 <see cref="PlatformRouterHistory"/>；否则回退到 <see cref="MemoryRouterHistory"/>。
    /// </summary>
    public static RouterHistory FromPlatform(
        PlatformBackend? platform,
        RouterHistoryMode mode = RouterHistoryMode.Path,
        string? basePath = null,
        string fallbackInitialLocation = "/")
    {
        var service = platform?.LocationHistory;
        return service is not null
            ? new PlatformRouterHistory(service, mode, basePath)
            : new MemoryRouterHistory(fallbackInitialLocation);
    }

    /// <summary>当前 URL 映射模式。</summary>
    public RouterHistoryMode Mode => _mode;

    /// <summary>规范化后的子路径前缀（根路径为空串，非根如 <c>"/app"</c>）。</summary>
    public string BasePath => _basePath;

    /// <inheritdoc />
    public override string CurrentLocation => DecodeFromPlatform(_service.CurrentLocation);

    /// <inheritdoc />
    public override bool CanBack => true;

    /// <inheritdoc />
    public override bool CanForward => true;

    /// <inheritdoc />
    public override event Action<string>? ExternalLocationChanged;

    /// <inheritdoc />
    public override void Push(string location)
    {
        if (_disposed) return;
        _service.Push(EncodeForPlatform(location));
    }

    /// <inheritdoc />
    public override void Replace(string location)
    {
        if (_disposed) return;
        _service.Replace(EncodeForPlatform(location));
    }

    /// <inheritdoc />
    public override bool Go(int delta)
    {
        if (_disposed) return false;
        _service.Go(delta);
        return true;
    }

    void OnServiceLocationChanged(string rawLocation)
    {
        if (_disposed) return;
        ExternalLocationChanged?.Invoke(DecodeFromPlatform(rawLocation));
    }

    internal string EncodeForPlatform(string appLocation)
    {
        string normalized = RouteLocation.Parse(appLocation).FullPath;
        if (_mode == RouterHistoryMode.Hash)
            return HashUrlCodec.Encode(normalized);

        if (_basePath.Length == 0) return normalized;
        if (normalized == "/") return _basePath;
        return _basePath + normalized;
    }

    internal string DecodeFromPlatform(string? rawLocation)
    {
        if (string.IsNullOrWhiteSpace(rawLocation)) return "/";
        string raw = rawLocation!.Trim();

        if (_mode == RouterHistoryMode.Hash)
        {
            int hashIdx = raw.IndexOf('#');
            if (hashIdx < 0) return "/";
            return HashUrlCodec.Decode(raw.Substring(hashIdx));
        }

        var parsed = RouteLocation.Parse(raw);
        if (_basePath.Length == 0) return parsed.FullPath;

        string path = parsed.Path;
        if (string.Equals(path, _basePath, StringComparison.OrdinalIgnoreCase))
            path = "/";
        else if (path.Length > _basePath.Length
            && path[_basePath.Length] == '/'
            && string.Equals(path.Substring(0, _basePath.Length), _basePath, StringComparison.OrdinalIgnoreCase))
            path = path.Substring(_basePath.Length);

        return new RouteLocation(path, parsed.Query, parsed.Fragment).FullPath;
    }

    static string NormalizeBasePath(string? basePath)
    {
        if (string.IsNullOrWhiteSpace(basePath)) return "";
        string norm = RouteLocation.NormalizePath(basePath);
        return norm == "/" ? "" : norm;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _service.LocationChanged -= OnServiceLocationChanged;
    }
}
