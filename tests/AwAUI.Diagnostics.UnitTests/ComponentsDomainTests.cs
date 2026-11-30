using System.Collections.Generic;
using System.Threading.Tasks;
using AwAUI.Diagnostics.Inspection;
using AwAUI.Diagnostics.Json;
using AwAUI.Diagnostics.Protocol;
using AwAUI.Diagnostics.Transport;

namespace AwAUI.Diagnostics.UnitTests;

public class ComponentsDomainTests
{
    sealed class FakeComponentInspector : ComponentInspector
    {
        public readonly List<ComponentNodeInfo> Roots = new();
        public readonly Dictionary<long, IReadOnlyList<ComponentValueInfo>> StateById = new();
        public readonly Dictionary<long, IReadOnlyList<ComponentValueInfo>> PropsById = new();
        public readonly Dictionary<long, SourceLocation?> SourceById = new();

        public override IReadOnlyList<ComponentNodeInfo> GetTree(int depth = -1) => Roots;

        public override IReadOnlyList<ComponentValueInfo>? GetState(long componentId) =>
            StateById.TryGetValue(componentId, out var v) ? v : null;

        public override IReadOnlyList<ComponentValueInfo>? GetProps(long componentId) =>
            PropsById.TryGetValue(componentId, out var v) ? v : null;

        public override SourceLocation? GetSourceLocation(long componentId) =>
            SourceById.TryGetValue(componentId, out var v) ? v : null;

        public override bool ContainsComponent(long componentId) =>
            StateById.ContainsKey(componentId) || PropsById.ContainsKey(componentId) || SourceById.ContainsKey(componentId);
    }

    static FakeComponentInspector CreateFake()
    {
        var child = new ComponentNodeInfo(20, "CounterButton")
        {
            Key = "inc",
            RootNodeId = 102,
            Source = new SourceLocation("Views/CounterButton.awaui", 14, 5),
            ChildCount = 0,
        };
        var root = new ComponentNodeInfo(10, "CounterPage")
        {
            RootNodeId = 100,
            Source = new SourceLocation("Views/CounterPage.awaui", 3, 1),
            ChildCount = 1,
            Children = new[] { child },
        };

        var fake = new FakeComponentInspector();
        fake.Roots.Add(root);
        fake.PropsById[10] = new[]
        {
            new ComponentValueInfo("Title", "string", "\"Counter\"") { Editable = false },
        };
        fake.StateById[10] = new[]
        {
            new ComponentValueInfo("Count", "int", "42") { Editable = true },
        };
        fake.SourceById[10] = root.Source;

        fake.PropsById[20] = new[]
        {
            new ComponentValueInfo("Label", "string", "\"+\"") { Editable = false },
        };
        fake.StateById[20] = new ComponentValueInfo[0];
        fake.SourceById[20] = child.Source;
        return fake;
    }

    [Fact]
    public async Task Components_methods_require_enable_and_return_not_supported_without_seam()
    {
        using var agent = new DevToolsAgent();
        agent.AddTarget(new DevToolsTarget("w1", "Main", new Size(800, 600)));
        var (a, b) = InProcTransport.CreatePair();
        using var _ = a;
        using var __ = b;
        agent.Attach(a);
        var client = new RpcClient(b);
        await client.HelloAsync();

        var disabled = await client.CallAsync("Components.getTree");
        Assert.Equal(DevToolsErrorCodes.DomainNotEnabled, disabled["error"]!["code"]!.GetInt64());

        await client.CallAsync("Components.enable");
        var missingSeam = await client.CallAsync("Components.getTree");
        Assert.Equal(DevToolsErrorCodes.NotSupported, missingSeam["error"]!["code"]!.GetInt64());
    }

