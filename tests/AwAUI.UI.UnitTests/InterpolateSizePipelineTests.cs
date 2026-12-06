using AwAUI.Css;
using AwAUI.Css.Values;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 端到端关键词尺寸动画（CSS Values 5 <c>interpolate-size</c> 与 <c>calc-size()</c>）：
/// 覆盖 <c>height: 0 ↔ height: auto</c> 帧布局、中途反向中断、动画期间内容尺寸动态变化、显式 <c>calc-size()</c>、
/// <c>@keyframes</c> 动画与默认 <c>numeric-only</c> 向后兼容行为。
/// </summary>
public class InterpolateSizePipelineTests
{
    sealed class AccordionScene
    {
        public readonly ManualUIClock Clock = new();
        public readonly PipelineHarness H;
        public readonly State<bool> Open;
        public readonly State<int> ChildHeight;
        public readonly List<string> Log = new();

        public AccordionScene(string css, bool initiallyOpen = false, int childHeight = 100)
        {
            Open = new State<bool>(initiallyOpen);
            ChildHeight = new State<int>(childHeight);
            H = new PipelineHarness(new Lambda
            {
                Render = () => new Div
                {
                    Id = "root-box",
                    Class = "container",
                    Children =
                    {
                        new Div
                        {
                            Id = "panel",
                            Class = Open.Value ? "panel open" : "panel",
                            OnTransitionRun = e => Log.Add($"run:{e.PropertyName}@{e.ElapsedTime:0.###}"),
                            OnTransitionStart = e => Log.Add($"start:{e.PropertyName}@{e.ElapsedTime:0.###}"),
                            OnTransitionEnd = e => Log.Add($"end:{e.PropertyName}@{e.ElapsedTime:0.###}"),
                            OnTransitionCancel = e => Log.Add($"cancel:{e.PropertyName}@{e.ElapsedTime:0.###}"),
                            Children =
                            {
                                new Div
                                {
                                    Id = "inner",
                                    Style = $"height: {ChildHeight.Value}px;",
                                },
                            },
                        },
                        new Div
                        {
                            Id = "after",
                            Class = "after",
                        },
                    },
                },
            }, css, deferMount: true);
            H.Root.Clock = Clock;
            H.MountNow();
            H.Frame();
        }

        public Element Panel => H.El("panel");
        public Element After => H.El("after");

        public void Advance(double seconds)
        {
            Clock.Advance(TimeSpan.FromSeconds(seconds));
            H.Root.RunFrame();
        }
    }

    [Fact]
    public void Height_zero_to_auto_transition_animates_layout_smoothly_and_supports_reversal()
    {
        const string css = """
            .container { interpolate-size: allow-keywords; width: 300px; }
            .panel { height: 0px; overflow: hidden; transition: height 1s linear; }
            .panel.open { height: auto; }
            .after { height: 20px; }
            """;
        var s = new AccordionScene(css, initiallyOpen: false, childHeight: 100);
        Assert.Equal(0, s.Panel.BoundingRect.Height, 2);
        Assert.Equal(0, s.After.BoundingRect.Y, 2);

        // Open: 0px -> auto (100px) over 1s linear
        s.Open.Value = true;
        s.H.Root.RunFrame();
        Assert.Equal(0, s.Panel.BoundingRect.Height, 2);
        Assert.True(s.H.Root.NeedsFrame);

        s.Advance(0.25);
        Assert.Equal(25, s.Panel.BoundingRect.Height, 2);
        Assert.Equal(25, s.After.BoundingRect.Y, 2);

        s.Advance(0.25);
        Assert.Equal(50, s.Panel.BoundingRect.Height, 2);
        Assert.Equal(50, s.After.BoundingRect.Y, 2);

        // Mid-transition reversal at t = 0.5s: back to 0px with shortened duration 0.5s
        s.Open.Value = false;
        s.H.Root.RunFrame();
        Assert.Equal(50, s.Panel.BoundingRect.Height, 2);
        Assert.Contains("cancel:height@0.5", s.Log);

        s.Advance(0.25);
        Assert.Equal(25, s.Panel.BoundingRect.Height, 2);
        Assert.Equal(25, s.After.BoundingRect.Y, 2);

        s.Advance(0.25);
        Assert.Equal(0, s.Panel.BoundingRect.Height, 2);
        Assert.Equal(0, s.After.BoundingRect.Y, 2);
        Assert.False(s.H.Root.NeedsFrame);
        Assert.Contains("end:height@0.5", s.Log);
    }

