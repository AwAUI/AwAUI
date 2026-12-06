using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Text.Testing;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 新布局（行内格式化 + 表格布局）默认化回归用例：覆盖默认开关与环境变量回退、子树释放、选区排除、
/// 空行内块容器零额外分配、块容器单调剔除以及非表格纯色叶子透明度折叠快路径。
/// </summary>
public class NewLayoutKnownIssuesTests
{
    /// <summary>
    /// 移除的子树被管线保留：<c>SyncInlineFlow</c> 每次同步用的片段状态（<c>_segRanges</c> 列表与 <c>_segKeyFirst</c>）在同步结束后不清空，
    /// 继续引用最后一个片段中的元素，直到下一次某个行内上下文同步覆盖它们。被移除的子树（连同 RenderBox、段落与布局节点）因此不能回收。
    /// 关闭模式下的同一场景是 <c>M1ReviewTests.Removed_subtrees_release_layout_nodes_hit_entries_and_hover</c>（开启模式下它也失败）。
    /// </summary>
    [Fact]
    public void Removed_inline_content_is_not_retained_by_the_pipeline()
    {
        var show = new State<bool>(true);
        var h = new PipelineHarness(new Lambda
        {
            Render = () => new Div
            {
                Id = "host", Style = "height: 100px",
                Children = show.Value ? [new Div { Id = "child", Style = "height: 50px", Children = ["abc"] }] : [],
            },
        }, inlineFormatting: true, tableLayout: false);
        var weak = Probe(h);
        show.Value = false;
        h.Frame();
        for (int i = 0; i < 3 && weak.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Assert.False(weak.IsAlive, "removed element is still reachable");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static WeakReference Probe(PipelineHarness h) => new(h.El("child"));

    /// <summary>
    /// （已修复，保留为回归用例）<c>user-select: none</c> 的行内元素的文字曾被全选与复制：关闭模式下 <c>span</c> 是独立段落、按自己的 user-select 排除；
    /// 开启后它的文字并入容器的匿名段落（段落样式取容器，user-select 为 auto）。现在选中文本与选区高亮按元素区间表排除实际值不是 text / all 的区间
    /// （RenderPipeline.UserSelect.cs）。关闭模式下的同一场景是 <c>TextSelectionTests.User_select_none_is_not_selected_or_copied</c>。
    /// </summary>
    [Fact]
    public void User_select_none_inline_element_is_not_selected_with_inline_formatting()
    {
        var h = new PipelineHarness(new Div
        {
            Children = [new Span("ignore") { Id = "none" }, new Text("keep") { Id = "keep" }],
        }, "#none { user-select: none; }", inlineFormatting: true, tableLayout: false);
        h.Frame();
        var keep = h.El("keep").BoundingRect;
        var start = new Point(keep.X + 0.25f, keep.Y + keep.Height / 2);
        var end = new Point(keep.X + 4 * 14 + 0.25f, keep.Y + keep.Height / 2);
        h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1, start, PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.Zero));
        h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Move, PointerType.Mouse, 1, end, PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.Zero));
        h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1, end, PointerButtons.None, PointerButtons.Left, KeyModifiers.None, TimeSpan.Zero));
        Assert.Equal("keep", h.Root.Selection.SelectedText);
        h.Root.Input.DispatchKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.KeyA, Shortcuts.PrimaryModifier, false, 0, TimeSpan.Zero, "a"));
        Assert.Equal("keep", h.Root.Selection.SelectedText);
    }

    /// <summary>
    /// 布局类样式变化（这里由媒体查询在视口宽度切换时触发）重新同步块容器时，开启行内格式化的分配明显更多：每个块容器都是行内上下文的根，
    /// <c>SyncInlineFlow</c> 即使容器里没有任何行内内容（子元素全是块级）也要建段落样式（<c>CreateParagraphStyle</c>）、装饰传播状态等，
    /// 关闭时 <c>SyncChildren</c> 不分配。421 个块容器的树每帧多约 57 KB（+18%）；DevTools 面板整树重排每帧多约 40 KB（+55%），
    /// 稳态的悬停帧不受影响。修复方向：容器没有行内级子节点时走不分配的快路径（或惰性创建段落样式）。
    /// </summary>
    [Fact]
    public void Relayout_of_block_containers_without_inline_content_allocates_like_the_switch_off()
    {
        static double PerFrame(bool inline)
        {
            var h = new PipelineHarness(new Div
            {
                Children = [.. Enumerable.Range(0, 20).Select(i => (Node)new Div { Class = "box", Children = [.. Enumerable.Range(0, 20).Select(j => (Node)new Div { Class = "leaf", Children = [new Div { Class = "x" }] })] })],
            }, ".leaf { height: 4px } @media (max-width: 380px) { .x { padding: 1px } .box { margin: 1px } }", 400, 300, inlineFormatting: inline, tableLayout: false);
            for (int i = 0; i < 100; i++)
            {
                h.Pipeline.SetViewport(new Size(i % 2 == 0 ? 400 : 363, 300), 1);
                h.Root.RunFrame();
            }
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 200; i++)
            {
                h.Pipeline.SetViewport(new Size(i % 2 == 0 ? 400 : 363, 300), 1);
                h.Root.RunFrame();
            }
            return (GC.GetAllocatedBytesForCurrentThread() - before) / 200.0;
        }

        double off = PerFrame(false), on = PerFrame(true);
        Assert.True(on <= off * 1.02, $"relayout allocates {on:F0} B/frame with inline formatting vs {off:F0} B/frame without");
    }

    [Fact]
    public void Default_pipeline_enables_inline_formatting_and_table_layout_with_env_fallback()
    {
        Assert.True(RenderPipeline.ParseNewLayoutDefault(null));
        Assert.True(RenderPipeline.ParseNewLayoutDefault(""));
        Assert.True(RenderPipeline.ParseNewLayoutDefault("1"));
        Assert.False(RenderPipeline.ParseNewLayoutDefault("0"));
        Assert.False(RenderPipeline.ParseNewLayoutDefault("false"));
        Assert.False(RenderPipeline.ParseNewLayoutDefault("FALSE"));

        var p = new RenderPipeline(new TestTextEngine());
        Assert.Equal(RenderPipeline.NewLayoutFromEnvironment, p.InlineFormattingEnabled);
        Assert.Equal(RenderPipeline.NewLayoutFromEnvironment, p.TableLayoutEnabled);

        p.InlineFormattingEnabled = false;
        p.TableLayoutEnabled = false;
        Assert.False(p.InlineFormattingEnabled);
        Assert.False(p.TableLayoutEnabled);
    }

    /// <summary>
    /// 只有块级子元素的 <c>display: block</c> 滚动容器在开启行内格式化时虽有 <see cref="InlineFlow"/>，
    /// 但 <see cref="InlineFlow.HasInlineContent"/> 为 false，仍应启用单调轴二分剔除。
    /// </summary>
    [Fact]
    public void Block_only_scroller_uses_monotonic_culling_with_inline_formatting()
    {
        const string css = """
            .scroller { width: 300px; height: 200px; overflow-y: auto; display: block; }
            .row { height: 24px; background-color: #3b82f6; }
            .row.alt { background-color: #10b981; }
            """;
        Node Build() => new Div
        {
            Id = "scroller", Class = "scroller",
            Children = [.. Enumerable.Range(0, 200).Select(i => (Node)new Div { Id = "r" + i, Class = i % 2 == 0 ? "row" : "row alt" })],
        };

        var opt = new PipelineHarness(Build(), css, 320, 220, inlineFormatting: true, tableLayout: true);
        var refH = new PipelineHarness(Build(), css, 320, 220, inlineFormatting: true, tableLayout: true);
        opt.Pipeline.MonotonicCullingEnabled = true;
        refH.Pipeline.MonotonicCullingEnabled = false;
        opt.Frame();
        refH.Frame();

        Assert.Equal(RenderBox.MonotonicVertical, opt.El("scroller").Render!.MonotonicChildAxis);
        opt.El("scroller").ScrollController.JumpTo(0, 1200);
        refH.El("scroller").ScrollController.JumpTo(0, 1200);
        opt.Frame();
        refH.Frame();
        Assert.Equal(RenderBox.MonotonicVertical, opt.El("scroller").Render!.MonotonicChildAxis);
        Assert.Equal(refH.Pipeline.HitTest(new Point(50, 100))?.Id, opt.Pipeline.HitTest(new Point(50, 100))?.Id);
    }

    /// <summary>
    /// 开启表格布局时，非层树模式（<see cref="RenderPipeline.BuildLayerTree"/> 为 false，与 <c>UIHost</c> 相同）下的非表格纯色叶子半透明节点
    /// 仍应走透明度折叠快路径（不额外发 <see cref="DrawOp.PushLayer"/>），且渲染像素与离屏图层模式一致。
    /// </summary>
    [Fact]
    public void Simple_opacity_leaf_folds_opacity_with_table_layout_enabled()
    {
        static Node Tree() => new Div
        {
            Id = "leaf",
            Style = "width: 80px; height: 40px; background-color: #ef4444; opacity: 0.5;",
        };
        var folded = new PipelineHarness(Tree(), width: 120, height: 80, deferMount: true, inlineFormatting: true, tableLayout: true);
        folded.Pipeline.BuildLayerTree = false;
        folded.MountNow();
        folded.Frame();
        Assert.DoesNotContain(DrawOp.PushLayer, FrameWalker.Ops(folded.Pipeline.Frame));

        var layered = new PipelineHarness(Tree(), width: 120, height: 80, inlineFormatting: true, tableLayout: true);
        layered.Frame();
        using var a = folded.Render();
        using var b = layered.Render();
        Assert.Equal(b.ToRgbaUnpremultiplied(), a.ToRgbaUnpremultiplied());
    }
}
