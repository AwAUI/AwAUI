using AwAUI.UI;
using Xunit;

namespace AwAUI.UI.UnitTests;

public sealed partial class ElementBindingTests
{
    sealed partial class FineBoundHost : Component
    {
        public readonly State<int> Selected = new(0);
        public readonly State<string> Label = new("initial");
        public readonly State<int> WidthPx = new(100);
        public int BuildCount;

        protected override Node Build()
        {
            BuildCount++;
            return new Div
            {
                Key = Node.BoxKey(0),
                BindClass = () => Selected.Value == 1 ? "row active" : "row",
                BindStyle = () => "width:" + WidthPx.Value + "px",
                Children =
                [
                    Text.Bind(() => Label.Value),
                ],
            };
        }
    }

    [Fact]
    public void FineGrainedElementBindings_UpdateDomInPlaceWithoutRebuildingParentComponent()
    {
        var prevDispatcher = Reactive.CurrentThreadDispatcher;
        try
        {
            var root = new UIRoot(new TestDispatcher());
            var comp = new FineBoundHost();
            root.Mount(comp);

            Assert.Equal(1, comp.BuildCount);
            var div = Assert.IsType<Element>(root.RootElement.FirstChild);
            var text = Assert.IsType<TextElement>(div.FirstChild);
            Assert.True(div.HasClass("row"));
            Assert.False(div.HasClass("active"));
            Assert.Equal("width:100px", div.InlineStyle);
            Assert.Equal("initial", text.Content);

            comp.Selected.Value = 1;
            comp.Label.Value = "updated";
            comp.WidthPx.Value = 240;
            Assert.True(root.NeedsFrame);
            root.RunFrame();

            // 父组件 Build() 完全不重新执行，属性与文本以 O(1) 直接写回存活元素
            Assert.Equal(1, comp.BuildCount);
            Assert.True(div.HasClass("row"));
            Assert.True(div.HasClass("active"));
            Assert.Equal("width:240px", div.InlineStyle);
            Assert.Equal("updated", text.Content);

            // 卸载后断开上游订阅，写入不再排期
            root.Unmount();
            comp.Label.Value = "after-unmount";
            Assert.False(root.NeedsFrame);
        }
        finally
        {
            Reactive.CurrentThreadDispatcher = prevDispatcher;
        }
    }

    [Fact]
    public void BoxKey_ReusesSmallNonNegativeIntegersWithoutAllocation()
    {
        object k0 = Node.BoxKey(0);
        object k2047 = Node.BoxKey(2047);
        Assert.Same(k0, Node.BoxKey(0));
        Assert.Same(k2047, Node.BoxKey(2047));
        Assert.Equal(0, (int)k0);
        Assert.Equal(2047, (int)k2047);
        Assert.Equal(-1, (int)Node.BoxKey(-1));
        Assert.Equal(2048, (int)Node.BoxKey(2048));
    }
}
