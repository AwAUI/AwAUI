using AwAUI.Css;
using AwAUI.Css.Values;
using AwAUI.Graphics;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// CSS 过渡与 <c>@keyframes</c> 动画在帧管线中的接入：<see cref="ManualUIClock"/> 驱动的确定性取值与像素、帧请求、
/// 事件派发与顺序、失效范围（只重绘 / 重新布局）、没有时钟时的瞬时语义、移除与 display:none。
/// </summary>
public class AnimationPipelineTests
{
    const string Css = """
        .box { width: 100px; height: 50px; background-color: rgb(255, 0, 0); opacity: 1; transition: opacity 1s linear; }
        .box.off { opacity: 0; }
        @keyframes grow { from { width: 0px } to { width: 100px } }
        @keyframes fade { from { opacity: 0 } to { opacity: 1 } }
        .grow { height: 20px; background-color: rgb(0, 0, 255); animation: grow 1s linear; }
        .fade { width: 40px; height: 40px; background-color: rgb(0, 0, 0); animation: fade 1s linear 0.5s backwards; }
        .gone { display: none; }
        """;

    sealed class Scene
    {
        public readonly ManualUIClock Clock = new();
        public readonly PipelineHarness H;
        public readonly State<string> Classes;
        public readonly List<string> Log = new();

        public Scene(string classes, string css = Css, bool clock = true, string? parentClass = null)
        {
            Classes = new State<string>(classes);
            H = new PipelineHarness(new Lambda
            {
                Render = () => new Div
                {
                    Id = "parent",
                    Class = parentClass ?? "",
                    OnAnimationStart = e => Log.Add("parent:" + e.Type),
                    Children =
                    {
                        new Div
                        {
                            Id = "t",
                            Class = Classes.Value,
                            OnTransitionRun = e => Log.Add($"{e.Type}:{e.PropertyName}@{e.ElapsedTime:0.###}"),
                            OnTransitionStart = e => Log.Add($"{e.Type}:{e.PropertyName}@{e.ElapsedTime:0.###}"),
                            OnTransitionEnd = e => Log.Add($"{e.Type}:{e.PropertyName}@{e.ElapsedTime:0.###}"),
                            OnTransitionCancel = e => Log.Add($"{e.Type}:{e.PropertyName}@{e.ElapsedTime:0.###}"),
                            OnAnimationStart = e => Log.Add($"{e.Type}:{e.AnimationName}@{e.ElapsedTime:0.###}"),
                            OnAnimationIteration = e => Log.Add($"{e.Type}:{e.AnimationName}@{e.ElapsedTime:0.###}"),
                            OnAnimationEnd = e => Log.Add($"{e.Type}:{e.AnimationName}@{e.ElapsedTime:0.###}"),
                            OnAnimationCancel = e => Log.Add($"{e.Type}:{e.AnimationName}@{e.ElapsedTime:0.###}"),
                        },
                    },
                },
            }, css, deferMount: true);
            if (clock) H.Root.Clock = Clock;
            H.MountNow();
            H.Frame();
        }

        public Element T => H.El("t");

        public ComputedStyle Style => T.ComputedStyle!;

        public void Advance(double seconds)
        {
            Clock.Advance(TimeSpan.FromSeconds(seconds));
            H.Root.RunFrame();
        }
    }

    [Fact]
    public void Transition_values_and_pixels_at_fixed_times()
    {
        var s = new Scene("box");
        Assert.False(s.H.Root.NeedsFrame);
        s.Classes.Value = "box off";
        s.H.Root.RunFrame();
        Assert.Equal(1f, s.Style.Opacity);
        Assert.True(s.H.Root.NeedsFrame);
        s.Advance(0.25);
        Assert.Equal(0.75f, s.Style.Opacity, 4);
        s.Advance(0.25);
        Assert.Equal(0.5f, s.Style.Opacity, 4);
        using (var bmp = s.H.Render())
        {
            // 红色 50% 不透明度叠在白色上
            ColorAssert.Near(new Color(1, 0.5f, 0.5f), bmp.GetPixel(10, 10), 0.01f);
        }
        s.Advance(0.5);
        Assert.Equal(0f, s.Style.Opacity);
        Assert.False(s.H.Root.NeedsFrame);
        Assert.Equal(0, s.H.Pipeline.AnimatedElementCount);
        Assert.Equal(new[] { "transitionrun:opacity@0", "transitionstart:opacity@0", "transitionend:opacity@1" }, s.Log);
    }

