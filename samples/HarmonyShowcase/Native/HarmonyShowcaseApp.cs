using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AwAUI.Charts;
using AwAUI.Controls;
using AwAUI.Controls.DataGrid;
using AwAUI.Graphics;
using AwAUI.HarmonyOS;
using AwAUI.Platform;
using AwAUI.Svg;
using AwAUI.Text;
using AwAUI.Themes.Fluent;
using AwAUI.UI;
using UIButton = AwAUI.UI.Button;
using UISvg = AwAUI.UI.Svg;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Samples.HarmonyShowcase;

internal sealed class TaskItem
{
    public int Id { get; init; }
    public string Title { get; set; } = "";
    public string Category { get; set; } = "";
    public int Priority { get; set; } // 0=Low, 1=Mid, 2=High
    public bool Completed { get; set; }
}

internal sealed partial class HarmonyShowcaseRoot : Component
{
    readonly OhosPlatform _platform;
    readonly Func<string> _getBackendName;
    readonly int _fontCount;
    readonly ShowcaseWindowChromeController _chrome;
    readonly ShowcaseEcosystemController _ecosystem;
    readonly OhosGlobalizationDiagnostics _icuDiagnostics = OhosGlobalization.CollectDiagnostics();
    UIHost? _host;

    static readonly string[] s_modeLabels =
    {
        "0 关闭透明子窗",
        "1 PC 窗口玻璃",
        "2 苹果薄玻璃",
        "3 苹果磨砂 48px",
        "4 鸿蒙7.0 液态玻璃",
        "5 纯透明 Alpha=0",
    };

    static readonly (string Label, OhosFrameRateRange Range)[] s_fpsPresets =
    {
        ("30Hz 节能 (Idle)", OhosFrameRateRange.Idle),
        ("60Hz 标准", OhosFrameRateRange.Standard),
        ("90Hz 自适应 (LTPO)", OhosFrameRateRange.Adaptive),
        ("120Hz 高刷 (HighRefresh)", OhosFrameRateRange.HighRefresh),
    };

    static readonly (string Label, HapticFeedbackKind Kind)[] s_hapticKinds =
    {
        ("Light 轻触", HapticFeedbackKind.Light),
        ("Medium 中等", HapticFeedbackKind.Medium),
        ("Heavy 重击", HapticFeedbackKind.Heavy),
        ("Selection 刻度", HapticFeedbackKind.Selection),
        ("Success 成功", HapticFeedbackKind.Success),
    };

    static readonly string[] s_allTags = { "OpenGL ES", "NativeAOT", "HarmonyOS", "ArkUI XComponent", "Flexbox", "Charts", "IME", "A11y" };

    static readonly (string Q, string A)[] s_faqs =
    {
        ("为什么能在纯血鸿蒙直接运行 C#？", "AwAUI 通过 .NET NativeAOT + OpenHarmony NDK 直接编译为 musl arm64 原生共享库 libAwAUIApp.so，零虚拟机、零 Android 依赖。"),
        ("图形渲染走哪条硬件通道？", "通过 ArkUI XComponent 暴露的 OHNativeWindow* 指针，直接交给 AwAUI.Rhi.Gles（EGL + OpenGL ES 3.0）零拷贝上屏，亦支持 OH_NativeWindow 软件回退。"),
        ("如何与 ArkTS 原生能力互通？", "通过 NAPI 桥接 OhosHostBridge，主线程直接调用 @ohos.inputMethod、@ohos.pasteboard、@ohos.vibrator 与 window 系统栏接口。"),
    };

    int _activeTab; // 0=Dashboard, 1=Controls, 2=Tasks, 3=NativeLab
    bool _darkTheme = true;
    bool _borderless;
    bool _isMaximized;
    int _backdropMode; // 0=Opaque, 1=WindowEffect, 2=ThinGlass, 3=CustomFrost, 4=ImmersiveMaterial, 5=RawTransparent
    int _fontScalePreset = 1; // 0=0.9x, 1=1.0x, 2=1.15x
    int _chartRange; // 0=7天, 1=30天, 2=季度
    int _chartKind; // 0=折线面积, 1=分组柱状, 2=环形分布
    bool? _fluentCheck = true;
    int _fluentRadio = 0;
    int _fluentComboIndex = 0;
    double? _fluentNumber = 60;

    // Tab 1: Controls & Input state
    string _searchQuery = "";
    string _nickname = "鸿蒙开发者";
    string _password = "AwAUI#2026";
    bool _showPassword;
    string _bio = "AwAUI + NativeAOT 运行在纯血鸿蒙 OpenGL ES 3.0 管线上，支持原生输入法与 60FPS 触控交互。";
    double _red = 56;
    double _green = 189;
    double _blue = 248;
    double _progressVal = 78;
    bool _optGpu = true;
    bool _optHaptics = true;
    bool _optNotifications = true;
    readonly HashSet<string> _selectedTags = new(StringComparer.Ordinal) { "OpenGL ES", "NativeAOT", "HarmonyOS" };
    int _expandedFaq = 0;
    bool _modalOpen;

    // Tab 2: Tasks state
    readonly List<TaskItem> _tasks = CreateInitialTasks();
    int _nextTaskId = 100;
    int _taskFilter; // 0=全部, 1=进行中, 2=已完成, 3=高优
    string _newTaskTitle = "";
    int _newTaskPriority = 1;

    // Tab 3: Native Lab state
    string _clipboardEcho = "（尚未读取）";
    string _toast = "欢迎体验 AwAUI HarmonyOS 综合展示";
    int _backPressCount;
    bool _isFullScreen;
    int _fpsPreset = 2; // 0=Idle(30), 1=Standard(60), 2=Adaptive(90), 3=HighRefresh(120)
    double _lastFrameMs = 6.5;

    static readonly SvgDocument s_iconDashboard = SvgDocument.Parse(
        "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 24 24' fill='none' stroke='currentColor' stroke-width='2' stroke-linecap='round' stroke-linejoin='round'><rect x='3' y='3' width='7' height='9' rx='1.5'/><rect x='14' y='3' width='7' height='5' rx='1.5'/><rect x='14' y='12' width='7' height='9' rx='1.5'/><rect x='3' y='16' width='7' height='5' rx='1.5'/></svg>");
    static readonly SvgDocument s_iconControls = SvgDocument.Parse(
        "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 24 24' fill='none' stroke='currentColor' stroke-width='2' stroke-linecap='round' stroke-linejoin='round'><line x1='4' y1='21' x2='4' y2='14'/><line x1='4' y1='10' x2='4' y2='3'/><line x1='12' y1='21' x2='12' y2='12'/><line x1='12' y1='8' x2='12' y2='3'/><line x1='20' y1='21' x2='20' y2='16'/><line x1='20' y1='12' x2='20' y2='3'/><circle cx='4' cy='12' r='2'/><circle cx='12' cy='10' r='2'/><circle cx='20' cy='14' r='2'/></svg>");
    static readonly SvgDocument s_iconTasks = SvgDocument.Parse(
        "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 24 24' fill='none' stroke='currentColor' stroke-width='2' stroke-linecap='round' stroke-linejoin='round'><path d='M9 11l3 3L22 4'/><path d='M21 12v7a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h11'/></svg>");
    static readonly SvgDocument s_iconLab = SvgDocument.Parse(
        "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 24 24' fill='none' stroke='currentColor' stroke-width='2' stroke-linecap='round' stroke-linejoin='round'><path d='M9 3h6'/><path d='M10 3v6.5L4.5 19a2 2 0 0 0 1.7 3h11.6a2 2 0 0 0 1.7-3L14 9.5V3'/><path d='M8.5 14h7'/></svg>");

    public HarmonyShowcaseRoot(
        OhosPlatform platform,
        Func<string> getBackendName,
        int fontCount,
        ShowcaseWindowChromeController chrome,
        ShowcaseEcosystemController ecosystem,
        bool startDesktopGlass)
    {
        _platform = platform;
        _getBackendName = getBackendName;
        _fontCount = fontCount;
        _chrome = chrome;
        _ecosystem = ecosystem;
        _borderless = startDesktopGlass;
        _backdropMode = 0;

        if (platform.GetService<IBackButtonService>() is { } back)
        {
            back.BackRequested += OnSystemBack;
        }
    }

    public void AttachHost(UIHost host)
    {
        _host = host;
        _ecosystem.AttachUiHooks(
            ShowToast,
            Invalidate,
            dark => ApplyTheme(dark),
            tab => SetTabFromHost(tab));
    }

    public void UpdateFrameMetrics(double frameMs)
    {
        _lastFrameMs = frameMs;
    }

    public void NotifyViewportChanged() => Invalidate();

    public void SetTabFromHost(int tab)
    {
        int clamped = Math.Clamp(tab, 0, 3);
        if (_activeTab != clamped)
        {
            _activeTab = clamped;
            Invalidate();
        }
    }

    void OnSystemBack()
    {
        _backPressCount++;
        if (_modalOpen)
        {
            _modalOpen = false;
            ShowToast("系统返回手势：已关闭弹窗");
        }
        else if (_activeTab != 0)
        {
            _activeTab = 0;
            ShowToast("系统返回手势：已回到首页看板");
        }
        else
        {
            ShowToast($"已在首页（已拦截返回 {_backPressCount} 次）");
        }
        TriggerHaptic(HapticFeedbackKind.Selection);
        Invalidate();
    }

    void TriggerHaptic(HapticFeedbackKind kind)
    {
        if (_optHaptics)
            _platform.GetService<IHapticsService>()?.Perform(kind);
    }

    void ShowToast(string message) => _toast = message;

    void ApplyTheme(bool dark)
    {
        _darkTheme = dark;
        if (_host is not null)
        {
            FluentTheme.SetVariant(_host.Root, dark ? FluentThemeVariant.Dark : FluentThemeVariant.Light);
            _host.ClearColor = _backdropMode > 0
                ? Color.Transparent
                : (dark ? new Color(11, 17, 32, 255) : new Color(241, 245, 249, 255));
        }
        _platform.GetService<ISystemBarsService>()?.SetStatusBarStyle(
            dark ? SystemBarStyle.LightContent : SystemBarStyle.DarkContent);
        _platform.GetService<ISystemBarsService>()?.SetNavigationBarStyle(
            dark ? SystemBarStyle.LightContent : SystemBarStyle.DarkContent);
        _ecosystem.SyncDarkThemeChecked(dark);
        TriggerHaptic(HapticFeedbackKind.Selection);
        ShowToast(dark ? "已切换深色模式（同步浅色状态栏）" : "已切换浅色模式（同步深色状态栏）");
        Invalidate();
    }

    void ApplyBorderless(bool borderless)
    {
        _borderless = borderless;
        _chrome.SetWindowDecorVisible(!borderless);
        ShowToast(borderless ? "已切换为无边框自绘标题栏" : "已恢复鸿蒙系统标题栏");
        Invalidate();
    }

