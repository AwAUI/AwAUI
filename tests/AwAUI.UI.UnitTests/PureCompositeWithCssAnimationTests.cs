using AwAUI.Graphics;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 纯合成快路径与 CSS 动画记录并存：元素带着 <c>animation</c> 声明时记录一直保留（含已结束、保持填充的动画），
/// 只有本帧到期、需要采样的动画或过渡才要求标准帧；结束后或延迟阶段中的记录不应挡住别处的合成覆写。
/// </summary>
public class PureCompositeWithCssAnimationTests
{
    const string Css = """
        @keyframes fade { from { opacity: 0 } to { opacity: 1 } }
        @keyframes slide { from { transform: translateX(0px) } to { transform: translateX(40px) } }
        .box { position: absolute; left: 20px; top: 20px; width: 60px; height: 40px; background-color: rgb(255, 0, 0); }
        .a { position: absolute; left: 200px; top: 20px; width: 40px; height: 40px; background-color: rgb(0, 0, 255); }
        .done { animation: fade 0.2s linear both; }
        .late { animation: fade 0.2s linear 1s backwards; }
        .loop { animation: slide 1s linear infinite; }
        .held { animation: slide 0.2s linear forwards, fade 0.2s linear forwards; }
        .tr { opacity: 1; transition: opacity 0.2s linear; }
        .tr.off { opacity: 0.5; }
        .pseudo::before { content: ''; display: block; width: 10px; height: 10px; animation: fade 0.2s linear both; }
        """;

    sealed class Scene
    {
        public readonly ManualUIClock Clock = new();
        public readonly PipelineHarness H;
        public readonly State<string> Classes;
        float _x;

        public Scene(string classes)
        {
            Classes = new State<string>(classes);
            H = new PipelineHarness(new Lambda
            {
                Render = () => new Div
                {
                    Children =
                    {
                        new Div { Id = "box", Class = "box" },
                        new Div { Id = "a", Class = Classes.Value },
                    },
                },
            }, Css, deferMount: true);
            H.Root.Clock = Clock;
            H.MountNow();
            H.Frame();
            // 首次覆写分配合成槽并录入 DisplayList
            Box.SetVisualOverride(new VisualProps { TranslateX = 1f });
            H.Frame();
        }

        public Element Box => H.El("box");
        public Element A => H.El("a");
        public float Opacity => A.ComputedStyle!.Opacity;

        /// <summary>时间前进 <paramref name="ms"/> 毫秒，移动一次合成覆写并执行一帧；返回这一帧是否走了纯合成快路径。</summary>
        public bool Step(double ms = 16)
        {
            Clock.Advance(TimeSpan.FromMilliseconds(ms));
            _x += 3f;
            Box.SetVisualOverride(new VisualProps { TranslateX = _x });
            H.Root.RunFrame();
            return H.Pipeline.LastFramePureComposite;
        }
    }

    [Fact]
    public void Finished_animation_with_forwards_fill_does_not_block_pure_composite()
    {
        var s = new Scene("a done");
        // 运行期间每帧都要采样：不是纯合成帧，取值按时间推进
        Assert.False(s.Step(100), s.H.Pipeline.LastPureCompositeRejectReason);
        Assert.Equal(0.5f, s.Opacity, 2);
        Assert.False(s.Step(50));
        Assert.Equal(0.75f, s.Opacity, 2);

        // 越过结束时刻的那一帧采样终值；之后记录还在（保持填充），但不再需要标准帧
        for (int i = 0; i < 5; i++) s.Step(50);
        Assert.Equal(1f, s.Opacity);
        Assert.Equal(1, s.H.Pipeline.AnimatedElementCount);

        var recorded = s.H.Pipeline.Frame;
        long before = s.H.Pipeline.PureCompositeFrameCount;
        for (int i = 0; i < 30; i++)
        {
            Assert.True(s.Step(), $"frame {i}: {s.H.Pipeline.LastPureCompositeRejectReason}");
            Assert.Same(recorded, s.H.Pipeline.Frame);
        }
        Assert.Equal(before + 30, s.H.Pipeline.PureCompositeFrameCount);
        Assert.Equal(1f, s.Opacity);
        Assert.Equal(new Rect(20 + s.Box.VisualOverride.TranslateX, 20, 60, 40), s.Box.GetBoundingClientRect());
    }

