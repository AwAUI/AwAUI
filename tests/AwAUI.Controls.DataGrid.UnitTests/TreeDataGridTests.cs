using AwAUI.Controls.DataGrid;
using AwAUI.Controls.UnitTests.Integration;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwAUI.Controls.DataGrid.UnitTests;

public class TreeDataGridTests
{
    sealed class NodeItem
    {
        public string Name { get; set; } = "";
        public int Size { get; set; }
        public List<NodeItem> Children { get; set; } = new();
    }

    static List<NodeItem> SampleTree() =>
    [
        new NodeItem
        {
            Name = "Docs",
            Size = 30,
            Children =
            [
                new NodeItem { Name = "Readme.md", Size = 10 },
                new NodeItem
                {
                    Name = "Specs",
                    Size = 20,
                    Children = [new NodeItem { Name = "Design.md", Size = 5 }],
                },
            ],
        },
        new NodeItem { Name = "Src", Size = 50 },
    ];

    static HierarchicalTreeDataGridSource<NodeItem> CreateSource(List<NodeItem>? items = null)
    {
        var source = new HierarchicalTreeDataGridSource<NodeItem>(items ?? SampleTree(), x => x.Children);
        source.Columns.Add(new HierarchicalExpanderColumn<NodeItem>(new TextColumn<NodeItem>("Name", x => x.Name))
        {
            Width = DataGridLength.Pixel(200),
        });
        source.Columns.Add(new TextColumn<NodeItem>("Size", x => x.Size)
        {
            Width = DataGridLength.Pixel(100),
        });
        return source;
    }

    static List<Element> Rows(UIHarness h) =>
        h.FindAll(e => e.GetAttribute("part") == "row")
            .OrderBy(e => int.Parse(e.GetAttribute("aria-rowindex")!))
            .ToList();

    [Fact]
    public void Selection_delta_contains_models_and_preserves_callback_order()
    {
        var items = SampleTree();
        var grid = new TreeDataGrid { Style = "width:400px;height:240px;", Source = CreateSource(items) };
        var h = new UIHarness(() => grid);
        var rows = Rows(h);
        var order = new List<string>();
        var events = new List<DataGridSelectionChangedEventArgs>();
        grid.SelectedIndexChanged = i => order.Add("index:" + i);
        grid.SelectionChanged += (_, e) => { order.Add("delta:" + e.SelectedIndex); events.Add(e); };
        h.Click(rows[0]);
        h.Click(rows[1]);
        Assert.Equal(new[] { "index:0", "delta:0", "index:1", "delta:1" }, order);
        Assert.Same(items[0], Assert.Single(events[0].SelectedItems));
        Assert.Same(items[0], Assert.Single(events[1].RemovedItems));
        Assert.Same(items[1], Assert.Single(events[1].AddedItems));
        Assert.Same(items[1], Assert.Single(grid.SelectedItems));
    }

    [Fact]
    public void Hierarchical_source_flattens_and_toggles_expand_collapse()
    {
        var source = CreateSource();
        var h = new UIHarness(() => new TreeDataGrid
        {
            Style = "width:400px;height:240px;",
            Source = source,
        });

        // Initially only 2 root rows
        var rows = Rows(h);
        Assert.Equal(2, rows.Count);
        Assert.Equal("false", rows[0].GetAttribute("aria-expanded"));

        // Click expander on "Docs"
        var expander = h.FindAll(e => e.GetAttribute("part") == "expander").First();
        h.Click(expander);

        rows = Rows(h);
        Assert.Equal(4, rows.Count);
        Assert.Equal("true", rows[0].GetAttribute("aria-expanded"));
        Assert.Equal("2", rows[1].GetAttribute("aria-level"));
        Assert.Equal("2", rows[2].GetAttribute("aria-level"));
        Assert.Equal("1", rows[3].GetAttribute("aria-level"));

        // Collapse again
        expander = h.FindAll(e => e.GetAttribute("part") == "expander").First();
        h.Click(expander);
        Assert.Equal(2, Rows(h).Count);
    }

    [Fact]
    public void Star_columns_leave_room_for_a_classic_vertical_scrollbar()
    {
        var items = Enumerable.Range(0, 100).Select(i => new NodeItem { Name = "row " + i }).ToList();
        var source = new HierarchicalTreeDataGridSource<NodeItem>(items, x => x.Children);
        source.Columns.Add(new HierarchicalExpanderColumn<NodeItem>(new TextColumn<NodeItem>("Name", x => x.Name)) { Width = DataGridLength.Star(1) });
        source.Columns.Add(new TextColumn<NodeItem>("Size", x => x.Size) { Width = DataGridLength.Star(1) });
        var h = new UIHarness(() => new TreeDataGrid { Style = "width:400px;height:240px;", Source = source },
            beforeMount: root => ((RenderPipeline)root.Pipeline!).ScrollbarStyle = ScrollbarStyle.Classic);

        var scroll = GridTest.GridRoot(h).ScrollController;
        Assert.Equal(388, scroll.ClientSize.Width, 1);
        Assert.Equal(0, scroll.MaxOffset.X, 1);
        Assert.Equal(194, GridTest.HeaderCells(h)[0].GetBoundingClientRect().Width, 1);
    }