    void ApplyBackdropMode(int mode)
    {
        _backdropMode = Math.Clamp(mode, 0, 5);
        if (_backdropMode == 0)
        {
            _chrome.CloseGlassSubWindow();
            ShowToast("已关闭 C# AwAUI 透桌面子窗");
        }
        else
        {
            _chrome.OpenOrUpdateGlassSubWindow(_backdropMode);
            string label = _backdropMode switch
            {
                1 => "C# AwAUI SubWindow · PC 窗口玻璃 (WINDOW_EFFECT)",
                2 => "C# AwAUI SubWindow · 苹果薄玻璃 (BACKGROUND_THIN)",
                3 => "C# AwAUI SubWindow · 苹果磨砂 48px",
                4 => "C# AwAUI SubWindow · 鸿蒙 7.0 液态玻璃 (API 26)",
                _ => "C# AwAUI SubWindow · 纯透明 Alpha=0（无底色、无阴影）",
            };
            ShowToast(label);
        }
        Invalidate();
    }

    void ApplyFontScale(int preset)
    {
        _fontScalePreset = preset;
        double scale = preset switch { 0 => 0.9, 2 => 1.15, _ => 1.0 };
        _platform.NotifyConfigurationChanged(fontScale: scale);
        TriggerHaptic(HapticFeedbackKind.Selection);
        ShowToast($"系统字体缩放已切换为 {scale:F2}x");
        Invalidate();
    }

    protected override Node Build()
    {
        var win = _platform.CurrentWindow;
        float clientW = win?.ClientSize.Width ?? 366f;
        bool isDesktop = clientW >= 680f;
        var insets = win?.SafeAreaInsets ?? new Thickness(0, isDesktop ? 0 : 36, 0, isDesktop ? 0 : 24);
        double topPad = isDesktop ? 10 : Math.Max(36, insets.Top + 6);
        double bottomPad = isDesktop ? 8 : Math.Max(16, insets.Bottom);

        var root = new Div
        {
            Class = _darkTheme ? "app-shell theme-dark" : "app-shell theme-light",
        };

        if (isDesktop)
        {
            // 自绘苹果风无边框标题栏（经官方 IWindowChrome 驱动拖拽 + 红黄绿三键）
            if (_borderless)
            {
                var windowChrome = _platform.CurrentWindow?.GetFeature<IWindowChrome>();
                var titlebar = new Div { Class = "custom-titlebar" };

                var lights = new Div { Class = "traffic-lights" };
                lights.Children.Add(new UIButton("")
                {
                    Class = "tl-btn tl-close",
                    OnClick = _ => _platform.Exit(),
                });
                lights.Children.Add(new UIButton("")
                {
                    Class = "tl-btn tl-min",
                    OnClick = _ => windowChrome?.Minimize(),
                });
                lights.Children.Add(new UIButton("")
                {
                    Class = "tl-btn tl-max",
                    OnClick = _ =>
                    {
                        windowChrome?.ToggleMaximize();
                        _isMaximized = windowChrome?.IsMaximized ?? !_isMaximized;
                        Invalidate();
                    },
                });
                titlebar.Children.Add(lights);

                var dragZone = new Div
                {
                    Class = "titlebar-drag",
                    OnPointerDown = _ => windowChrome?.BeginDragMove(),
                };
                dragZone.Children.Add(new UIText("AwAUI Studio  ·  无边框自绘标题栏 (IWindowChrome · 按住拖动)") { Class = "titlebar-title" });
                titlebar.Children.Add(dragZone);

                var rightControls = new Div { Class = "titlebar-actions" };
                rightControls.Children.Add(new UIButton("透桌面玻璃子窗")
                {
                    Class = "pill-btn",
                    OnClick = _ =>
                    {
                        _chrome.ToggleGlassSubWindow();
                        ShowToast("已切换透桌面苹果玻璃悬浮子窗 (SubWindow)");
                        Invalidate();
                    },
                });
                rightControls.Children.Add(new UIButton("恢复系统边框")
                {
                    Class = "pill-btn",
                    OnClick = _ => ApplyBorderless(false),
                });
                titlebar.Children.Add(rightControls);
                root.Children.Add(titlebar);
            }

            var desk = new Div { Class = "desktop-shell" };

            // 左侧导航栏（PC / 2-in-1 桌面布局）
            var side = new Div { Class = "sidebar" };
            var brand = new Div { Class = "side-brand" };
            brand.Children.Add(new UIText("AwAUI Studio") { Class = "top-title" });
            brand.Children.Add(new UIText("HarmonyOS PC · 2-in-1") { Class = "top-sub" });
            side.Children.Add(brand);

            side.Children.Add(BuildSideNavButton(0, "数据看板", s_iconDashboard));
            side.Children.Add(BuildSideNavButton(1, "控件与输入", s_iconControls));
            side.Children.Add(BuildSideNavButton(2, "任务中心", s_iconTasks));
            side.Children.Add(BuildSideNavButton(3, "鸿蒙原生", s_iconLab));

            var sideFooter = new Div { Class = "side-footer" };
            sideFooter.Children.Add(new UIText($"{_getBackendName()} · {_lastFrameMs:F1}ms/帧") { Class = "top-sub" });
            var sideBtns = new Div { Class = "top-actions" };
            sideBtns.Children.Add(new UIButton(_darkTheme ? "浅色" : "深色")
            {
                Class = "pill-btn",
                OnClick = _ => ApplyTheme(!_darkTheme),
            });
            sideBtns.Children.Add(new UIButton(_fontScalePreset == 2 ? "A-" : "A+")
            {
                Class = "pill-btn",
                OnClick = _ => ApplyFontScale((_fontScalePreset + 1) % 3),
            });
            sideFooter.Children.Add(sideBtns);
            side.Children.Add(sideFooter);
            desk.Children.Add(side);

            // 右侧主工作区
            var mainCol = new Div { Class = "desktop-main" };
            var deskBody = new Div { Key = $"desk-scroll-{_activeTab}", Class = "scroll-body desktop-scroll" };
            deskBody.Children.Add(_activeTab switch
            {
                0 => BuildDashboardTab(isDesktop: true),
                1 => BuildControlsTab(),
                2 => BuildTasksTab(),
                _ => BuildNativeLabTab(),
            });
            mainCol.Children.Add(deskBody);

            var deskToast = new Div { Class = "toast-bar" };
            deskToast.Children.Add(new UIText(_toast) { Class = "toast-text" });
            mainCol.Children.Add(deskToast);
            desk.Children.Add(mainCol);

            root.Children.Add(desk);
            if (_modalOpen) root.Children.Add(BuildModalOverlay());
            return root;
        }

        // 顶部应用栏（自动避让鸿蒙手机状态栏/三挖孔）
        var header = new Div
        {
            Class = "top-bar",
            Style = FormattableString.Invariant($"padding-top: {topPad:F0}px;"),
        };
        var titleCol = new Div { Class = "top-title-col" };
        titleCol.Children.Add(new UIText("AwAUI Studio") { Class = "top-title" });
        titleCol.Children.Add(new UIText($"HarmonyOS 7.0 · {_getBackendName()} · {_lastFrameMs:F1}ms/帧") { Class = "top-sub" });
        header.Children.Add(titleCol);

        var headerActions = new Div { Class = "top-actions" };
        headerActions.Children.Add(new UIButton(_darkTheme ? "浅色" : "深色")
        {
            Class = "pill-btn",
            OnClick = _ => ApplyTheme(!_darkTheme),
        });
        headerActions.Children.Add(new UIButton(_fontScalePreset == 2 ? "A-" : "A+")
        {
            Class = "pill-btn",
            OnClick = _ => ApplyFontScale((_fontScalePreset + 1) % 3),
        });
        header.Children.Add(headerActions);
        root.Children.Add(header);

        // 中部可滚动内容区（按 Tab 分配 Key，切 Tab 自动回到顶部）
        var body = new Div { Key = $"tab-scroll-{_activeTab}", Class = "scroll-body" };
        body.Children.Add(_activeTab switch
        {
            0 => BuildDashboardTab(isDesktop: false),
            1 => BuildControlsTab(),
            2 => BuildTasksTab(),
            _ => BuildNativeLabTab(),
        });
        root.Children.Add(body);

        // Toast 状态栏
        var toastBar = new Div { Class = "toast-bar" };
        toastBar.Children.Add(new UIText(_toast) { Class = "toast-text" });
        root.Children.Add(toastBar);

        // 底部导航栏（避让底部指示条）
        var tabBar = new Div
        {
            Class = "tab-bar",
            Style = FormattableString.Invariant($"padding-bottom: {bottomPad:F0}px;"),
        };
        tabBar.Children.Add(BuildTabButton(0, "看板", s_iconDashboard));
        tabBar.Children.Add(BuildTabButton(1, "控件", s_iconControls));
        tabBar.Children.Add(BuildTabButton(2, "任务", s_iconTasks));
        tabBar.Children.Add(BuildTabButton(3, "原生", s_iconLab));
        root.Children.Add(tabBar);

        // 模态弹窗遮罩
        if (_modalOpen)
            root.Children.Add(BuildModalOverlay());

        return root;
    }

    Node BuildSideNavButton(int index, string label, SvgDocument icon)
    {
        bool active = _activeTab == index;
        var btn = new UIButton
        {
            Class = active ? "side-nav-item side-nav-active" : "side-nav-item",
            OnClick = _ =>
            {
                if (_activeTab != index)
                {
                    _activeTab = index;
                    TriggerHaptic(HapticFeedbackKind.Light);
                    Invalidate();
                }
            },
        };
        btn.Children.Add(new UISvg(icon) { Width = 18, Height = 18, Class = "tab-icon" });
        btn.Children.Add(new UIText(label) { Class = "side-nav-label" });
        return btn;
    }

    Node BuildTabButton(int index, string label, SvgDocument icon)
    {
        bool active = _activeTab == index;
        var btn = new UIButton
        {
            Class = active ? "tab-item tab-active" : "tab-item",
            OnClick = _ =>
            {
                if (_activeTab != index)
                {
                    _activeTab = index;
                    TriggerHaptic(HapticFeedbackKind.Light);
                    Invalidate();
                }
            },
        };
        btn.Children.Add(new UISvg(icon) { Width = 20, Height = 20, Class = "tab-icon" });
        btn.Children.Add(new UIText(label) { Class = "tab-label" });
        return btn;
    }