    [Fact]
    public void Opacity_animation_repaints_without_relayout()
    {
        var s = new Scene("box");
        s.Classes.Value = "box off";
        s.H.Root.RunFrame();
        s.Advance(0.1); // 不透明度第一次低于 1，建立层叠上下文。
        Assert.Contains(s.T, s.H.Pipeline.LastRecordedElements);
        s.Advance(0.1);
        Assert.True(s.H.Pipeline.LastTimings.Repainted);
        Assert.False(s.H.Pipeline.LastTimings.LayoutRan);
        Assert.Equal(0, s.H.Pipeline.LastTimings.StyledElements); // 只推进时间：不重新级联
        Assert.DoesNotContain(s.T, s.H.Pipeline.LastRecordedElements); // 只重新合成，复用内容列表。
    }

    [Fact]
    public void Width_animation_relayouts_each_frame()
    {
        var s = new Scene("grow");
        Assert.Equal(0, s.T.BoundingRect.Width);
        s.Advance(0.5);
        Assert.True(s.H.Pipeline.LastTimings.LayoutRan);
        Assert.Equal(50, s.T.BoundingRect.Width, 3);
        s.Advance(0.5);
        Assert.Equal("animationstart:grow@0 animationend:grow@1", string.Join(" ", s.Log.Where(l => !l.StartsWith("parent"))));
        // 动画事件冒泡
        Assert.Contains("parent:animationstart", s.Log);
    }

    [Fact]
    public void Delay_phase_uses_a_clock_timer_instead_of_frames()
    {
        var s = new Scene("fade");
        // backwards 填充：延迟期间显示第一帧
        Assert.Equal(0f, s.Style.Opacity);
        Assert.False(s.H.Root.NeedsFrame);
        Assert.Equal(1, s.Clock.PendingCount);
        Assert.Equal(TimeSpan.FromSeconds(0.5), s.Clock.NextDue);
        int requests = s.H.FrameRequests;
        s.Clock.Advance(TimeSpan.FromSeconds(0.5));
        Assert.True(s.H.FrameRequests > requests); // 定时器唤醒请求了一帧
        s.H.Root.RunFrame();
        Assert.Contains("animationstart:fade@0", s.Log);
        s.Advance(0.5);
        Assert.Equal(0.5f, s.Style.Opacity, 4);
    }

    [Fact]
    public void Reversal_cancels_and_shortens()
    {
        var s = new Scene("box");
        s.Classes.Value = "box off";
        s.H.Root.RunFrame();
        s.Advance(0.25);
        s.Classes.Value = "box";
        s.H.Root.RunFrame();
        s.Advance(0.125);
        Assert.Equal(0.875f, s.Style.Opacity, 4);
        s.Advance(0.125);
        Assert.Equal(1f, s.Style.Opacity);
        Assert.Equal(new[]
        {
            "transitionrun:opacity@0", "transitionstart:opacity@0", "transitioncancel:opacity@0.25",
            "transitionrun:opacity@0", "transitionstart:opacity@0", "transitionend:opacity@0.25",
        }, s.Log);
    }

    [Fact]
    public void Ancestor_display_none_cancels_running_animations()
    {
        var s = new Scene("grow");
        s.Advance(0.25);
        s.H.El("parent").SetStyleOverride("display", "none");
        s.H.Root.RunFrame();
        // 子元素在祖先隐藏的同一帧取消，不需要额外的时钟帧。
        Assert.Contains("animationcancel:grow@0.25", s.Log);
        Assert.Equal(0, s.H.Pipeline.AnimatedElementCount);
        Assert.False(s.H.Root.NeedsFrame);
        s.H.El("parent").SetStyleOverride("display", null);
        s.H.Root.RunFrame();
        Assert.Equal(0, s.T.BoundingRect.Width);
        Assert.Equal(2, s.Log.Count(e => e == "animationstart:grow@0"));
    }

