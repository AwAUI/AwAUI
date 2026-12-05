using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Css;
using AwAUI.Graphics;
using AwAUI.HarmonyOS;
using AwAUI.HarmonyOS.Interop;
using AwAUI.Media;
using AwAUI.Media.HarmonyOS;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Rhi.Gles;
using AwAUI.Rhi.Vulkan;
using AwAUI.Text;
using AwAUI.Themes.Fluent;
using AwAUI.UI;
using AwAUI.WebView;
using AwAUI.WebView.HarmonyOS;
using AwAUI.WebView.HarmonyOS.Interop;

namespace AwAUI.Samples.HarmonyShowcase;

[StructLayout(LayoutKind.Sequential)]
public unsafe struct OhosHostCallbacks
{
    public delegate* unmanaged[Cdecl]<void> Wakeup;
    public delegate* unmanaged[Cdecl]<int, int, void> ShowSoftKeyboard;
    public delegate* unmanaged[Cdecl]<void> HideSoftKeyboard;
    public delegate* unmanaged[Cdecl]<int, void> PerformHaptics;
    public delegate* unmanaged[Cdecl]<int, int, int, void> ApplySystemBars;
    public delegate* unmanaged[Cdecl]<int, void> SetFullScreen;
    public delegate* unmanaged[Cdecl]<byte*, int, void> SetClipboardText;
    public delegate* unmanaged[Cdecl]<void> RequestClipboardText;
    public delegate* unmanaged[Cdecl]<byte*, int, void> LaunchUri;
    public delegate* unmanaged[Cdecl]<int, void> SetWindowDecorVisible;
    public delegate* unmanaged[Cdecl]<int, void> BeginWindowDragMove;
    public delegate* unmanaged[Cdecl]<void> MinimizeWindow;
    public delegate* unmanaged[Cdecl]<void> MaximizeWindow;
    public delegate* unmanaged[Cdecl]<void> RecoverWindow;
    public delegate* unmanaged[Cdecl]<void> CloseWindow;
    public delegate* unmanaged[Cdecl]<int, int, void> SetWindowBackdrop;
    public delegate* unmanaged[Cdecl]<int, void> SetCursor;
    public delegate* unmanaged[Cdecl]<int, double, double, int, double, double, void> CreateSubWindow;
    public delegate* unmanaged[Cdecl]<int, void> DestroySubWindow;
    public delegate* unmanaged[Cdecl]<int, double, void> SetWindowCornerRadius;
    public delegate* unmanaged[Cdecl]<int, double, void> SetWindowShadowRadius;
    public delegate* unmanaged[Cdecl]<int, void> OpenFiles;
    public delegate* unmanaged[Cdecl]<int, byte*, int, byte*, int, void> ShareText;
    // ArkWeb overlay callbacks
    public delegate* unmanaged[Cdecl]<byte*, int, byte*, int, void> CreateWebView;
    public delegate* unmanaged[Cdecl]<byte*, int, void> DestroyWebView;
    public delegate* unmanaged[Cdecl]<byte*, int, byte*, int, void> WebViewLoadUrl;
    public delegate* unmanaged[Cdecl]<byte*, int, byte*, int, void> WebViewLoadHtml;
    public delegate* unmanaged[Cdecl]<byte*, int, void> WebViewGoBack;
    public delegate* unmanaged[Cdecl]<byte*, int, void> WebViewGoForward;
    // AVPlayer XComponent video slot callbacks
    public delegate* unmanaged[Cdecl]<byte*, int, int, void> CreateVideoSurface;
    public delegate* unmanaged[Cdecl]<byte*, int, int, void> UpdateVideoStretch;
    public delegate* unmanaged[Cdecl]<byte*, int, void> DestroyVideoSurface;
    // HarmonyOS PC Native Menu Bar & System Tray callbacks
    public delegate* unmanaged[Cdecl]<int, byte*, int, void> SetWindowMenuBar;
    public delegate* unmanaged[Cdecl]<int, byte*, int, byte*, int, void> ShowTrayIcon;
    public delegate* unmanaged[Cdecl]<int, byte*, int, int, byte*, int, void> UpdateTrayIcon;
    public delegate* unmanaged[Cdecl]<int, void> HideTrayIcon;
    public delegate* unmanaged[Cdecl]<int, void> SetPcOverlayVisible;
}

internal sealed class ShowcaseWindowChromeController
{
    readonly OhosHostCallbacks _cb;
    readonly bool _hasCallbacks;

    public ShowcaseWindowChromeController(OhosHostCallbacks cb, bool hasCallbacks)
    {
        _cb = cb;
        _hasCallbacks = hasCallbacks;
    }

    public unsafe void SetWindowDecorVisible(bool visible)
    {
        if (_hasCallbacks && _cb.SetWindowDecorVisible != null)
            _cb.SetWindowDecorVisible(visible ? 1 : 0);
    }

    public void ToggleGlassSubWindow(int mode = 2) => HarmonyShowcaseEntry.ToggleGlassSubWindow(mode);

    public void OpenOrUpdateGlassSubWindow(int mode) => HarmonyShowcaseEntry.OpenOrUpdateGlassSubWindow(mode);

    public void CloseGlassSubWindow() => HarmonyShowcaseEntry.CloseGlassSubWindow();
}

internal sealed class ShowcaseVulkanProbeResult
{
    public bool LibraryLoaded { get; init; }
    public bool HasKhrSurface { get; init; }
    public bool HasOhosSurface { get; init; }
    public bool DeviceCreated { get; init; }
    public string DeviceName { get; init; } = string.Empty;
    public int MaxTextureSize { get; init; }
    public string Summary { get; init; } = string.Empty;
}

internal sealed unsafe class ShowcaseEcosystemController : IDisposable
{
    readonly OhosPlatform _platform;
    readonly OhosHostCallbacks _cb;
    readonly bool _hasCallbacks;
    readonly OhosWebViewBackend _webViewBackend;
    readonly OhosMediaBackend _mediaBackend;
    readonly bool _libOhWebAvailable;
    readonly bool _libAvPlayerAvailable;

    Action<string>? _notifyToast;
    Action? _notifyChanged;
    Action<bool>? _onMenuToggleDarkTheme;
    Action<int>? _onMenuSelectTab;

    // WebView state
    WebViewInstance? _activeWebView;
    CancellationTokenSource? _webViewCts;
    string _webViewStatus;
    string _webViewTitle = "（未打开）";

    // Media state
    MediaPlayerInstance? _activeVideoPlayer;
    MediaPlayerInstance? _activeAudioPlayer;
    string _mediaStatus;

    // Vulkan probe state
    ShowcaseVulkanProbeResult _vulkanProbe;

    // PC NativeMenu & TrayIcon state
    OhosNativeMenuBar? _menuBar;
    OhosTrayIcon? _trayIcon;
    NativeMenuItem? _darkModeMenuItem;
    NativeMenuItem? _sampleMenuItem;
    NativeMenuItem? _sampleTrayMenuItem;
    NativeMenu? _rootMenu;
    bool _pcOverlayVisible;
    int _menuClickCount;
    int _trayClickCount;
    int _trayMenuClickCount;
    string _lastMenuOrTrayEvent = "尚未触发（可打开 PC 菜单栏/托盘或点击自测）";

    public ShowcaseEcosystemController(
        OhosPlatform platform,
        OhosHostCallbacks cb,
        bool hasCallbacks,
        OhosWebViewBackend webViewBackend,
        OhosMediaBackend mediaBackend,
        bool libOhWebAvailable,
        bool libAvPlayerAvailable)
    {
        _platform = platform;
        _cb = cb;
        _hasCallbacks = hasCallbacks;
        _webViewBackend = webViewBackend;
        _mediaBackend = mediaBackend;
        _libOhWebAvailable = libOhWebAvailable;
        _libAvPlayerAvailable = libAvPlayerAvailable;

        _webViewStatus = $"已注册 · libohweb.so {(libOhWebAvailable ? "✓" : "未找到（ArkTS 桥接）")}";
        _mediaStatus = $"已注册 · libavplayer.so {(libAvPlayerAvailable ? "✓" : "未找到")}";
        _vulkanProbe = ProbeVulkanCore();
    }