    // ------------------------------------------------------------ Tab 0: 数据看板
    Node BuildDashboardTab(bool isDesktop)
    {
        var page = new Div { Class = "page-stack" };

        // Hero 状态横幅
        var hero = new Div { Class = "hero-card" };
        var heroLeft = new Div { Class = "hero-left" };
        heroLeft.Children.Add(new UIText(isDesktop ? "纯血鸿蒙 PC / 2-in-1 原生渲染引擎" : "纯血鸿蒙原生渲染引擎") { Class = "hero-badge" });
        heroLeft.Children.Add(new UIText("C# NativeAOT × OpenGL ES 3") { Class = "hero-title" });
        heroLeft.Children.Add(new UIText($"已加载 {_fontCount} 个系统字体 · 单帧 {_lastFrameMs:F1}ms") { Class = "hero-desc" });
        hero.Children.Add(heroLeft);
        hero.Children.Add(new ProgressRing
        {
            Value = _progressVal,
            Diameter = 58,
            Thickness = 6,
            ShowProgressText = true,
            Class = "hero-ring",
        });
        page.Children.Add(hero);

        // KPI 网格（PC 端 4 列横排，手机端 2x2）
        if (isDesktop)
        {
            var kpiRow = new Div { Class = "kpi-row" };
            kpiRow.Children.Add(BuildKpiCard("活跃终端", _chartRange == 0 ? "128.4K" : _chartRange == 1 ? "492.1K" : "1.86M", "+18.4%", "#38bdf8"));
            kpiRow.Children.Add(BuildKpiCard("帧率稳定度", "99.4%", "+0.6%", "#34d399"));
            kpiRow.Children.Add(BuildKpiCard("冷启动耗时", "32.5ms", "-89%", "#a78bfa"));
            kpiRow.Children.Add(BuildKpiCard("托管堆内存", $"{GC.GetTotalMemory(false) / (1024.0 * 1024.0):F1} MB", "低占用", "#fbbf24"));
            page.Children.Add(kpiRow);
        }
        else
        {
            var kpiRow1 = new Div { Class = "kpi-row" };
            kpiRow1.Children.Add(BuildKpiCard("活跃终端", _chartRange == 0 ? "128.4K" : _chartRange == 1 ? "492.1K" : "1.86M", "+18.4%", "#38bdf8"));
            kpiRow1.Children.Add(BuildKpiCard("帧率稳定度", "99.4%", "+0.6%", "#34d399"));
            page.Children.Add(kpiRow1);

            var kpiRow2 = new Div { Class = "kpi-row" };
            kpiRow2.Children.Add(BuildKpiCard("冷启动耗时", "32.5ms", "-89%", "#a78bfa"));
            kpiRow2.Children.Add(BuildKpiCard("托管堆内存", $"{GC.GetTotalMemory(false) / (1024.0 * 1024.0):F1} MB", "低占用", "#fbbf24"));
            page.Children.Add(kpiRow2);
        }

        // 图表卡片（支持切换周期 + 图表类型）
        var chartCard = new Div { Class = "card" };
        var chartHeader = new Div { Class = "row-between" };
        chartHeader.Children.Add(new UIText("多维矢量图表 (AwAUI.Charts)") { Class = "card-title" });
        chartCard.Children.Add(chartHeader);

        var segRow = new Div { Class = "seg-row" };
        string[] ranges = { "近 7 天", "近 30 天", "本季度" };
        for (int i = 0; i < ranges.Length; i++)
        {
            int idx = i;
            segRow.Children.Add(new UIButton(ranges[i])
            {
                Class = _chartRange == idx ? "seg-btn seg-active" : "seg-btn",
                OnClick = _ => { _chartRange = idx; TriggerHaptic(HapticFeedbackKind.Selection); Invalidate(); },
            });
        }
        chartCard.Children.Add(segRow);

        var kindRow = new Div { Class = "seg-row" };
        string[] kinds = { "面积折线", "分组柱图", "终端占比" };
        for (int i = 0; i < kinds.Length; i++)
        {
            int idx = i;
            kindRow.Children.Add(new UIButton(kinds[i])
            {
                Class = _chartKind == idx ? "seg-btn seg-active-alt" : "seg-btn",
                OnClick = _ => { _chartKind = idx; TriggerHaptic(HapticFeedbackKind.Selection); Invalidate(); },
            });
        }
        chartCard.Children.Add(kindRow);

        chartCard.Children.Add(BuildActiveChart());
        page.Children.Add(chartCard);

        // 实时性能分布条
        var breakdown = new Div { Class = "card" };
        breakdown.Children.Add(new UIText("单帧管线占比预算 (16.6ms)") { Class = "card-title" });
        breakdown.Children.Add(BuildMeterRow("UI 构建 & Diff", 0.06, 16.6, "#38bdf8"));
        breakdown.Children.Add(BuildMeterRow("CSS 样式 & Flexbox 布局", 0.45, 16.6, "#a78bfa"));
        breakdown.Children.Add(BuildMeterRow("OpenGL ES 3 GPU 提交", 6.20, 16.6, "#34d399"));
        page.Children.Add(breakdown);

        return page;
    }

    Node BuildActiveChart()
    {
        double[] gpuSeries = _chartRange switch
        {
            0 => new[] { 54.0, 58.0, 62.0, 59.0, 68.0, 74.0, 82.0 },
            1 => new[] { 42.0, 49.0, 56.0, 64.0, 71.0, 79.0, 88.0 },
            _ => new[] { 35.0, 48.0, 63.0, 77.0, 85.0, 91.0, 96.0 },
        };
        double[] bizSeries = _chartRange switch
        {
            0 => new[] { 32.0, 38.0, 41.0, 46.0, 49.0, 55.0, 61.0 },
            1 => new[] { 28.0, 35.0, 44.0, 50.0, 57.0, 62.0, 70.0 },
            _ => new[] { 22.0, 34.0, 47.0, 58.0, 66.0, 74.0, 83.0 },
        };
        string[] labels = _chartRange switch
        {
            0 => new[] { "周一", "周二", "周三", "周四", "周五", "周六", "周日" },
            1 => new[] { "W1", "W2", "W3", "W4", "W5", "W6", "W7" },
            _ => new[] { "1月", "2月", "3月", "4月", "5月", "6月", "7月" },
        };

        var axisColor = _darkTheme ? Color.FromRgb(148, 163, 184) : Color.FromRgb(71, 85, 105);
        var gridColor = _darkTheme ? Color.FromRgba(148, 163, 184, 52) : Color.FromRgba(100, 116, 139, 48);

        if (_chartKind == 0)
        {
            return new LineChart
            {
                Width = 310,
                Height = 205,
                Smooth = true,
                ShowLegend = true,
                AxisColor = axisColor,
                GridColor = gridColor,
                XLabels = labels,
                Series = new[]
                {
                    new ChartSeries("GPU 吞吐", gpuSeries, Color.FromRgb(56, 189, 248)) { ShowArea = true, AreaOpacity = 0.22f, StrokeWidth = 2.5f },
                    new ChartSeries("业务活跃", bizSeries, Color.FromRgb(167, 139, 250)) { ShowArea = true, AreaOpacity = 0.16f, StrokeWidth = 2.5f },
                },
            };
        }

        if (_chartKind == 1)
        {
            return new BarChart
            {
                Width = 310,
                Height = 205,
                Mode = BarChartMode.Grouped,
                CornerRadius = 4f,
                ShowValueLabels = false,
                AxisColor = axisColor,
                GridColor = gridColor,
                Categories = labels,
                Series = new[]
                {
                    new ChartSeries("手机端", gpuSeries, Color.FromRgb(56, 189, 248)),
                    new ChartSeries("折叠/平板", bizSeries, Color.FromRgb(52, 211, 153)),
                },
            };
        }

        double[] slices = _chartRange switch
        {
            0 => new[] { 54.0, 22.0, 15.0, 9.0 },
            1 => new[] { 49.0, 25.0, 17.0, 9.0 },
            _ => new[] { 46.0, 27.0, 18.0, 9.0 },
        };
        return new PieChart
        {
            Width = 310,
            Height = 215,
            InnerRadiusRatio = 0.56f,
            ShowSliceLabels = true,
            ShowLegend = true,
            AxisColor = axisColor,
            Slices = new[]
            {
                new PieSlice("Mate 手机", slices[0], Color.FromRgb(56, 189, 248)),
                new PieSlice("Mate X 折叠", slices[1], Color.FromRgb(167, 139, 250)),
                new PieSlice("MatePad", slices[2], Color.FromRgb(52, 211, 153)),
                new PieSlice("2-in-1", slices[3], Color.FromRgb(251, 191, 36)),
            },
        };
    }

    Node BuildKpiCard(string title, string value, string delta, string accentHex)
    {
        var card = new Div { Class = "kpi-card" };
        var top = new Div { Class = "row-between" };
        top.Children.Add(new UIText(title) { Class = "kpi-title" });
        top.Children.Add(new UIText(delta) { Class = "kpi-delta", Style = $"color: {accentHex};" });
        card.Children.Add(top);
        card.Children.Add(new UIText(value) { Class = "kpi-value" });
        return card;
    }

    Node BuildMeterRow(string label, double ms, double budget, string colorHex)
    {
        double pct = Math.Clamp(ms / budget * 100.0, 4.0, 100.0);
        var wrap = new Div { Class = "meter-wrap" };
        var row = new Div { Class = "row-between" };
        row.Children.Add(new UIText(label) { Class = "meter-label" });
        row.Children.Add(new UIText($"{ms:F2} ms") { Class = "meter-val" });
        wrap.Children.Add(row);
        var track = new Div { Class = "meter-track" };
        track.Children.Add(new Div
        {
            Class = "meter-fill",
            Style = FormattableString.Invariant($"width: {pct:F1}%; background-color: {colorHex};"),
        });
        wrap.Children.Add(track);
        return wrap;
    }

