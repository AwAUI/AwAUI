using System;
using System.Collections.Generic;

namespace AwAUI.WebView.Browser;

/// <summary>宿主维护的一条导航历史：URL 文档或 LoadHtml 文档。</summary>
internal readonly struct BrowserNavigationEntry : IEquatable<BrowserNavigationEntry>
{
    BrowserNavigationEntry(Uri? uri, string? html, bool isHtml)
    {
        Uri = uri;
        Html = html;
        IsHtml = isHtml;
    }

    /// <summary>URL 文档的地址；LoadHtml 文档的基准地址（可为 null）。</summary>
    public Uri? Uri { get; }

    /// <summary>LoadHtml 的原始 HTML（未注入桥接脚本）。</summary>
    public string? Html { get; }

    public bool IsHtml { get; }

    public bool IsEmpty => !IsHtml && Uri is null;

    /// <summary>完成事件里报告的地址（LoadHtml 无基准地址时为 <c>about:srcdoc</c>）。</summary>
    public Uri ReportedUri => Uri ?? BrowserWebViewProtocol.SrcdocUri;

    public static BrowserNavigationEntry ForUri(Uri uri) => new(uri ?? throw new ArgumentNullException(nameof(uri)), null, false);

    public static BrowserNavigationEntry ForHtml(string html, Uri? baseUri) => new(baseUri, html ?? string.Empty, true);

    public bool Equals(BrowserNavigationEntry other) =>
        IsHtml == other.IsHtml
        && string.Equals(Html, other.Html, StringComparison.Ordinal)
        && Equals(Uri, other.Uri);

    public override bool Equals(object? obj) => obj is BrowserNavigationEntry other && Equals(other);

    public override int GetHashCode() => unchecked(((Uri?.GetHashCode() ?? 0) * 397) ^ (IsHtml ? 1 : 0));
}

/// <summary>
/// iframe 后端的宿主侧历史栈。iframe 的会话历史与宿主页面共享（<c>history.back()</c> 会让整个页面后退），
/// 跨源时也读不到 iframe 的历史，因此后退 / 前进 / 重新加载都由宿主按本栈重放导航（以替换方式，不污染页面历史）。
/// <para>
/// 宿主发起的导航先 <see cref="Push"/>（或 <see cref="TryGoBack"/> / <see cref="TryGoForward"/> 移动游标），并标记「等待加载」；
/// 下一次 load 事件只确认这条记录。未标记时的 load 是文档内部跳转：能读到地址（同源）就作为新记录压栈，读不到（跨源）则无法记录。
/// </para>
/// </summary>
internal sealed class BrowserNavigationHistory
{
    /// <summary>历史栈上限，超出时丢弃最旧的记录。</summary>
    public const int MaxEntries = 100;

    readonly List<BrowserNavigationEntry> _entries = new();
    int _index = -1;
    int _expectedLoads;

    public int Count => _entries.Count;

    public int Index => _index;

    public BrowserNavigationEntry Current => _index >= 0 ? _entries[_index] : default;

    public bool CanGoBack => _index > 0;

    public bool CanGoForward => _index >= 0 && _index < _entries.Count - 1;

    /// <summary>是否有尚未完成的宿主发起导航。</summary>
    public bool IsExpectingLoad => _expectedLoads > 0;

    /// <summary>宿主发起新导航：截断前进分支并压入新记录。</summary>
    public void Push(BrowserNavigationEntry entry)
    {
        if (entry.IsEmpty) throw new ArgumentException("Navigation entry cannot be empty.", nameof(entry));
        if (_index < _entries.Count - 1) _entries.RemoveRange(_index + 1, _entries.Count - _index - 1);
        _entries.Add(entry);
        if (_entries.Count > MaxEntries) _entries.RemoveAt(0);
        _index = _entries.Count - 1;
        _expectedLoads = 1;
    }

    public bool TryGoBack(out BrowserNavigationEntry entry)
    {
        if (!CanGoBack)
        {
            entry = default;
            return false;
        }
        _index--;
        entry = _entries[_index];
        _expectedLoads = 1;
        return true;
    }

    public bool TryGoForward(out BrowserNavigationEntry entry)
    {
        if (!CanGoForward)
        {
            entry = default;
            return false;
        }
        _index++;
        entry = _entries[_index];
        _expectedLoads = 1;
        return true;
    }

    /// <summary>重新加载当前记录（不改变游标）。</summary>
    public bool TryReload(out BrowserNavigationEntry entry)
    {
        entry = Current;
        if (_index < 0) return false;
        _expectedLoads = 1;
        return true;
    }

    /// <summary>导航被取消（NavigationStarting.Cancel）或无法发起时撤销「等待加载」。</summary>
    public void CancelExpectedLoad() => _expectedLoads = 0;

    /// <summary>
    /// iframe 的 load 事件。<paramref name="observedHref"/> 为同源时读到的 <c>location.href</c>，跨源时为 null。
    /// 返回完成事件应报告的地址；<paramref name="historyChanged"/> 表示栈发生了变化（需要重新上报后退 / 前进状态）。
    /// </summary>
    public Uri OnLoad(string? observedHref, out bool historyChanged)
    {
        historyChanged = false;
        Uri? observed = ParseObserved(observedHref);

        if (_expectedLoads > 0)
        {
            _expectedLoads = 0;
            var current = Current;
            if (current.IsEmpty) return observed ?? BrowserWebViewProtocol.SrcdocUri;
            // 服务器重定向后读到的真实地址替换当前 URL 记录（只对同源可见）
            if (!current.IsHtml && observed is not null && !UriEquals(observed, current.Uri))
            {
                _entries[_index] = BrowserNavigationEntry.ForUri(observed);
                return observed;
            }
            return current.ReportedUri;
        }

        // 文档内部发起的跳转（链接、表单、location 赋值）
        if (observed is not null)
        {
            var current = Current;
            bool same = !current.IsEmpty && !current.IsHtml && UriEquals(observed, current.Uri);
            if (!same)
            {
                int before = _entries.Count;
                int beforeIndex = _index;
                if (_index < _entries.Count - 1) _entries.RemoveRange(_index + 1, _entries.Count - _index - 1);
                _entries.Add(BrowserNavigationEntry.ForUri(observed));
                if (_entries.Count > MaxEntries) _entries.RemoveAt(0);
                _index = _entries.Count - 1;
                historyChanged = before != _entries.Count || beforeIndex != _index;
            }
            return observed;
        }
        return Current.IsEmpty ? BrowserWebViewProtocol.SrcdocUri : Current.ReportedUri;
    }

    /// <summary>about:srcdoc / about:blank 与非法值不是可记录的地址。</summary>
    static Uri? ParseObserved(string? href)
    {
        if (string.IsNullOrEmpty(href)) return null;
        if (!Uri.TryCreate(href, UriKind.Absolute, out var uri)) return null;
        if (string.Equals(uri.Scheme, "about", StringComparison.OrdinalIgnoreCase)) return null;
        return uri;
    }

    static bool UriEquals(Uri a, Uri? b) =>
        b is not null && string.Equals(a.AbsoluteUri, b.AbsoluteUri, StringComparison.Ordinal);
}
