namespace AwAUI.UI.UnitTests;

/// <summary>
/// 嵌套的大列表：外层与每一行的内层都超过线性匹配阈值，因此同一次协调里两层都会走哈希匹配。
/// 用来守住「哈希字典按层租借、用完归还」的池化：每帧复用池中的字典，但不同深度的结果不能互相污染。
/// </summary>
partial class NestedListHost : Component
{
    public State<int> Rev { get; set; } = new(0);

    protected override Node Build()
    {
        int rev = Rev.Value;
        var list = new NodeList();
        for (int k = 0; k < GroupCount; k++)
        {
            int group = (k * 5 + rev) % GroupCount; // 5 与 12 互质，rev 变化时得到一个排列
            list.Add(new InnerList { Key = "g" + group, Group = group, Rev = Rev });
        }
        return new Div { Id = "outer", Children = list };
    }

    public const int GroupCount = 12;
}

partial class InnerList : Component
{
    public int Group { get; set; }
    public State<int> Rev { get; set; } = new(0);

    protected override Node Build()
    {
        int rev = Rev.Value;
        var list = new NodeList();
        for (int k = 0; k < ItemCount; k++)
        {
            int item = (k * 7 + rev + Group) % ItemCount; // 7 与 10 互质
            list.Add(new Div { Key = "i" + item, Id = "g" + Group + "-i" + item });
        }
        return new Div { Id = "group-" + Group, Children = list };
    }

    public const int ItemCount = 10;
}

public class ReconcilerPoolingTests
{
    [Fact]
    public void Nested_hashed_lists_keep_identity_and_order_across_repeated_frames()
    {
        var rev = new State<int>(0);
        var root = new UIRoot();
        var diags = new List<UIDiagnostic>();
        root.Diagnostic += diags.Add;
        root.Mount(new NestedListHost { Rev = rev });
        var outer = root.RootElement.ById("outer");

        // 记住每个元素的实例；内层元素本身也应保持同一实例。
        var seen = new Dictionary<string, Element>();
        foreach (var group in Enumerable.Range(0, NestedListHost.GroupCount))
        {
            var groupEl = root.RootElement.ById("group-" + group);
            for (int item = 0; item < InnerList.ItemCount; item++)
                seen["g" + group + "-i" + item] = root.RootElement.ById("g" + group + "-i" + item);
        }

        for (int frame = 1; frame <= 20; frame++)
        {
            rev.Value = frame;
            root.RunFrame();

            int intRev = frame;
            var expectedGroups = Enumerable.Range(0, NestedListHost.GroupCount)
                .Select(k => "div#group-" + ((k * 5 + intRev) % NestedListHost.GroupCount));
            Assert.Equal(string.Join(",", expectedGroups), outer.Shape());

            for (int group = 0; group < NestedListHost.GroupCount; group++)
            {
                var groupEl = root.RootElement.ById("group-" + group);
                var expectedItems = Enumerable.Range(0, InnerList.ItemCount)
                    .Select(k => "div#g" + group + "-i" + ((k * 7 + intRev + group) % InnerList.ItemCount));
                Assert.Equal(string.Join(",", expectedItems), groupEl.Shape());

                for (int item = 0; item < InnerList.ItemCount; item++)
                    Assert.Same(seen["g" + group + "-i" + item], root.RootElement.ById("g" + group + "-i" + item));
            }
        }

        Assert.Empty(diags); // 池化后的匹配不能把同级节点误判成重复 Key
    }
}