    // ------------------------------------------------------------ Tab 1: 控件与输入法
    Node BuildControlsTab()
    {
        var page = new Div { Class = "page-stack" };

        // 原生输入法表单卡片
        var form = new Div { Class = "card" };
        form.Children.Add(new UIText("鸿蒙原生软键盘 & 表单输入") { Class = "card-title" });
        form.Children.Add(new UIText("点击下方任意输入框可唤起系统 @ohos.inputMethod 软键盘") { Class = "card-sub" });

        form.Children.Add(new UIText("搜索框 (InputMode = search)") { Class = "field-label" });
        form.Children.Add(new Input
        {
            Class = "text-input",
            Value = _searchQuery,
            Placeholder = "搜索组件、图表或鸿蒙 API...",
            InputMode = "search",
            EnterKeyHint = "search",
            OnInput = e => { _searchQuery = e.Value; Invalidate(); },
            OnSubmit = _ => { ShowToast($"搜索提交：{_searchQuery}"); Invalidate(); },
        });

        form.Children.Add(new UIText("开发者昵称") { Class = "field-label" });
        form.Children.Add(new Input
        {
            Class = "text-input",
            Value = _nickname,
            Placeholder = "请输入昵称",
            EnterKeyHint = "next",
            OnInput = e => { _nickname = e.Value; Invalidate(); },
        });

        var pwHead = new Div { Class = "row-between" };
        pwHead.Children.Add(new UIText("密码框 (受密码安全保护)") { Class = "field-label" });
        pwHead.Children.Add(new UIButton(_showPassword ? "隐藏" : "显示")
        {
            Class = "link-btn",
            OnClick = _ => { _showPassword = !_showPassword; Invalidate(); },
        });
        form.Children.Add(pwHead);
        form.Children.Add(new Input
        {
            Class = "text-input",
            Value = _password,
            InputType = _showPassword ? "text" : "password",
            Placeholder = "输入密钥",
            OnInput = e => { _password = e.Value; Invalidate(); },
        });

        form.Children.Add(new UIText("多行文本域 (TextArea)") { Class = "field-label" });
        form.Children.Add(new TextArea
        {
            Class = "text-area",
            Value = _bio,
            Placeholder = "输入多行备注...",
            OnInput = e => { _bio = e.Value; Invalidate(); },
        });

        form.Children.Add(new UIText("只读令牌 (ReadOnly，不弹键盘)") { Class = "field-label" });
        form.Children.Add(new Input
        {
            Class = "text-input input-readonly",
            Value = "ohos-arm64-gles3-nativeaot-v1",
            ReadOnly = true,
        });

        var submitRow = new Div { Class = "btn-row" };
        submitRow.Children.Add(new UIButton("弹出模态确认框")
        {
            Class = "primary-btn",
            OnClick = _ => { _modalOpen = true; TriggerHaptic(HapticFeedbackKind.Medium); Invalidate(); },
        });
        submitRow.Children.Add(new UIButton("收起键盘")
        {
            Class = "secondary-btn",
            OnClick = _ => { _platform.CurrentWindow?.TextInput?.Hide(); ShowToast("已请求隐藏系统软键盘"); Invalidate(); },
        });
        form.Children.Add(submitRow);
        page.Children.Add(form);

        // 实时调色板 + Slider 联动
        var colorCard = new Div { Class = "card" };
        colorCard.Children.Add(new UIText("实时 RGB 调色板 & 环形进度联动") { Class = "card-title" });
        string hex = $"#{(int)_red:X2}{(int)_green:X2}{(int)_blue:X2}";
        var preview = new Div
        {
            Class = "color-preview",
            Style = $"background-color: {hex};",
        };
        preview.Children.Add(new UIText($"实时颜色 {hex} · 进度 {_progressVal:F0}%") { Class = "color-preview-text" });
        colorCard.Children.Add(preview);

        colorCard.Children.Add(BuildSliderRow("R 通道", _red, 0, 255, v => { _red = v; Invalidate(); }));
        colorCard.Children.Add(BuildSliderRow("G 通道", _green, 0, 255, v => { _green = v; Invalidate(); }));
        colorCard.Children.Add(BuildSliderRow("B 通道", _blue, 0, 255, v => { _blue = v; Invalidate(); }));
        colorCard.Children.Add(BuildSliderRow("仪表盘进度", _progressVal, 0, 100, v => { _progressVal = v; Invalidate(); }));
        page.Children.Add(colorCard);

        // 开关与多选标签
        var optCard = new Div { Class = "card" };
        optCard.Children.Add(new UIText("开关与多选技术栈 Chips") { Class = "card-title" });
        optCard.Children.Add(BuildToggleRow("GPU OpenGL ES 3.0 加速", _optGpu, v => { _optGpu = v; TriggerHaptic(HapticFeedbackKind.Selection); Invalidate(); }));
        optCard.Children.Add(BuildToggleRow("触觉反馈 (@ohos.vibrator)", _optHaptics, v => { _optHaptics = v; Invalidate(); }));
        optCard.Children.Add(BuildToggleRow("实时帧率监控", _optNotifications, v => { _optNotifications = v; TriggerHaptic(HapticFeedbackKind.Selection); Invalidate(); }));

        var chipWrap = new Div { Class = "chip-wrap" };
        foreach (string tag in s_allTags)
        {
            string t = tag;
            bool sel = _selectedTags.Contains(t);
            chipWrap.Children.Add(new UIButton(sel ? $"✓ {t}" : t)
            {
                Class = sel ? "chip chip-selected" : "chip",
                OnClick = _ =>
                {
                    if (!_selectedTags.Remove(t)) _selectedTags.Add(t);
                    TriggerHaptic(HapticFeedbackKind.Light);
                    Invalidate();
                },
            });
        }
        optCard.Children.Add(chipWrap);
        page.Children.Add(optCard);

        // 手风琴折叠面板
        var faqCard = new Div { Class = "card" };
        faqCard.Children.Add(new UIText("架构说明 (手风琴折叠)") { Class = "card-title" });
        for (int i = 0; i < s_faqs.Length; i++)
        {
            int idx = i;
            bool open = _expandedFaq == idx;
            var item = new Div { Class = "faq-item" };
            item.Children.Add(new UIButton((open ? "▾ " : "▸ ") + s_faqs[i].Q)
            {
                Class = "faq-btn",
                OnClick = _ => { _expandedFaq = open ? -1 : idx; TriggerHaptic(HapticFeedbackKind.Light); Invalidate(); },
            });
            if (open)
                item.Children.Add(new UIText(s_faqs[i].A) { Class = "faq-body" });
            faqCard.Children.Add(item);
        }
        page.Children.Add(faqCard);

        // Fluent 官方标准控件与 DataGrid 实测卡片
        page.Children.Add(BuildFluentControlsAuditCard());

        return page;
    }

    Node BuildFluentControlsAuditCard()
    {
        var card = new Div { Class = "card" };
        card.Children.Add(new UIText("官方 Fluent 标准控件 & DataGrid 实测") { Class = "card-title" });
        card.Children.Add(new UIText("直接渲染 AwAUI.Controls + AwAUI.Themes.Fluent + AwAUI.Controls.DataGrid") { Class = "card-sub" });

        var row1 = new Div { Class = "fluent-row" };
        row1.Children.Add(new CheckBox
        {
            IsChecked = _fluentCheck,
            IsThreeState = true,
            IsCheckedChanged = v => { _fluentCheck = v; Invalidate(); },
            Children = [new UIText("三态复选框 (CheckBox)")],
        });
        row1.Children.Add(new RadioButton
        {
            GroupName = "ohos-mode",
            IsChecked = _fluentRadio == 0,
            IsCheckedChanged = c => { if (c) { _fluentRadio = 0; Invalidate(); } },
            Children = [new UIText("OpenGL ES 3")],
        });
        row1.Children.Add(new RadioButton
        {
            GroupName = "ohos-mode",
            IsChecked = _fluentRadio == 1,
            IsCheckedChanged = c => { if (c) { _fluentRadio = 1; Invalidate(); } },
            Children = [new UIText("Software")],
        });
        card.Children.Add(row1);

        var row2 = new Div { Class = "fluent-row" };
        row2.Children.Add(new ComboBox
        {
            ItemsSource = new[] { "MateBook Pro (2-in-1)", "Mate 90 Pro (手机)", "Mate X8 (折叠屏)", "MatePad Pro 13 (平板)" },
            SelectedIndex = _fluentComboIndex,
            SelectedIndexChanged = i => { _fluentComboIndex = i; ShowToast($"ComboBox 选中项 #{i}"); Invalidate(); },
        });
        row2.Children.Add(new NumericUpDown
        {
            Minimum = 30,
            Maximum = 120,
            Increment = 15,
            Value = _fluentNumber,
            ValueChanged = v => { _fluentNumber = v; Invalidate(); },
            Style = "width: 150px;",
        });
        card.Children.Add(row2);

        card.Children.Add(new ProgressBar { Value = _progressVal, Minimum = 0, Maximum = 100 });

        card.Children.Add(new Expander
        {
            Header = "官方 Expander + Calendar 交互日历",
            DefaultIsExpanded = false,
            Content = new AwAUI.Controls.Calendar(),
        });

        var auditRows = new (string Lib, string Count, string Status)[]
        {
            ("AwAUI.Controls (46 控件)", "CheckBox / Slider / ComboBox / Calendar / TreeView 等", "NativeAOT 完整支持"),
            ("AwAUI.Themes.Fluent", "浅色 / 深色 / 高对比主题样式表", "NativeAOT 完整支持"),
            ("AwAUI.Charts", "LineChart / BarChart / PieChart 矢量图表", "NativeAOT 完整支持"),
            ("AwAUI.Controls.DataGrid", "虚拟化表格（TemplateColumn 零反射）", "支持（反射列需保留元数据）"),
            ("AwAUI.Shadcn (113 文件)", "现代组件库（含 CodeBlock 剪贴板）", "NativeAOT 完整支持"),
        };

        var grid = new DataGrid
        {
            ItemsSource = auditRows,
            IsReadOnly = true,
            RowHeight = 34,
            HeaderHeight = 34,
            Style = "height: 210px; width: 100%;",
            Columns = new List<DataGridColumn>
            {
                new DataGridTemplateColumn
                {
                    Header = "组件库",
                    Width = DataGridLength.Star(1.2),
                    CellTemplate = row => new UIText(row is ValueTuple<string, string, string> r ? r.Item1 : ""),
                },
                new DataGridTemplateColumn
                {
                    Header = "覆盖能力",
                    Width = DataGridLength.Star(1.8),
                    CellTemplate = row => new UIText(row is ValueTuple<string, string, string> r ? r.Item2 : ""),
                },
                new DataGridTemplateColumn
                {
                    Header = "鸿蒙支持状态",
                    Width = DataGridLength.Star(1.1),
                    CellTemplate = row => new UIText(row is ValueTuple<string, string, string> r ? r.Item3 : ""),
                },
            },
        };
        card.Children.Add(grid);
        return card;
    }

    Node BuildSliderRow(string label, double val, double min, double max, Action<double> onChange)
    {
        var wrap = new Div { Class = "slider-wrap" };
        var head = new Div { Class = "row-between" };
        head.Children.Add(new UIText(label) { Class = "field-label" });
        head.Children.Add(new UIText($"{val:F0}") { Class = "slider-val" });
        wrap.Children.Add(head);
        wrap.Children.Add(new Slider
        {
            Minimum = min,
            Maximum = max,
            Value = val,
            SmallChange = 1,
            ValueChanged = onChange,
            Class = "custom-slider",
        });
        return wrap;
    }

    Node BuildToggleRow(string label, bool value, Action<bool> onChanged)
    {
        var row = new Div { Class = "toggle-row" };
        row.Children.Add(new UIText(label) { Class = "toggle-label" });
        var btn = new UIButton
        {
            Class = value ? "switch-track switch-on" : "switch-track",
            OnClick = _ => onChanged(!value),
        };
        btn.Children.Add(new Div { Class = value ? "switch-thumb thumb-on" : "switch-thumb" });
        row.Children.Add(btn);
        return row;
    }