    public string WebViewStatus => _webViewStatus;
    public string WebViewTitle => _webViewTitle;
    public bool IsWebViewOpen => _activeWebView is not null || _webViewCts is not null;

    public string MediaStatus => _mediaStatus;
    public bool IsVideoSlotOpen => _activeVideoPlayer is not null;

    public ShowcaseVulkanProbeResult VulkanProbe => _vulkanProbe;

    public bool IsPcOverlayVisible => _pcOverlayVisible;
    public string MenuAndTraySummary =>
        $"菜单栏已同步 ({(_menuBar is not null ? _menuBar.CurrentMenuJson.Length : 0)}B) · 托盘 #{_trayIcon?.TrayId ?? 0} · 回调 菜单:{_menuClickCount} 托盘:{_trayClickCount} 托盘菜单:{_trayMenuClickCount}";
    public string LastMenuOrTrayEvent => _lastMenuOrTrayEvent;

    public void AttachUiHooks(
        Action<string> notifyToast,
        Action notifyChanged,
        Action<bool> onMenuToggleDarkTheme,
        Action<int> onMenuSelectTab)
    {
        _notifyToast = notifyToast;
        _notifyChanged = notifyChanged;
        _onMenuToggleDarkTheme = onMenuToggleDarkTheme;
        _onMenuSelectTab = onMenuSelectTab;
        InitializeMenuAndTray();
    }

    public void SyncDarkThemeChecked(bool isDark)
    {
        if (_darkModeMenuItem is null || _rootMenu is null) return;
        if (_darkModeMenuItem.IsChecked != isDark)
        {
            _darkModeMenuItem.IsChecked = isDark;
            _rootMenu.NotifyChanged();
        }
    }

    void InitializeMenuAndTray()
    {
        var window = _platform.CurrentWindow;
        if (window?.GetFeature<NativeMenuBar>() is OhosNativeMenuBar menuBar)
        {
            _menuBar = menuBar;
            var fileMenu = new NativeMenu();
            _sampleMenuItem = new NativeMenuItem("新建演示任务", () =>
            {
                _menuClickCount++;
                _lastMenuOrTrayEvent = $"MenuBar -> 新建演示任务 (#{_menuClickCount})";
                _onMenuSelectTab?.Invoke(2);
                PushToast("PC 原生菜单触发：新建演示任务（切换至任务中心）");
            })
            { Gesture = "Control+N" };
            fileMenu.Items.Add(_sampleMenuItem);
            fileMenu.Items.Add(new NativeMenuItem("打开 ArkWeb 预览", () =>
            {
                _menuClickCount++;
                _lastMenuOrTrayEvent = $"MenuBar -> 打开 ArkWeb 预览 (#{_menuClickCount})";
                if (!IsWebViewOpen) ToggleEmbeddedWebView();
                PushToast("PC 原生菜单触发：ArkWeb 预览");
            })
            { Gesture = "Control+W" });
            fileMenu.Items.Add(NativeMenuItem.Separator());
            fileMenu.Items.Add(new NativeMenuItem("禁用示例项（不可点击）") { IsEnabled = false });

            var viewMenu = new NativeMenu();
            _darkModeMenuItem = new NativeMenuItem("深色主题", () =>
            {
                _menuClickCount++;
                bool nextDark = !(_darkModeMenuItem!.IsChecked ?? true);
                _darkModeMenuItem.IsChecked = nextDark;
                _rootMenu?.NotifyChanged();
                _lastMenuOrTrayEvent = $"MenuBar -> 深色主题={(nextDark ? "开" : "关")} (#{_menuClickCount})";
                _onMenuToggleDarkTheme?.Invoke(nextDark);
                PushToast($"PC 原生菜单切换深色主题：{(nextDark ? "深色" : "浅色")}");
            })
            { IsChecked = true, Gesture = "Control+D" };
            viewMenu.Items.Add(_darkModeMenuItem);
            viewMenu.Items.Add(new NativeMenuItem("数据看板", () =>
            {
                _menuClickCount++;
                _lastMenuOrTrayEvent = $"MenuBar -> 数据看板 (#{_menuClickCount})";
                _onMenuSelectTab?.Invoke(0);
                PushToast("PC 原生菜单：切换至数据看板");
            })
            { Gesture = "Control+1" });
            viewMenu.Items.Add(new NativeMenuItem("鸿蒙原生实验室", () =>
            {
                _menuClickCount++;
                _lastMenuOrTrayEvent = $"MenuBar -> 鸿蒙原生实验室 (#{_menuClickCount})";
                _onMenuSelectTab?.Invoke(3);
                PushToast("PC 原生菜单：切换至鸿蒙原生实验室");
            })
            { Gesture = "Control+4" });

            var toolsMenu = new NativeMenu();
            toolsMenu.Items.Add(new NativeMenuItem("重新探测 Vulkan", () =>
            {
                _menuClickCount++;
                _lastMenuOrTrayEvent = $"MenuBar -> 重新探测 Vulkan (#{_menuClickCount})";
                ReprobeVulkan();
            }));
            toolsMenu.Items.Add(new NativeMenuItem("测试 AVPlayer 音频", () =>
            {
                _menuClickCount++;
                _lastMenuOrTrayEvent = $"MenuBar -> 测试 AVPlayer 音频 (#{_menuClickCount})";
                TestAudioTone();
            }));

            var rootMenu = new NativeMenu();
            rootMenu.Items.Add(new NativeMenuItem("&文件") { Submenu = fileMenu });
            rootMenu.Items.Add(new NativeMenuItem("&视图") { Submenu = viewMenu });
            rootMenu.Items.Add(new NativeMenuItem("&工具") { Submenu = toolsMenu });
            _rootMenu = rootMenu;
            menuBar.Menu = rootMenu;
        }

        if (_platform.GetService<TrayIconProvider>() is OhosTrayIconProvider trayProvider)
        {
            var tray = (OhosTrayIcon)trayProvider.Create();
            _trayIcon = tray;
            tray.ToolTip = "AwAUI Studio (HarmonyOS PC)";
            tray.Clicked += () =>
            {
                _trayClickCount++;
                _lastMenuOrTrayEvent = $"TrayIcon #{tray.TrayId} 左键点击 (#{_trayClickCount})";
                PushToast($"系统托盘左键点击已派发 (#{_trayClickCount})");
            };

            var trayMenu = new NativeMenu();
            _sampleTrayMenuItem = new NativeMenuItem("激活 AwAUI 主窗", () =>
            {
                _trayMenuClickCount++;
                _lastMenuOrTrayEvent = $"TrayMenu -> 激活 AwAUI 主窗 (#{_trayMenuClickCount})";
                _platform.CurrentWindow?.Activate();
                PushToast($"托盘菜单已触发：激活主窗 (#{_trayMenuClickCount})");
            });
            trayMenu.Items.Add(_sampleTrayMenuItem);
            trayMenu.Items.Add(new NativeMenuItem("前往鸿蒙原生实验室", () =>
            {
                _trayMenuClickCount++;
                _lastMenuOrTrayEvent = $"TrayMenu -> 鸿蒙原生实验室 (#{_trayMenuClickCount})";
                _onMenuSelectTab?.Invoke(3);
                PushToast($"托盘菜单已触发：原生实验室 (#{_trayMenuClickCount})");
            }));
            trayMenu.Items.Add(NativeMenuItem.Separator());
            trayMenu.Items.Add(new NativeMenuItem("切换 ArkWeb 预览", () =>
            {
                _trayMenuClickCount++;
                _lastMenuOrTrayEvent = $"TrayMenu -> 切换 ArkWeb 预览 (#{_trayMenuClickCount})";
                ToggleEmbeddedWebView();
            }));
            tray.Menu = trayMenu;
        }
    }

