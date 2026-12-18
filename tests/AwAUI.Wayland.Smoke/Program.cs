using System;
using System.Diagnostics;
using AwAUI.Desktop;
using AwAUI.Platform;
using AwAUI.Rhi.Vulkan;
using AwAUI.UI;

namespace AwAUI.Wayland.Smoke;

// 在真实合成器中运行，默认验证首帧、动态局部输入区域、透明分层窗口和连续呈现。
// --interactive 保持窗口运行。--normal 复用相同场景检查普通窗口。
internal static class Program
{
    const int Warmup = 30;
    const int Frames = 240;
    static readonly WindowInputRegion Controls = new(new Rect(538, 18, 78, 34));

    static int Main(string[] args)
    {
        bool interactive = Array.IndexOf(args, "--interactive") >= 0;
        bool normal = Array.IndexOf(args, "--normal") >= 0;
        bool blur = Array.IndexOf(args, "--no-blur") < 0;
        bool expectXdg = Array.IndexOf(args, "--expect-xdg") >= 0;
        bool cycle = Array.IndexOf(args, "--cycle") >= 0;
        bool expectLayer = cycle || Array.IndexOf(args, "--expect-layer") >= 0;
        bool expectVulkan = Array.IndexOf(args, "--expect-vulkan") >= 0;
        bool deviceLoss = Array.IndexOf(args, "--simulate-device-loss") >= 0;
        bool expectFallback = deviceLoss || Array.IndexOf(args, "--expect-fallback") >= 0;
        if (((expectXdg || normal) && expectLayer) || (expectVulkan && expectFallback))
        {
            Console.Error.WriteLine("Conflicting window or renderer expectations.");
            return 2;
        }
        var lyrics = new Lyrics();
        if (normal) lyrics.Locked.Value = false;
        int frames = 0;
        long start = 0, allocated = 0, dropped = 0;
        double[] raster = new double[Frames];
        bool passed = false;

        using var builder = AwAppBuilder.Create()
            .UsePlatformDetect()
            .UseDefaultTextEngine()
            .UseStyleSheet("root { background-color: transparent; }")
            .UseGpuRenderer()
            .UseWindow(options =>
            {
                options.Title = "AwAUI • Lyrics";
                options.AppId = "awaui-lyrics";
                options.Size = new Size(640, 136);
                options.Decorations = WindowDecorations.None;
                options.TransparentBackground = true;
                options.Backdrop = blur ? WindowBackdrop.Vibrancy : WindowBackdrop.None;
                options.BackdropCornerRadius = 24;
                if (normal) return;
                options.CanActivate = false;
                options.DesktopLayer = new DesktopLayerOptions
                {
                    Output = Environment.GetEnvironmentVariable("AWAUI_TEST_OUTPUT"),
                    Margin = new Thickness(320, 560, 0, 0),
                };
                options.InputRegion = Controls;
            })
            .ConfigureHost((host, context) =>
            {
                host.ClearColor = Color.Transparent;
                var window = host.Window;
                bool input = (window.Capabilities & WindowCapabilities.InputRegion) != 0;
                bool layer = (window.Capabilities & WindowCapabilities.DesktopLayer) != 0;
                Console.WriteLine($"platform={context.Platform.Name} layer={layer} capabilities={window.Capabilities}");
                if (!layer)
                    window.NonClientHitTest = point => point.Y < 52 && point.X < 525
                        ? WindowHitTestKind.Caption : WindowHitTestKind.Default;
                lyrics.Toggle = () =>
                {
                    bool locked = !lyrics.Locked.Value;
                    if (!window.SetInputRegion(locked ? Controls : null)) return;
                    lyrics.Locked.Value = locked;
                    Console.WriteLine($"controls locked={lyrics.Locked.Value}");
                };
                host.FrameCompleted += h =>
                {
                    if (!h.LastFrame.Rendered) return;
                    frames++;
                    if (frames == 2 && layer && window.Screens?.FromWindow(window) is { } screen)
                    {
                        // 保留演示的可复现位置，小屏幕上仍应能点击解锁。
                        var bounds = screen.Bounds;
                        if (bounds.Width < 960 || bounds.Height < 696)
                            window.SetPosition(new Point(bounds.Left + Math.Clamp(bounds.Width - 640, 0, 320),
                                bounds.Top + Math.Clamp(bounds.Height - 136, 0, 560)));
                    }
                    if (deviceLoss && frames == Warmup + Frames / 2)
                    {
                        if (context.Renderer is not VulkanRenderBackend { Device: not null, IsSoftwareFallback: false } vulkan)
                        {
                            window.Close();
                            return;
                        }
                        vulkan.SimulateDeviceLoss();
                        Console.WriteLine($"fallback={vulkan.FallbackCode}");
                    }
                    if (cycle && frames % 30 == 0 && frames <= Frames && !CycleWindow(window, frames / 30))
                    {
                        window.Close();
                        return;
                    }
                    if (frames == Warmup)
                    {
                        Console.WriteLine($"renderer={h.BackendName} output={window.Screens?.FromWindow(window)} scale={window.RenderScale} size={window.Surface.Size} position={window.Position}");
                        dropped = h.DroppedFrames;
                        start = Stopwatch.GetTimestamp();
                        allocated = GC.GetAllocatedBytesForCurrentThread();
                    }
                    else if (!interactive && frames > Warmup)
                    {
                        raster[frames - Warmup - 1] = h.LastFrame.RasterMs;
                        if (frames == Warmup + Frames)
                        {
                            double seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
                            long bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
                            Array.Sort(raster);
                            Console.WriteLine($"frames={Frames} fps={Frames / seconds:F1} dropped={h.DroppedFrames - dropped} rasterP50={raster[Frames / 2]:F3}ms rasterP95={raster[Frames * 95 / 100 - 1]:F3}ms bytes/frame={bytes / Frames}");
                            passed = input && (!expectLayer || layer) && (!normal || !layer)
                                && (!expectXdg || (window is WaylandWindow && !layer))
                                && !window.Surface.Size.IsEmpty
                                && (!expectVulkan || context.Renderer is VulkanRenderBackend { IsSoftwareFallback: false, Device: not null })
                                && (!expectFallback || context.Renderer is VulkanRenderBackend { IsSoftwareFallback: true })
                                && (!deviceLoss || context.Renderer is VulkanRenderBackend { FallbackCode: VulkanRenderBackend.DeviceLostCode });
                            window.Close();
                            return;
                        }
                    }
                    lyrics.Step.Value = frames % 240;
                };
            });

        int result = builder.Run(lyrics);
        return result == 0 && (interactive || passed) ? 0 : 1;
    }