    // ------------------------------------------------------------ Tab 2: 任务中心
    Node BuildTasksTab()
    {
        var page = new Div { Class = "page-stack" };
        int done = _tasks.Count(t => t.Completed);
        double pct = _tasks.Count == 0 ? 0 : (double)done / _tasks.Count * 100.0;

        var summary = new Div { Class = "card" };
        var sumHead = new Div { Class = "row-between" };
        sumHead.Children.Add(new UIText($"鸿蒙版本里程碑 ({done}/{_tasks.Count})") { Class = "card-title" });
        sumHead.Children.Add(new UIText($"{pct:F0}%") { Class = "kpi-delta", Style = "color: #34d399;" });
        summary.Children.Add(sumHead);
        var bar = new Div { Class = "meter-track" };
        bar.Children.Add(new Div
        {
            Class = "meter-fill",
            Style = FormattableString.Invariant($"width: {pct:F1}%; background-color: #34d399;"),
        });
        summary.Children.Add(bar);

        // 快速添加任务
        var addRow = new Div { Class = "add-row" };
        addRow.Children.Add(new Input
        {
            Class = "text-input add-input",
            Value = _newTaskTitle,
            Placeholder = "新增鸿蒙研发任务...",
            EnterKeyHint = "done",
            OnInput = e => { _newTaskTitle = e.Value; Invalidate(); },
            OnSubmit = _ => AddNewTask(),
        });
        addRow.Children.Add(new UIButton("添加")
        {
            Class = "primary-btn add-btn",
            OnClick = _ => AddNewTask(),
        });
        summary.Children.Add(addRow);

        // 过滤芯片
        var filterRow = new Div { Class = "seg-row" };
        string[] filters = { "全部", "进行中", "已完成", "高优" };
        for (int i = 0; i < filters.Length; i++)
        {
            int idx = i;
            filterRow.Children.Add(new UIButton(filters[i])
            {
                Class = _taskFilter == idx ? "seg-btn seg-active" : "seg-btn",
                OnClick = _ => { _taskFilter = idx; TriggerHaptic(HapticFeedbackKind.Selection); Invalidate(); },
            });
        }
        summary.Children.Add(filterRow);
        page.Children.Add(summary);

        // 列表项
        var visible = _tasks.Where(t => _taskFilter switch
        {
            1 => !t.Completed,
            2 => t.Completed,
            3 => t.Priority == 2,
            _ => true,
        }).ToList();

        foreach (var item in visible)
        {
            var t = item;
            var card = new Div { Class = t.Completed ? "task-card task-done" : "task-card" };
            card.Children.Add(new UIButton(t.Completed ? "✓" : "")
            {
                Class = t.Completed ? "check-box check-checked" : "check-box",
                OnClick = _ =>
                {
                    t.Completed = !t.Completed;
                    TriggerHaptic(t.Completed ? HapticFeedbackKind.Success : HapticFeedbackKind.Light);
                    Invalidate();
                },
            });

            var mid = new Div { Class = "task-mid" };
            mid.Children.Add(new UIText(t.Title) { Class = t.Completed ? "task-title task-strike" : "task-title" });
            var meta = new Div { Class = "task-meta" };
            meta.Children.Add(new UIText(t.Category) { Class = "badge-cat" });
            string prioText = t.Priority == 2 ? "高优" : t.Priority == 1 ? "常规" : "低优";
            string prioClass = t.Priority == 2 ? "badge-high" : t.Priority == 1 ? "badge-mid" : "badge-low";
            meta.Children.Add(new UIText(prioText) { Class = prioClass });
            mid.Children.Add(meta);
            card.Children.Add(mid);

            card.Children.Add(new UIButton("×")
            {
                Class = "del-btn",
                OnClick = _ =>
                {
                    _tasks.Remove(t);
                    TriggerHaptic(HapticFeedbackKind.Light);
                    ShowToast($"已移除：{t.Title}");
                    Invalidate();
                },
            });
            page.Children.Add(card);
        }

        return page;
    }

    void AddNewTask()
    {
        string text = _newTaskTitle.Trim();
        if (text.Length == 0)
        {
            ShowToast("请先输入任务标题");
            Invalidate();
            return;
        }
        _tasks.Insert(0, new TaskItem
        {
            Id = _nextTaskId++,
            Title = text,
            Category = "自定义",
            Priority = _newTaskPriority,
            Completed = false,
        });
        _newTaskPriority = (_newTaskPriority + 1) % 3;
        _newTaskTitle = "";
        TriggerHaptic(HapticFeedbackKind.Success);
        ShowToast($"已添加任务：{text}");
        Invalidate();
    }

