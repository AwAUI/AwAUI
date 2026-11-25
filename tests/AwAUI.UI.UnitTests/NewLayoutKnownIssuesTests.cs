using AwAUI.Platform;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 新布局（行内格式化 + 表格布局，design/27）默认化之前发现的算法层面问题的最小复现（组件库审查时发现，交给行内路径修复）。
/// 修复后去掉 <c>Skip</c>；对应的既有用例（见各条注释）在 <c>AWAUI_NEW_LAYOUT=1</c> 的测试运行中同样失败。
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
}
