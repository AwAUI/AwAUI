using System;
using AwAUI.UI;

namespace AwAUICSharpApp;

/// <summary>
/// 纯 C# 零重建示例：计数更新通过 <see cref="Text.BindFormatted{T}"/> + <c>contain: layout size</c> 跳过组件重建与父链重排，
/// 滑块位移通过 <see cref="ElementNode.BindVisual"/> 直写合成槽位。
/// </summary>
public sealed partial class MainView : Component
{
    const string s_css = """
        .page {
            display: flex;
            align-items: center;
            justify-content: center;
            width: 100%;
            height: 100%;
            padding: 32px;
            background-color: var(--aw-bg, #f8fafc);
            color: var(--aw-text, #0f172a);
        }
        .card {
            display: flex;
            flex-direction: column;
            gap: 16px;
            width: 100%;
            max-width: 520px;
            padding: 28px;
            border-radius: 16px;
            border: 1px solid var(--aw-border, #e2e8f0);
            background-color: var(--aw-surface, #ffffff);
        }
        .title { font-size: 24px; font-weight: 700; }
        .sub { font-size: 13px; color: var(--aw-text-muted, #64748b); }
        .counter-box {
            contain: layout size;
            width: 220px;
            height: 36px;
            font-size: 26px;
            font-weight: 700;
        }
        .track {
            width: 100%;
            height: 36px;
            padding: 6px;
            border-radius: 10px;
            background-color: #eef2ff;
        }
        .puck {
            width: 48px;
            height: 24px;
            border-radius: 6px;
            background-color: #4f46e5;
            will-change: transform;
        }
        .actions { display: flex; gap: 10px; }
        .btn {
            height: 36px;
            padding: 0 16px;
            border-radius: 8px;
            color: #ffffff;
            background-color: #4f46e5;
            cursor: pointer;
        }
        """;

    readonly State<int> _count = new(0);
    readonly State<float> _offsetX = new(0f);

    protected override string GlobalStyleSheet => s_css;

    protected override Node Build()
    {
        // 细粒度直接绑定：_count 变化不会重新执行 MainView.Build()
        var counterText = Text.BindFormatted(() => _count.Value);
        counterText.Class = "counter-box";

        return new Div
        {
            Class = "page",
            Children =
            [
                new Div
                {
                    Class = "card",
                    Children =
                    [
                        new Text("AwAUICSharpApp") { Class = "title" },
                        new Text("100% Pure C# · Text.BindFormatted + BindVisual zero-rebuild") { Class = "sub" },
                        counterText,
                        new Div
                        {
                            Class = "track",
                            Children =
                            [
                                // 合成槽位绑定：只更新 VisualSlotTable，零重建、零样式计算、零布局
                                new Div
                                {
                                    Class = "puck",
                                    BindVisual = (ref VisualProps v) => v.TranslateX = _offsetX.Value,
                                },
                            ],
                        },
                        new Div
                        {
                            Class = "actions",
                            Children =
                            [
                                new Button { Class = "btn", OnClick = OnStep, Children = [new Text("Increment & Slide")] },
                                new Button { Class = "btn", OnClick = OnReset, Children = [new Text("Reset")] },
                            ],
                        },
                    ],
                },
            ],
        };
    }

    void OnStep(PointerEvent _)
    {
        int next = _count.Peek() + 1;
        Reactive.Batch(() =>
        {
            _count.Value = next;
            _offsetX.Value = (next % 7) * 44f;
        });
    }

    void OnReset(PointerEvent _)
    {
        Reactive.Batch(() =>
        {
            _count.Value = 0;
            _offsetX.Value = 0f;
        });
    }
}