    // ------------------------------------------------------------ Tab 3: 鸿蒙原生实验室
    Node BuildNativeLabTab()
    {
        var page = new Div { Class = "page-stack" };
        var win = _platform.CurrentWindow;
        var insets = win?.SafeAreaInsets ?? Thickness.Zero;
        var screen = _platform.Screens?.Primary;

        // 无边框 / 自定义标题栏 & 苹果玻璃透明实验室
        var glassLab = new Div { Class = "card" };
        glassLab.Children.Add(new UIText("无边框窗口 & 苹果玻璃 / 纯透明实验室") { Class = "card-title" });
        glassLab.Children.Add(new UIText("鸿蒙 PC 主窗受系统 ContainerModal 保护（SET_WINDOW_TRANSPARENT 仅限系统应用）；下方透桌面玻璃与纯透明 Alpha=0 自动在免特权 SubWindow 中实时生效") { Class = "card-sub" });

        var chromeRow = new Div { Class = "chip-wrap" };
        var labChrome = _platform.CurrentWindow?.GetFeature<IWindowChrome>();
        chromeRow.Children.Add(new UIButton(_borderless ? "✓ 无边框自绘标题栏" : "开启无边框自绘标题栏")
        {
            Class = _borderless ? "chip chip-active" : "chip",
            OnClick = _ => ApplyBorderless(!_borderless),
        });
        chromeRow.Children.Add(new UIButton("弹出透桌面玻璃子窗 (SubWindow)")
        {
            Class = "chip chip-active",
            OnClick = _ =>
            {
                _chrome.ToggleGlassSubWindow();
                ShowToast("已切换透桌面苹果玻璃悬浮子窗 (SubWindow)");
                Invalidate();
            },
        });
        chromeRow.Children.Add(new UIButton("按住拖拽窗口")
        {
            Class = "chip",
            OnPointerDown = _ => labChrome?.BeginDragMove(),
        });
        chromeRow.Children.Add(new UIButton("最小化")
        {
            Class = "chip",
            OnClick = _ => labChrome?.Minimize(),
        });
        chromeRow.Children.Add(new UIButton(_isMaximized ? "还原窗口" : "最大化窗口")
        {
            Class = "chip",
            OnClick = _ =>
            {
                labChrome?.ToggleMaximize();
                _isMaximized = labChrome?.IsMaximized ?? !_isMaximized;
                Invalidate();
            },
        });
        glassLab.Children.Add(chromeRow);

        var modeRow = new Div { Class = "chip-wrap" };
        for (int i = 0; i < s_modeLabels.Length; i++)
        {
            int idx = i;
            modeRow.Children.Add(new UIButton(s_modeLabels[i])
            {
                Class = _backdropMode == idx ? "chip chip-active" : "chip",
                OnClick = _ => ApplyBackdropMode(idx),
            });
        }
        glassLab.Children.Add(modeRow);

        // 应用内 GPU backdrop-filter 液态玻璃卡片演示
        var glassStage = new Div { Class = "glass-stage" };
        var glassPane = new Div { Class = "apple-glass-card" };
        glassPane.Children.Add(new UIText("Apple Liquid Glass · 应用内 GPU backdrop-filter") { Class = "glass-card-title" });
        glassPane.Children.Add(new UIText("OpenGL ES 3.0 实时抓帧高斯模糊 (blur 20px + saturate 1.8) + 1px 菲涅尔高光描边，全平台一致") { Class = "glass-card-desc" });
        glassStage.Children.Add(glassPane);
        glassLab.Children.Add(glassStage);
        page.Children.Add(glassLab);

        // 设备信息
        var devCard = new Div { Class = "card" };
        devCard.Children.Add(new UIText("设备与渲染表面诊断") { Class = "card-title" });
        devCard.Children.Add(BuildInfoRow("操作系统", "HarmonyOS 7.0.0 (API 26)"));
        devCard.Children.Add(BuildInfoRow("渲染后端", _getBackendName()));
        devCard.Children.Add(BuildInfoRow("逻辑视口", $"{win?.ClientSize.Width:F0} × {win?.ClientSize.Height:F0} @ {win?.RenderScale:F2}x"));
        devCard.Children.Add(BuildInfoRow("安全区 Insets", $"T:{insets.Top:F0} B:{insets.Bottom:F0} L:{insets.Left:F0} R:{insets.Right:F0}"));
        devCard.Children.Add(BuildInfoRow("工作区 WorkingArea", screen is null ? "-" : $"{screen.WorkingArea.Width:F0} × {screen.WorkingArea.Height:F0}"));
        devCard.Children.Add(BuildInfoRow("系统字体数", $"{_fontCount} 个 (HarmonyOS Sans)"));
        var icu = _icuDiagnostics;
        devCard.Children.Add(BuildInfoRow("ICU 本地化模式", icu.IsInvariantMode ? "Invariant（无 ICU）" : "System ICU (23KB shim → libicu.so)"));
        devCard.Children.Add(BuildInfoRow("zh-CN 日期 / 货币", $"{icu.SampleZhDate}  ·  {icu.SampleZhCurrency}"));
        devCard.Children.Add(BuildInfoRow("中文拼音排序", icu.PinyinOrderCorrect ? "阿 < 北 < 长 < 中  ✓ 通过" : "未通过"));
        devCard.Children.Add(BuildInfoRow("返回手势拦截", $"已拦截 {_backPressCount} 次"));
        page.Children.Add(devCard);

        // 原生生态实测（ArkWeb / AVPlayer / Vulkan / PC 菜单与托盘）
        var ecoCard = new Div { Class = "card" };
        ecoCard.Children.Add(new UIText("原生生态实测（ArkWeb / AVPlayer / Vulkan / PC 菜单与托盘）") { Class = "card-title" });
        ecoCard.Children.Add(new UIText("已注册 AwAUI.WebView.HarmonyOS、AwAUI.Media.HarmonyOS、AwAUI.Rhi.Vulkan 探测与 PC 原生菜单/托盘桥接") { Class = "card-sub" });
        ecoCard.Children.Add(BuildInfoRow("ArkWeb 状态", _ecosystem.WebViewStatus));
        ecoCard.Children.Add(BuildInfoRow("ArkWeb 标题", _ecosystem.WebViewTitle));
        ecoCard.Children.Add(BuildInfoRow("AVPlayer 状态", _ecosystem.MediaStatus));
        ecoCard.Children.Add(BuildInfoRow("Vulkan 探测", _ecosystem.VulkanProbe.Summary));
        ecoCard.Children.Add(BuildInfoRow("PC 菜单与托盘", _ecosystem.MenuAndTraySummary));
        ecoCard.Children.Add(BuildInfoRow("最近菜单/托盘事件", _ecosystem.LastMenuOrTrayEvent));

        var ecoRow1 = new Div { Class = "chip-wrap" };
        ecoRow1.Children.Add(new UIButton(_ecosystem.IsWebViewOpen ? "关闭 ArkWeb 内嵌预览" : "开启 ArkWeb 内嵌预览")
        {
            Class = _ecosystem.IsWebViewOpen ? "chip chip-selected" : "primary-btn",
            OnClick = _ => _ecosystem.ToggleEmbeddedWebView(),
        });
        if (_ecosystem.IsWebViewOpen)
        {
            ecoRow1.Children.Add(new UIButton("加载 OpenHarmony 官网")
            {
                Class = "chip",
                OnClick = _ => _ecosystem.LoadWebViewUrl("https://www.openharmony.cn"),
            });
        }
        ecoRow1.Children.Add(new UIButton(_ecosystem.IsVideoSlotOpen ? "关闭 AVPlayer 视频槽" : "挂载 AVPlayer 视频槽")
        {
            Class = _ecosystem.IsVideoSlotOpen ? "chip chip-selected" : "chip",
            OnClick = _ => _ecosystem.ToggleVideoSurfacePlayer(),
        });
        ecoRow1.Children.Add(new UIButton("播放 AVPlayer 音频测试")
        {
            Class = "chip",
            OnClick = _ => _ecosystem.TestAudioTone(),
        });
        ecoCard.Children.Add(ecoRow1);

        var ecoRow2 = new Div { Class = "chip-wrap" };
        ecoRow2.Children.Add(new UIButton("探测 Vulkan (VK_OHOS_surface)")
        {
            Class = "chip",
            OnClick = _ => _ecosystem.ReprobeVulkan(),
        });
        ecoRow2.Children.Add(new UIButton(_ecosystem.IsPcOverlayVisible ? "隐藏 PC 菜单/托盘栏" : "显示 PC 原生菜单/托盘栏")
        {
            Class = _ecosystem.IsPcOverlayVisible ? "chip chip-selected" : "chip",
            OnClick = _ => _ecosystem.TogglePcMenuOverlay(),
        });
        ecoRow2.Children.Add(new UIButton("自测 PC 菜单 & 托盘 C ABI 回调")
        {
            Class = "chip",
            OnClick = _ => _ecosystem.TriggerSelfTestMenuAndTray(),
        });
        ecoCard.Children.Add(ecoRow2);
        page.Children.Add(ecoCard);

        // LTPO 动态刷新率（libnative_display_soloist.so）
        var fpsCard = new Div { Class = "card" };
        fpsCard.Children.Add(new UIText("120Hz LTPO 动态刷新率 (OH_DisplaySoloist)") { Class = "card-title" });
        var curRange = win?.ExpectedFrameRateRange ?? OhosFrameRateRange.Adaptive;
        fpsCard.Children.Add(new UIText($"当前协商帧率区间：{curRange.Min} ~ {curRange.Max} Hz（期望 {curRange.Expected} Hz，不支持时自动回退 OH_NativeVSync）") { Class = "card-sub" });
        var fpsRow = new Div { Class = "chip-wrap" };
        for (int i = 0; i < s_fpsPresets.Length; i++)
        {
            int idx = i;
            var preset = s_fpsPresets[i];
            fpsRow.Children.Add(new UIButton(preset.Label)
            {
                Class = _fpsPreset == idx ? "chip chip-active" : "chip",
                OnClick = _ =>
                {
                    _fpsPreset = idx;
                    _platform.CurrentWindow?.SetExpectedFrameRateRange(preset.Range);
                    ShowToast($"已协商 LTPO 刷新率：{preset.Range.Min}~{preset.Range.Max}Hz (目标 {preset.Range.Expected}Hz)");
                    Invalidate();
                },
            });
        }
        fpsCard.Children.Add(fpsRow);
        page.Children.Add(fpsCard);

        // 剪贴板实测
        var clipCard = new Div { Class = "card" };
        clipCard.Children.Add(new UIText("系统剪贴板 (@ohos.pasteboard)") { Class = "card-title" });
        clipCard.Children.Add(new UIText($"最近读取：{_clipboardEcho}") { Class = "card-sub" });
        var clipBtns = new Div { Class = "btn-row" };
        clipBtns.Children.Add(new UIButton("写入剪贴板")
        {
            Class = "primary-btn",
            OnClick = ev =>
            {
                string sample = $"AwAUI HarmonyOS 剪贴板测试 @{DateTime.Now:HH:mm:ss}";
                _ = _platform.Clipboard?.SetTextAsync(sample);
                TriggerHaptic(HapticFeedbackKind.Success);
                ShowToast("已写入系统剪贴板");
                Invalidate();
            },
        });
        clipBtns.Children.Add(new UIButton("读取剪贴板")
        {
            Class = "secondary-btn",
            OnClick = ev =>
            {
                var task = _platform.Clipboard?.GetTextAsync();
                if (task is not null)
                {
                    _ = task.ContinueWith(t =>
                    {
                        _platform.Dispatcher.Post(() =>
                        {
                            _clipboardEcho = t.Status == System.Threading.Tasks.TaskStatus.RanToCompletion
                                ? (string.IsNullOrEmpty(t.Result) ? "（剪贴板为空）" : t.Result!)
                                : "（读取失败）";
                            ShowToast("已从系统剪贴板同步内容");
                            Invalidate();
                        });
                    });
                }
            },
        });
        clipCard.Children.Add(clipBtns);
        page.Children.Add(clipCard);

        // 触觉反馈实测
        var hapCard = new Div { Class = "card" };
        hapCard.Children.Add(new UIText("触觉反馈引擎 (@ohos.vibrator)") { Class = "card-title" });
        var hapRow = new Div { Class = "chip-wrap" };
        foreach (var (label, kind) in s_hapticKinds)
        {
            var k = kind;
            var l = label;
            hapRow.Children.Add(new UIButton(l)
            {
                Class = "chip",
                OnClick = _ =>
                {
                    _platform.GetService<IHapticsService>()?.Perform(k);
                    ShowToast($"已触发触觉反馈：{l}");
                    Invalidate();
                },
            });
        }
        hapCard.Children.Add(hapRow);
        page.Children.Add(hapCard);

        // 系统栏、文件选择、系统分享与外链拉起
        var sysCard = new Div { Class = "card" };
        sysCard.Children.Add(new UIText("系统栏、文件选择器、系统分享与外部链接") { Class = "card-title" });
        var sysRow = new Div { Class = "chip-wrap" };
        sysRow.Children.Add(new UIButton(_isFullScreen ? "退出沉浸全屏" : "开启沉浸全屏")
        {
            Class = "secondary-btn",
            OnClick = _ =>
            {
                _isFullScreen = !_isFullScreen;
                _platform.CurrentWindow?.SetWindowState(_isFullScreen ? WindowState.FullScreen : WindowState.Normal);
                ShowToast(_isFullScreen ? "已切换沉浸式全屏" : "已恢复常规窗口态");
                Invalidate();
            },
        });
        sysRow.Children.Add(new UIButton("选择系统文件 (DocumentViewPicker)")
        {
            Class = "primary-btn",
            OnClick = ev =>
            {
                var task = _platform.StorageProvider?.OpenFilesAsync(new FilePickerOptions { Title = "选择文档" });
                if (task is not null)
                {
                    _ = task.ContinueWith(t =>
                    {
                        _platform.Dispatcher.Post(() =>
                        {
                            var files = t.Status == System.Threading.Tasks.TaskStatus.RanToCompletion ? t.Result : null;
                            ShowToast(files is { Count: > 0 }
                                ? $"DocumentViewPicker 已选择 {files.Count} 个文件：{files[0].Name}"
                                : "已取消文件选择");
                            Invalidate();
                        });
                    });
                }
            },
        });
        sysRow.Children.Add(new UIButton("系统分享 (systemShare)")
        {
            Class = "secondary-btn",
            OnClick = ev =>
            {
                var task = _platform.GetService<IShareService>()?.ShareAsync(new ShareRequest
                {
                    Title = "AwAUI Studio for HarmonyOS",
                    Text = "C# NativeAOT + OpenGL ES 3.0 原生运行于纯血鸿蒙 7.0！",
                });
                if (task is not null)
                {
                    _ = task.ContinueWith(t =>
                    {
                        _platform.Dispatcher.Post(() =>
                        {
                            ShowToast(t.Status == System.Threading.Tasks.TaskStatus.RanToCompletion && t.Result
                                ? "已拉起鸿蒙原生系统分享面板"
                                : "系统分享未完成或取消");
                            Invalidate();
                        });
                    });
                }
            },
        });
        sysRow.Children.Add(new UIButton("打开 OpenHarmony 官网")
        {
            Class = "secondary-btn",
            OnClick = ev =>
            {
                _ = _platform.Launcher?.LaunchUriAsync(new Uri("https://www.openharmony.cn"));
                ShowToast("已通过 UIAbilityContext.openLink 发起跳转");
                Invalidate();
            },
        });
        sysCard.Children.Add(sysRow);
        page.Children.Add(sysCard);

        return page;
    }

    Node BuildInfoRow(string key, string val)
    {
        var row = new Div { Class = "info-row" };
        row.Children.Add(new UIText(key) { Class = "info-key" });
        row.Children.Add(new UIText(val) { Class = "info-val" });
        return row;
    }

    Node BuildModalOverlay()
    {
        var backdrop = new Div { Class = "modal-backdrop" };
        var sheet = new Div { Class = "modal-sheet" };
        sheet.Children.Add(new UIText("表单预览与确认") { Class = "card-title" });
        sheet.Children.Add(new UIText($"开发者：{_nickname}") { Class = "card-sub" });
        sheet.Children.Add(new UIText($"已选技术栈：{string.Join(" / ", _selectedTags)}") { Class = "card-sub" });
        sheet.Children.Add(new UIText($"备注长度：{_bio.Length} 字符") { Class = "card-sub" });
        var btns = new Div { Class = "btn-row" };
        btns.Children.Add(new UIButton("取消")
        {
            Class = "secondary-btn",
            OnClick = _ => { _modalOpen = false; Invalidate(); },
        });
        btns.Children.Add(new UIButton("确认提交")
        {
            Class = "primary-btn",
            OnClick = _ =>
            {
                _modalOpen = false;
                TriggerHaptic(HapticFeedbackKind.Success);
                ShowToast($"表单已提交（{_nickname}）");
                Invalidate();
            },
        });
        sheet.Children.Add(btns);
        backdrop.Children.Add(sheet);
        return backdrop;
    }

