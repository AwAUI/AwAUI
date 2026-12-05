using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Controls;
using AwAUI.Themes.Fluent;
using AwAUI.UI;
using AwAUI.WebView;
using Button = AwAUI.Controls.Button;
using WebViewControl = AwAUI.WebView.WebView;

namespace WebViewDemo;

public static class DemoAssets
{
    public static readonly Uri IndexUri = new("app://demo/index.html");

    public const string IndexHtml = """
        <!doctype html>
        <html lang="zh-CN">
        <head>
          <meta charset="utf-8" />
          <meta name="viewport" content="width=device-width, initial-scale=1" />
          <title>AwAUI Hybrid WebView Demo</title>
          <style>
            :root { color-scheme: light dark; font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", sans-serif; }
            body { margin: 0; padding: 28px; background: #0f172a; color: #e2e8f0; }
            .card { max-width: 640px; margin: 0 auto; padding: 24px; border-radius: 14px; background: #1e293b; border: 1px solid #334155; }
            h1 { margin: 0 0 8px; font-size: 22px; }
            p { margin: 0 0 16px; color: #94a3b8; font-size: 14px; }
            button { padding: 8px 16px; border-radius: 8px; border: 0; background: #3b82f6; color: #fff; font-weight: 600; cursor: pointer; }
            button:hover { background: #2563eb; }
            #log { margin-top: 16px; padding: 12px; border-radius: 8px; background: #0b1220; font-family: monospace; font-size: 13px; white-space: pre-wrap; min-height: 72px; }
          </style>
        </head>
        <body>
          <div class="card">
            <h1>AwAUI Cross-Platform WebView</h1>
            <p>自定义协议 <code>app://demo/index.html</code> · 零第三方原生依赖 · <code>window.awaui</code> 双向桥</p>
            <button id="sendBtn" onclick="sendToHost()">Send Message to C#</button>
            <div id="log">Waiting for C# host messages...</div>
          </div>
          <script>
            const logEl = document.getElementById('log');
            function appendLog(line) {
              logEl.textContent = (logEl.textContent === 'Waiting for C# host messages...' ? '' : logEl.textContent + '\n') + line;
            }
            function sendToHost() {
              if (window.awaui && window.awaui.postMessage) {
                window.awaui.postMessage('hello-from-js:' + Date.now());
                appendLog('[JS -> C#] hello-from-js');
              }
            }
            if (window.awaui && window.awaui.addEventListener) {
              window.awaui.addEventListener(function (msg) {
                appendLog('[C# -> JS] ' + msg);
                if (typeof msg === 'string' && msg.indexOf('ping:') === 0) {
                  window.awaui.postMessage('pong:' + msg.slice(5));
                }
              });
            }
          </script>
        </body>
        </html>
        """;

    public static WebResourceHandler CreateHandler() => new DemoResourceHandler();

    sealed class DemoResourceHandler : WebResourceHandler
    {
        public override Task<WebResourceResponse?> HandleAsync(WebResourceRequest request, CancellationToken ct)
        {
            if (!WebResourceMimeTypes.TryExtractSafeRelativePath(request.Uri, "index.html", out string rel))
                return Task.FromResult<WebResourceResponse?>(WebResourceResponse.FromText("Forbidden", statusCode: 403));
            if (string.IsNullOrEmpty(rel) || string.Equals(rel, "index.html", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult<WebResourceResponse?>(WebResourceResponse.FromText(IndexHtml, "text/html; charset=utf-8"));
            return Task.FromResult<WebResourceResponse?>(WebResourceResponse.NotFound());
        }
    }
}

public sealed class WebViewDemoView : Component
{
    readonly WebViewController _controller;
    readonly State<string> _status = new("Initializing...");
    readonly State<string> _lastMessage = new("(none)");
    readonly State<double> _zoom = new(1.0);
    readonly State<bool> _modalOpen = new(false);
    readonly State<bool> _dark = new(true);
    readonly Action<WebViewDemoView>? _onMounted;
    int _pingSeq;

    public WebViewDemoView(Action<WebViewDemoView>? onMounted = null)
    {
        _onMounted = onMounted;
        var opts = new WebViewCreationOptions
        {
            EnableDevTools = true,
            AutoplayPolicy = WebViewAutoplayPolicy.AllowAll,
        };
        opts.CustomSchemes.Add(new CustomSchemeRegistration("app"));
        opts.AllowedMessageOrigins.Add("app://demo");
        _controller = new WebViewController(opts);
        _controller.StateChanged += e => _status.Value = $"State: {e.CurrentState}";
        _controller.NavigationCompleted += e => _status.Value = e.IsSuccess
            ? $"Loaded: {e.Uri} ({_controller.Title})"
            : $"Failed: {e.ErrorMessage}";
        _controller.WebMessageReceived += e => _lastMessage.Value = $"[{e.SourceOrigin}] {e.Message}";
    }

    public WebViewController Controller => _controller;

    public void SetModalOpen(bool open) => _modalOpen.Value = open;

    protected override void OnMount()
    {
        _onMounted?.Invoke(this);
    }