    [Fact]
    public void Toggling_ancestor_display_only_restyles_animated_descendants()
    {
        const string css = """
            @keyframes wide { from { width: 0px } to { width: 100px } }
            .page { display: flex; flex-direction: column; width: 200px; }
            .anim { height: 10px; animation: wide 1s linear infinite; }
            .pseudo { height: 10px; }
            .pseudo::before { content: ''; display: block; height: 5px; animation: wide 1s linear infinite; }
            .plain { height: 1px; transition: opacity 1s linear; }
            """;
        var clock = new ManualUIClock();
        var h = new PipelineHarness(new Lambda
        {
            Render = () => new Div
            {
                Id = "page", Class = "page",
                Children =
                {
                    new Div { Children = { new Div { Id = "deep", Children = { new Div { Id = "anim", Class = "anim" }, new Div { Id = "pseudo", Class = "pseudo" } } } } },
                    new Div { Children = [.. Enumerable.Range(0, 200).Select(static _ => (Node)new Div { Class = "plain" })] },
                    new Div { Style = "display:none", Children = { new Div { Id = "nested", Class = "anim" } } },
                },
            },
        }, css, deferMount: true);
        h.Root.Clock = clock;
        h.MountNow();
        h.Frame();
        clock.Advance(TimeSpan.FromSeconds(0.25));
        h.Root.RunFrame();
        Assert.Equal(2, h.Pipeline.AnimatedElementCount);
        Assert.Equal(25, h.El("anim").BoundingRect.Width, 3);

        for (int round = 0; round < 2; round++)
        {
            h.El("page").SetStyleOverride("display", "none");
            h.Root.RunFrame();
            Assert.Equal(0, h.Pipeline.AnimatedElementCount);
            Assert.InRange(h.Pipeline.LastTimings.StyledElements, 1, 12);
            Assert.False(h.Root.NeedsFrame);

            h.El("page").SetStyleOverride("display", null);
            h.Root.RunFrame();
            Assert.InRange(h.Pipeline.LastTimings.StyledElements, 1, 12);
            Assert.Equal(2, h.Pipeline.AnimatedElementCount); // 嵌套隐藏的动画不启动
            Assert.Equal(0, h.El("anim").BoundingRect.Width);
            clock.Advance(TimeSpan.FromSeconds(0.5));
            h.Root.RunFrame();
            Assert.Equal(50, h.El("anim").BoundingRect.Width, 3);
            Assert.Equal(50, h.Pipeline.GetGenerated(h.El("pseudo")).Before!.BoundingRect.Width, 3);
        }
    }

    [Fact]
    public void Style_changes_inside_a_hidden_subtree_apply_when_it_is_shown()
    {
        var s = new Scene("box");
        s.H.El("parent").SetStyleOverride("display", "none");
        s.H.Root.RunFrame();
        s.Classes.Value = "grow";
        s.H.Root.RunFrame();
        Assert.Equal(0, s.H.Pipeline.AnimatedElementCount);
        s.H.El("parent").SetStyleOverride("display", null);
        s.H.Root.RunFrame();
        Assert.Equal(1, s.H.Pipeline.AnimatedElementCount);
        s.Advance(0.5);
        Assert.Equal(50, s.T.BoundingRect.Width, 3);
    }

    [Fact]
    public void Removed_elements_drop_their_animations()
    {
        var s = new Scene("grow");
        s.Advance(0.25);
        Assert.Equal(1, s.H.Pipeline.AnimatedElementCount);
        s.Classes.Value = "grow gone";
        s.H.Root.RunFrame();
        Assert.Equal(0, s.H.Pipeline.AnimatedElementCount);
        Assert.Contains("animationcancel:grow@0.25", s.Log);
    }

    [Fact]
    public void Without_a_clock_finite_animations_finish_in_the_same_frame()
    {
        var s = new Scene("grow", clock: false);
        Assert.Equal(new[] { "animationstart:grow@0", "parent:animationstart", "animationend:grow@1" }, s.Log);
        Assert.Equal(400, s.T.BoundingRect.Width, 3); // 结束且不填充：基础值（auto，撑满视口）
        Assert.False(s.H.Root.NeedsFrame);

        var t = new Scene("box", clock: false);
        t.Classes.Value = "box off";
        t.H.Frame();
        Assert.Equal(0f, t.Style.Opacity); // 过渡不运行
        Assert.Empty(t.Log);
    }