    [Fact]
    public async Task Components_domain_round_trips_tree_props_state_and_source_location()
    {
        using var agent = new DevToolsAgent();
        var target = new DevToolsTarget("w1", "Main", new Size(800, 600))
        {
            Components = CreateFake(),
        };
        agent.AddTarget(target);
        var (a, b) = InProcTransport.CreatePair();
        using var _ = a;
        using var __ = b;
        agent.Attach(a);
        var client = new RpcClient(b);
        await client.HelloAsync();
        await client.CallAsync("Components.enable");

        // getTree(depth: 0) omits nested children
        var shallow = await client.CallAsync("Components.getTree", new JsonObject { ["depth"] = 0 });
        var shallowRoots = shallow["result"]!["roots"]!.AsArray();
        Assert.Single(shallowRoots);
        var shallowRoot = shallowRoots[0]!.AsObject();
        Assert.Equal(10L, shallowRoot["id"]!.GetInt64());
        Assert.Equal("CounterPage", shallowRoot["type"]!.GetString());
        Assert.Equal(100L, shallowRoot["rootNodeId"]!.GetInt64());
        Assert.Equal(1L, shallowRoot["childCount"]!.GetInt64());
        Assert.Null(shallowRoot["children"]);
        Assert.Equal("Views/CounterPage.awaui", shallowRoot["source"]!["file"]!.GetString());
        Assert.Equal(3L, shallowRoot["source"]!["line"]!.GetInt64());
        Assert.Equal(1L, shallowRoot["source"]!["column"]!.GetInt64());

        // getTree(depth: -1) includes nested children
        var full = await client.CallAsync("Components.getTree", new JsonObject { ["depth"] = -1 });
        var fullRoot = full["result"]!["roots"]!.AsArray()[0]!.AsObject();
        var children = fullRoot["children"]!.AsArray();
        Assert.Single(children);
        var child = children[0]!.AsObject();
        Assert.Equal(20L, child["id"]!.GetInt64());
        Assert.Equal("CounterButton", child["type"]!.GetString());
        Assert.Equal("inc", child["key"]!.GetString());
        Assert.Equal("Views/CounterButton.awaui", child["source"]!["file"]!.GetString());
        Assert.Equal(14L, child["source"]!["line"]!.GetInt64());
        Assert.Equal(5L, child["source"]!["column"]!.GetInt64());

        // getState
        var stateRes = await client.CallAsync("Components.getState", new JsonObject { ["componentId"] = 10 });
        var stateArr = stateRes["result"]!["state"]!.AsArray();
        Assert.Single(stateArr);
        Assert.Equal("Count", stateArr[0]!["name"]!.GetString());
        Assert.Equal("int", stateArr[0]!["type"]!.GetString());
        Assert.Equal("42", stateArr[0]!["preview"]!.GetString());
        Assert.True(stateArr[0]!["editable"]!.GetBoolean());

        // getProps
        var propsRes = await client.CallAsync("Components.getProps", new JsonObject { ["componentId"] = 20 });
        var propsArr = propsRes["result"]!["props"]!.AsArray();
        Assert.Single(propsArr);
        Assert.Equal("Label", propsArr[0]!["name"]!.GetString());
        Assert.Equal("\"+\"", propsArr[0]!["preview"]!.GetString());

        // getSourceLocation
        var locRes = await client.CallAsync("Components.getSourceLocation", new JsonObject { ["componentId"] = 20 });
        var src = locRes["result"]!["source"]!.AsObject();
        Assert.Equal("Views/CounterButton.awaui", src["file"]!.GetString());
        Assert.Equal(14L, src["line"]!.GetInt64());
        Assert.Equal(5L, src["column"]!.GetInt64());

        // unknown component -> -32001
        var notFound = await client.CallAsync("Components.getState", new JsonObject { ["componentId"] = 999 });
        Assert.Equal(DevToolsErrorCodes.NodeNotFound, notFound["error"]!["code"]!.GetInt64());

        // invalid componentId -> -32602
        var invalidId = await client.CallAsync("Components.getProps", new JsonObject { ["componentId"] = 0 });
        Assert.Equal(DevToolsErrorCodes.InvalidParams, invalidId["error"]!["code"]!.GetInt64());
    }

    [Fact]
    public async Task SourceLocation_exposes_FilePath_and_serializes_in_Tree_domain()
    {
        var loc = new SourceLocation("Pages/Home.awaui", 22, 9);
        Assert.Equal("Pages/Home.awaui", loc.File);
        Assert.Equal("Pages/Home.awaui", loc.FilePath);
        Assert.Equal(22, loc.Line);
        Assert.Equal(9, loc.Column);

        var tree = new FakeTree();
        tree.Root.Source = loc;

        using var agent = new DevToolsAgent();
        agent.AddTarget(new DevToolsTarget("w1", "Main", new Size(800, 600)) { Tree = tree });
        var (a, b) = InProcTransport.CreatePair();
        using var _ = a;
        using var __ = b;
        agent.Attach(a);
        var client = new RpcClient(b);
        await client.HelloAsync();
        await client.CallAsync("Tree.enable");

        var doc = await client.CallAsync("Tree.getDocument", new JsonObject { ["depth"] = 1 });
        var rootSrc = doc["result"]!["root"]!["source"]!.AsObject();
        Assert.Equal("Pages/Home.awaui", rootSrc["file"]!.GetString());
        Assert.Equal(22L, rootSrc["line"]!.GetInt64());
        Assert.Equal(9L, rootSrc["column"]!.GetInt64());
    }
}