    protected override void OnUnmount()
    {
        _controller.Dispose();
    }

    protected override Node Build()
    {
        var toolbar = new Div
        {
            Style = "display: flex; flex-direction: row; align-items: center; gap: 8px; padding: 10px 14px; border-bottom: 1px solid var(--aw-border); background-color: var(--aw-surface);",
            Children =
            [
                new Button { OnClick = _ => _controller.GoBack(), Children = [new Text("Back")] },
                new Button { OnClick = _ => _controller.GoForward(), Children = [new Text("Forward")] },
                new Button { OnClick = _ => _controller.Reload(), Children = [new Text("Reload")] },
                new Button { OnClick = _ => AdjustZoom(-0.1), Children = [new Text("Zoom -")] },
                new Button { OnClick = _ => AdjustZoom(+0.1), Children = [new Text("Zoom +")] },
                new Button { IsAccent = true, OnClick = _ => SendPing(), Children = [new Text("Ping JS")] },
                new Button { OnClick = _ => EvalSample(), Children = [new Text("Eval 1+41")] },
                new Button { OnClick = _ => _modalOpen.Value = !_modalOpen.Value, Children = [new Text(_modalOpen.Value ? "Close Modal" : "Open Modal (Airspace)")] },
                new Button { OnClick = _ => ToggleTheme(), Children = [new Text(_dark.Value ? "Light" : "Dark")] },
            ],
        };

        var statusBar = new Div
        {
            Style = "display: flex; flex-direction: row; align-items: center; justify-content: space-between; padding: 6px 14px; font-size: 12px; color: var(--aw-text-muted); border-top: 1px solid var(--aw-border); background-color: var(--aw-surface);",
            Children =
            [
                new Text($"{_status.Value} · Zoom {(_zoom.Value * 100).ToString("F0", CultureInfo.InvariantCulture)}%"),
                new Text($"Last JS Msg: {_lastMessage.Value}"),
            ],
        };

        var webView = new WebViewControl
        {
            Controller = _controller,
            Source = DemoAssets.IndexUri,
            ZoomFactor = _zoom.Value,
            AutoFreezeOnOverlay = true,
            Style = "flex: 1; width: 100%; min-height: 200px; border-radius: 10px; margin: 12px; overflow: hidden;",
        };

        var rootChildren = new NodeList
        {
            toolbar,
            new Div
            {
                Style = "flex: 1; display: flex; flex-direction: column; min-height: 0;",
                Children = [webView],
            },
            statusBar,
        };

        if (_modalOpen.Value)
        {
            rootChildren.Add(new Portal
            {
                ZOrder = OverlayZOrder.Default,
                Children =
                [
                    new Div
                    {
                        Style = "position: fixed; left: 0; top: 0; right: 0; bottom: 0; background-color: rgba(15, 23, 42, 0.55); display: flex; align-items: center; justify-content: center;",
                        Children =
                        [
                            new Div
                            {
                                Style = "width: 360px; padding: 20px; border-radius: 12px; background-color: var(--aw-surface); border: 1px solid var(--aw-border); display: flex; flex-direction: column; gap: 12px;",
                                Children =
                                [
                                    new Text("Airspace Modal Overlay") { Style = "font-size: 18px; font-weight: 600;" },
                                    new Text("打开此 Portal 浮层时，UIHost 会检测几何遮挡并自动冻结 WebView 快照，关闭后无缝恢复原生视图。") { Style = "font-size: 13px; color: var(--aw-text-muted);" },
                                    new Button { IsAccent = true, OnClick = _ => _modalOpen.Value = false, Children = [new Text("Close Modal")] },
                                ],
                            },
                        ],
                    },
                ],
            });
        }

        return new Div
        {
            Style = "width: 100%; height: 100%; display: flex; flex-direction: column; background-color: var(--aw-bg); color: var(--aw-text);",
            Children = rootChildren,
        };
    }

    void AdjustZoom(double delta)
    {
        double next = Math.Round(Math.Clamp(_zoom.Value + delta, 0.5, 2.5), 2);
        _zoom.Value = next;
    }

    void SendPing()
    {
        int seq = Interlocked.Increment(ref _pingSeq);
        _controller.PostWebMessage($"ping:{seq}");
    }

    async void EvalSample()
    {
        var dispatcher = Root?.Host?.Dispatcher;
        try
        {
            var result = await _controller.EvaluateScriptAsync("1 + 41").ConfigureAwait(false);
            string text = result.Succeeded ? $"Eval => {result.JsonResult}" : $"Eval error: {result.ErrorMessage}";
            if (dispatcher is not null) dispatcher.Post(() => _lastMessage.Value = text);
            else _lastMessage.Value = text;
        }
        catch (Exception ex)
        {
            string err = $"Eval error: {ex.Message}";
            if (dispatcher is not null) dispatcher.Post(() => _lastMessage.Value = err);
        }
    }

    void ToggleTheme()
    {
        _dark.Value = !_dark.Value;
        if (Root is { } root)
            FluentTheme.SetVariant(root, _dark.Value ? FluentThemeVariant.Dark : FluentThemeVariant.Light);
    }
}