    [Fact]
    public void Exit_animation_then_unmount_on_animation_end()
    {
        // Presence 的用法：data-state=closed 时播放退出动画，animationend 后才卸载
        const string css = """
            @keyframes out { from { opacity: 1 } to { opacity: 0 } }
            .panel { width: 50px; height: 50px; background-color: rgb(0, 128, 0); }
            .panel[data-state=closed] { animation: out 0.2s linear forwards; }
            """;
        var clock = new ManualUIClock();
        var open = new State<bool>(true);
        var mounted = new State<bool>(true);
        var log = new List<string>();
        var h = new PipelineHarness(new Lambda
        {
            Render = () => mounted.Value
                ? new Div
                {
                    Id = "p",
                    Class = "panel",
                    Attributes = { ["data-state"] = open.Value ? "open" : "closed" },
                    OnAnimationEnd = e =>
                    {
                        log.Add("end:" + e.AnimationName);
                        mounted.Value = false;
                    },
                }
                : new Fragment(),
        }, css, deferMount: true);
        h.Root.Clock = clock;
        h.MountNow();
        h.Frame();
        open.Value = false;
        h.Root.RunFrame();
        Assert.Equal(1f, h.El("p").ComputedStyle!.Opacity);
        clock.Advance(TimeSpan.FromSeconds(0.1));
        h.Root.RunFrame();
        Assert.Equal(0.5f, h.El("p").ComputedStyle!.Opacity, 4);
        clock.Advance(TimeSpan.FromSeconds(0.1));
        h.Root.RunFrame();
        Assert.Equal(new[] { "end:out" }, log);
        h.Root.RunFrame();
        Assert.Throws<InvalidOperationException>(() => h.El("p"));
        Assert.Equal(0, h.Pipeline.AnimatedElementCount);
    }

    [Fact]
    public void Starting_style_transition_on_mount()
    {
        const string css = """
            .pop { width: 30px; height: 30px; background-color: rgb(0, 0, 0); opacity: 1; transition: opacity 1s linear; }
            @starting-style { .pop { opacity: 0; } }
            """;
        var s = new Scene("pop", css);
        Assert.Equal(0f, s.Style.Opacity);
        s.Advance(0.5);
        Assert.Equal(0.5f, s.Style.Opacity, 4);
    }

    [Fact]
    public void Inherited_property_animation_reaches_text_children()
    {
        const string css = """
            @keyframes c { from { color: rgb(0, 0, 0) } to { color: rgb(0, 0, 255) } }
            .ink { animation: c 1s linear; }
            """;
        var clock = new ManualUIClock();
        var h = new PipelineHarness(new Lambda { Render = () => new Div { Id = "d", Class = "ink", Children = { new Text("hello") { Id = "txt" } } } }, css, deferMount: true);
        h.Root.Clock = clock;
        h.MountNow();
        h.Frame();
        clock.Advance(TimeSpan.FromSeconds(1.0 / 3));
        h.Root.RunFrame();
        var parent = h.El("d").ComputedStyle!.Color.Value;
        var child = h.El("txt").ComputedStyle!.Color.Value;
        Assert.Equal(parent, child);
        Assert.True(parent.B > 0.1f && parent.B < 0.9f);
    }

    [Fact]
    public void Reduced_motion_media_query_switches_animations_off()
    {
        const string css = """
            @keyframes grow { from { width: 0px } to { width: 100px } }
            .g { height: 10px; width: 100px; animation: grow 1s linear; }
            @media (prefers-reduced-motion: reduce) { .g { animation: none; } }
            """;
        var s = new Scene("g", css);
        Assert.Equal(1, s.H.Pipeline.AnimatedElementCount);
        var media = s.H.Pipeline.StyleEngine.Environment.Media;
        media.PrefersReducedMotion = true;
        s.H.Pipeline.StyleEngine.EnvironmentChanged();
        s.H.Pipeline.InvalidateAll();
        s.H.Root.RunFrame();
        Assert.Equal(0, s.H.Pipeline.AnimatedElementCount);
        Assert.Equal(100, s.T.BoundingRect.Width, 3);
        Assert.Contains("animationcancel:grow@0", s.Log);
    }

