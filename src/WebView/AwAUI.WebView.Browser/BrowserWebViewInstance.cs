using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Platform;
using AwAUI.WebView.Browser.Interop;

namespace AwAUI.WebView.Browser;

/// <summary>
/// 单个 iframe WebView 实例。所有方法与 JS 回调都在浏览器主线程上执行。
/// 导航历史由宿主维护（<see cref="BrowserNavigationHistory"/>），文档来源分类（<see cref="BrowserDocumentKind"/>）
/// 决定脚本、消息与注入走哪条路径。
/// </summary>
internal sealed class BrowserWebViewInstance : WebViewInstance
{
    /// <summary><see cref="NativeViewHandle.Tag"/>：便于诊断时识别 DOM 原生视图。</summary>
    internal const string HandleTag = "awaui-browser-iframe";

    readonly int _id;
    readonly IWebViewEvents _events;
    readonly bool _allowJavaScript;
    readonly bool _isolateHtml;
    readonly string _hostOrigin;
    readonly List<string> _preloadScripts = new();
    readonly BrowserNavigationHistory _history = new();
    BrowserDocumentKind _kind = BrowserDocumentKind.None;
    Uri? _documentUri;
    bool _disposed;

    internal BrowserWebViewInstance(int id, WebViewCreationOptions options, IWebViewEvents events, bool isolateHtml, string hostOrigin)
    {
        _id = id;
        _events = events;
        _allowJavaScript = options.AllowJavaScript;
        _isolateHtml = isolateHtml;
        _hostOrigin = hostOrigin ?? string.Empty;
        NativeHandle = new NativeViewHandle(new IntPtr(id), HandleTag);
        BrowserWebViewCallbacks.Register(id, this);
    }

    public override NativeViewHandle NativeHandle { get; }

    /// <summary>返回 null：本后端自行注入带脚本求值与标题上报的桥接代理（<see cref="BrowserWebViewProtocol.BuildAgentScript"/>），控制器不再注入通用垫片。</summary>
    public override string? NativePostMessageExpression => null;

    // ------------------------------------------------------------ 导航

    public override void Navigate(Uri uri)
    {
        if (_disposed || uri is null) return;
        var starting = new WebNavigationStartingEventArgs(uri, isMainFrame: true, isUserInitiated: false);
        _events.OnNavigationStarting(starting);
        if (starting.Cancel || _disposed) return;
        if (!BrowserWebViewProtocol.IsNavigable(uri))
        {
            _events.OnNavigationCompleted(new WebNavigationCompletedEventArgs(uri, isSuccess: false,
                errorMessage: $"The URI scheme '{uri.Scheme}' cannot be loaded in a browser <iframe> (supported: http, https, about, data, blob)."));
            return;
        }
        _history.Push(BrowserNavigationEntry.ForUri(uri));
        Apply(_history.Current);
        ReportHistory();
    }

    public override void LoadHtml(string html, Uri? baseUri)
    {
        if (_disposed) return;
        var starting = new WebNavigationStartingEventArgs(baseUri ?? BrowserWebViewProtocol.SrcdocUri, isMainFrame: true, isUserInitiated: false);
        _events.OnNavigationStarting(starting);
        if (starting.Cancel || _disposed) return;
        _history.Push(BrowserNavigationEntry.ForHtml(html ?? string.Empty, baseUri));
        Apply(_history.Current);
        ReportHistory();
    }

    public override void GoBack()
    {
        if (_disposed || !_history.TryGoBack(out var entry)) return;
        if (!RaiseTraversalStarting(entry))
        {
            _history.TryGoForward(out _);
            _history.CancelExpectedLoad();
            return;
        }
        Apply(entry);
        ReportHistory();
    }

    public override void GoForward()
    {
        if (_disposed || !_history.TryGoForward(out var entry)) return;
        if (!RaiseTraversalStarting(entry))
        {
            _history.TryGoBack(out _);
            _history.CancelExpectedLoad();
            return;
        }
        Apply(entry);
        ReportHistory();
    }

    public override void Reload()
    {
        if (_disposed || !_history.TryReload(out var entry)) return;
        Apply(entry);
    }

    /// <summary>只对同源文档有效（<c>window.stop()</c> 不在跨源允许列表中）。</summary>
    public override void Stop()
    {
        if (_disposed) return;
        BrowserWebViewInterop.Stop(_id);
    }

    bool RaiseTraversalStarting(BrowserNavigationEntry entry)
    {
        var starting = new WebNavigationStartingEventArgs(entry.ReportedUri, isMainFrame: true, isUserInitiated: false);
        _events.OnNavigationStarting(starting);
        return !starting.Cancel && !_disposed;
    }

    void Apply(BrowserNavigationEntry entry)
    {
        if (entry.IsHtml)
        {
            string? nonce = _allowJavaScript ? BrowserWebViewProtocol.NewNonce() : null;
            string srcdoc = BrowserWebViewProtocol.ComposeHtml(
                entry.Html ?? string.Empty,
                entry.Uri,
                _allowJavaScript ? BrowserWebViewProtocol.BuildAgentScript(nonce) : null,
                _allowJavaScript ? _preloadScripts : null);
            _kind = BrowserWebViewProtocol.Classify(entry.Uri, isHtml: true, _isolateHtml, _hostOrigin);
            _documentUri = entry.Uri;
            BrowserWebViewInterop.LoadHtml(_id, srcdoc,
                BrowserWebViewProtocol.SandboxFor(isHtml: true, _allowJavaScript, _isolateHtml),
                nonce, isolated: _isolateHtml && _allowJavaScript);
        }
        else
        {
            var uri = entry.Uri!;
            _kind = BrowserWebViewProtocol.Classify(uri, isHtml: false, _isolateHtml, _hostOrigin);
            _documentUri = uri;
            BrowserWebViewInterop.Navigate(_id, uri.AbsoluteUri,
                BrowserWebViewProtocol.SandboxFor(isHtml: false, _allowJavaScript, _isolateHtml));
        }
    }

