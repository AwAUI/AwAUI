using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.UI;
using AwAUI.WebView.Win32;
using Xunit;

namespace AwAUI.WebView.UnitTests;

public sealed class WebViewControllerTests
{
    [Fact]
    public void Navigation_completion_does_not_invent_http_status_codes()
    {
        var uri = new Uri("https://example.com/");
        var successfulNavigation = new WebNavigationCompletedEventArgs(uri, isSuccess: true);
        var failedNavigation = new WebNavigationCompletedEventArgs(uri, isSuccess: false, errorMessage: "Network unavailable.");
        var httpErrorPage = new WebNavigationCompletedEventArgs(uri, isSuccess: true, httpStatusCode: 404);
        var httpErrorNavigation = new WebNavigationCompletedEventArgs(
            uri,
            isSuccess: false,
            httpStatusCode: 404,
            errorMessage: "HTTP 404",
            platformErrorCode: 0);

        Assert.Null(successfulNavigation.HttpStatusCode);
        Assert.Null(successfulNavigation.PlatformErrorCode);
        Assert.Null(failedNavigation.HttpStatusCode);
        Assert.Equal("Network unavailable.", failedNavigation.ErrorMessage);
        Assert.Equal(404, httpErrorPage.HttpStatusCode);
        Assert.True(httpErrorPage.IsSuccess);
        Assert.Equal(404, httpErrorNavigation.HttpStatusCode);
        Assert.Equal(0, httpErrorNavigation.PlatformErrorCode);
        Assert.False(httpErrorNavigation.IsSuccess);
    }

    static (HeadlessPlatform Platform, HeadlessWindow Window, UIHost Host) CreateTestHost(Node root, bool enableNativeHost = true)
    {
        var platform = new HeadlessPlatform();
        var options = new WindowOptions { Size = new Size(800, 600) };
        var window = (HeadlessWindow)platform.CreateWindow(options);
        window.NativeViewHostManager.Enabled = enableNativeHost;
        var host = new UIHost(window, new SoftwareRenderBackend(), new DefaultTextEngine(new FontCollection()),
            platform.Dispatcher, platform.HeadlessSettings, options);
        window.Show();
        host.Mount(root);
        host.RunFrame();
        return (platform, window, host);
    }

    [Fact]
    public void Win32_webview_requires_an_sta_apartment()
    {
        Win32WebViewBackend.EnsureSta(ApartmentState.STA);

        var exception = Assert.Throws<WebViewInitializationException>(
            () => Win32WebViewBackend.EnsureSta(ApartmentState.MTA));

        Assert.Equal(WebViewFailureReason.ThreadingModelUnsupported, exception.Reason);
        Assert.Contains("STA", exception.Message);
        Assert.Contains("MTA", exception.Message);
    }