    [Fact]
    public void Height_zero_to_auto_tracks_dynamic_content_height_changes_mid_transition()
    {
        const string css = """
            .container { interpolate-size: allow-keywords; width: 300px; }
            .panel { height: 0px; overflow: hidden; transition: height 1s linear; }
            .panel.open { height: auto; }
            .after { height: 20px; }
            """;
        var s = new AccordionScene(css, initiallyOpen: false, childHeight: 100);
        s.Open.Value = true;
        s.H.Root.RunFrame();

        s.Advance(0.5);
        Assert.Equal(50, s.Panel.BoundingRect.Height, 2);

        // Content grows to 200px mid-transition -> layout dynamically evaluates calc-size(auto, size * p)
        s.ChildHeight.Value = 200;
        s.Advance(0.1); // t = 0.6s -> 200 * 0.6 = 120px
        Assert.Equal(120, s.Panel.BoundingRect.Height, 2);

        s.Advance(0.4); // t = 1.0s -> auto (200px)
        Assert.Equal(200, s.Panel.BoundingRect.Height, 2);
    }

    [Fact]
    public void Explicit_calc_size_transitions_smoothly_even_with_numeric_only()
    {
        const string css = """
            .container { width: 300px; }
            .panel { height: 0px; overflow: hidden; transition: height 1s linear; }
            .panel.open { height: calc-size(auto, size + 20px); }
            .after { height: 20px; }
            """;
        var s = new AccordionScene(css, initiallyOpen: false, childHeight: 100);
        Assert.Equal(CssInterpolateSize.NumericOnly, s.Panel.ComputedStyle!.InterpolateSize);

        s.Open.Value = true;
        s.H.Root.RunFrame();
        s.Advance(0.5);
        // Target is auto (100) + 20 = 120 -> halfway = 60
        Assert.Equal(60, s.Panel.BoundingRect.Height, 2);
        s.Advance(0.5);
        Assert.Equal(120, s.Panel.BoundingRect.Height, 2);
    }

    [Fact]
    public void Numeric_only_without_calc_size_keeps_discrete_jump_for_backwards_compatibility()
    {
        const string css = """
            .container { width: 300px; }
            .panel { height: 0px; overflow: hidden; transition: height 1s linear; }
            .panel.open { height: auto; }
            .after { height: 20px; }
            """;
        var s = new AccordionScene(css, initiallyOpen: false, childHeight: 100);
        Assert.Equal(0, s.Panel.BoundingRect.Height, 2);

        s.Open.Value = true;
        s.H.Root.RunFrame();
        Assert.Equal(100, s.Panel.BoundingRect.Height, 2);
        Assert.False(s.H.Root.NeedsFrame);
        Assert.Empty(s.Log);
    }

    [Fact]
    public void Keyframes_height_zero_to_auto_and_static_calc_size_render_in_pipeline()
    {
        const string css = """
            @keyframes reveal { from { height: 0px; } to { height: auto; } }
            .wrap { interpolate-size: allow-keywords; width: 300px; }
            .anim { overflow: hidden; animation: reveal 1s linear forwards; }
            .static { height: calc-size(auto, size + 20px); }
            """;
        var clock = new ManualUIClock();
        var h = new PipelineHarness(new Lambda
        {
            Render = () => new Div
            {
                Class = "wrap",
                Children =
                {
                    new Div
                    {
                        Id = "anim",
                        Class = "anim",
                        Children = { new Div { Style = "height: 80px;" } },
                    },
                    new Div
                    {
                        Id = "static",
                        Class = "static",
                        Children = { new Div { Style = "height: 50px;" } },
                    },
                },
            },
        }, css, deferMount: true);
        h.Root.Clock = clock;
        h.MountNow();
        h.Frame();

        Assert.Equal(0, h.El("anim").BoundingRect.Height, 2);
        Assert.Equal(70, h.El("static").BoundingRect.Height, 2);

        clock.Advance(TimeSpan.FromSeconds(0.5));
        h.Root.RunFrame();
        Assert.Equal(40, h.El("anim").BoundingRect.Height, 2);

        clock.Advance(TimeSpan.FromSeconds(0.5));
        h.Root.RunFrame();
        Assert.Equal(80, h.El("anim").BoundingRect.Height, 2);
    }
}
