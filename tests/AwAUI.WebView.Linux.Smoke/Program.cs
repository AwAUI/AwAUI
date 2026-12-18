using System;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Desktop;
using AwAUI.Linux.Gtk;
using AwAUI.Platform;
using AwAUI.Rhi.Vulkan;
using AwAUI.UI;
using AwAUI.Wayland;
using AwAUI.X11;

namespace AwAUI.WebView.Linux.Smoke;

/// <summary>真实 Wayland + WPE 冒烟。页面、字体回退和脚本均无需联网。</summary>
internal static class Program
{
    static int Main(string[] args)
    {
        bool interactive = Array.IndexOf(args, "--interactive") >= 0;
        bool expectMissing = Array.IndexOf(args, "--expect-missing") >= 0;
        bool expectVulkan = Array.IndexOf(args, "--expect-vulkan") >= 0;
        bool gtk = Array.IndexOf(args, "--gtk") >= 0;
        bool x11 = Array.IndexOf(args, "--x11") >= 0;
        bool wpe = !gtk && !x11;
        if ((gtk && x11) || (!wpe && (expectVulkan || expectMissing))) return 2;
        int libraryIndex = Array.IndexOf(args, "--wpe-library");
        if (libraryIndex >= 0 && (!wpe || libraryIndex + 1 == args.Length
            || !System.IO.Path.IsPathFullyQualified(args[libraryIndex + 1]))) return 2;
        using var timeout = new CancellationTokenSource();
        using var controller = new WebViewController(new WebViewCreationOptions
        {
            IsIncognito = true,
            CustomSchemes = { new CustomSchemeRegistration("awaview") },
        });
        var backend = new LinuxWebViewBackend
        {
            PrepareWpeRuntimeAsync = libraryIndex < 0 ? null : async ct =>
            {
                await Task.Yield();
                ct.ThrowIfCancellationRequested();
                Console.WriteLine("preparing private WPE library");
                return args[libraryIndex + 1];
            },
        };
        WebViewRegistry.RegisterDefault(backend);
        controller.RegisterResourceHandler("awaview", new Page());
        controller.AddPreloadScript("window.preloaded = 6;");
        bool passed = false;
        using var gtkPlatform = gtk ? new GtkPlatform() : null;
        using var builder = AwAppBuilder.Create();
        if (gtkPlatform is not null) builder.UsePlatform(gtkPlatform);
        else builder.UsePlatformDetect();
        builder.UseDefaultTextEngine()
            .UseGpuRenderer(wpe && Array.IndexOf(args, "--software") < 0)
            .UseStyleSheet("root { background-color: #152336; }")
            .UseWindow(options =>
            {
                options.Title = wpe ? "AwAUI • WPE WebKit" : "AwAUI • WebKitGTK";
                options.Size = new Size(900, 640);
            })
            .ConfigureHost((host, context) =>
            {
                void Finish(bool success)
                {
                    passed = success;
                    if (!interactive || !success) context.Platform.Dispatcher.Post(host.Window.Close);
                }

                if (!interactive)
                {
                    timeout.Token.Register(() => context.Platform.Dispatcher.Post(() =>
                    {
                        Console.Error.WriteLine("Timed out waiting for the WebView.");
                        Finish(false);
                    }));
                    timeout.CancelAfter(TimeSpan.FromSeconds(30));
                }

                async Task CheckPage()
                {
                    try
                    {
                        var result = await controller.EvaluateScriptAsync("window.preloaded * 7");
                        using var image = await controller.CaptureSnapshotAsync();
                        Console.WriteLine($"engine={backend.Name} handle={controller.CurrentHandle.Tag} result={result.JsonResult} image={image?.Size}");
                        if (image is null || !result.Succeeded || result.JsonResult != "42")
                        {
                            Finish(false);
                            return;
                        }
                        var sample = image.GetPixel(4, 4);
                        Console.WriteLine($"pixel={sample.R:F2},{sample.G:F2},{sample.B:F2} title={controller.Title}");
                        bool color = sample.R > 0.8f && sample.G > 0.85f && sample.B > 0.9f;
                        context.Platform.Dispatcher.Post(() =>
                        {
                            bool gpu = context.Renderer is VulkanRenderBackend { Device: not null, IsSoftwareFallback: false };
                            Console.WriteLine($"wayland={host.Window is WaylandWindow} vulkan={gpu} scale={host.Window.RenderScale}");
                            bool correctHost = host.Window switch
                            {
                                WaylandWindow => wpe && controller.CurrentHandle.Tag == "wayland_wpe",
                                GtkWindow => gtk && controller.CurrentHandle.Tag == "gtk_webkitgtk",
                                X11Window => x11 && controller.CurrentHandle.Tag == "x11_webkitgtk",
                                _ => false,
                            };
                            Finish(!expectMissing && color && controller.Title == "WPE ready" && correctHost
                                && controller.Capabilities.HasFlag(WebViewCapabilities.IncognitoProfile) == wpe
                                && controller.Capabilities.HasFlag(WebViewCapabilities.DevTools) != wpe
                                && (!expectVulkan || gpu));
                        });
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine(ex);
                        Finish(false);
                    }
                }

                controller.InitializationFailed += e =>
                {
                    Console.WriteLine($"init={controller.FailureReason} {e.Message}");
                    Finish(expectMissing && controller.FailureReason == WebViewFailureReason.LibraryLoadFailed);
                };
                controller.ProcessTerminated += _ => Finish(false);
                controller.NavigationCompleted += e =>
                {
                    Console.WriteLine($"navigation={e.IsSuccess} {e.ErrorMessage}");
                    if (!e.IsSuccess) Finish(false);
                };
                controller.WebMessageReceived += e =>
                {
                    Console.WriteLine($"bridge={e.Message}");
                    if (e.Message == "ready") _ = CheckPage();
                };
            });
        int result = builder.Run(new Panel(controller, wpe ? "Native Wayland" : gtk ? "GTK" : "X11"));
        return result == 0 && passed ? 0 : 1;
    }

