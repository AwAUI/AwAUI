using System;
using System.Threading.Tasks;
using AwAUI;
using AwAUI.Desktop;
using AwAUI.DevTools;
using AwAUI.Graphics;
using AwAUI.Samples.RemoteDevTools;
using AwAUI.UI;

// 用法：RemoteDevTools [ws://127.0.0.1:9230/devtools] [--token 配对令牌]
// 端点默认是 UseRemoteDevTools() 的固定端口；先按主窗口里的命令把设备端口转发到本机。
Uri endpoint = RemoteDevToolsForwarding.Endpoint(AwAppBuilder.DefaultRemoteDevToolsPort);
string? token = null;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--token" && i + 1 < args.Length) token = args[++i];
    else if (Uri.TryCreate(args[i], UriKind.Absolute, out var uri) && (uri.Scheme == "ws" || uri.Scheme == "wss")) endpoint = uri;
}

return AwAppBuilder.Create().Run(args, context => new AttachPage(endpoint, token, context), window =>
{
    window.Title = "AwAUI Remote DevTools";
    window.Size = new Size(620, 380);
});

namespace AwAUI.Samples.RemoteDevTools
{
    /// <summary>连接页：反复尝试连接端点（应用还没启动或端口还没转发时），连上后打开面板窗口；断线由会话自动重连。</summary>
    public sealed class AttachPage(Uri endpoint, string? pairingToken, AppHostContext context) : Component
    {
        readonly State<string> _status = new("Connecting…");
        RemoteDevToolsSession? _session;
        bool _unmounted;

        protected override string? GlobalStyleSheet => """
            .attach { display: flex; flex-direction: column; gap: 10px; padding: 20px; font-family: sans-serif; font-size: 13px; }
            .attach .title { font-size: 18px; font-weight: 600; }
            .attach .endpoint { font-family: monospace; color: #2563eb; }
            .attach .status { color: #475569; }
            .attach .hint { font-family: monospace; font-size: 12px; color: #334155; }
            .attach .row { display: flex; gap: 8px; }
            """;

        protected override void OnMount() => _ = ConnectLoopAsync();

        protected override void OnUnmount()
        {
            _unmounted = true;
            _session?.Dispose();
        }

        async Task ConnectLoopAsync()
        {
            var panelOptions = new DevToolsPanelOptions { Title = "AwAUI DevTools — " + endpoint, PairingToken = pairingToken };
            while (!_unmounted && _session is null)
            {
                try
                {
                    var session = await RemoteDevToolsSession.ConnectAsync(endpoint, context.Platform, context.Renderer, context.TextEngine,
                        panelOptions, openPanel: true).ConfigureAwait(false);
                    context.Platform.Dispatcher.Post(() =>
                    {
                        if (_unmounted) { session.Dispose(); return; }
                        _session = session;
                        session.Reconnected += _ => _status.Value = "Connected (reconnected)";
                        _status.Value = "Connected";
                    });
                    return;
                }
                catch (Exception ex)
                {
                    string message = "Waiting for the app… (" + ex.Message + ")";
                    context.Platform.Dispatcher.Post(() => _status.Value = message);
                    await Task.Delay(1000).ConfigureAwait(false);
                }
            }
        }

        protected override Node Build()
        {
            int port = endpoint.Port;
            return new Div
            {
                Class = "attach",
                Children =
                [
                    new Div { Class = "title", Children = ["Remote DevTools"] },
                    new Div { Children = ["Endpoint: ", new Span { Class = "endpoint", Children = [endpoint.ToString()] }] },
                    new Div { Class = "status", Children = [_status.Value] },
                    new Div { Children = ["Forward the device port to this computer first:"] },
                    new Div { Class = "hint", Children = ["Android    " + RemoteDevToolsForwarding.Adb(port)] },
                    new Div { Class = "hint", Children = ["HarmonyOS  " + RemoteDevToolsForwarding.Hdc(port)] },
                    new Div { Class = "hint", Children = ["iOS device " + RemoteDevToolsForwarding.IProxy(port)] },
                    new Div { Class = "hint", Children = ["iOS simulator: no forwarding needed (shares this computer's loopback)"] },
                    new Div
                    {
                        Class = "row",
                        Children =
                        [
                            new Button { Disabled = _session is null, OnClick = _ => _session?.Open(), Children = ["Open panel"] },
                            new Button { Disabled = _session is null, OnClick = _ => _session?.ReconnectAsync(), Children = ["Reconnect"] },
                        ],
                    },
                ],
            };
        }
    }
}
