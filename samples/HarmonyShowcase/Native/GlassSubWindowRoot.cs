using System;
using AwAUI.Graphics;
using AwAUI.HarmonyOS;
using AwAUI.Platform;
using AwAUI.UI;
using UIButton = AwAUI.UI.Button;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Samples.HarmonyShowcase;

internal sealed partial class GlassSubWindowRoot : Component
{
    readonly Action _onClose;
    OhosWindow? _window;
    UIHost? _host;
    int _mode;
    int _clicks;

    public GlassSubWindowRoot(int initialMode, Action onClose)
    {
        _mode = Math.Clamp(initialMode, 1, 5);
        _onClose = onClose;
    }

    public void AttachWindow(OhosWindow window, UIHost host)
    {
        _window = window;
        _host = host;
    }

    public void ApplyMode(int mode)
    {
        _mode = Math.Clamp(mode, 1, 5);
        if (_window is not null)
        {
            // Map UI mode 1..5 to ArkTS SubWindow backdrop mode 1..5 via enum int value
            var backdrop = _mode switch
            {
                1 => OhosWindowBackdrop.WindowEffect,
                2 => OhosWindowBackdrop.ThinGlass,
                3 => OhosWindowBackdrop.RegularGlass,
                4 => OhosWindowBackdrop.ThickGlass,
                _ => OhosWindowBackdrop.UltraThickGlass,
            };
            _window.SetWindowBackdrop(backdrop);
            _window.SetCornerRadius(_mode == 5 ? 0 : 24);
            _window.SetShadowRadius(_mode == 5 ? 0 : 36);
        }
        if (_host is not null)
        {
            _host.ClearColor = Color.Transparent;
        }
        Invalidate();
    }

    protected override Node Build()
    {
        var chrome = _window?.GetFeature<IWindowChrome>();
        bool isPure = _mode == 5;

        var shell = new Div
        {
            Class = isPure ? "sub-shell sub-pure" : "sub-shell sub-glass",
        };

        // Draggable macOS-style titlebar rendered 100% by C# AwAUI
        var header = new Div { Class = isPure ? "sub-header sub-header-pill" : "sub-header" };
        var lights = new Div { Class = "sub-lights" };
        lights.Children.Add(new UIButton("")
        {
            Class = "sub-dot sub-red",
            OnClick = _ => _onClose(),
        });
        lights.Children.Add(new Div { Class = "sub-dot sub-yellow" });
        lights.Children.Add(new Div { Class = "sub-dot sub-green" });
        header.Children.Add(lights);

        var dragArea = new Div
        {
            Class = "sub-drag",
            OnPointerDown = _ => chrome?.BeginDragMove(),
        };
        dragArea.Children.Add(new UIText($"AwAUI C# 多窗口 · WindowId={_window?.WindowId ?? 1} (按住拖动)") { Class = "sub-title" });
        header.Children.Add(dragArea);
        shell.Children.Add(header);

        // Middle area: 100% pure transparent Alpha=0 in Mode 5, or crisp text over frosted glass in Modes 1..4
        var body = new Div { Class = isPure ? "sub-body sub-body-center" : "sub-body" };
        if (isPure)
        {
            body.Children.Add(new UIText($"100% C# AwAUI 纯透明 Alpha=0 · 无阴影 (点击 {_clicks} 次)") { Class = "sub-pure-badge" });
        }
        else
        {
            string modeLabel = _mode switch
            {
                1 => "PC 窗口材质 (WINDOW_EFFECT)",
                2 => "苹果薄玻璃 (BACKGROUND_THIN)",
                3 => "苹果深磨砂 (backgroundEffect 48px)",
                _ => "鸿蒙 7.0 液态玻璃 (API 26 ImmersiveMaterial)",
            };
            body.Children.Add(new UIText(modeLabel) { Class = "sub-heading" });
            body.Children.Add(new UIText($"由 C# NativeAOT + GLES3 独立渲染于 SubWindow (XComponent TEXTURE)，已响应子窗点击 {_clicks} 次。") { Class = "sub-desc" });
        }
        shell.Children.Add(body);

        // Bottom interactive controls rendered by C# AwAUI
        var footer = new Div { Class = "sub-footer" };
        footer.Children.Add(new UIButton($"C# 计数 +1 ({_clicks})")
        {
            Class = "sub-btn sub-accent",
            OnClick = _ => { _clicks++; Invalidate(); },
        });
        footer.Children.Add(new UIButton(_mode == 2 ? "✓ 薄玻璃" : "薄玻璃")
        {
            Class = _mode == 2 ? "sub-btn sub-active" : "sub-btn",
            OnClick = _ => ApplyMode(2),
        });
        footer.Children.Add(new UIButton(_mode == 3 ? "✓ 磨砂48" : "磨砂48")
        {
            Class = _mode == 3 ? "sub-btn sub-active" : "sub-btn",
            OnClick = _ => ApplyMode(3),
        });
        footer.Children.Add(new UIButton(_mode == 4 ? "✓ 液态26" : "液态26")
        {
            Class = _mode == 4 ? "sub-btn sub-active" : "sub-btn",
            OnClick = _ => ApplyMode(4),
        });
        footer.Children.Add(new UIButton(_mode == 5 ? "✓ 纯透明" : "纯透明")
        {
            Class = _mode == 5 ? "sub-btn sub-active" : "sub-btn",
            OnClick = _ => ApplyMode(5),
        });
        shell.Children.Add(footer);

        return shell;
    }