    [Fact]
    public async Task Deferred_initialization_coalesces_navigations_and_replays_pending_commands_in_order()
    {
        var backend = new HeadlessWebViewBackend
        {
            DeferInitialization = true,
            ScriptEvaluator = s => WebScriptResult.Ok($"\"eval:{s}\""),
        };

        var options = new WebViewCreationOptions { EnableDevTools = true };
        var controller = new WebViewController(options);
        var states = new List<WebViewState>();
        controller.StateChanged += e => states.Add(e.CurrentState);

        // 初始化前依次调用多个命令
        controller.AddPreloadScript("window.__early = 1;");
        var customHandler = new StaticFolderResourceHandler(Path.GetTempPath());
        controller.RegisterResourceHandler("app", customHandler);
        controller.ZoomFactor = 1.5;
        controller.Navigate(new Uri("https://first.example/"));
        controller.Navigate(new Uri("https://final.example/"));
        var evalTask = controller.EvaluateScriptAsync("1 + 1");
        using var cancelCts = new CancellationTokenSource();
        var canceledEvalTask = controller.EvaluateScriptAsync("should_cancel", cancelCts.Token);
        controller.PostWebMessage("{\"hello\":1}");

        // 在 Ready 之前取消第二个脚本任务
        cancelCts.Cancel();
        Assert.True(canceledEvalTask.IsCanceled);

        var view = new WebView
        {
            Controller = controller,
            Backend = backend,
            Style = "width: 400px; height: 300px;",
        };

        var (platform, window, host) = CreateTestHost(view);
        using (host)
        using (controller)
        {
            Assert.Equal(WebViewState.Initializing, controller.State);
            Assert.Equal(1, backend.PendingInitializationCount);
            Assert.False(evalTask.IsCompleted);

            // 放行异步初始化并在 UI 线程排空调度器直到进入 Ready
            var instance = backend.CompleteNextInitialization();
            DrainUntil(platform, () => controller.State == WebViewState.Ready);
            host.RunFrame();

            Assert.Equal(WebViewState.Ready, controller.State);
            Assert.Equal(new[] { WebViewState.Attaching, WebViewState.Initializing, WebViewState.Ready }, states);

            // 预加载脚本包含内置 window.awaui 垫片 + 用户脚本，且在导航前应用
            Assert.Equal(2, instance.PreloadScripts.Count);
            Assert.Contains("window.awaui", instance.PreloadScripts[0]);
            Assert.Equal("window.__early = 1;", instance.PreloadScripts[1]);

            // 自定义协议处理器已注册
            Assert.True(instance.ResourceHandlers.ContainsKey("app"));

            // 两次初始化前 Navigate 合并为最后一次
            Assert.Single(instance.NavigatedUris);
            Assert.Equal(new Uri("https://final.example/"), instance.NavigatedUris[0]);

            // 原生槽位已在 UI 线程完成布局同步
            var slot = Assert.Single(window.NativeViewHostManager.ActiveSlots);
            Assert.Equal(instance.NativeHandle, slot.Handle);
            Assert.Equal(new Rect(0, 0, 400, 300), slot.LastLayout!.Value.Bounds);

            // 缩放、脚本求值与消息全部按序回放；被取消的脚本未执行
            Assert.Equal(1.5, instance.ZoomFactor);
            var evalResult = await evalTask;
            Assert.True(evalResult.Succeeded);
            Assert.Equal("\"eval:1 + 1\"", evalResult.JsonResult);
            Assert.Single(instance.EvaluatedScripts);
            Assert.Equal("1 + 1", instance.EvaluatedScripts[0]);
            Assert.Single(instance.PostedMessages);
            Assert.Equal("{\"hello\":1}", instance.PostedMessages[0]);
        }
    }

    [Fact]
    public void Background_thread_initialization_completion_marshals_back_to_ui_dispatcher()
    {
        var backend = new HeadlessWebViewBackend { DeferInitialization = true };
        var controller = new WebViewController();
        int uiThreadId = Environment.CurrentManagedThreadId;
        int readyThreadId = -1;
        controller.StateChanged += e =>
        {
            if (e.CurrentState == WebViewState.Ready) readyThreadId = Environment.CurrentManagedThreadId;
        };

        var (platform, window, host) = CreateTestHost(new WebView
        {
            Controller = controller,
            Backend = backend,
            Style = "width: 240px; height: 180px;",
        });

        using (host)
        using (controller)
        {
            Assert.Equal(WebViewState.Initializing, controller.State);
            using var done = new ManualResetEventSlim(false);
            var bgThread = new Thread(() =>
            {
                backend.CompleteNextInitialization();
                done.Set();
            })
            {
                IsBackground = true,
            };
            bgThread.Start();
            Assert.True(done.Wait(TimeSpan.FromSeconds(2)));

            // 排空主线程调度器并跑一帧
            DrainUntil(platform, () => controller.State == WebViewState.Ready);

            Assert.Equal(WebViewState.Ready, controller.State);
            Assert.Equal(uiThreadId, readyThreadId);
            host.RunFrame();
            Assert.Single(window.NativeViewHostManager.ActiveSlots);
        }
    }