    sealed class Page : WebResourceHandler
    {
        public override Task<WebResourceResponse?> HandleAsync(WebResourceRequest request, CancellationToken ct) =>
            Task.FromResult<WebResourceResponse?>(WebResourceResponse.FromText("""
                <!doctype html><meta charset="utf-8"><title>WPE ready</title>
                <style>
                body{margin:0;padding:32px;color:#12233c;background:#e5f1ff;font:18px sans-serif;height:1300px}
                input,button{font:inherit;padding:12px 20px;border:1px solid #789;border-radius:8px}
                button{background:#155bba;color:white} p{color:#425675}
                </style>
                <h1>WPE WebKit</h1><p>Wayland · awaview://smoke</p>
                <input placeholder="Type here" oninput="awaui.postMessage('input=' + this.value)">
                <button onclick="this.textContent='Clicked';awaui.postMessage('click')">Click</button>
                <p>Scroll to test wheel input</p>
                <input type="file" accept="text/plain" multiple
                  onchange="awaui.postMessage('files=' + this.files.length + ' ' + this.files[0].name)">
                <script>
                addEventListener('scroll', () => awaui.postMessage('scroll=' + scrollY));
                requestAnimationFrame(() => requestAnimationFrame(() => awaui.postMessage('ready')));
                </script>
                """, "text/html"));
    }
}

internal sealed partial class Panel(WebViewController controller, string platform) : Component
{
    protected override Node Build() => new Div
    {
        Style = "width:100%;height:100%;padding:32px;",
        Children =
        {
            new Div { Style = "height:44px;color:white;font-size:20px;", Children = { $"AwAUI  /  {platform}" } },
            new WebView { Controller = controller, Width = 800, Height = 480, Source = new Uri("awaview://smoke/") },
        },
    };
}