    public const string StyleSheetText = """
        :root {
            background-color: transparent;
        }
        .sub-shell {
            width: 100%;
            height: 100%;
            display: flex;
            flex-direction: column;
            font-family: "HarmonyOS Sans", "HarmonyOS Sans SC", sans-serif;
            background-color: transparent;
            box-sizing: border-box;
        }
        .sub-glass {
            border-radius: 24px;
            border: 1px solid rgba(255, 255, 255, 0.42);
            background-color: rgba(15, 23, 42, 0.14);
        }
        .sub-pure {
            border-radius: 20px;
            border: 1px dashed rgba(56, 189, 248, 0.72);
            background-color: transparent;
        }
        .sub-header {
            display: flex;
            flex-direction: row;
            align-items: center;
            padding: 12px 14px 8px 14px;
            gap: 10px;
        }
        .sub-header-pill {
            background-color: rgba(15, 23, 42, 0.82);
            border-radius: 18px;
            border: 1px solid rgba(255, 255, 255, 0.25);
        }
        .sub-lights {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 7px;
        }
        .sub-dot {
            width: 12px;
            height: 12px;
            border-radius: 6px;
            border: none;
            padding: 0;
        }
        .sub-red { background-color: #ff5f57; }
        .sub-yellow { background-color: #febc2e; }
        .sub-green { background-color: #28c840; }
        .sub-drag {
            flex: 1;
            display: flex;
            flex-direction: row;
            align-items: center;
        }
        .sub-title {
            font-size: 12px;
            font-weight: 700;
            color: #ffffff;
        }
        .sub-body {
            flex: 1;
            display: flex;
            flex-direction: column;
            justify-content: center;
            padding: 6px 16px;
            gap: 6px;
            background-color: transparent;
        }
        .sub-body-center {
            align-items: center;
        }
        .sub-heading {
            font-size: 15px;
            font-weight: 700;
            color: #ffffff;
        }
        .sub-desc {
            font-size: 12px;
            color: rgba(241, 245, 249, 0.92);
        }
        .sub-pure-badge {
            font-size: 12px;
            font-weight: 700;
            color: #ffffff;
            background-color: rgba(15, 23, 42, 0.72);
            padding: 6px 14px;
            border-radius: 16px;
        }
        .sub-footer {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 6px;
            padding: 8px 14px 14px 14px;
        }
        .sub-btn {
            padding: 6px 10px;
            border-radius: 14px;
            border: 1px solid rgba(255, 255, 255, 0.22);
            background-color: rgba(15, 23, 42, 0.62);
            color: #f8fafc;
            font-size: 11px;
            font-weight: 600;
        }
        .sub-accent {
            background-color: rgba(14, 165, 233, 0.85);
            border: 1px solid rgba(125, 211, 252, 0.65);
            color: #ffffff;
        }
        .sub-active {
            background-color: rgba(2, 132, 199, 0.90);
            border: 1px solid rgba(56, 189, 248, 0.85);
            color: #ffffff;
        }
        """;
}