    [Fact]
    public async Task Origin_whitelist_and_max_message_size_guard_incoming_messages()
    {
        var backend = new HeadlessWebViewBackend();
        var options = new WebViewCreationOptions
        {
            MaxWebMessageBytes = 32,
        };
        options.AllowedMessageOrigins.Add("https://trusted.example");
        options.AllowedMessageOrigins.Add("app://local");

        var controller = new WebViewController(options);
        var received = new List<WebMessageReceivedEventArgs>();
        controller.WebMessageReceived += e => received.Add(e);

        var (_, _, host) = CreateTestHost(new WebView
        {
            Controller = controller,
            Backend = backend,
            Style = "width: 320px; height: 240px;",
        });

        using (host)
        using (controller)
        {
            await WaitUntilAsync(() => controller.State == WebViewState.Ready);
            var instance = Assert.Single(backend.Instances);

            // 允许的来源（含大小写与默认端口归一化）
            instance.SimulateWebMessageFromPage("{\"ok\":true}", "HTTPS://TRUSTED.EXAMPLE:443/");
            instance.SimulateWebMessageFromPage("hi", "app://local/");
            // 恶意来源：被拦截
            instance.SimulateWebMessageFromPage("steal", "https://evil.example");
            // 超出 32 字节上限：被丢弃
            instance.SimulateWebMessageFromPage(new string('a', 64), "https://trusted.example");

            Assert.Equal(2, received.Count);
            Assert.Equal("{\"ok\":true}", received[0].Message);
            Assert.Equal("hi", received[1].Message);
            Assert.Equal(1, controller.BlockedOriginMessageCount);
            Assert.Equal(1, controller.DroppedOversizedMessageCount);
        }
    }

    [Fact]
    public void KeepAlive_detach_policy_preserves_instance_across_remount()
    {
        var backend = new HeadlessWebViewBackend();
        var controller = new WebViewController(new WebViewCreationOptions
        {
            DetachPolicy = WebViewDetachPolicy.KeepAlive,
        });

        var (platform, window, host) = CreateTestHost(new WebView
        {
            Controller = controller,
            Backend = backend,
            Style = "width: 300px; height: 200px;",
        });

        using (host)
        using (controller)
        {
            platform.RunFrame();
            Assert.Equal(WebViewState.Ready, controller.State);
            var instance = Assert.Single(backend.Instances);
            Assert.False(instance.IsDisposed);

            // 卸载组件：KeepAlive 下进入 Detached 但原生实例保持存活
            host.Root.Unmount();
            Assert.Equal(WebViewState.Detached, controller.State);
            Assert.False(instance.IsDisposed);
            Assert.Empty(window.NativeViewHostManager.ActiveSlots);

            // 重新挂载同一个控制器：复用原实例，不新建第二个
            host.Mount(new WebView
            {
                Controller = controller,
                Backend = backend,
                Style = "width: 500px; height: 260px;",
            });
            host.RunFrame();

            Assert.Equal(WebViewState.Ready, controller.State);
            Assert.Single(backend.Instances);
            var slot = Assert.Single(window.NativeViewHostManager.ActiveSlots);
            Assert.Equal(instance.NativeHandle, slot.Handle);
            Assert.Equal(new Rect(0, 0, 500, 260), slot.LastLayout!.Value.Bounds);
        }

        Assert.Equal(WebViewState.Disposed, controller.State);
        Assert.True(backend.Instances[0].IsDisposed);
    }

    [Fact]
    public async Task Reports_structured_failure_when_native_host_or_runtime_missing()
    {
        // 1. 平台不支持 NativeViewHostManager
        var backend = new HeadlessWebViewBackend();
        var c1 = new WebViewController();
        WebViewInitializationFailedEventArgs? fail1 = null;
        c1.InitializationFailed += e => fail1 = e;

        var (_, _, host1) = CreateTestHost(new WebView { Controller = c1, Backend = backend }, enableNativeHost: false);
        using (host1)
        using (c1)
        {
            Assert.Equal(WebViewState.Failed, c1.State);
            Assert.NotNull(fail1);
            Assert.Equal(WebViewFailureReason.NativeHostUnsupported, fail1!.Reason);
        }

        // 2. 缺失底层 Runtime（例如未装 WebView2 Runtime）
        var failingBackend = new HeadlessWebViewBackend
        {
            SimulatedFailure = WebViewFailureReason.RuntimeNotFound,
            SimulatedFailureMessage = "WebView2 Runtime not installed.",
        };
        var c2 = new WebViewController();
        WebViewInitializationFailedEventArgs? fail2 = null;
        c2.InitializationFailed += e => fail2 = e;
        var pendingEval = c2.EvaluateScriptAsync("1+1");

        var (_, _, host2) = CreateTestHost(new WebView { Controller = c2, Backend = failingBackend });
        using (host2)
        using (c2)
        {
            var res = await pendingEval;
            Assert.False(res.Succeeded);
            Assert.Equal(WebViewState.Failed, c2.State);
            Assert.NotNull(fail2);
            Assert.Equal(WebViewFailureReason.RuntimeNotFound, fail2!.Reason);
            Assert.Equal("WebView2 Runtime not installed.", c2.FailureMessage);
            Assert.Contains("WebView2 Runtime not installed.", res.ErrorMessage);

            var laterEval = await c2.EvaluateScriptAsync("2 + 2");
            Assert.False(laterEval.Succeeded);
            Assert.Contains("WebView2 Runtime not installed.", laterEval.ErrorMessage);
        }
    }