    public void TogglePcMenuOverlay()
    {
        _pcOverlayVisible = !_pcOverlayVisible;
        if (_hasCallbacks && _cb.SetPcOverlayVisible != null)
            _cb.SetPcOverlayVisible(_pcOverlayVisible ? 1 : 0);
        PushToast(_pcOverlayVisible ? "已显示 HarmonyOS PC 原生菜单栏与托盘浮动条" : "已隐藏 PC 原生菜单与托盘浮动条");
    }

    public void TriggerSelfTestMenuAndTray()
    {
        bool menuOk = false;
        bool trayOk = false;
        bool trayMenuOk = false;

        if (_menuBar is not null && _sampleMenuItem is not null && _menuBar.TryGetItemId(_sampleMenuItem, out int menuItemId))
        {
            delegate* unmanaged[Cdecl]<int, int, byte> fnMenu = &OhosMenuAndTrayExports.MenuItemClicked;
            menuOk = fnMenu(_menuBar.WindowId, menuItemId) != 0;
        }
        if (_trayIcon is not null)
        {
            delegate* unmanaged[Cdecl]<int, byte> fnTray = &OhosMenuAndTrayExports.TrayClicked;
            trayOk = fnTray(_trayIcon.TrayId) != 0;
            if (_sampleTrayMenuItem is not null && _trayIcon.TryGetMenuItemId(_sampleTrayMenuItem, out int trayItemId))
            {
                delegate* unmanaged[Cdecl]<int, int, byte> fnTrayMenu = &OhosMenuAndTrayExports.TrayMenuItemClicked;
                trayMenuOk = fnTrayMenu(_trayIcon.TrayId, trayItemId) != 0;
            }
        }
        PushToast($"C ABI 菜单/托盘自测：Menu={(menuOk ? "✓" : "×")} Tray={(trayOk ? "✓" : "×")} TrayMenu={(trayMenuOk ? "✓" : "×")}");
    }

    public void ReprobeVulkan()
    {
        _vulkanProbe = ProbeVulkanCore();
        PushToast($"Vulkan 探测：{_vulkanProbe.Summary}");
    }

    public void ToggleEmbeddedWebView()
    {
        if (IsWebViewOpen)
        {
            CloseEmbeddedWebView(notifyHost: true);
            return;
        }

        var win = _platform.CurrentWindow;
        if (win is null) return;

        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        _webViewCts = cts;
        _webViewStatus = "正在挂载 ArkWeb 覆盖层...";
        _notifyChanged?.Invoke();

        var events = new ShowcaseWebViewEvents(this);
        var options = new WebViewCreationOptions
        {
            EnableDevTools = true,
            AllowJavaScript = true,
        };

        var createTask = _webViewBackend.CreateInstanceAsync(win, options, events, cts.Token);
        _ = createTask.ContinueWith(t =>
        {
            _platform.Dispatcher.Post(() =>
            {
                if (t.IsCanceled)
                {
                    if (ReferenceEquals(_webViewCts, cts))
                    {
                        _webViewCts = null;
                        _webViewStatus = "ArkWeb 挂载超时或已取消";
                        PushToast(_webViewStatus);
                    }
                    return;
                }
                if (t.IsFaulted)
                {
                    if (ReferenceEquals(_webViewCts, cts))
                    {
                        _webViewCts = null;
                        _webViewStatus = $"ArkWeb 初始化异常：{t.Exception?.GetBaseException().Message}";
                        PushToast(_webViewStatus);
                    }
                    return;
                }

                var inst = t.Result;
                if (!ReferenceEquals(_webViewCts, cts))
                {
                    try { inst.Dispose(); } catch { }
                    return;
                }
                _activeWebView = inst;
                _webViewStatus = $"ArkWeb 已挂载 ✓ (tag={inst.NativeHandle.Tag})";
                inst.LoadHtml(BuildShowcaseHtml(), new Uri("https://awaui.local/"));
                PushToast($"ArkWeb 内嵌容器已就绪：{inst.NativeHandle.Tag}");
            });
        }, TaskScheduler.Default);
    }

