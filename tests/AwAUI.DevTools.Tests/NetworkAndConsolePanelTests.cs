using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Diagnostics;
using AwAUI.Diagnostics.Network;
using AwAUI.Diagnostics.Protocol;

namespace AwAUI.DevTools.Tests;

/// <summary>
/// Network 面板严格懒拦截、Console 面板、主题切换与可折叠盒模型的端到端测试。
/// </summary>
public sealed class NetworkAndConsolePanelTests
{
    /// <summary>极简本地回环 HTTP 应答服务器，避免测试依赖外网。</summary>
    sealed class LoopbackHttpServer : IDisposable
    {
        readonly TcpListener _listener;
        readonly CancellationTokenSource _cts = new();
        readonly Task _loop;

        public LoopbackHttpServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _loop = Task.Run(ServeAsync);
        }

        public int Port { get; }
        public string BaseUrl => $"http://127.0.0.1:{Port}";

        async Task ServeAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) { break; }

                _ = Task.Run(() => HandleClientAsync(client));
            }
        }

        static async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    using var stream = client.GetStream();
                    var buffer = new byte[4096];
                    int read = await stream.ReadAsync(buffer).ConfigureAwait(false);
                    if (read <= 0) return;

                    string body = "{\"ok\":true,\"source\":\"loopback\"}";
                    byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
                    string header =
                        "HTTP/1.1 200 OK\r\n" +
                        "Content-Type: application/json; charset=utf-8\r\n" +
                        "X-Test-Header: awaui-devtools\r\n" +
                        $"Content-Length: {bodyBytes.Length}\r\n" +
                        "Connection: close\r\n\r\n";
                    byte[] headerBytes = Encoding.ASCII.GetBytes(header);
                    await stream.WriteAsync(headerBytes).ConfigureAwait(false);
                    await stream.WriteAsync(bodyBytes).ConfigureAwait(false);
                    await stream.FlushAsync().ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // 忽略测试关闭时的连接中断
                }
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            try { _loop.Wait(TimeSpan.FromSeconds(1)); }
            catch (Exception) { }
            _cts.Dispose();
        }
    }

    /// <summary>
    /// 连接回环测试服务器的客户端不经过系统代理：Windows 上默认代理开启了「自动检测设置」时，
    /// 每个进程的第一个请求要先做 WPAD 代理发现（WinHTTP），常常耗时数秒，与被测的拦截逻辑无关。
    /// 不用 DevToolsHttpHandler 包装的 HttpClient 仍是「普通」客户端，由全进程的诊断监听捕获。
    /// </summary>
    static HttpMessageHandler Direct() => new SocketsHttpHandler { UseProxy = false };

    static void RunHttpOnBackground(Func<Task> action)
    {
        Exception? failure = null;
        using var done = new ManualResetEventSlim();
        ThreadPool.QueueUserWorkItem(_ =>
        {
            action().ContinueWith(t =>
            {
                if (t.IsFaulted) failure = t.Exception?.GetBaseException();
                done.Set();
            }, TaskScheduler.Default);
        });
        // 本机回环请求；Windows runner 满负载时首个 HttpClient 的初始化可能就要几秒
        Assert.True(done.Wait(TimeSpan.FromSeconds(30)), "Background HTTP request timed out.");
        if (failure is not null) throw failure;
    }

    static void WaitUntil(Harness h, Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            h.Settle();
            if (condition()) return;
            Thread.Sleep(15);
        }
        h.Settle();
    }

    [Fact]
    public void Linked_capture_opens_the_request_overlapping_the_frame()
    {
        using var server = new LoopbackHttpServer();
        using var h = new Harness();
        h.Open();
        var m = h.Model;
        h.ClickPanel(h.PanelById("dt-panel-performance")!);
        h.ClickPanel(h.PanelById("dt-link-events")!);
        WaitUntil(h, () => m.NetworkEnabled);
        RunHttpOnBackground(async () =>
        {
            using var client = DevToolsHttpHandler.CreateClient(Direct());
            Assert.Contains("loopback", await client.GetStringAsync(server.BaseUrl + "/layout?private=hidden"));
        });
        // 网络监控是进程级的：并行运行的其他测试（例如 /devtools 的 WebSocket 升级）也会出现在列表里，按路径找本测试的请求
        static bool IsLayout(NetworkRequestEntry r) => r.Completed && r.Url.Contains("/layout", StringComparison.Ordinal);
        WaitUntil(h, () => m.NetworkRequests.Any(IsLayout));
        var request = m.NetworkRequests.First(IsLayout);
        var frame = new PerfFrameEntry { FrameId = 8, Timestamp = (long)request.TimestampMs + 2, TotalMs = 5 };
        m.PinFrame(frame);
        h.App.DevTools!.Agent.Console.Log(LogLevel.Info, "Layout calculated");
        h.Settle();
        var timeline = h.PanelById("dt-related-timeline")!;
        Assert.True(timeline.TextContent.Contains("/layout", StringComparison.Ordinal),
            "Timeline does not list the overlapping request: " + timeline.TextContent);
        Assert.DoesNotContain("private=hidden", timeline.TextContent);
        var items = InspectorModel.NearestEvents(m.RelatedEvents(frame), RelatedTimeline.MaxRows);
        int index = items.FindIndex(row => row.RequestId == request.Id);
        Assert.True(index >= 0);
        h.ClickPanel(h.PanelById("dt-related-" + index)!);
        Assert.Equal(PanelTab.Network, m.ActivePanel);
        Assert.Equal(request.Id, m.SelectedNetworkId);
        h.ClickPanel(h.PanelById("dt-panel-elements")!);
        WaitUntil(h, () => !m.NetworkEnabled);
        Assert.False(m.NetworkEnabled);
    }

    [Fact]
    public void Nearby_events_keep_the_closest_rows_in_time_order()
    {
        var events = Enumerable.Range(0, 20)
            .Select(i => new InspectorModel.RelatedEvent(-90 + i * 4, "log " + i, null, "log " + i))
            .Append(new InspectorModel.RelatedEvent(-2, "GET /layout", "r1", null))
            .OrderBy(e => e.Offset)
            .ToList();
        var shown = InspectorModel.NearestEvents(events, 12);
        Assert.Equal(12, shown.Count);
        Assert.Contains(shown, e => e.RequestId == "r1");
        Assert.Equal(shown.OrderBy(e => e.Offset), shown);
        double farthestShown = shown.Max(e => Math.Abs(e.Offset));
        Assert.All(events.Except(shown), e => Assert.True(Math.Abs(e.Offset) >= farthestShown));
        Assert.Same(events, InspectorModel.NearestEvents(events, 100));
    }

    [Fact]
    public void Network_is_strictly_lazy_and_captures_both_plain_and_handler_requests()
    {
        using var server = new LoopbackHttpServer();
        using var h = new Harness();
        h.Open();
        var model = h.Model;
        var networkDomain = h.App.DevTools!.Agent.Network;

        // 1. 默认停留在 Elements Tab：严格不拦截任何请求
        Assert.Equal(PanelTab.Elements, model.ActivePanel);
        Assert.False(model.NetworkEnabled);
        Assert.False(networkDomain.IsCapturing);
        Assert.False(NetworkCaptureGate.IsActive);

        RunHttpOnBackground(async () =>
        {
            using var preClient = new HttpClient(Direct());
            using var preHandlerClient = DevToolsHttpHandler.CreateClient(Direct());
            var r1 = await preClient.GetStringAsync(server.BaseUrl + "/before-open-plain");
            var r2 = await preHandlerClient.GetStringAsync(server.BaseUrl + "/before-open-handler");
            Assert.Contains("loopback", r1);
            Assert.Contains("loopback", r2);
        });
        h.Settle();
        Assert.Empty(model.NetworkRequests);

        // 2. 用户打开 Network Tab：激活拦截
        h.ClickPanel(h.PanelById("dt-panel-network")!);
        WaitUntil(h, () => model.NetworkRecording && networkDomain.IsCapturing);
        Assert.Equal(PanelTab.Network, model.ActivePanel);
        Assert.True(model.NetworkRecording);
        Assert.True(networkDomain.IsCapturing);
        Assert.True(NetworkCaptureGate.IsActive);
        Assert.NotNull(h.PanelById("dt-network-view"));

        // 3. 发起普通 HttpClient 请求（零配置全进程自动拦截）+ DevToolsHttpHandler POST 请求（完整 Headers + Body）
        RunHttpOnBackground(async () =>
        {
            using var plainClient = new HttpClient(Direct());
            using var handlerClient = DevToolsHttpHandler.CreateClient(Direct());
            await plainClient.GetStringAsync(server.BaseUrl + "/api/plain-auto?foo=bar");
            using var content = new StringContent("{\"hello\":\"world\"}", Encoding.UTF8, "application/json");
            using var req = new HttpRequestMessage(HttpMethod.Post, server.BaseUrl + "/api/with-handler?page=1")
            {
                Content = content,
            };
            req.Headers.Add("X-Client-Id", "devtools-test");
            using var resp = await handlerClient.SendAsync(req);
            resp.EnsureSuccessStatusCode();
            _ = await resp.Content.ReadAsStringAsync();
        });

        // 其他并行测试的请求也可能进入列表，按 URL 等待本测试自己的两条请求完成。
        static bool Done(NetworkRequestEntry r, string path) => r.Completed && r.Url.Contains(path, StringComparison.Ordinal);
        WaitUntil(h, () => model.NetworkRequests.Any(r => Done(r, "/api/plain-auto")) && model.NetworkRequests.Any(r => Done(r, "/api/with-handler")));

        Assert.True(model.NetworkRequests.Count >= 2, $"Expected >=2 requests, got {model.NetworkRequests.Count}");
        var plainEntry = Assert.Single(model.NetworkRequests, r => r.Url.Contains("/api/plain-auto", StringComparison.Ordinal));
        Assert.Equal("GET", plainEntry.Method);
        Assert.Equal(200, plainEntry.Status);

        var handlerEntry = Assert.Single(model.NetworkRequests, r => r.Url.Contains("/api/with-handler", StringComparison.Ordinal));
        Assert.Equal("POST", handlerEntry.Method);
        Assert.Equal(200, handlerEntry.Status);
        Assert.Single(handlerEntry.QueryParams, kv => kv.Key == "page" && kv.Value == "1");
        Assert.True(handlerEntry.HasHeaders);
        Assert.Contains(handlerEntry.RequestHeaders, kv => kv.Key.Equals("X-Client-Id", StringComparison.OrdinalIgnoreCase) && kv.Value == "devtools-test");
        Assert.Contains(handlerEntry.ResponseHeaders, kv => kv.Key.Equals("X-Test-Header", StringComparison.OrdinalIgnoreCase) && kv.Value == "awaui-devtools");
        Assert.True(handlerEntry.HasRequestBody);
        Assert.True(handlerEntry.HasResponseBody);

        // 4. 点击请求并在详情抽屉查看 Response Body
        model.SelectNetworkRequest(handlerEntry.Id);
        model.SetNetworkDetailTab(NetworkDetailTab.Response);
        WaitUntil(h, () => handlerEntry.ResponseBodyLoaded);
        Assert.Contains("\"ok\":true", handlerEntry.ResponseBodyText);

        model.SetNetworkDetailTab(NetworkDetailTab.Payload);
        WaitUntil(h, () => handlerEntry.RequestBodyLoaded);
        Assert.Contains("\"hello\":\"world\"", handlerEntry.RequestBodyText);

        // 5. 离开 Network Tab：立即停止拦截，后续请求不再被捕获
        h.ClickPanel(h.PanelById("dt-panel-elements")!);
        WaitUntil(h, () => !networkDomain.IsCapturing && !NetworkCaptureGate.IsActive);
        Assert.Equal(PanelTab.Elements, model.ActivePanel);
        Assert.False(model.NetworkRecording);
        Assert.False(networkDomain.IsCapturing);
        Assert.False(NetworkCaptureGate.IsActive);

        RunHttpOnBackground(async () =>
        {
            using var postClient = new HttpClient(Direct());
            using var postHandlerClient = DevToolsHttpHandler.CreateClient(Direct());
            await postClient.GetStringAsync(server.BaseUrl + "/after-leave-plain");
            await postHandlerClient.GetStringAsync(server.BaseUrl + "/after-leave-handler");
        });
        Thread.Sleep(60);
        h.Settle();
        Assert.DoesNotContain(model.NetworkRequests, r => r.Url.Contains("/after-leave", StringComparison.Ordinal));
    }

    [Fact]
    public void Console_panel_streams_logs_and_invokes_registered_commands()
    {
        using var h = new Harness();
        var consoleDomain = h.App.DevTools!.Agent.Console;
        consoleDomain.RegisterCommand("ping", "Ping target", _ => "pong!");
        consoleDomain.Log(LogLevel.Info, "App booted");
        consoleDomain.Log(LogLevel.Error, "Simulated error");

        h.Open();
        var model = h.Model;

        h.ClickPanel(h.PanelById("dt-panel-console")!);
        WaitUntil(h, () => model.ConsoleEntries.Count >= 2);
        Assert.Equal(PanelTab.Console, model.ActivePanel);
        Assert.NotNull(h.PanelById("dt-console-view"));
        Assert.Contains(model.ConsoleEntries, e => e.Message == "App booted" && e.Level == "info");
        Assert.Contains(model.ConsoleEntries, e => e.Message == "Simulated error" && e.Level == "error");

        // 级别筛选
        model.SetConsoleLevelFilter(ConsoleLevelFilter.Error);
        var errorsOnly = model.GetFilteredConsoleEntries();
        Assert.Single(errorsOnly);
        Assert.Equal("Simulated error", errorsOnly[0].Message);

        // 执行 Console 命令
        model.SetConsoleLevelFilter(ConsoleLevelFilter.All);
        model.SubmitConsoleCommand("ping");
        WaitUntil(h, () => model.ConsoleEntries.Any(e => e.Level == "result" && e.Message == "pong!"));
        Assert.Contains(model.ConsoleEntries, e => e.Level == "result" && e.Message == "pong!");
    }

    [Fact]
    public void Theme_toggle_and_collapsible_box_model_update_ui()
    {
        using var h = new Harness();
        h.Open();
        var model = h.Model;

        // 浅色 → 深色 → 浅色
        Assert.False(model.DarkTheme);
        h.ClickPanel(h.PanelById("dt-theme-toggle")!);
        h.Settle();
        Assert.True(model.DarkTheme);

        h.ClickPanel(h.PanelById("dt-theme-toggle")!);
        h.Settle();
        Assert.False(model.DarkTheme);

        // 折叠与展开 BoxModel
        Assert.True(model.BoxModelExpanded);
        h.ClickPanel(h.PanelById("dt-box-toggle")!);
        h.Settle();
        Assert.False(model.BoxModelExpanded);

        h.ClickPanel(h.PanelById("dt-box-toggle")!);
        h.Settle();
        Assert.True(model.BoxModelExpanded);
    }
}
