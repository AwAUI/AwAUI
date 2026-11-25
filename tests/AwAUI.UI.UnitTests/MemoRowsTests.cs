using AwAUI.UI;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 组件级记忆化的 1000 行列表：每行是独立组件，父组件重建时只有 Props 变化（选中 / 改名）的行执行 Build。
/// 行内用 <see cref="Builds"/> 计数（私有 setter，因此不是 Prop，不参与 PropsEqual）。
/// </summary>
public class MemoRowsTests
{
    const int RowCount = 1000;

    static Dictionary<int, MemoRow> Rows(UIRoot root) =>
        root.RootElement
            .FindAll(e => e.HasClass("row"))
            .Select(e => (MemoRow)e.Owner!)
            .ToDictionary(r => r.Index);

    static Dictionary<int, int> Snapshot(UIRoot root) =>
        Rows(root).ToDictionary(kv => kv.Key, kv => kv.Value.Builds);

    static int[] RebuiltSince(Dictionary<int, int> before, UIRoot root) =>
        Rows(root)
            .Where(kv => !before.TryGetValue(kv.Key, out int n) || n != kv.Value.Builds)
            .Select(kv => kv.Key)
            .OrderBy(x => x)
            .ToArray();

    [Fact]
    public void Mount_builds_every_row_exactly_once()
    {
        var root = new UIRoot();
        root.Mount(new MemoList { Count = RowCount });

        var rows = Rows(root);
        Assert.Equal(RowCount, rows.Count);
        Assert.All(rows.Values, r => Assert.Equal(1, r.Builds));
        Assert.Equal(0, rows[0].Index);
        Assert.Equal("Item 0", rows[0].Name);
        Assert.Equal("Item 999", rows[999].Name);
    }

    [Fact]
    public void Changing_selection_rebuilds_only_the_affected_rows_and_updates_the_tree()
    {
        var root = new UIRoot();
        var list = new MemoList { Count = RowCount };
        root.Mount(list);

        // 初始没有选中项：选中第 5 行只重建这一行。
        var before5 = Snapshot(root);
        list.Select(5);
        root.RunFrame();
        Assert.Equal(new[] { 5 }, RebuiltSince(before5, root));

        var row5 = root.RootElement.ById("row-5");
        Assert.True(row5.HasClass("selected"));
        Assert.Equal("Item 5", row5.Children[1].TextContent);
        Assert.False(root.RootElement.ById("row-0").HasClass("selected"));

        // 选中第 7 行：第 5 行取消选中、第 7 行选中，正好两行重建。
        var before7 = Snapshot(root);
        list.Select(7);
        root.RunFrame();
        Assert.Equal(new[] { 5, 7 }, RebuiltSince(before7, root));
        Assert.False(root.RootElement.ById("row-5").HasClass("selected"));
        Assert.True(root.RootElement.ById("row-7").HasClass("selected"));
        Assert.Equal("Item 7", root.RootElement.ById("row-7").Children[1].TextContent);
    }

    [Fact]
    public void Renaming_one_row_rebuilds_only_that_row_and_updates_its_text()
    {
        var root = new UIRoot();
        var list = new MemoList { Count = RowCount };
        root.Mount(list);
        list.Select(7);
        root.RunFrame();

        var before = Snapshot(root);
        list.Rename(7, "Renamed item");
        root.RunFrame();

        Assert.Equal(new[] { 7 }, RebuiltSince(before, root));
        var row7 = root.RootElement.ById("row-7");
        Assert.Equal("Renamed item", row7.Children[1].TextContent);
        Assert.True(row7.HasClass("selected"));
        // 未受影响的行保持原来的文字与构建次数。
        Assert.Equal("Item 6", root.RootElement.ById("row-6").Children[1].TextContent);
        Assert.Equal(1, Rows(root)[6].Builds);
    }
}

/// <summary>记忆化列表中的一行。</summary>
partial class MemoRow : Component
{
    public int Index { get; set; }

    public string Name { get; set; } = "";

    public bool Selected { get; set; }

    public Action<int>? OnSelect { get; set; }

    /// <summary>Build 执行次数（私有 setter：不是 Prop，不参与 PropsEqual）。</summary>
    public int Builds { get; private set; }

    protected override Node Build()
    {
        Builds++;
        return new Div
        {
            Key = Index,
            Id = "row-" + Index,
            Class = Selected ? "row selected" : "row",
            Children =
            [
                new Text("#" + Index) { Class = "idx" },
                new Text(Name) { Class = "name" },
                new Button { Class = "btn", OnClick = _ => OnSelect?.Invoke(Index), Children = ["Select"] },
            ],
        };
    }
}

/// <summary>1000 行的记忆化列表：行名预计算，只有选中 / 改名的行拿到不同的 Props。</summary>
partial class MemoList : Component
{
    public int Count { get; set; }

    readonly State<int> selected = new(-1);
    readonly State<(int Index, string Name)> renamed = new((-1, ""));
    string[] _names = Array.Empty<string>();

    public void Select(int i) => selected.Value = i;

    public void Rename(int i, string name)
    {
        if ((uint)i < (uint)_names.Length) _names[i] = name;
        renamed.Value = (i, name);
    }

    protected override Node Build()
    {
        if (_names.Length != Count)
        {
            var names = new string[Count];
            for (int i = 0; i < Count; i++) names[i] = "Item " + i;
            _names = names;
        }
        int selectedIndex = selected.Value;
        _ = renamed.Value;
        var onSelect = new Action<int>(Select);
        var rows = new NodeList();
        for (int i = 0; i < Count; i++)
        {
            rows.Add(new MemoRow
            {
                Key = i,
                Index = i,
                Name = _names[i],
                Selected = i == selectedIndex,
                OnSelect = onSelect,
            });
        }
        return new Div { Class = "list", Children = rows };
    }
}