    [Fact]
    public void Prefers_dark_color_scheme_recomputes_styles_only_on_change()
    {
        const string css = """
            .card { width: 10px; height: 10px; background-color: rgb(255, 255, 255); }
            @media (prefers-color-scheme: dark) { .card { background-color: rgb(0, 0, 0); } }
            """;
        var s = new Scene("card", css);
        Assert.Equal(new Color(1, 1, 1), s.Style.ResolveColor(s.Style.BackgroundColor));

        Assert.True(s.H.Pipeline.SetPrefersDark(true));
        s.H.Root.RunFrame();
        Assert.Equal(new Color(0, 0, 0), s.Style.ResolveColor(s.Style.BackgroundColor));
        // 相同外观不重算样式（宿主忽略重复通知）
        Assert.False(s.H.Pipeline.SetPrefersDark(true));
        Assert.False(s.H.Root.NeedsFrame);

        Assert.True(s.H.Pipeline.SetPrefersDark(false));
        s.H.Root.RunFrame();
        Assert.Equal(new Color(1, 1, 1), s.Style.ResolveColor(s.Style.BackgroundColor));
    }

    [Fact]
    public void Prefers_dark_recomputes_light_dark_without_media_queries()
    {
        // 没有 @media (prefers-color-scheme)：媒体查询结果不变，但 light-dark() 依赖环境偏好，必须重算
        const string css = ".card { width: 10px; height: 10px; background-color: light-dark(rgb(255, 255, 255), rgb(0, 0, 0)); }";
        var s = new Scene("card", css);
        Assert.Equal(new Color(1, 1, 1), s.Style.ResolveColor(s.Style.BackgroundColor));
        Assert.True(s.H.Pipeline.SetPrefersDark(true));
        Assert.True(s.H.Root.NeedsFrame);
        s.H.Root.RunFrame();
        Assert.Equal(new Color(0, 0, 0), s.Style.ResolveColor(s.Style.BackgroundColor));
        Assert.True(s.H.Pipeline.SetPrefersDark(false));
        s.H.Root.RunFrame();
        Assert.Equal(new Color(1, 1, 1), s.Style.ResolveColor(s.Style.BackgroundColor));
    }

    [Fact]
    public void Animation_values_are_reflected_in_computed_style_text()
    {
        var s = new Scene("grow");
        s.Advance(0.3);
        Assert.Equal("30px", s.Style.GetPropertyValueText("width"));
        Assert.NotNull(s.H.Pipeline.GetAnimationState(s.T));
    }

    [Fact]
    public void Pseudo_element_transition_ticks_and_reports_originating_element()
    {
        const string css = """
            .host { display: flex; width: 100px; height: 20px; }
            .host::before { content: ''; width: 10px; height: 10px; opacity: 1; transition: opacity 0.5s linear; }
            .host.dim::before { opacity: 0; }
            """;
        var clock = new ManualUIClock();
        var cls = new State<string>("host");
        var log = new List<string>();
        var h = new PipelineHarness(new Lambda
        {
            Render = () => new Div
            {
                Id = "host", Class = cls.Value,
                OnTransitionRun = e => log.Add($"{e.Type}:{e.PropertyName}:{e.PseudoElement}@{e.ElapsedTime:0.###}"),
                OnTransitionEnd = e => log.Add($"{e.Type}:{e.PropertyName}:{e.PseudoElement}@{e.ElapsedTime:0.###}"),
            },
        }, css, deferMount: true);
        h.Root.Clock = clock;
        h.MountNow();
        h.Frame();
        var before = h.Pipeline.GetGenerated(h.El("host")).Before;
        Assert.NotNull(before);
        Assert.Equal(1f, before!.ComputedStyle!.Opacity);

        cls.Value = "host dim";
        h.Root.RunFrame();
        Assert.Equal(1f, h.Pipeline.GetGenerated(h.El("host")).Before!.ComputedStyle!.Opacity);
        clock.Advance(TimeSpan.FromSeconds(0.25));
        h.Root.RunFrame();
        Assert.Equal(0.5f, h.Pipeline.GetGenerated(h.El("host")).Before!.ComputedStyle!.Opacity, 4);
        Assert.Same(before, h.Pipeline.GetGenerated(h.El("host")).Before);
        clock.Advance(TimeSpan.FromSeconds(0.25));
        h.Root.RunFrame();
        Assert.Equal(0f, h.Pipeline.GetGenerated(h.El("host")).Before!.ComputedStyle!.Opacity);
        Assert.Equal(0, h.Pipeline.AnimatedElementCount);
        Assert.Equal(new[] { "transitionrun:opacity:::before@0", "transitionend:opacity:::before@0.5" }, log);
    }