    [Fact]
    public async Task Snapshot_freeze_and_process_termination_auto_reload_work_end_to_end()
    {
        var backend = new HeadlessWebViewBackend();
        var controller = new WebViewController();
        controller.ProcessTerminated += e =>
        {
            if (e.Kind == WebProcessTerminationKind.Crashed) e.ShouldReload = true;
        };

        var (platform, window, host) = CreateTestHost(new WebView
        {
            Controller = controller,
            Backend = backend,
            Style = "width: 300px; height: 200px;",
        });

        using (host)
        using (controller)
        {
            platform.RunFrame();
            Assert.Equal(WebViewState.Ready, controller.State);
            host.RunFrame();
            var instance = Assert.Single(backend.Instances);
            var slot = Assert.Single(window.NativeViewHostManager.ActiveSlots);
            Assert.True(slot.LastLayout!.Value.IsVisible);

            // Airspace 冻结为快照（HeadlessWebViewBackend 同步完成，不离开 UI 线程）
            Assert.True(await controller.SuspendToSnapshotAsync());
            Assert.True(controller.IsFrozenToSnapshot);
            host.RunFrame();
            Assert.False(slot.LastLayout!.Value.IsVisible);

            // 恢复原生覆盖层
            controller.ResumeFromSnapshot();
            Assert.False(controller.IsFrozenToSnapshot);
            host.RunFrame();
            Assert.True(slot.LastLayout!.Value.IsVisible);

            // 模拟渲染进程崩溃 → 处理器要求自动重载
            instance.SimulateProcessTerminated(WebProcessTerminationKind.Crashed);
            Assert.Equal(1, instance.ReloadCount);
        }
    }