    // 需要两个输出。切换与隐藏后的验证都等实际呈现数帧再做，避免把请求值当作结果。
    static bool CycleWindow(WindowImpl window, int step)
    {
        if (window is not WaylandWindow wayland || window.Screens is not { All.Count: >= 2 } screens) return false;
        var first = screens.All[0];
        var second = screens.All[1];
        var current = screens.FromWindow(window);
        Console.WriteLine($"cycle={step} output={current?.Name} scale={window.RenderScale} size={window.Surface.Size}");
        switch (step)
        {
            case 1: return wayland.TrySetLayerOutput(second.Name);
            case 2:
                if (current != second) return false;
                window.SetClientSize(new Size(641, 137));
                window.SetInputRegion(WindowInputRegion.Empty);
                break;
            case 3:
                if (window.ClientSize != new Size(641, 137)) return false;
                window.Hide();
                window.Show();
                break;
            case 4:
                if (window.ClientSize != new Size(641, 137)) return false;
                window.SetInputRegion(null);
                var target = new Point(first.Bounds.Left + 20, first.Bounds.Top + 42);
                window.SetPosition(target);
                // 边距已经以新输出为基准，同一回调读回时不能再加上旧屏的原点。
                return window.Position == target;
            case 5:
                if (current != first || window.Position != new Point(first.Bounds.Left + 20, first.Bounds.Top + 42)) return false;
                // 同一轮移出再移回，只应用最终边距，不应重建角色。
                window.SetPosition(new Point(second.Bounds.Left + 100, second.Bounds.Top + 64));
                window.SetPosition(new Point(first.Bounds.Left + 80, first.Bounds.Top + 52));
                window.Topmost = false;
                break;
            case 6:
                if (window.Topmost || current != first || window.Position != new Point(first.Bounds.Left + 80, first.Bounds.Top + 52)) return false;
                window.Topmost = true;
                window.SetClientSize(new Size(640, 136));
                window.SetInputRegion(Controls);
                break;
            case 7:
                if (!window.Topmost) return false;
                return wayland.TrySetLayerOutput(second.Name);
            case 8: return current == second && window.ClientSize == new Size(640, 136);
        }
        return true;
    }
}

internal sealed partial class Lyrics : Component
{
    public readonly State<int> Step = new(0);
    public readonly State<bool> Locked = new(true);
    public Action? Toggle;

    protected override Node Build()
    {
        int step = Step.Value;
        return new Div
        {
            Id = "lyrics",
            Style = "width:640px;height:136px;background:rgba(14,25,44,0.92);border-radius:24px;color:white;",
            OnPointerDown = _ => Console.WriteLine("overlay pointer"),
            Children =
            {
                new Div
                {
                    Style = "position:absolute;left:28px;top:22px;color:#76e6c6;font-size:14px;letter-spacing:2px;",
                    Children = { "01    /    夜航" },
                },
                new Div
                {
                    Id = "toggle",
                    Style = "position:absolute;left:538px;top:18px;width:78px;height:34px;border-radius:17px;background:#224b50;color:#b1ffdf;text-align:center;line-height:34px;font-size:14px;",
                    OnClick = _ => Toggle?.Invoke(),
                    Children = { Locked.Value ? "已锁定" : "可交互" },
                },
                new Div
                {
                    Style = "position:absolute;left:28px;top:52px;font-size:32px;font-weight:600;",
                    Children = { "沿着微光，听见远处的海" },
                },
                new Div
                {
                    Style = "position:absolute;left:28px;top:112px;height:4px;width:584px;border-radius:2px;background:#374352;",
                    Children =
                    {
                        new Div { Style = $"height:4px;width:{1 + step * 583 / 239}px;border-radius:2px;background:#75efc8;" },
                    },
                },
            },
        };
    }
}
