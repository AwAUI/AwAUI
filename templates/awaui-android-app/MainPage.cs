using System;
using AwAUI.Android;
using AwAUI.Css;
using AwAUI.Platform;
using AwAUI.UI;
using UiText = AwAUI.UI.Text;

namespace AwAUIAndroidApp;

/// <summary>
/// 响应式 Android 示例主页面：适配手机竖屏与平板/折叠屏宽屏布局，
/// 包含交互计数器（带触觉反馈）、深浅色主题切换与设备信息面板。
/// </summary>
public sealed class MainPage : Component
{
    readonly AndroidPlatform _platform;
    readonly string _rendererName;
    int _count;
    bool _darkTheme = true;

    public MainPage(AndroidPlatform platform, string rendererName)
    {
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _rendererName = string.IsNullOrWhiteSpace(rendererName) ? "GLES" : rendererName;
    }

    public static StyleSheet Styles { get; } = StyleSheet.Parse("""
        .page {
            width: 100%;
            height: 100%;
            padding: 48px 20px 28px 20px;
            display: flex;
            flex-direction: column;
            gap: 16px;
            overflow-y: auto;
            background-color: #0f172a;
            color: #f8fafc;
        }
        .page.light {
            background-color: #f8fafc;
            color: #0f172a;
        }
        .shell {
            width: 100%;
            max-width: 960px;
            margin: 0 auto;
            display: flex;
            flex-direction: column;
            gap: 16px;
        }
        .header {
            display: flex;
            flex-direction: row;
            flex-wrap: wrap;
            justify-content: space-between;
            align-items: center;
            gap: 12px;
            padding: 18px 20px;
            border-radius: 16px;
            background-color: #1e293b;
            border: 1px solid #334155;
        }
        .page.light .header {
            background-color: #ffffff;
            border: 1px solid #e2e8f0;
        }
        .header-text {
            display: flex;
            flex-direction: column;
            gap: 4px;
        }
        .title {
            font-size: 24px;
            font-weight: 700;
            color: #38bdf8;
        }
        .page.light .title {
            color: #0284c7;
        }
        .subtitle {
            font-size: 13px;
            color: #94a3b8;
        }
        .page.light .subtitle {
            color: #475569;
        }
        .grid {
            display: flex;
            flex-direction: row;
            flex-wrap: wrap;
            gap: 16px;
        }
        .card {
            flex: 1 1 300px;
            padding: 20px;
            border-radius: 16px;
            background-color: #1e293b;
            border: 1px solid #334155;
            display: flex;
            flex-direction: column;
            gap: 14px;
        }
        .page.light .card {
            background-color: #ffffff;
            border: 1px solid #e2e8f0;
        }
        .card-title {
            font-size: 16px;
            font-weight: 600;
            color: #e2e8f0;
        }
        .page.light .card-title {
            color: #0f172a;
        }
        .counter-value {
            font-size: 44px;
            font-weight: 700;
            color: #f8fafc;
        }
        .page.light .counter-value {
            color: #0f172a;
        }
        .actions {
            display: flex;
            flex-direction: row;
            flex-wrap: wrap;
            gap: 10px;
        }
        button.btn {
            height: 44px;
            padding: 0 18px;
            border-radius: 12px;
            font-size: 14px;
            font-weight: 600;
            cursor: pointer;
            border: 1px solid #334155;
            background-color: #334155;
            color: #f8fafc;
        }
        .page.light button.btn {
            border: 1px solid #cbd5e1;
            background-color: #e2e8f0;
            color: #0f172a;
        }
        button.btn-primary {
            background-color: #0ea5e9;
            border: 1px solid #0284c7;
            color: #ffffff;
        }
        .page.light button.btn-primary {
            background-color: #0284c7;
            border: 1px solid #0369a1;
            color: #ffffff;
        }
        .info-row {
            display: flex;
            flex-direction: row;
            justify-content: space-between;
            align-items: center;
            padding: 8px 0;
            border-bottom: 1px solid #334155;
        }
        .page.light .info-row {
            border-bottom: 1px solid #e2e8f0;
        }
        .info-label {
            font-size: 13px;
            color: #94a3b8;
        }
        .page.light .info-label {
            color: #64748b;
        }
        .info-value {
            font-size: 13px;
            font-weight: 600;
            color: #f1f5f9;
        }
        .page.light .info-value {
            color: #0f172a;
        }
        """);