    [Fact]
    public async Task Public_capture_snapshot_returns_independent_bitmap_and_respects_state_and_cancellation()
    {
        var backend = new HeadlessWebViewBackend();
        var controller = new WebViewController();
        Assert.Null(await controller.CaptureSnapshotAsync());

        var view = new WebView
        {
            Controller = controller,
            Backend = backend,
            Style = "width: 300px; height: 200px;",
        };
        var (platform, _, host) = CreateTestHost(view);
        try
        {
            platform.RunFrame();
            Assert.Equal(WebViewState.Ready, controller.State);
            Assert.True(controller.Capabilities.HasFlag(WebViewCapabilities.SnapshotCapture));
            Assert.False(controller.IsFrozenToSnapshot);

            using (var bitmap = await controller.CaptureSnapshotAsync())
            {
                Assert.NotNull(bitmap);
                Assert.Equal(new PixelSize(4, 4), bitmap!.Size);
            }
            using (var bitmap = await view.CaptureSnapshotAsync())
            {
                Assert.NotNull(bitmap);
            }
            Assert.False(controller.IsFrozenToSnapshot);

            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => controller.CaptureSnapshotAsync(cts.Token));
        }
        finally
        {
            host.Dispose();
            controller.Dispose();
        }
        Assert.Null(await controller.CaptureSnapshotAsync());
    }

    [Fact]
    public async Task Public_capture_snapshot_from_background_thread_marshals_to_ui_dispatcher()
    {
        var backend = new HeadlessWebViewBackend();
        var controller = new WebViewController();
        var (platform, _, host) = CreateTestHost(new WebView
        {
            Controller = controller,
            Backend = backend,
            Style = "width: 300px; height: 200px;",
        });
        try
        {
            platform.RunFrame();
            var capture = Task.Run(async () => await controller.CaptureSnapshotAsync());
            await WaitUntilAsync(() =>
            {
                platform.RunFrame();
                return capture.IsCompleted;
            });
            using var bitmap = await capture;
            Assert.NotNull(bitmap);
        }
        finally
        {
            host.Dispose();
            controller.Dispose();
        }
    }

    [Fact]
    public async Task Static_folder_resource_handler_serves_files_and_blocks_path_traversal()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "awaui_wv_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "index.html"), "<h1>Hello AwAUI</h1>", Encoding.UTF8);
            var handler = new StaticFolderResourceHandler(tempDir);

            using var ok = await handler.HandleAsync(new WebResourceRequest(new Uri("app://local/")), CancellationToken.None);
            Assert.NotNull(ok);
            Assert.Equal(200, ok!.StatusCode);
            Assert.Equal("text/html; charset=utf-8", ok.ContentType);
            using (var reader = new StreamReader(ok.Content, Encoding.UTF8))
                Assert.Equal("<h1>Hello AwAUI</h1>", await reader.ReadToEndAsync());

            using var traversal = await handler.HandleAsync(
                new WebResourceRequest(new Uri("app://local/%2e%2e/secret.txt")),
                CancellationToken.None);
            Assert.NotNull(traversal);
            Assert.Equal(403, traversal!.StatusCode);

            using var missing = await handler.HandleAsync(
                new WebResourceRequest(new Uri("app://local/missing.js")),
                CancellationToken.None);
            Assert.NotNull(missing);
            Assert.Equal(404, missing!.StatusCode);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Bridge_protocol_normalizes_document_url_to_origin()
    {
        Assert.Equal("https://example.com", WebViewBridgeProtocol.NormalizeOrigin("HTTPS://Example.COM:443/path/page.html?q=1#top"));
        Assert.Equal("http://127.0.0.1:8080", WebViewBridgeProtocol.NormalizeOrigin("http://127.0.0.1:8080/a/b.html"));
        Assert.Equal("app://local", WebViewBridgeProtocol.NormalizeOrigin("app://local/index.html"));
    }

    [Fact]
    public void Bridge_protocol_escapes_dangerous_characters_in_js_literals()
    {
        string encoded = WebViewBridgeProtocol.EncodeJsStringLiteral("a\"b\\c\n</script>\u2028\u2029");
        Assert.StartsWith("\"", encoded);
        Assert.EndsWith("\"", encoded);
        Assert.DoesNotContain("\n", encoded);
        Assert.DoesNotContain("</script>", encoded);
        Assert.Contains("\\u003C", encoded);
        Assert.Contains("\\u2028", encoded);
        Assert.Contains("\\u2029", encoded);
    }

    [Fact]
    public void Bridge_protocol_encoder_matches_reference_escaping_for_random_input()
    {
        var rng = new Random(12345);
        char[] alphabet = { 'a', 'Z', '0', ' ', '\\', '"', '\'', '<', '>', '/', '\r', '\n', '\t', '\b', '\f', '\0', '\u0001', '\u001F', '\u007F', '\u2028', '\u2029', '\u4E2D', '\uD83D', '\uDE00' };
        for (int iter = 0; iter < 500; iter++)
        {
            int len = iter < 10 ? iter : rng.Next(0, 300);
            var chars = new char[len];
            for (int i = 0; i < len; i++) chars[i] = alphabet[rng.Next(alphabet.Length)];
            string input = new string(chars);
            string expected = ReferenceEncode(input);
            Assert.Equal(expected, WebViewBridgeProtocol.EncodeJsStringLiteral(input));
            Assert.Equal("window.__awaui_dispatch && window.__awaui_dispatch(" + expected + ");", WebViewBridgeProtocol.BuildDispatchCall(input));
            Assert.Equal("f(" + expected + ")()", WebViewBridgeProtocol.WrapJsStringLiteral("f(", input, ")()"));
        }

        // 超过向量计数的分批边界（4096 块 × 8 码元）且转义稀疏/密集交替，覆盖 SIMD 跳段与逐字符密集区的切换
        foreach (int density in new[] { 3, 40, 5000 })
        {
            var big = new char[100_003];
            for (int i = 0; i < big.Length; i++)
                big[i] = rng.Next(density) == 0 ? alphabet[rng.Next(alphabet.Length)] : (char)('a' + i % 26);
            string input = new string(big);
            Assert.Equal(ReferenceEncode(input), WebViewBridgeProtocol.EncodeJsStringLiteral(input));
        }
        Assert.Equal("\"\"", WebViewBridgeProtocol.EncodeJsStringLiteral(string.Empty));
        Assert.Equal("window.__awaui_dispatch && window.__awaui_dispatch(\"\");", WebViewBridgeProtocol.BuildDispatchCall(null!));
    }

    // 优化前的逐字符 StringBuilder 实现，作为转义语义基准
    static string ReferenceEncode(string value)
    {
        var sb = new StringBuilder(value.Length + 8);
        sb.Append('"');
        foreach (char c in value)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\r': sb.Append("\\r"); break;
                case '\n': sb.Append("\\n"); break;
                case '\t': sb.Append("\\t"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '<': sb.Append("\\u003C"); break;
                case '\u2028': sb.Append("\\u2028"); break;
                case '\u2029': sb.Append("\\u2029"); break;
                default:
                    if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("X4"));
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    [Fact]
    public async Task Message_size_guard_counts_utf8_bytes_and_origin_cache_tracks_each_source()
    {
        var backend = new HeadlessWebViewBackend();
        var options = new WebViewCreationOptions { MaxWebMessageBytes = 32 };
        options.AllowedMessageOrigins.Add("http://localhost:5173");

        var controller = new WebViewController(options);
        var received = new List<string>();
        controller.WebMessageReceived += e => received.Add(e.Message);

        var (_, _, host) = CreateTestHost(new WebView
        {
            Controller = controller,
            Backend = backend,
            Style = "width: 320px; height: 240px;",
        });

        using (host)
        using (controller)
        {
            await WaitUntilAsync(() => controller.State == WebViewState.Ready);
            var instance = Assert.Single(backend.Instances);
            const string ok = "http://localhost:5173";

            instance.SimulateWebMessageFromPage(new string('a', 32), ok);         // 32 B：恰好允许
            instance.SimulateWebMessageFromPage(new string('a', 33), ok);         // 33 B：长度即超限
            instance.SimulateWebMessageFromPage(new string('\u4E2D', 10), ok);    // 30 B：需精确计数，允许
            instance.SimulateWebMessageFromPage(new string('\u4E2D', 11), ok);    // 33 B：需精确计数，丢弃
            instance.SimulateWebMessageFromPage("x", "http://localhost:5174");    // 端口不同：拦截
            instance.SimulateWebMessageFromPage("y", "http://localhost:5174");    // 命中缓存仍拦截
            instance.SimulateWebMessageFromPage("z", "HTTP://LOCALHOST:5173/");   // 归一化后允许
            instance.SimulateWebMessageFromPage("w", "");                         // 无来源：拦截

            Assert.Equal(new[] { new string('a', 32), new string('\u4E2D', 10), "z" }, received);
            Assert.Equal(2, controller.DroppedOversizedMessageCount);
            Assert.Equal(3, controller.BlockedOriginMessageCount);
        }
    }

    [Fact]
    public void Resource_responses_from_bytes_expose_buffer_for_zero_copy_forwarding()
    {
        var bytes = new byte[] { 1, 2, 3 };
        using var response = WebResourceResponse.FromBytes(bytes);
        var ms = Assert.IsType<MemoryStream>(response.Content);
        Assert.True(ms.TryGetBuffer(out var seg));
        Assert.Same(bytes, seg.Array);
        Assert.False(ms.CanWrite);

        using var text = WebResourceResponse.FromText("hé");
        Assert.True(((MemoryStream)text.Content).TryGetBuffer(out var tseg));
        Assert.Equal(Encoding.UTF8.GetBytes("hé"), tseg.ToArray());
    }

    static void DrainUntil(HeadlessPlatform platform, Func<bool> predicate, int timeoutMs = 2000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!predicate())
        {
            platform.RunFrame();
            if (predicate()) return;
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("Condition was not met within timeout.");
            Thread.Sleep(2);
        }
    }

    static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMs = 2000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!predicate())
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("Condition was not met within timeout.");
            await Task.Delay(5);
        }
    }
}
