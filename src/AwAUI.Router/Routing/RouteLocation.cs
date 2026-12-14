using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace AwAUI.Router;

/// <summary>
/// 规范化后的路由位置：包含绝对路径（以 <c>/</c> 开头）、查询参数与可选片段（<c>#fragment</c>）。
/// </summary>
public sealed class RouteLocation : IEquatable<RouteLocation>
{
    /// <summary>根路径 <c>/</c>。</summary>
    public static RouteLocation Root { get; } = new("/", QueryParams.Empty, null);

    /// <summary>创建路由位置。</summary>
    public RouteLocation(string path, QueryParams? query = null, string? fragment = null)
    {
        Path = NormalizePath(path);
        Query = query ?? QueryParams.Empty;
        Fragment = string.IsNullOrEmpty(fragment) ? null : fragment;
        FullPath = BuildFullPath(Path, Query, Fragment);
    }

    /// <summary>规范化后的路径部分（始终以 <c>/</c> 开头，除根路径外无尾部斜杠）。</summary>
    public string Path { get; }

    /// <summary>解析后的查询参数。</summary>
    public QueryParams Query { get; }

    /// <summary>不含 <c>#</c> 的 URL 片段；不存在时为 null。</summary>
    public string? Fragment { get; }

    /// <summary>完整规范化位置字符串，例如 <c>/users/42?tab=posts#top</c>。</summary>
    public string FullPath { get; }

    /// <summary>解析路径/相对 URL/完整 URI 为 <see cref="RouteLocation"/>。</summary>
    public static RouteLocation Parse(string? location)
    {
        if (string.IsNullOrWhiteSpace(location)) return Root;
        string raw = location!.Trim();

        // 若传入完整 URI（含 scheme://），提取路径、查询与片段
        int schemeIdx = raw.IndexOf("://", StringComparison.Ordinal);
        if (schemeIdx > 0 && Uri.TryCreate(raw, UriKind.Absolute, out var uri))
            return FromDeepLink(uri);

        string? fragment = null;
        int hashIdx = raw.IndexOf('#');
        if (hashIdx >= 0)
        {
            fragment = raw.Substring(hashIdx + 1);
            raw = raw.Substring(0, hashIdx);
        }

        string? queryStr = null;
        int qIdx = raw.IndexOf('?');
        if (qIdx >= 0)
        {
            queryStr = raw.Substring(qIdx + 1);
            raw = raw.Substring(0, qIdx);
        }

        return new RouteLocation(raw, QueryParams.Parse(queryStr), fragment);
    }

    /// <summary>
    /// 解析 DeepLink URI 为应用内路由位置。
    /// <para>
    /// 对于 HTTP/HTTPS 链接（如 <c>https://example.com/users/42?a=1</c>），取 <see cref="Uri.AbsolutePath"/>；
    /// 对于自定义协议链接（如 <c>myapp://users/42</c> 或 <c>myapp://open/users/42</c>），可通过 <paramref name="treatHostAsSegment"/>
    /// 控制是否把自定义协议的 host 拼入路径首段（默认当 scheme 非 http/https 且 host 非空时拼入，除非与 <paramref name="ignoredHosts"/> 匹配）。
    /// </para>
    /// </summary>
    public static RouteLocation FromDeepLink(Uri uri, bool? treatHostAsSegment = null, IReadOnlyCollection<string>? ignoredHosts = null)
    {
        if (uri is null) throw new ArgumentNullException(nameof(uri));
        if (!uri.IsAbsoluteUri) return Parse(uri.OriginalString);

        bool isHttp = string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            || string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

        bool includeHost = treatHostAsSegment ?? !isHttp;
        string host = uri.Host;
        if (includeHost && !string.IsNullOrEmpty(host) && ignoredHosts is not null)
        {
            foreach (var ignored in ignoredHosts)
            {
                if (string.Equals(host, ignored, StringComparison.OrdinalIgnoreCase))
                {
                    includeHost = false;
                    break;
                }
            }
        }

        string path = uri.AbsolutePath;
        if (includeHost && !string.IsNullOrEmpty(host))
        {
            path = path == "/" || string.IsNullOrEmpty(path)
                ? "/" + host
                : "/" + host + (path.StartsWith("/", StringComparison.Ordinal) ? path : "/" + path);
        }

        string? fragment = uri.Fragment;
        if (!string.IsNullOrEmpty(fragment) && fragment[0] == '#')
            fragment = fragment.Substring(1);

        return new RouteLocation(path, QueryParams.Parse(uri.Query), fragment);
    }

    /// <summary>将路径规范化为以 <c>/</c> 开头、合并连续斜杠、去除末尾多余斜杠（根路径保留 <c>/</c>）。</summary>
    public static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "/";
        string trimmed = path!.Trim();
        var sb = new StringBuilder(trimmed.Length + 1);
        sb.Append('/');
        bool prevSlash = true;
        for (int i = 0; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (c == '\\') c = '/';
            if (c == '/')
            {
                if (!prevSlash)
                {
                    sb.Append('/');
                    prevSlash = true;
                }
            }
            else
            {
                sb.Append(c);
                prevSlash = false;
            }
        }
        if (sb.Length > 1 && sb[sb.Length - 1] == '/')
            sb.Length--;
        return sb.ToString();
    }

    /// <summary>拼接父路径与子路径模板。</summary>
    public static string CombinePaths(string parentPath, string childPath)
    {
        string p = NormalizePath(parentPath);
        if (string.IsNullOrWhiteSpace(childPath)) return p;
        string c = childPath.Trim();
        if (c == "/") return p;
        if (c.StartsWith("/", StringComparison.Ordinal)) c = c.Substring(1);
        if (c.Length == 0) return p;
        return p == "/" ? NormalizePath("/" + c) : NormalizePath(p + "/" + c);
    }

    /// <summary>按字典追加查询参数生成新位置字符串。</summary>
    public static string AppendQuery(string path, IEnumerable<KeyValuePair<string, object?>>? query, string? fragment = null)
    {
        string normalized = NormalizePath(path);
        var sb = new StringBuilder(normalized);
        if (query is not null)
        {
            bool first = true;
            foreach (var kv in query)
            {
                if (string.IsNullOrEmpty(kv.Key) || kv.Value is null) continue;
                string str = Convert.ToString(kv.Value, CultureInfo.InvariantCulture) ?? "";
                sb.Append(first ? '?' : '&');
                first = false;
                sb.Append(Uri.EscapeDataString(kv.Key));
                sb.Append('=');
                sb.Append(Uri.EscapeDataString(str));
            }
        }
        if (!string.IsNullOrEmpty(fragment))
        {
            sb.Append('#');
            sb.Append(fragment);
        }
        return sb.ToString();
    }

    static string BuildFullPath(string path, QueryParams query, string? fragment)
    {
        string qs = query.ToQueryString();
        if (qs.Length == 0 && fragment is null) return path;
        var sb = new StringBuilder(path.Length + qs.Length + (fragment?.Length ?? 0) + 1);
        sb.Append(path);
        sb.Append(qs);
        if (fragment is not null)
        {
            sb.Append('#');
            sb.Append(fragment);
        }
        return sb.ToString();
    }

    /// <inheritdoc />
    public bool Equals(RouteLocation? other) =>
        other is not null && string.Equals(FullPath, other.FullPath, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is RouteLocation other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(FullPath);

    /// <inheritdoc />
    public override string ToString() => FullPath;
}