    void TriggerHaptic(HapticFeedbackKind kind) =>
        _platform.GetService<IHapticsService>()?.Perform(kind);

    void ToggleTheme()
    {
        _darkTheme = !_darkTheme;
        _platform.GetService<ISystemBarsService>()?.SetStatusBarStyle(
            _darkTheme ? SystemBarStyle.LightContent : SystemBarStyle.DarkContent);
        TriggerHaptic(HapticFeedbackKind.Selection);
        Invalidate();
    }

    protected override Node Build()
    {
        Screen? primary = _platform.Screens?.Primary;
        string viewport = primary is not null
            ? FormattableString.Invariant($"{primary.Bounds.Width:F0} × {primary.Bounds.Height:F0} dp @ {primary.Scaling:F2}x")
            : "初始化中";
        string pageClass = _darkTheme ? "page" : "page light";

        return new Div
        {
            Class = pageClass,
            Children =
            {
                new Div
                {
                    Class = "shell",
                    Children =
                    {
                        new Div
                        {
                            Class = "header",
                            Children =
                            {
                                new Div
                                {
                                    Class = "header-text",
                                    Children =
                                    {
                                        new UiText("AwAUIAndroidApp") { Class = "title" },
                                        new UiText("Powered by AwAUI + .NET Android + OpenGL ES") { Class = "subtitle" },
                                    },
                                },
                                new Button(_darkTheme ? "切换浅色主题" : "切换深色主题")
                                {
                                    Class = "btn",
                                    OnClick = _ => ToggleTheme(),
                                },
                            },
                        },
                        new Div
                        {
                            Class = "grid",
                            Children =
                            {
                                new Div
                                {
                                    Class = "card",
                                    Children =
                                    {
                                        new UiText("交互计数器") { Class = "card-title" },
                                        new UiText(_count.ToString()) { Class = "counter-value" },
                                        new Div
                                        {
                                            Class = "actions",
                                            Children =
                                            {
                                                new Button("+1 增加")
                                                {
                                                    Class = "btn btn-primary",
                                                    OnClick = _ =>
                                                    {
                                                        _count++;
                                                        TriggerHaptic(HapticFeedbackKind.Light);
                                                        Invalidate();
                                                    },
                                                },
                                                new Button("-1 减少")
                                                {
                                                    Class = "btn",
                                                    OnClick = _ =>
                                                    {
                                                        _count--;
                                                        TriggerHaptic(HapticFeedbackKind.Light);
                                                        Invalidate();
                                                    },
                                                },
                                                new Button("重置")
                                                {
                                                    Class = "btn",
                                                    OnClick = _ =>
                                                    {
                                                        _count = 0;
                                                        TriggerHaptic(HapticFeedbackKind.Medium);
                                                        Invalidate();
                                                    },
                                                },
                                            },
                                        },
                                    },
                                },
                                new Div
                                {
                                    Class = "card",
                                    Children =
                                    {
                                        new UiText("Android 设备信息") { Class = "card-title" },
                                        BuildInfoRow("平台后端", _platform.Name),
                                        BuildInfoRow("渲染后端", _rendererName),
                                        BuildInfoRow("视口与密度", viewport),
                                        BuildInfoRow("当前主题", _darkTheme ? "深色 (Dark)" : "浅色 (Light)"),
                                    },
                                },
                            },
                        },
                    },
                },
            },
        };
    }

    static Div BuildInfoRow(string label, string value) =>
        new()
        {
            Class = "info-row",
            Children =
            {
                new UiText(label) { Class = "info-label" },
                new UiText(value) { Class = "info-value" },
            },
        };
}