    void ReportHistory() => _events.OnHistoryStateChanged(_history.CanGoBack, _history.CanGoForward);

    // ------------------------------------------------------------ 外观

    public override void SetZoomFactor(double zoom)
    {
        if (_disposed) return;
        BrowserWebViewInterop.SetZoom(_id, BrowserWebViewProtocol.SanitizeZoom(zoom));
    }

    public override void SetBackgroundColor(Color color)
    {
        if (_disposed) return;
        BrowserWebViewInterop.SetBackground(_id, BrowserWebViewProtocol.ToCssColor(color));
    }

    // ------------------------------------------------------------ 脚本与消息

    /// <summary>
    /// 对之后加载的文档生效：LoadHtml 文档在 <c>&lt;head&gt;</c> 开头内联执行（先于页面脚本）；
    /// 同源 URL 文档在 load 之后补注入（尽力而为）；跨源文档无法注入（见 <see cref="BrowserWebViewRestrictions.PreloadScripts"/>）。
    /// </summary>
    public override void AddPreloadScript(string script)
    {
        if (_disposed || string.IsNullOrEmpty(script)) return;
        _preloadScripts.Add(script);
    }

    public override Task<WebScriptResult> EvaluateScriptAsync(string script, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<WebScriptResult>(ct);
        if (_disposed) return Task.FromResult(WebScriptResult.Fail("The browser WebView has been disposed."));
        if (!_allowJavaScript) return Task.FromResult(WebScriptResult.Fail(BrowserWebViewProtocol.ScriptDisabledError));

        Task<string> pending;
        try
        {
            pending = BrowserWebViewInterop.Evaluate(_id, script ?? string.Empty);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return Task.FromResult(WebScriptResult.Fail(e.Message));
        }
        return AwaitScriptAsync(pending, ct);
    }

    static async Task<WebScriptResult> AwaitScriptAsync(Task<string> pending, CancellationToken ct)
    {
        if (ct.CanBeCanceled)
        {
            var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (ct.Register(static s => ((TaskCompletionSource<bool>)s!).TrySetResult(true), cancelled))
            {
                if (await Task.WhenAny(pending, cancelled.Task).ConfigureAwait(true) != pending)
                    throw new OperationCanceledException(ct);
            }
        }
        try
        {
            return BrowserWebViewProtocol.DecodeScriptResult(await pending.ConfigureAwait(true));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return WebScriptResult.Fail(e.Message);
        }
    }

    /// <summary>
    /// 页面以 <c>window.awaui.addEventListener</c>（LoadHtml / 同源文档）或 <c>window.addEventListener('message')</c>（任意文档）接收。
    /// targetOrigin 见 <see cref="BrowserWebViewProtocol.TargetOriginFor"/>：消息不会发给宿主没有导航到的源。
    /// </summary>
    public override void PostWebMessage(string message)
    {
        if (_disposed) return;
        BrowserWebViewInterop.PostMessage(_id, message ?? string.Empty, BrowserWebViewProtocol.TargetOriginFor(_kind, _documentUri));
    }

    // ------------------------------------------------------------ JS 回调

    internal void HandleLoad(string? href, string? title, bool accessible)
    {
        if (_disposed) return;
        var completed = _history.OnLoad(accessible ? href : null, out bool historyChanged);
        var current = _history.Current;
        if (accessible)
        {
            bool srcdoc = string.Equals(href, "about:srcdoc", StringComparison.OrdinalIgnoreCase);
            _kind = srcdoc ? BrowserDocumentKind.SameOriginHtml : BrowserDocumentKind.SameOriginUrl;
        }
        else
        {
            _kind = current.IsHtml ? BrowserDocumentKind.IsolatedHtml : BrowserDocumentKind.CrossOriginUrl;
        }
        _documentUri = current.IsEmpty ? completed : current.Uri ?? completed;

        // 同源 URL 文档：load 之后补注入桥接代理与预加载脚本（LoadHtml 文档已在 srcdoc 中内联）
        if (accessible && _allowJavaScript && _kind == BrowserDocumentKind.SameOriginUrl)
        {
            string code = BrowserWebViewProtocol.CombineScripts(BrowserWebViewProtocol.BuildAgentScript(null), _preloadScripts);
            BrowserWebViewInterop.InjectScript(_id, code);
        }

        if (accessible && title is not null) _events.OnTitleChanged(title);
        _events.OnNavigationCompleted(new WebNavigationCompletedEventArgs(completed, isSuccess: true));
        if (historyChanged) ReportHistory();
    }

    internal void HandleTitle(string title)
    {
        if (_disposed) return;
        _events.OnTitleChanged(title ?? string.Empty);
    }

    internal void HandleMessage(string message, string origin)
    {
        if (_disposed) return;
        _events.OnWebMessageReceived(message ?? string.Empty, origin ?? string.Empty);
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        BrowserWebViewCallbacks.Unregister(_id, this);
        try { BrowserWebViewInterop.Dispose(_id); }
        catch (Exception e) when (e is not OutOfMemoryException) { }
    }
}
