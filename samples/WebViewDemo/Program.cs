using System;
using System.Threading;
using System.Threading.Tasks;
using AwAUI;
using AwAUI.Desktop;
using AwAUI.Platform;
using AwAUI.Themes.Fluent;
using AwAUI.UI;
using AwAUI.WebView;
using AwAUI.WebView.Desktop;
using WebViewDemo;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        bool smokeMode = Array.IndexOf(args, "--smoke") >= 0;
        bool preferGpu = !smokeMode && Array.IndexOf(args, "--software") < 0;

        WebViewDemoApplication.SmokeMode = smokeMode;

        int exitCode = AwAppBuilder.Create()
            .UsePlatformDetect()
            .UseWebView(wv => wv.RegisterCustomScheme("app", DemoAssets.CreateHandler()))
            .UseGpuRenderer(preferGpu)
            .UseDefaultTextEngine()
            .ConfigureHost(host =>
            {
                host.UseFluentTheme();
                FluentTheme.SetVariant(host.Root, FluentThemeVariant.Dark);
            })
            .Run<WebViewDemoApplication>(args);

        return smokeMode ? WebViewDemoApplication.SmokeExitCode : exitCode;
    }
}

namespace WebViewDemo
{
    public sealed class WebViewDemoApplication : Application
    {
        public static bool SmokeMode { get; set; }
        public static int SmokeExitCode { get; private set; } = 1;

        public override void OnFrameworkInitializationCompleted()
        {
            if (Lifetime is not DesktopApplicationLifetime desktop)
                return;

            WebViewDemoView? demoView = null;
            Window? mainWindow = null;

            demoView = new WebViewDemoView(view =>
            {
                if (SmokeMode && mainWindow is not null)
                    _ = RunSmokeAsync(view, mainWindow);
            });

            mainWindow = new Window(new WindowOptions
            {
                Title = "AwAUI WebView Demo",
                Size = new Size(960, 680),
            })
            {
                Content = demoView,
            };

            desktop.MainWindow = mainWindow;
        }

        static async Task RunSmokeAsync(WebViewDemoView view, Window window)
        {
            var ctrl = view.Controller;
            var navDone = new TaskCompletionSource<WebNavigationCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
            var pongTcs = new TaskCompletionSource<WebMessageReceivedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);

            ctrl.NavigationCompleted += e => navDone.TrySetResult(e);
            ctrl.WebMessageReceived += e =>
            {
                if (e.Message.StartsWith("pong:", StringComparison.Ordinal))
                    pongTcs.TrySetResult(e);
            };

            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try
            {
                // 1. 等待自定义协议页面加载完成
                var nav = await navDone.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
                if (!nav.IsSuccess)
                    throw new InvalidOperationException($"Navigation failed: {nav.ErrorMessage}");
                Console.WriteLine($"[SMOKE] 1/5 Navigation OK: {nav.Uri} (Title='{ctrl.Title}', State={ctrl.State})");

                // 2. 执行 JS 表达式
                var evalResult = await RunOnUiAsync(window, () => ctrl.EvaluateScriptAsync("1 + 41", timeoutCts.Token)).ConfigureAwait(false);
                if (!evalResult.Succeeded || !string.Equals(evalResult.JsonResult, "42", StringComparison.Ordinal))
                    throw new InvalidOperationException($"EvalScript mismatch: ok={evalResult.Succeeded}, result='{evalResult.JsonResult}', err='{evalResult.ErrorMessage}'");
                Console.WriteLine($"[SMOKE] 2/5 EvaluateScriptAsync OK: {evalResult.JsonResult}");

                // 3. 双向 window.awaui 消息往返（C# -> JS -> C#）
                await RunOnUiAsync(window, () =>
                {
                    ctrl.PostWebMessage("ping:smoke42");
                    return Task.CompletedTask;
                }).ConfigureAwait(false);
                var pong = await pongTcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
                if (!string.Equals(pong.Message, "pong:smoke42", StringComparison.Ordinal))
                    throw new InvalidOperationException($"Unexpected pong payload: '{pong.Message}'");
                Console.WriteLine($"[SMOKE] 3/5 Bidirectional bridge OK: '{pong.Message}' from '{pong.SourceOrigin}'");

                // 4. Airspace 快照截图
                bool snapped = await RunOnUiAsync(window, () => ctrl.SuspendToSnapshotAsync(timeoutCts.Token)).ConfigureAwait(false);
                if (!snapped || !ctrl.IsFrozenToSnapshot)
                    throw new InvalidOperationException($"SuspendToSnapshotAsync failed: snapped={snapped}, frozen={ctrl.IsFrozenToSnapshot}");
                await RunOnUiAsync(window, () =>
                {
                    ctrl.ResumeFromSnapshot();
                    return Task.CompletedTask;
                }).ConfigureAwait(false);
                Console.WriteLine("[SMOKE] 4/5 Snapshot capture & resume OK");

                // 5. Portal 覆盖层自动遮挡检测与冻结/恢复联动
                await RunOnUiAsync(window, () =>
                {
                    view.SetModalOpen(true);
                    return Task.CompletedTask;
                }).ConfigureAwait(false);
                await WaitConditionAsync(() => ctrl.IsAutoFrozenByOverlay, timeoutCts.Token).ConfigureAwait(false);
                await RunOnUiAsync(window, () =>
                {
                    view.SetModalOpen(false);
                    return Task.CompletedTask;
                }).ConfigureAwait(false);
                await WaitConditionAsync(() => !ctrl.IsAutoFrozenByOverlay, timeoutCts.Token).ConfigureAwait(false);
                Console.WriteLine("[SMOKE] 5/5 Overlay Airspace auto-freeze & restore OK");

                SmokeExitCode = 0;
                Console.WriteLine("[SMOKE] ALL CHECKS PASSED!");
            }
            catch (Exception ex)
            {
                SmokeExitCode = 2;
                Console.Error.WriteLine($"[SMOKE] FAILED: {ex}");
            }
            finally
            {
                PostToUi(window, () => window.Close());
            }
        }

        static void PostToUi(Window window, Action action)
        {
            var dispatcher = window.Host?.Dispatcher;
            if (dispatcher is null || dispatcher.CheckAccess()) action();
            else dispatcher.Post(action);
        }

        static Task<T> RunOnUiAsync<T>(Window window, Func<Task<T>> action)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            PostToUi(window, async () =>
            {
                try { tcs.TrySetResult(await action().ConfigureAwait(false)); }
                catch (Exception ex) { tcs.TrySetException(ex); }
            });
            return tcs.Task;
        }

        static Task RunOnUiAsync(Window window, Func<Task> action)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            PostToUi(window, async () =>
            {
                try
                {
                    await action().ConfigureAwait(false);
                    tcs.TrySetResult(true);
                }
                catch (Exception ex) { tcs.TrySetException(ex); }
            });
            return tcs.Task;
        }

        static async Task WaitConditionAsync(Func<bool> predicate, CancellationToken ct)
        {
            while (!predicate())
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(25, ct).ConfigureAwait(false);
            }
        }
    }
}