    static List<TaskItem> CreateInitialTasks() => new()
    {
        new TaskItem { Id = 1, Title = "打通 OHNativeWindow → OpenGL ES 3.0 零拷贝交换链", Category = "渲染 RHI", Priority = 2, Completed = true },
        new TaskItem { Id = 2, Title = "适配 OH_NativeVSync + uv_async 主线程帧同步", Category = "帧调度", Priority = 2, Completed = true },
        new TaskItem { Id = 3, Title = "枚举纯血鸿蒙 197 个系统字体与 HarmonyOS Sans 回退", Category = "文本排版", Priority = 2, Completed = true },
        new TaskItem { Id = 4, Title = "接入 ArkTS @ohos.inputMethod 软键盘与组合输入", Category = "输入法", Priority = 2, Completed = true },
        new TaskItem { Id = 5, Title = "桥接 @ohos.pasteboard 系统剪贴板读写", Category = "原生能力", Priority = 1, Completed = true },
        new TaskItem { Id = 6, Title = "适配 Mate 90 Pro 三挖孔安全区与软键盘避让", Category = "窗口布局", Priority = 2, Completed = true },
        new TaskItem { Id = 7, Title = "实现 OH_NativeWindow 软件光栅化后备通路", Category = "渲染 RHI", Priority = 1, Completed = true },
        new TaskItem { Id = 8, Title = "验证 LineChart / BarChart / PieChart 矢量自绘", Category = "图表引擎", Priority = 1, Completed = true },
        new TaskItem { Id = 9, Title = "支持 Mate X8 折叠屏展开/合拢动态分辨率切换", Category = "多形态", Priority = 2, Completed = false },
        new TaskItem { Id = 10, Title = "适配 MatePad Pro 13 手写笔压感与悬浮指针", Category = "输入法", Priority = 1, Completed = false },
        new TaskItem { Id = 11, Title = "对接 ArkUI AccessibilityProvider 屏幕朗读节点树", Category = "无障碍", Priority = 1, Completed = false },
        new TaskItem { Id = 12, Title = "集成 DocumentViewPicker 系统文件/相册选择器", Category = "存储服务", Priority = 1, Completed = false },
        new TaskItem { Id = 13, Title = "对接 @hms.collaboration.systemShare 原生分享面板", Category = "原生能力", Priority = 0, Completed = false },
        new TaskItem { Id = 14, Title = "支持 MateBook Pro 2-in-1 自由多窗与键鼠快捷键", Category = "多形态", Priority = 1, Completed = false },
        new TaskItem { Id = 15, Title = "引入 120Hz LTPO 动态刷新率自适配策略", Category = "性能优化", Priority = 2, Completed = false },
        new TaskItem { Id = 16, Title = "完善 Want Deep Link / App Linking 冷热唤起", Category = "系统集成", Priority = 0, Completed = false },
    };