    [Fact]
    public void Pseudo_element_transition_survives_originating_element_restyle()
    {
        const string css = """
            .host { display: flex; width: 100px; height: 20px; }
            .host::before { content: ''; width: 10px; height: 10px; opacity: 1; transition: opacity 0.5s linear; }
            .host.dim::before { opacity: 0; }
            .host.pad { padding-left: 1px; }
            """;
        var clock = new ManualUIClock();
        var cls = new State<string>("host");
        var h = new PipelineHarness(new Lambda
        {
            Render = () => new Div { Id = "host", Class = cls.Value },
        }, css, deferMount: true);
        h.Root.Clock = clock;
        h.MountNow();
        h.Frame();
        cls.Value = "host dim";
        h.Root.RunFrame();
        clock.Advance(TimeSpan.FromSeconds(0.25));
        h.Root.RunFrame();
        Assert.Equal(0.5f, h.Pipeline.GetGenerated(h.El("host")).Before!.ComputedStyle!.Opacity, 4);

        // 原始元素的无关重算不应让伪元素脱离动画管线：伪元素不在子树里，不能靠自身 Style 脏标记重采样。
        cls.Value = "host dim pad";
        h.Root.RunFrame();
        clock.Advance(TimeSpan.FromSeconds(0.1));
        h.Root.RunFrame();
        Assert.Equal(0.3f, h.Pipeline.GetGenerated(h.El("host")).Before!.ComputedStyle!.Opacity, 4);
    }

    [Fact]
    public void Pseudo_element_keyframes_animation_advances_layout_and_finishes()
    {
        const string css = """
            @keyframes wide { from { width: 0px } to { width: 20px } }
            .host { display: flex; width: 100px; height: 20px; }
            .host.anim::before { content: ''; height: 10px; background-color: rgb(0, 0, 255); animation: wide 1s linear; }
            """;
        var clock = new ManualUIClock();
        var cls = new State<string>("host");
        var log = new List<string>();
        var h = new PipelineHarness(new Lambda
        {
            Render = () => new Div
            {
                Id = "host", Class = cls.Value,
                OnAnimationStart = e => log.Add($"{e.Type}:{e.AnimationName}:{e.PseudoElement}@{e.ElapsedTime:0.###}"),
                OnAnimationEnd = e => log.Add($"{e.Type}:{e.AnimationName}:{e.PseudoElement}@{e.ElapsedTime:0.###}"),
            },
        }, css, deferMount: true);
        h.Root.Clock = clock;
        h.MountNow();
        h.Frame();
        Assert.Null(h.Pipeline.GetGenerated(h.El("host")).Before);

        cls.Value = "host anim";
        h.Root.RunFrame();
        var before = h.Pipeline.GetGenerated(h.El("host")).Before;
        Assert.NotNull(before);
        Assert.Equal(0, before!.BoundingRect.Width);
        clock.Advance(TimeSpan.FromSeconds(0.5));
        h.Root.RunFrame();
        Assert.Equal(10, h.Pipeline.GetGenerated(h.El("host")).Before!.BoundingRect.Width, 3);
        using (var bmp = h.Render()) Assert.Equal(new Color(0, 0, 1), bmp.GetPixel(5, 5));
        clock.Advance(TimeSpan.FromSeconds(0.5));
        h.Root.RunFrame();
        // 与普通元素一致：有限动画结束后保留静止状态（不再请求帧，也不再有活动效果）。
        Assert.False(h.Root.NeedsFrame);
        Assert.Equal(new[] { "animationstart:wide:::before@0", "animationend:wide:::before@1" }, log);
    }
}