    [Fact]
    public void Keyboard_navigation_moves_rows_and_expands_collapses_branches()
    {
        var source = CreateSource();
        TreeDataGrid? grid = null;
        var h = new UIHarness(() => grid = new TreeDataGrid
        {
            Style = "width:400px;height:240px;",
            Source = source,
        });

        var root = GridTest.GridRoot(h);
        h.Root.FocusManager.Focus(root, FocusOrigin.Programmatic);
        Assert.Equal(0, grid!.CurrentRowIndex);

        // Right expands Docs
        h.Key(PhysicalKey.ArrowRight, "ArrowRight");
        Assert.Equal(4, grid.RowCount);
        Assert.Equal(0, grid.CurrentRowIndex);

        // Right again moves to first child (Readme.md)
        h.Key(PhysicalKey.ArrowRight, "ArrowRight");
        Assert.Equal(1, grid.CurrentRowIndex);

        // Down moves to Specs
        h.Key(PhysicalKey.ArrowDown, "ArrowDown");
        Assert.Equal(2, grid.CurrentRowIndex);

        // Left on collapsed Specs moves back to parent (Docs)
        h.Key(PhysicalKey.ArrowLeft, "ArrowLeft");
        Assert.Equal(0, grid.CurrentRowIndex);

        // Left on expanded Docs collapses it
        h.Key(PhysicalKey.ArrowLeft, "ArrowLeft");
        Assert.Equal(2, grid.RowCount);
    }

    [Fact]
    public void Clicking_column_header_sorts_rows()
    {
        var source = CreateSource();
        source.ExpandAll();
        var h = new UIHarness(() => new TreeDataGrid
        {
            Style = "width:400px;height:240px;",
            Source = source,
        });

        var sizeHeader = GridTest.HeaderCells(h)[1];
        h.Click(sizeHeader); // Ascending: Docs (30) then Src (50); inside Docs: Readme (10), Specs (20)
        Assert.Equal("ascending", sizeHeader.GetAttribute("aria-sort"));
        Assert.Equal("Docs", ((NodeItem)source.Rows[0].Model!).Name);
        Assert.Equal("Readme.md", ((NodeItem)source.Rows[1].Model!).Name);

        h.Click(sizeHeader); // Descending: Src (50) then Docs (30)
        Assert.Equal("descending", sizeHeader.GetAttribute("aria-sort"));
        Assert.Equal("Src", ((NodeItem)source.Rows[0].Model!).Name);
        Assert.Equal("Docs", ((NodeItem)source.Rows[1].Model!).Name);
    }

    [Fact]
    public void Multiple_selection_and_template_column_work()
    {
        var items = new[]
        {
            new NodeItem { Name = "Alpha", Size = 1 },
            new NodeItem { Name = "Beta", Size = 2 },
            new NodeItem { Name = "Gamma", Size = 3 },
        };
        var flat = new FlatTreeDataGridSource<NodeItem>(items);
        flat.Columns.Add(new TemplateColumn<NodeItem>("Item", x => new AwAUI.UI.Text("*" + x.Name))
        {
            Width = DataGridLength.Pixel(200),
        });

        TreeDataGrid? grid = null;
        var h = new UIHarness(() => grid = new TreeDataGrid
        {
            Style = "width:300px;height:200px;",
            Source = flat,
            SelectionMode = SelectionMode.Multiple,
        });

        var rows = Rows(h);
        Assert.Contains("*Alpha", rows[0].TextContent);

        h.Click(rows[0]);
        h.Click(rows[2]);
        Assert.Equal(new[] { 0, 2 }, grid!.SelectedIndices);
    }

    [Fact]
    public void Virtualization_only_instantiates_visible_rows()
    {
        var items = Enumerable.Range(0, 500).Select(i => new NodeItem { Name = "Item " + i, Size = i }).ToList();
        var flat = new FlatTreeDataGridSource<NodeItem>(items);
        flat.Columns.Add(new TextColumn<NodeItem>("Name", x => x.Name) { Width = DataGridLength.Pixel(200) });

        var h = new UIHarness(() => new TreeDataGrid
        {
            Style = "width:300px;height:120px;",
            Source = flat,
            RowHeight = 20,
            HeaderHeight = 20,
            Overscan = 0,
        });

        var rows = Rows(h);
        Assert.InRange(rows.Count, 1, 10);
        Assert.Equal(20 + 500 * 20, GridTest.Extent(h).GetBoundingClientRect().Height, 1);

        var root = GridTest.GridRoot(h);
        h.Wheel(root.GetBoundingClientRect().Center, -400);
        var after = Rows(h);
        Assert.Contains(after, r => GridTest.RowIndex(r) >= 15);
    }
}