    public const string StyleSheetText = """
        :root {
            background-color: transparent;
        }
        .app-shell {
            display: flex;
            flex-direction: column;
            width: 100%;
            height: 100%;
            font-family: "HarmonyOS Sans", "HarmonyOS Sans SC", sans-serif;
        }
        .theme-dark {
            background-color: #0b1120;
            color: #f1f5f9;
        }
        .theme-light {
            background-color: #f1f5f9;
            color: #0f172a;
        }
        .glass-sidebar, .glass-full, .glass-raw {
            background-color: transparent;
        }

        .custom-titlebar {
            height: 40px;
            display: flex;
            flex-direction: row;
            align-items: center;
            padding: 0 14px;
            gap: 12px;
            background-color: rgba(15, 23, 42, 0.42);
            border-bottom: 1px solid rgba(255, 255, 255, 0.12);
        }
        .theme-light .custom-titlebar {
            background-color: rgba(255, 255, 255, 0.48);
            border-bottom: 1px solid rgba(15, 23, 42, 0.10);
        }
        .traffic-lights {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 8px;
        }
        .tl-btn {
            width: 13px;
            height: 13px;
            border-radius: 7px;
            border: 1px solid rgba(0, 0, 0, 0.22);
            padding: 0;
        }
        .tl-close { background-color: #ff5f57; }
        .tl-min { background-color: #febc2e; }
        .tl-max { background-color: #28c840; }
        .titlebar-drag {
            flex: 1;
            height: 100%;
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: center;
        }
        .titlebar-title {
            font-size: 12px;
            font-weight: 600;
            color: #e2e8f0;
        }
        .theme-light .titlebar-title { color: #1e293b; }
        .titlebar-actions {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 6px;
        }

        .glass-sidebar .sidebar {
            background-color: rgba(15, 23, 42, 0.34);
            border-right: 1px solid rgba(255, 255, 255, 0.14);
        }
        .theme-light.glass-sidebar .sidebar {
            background-color: rgba(255, 255, 255, 0.38);
            border-right: 1px solid rgba(15, 23, 42, 0.10);
        }
        .glass-sidebar .desktop-main {
            background-color: rgba(11, 17, 32, 0.88);
        }
        .theme-light.glass-sidebar .desktop-main {
            background-color: rgba(241, 245, 249, 0.90);
        }

        .glass-full .sidebar {
            background-color: rgba(15, 23, 42, 0.24);
            border-right: 1px solid rgba(255, 255, 255, 0.16);
        }
        .glass-full .desktop-main {
            background-color: rgba(11, 17, 32, 0.34);
        }
        .theme-light.glass-full .sidebar {
            background-color: rgba(255, 255, 255, 0.28);
            border-right: 1px solid rgba(15, 23, 42, 0.10);
        }
        .theme-light.glass-full .desktop-main {
            background-color: rgba(255, 255, 255, 0.36);
        }
        .glass-full .card {
            background-color: rgba(15, 23, 42, 0.44);
            border: 1px solid rgba(255, 255, 255, 0.18);
        }
        .theme-light.glass-full .card {
            background-color: rgba(255, 255, 255, 0.56);
            border: 1px solid rgba(255, 255, 255, 0.72);
        }

        .glass-raw .sidebar {
            background-color: rgba(15, 23, 42, 0.16);
            border-right: 1px solid rgba(255, 255, 255, 0.20);
        }
        .glass-raw .desktop-main {
            background-color: rgba(11, 17, 32, 0.12);
        }
        .glass-raw .card {
            background-color: rgba(15, 23, 42, 0.38);
            border: 1px solid rgba(255, 255, 255, 0.22);
        }

        .glass-stage {
            border-radius: 14px;
            padding: 18px;
            background: linear-gradient(135deg, #0ea5e9 0%, #8b5cf6 48%, #ec4899 100%);
        }
        .apple-glass-card {
            border-radius: 14px;
            padding: 14px 16px;
            background-color: rgba(255, 255, 255, 0.18);
            border: 1px solid rgba(255, 255, 255, 0.42);
            backdrop-filter: blur(20px) saturate(1.8);
            display: flex;
            flex-direction: column;
            gap: 4px;
        }
        .glass-card-title { font-size: 14px; font-weight: 700; color: #ffffff; }
        .glass-card-desc { font-size: 11px; color: rgba(255, 255, 255, 0.90); }

        .top-bar {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            padding: 12px 16px 12px 16px;
            border-bottom: 1px solid #1e293b;
        }
        .theme-light .top-bar {
            background-color: #ffffff;
            border-bottom: 1px solid #e2e8f0;
        }
        .top-title-col { display: flex; flex-direction: column; gap: 2px; }
        .top-title { font-size: 19px; font-weight: 700; color: #38bdf8; }
        .theme-light .top-title { color: #0284c7; }
        .top-sub { font-size: 11px; color: #94a3b8; }
        .theme-light .top-sub { color: #64748b; }
        .top-actions { display: flex; flex-direction: row; gap: 6px; }
        .pill-btn {
            background-color: #1e293b;
            color: #e2e8f0;
            border: 1px solid #334155;
            border-radius: 14px;
            padding: 5px 11px;
            font-size: 12px;
            font-weight: 600;
        }
        .theme-light .pill-btn {
            background-color: #f1f5f9;
            color: #1e293b;
            border: 1px solid #cbd5e1;
        }

        .scroll-body {
            flex: 1;
            min-height: 0;
            overflow-y: auto;
            padding: 12px 14px 16px 14px;
            scrollbar-color: rgba(148, 163, 184, 0.85) transparent;
        }
        .theme-light .scroll-body {
            scrollbar-color: rgba(71, 85, 105, 0.65) transparent;
        }
        .desktop-shell {
            display: flex;
            flex-direction: row;
            width: 100%;
            flex: 1;
            min-height: 0;
        }
        .sidebar {
            width: 210px;
            display: flex;
            flex-direction: column;
            gap: 6px;
            padding: 18px 14px;
            background-color: #0f172a;
            border-right: 1px solid #1e293b;
        }
        .theme-light .sidebar {
            background-color: #ffffff;
            border-right: 1px solid #e2e8f0;
        }
        .side-brand {
            display: flex;
            flex-direction: column;
            gap: 3px;
            padding-bottom: 14px;
            margin-bottom: 6px;
            border-bottom: 1px solid #1e293b;
        }
        .theme-light .side-brand { border-bottom: 1px solid #e2e8f0; }
        .side-nav-item {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 10px;
            padding: 10px 12px;
            border-radius: 10px;
            border: none;
            background-color: transparent;
            color: #94a3b8;
            text-align: left;
        }
        .theme-light .side-nav-item { color: #475569; }
        .side-nav-active {
            background-color: #1e293b;
            color: #38bdf8;
        }
        .theme-light .side-nav-active {
            background-color: #e0f2fe;
            color: #0284c7;
        }
        .side-nav-label { font-size: 13px; font-weight: 600; }
        .side-footer {
            margin-top: auto;
            display: flex;
            flex-direction: column;
            gap: 8px;
            padding-top: 12px;
            border-top: 1px solid #1e293b;
        }
        .theme-light .side-footer { border-top: 1px solid #e2e8f0; }
        .desktop-main {
            flex: 1;
            min-width: 0;
            display: flex;
            flex-direction: column;
            height: 100%;
        }
        .desktop-scroll {
            padding: 18px 24px 24px 24px;
        }
        .page-stack {
            display: flex;
            flex-direction: column;
            gap: 12px;
        }

        .hero-card {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            background: linear-gradient(135deg, #1d4ed8, #0f172a);
            border: 1px solid #3b82f6;
            border-radius: 16px;
            padding: 14px 16px;
            gap: 12px;
        }
        .hero-left { display: flex; flex-direction: column; gap: 4px; flex: 1; }
        .hero-badge { font-size: 11px; font-weight: 700; color: #7dd3fc; }
        .hero-title { font-size: 16px; font-weight: 700; color: #ffffff; }
        .hero-desc { font-size: 11px; color: #cbd5e1; }
        .hero-ring { color: #38bdf8; }

        .kpi-row { display: flex; flex-direction: row; gap: 10px; }
        .kpi-card {
            flex: 1;
            display: flex;
            flex-direction: column;
            gap: 6px;
            background-color: #111c33;
            border: 1px solid #1e293b;
            border-radius: 14px;
            padding: 12px;
        }
        .theme-light .kpi-card {
            background-color: #ffffff;
            border: 1px solid #e2e8f0;
        }
        .kpi-title { font-size: 11px; color: #94a3b8; }
        .theme-light .kpi-title { color: #64748b; }
        .kpi-delta { font-size: 11px; font-weight: 700; }
        .kpi-value { font-size: 19px; font-weight: 700; }

        .card {
            display: flex;
            flex-direction: column;
            gap: 10px;
            background-color: #111c33;
            border: 1px solid #1e293b;
            border-radius: 16px;
            padding: 14px;
        }
        .theme-light .card {
            background-color: #ffffff;
            border: 1px solid #e2e8f0;
        }
        .card-title { font-size: 15px; font-weight: 700; }
        .card-sub { font-size: 12px; color: #94a3b8; }
        .theme-light .card-sub { color: #64748b; }

        .row-between {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            gap: 8px;
        }

        .seg-row { display: flex; flex-direction: row; gap: 6px; }
        .seg-btn {
            flex: 1;
            background-color: #1e293b;
            color: #cbd5e1;
            border: 1px solid #334155;
            border-radius: 10px;
            padding: 6px 8px;
            font-size: 12px;
            font-weight: 600;
            text-align: center;
        }
        .theme-light .seg-btn {
            background-color: #f1f5f9;
            color: #475569;
            border: 1px solid #cbd5e1;
        }
        .seg-active {
            background-color: #0284c7;
            color: #ffffff;
            border: 1px solid #38bdf8;
        }
        .seg-active-alt {
            background-color: #7c3aed;
            color: #ffffff;
            border: 1px solid #a78bfa;
        }

        .meter-wrap { display: flex; flex-direction: column; gap: 4px; }
        .meter-label { font-size: 12px; color: #cbd5e1; }
        .theme-light .meter-label { color: #334155; }
        .meter-val { font-size: 12px; font-weight: 600; color: #94a3b8; }
        .meter-track {
            width: 100%;
            height: 7px;
            border-radius: 4px;
            background-color: #1e293b;
            overflow: hidden;
        }
        .theme-light .meter-track { background-color: #e2e8f0; }
        .meter-fill { height: 7px; border-radius: 4px; }

        .field-label { font-size: 12px; font-weight: 600; color: #94a3b8; }
        .theme-light .field-label { color: #475569; }
        .text-input {
            background-color: #0f172a;
            color: #f8fafc;
            border: 1px solid #334155;
            border-radius: 10px;
            padding: 9px 11px;
            font-size: 14px;
        }
        .theme-light .text-input {
            background-color: #f8fafc;
            color: #0f172a;
            border: 1px solid #cbd5e1;
        }
        .text-input:focus { border-color: #38bdf8; }
        .input-readonly { opacity: 0.72; }
        .text-area {
            background-color: #0f172a;
            color: #f8fafc;
            border: 1px solid #334155;
            border-radius: 10px;
            padding: 9px 11px;
            font-size: 13px;
            height: 72px;
        }
        .theme-light .text-area {
            background-color: #f8fafc;
            color: #0f172a;
            border: 1px solid #cbd5e1;
        }

        .btn-row { display: flex; flex-direction: row; gap: 8px; }
        .primary-btn {
            flex: 1;
            background-color: #0284c7;
            color: #ffffff;
            border: none;
            border-radius: 10px;
            padding: 10px 12px;
            font-size: 13px;
            font-weight: 700;
            text-align: center;
        }
        .secondary-btn {
            flex: 1;
            background-color: #1e293b;
            color: #e2e8f0;
            border: 1px solid #334155;
            border-radius: 10px;
            padding: 10px 12px;
            font-size: 13px;
            font-weight: 600;
            text-align: center;
        }
        .theme-light .secondary-btn {
            background-color: #e2e8f0;
            color: #0f172a;
            border: 1px solid #cbd5e1;
        }
        .link-btn {
            background-color: transparent;
            border: none;
            color: #38bdf8;
            font-size: 12px;
            font-weight: 600;
            padding: 2px 6px;
        }

        .color-preview {
            border-radius: 12px;
            padding: 16px 12px;
            align-items: center;
            justify-content: center;
        }
        .color-preview-text {
            font-size: 13px;
            font-weight: 700;
            color: #0f172a;
            background-color: rgba(255, 255, 255, 0.82);
            padding: 4px 10px;
            border-radius: 8px;
        }
        .slider-wrap { display: flex; flex-direction: column; gap: 4px; }
        .slider-val { font-size: 12px; font-weight: 700; color: #38bdf8; padding-right: 4px; }
        .aw-slider {
            position: relative;
            width: 100%;
            height: 28px;
            display: flex;
            align-items: center;
            background-color: transparent;
            border: none;
            padding: 0 10px;
        }
        .aw-slider [part="track"] {
            width: 100%;
            height: 6px;
            border-radius: 3px;
            background-color: #1e293b;
        }
        .theme-light .aw-slider [part="track"] { background-color: #cbd5e1; }
        .aw-slider [part="range"] {
            border-radius: 3px;
            background-color: #38bdf8;
        }
        .aw-slider [part="thumb"] {
            width: 18px;
            height: 18px;
            border-radius: 9px;
            background-color: #ffffff;
            border: 2px solid #0284c7;
        }

        .toggle-row {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            padding: 4px 0;
        }
        .toggle-label { font-size: 13px; }
        .switch-track {
            width: 44px;
            height: 24px;
            border-radius: 12px;
            background-color: #334155;
            border: none;
            padding: 2px;
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: flex-start;
        }
        .switch-on { background-color: #0284c7; justify-content: flex-end; }
        .switch-thumb {
            width: 20px;
            height: 20px;
            border-radius: 10px;
            background-color: #ffffff;
        }

        .chip-wrap { display: flex; flex-direction: row; flex-wrap: wrap; gap: 8px; }
        .chip {
            background-color: #1e293b;
            color: #cbd5e1;
            border: 1px solid #334155;
            border-radius: 14px;
            padding: 6px 11px;
            font-size: 12px;
        }
        .theme-light .chip {
            background-color: #f1f5f9;
            color: #334155;
            border: 1px solid #cbd5e1;
        }
        .chip-selected {
            background-color: #0369a1;
            color: #ffffff;
            border: 1px solid #38bdf8;
        }

        .faq-item {
            display: flex;
            flex-direction: column;
            gap: 6px;
            border-top: 1px solid #1e293b;
            padding-top: 8px;
        }
        .theme-light .faq-item { border-top: 1px solid #e2e8f0; }
        .faq-btn {
            display: flex;
            flex-direction: row;
            justify-content: flex-start;
            align-items: center;
            width: 100%;
            background-color: transparent;
            border: none;
            color: inherit;
            text-align: left;
            font-size: 13px;
            font-weight: 600;
            padding: 4px 0;
        }
        .fluent-row {
            display: flex;
            flex-direction: row;
            flex-wrap: wrap;
            align-items: center;
            gap: 14px;
        }
        .faq-body { font-size: 12px; color: #94a3b8; line-height: 1.5; padding-bottom: 4px; }
        .theme-light .faq-body { color: #475569; }

        .add-row { display: flex; flex-direction: row; gap: 8px; align-items: center; }
        .add-input { flex: 1; }
        .add-btn { flex: 0; padding: 9px 14px; }

        .task-card {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 10px;
            background-color: #111c33;
            border: 1px solid #1e293b;
            border-radius: 14px;
            padding: 11px 12px;
        }
        .theme-light .task-card { background-color: #ffffff; border: 1px solid #e2e8f0; }
        .task-done { opacity: 0.72; }
        .check-box {
            width: 24px;
            height: 24px;
            border-radius: 7px;
            border: 2px solid #475569;
            background-color: transparent;
            color: #ffffff;
            font-size: 13px;
            font-weight: 700;
            text-align: center;
        }
        .check-checked {
            background-color: #10b981;
            border-color: #10b981;
        }
        .task-mid { flex: 1; display: flex; flex-direction: column; gap: 5px; }
        .task-title { font-size: 13px; font-weight: 600; }
        .task-strike { color: #64748b; }
        .task-meta { display: flex; flex-direction: row; gap: 6px; }
        .badge-cat {
            font-size: 10px;
            padding: 2px 7px;
            border-radius: 6px;
            background-color: #1e293b;
            color: #94a3b8;
        }
        .theme-light .badge-cat { background-color: #f1f5f9; color: #475569; }
        .badge-high { font-size: 10px; padding: 2px 7px; border-radius: 6px; background-color: #450a0a; color: #fca5a5; }
        .badge-mid { font-size: 10px; padding: 2px 7px; border-radius: 6px; background-color: #1e3a8a; color: #93c5fd; }
        .badge-low { font-size: 10px; padding: 2px 7px; border-radius: 6px; background-color: #14532d; color: #86efac; }
        .del-btn {
            width: 26px;
            height: 26px;
            border-radius: 13px;
            background-color: transparent;
            border: none;
            color: #64748b;
            font-size: 16px;
        }

        .info-row {
            display: flex;
            flex-direction: row;
            justify-content: space-between;
            border-bottom: 1px solid #1e293b;
            padding: 6px 0;
        }
        .theme-light .info-row { border-bottom: 1px solid #e2e8f0; }
        .info-key { font-size: 12px; color: #94a3b8; }
        .theme-light .info-key { color: #64748b; }
        .info-val { font-size: 12px; font-weight: 600; }

        .toast-bar {
            background-color: #172554;
            border-top: 1px solid #1d4ed8;
            padding: 6px 14px;
        }
        .theme-light .toast-bar {
            background-color: #e0f2fe;
            border-top: 1px solid #bae6fd;
        }
        .toast-text { font-size: 11px; color: #93c5fd; }
        .theme-light .toast-text { color: #0369a1; }

        .tab-bar {
            display: flex;
            flex-direction: row;
            background-color: #0f172a;
            border-top: 1px solid #1e293b;
            padding-top: 8px;
        }
        .theme-light .tab-bar {
            background-color: #ffffff;
            border-top: 1px solid #e2e8f0;
        }
        .tab-item {
            flex: 1;
            display: flex;
            flex-direction: column;
            align-items: center;
            justify-content: center;
            gap: 3px;
            background-color: transparent;
            border: none;
            color: #64748b;
            padding: 4px 0;
        }
        .tab-active { color: #38bdf8; }
        .theme-light .tab-active { color: #0284c7; }
        .tab-label { font-size: 11px; font-weight: 600; }

        .modal-backdrop {
            position: fixed;
            top: 0;
            left: 0;
            right: 0;
            bottom: 0;
            background-color: rgba(2, 6, 23, 0.72);
            display: flex;
            align-items: center;
            justify-content: center;
            padding: 20px;
        }
        .modal-sheet {
            width: 100%;
            display: flex;
            flex-direction: column;
            gap: 10px;
            background-color: #1e293b;
            border: 1px solid #38bdf8;
            border-radius: 16px;
            padding: 18px;
        }
        .theme-light .modal-sheet { background-color: #ffffff; }
        """;
}