    public void LoadWebViewUrl(string url)
    {
        if (_activeWebView is null)
        {
            PushToast("请先开启 ArkWeb 内嵌预览");
            return;
        }
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            _activeWebView.Navigate(uri);
            _webViewStatus = $"正在导航：{uri.Host}";
            PushToast($"ArkWeb 正在加载 {url}");
        }
    }

    public void CloseEmbeddedWebView(bool notifyHost)
    {
        var cts = _webViewCts;
        _webViewCts = null;
        try { cts?.Cancel(); cts?.Dispose(); } catch { }

        var inst = _activeWebView;
        _activeWebView = null;
        if (inst is not null)
        {
            try { inst.Dispose(); } catch { }
        }
        else if (notifyHost && _hasCallbacks && _cb.DestroyWebView != null)
        {
            _cb.DestroyWebView(null, 0);
        }

        _webViewTitle = "（已关闭）";
        _webViewStatus = $"已关闭 · libohweb.so {(_libOhWebAvailable ? "✓" : "ArkTS")}";
        PushToast("已关闭 ArkWeb 内嵌预览");
    }

    public void ToggleVideoSurfacePlayer()
    {
        if (_activeVideoPlayer is not null)
        {
            CloseVideoSurfacePlayer();
            return;
        }

        var win = _platform.CurrentWindow;
        var events = new ShowcaseMediaEvents(this, "Video");
        try
        {
            var task = _mediaBackend.CreatePlayerAsync(MediaKind.Video, win, new MediaCreationOptions(), events, CancellationToken.None);
            var player = task.GetAwaiter().GetResult();
            _activeVideoPlayer = player;
            _mediaStatus = $"AVPlayer 视频槽已创建 ✓ (tag={player.NativeHandle.Tag})";
            byte[] wav = SynthesizeToneWav(440.0, 0.6);
            player.Open(MediaSource.FromStream(new MemoryStream(wav), "audio/wav", "awaui-video-probe.wav"));
            PushToast($"AVPlayer XComponent 视频槽已挂载：{player.NativeHandle.Tag}");
        }
        catch (Exception ex)
        {
            _mediaStatus = $"AVPlayer 视频创建回退：{ex.Message}";
            PushToast(_mediaStatus);
        }
    }

    public void CloseVideoSurfacePlayer()
    {
        var player = _activeVideoPlayer;
        _activeVideoPlayer = null;
        if (player is not null)
        {
            try { player.Dispose(); } catch { }
        }
        _mediaStatus = $"已关闭视频槽 · libavplayer.so {(_libAvPlayerAvailable ? "✓" : "未找到")}";
        PushToast("已关闭 AVPlayer XComponent 视频槽");
    }

    public void TestAudioTone()
    {
        try
        {
            _activeAudioPlayer?.Dispose();
            _activeAudioPlayer = null;

            var events = new ShowcaseMediaEvents(this, "Audio");
            var player = _mediaBackend
                .CreatePlayerAsync(MediaKind.Audio, null, new MediaCreationOptions(), events, CancellationToken.None)
                .GetAwaiter()
                .GetResult();
            _activeAudioPlayer = player;
            byte[] wav = SynthesizeToneWav(523.25, 0.55);
            player.Open(MediaSource.FromStream(new MemoryStream(wav), "audio/wav", "awaui-c5-tone.wav"));
            player.SetVolume(0.8);
            player.Play();
            _mediaStatus = "AVPlayer 纯音频实例已启动 ✓ (OH_AVPlayer 523Hz WAV)";
            PushToast(_mediaStatus);
        }
        catch (Exception ex)
        {
            _mediaStatus = $"AVPlayer 音频探测：{ex.Message}";
            PushToast(_mediaStatus);
        }
    }

    void OnWebViewTitle(string title)
    {
        _platform.Dispatcher.Post(() =>
        {
            _webViewTitle = string.IsNullOrWhiteSpace(title) ? "ArkWeb 页面" : title;
            _notifyChanged?.Invoke();
        });
    }

    void OnWebViewNavCompleted(WebNavigationCompletedEventArgs e)
    {
        _platform.Dispatcher.Post(() =>
        {
            _webViewStatus = e.IsSuccess
                ? $"ArkWeb 加载完成 ✓ ({e.Uri.Host})"
                : $"ArkWeb 加载失败：{e.ErrorMessage}";
            _notifyChanged?.Invoke();
        });
    }

    void OnWebViewMessage(string msg)
    {
        _platform.Dispatcher.Post(() =>
        {
            _webViewStatus = $"ArkWeb JS 双向消息：{msg}";
            PushToast($"收到 ArkWeb JS 消息：{msg}");
        });
    }

    void OnMediaStateChanged(string channel, MediaPlaybackState state)
    {
        _platform.Dispatcher.Post(() =>
        {
            _mediaStatus = $"AVPlayer ({channel}) 状态：{state}";
            _notifyChanged?.Invoke();
        });
    }

    void OnMediaError(string channel, MediaErrorCode code, string message)
    {
        _platform.Dispatcher.Post(() =>
        {
            _mediaStatus = $"AVPlayer ({channel}) {code}: {message}";
            _notifyChanged?.Invoke();
        });
    }

    void PushToast(string text)
    {
        _notifyToast?.Invoke(text);
        _notifyChanged?.Invoke();
    }

    static ShowcaseVulkanProbeResult ProbeVulkanCore()
    {
        bool libLoaded = false;
        bool hasKhrSurface = false;
        bool hasOhosSurface = false;
        bool deviceCreated = false;
        string deviceName = string.Empty;
        int maxTex = 0;
        string? reason = null;

        IntPtr vkLib = IntPtr.Zero;
        try
        {
            if (NativeLibrary.TryLoad("libvulkan.so", out vkLib) || NativeLibrary.TryLoad("libvulkan.so.1", out vkLib))
            {
                libLoaded = vkLib != IntPtr.Zero;
                if (libLoaded && NativeLibrary.TryGetExport(vkLib, "vkGetInstanceProcAddr", out IntPtr getProcPtr) && getProcPtr != IntPtr.Zero)
                {
                    var getProc = (delegate* unmanaged[Cdecl]<IntPtr, byte*, IntPtr>)getProcPtr;
                    ProbeInstanceExtensions(getProc, out hasKhrSurface, out hasOhosSurface);
                }
            }
            else
            {
                reason = "未找到 libvulkan.so";
            }
        }
        catch (Exception ex)
        {
            reason = ex.Message;
        }
        finally
        {
            if (vkLib != IntPtr.Zero)
            {
                try { NativeLibrary.Free(vkLib); } catch { }
            }
        }

        if (libLoaded)
        {
            try
            {
                using var dev = VulkanDevice.TryCreate();
                if (dev is not null)
                {
                    deviceCreated = true;
                    deviceName = dev.Name;
                    maxTex = dev.Capabilities.MaxTextureSize;
                }
                else
                {
                    reason ??= "VulkanDevice.TryCreate 返回 null";
                }
            }
            catch (Exception ex)
            {
                reason ??= ex.Message;
            }
        }

        string summary;
        if (deviceCreated && hasOhosSurface)
            summary = $"可用 ✓ · {deviceName} · VK_OHOS_surface ✓ (MaxTex={maxTex}) · 主画布保持 GLES3";
        else if (deviceCreated)
            summary = $"设备 {deviceName} ✓ · 缺少 VK_OHOS_surface（保持 GLES3 默认渲染）";
        else if (libLoaded)
            summary = $"libvulkan.so ✓ · VK_OHOS_surface={(hasOhosSurface ? "✓" : "×")} · {reason ?? "ICD 不可用"}（回退 GLES3）";
        else
            summary = $"不可用：{reason ?? "缺少驱动"}（保持 GLES3 默认渲染）";

        return new ShowcaseVulkanProbeResult
        {
            LibraryLoaded = libLoaded,
            HasKhrSurface = hasKhrSurface,
            HasOhosSurface = hasOhosSurface,
            DeviceCreated = deviceCreated,
            DeviceName = deviceName,
            MaxTextureSize = maxTex,
            Summary = summary,
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    struct VkExtensionPropertiesProbe
    {
        public fixed byte ExtensionName[256];
        public uint SpecVersion;
    }

    static void ProbeInstanceExtensions(
        delegate* unmanaged[Cdecl]<IntPtr, byte*, IntPtr> getProc,
        out bool hasKhrSurface,
        out bool hasOhosSurface)
    {
        hasKhrSurface = false;
        hasOhosSurface = false;
        byte[] fnName = Encoding.ASCII.GetBytes("vkEnumerateInstanceExtensionProperties\0");
        IntPtr enumPtr;
        fixed (byte* pFn = fnName)
            enumPtr = getProc(IntPtr.Zero, pFn);
        if (enumPtr == IntPtr.Zero) return;

        var enumExts = (delegate* unmanaged[Cdecl]<byte*, uint*, VkExtensionPropertiesProbe*, int>)enumPtr;
        uint count = 0;
        if (enumExts(null, &count, null) != 0 || count == 0 || count > 512) return;

        var props = new VkExtensionPropertiesProbe[count];
        fixed (VkExtensionPropertiesProbe* pProps = props)
        {
            if (enumExts(null, &count, pProps) != 0) return;
            for (uint i = 0; i < count; i++)
            {
                string? ext = Marshal.PtrToStringUTF8((IntPtr)pProps[i].ExtensionName);
                if (string.Equals(ext, "VK_KHR_surface", StringComparison.Ordinal)) hasKhrSurface = true;
                else if (string.Equals(ext, "VK_OHOS_surface", StringComparison.Ordinal)) hasOhosSurface = true;
            }
        }
    }

    static string BuildShowcaseHtml() =>
        """
        <!DOCTYPE html>
        <html lang="zh-CN">
        <head>
        <meta charset="utf-8" />
        <meta name="viewport" content="width=device-width,initial-scale=1" />
        <title>AwAUI ArkWeb 内嵌预览</title>
        <style>
          body { margin:0; padding:18px; font-family: "HarmonyOS Sans", sans-serif; background: linear-gradient(135deg,#0f172a,#1e293b); color:#f8fafc; }
          .badge { display:inline-block; padding:3px 9px; border-radius:999px; background:#0284c7; font-size:11px; font-weight:700; }
          h2 { margin:10px 0 6px; font-size:18px; color:#38bdf8; }
          p { margin:0 0 12px; font-size:13px; color:#cbd5e1; line-height:1.5; }
          button { padding:8px 14px; border-radius:10px; border:none; background:#38bdf8; color:#0f172a; font-weight:700; cursor:pointer; }
          .out { margin-top:10px; padding:8px 10px; border-radius:8px; background:rgba(15,23,42,.65); border:1px solid #334155; font-size:12px; }
        </style>
        </head>
        <body>
          <span class="badge">AwAUI.WebView.HarmonyOS · ArkWeb</span>
          <h2>HarmonyOS ArkWeb 实时内嵌渲染 ✓</h2>
          <p>由 C# NativeAOT OhosWebViewBackend 经 NAPI 桥接创建并注入本地 HTML5，完全支持离线预览与在线导航。</p>
          <button onclick="inc()">点击测试 DOM + JS 交互</button>
          <div id="out" class="out">交互计数：0</div>
          <script>
            let n = 0;
            function inc() {
              n++;
              document.getElementById('out').textContent = '交互计数：' + n + ' · ArkWeb JS 正常 ✓';
            }
          </script>
        </body>
        </html>
        """;

    static byte[] SynthesizeToneWav(double freqHz, double durationSec)
    {
        const int sampleRate = 22050;
        int sampleCount = Math.Max(1, (int)(sampleRate * durationSec));
        int dataSize = sampleCount * 2;
        var buf = new byte[44 + dataSize];
        Encoding.ASCII.GetBytes("RIFF").CopyTo(buf, 0);
        BitConverter.GetBytes(36 + dataSize).CopyTo(buf, 4);
        Encoding.ASCII.GetBytes("WAVEfmt ").CopyTo(buf, 8);
        BitConverter.GetBytes(16).CopyTo(buf, 16);
        BitConverter.GetBytes((short)1).CopyTo(buf, 20);
        BitConverter.GetBytes((short)1).CopyTo(buf, 22);
        BitConverter.GetBytes(sampleRate).CopyTo(buf, 24);
        BitConverter.GetBytes(sampleRate * 2).CopyTo(buf, 28);
        BitConverter.GetBytes((short)2).CopyTo(buf, 32);
        BitConverter.GetBytes((short)16).CopyTo(buf, 34);
        Encoding.ASCII.GetBytes("data").CopyTo(buf, 36);
        BitConverter.GetBytes(dataSize).CopyTo(buf, 40);

        for (int i = 0; i < sampleCount; i++)
        {
            double env = Math.Min(1.0, Math.Min(i / 400.0, (sampleCount - 1 - i) / 400.0));
            short s = (short)(Math.Sin(2.0 * Math.PI * freqHz * i / sampleRate) * 9000.0 * env);
            buf[44 + i * 2] = (byte)(s & 0xFF);
            buf[44 + i * 2 + 1] = (byte)((s >> 8) & 0xFF);
        }
        return buf;
    }

    public void Dispose()
    {
        CloseEmbeddedWebView(notifyHost: false);
        CloseVideoSurfacePlayer();
        try { _activeAudioPlayer?.Dispose(); } catch { }
        _activeAudioPlayer = null;
        try { _trayIcon?.Dispose(); } catch { }
        _trayIcon = null;
    }

    sealed class ShowcaseWebViewEvents : IWebViewEvents
    {
        readonly ShowcaseEcosystemController _owner;
        public ShowcaseWebViewEvents(ShowcaseEcosystemController owner) => _owner = owner;
        public void OnNavigationStarting(WebNavigationStartingEventArgs e) { }
        public void OnNavigationCompleted(WebNavigationCompletedEventArgs e) => _owner.OnWebViewNavCompleted(e);
        public void OnHistoryStateChanged(bool canGoBack, bool canGoForward) { }
        public void OnTitleChanged(string title) => _owner.OnWebViewTitle(title);
        public void OnWebMessageReceived(string message, string sourceOrigin) => _owner.OnWebViewMessage(message);
        public void OnNewWindowRequested(WebNewWindowRequestedEventArgs e) { }
        public void OnPermissionRequested(WebPermissionRequestedEventArgs e) { }
        public void OnScriptDialogRequested(WebScriptDialogRequestedEventArgs e) { }
        public void OnDownloadRequested(WebDownloadRequestedEventArgs e) { }
        public void OnProcessTerminated(WebProcessTerminationKind kind) =>
            _owner.PushToast($"ArkWeb 渲染进程退出：{kind}");
    }

    sealed class ShowcaseMediaEvents : IMediaPlayerEvents
    {
        readonly ShowcaseEcosystemController _owner;
        readonly string _channel;
        public ShowcaseMediaEvents(ShowcaseEcosystemController owner, string channel)
        {
            _owner = owner;
            _channel = channel;
        }
        public void OnStateChanged(MediaPlaybackState state) => _owner.OnMediaStateChanged(_channel, state);
        public void OnPositionChanged(TimeSpan position, TimeSpan duration) { }
        public void OnDurationChanged(TimeSpan duration) { }
        public void OnBufferingChanged(bool isBuffering, double progress) { }
        public void OnVideoSizeChanged(MediaVideoSize size) { }
        public void OnTracksChanged(IReadOnlyList<MediaTrack> tracks) { }
        public void OnCompleted() => _owner.OnMediaStateChanged(_channel, MediaPlaybackState.Completed);
        public void OnError(MediaErrorCode code, string message, Exception? exception = null) =>
            _owner.OnMediaError(_channel, code, message);
    }
}

public static unsafe class HarmonyShowcaseEntry
{
    static OhosPlatform? s_platform;
    static RenderBackend? s_backend;
    static DefaultTextEngine? s_textEngine;
    static UIHost? s_host;
    static HarmonyShowcaseRoot? s_root;
    static UIHost? s_subHost;
    static GlassSubWindowRoot? s_subRoot;
    static OhosWebViewBackend? s_webViewBackend;
    static OhosMediaBackend? s_mediaBackend;
    static ShowcaseEcosystemController? s_ecosystem;
    static TaskCompletionSource<string?>? s_pendingClipboardRead;
    static int s_nextRequestId;
    static readonly ConcurrentDictionary<int, TaskCompletionSource<IReadOnlyList<StorageFile>>> s_pendingFilePickers = new();
    static readonly ConcurrentDictionary<int, TaskCompletionSource<bool>> s_pendingShares = new();

    [DllImport("libhilog_ndk.z.so", EntryPoint = "OH_LOG_Print", CallingConvention = CallingConvention.Cdecl)]
    static extern int HiLogPrint(int type, int level, uint domain, byte* tag, byte* fmt, byte* arg);

    static readonly byte[] s_logTag = Encoding.UTF8.GetBytes("AwAUIShowcase\0");
    static readonly byte[] s_logFmt = Encoding.UTF8.GetBytes("%{public}s\0");

    static void LogInfo(string message)
    {
        try
        {
            byte[] msg = Encoding.UTF8.GetBytes((message ?? string.Empty) + "\0");
            fixed (byte* pTag = s_logTag)
            fixed (byte* pFmt = s_logFmt)
            fixed (byte* pMsg = msg)
            {
                HiLogPrint(0, 4, 0xD00A002, pTag, pFmt, pMsg);
            }
        }
        catch
        {
        }
    }

    static bool ProbeSharedLibrary(string name)
    {
        try
        {
            if (NativeLibrary.TryLoad(name, out IntPtr handle) && handle != IntPtr.Zero)
            {
                NativeLibrary.Free(handle);
                return true;
            }
        }
        catch
        {
        }
        return false;
    }

    sealed class SafeShowcaseArkWebApi : OhosArkWebApi
    {
        readonly NativeOhosArkWebApi? _native;

        public SafeShowcaseArkWebApi(bool nativeAvailable)
        {
            _native = nativeAvailable ? new NativeOhosArkWebApi() : null;
        }

        public override bool RegisterCustomScheme(CustomSchemeRegistration scheme)
        {
            if (_native is null) return false;
            try { return _native.RegisterCustomScheme(scheme); } catch { return false; }
        }

        public override void RegisterComponentCallbacks(string webTag, Action onControllerAttached, Action onPageBegin, Action onPageEnd, Action onDestroy)
        {
            if (_native is null) return;
            try { _native.RegisterComponentCallbacks(webTag, onControllerAttached, onPageBegin, onPageEnd, onDestroy); } catch { }
        }

        public override void UnregisterComponentCallbacks(string webTag)
        {
            if (_native is null) return;
            try { _native.UnregisterComponentCallbacks(webTag); } catch { }
        }

        public override bool SetSchemeHandler(string webTag, string scheme, WebResourceHandler handler)
        {
            if (_native is null) return false;
            try { return _native.SetSchemeHandler(webTag, scheme, handler); } catch { return false; }
        }

        public override void RemoveSchemeHandlers(string webTag)
        {
            if (_native is null) return;
            try { _native.RemoveSchemeHandlers(webTag); } catch { }
        }

        public override Task<WebScriptResult> RunJavaScriptAsync(string webTag, string script, CancellationToken ct)
        {
            if (_native is null) return Task.FromResult(WebScriptResult.Fail("libohweb.so unavailable"));
            try { return _native.RunJavaScriptAsync(webTag, script, ct); }
            catch (Exception ex) { return Task.FromResult(WebScriptResult.Fail(ex.Message)); }
        }

        public override void Refresh(string webTag)
        {
            if (_native is null) return;
            try { _native.Refresh(webTag); } catch { }
        }
    }

    static void RunOnUiThread(Action action)
    {
        var dispatcher = s_platform?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            action();
        else
            dispatcher.Post(action);
    }

    sealed class NativeOhosWebViewHostBridge : OhosWebViewHostBridge
    {
        readonly OhosHostCallbacks _cb;
        readonly bool _hasCallbacks;

        public NativeOhosWebViewHostBridge(OhosHostCallbacks cb, bool hasCallbacks)
        {
            _cb = cb;
            _hasCallbacks = hasCallbacks;
        }

        public override void CreateWebComponent(string webTag, WebViewCreationOptions options)
        {
            if (!_hasCallbacks || _cb.CreateWebView == null) return;
            RunOnUiThread(() =>
            {
                byte[] tagBytes = Encoding.UTF8.GetBytes(webTag);
                byte[] urlBytes = Encoding.UTF8.GetBytes("about:blank");
                fixed (byte* pTag = tagBytes)
                fixed (byte* pUrl = urlBytes)
                    _cb.CreateWebView(pTag, tagBytes.Length, pUrl, urlBytes.Length);
            });
        }

        public override void DestroyWebComponent(string webTag)
        {
            if (!_hasCallbacks || _cb.DestroyWebView == null) return;
            RunOnUiThread(() =>
            {
                byte[] tagBytes = Encoding.UTF8.GetBytes(webTag);
                fixed (byte* pTag = tagBytes)
                    _cb.DestroyWebView(pTag, tagBytes.Length);
            });
        }

        public override void LoadUrl(string webTag, string url)
        {
            if (!_hasCallbacks || _cb.WebViewLoadUrl == null) return;
            RunOnUiThread(() =>
            {
                byte[] tagBytes = Encoding.UTF8.GetBytes(webTag);
                byte[] urlBytes = Encoding.UTF8.GetBytes(url ?? "about:blank");
                fixed (byte* pTag = tagBytes)
                fixed (byte* pUrl = urlBytes)
                    _cb.WebViewLoadUrl(pTag, tagBytes.Length, pUrl, urlBytes.Length);
            });
        }

        public override void LoadData(string webTag, string html, string? baseUrl)
        {
            if (!_hasCallbacks || _cb.WebViewLoadHtml == null) return;
            RunOnUiThread(() =>
            {
                byte[] tagBytes = Encoding.UTF8.GetBytes(webTag);
                byte[] htmlBytes = Encoding.UTF8.GetBytes(html ?? string.Empty);
                fixed (byte* pTag = tagBytes)
                fixed (byte* pHtml = htmlBytes)
                    _cb.WebViewLoadHtml(pTag, tagBytes.Length, pHtml, htmlBytes.Length);
            });
        }

        public override void GoBack(string webTag)
        {
            if (!_hasCallbacks || _cb.WebViewGoBack == null) return;
            RunOnUiThread(() =>
            {
                byte[] tagBytes = Encoding.UTF8.GetBytes(webTag);
                fixed (byte* pTag = tagBytes)
                    _cb.WebViewGoBack(pTag, tagBytes.Length);
            });
        }

        public override void GoForward(string webTag)
        {
            if (!_hasCallbacks || _cb.WebViewGoForward == null) return;
            RunOnUiThread(() =>
            {
                byte[] tagBytes = Encoding.UTF8.GetBytes(webTag);
                fixed (byte* pTag = tagBytes)
                    _cb.WebViewGoForward(pTag, tagBytes.Length);
            });
        }
    }

    sealed class NativeOhosMediaHostBridge : OhosMediaHostBridge
    {
        readonly OhosHostCallbacks _cb;
        readonly bool _hasCallbacks;

        public NativeOhosMediaHostBridge(OhosHostCallbacks cb, bool hasCallbacks)
        {
            _cb = cb;
            _hasCallbacks = hasCallbacks;
        }

        public override void CreateVideoSurfaceSlot(string mediaTag, VideoStretch initialStretch)
        {
            if (!_hasCallbacks || _cb.CreateVideoSurface == null) return;
            RunOnUiThread(() =>
            {
                byte[] tagBytes = Encoding.UTF8.GetBytes(mediaTag);
                fixed (byte* pTag = tagBytes)
                    _cb.CreateVideoSurface(pTag, tagBytes.Length, (int)initialStretch);
            });
        }

        public override void UpdateVideoStretch(string mediaTag, VideoStretch stretch)
        {
            if (!_hasCallbacks || _cb.UpdateVideoStretch == null) return;
            RunOnUiThread(() =>
            {
                byte[] tagBytes = Encoding.UTF8.GetBytes(mediaTag);
                fixed (byte* pTag = tagBytes)
                    _cb.UpdateVideoStretch(pTag, tagBytes.Length, (int)stretch);
            });
        }

        public override void DestroyVideoSurfaceSlot(string mediaTag)
        {
            if (!_hasCallbacks || _cb.DestroyVideoSurface == null) return;
            RunOnUiThread(() =>
            {
                byte[] tagBytes = Encoding.UTF8.GetBytes(mediaTag);
                fixed (byte* pTag = tagBytes)
                    _cb.DestroyVideoSurface(pTag, tagBytes.Length);
            });
        }
    }

    sealed class NativeCallbackHostBridge : OhosHostBridge
    {
        readonly OhosHostCallbacks _cb;
        string? _localClipboardCache;

        public NativeCallbackHostBridge(OhosHostCallbacks cb) => _cb = cb;

        public override void RequestWakeup()
        {
            if (_cb.Wakeup != null) _cb.Wakeup();
        }

        public override void ShowSoftKeyboard(OhosSoftKeyboardConfig config)
        {
            if (_cb.ShowSoftKeyboard != null)
                _cb.ShowSoftKeyboard((int)config.KeyboardType, (int)config.EnterKeyType);
        }

        public override void HideSoftKeyboard()
        {
            if (_cb.HideSoftKeyboard != null) _cb.HideSoftKeyboard();
        }

        public override void PerformHaptics(HapticFeedbackKind kind)
        {
            if (_cb.PerformHaptics != null) _cb.PerformHaptics((int)kind);
        }

        public override void ApplySystemBars(OhosSystemBarsState state)
        {
            if (_cb.ApplySystemBars != null)
            {
                int statusLight = state.StatusBarStyle == SystemBarStyle.LightContent ? 1 : 0;
                int navLight = state.NavigationBarStyle == SystemBarStyle.LightContent ? 1 : 0;
                int visible = state.IsStatusBarVisible ? 1 : 0;
                _cb.ApplySystemBars(statusLight, navLight, visible);
            }
        }

        public override void SetFullScreen(bool fullScreen)
        {
            if (_cb.SetFullScreen != null) _cb.SetFullScreen(fullScreen ? 1 : 0);
        }

        public override Task<bool> SetClipboardTextAsync(string text)
        {
            _localClipboardCache = text;
            if (_cb.SetClipboardText != null)
            {
                byte[] utf8 = Encoding.UTF8.GetBytes(text);
                fixed (byte* p = utf8) _cb.SetClipboardText(p, utf8.Length);
            }
            return Task.FromResult(true);
        }

        public override Task<string?> GetClipboardTextAsync()
        {
            if (_cb.RequestClipboardText != null)
            {
                var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
                s_pendingClipboardRead = tcs;
                _cb.RequestClipboardText();
                return tcs.Task;
            }
            return Task.FromResult(_localClipboardCache);
        }

        public override Task<bool> LaunchUriAsync(Uri uri)
        {
            if (_cb.LaunchUri != null)
            {
                byte[] utf8 = Encoding.UTF8.GetBytes(uri.AbsoluteUri);
                fixed (byte* p = utf8) _cb.LaunchUri(p, utf8.Length);
                return Task.FromResult(true);
            }
            return Task.FromResult(false);
        }

        public override Task<IReadOnlyList<StorageFile>> OpenFilesAsync(FilePickerOptions options)
        {
            if (_cb.OpenFiles == null)
                return Task.FromResult<IReadOnlyList<StorageFile>>(Array.Empty<StorageFile>());
            int reqId = Interlocked.Increment(ref s_nextRequestId);
            var tcs = new TaskCompletionSource<IReadOnlyList<StorageFile>>(TaskCreationOptions.RunContinuationsAsynchronously);
            s_pendingFilePickers[reqId] = tcs;
            _cb.OpenFiles(reqId);
            return tcs.Task;
        }

        public override Task<bool> ShareAsync(ShareRequest request)
        {
            if (_cb.ShareText == null)
                return Task.FromResult(false);
            int reqId = Interlocked.Increment(ref s_nextRequestId);
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            s_pendingShares[reqId] = tcs;
            byte[] titleBytes = Encoding.UTF8.GetBytes(request.Title ?? "AwAUI Studio");
            byte[] textBytes = Encoding.UTF8.GetBytes(request.Text ?? request.Uri?.AbsoluteUri ?? "AwAUI HarmonyOS NEXT");
            fixed (byte* pTitle = titleBytes)
            fixed (byte* pText = textBytes)
            {
                _cb.ShareText(reqId, pTitle, titleBytes.Length, pText, textBytes.Length);
            }
            return tcs.Task;
        }

        public override void ExitApplication()
        {
            if (_cb.CloseWindow != null) _cb.CloseWindow();
        }

        public override void SetWindowDecorVisible(bool visible)
        {
            if (_cb.SetWindowDecorVisible != null) _cb.SetWindowDecorVisible(visible ? 1 : 0);
        }

        public override void SetWindowBackdrop(int windowId, OhosWindowBackdrop backdrop)
        {
            if (_cb.SetWindowBackdrop != null) _cb.SetWindowBackdrop(windowId, (int)backdrop);
        }

        public override void BeginWindowDragMove(int windowId)
        {
            if (_cb.BeginWindowDragMove != null) _cb.BeginWindowDragMove(windowId);
        }

        public override void MinimizeWindow()
        {
            if (_cb.MinimizeWindow != null) _cb.MinimizeWindow();
        }

        public override void MaximizeWindow()
        {
            if (_cb.MaximizeWindow != null) _cb.MaximizeWindow();
        }

        public override void RecoverWindow()
        {
            if (_cb.RecoverWindow != null) _cb.RecoverWindow();
        }

        public override void SetCursor(CursorShape shape)
        {
            if (_cb.SetCursor != null) _cb.SetCursor((int)shape);
        }

        public override void CreateSubWindow(OhosSubWindowRequest request)
        {
            if (_cb.CreateSubWindow != null)
            {
                _cb.CreateSubWindow(
                    request.WindowId,
                    request.SizeDip.Width,
                    request.SizeDip.Height,
                    (int)request.Backdrop,
                    request.CornerRadiusDip ?? 24.0,
                    request.ShadowRadiusPx ?? 36.0);
            }
        }

        public override void DestroySubWindow(int windowId)
        {
            if (_cb.DestroySubWindow != null) _cb.DestroySubWindow(windowId);
        }

        public override void SetWindowCornerRadius(int windowId, double radiusDip)
        {
            if (_cb.SetWindowCornerRadius != null) _cb.SetWindowCornerRadius(windowId, radiusDip);
        }

        public override void SetWindowShadowRadius(int windowId, double radiusPx)
        {
            if (_cb.SetWindowShadowRadius != null) _cb.SetWindowShadowRadius(windowId, radiusPx);
        }

        public override void SetWindowMenuBar(int windowId, string menuJson)
        {
            if (_cb.SetWindowMenuBar == null) return;
            byte[] jsonBytes = Encoding.UTF8.GetBytes(menuJson ?? string.Empty);
            fixed (byte* p = jsonBytes)
                _cb.SetWindowMenuBar(windowId, p, jsonBytes.Length);
        }

        public override void ShowTrayIcon(int trayId, string tooltip, string? menuJson)
        {
            if (_cb.ShowTrayIcon == null) return;
            byte[] tipBytes = Encoding.UTF8.GetBytes(tooltip ?? string.Empty);
            byte[] menuBytes = string.IsNullOrEmpty(menuJson) ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(menuJson);
            fixed (byte* pTip = tipBytes)
            fixed (byte* pMenu = menuBytes)
                _cb.ShowTrayIcon(trayId, pTip, tipBytes.Length, menuBytes.Length > 0 ? pMenu : null, menuBytes.Length);
        }

        public override void UpdateTrayIcon(int trayId, string tooltip, bool visible, string? menuJson)
        {
            if (_cb.UpdateTrayIcon == null) return;
            byte[] tipBytes = Encoding.UTF8.GetBytes(tooltip ?? string.Empty);
            byte[] menuBytes = string.IsNullOrEmpty(menuJson) ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(menuJson);
            fixed (byte* pTip = tipBytes)
            fixed (byte* pMenu = menuBytes)
                _cb.UpdateTrayIcon(trayId, pTip, tipBytes.Length, visible ? 1 : 0, menuBytes.Length > 0 ? pMenu : null, menuBytes.Length);
        }

        public override void HideTrayIcon(int trayId)
        {
            if (_cb.HideTrayIcon != null) _cb.HideTrayIcon(trayId);
        }
    }

    internal static void ToggleGlassSubWindow(int mode)
    {
        if (s_subHost is not null)
        {
            CloseGlassSubWindow();
            return;
        }
        OpenOrUpdateGlassSubWindow(mode);
    }

    internal static void OpenOrUpdateGlassSubWindow(int mode)
    {
        int clamped = Math.Clamp(mode, 1, 5);
        if (s_subHost is not null && s_subRoot is not null)
        {
            s_subRoot.ApplyMode(clamped);
            return;
        }
        if (s_platform is null || s_backend is null || s_textEngine is null) return;

        var subRoot = new GlassSubWindowRoot(clamped, CloseGlassSubWindow);
        var subSheet = StyleSheet.Parse(GlassSubWindowRoot.StyleSheetText);
        var subHost = AwApp.CreateHost(
            s_platform,
            new WindowOptions
            {
                Title = "AwAUI C# 透桌面玻璃子窗",
                Decorations = WindowDecorations.None,
                TransparentBackground = true,
                Size = new Size(510, 245),
                Owner = s_platform.MainWindow,
            },
            s_backend,
            s_textEngine,
            subRoot,
            subSheet);
        subHost.ClearColor = Color.Transparent;

        if (subHost.Window is OhosWindow ohosSub)
        {
            subRoot.AttachWindow(ohosSub, subHost);
            subRoot.ApplyMode(clamped);
        }

        s_subRoot = subRoot;
        s_subHost = subHost;
        subHost.RequestFrame();
    }

    internal static void CloseGlassSubWindow()
    {
        if (s_subHost is null) return;
        var host = s_subHost;
        s_subHost = null;
        s_subRoot = null;
        try { host.Dispose(); } catch { }
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_showcase_init", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int ShowcaseInit(int width, int height, double density, OhosHostCallbacks* callbacks)
    {
        try
        {
            CloseGlassSubWindow();
            s_ecosystem?.Dispose();
            s_ecosystem = null;
            s_host?.Dispose();
            s_host = null;
            if (s_platform is not null)
            {
                OhosNativeHost.Detach(s_platform);
                s_platform.Dispose();
                s_platform = null;
            }

            bool hasCallbacks = callbacks != null;
            OhosHostCallbacks cbCopy = hasCallbacks ? *callbacks : default;

            var bridge = hasCallbacks
                ? (OhosHostBridge)new NativeCallbackHostBridge(cbCopy)
                : new DefaultOhosHostBridge();

            var platform = new OhosPlatform(bridge, width, height, density);
            OhosNativeHost.Attach(platform);
            s_platform = platform;

            bool libOhWebAvailable = ProbeSharedLibrary("libohweb.so");
            bool libAvPlayerAvailable = ProbeSharedLibrary("libavplayer.so");

            var webViewBridge = new NativeOhosWebViewHostBridge(cbCopy, hasCallbacks);
            var webViewBackend = platform.UseWebView(webViewBridge, new SafeShowcaseArkWebApi(libOhWebAvailable));
            s_webViewBackend = webViewBackend;

            var mediaBridge = new NativeOhosMediaHostBridge(cbCopy, hasCallbacks);
            var mediaBackend = platform.UseMedia(mediaBridge);
            s_mediaBackend = mediaBackend;

            var ecosystem = new ShowcaseEcosystemController(
                platform, cbCopy, hasCallbacks, webViewBackend, mediaBackend, libOhWebAvailable, libAvPlayerAvailable);
            s_ecosystem = ecosystem;

            var fontProvider = SystemFonts.Default;
            int fontCount = fontProvider.FontFiles.Count;
            var fonts = new FontCollection { SystemFonts = fontProvider };
            var textEngine = new DefaultTextEngine(fonts);
            var backend = GlesRenderer.Create(preferGpu: true);
            s_textEngine = textEngine;
            s_backend = backend;

            var chrome = new ShowcaseWindowChromeController(cbCopy, hasCallbacks);
            bool isDesktop = width / Math.Max(1.0, density) >= 680.0;
            string backendName = backend.Name;
            var root = new HarmonyShowcaseRoot(platform, () => s_host?.BackendName ?? backendName, fontCount, chrome, ecosystem, isDesktop);
            s_root = root;

            var sheet = StyleSheet.Parse(HarmonyShowcaseRoot.StyleSheetText);
            var host = AwApp.CreateHost(platform, new WindowOptions
            {
                Title = "AwAUI Studio",
                Decorations = isDesktop ? WindowDecorations.None : WindowDecorations.System,
                TransparentBackground = false,
            }, backend, textEngine, root, sheet);
            host.UseFluentTheme();
            FluentTheme.SetVariant(host.Root, FluentThemeVariant.Dark);
            root.AttachHost(host);
            host.ClearColor = new Color(11, 17, 32, 255);

            host.FrameCompleted += h =>
            {
                if (!h.LastFrame.Rendered) return;
                s_root?.UpdateFrameMetrics(h.LastFrame.TotalMs);
            };

            s_host = host;
            if (platform.Screens is { } screens)
                screens.Changed += () => s_root?.NotifyViewportChanged();
            platform.GetService<ISystemBarsService>()?.SetStatusBarStyle(SystemBarStyle.LightContent);
            host.RequestFrame();
            var icuDiag = OhosGlobalization.CollectDiagnostics();
            LogInfo($"Showcase initialized {width}x{height}@{density:F2}x fonts={fontCount} backend={host.BackendName} icu={icuDiag.Summary} vulkan={ecosystem.VulkanProbe.Summary}");
            return 0;
        }
        catch (Exception ex)
        {
            LogInfo("ShowcaseInit error: " + ex);
            return -1;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_clipboard_result", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void ClipboardResult(IntPtr utf8Ptr, int byteLength)
    {
        var tcs = s_pendingClipboardRead;
        s_pendingClipboardRead = null;
        if (tcs is null) return;
        string? text = utf8Ptr != IntPtr.Zero && byteLength > 0
            ? Marshal.PtrToStringUTF8(utf8Ptr, byteLength)
            : string.Empty;
        tcs.TrySetResult(text);
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_showcase_file_picker_result", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void FilePickerResult(int requestId, IntPtr utf8Paths, int byteLength)
    {
        if (!s_pendingFilePickers.TryRemove(requestId, out var tcs)) return;
        string raw = utf8Paths != IntPtr.Zero && byteLength > 0
            ? Marshal.PtrToStringUTF8(utf8Paths, byteLength)
            : string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            tcs.TrySetResult(Array.Empty<StorageFile>());
            return;
        }
        var lines = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var files = new List<StorageFile>(lines.Length);
        for (int i = 0; i < lines.Length; i++)
            files.Add(new OhosStorageFile(lines[i]));
        tcs.TrySetResult(files);
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_showcase_share_result", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void ShareResult(int requestId, byte succeeded)
    {
        if (s_pendingShares.TryRemove(requestId, out var tcs))
            tcs.TrySetResult(succeeded != 0);
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_select_tab", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void SelectTab(int tab) => s_root?.SetTabFromHost(tab);

    // ---- ArkWeb host callbacks ----

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_webview_attached", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void WebViewAttached(IntPtr tagUtf8, int tagLen)
    {
        if (tagUtf8 == IntPtr.Zero || tagLen <= 0) return;
        string tag = Marshal.PtrToStringUTF8(tagUtf8, tagLen);
        s_webViewBackend?.NotifyControllerAttached(tag);
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_webview_title", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void WebViewTitle(IntPtr tagUtf8, int tagLen, IntPtr titleUtf8, int titleLen)
    {
        if (tagUtf8 == IntPtr.Zero || tagLen <= 0) return;
        string tag = Marshal.PtrToStringUTF8(tagUtf8, tagLen);
        string title = titleUtf8 != IntPtr.Zero && titleLen > 0 ? Marshal.PtrToStringUTF8(titleUtf8, titleLen) : string.Empty;
        s_webViewBackend?.NotifyTitleChanged(tag, title);
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_webview_nav_done", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void WebViewNavDone(IntPtr tagUtf8, int tagLen, IntPtr urlUtf8, int urlLen, byte isSuccess, byte canGoBack, byte canGoForward)
    {
        if (tagUtf8 == IntPtr.Zero || tagLen <= 0) return;
        string tag = Marshal.PtrToStringUTF8(tagUtf8, tagLen);
        string url = urlUtf8 != IntPtr.Zero && urlLen > 0 ? Marshal.PtrToStringUTF8(urlUtf8, urlLen) : "about:blank";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            uri = new Uri("about:blank");
        s_webViewBackend?.NotifyNavigationCompleted(tag, uri, isSuccess != 0, canGoBack != 0, canGoForward != 0);
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_webview_message", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void WebViewMessage(IntPtr tagUtf8, int tagLen, IntPtr msgUtf8, int msgLen)
    {
        if (tagUtf8 == IntPtr.Zero || tagLen <= 0) return;
        string tag = Marshal.PtrToStringUTF8(tagUtf8, tagLen);
        string msg = msgUtf8 != IntPtr.Zero && msgLen > 0 ? Marshal.PtrToStringUTF8(msgUtf8, msgLen) : string.Empty;
        s_webViewBackend?.NotifyWebMessageReceived(tag, msg, "https://awaui.local");
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_webview_closed_from_host", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void WebViewClosedFromHost() =>
        s_platform?.Dispatcher.Post(() => s_ecosystem?.CloseEmbeddedWebView(notifyHost: false));

    // ---- AVPlayer video surface callbacks ----

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_media_surface_ready", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void MediaSurfaceReady(IntPtr tagUtf8, int tagLen, IntPtr nativeWindow)
    {
        if (tagUtf8 == IntPtr.Zero || tagLen <= 0 || nativeWindow == IntPtr.Zero) return;
        string tag = Marshal.PtrToStringUTF8(tagUtf8, tagLen);
        s_mediaBackend?.NotifyVideoSurfaceReady(tag, nativeWindow);
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_media_closed_from_host", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void MediaClosedFromHost() =>
        s_platform?.Dispatcher.Post(() => s_ecosystem?.CloseVideoSurfacePlayer());
}