    [Fact]
    public void Delayed_animation_starts_on_time_under_continuous_pure_composite_frames()
    {
        var s = new Scene("a late");
        // backwards 填充：延迟阶段保持起始关键帧
        Assert.Equal(0f, s.Opacity);

        // 延迟阶段（1s）里覆写每帧都在动：全部走纯合成，动画记录不挡路
        int pure = 0;
        for (int i = 0; i < 50; i++) if (s.Step()) pure++;   // t = 0.8s
        Assert.Equal(50, pure);
        Assert.Equal(0f, s.Opacity);

        // 延迟一结束就必须回到标准帧采样，不能被连续的纯合成帧饿死
        s.Step(200);                                          // t = 1.0s：动画起点
        Assert.False(s.Step(100), "the frame inside the active phase must sample the animation"); // t = 1.1s
        Assert.Equal(0.5f, s.Opacity, 2);
        Assert.False(s.Step(50));                             // t = 1.15s
        Assert.Equal(0.75f, s.Opacity, 2);

        // 结束（无向前填充，回到基础样式 opacity 1）之后重新走纯合成
        for (int i = 0; i < 5; i++) s.Step(50);
        Assert.Equal(1f, s.Opacity);
        for (int i = 0; i < 10; i++) Assert.True(s.Step(), $"frame {i}: {s.H.Pipeline.LastPureCompositeRejectReason}");
    }

    [Fact]
    public void Running_infinite_animation_still_takes_the_standard_frame()
    {
        var s = new Scene("a loop");
        for (int i = 0; i < 20; i++)
        {
            Assert.False(s.Step(50), $"frame {i} skipped the animation sample");
            float expected = 40f * (((i + 1) * 50 % 1000) / 1000f);
            Assert.Equal(200f + expected, s.A.GetBoundingClientRect().X, 1);
        }
    }

    [Fact]
    public void Transition_blocks_only_while_it_runs()
    {
        var s = new Scene("a tr");
        for (int i = 0; i < 5; i++) Assert.True(s.Step(), s.H.Pipeline.LastPureCompositeRejectReason);

        s.Classes.Value = "a tr off";
        s.H.Root.RunFrame();
        Assert.False(s.Step(100));
        Assert.Equal(0.75f, s.Opacity, 2);

        for (int i = 0; i < 5; i++) s.Step(50);
        Assert.Equal(0.5f, s.Opacity);
        Assert.Equal(0, s.H.Pipeline.AnimatedElementCount);
        for (int i = 0; i < 10; i++) Assert.True(s.Step(), $"frame {i}: {s.H.Pipeline.LastPureCompositeRejectReason}");
    }

    [Fact]
    public void Finished_pseudo_element_animation_does_not_block_pure_composite()
    {
        var s = new Scene("a pseudo");
        Assert.False(s.Step(100));
        for (int i = 0; i < 5; i++) s.Step(50);
        Assert.Equal(1, s.H.Pipeline.AnimatedElementCount);
        for (int i = 0; i < 10; i++) Assert.True(s.Step(), $"frame {i}: {s.H.Pipeline.LastPureCompositeRejectReason}");
    }

    [Fact]
    public void Animation_started_during_pure_composite_frames_is_sampled_from_its_first_frame()
    {
        var s = new Scene("a");
        for (int i = 0; i < 5; i++) Assert.True(s.Step());

        // 类名变化本身使样式变脏：这一帧必然是标准帧，并从 0 开始采样
        s.Classes.Value = "a done";
        Assert.False(s.Step());
        Assert.Equal(0f, s.Opacity, 2);
        Assert.False(s.Step(100));
        Assert.Equal(0.5f, s.Opacity, 2);
    }

    [Fact]
    public void Override_on_an_element_holding_a_finished_animation_matches_a_full_repaint()
    {
        // 同一个元素：动画保持的终值（translateX(40px)）与合成覆写叠加
        var s = new Scene("a held");
        for (int i = 0; i < 6; i++) s.Step(50);
        s.A.SetVisualOverride(new VisualProps { TranslateY = 4f });
        s.H.Frame();

        for (int i = 1; i <= 10; i++)
        {
            s.Clock.Advance(TimeSpan.FromMilliseconds(16));
            s.A.SetVisualOverride(new VisualProps { TranslateY = 4f + i * 3f, Opacity = 0.8f });
            s.H.Root.RunFrame();
            Assert.True(s.H.Pipeline.LastFramePureComposite, $"frame {i}: {s.H.Pipeline.LastPureCompositeRejectReason}");
        }
        Assert.Equal(new Rect(240, 54, 40, 40), s.A.GetBoundingClientRect());
        Assert.Same(s.A, s.H.Pipeline.HitTest(new Point(260, 74)));

        using var composited = s.H.Render();
        s.H.Pipeline.InvalidateAll();
        s.H.Root.RunFrame();
        Assert.False(s.H.Pipeline.LastFramePureComposite);
        using var repainted = s.H.Render();
        Assert.True(composited.GetRow(74)[260 * 4 + 3] != 0);
        for (int y = 0; y < composited.Height; y++)
            Assert.True(composited.GetRow(y).SequenceEqual(repainted.GetRow(y)), $"row {y} differs between the composited frame and a full repaint");
    }
}
