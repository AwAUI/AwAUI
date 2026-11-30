using System;
using System.Collections.Generic;
using AwAUI.Diagnostics.Inspection;
using AwAUI.Diagnostics.Json;

namespace AwAUI.Diagnostics.Protocol;

/// <summary>
/// Components 域（design/20 <c>Components</c>）：组件树、State、Props 与源码位置。数据源是 <see cref="DevToolsTarget.Components"/>。
/// </summary>
public sealed class ComponentsDevToolsDomain : DevToolsDomain
{
    internal ComponentsDevToolsDomain() : base("Components", DiagnosticCategory.Components) { }

    protected override void RegisterMethods(DevToolsMethodTable methods)
    {
        InspectionProtocol.Add(methods, "getTree", GetTree, requiresEnable: true);
        InspectionProtocol.Add(methods, "getState", GetState, requiresEnable: true);
        InspectionProtocol.Add(methods, "getProps", GetProps, requiresEnable: true);
        InspectionProtocol.Add(methods, "getSourceLocation", GetSourceLocation, requiresEnable: true);
    }

    static JsonValue? GetTree(DevToolsCallContext ctx)
    {
        var inspector = InspectionProtocol.RequireComponents(ctx);
        long? requestedDepth = ctx.GetOptionalInt64("depth");
        int depth = requestedDepth switch
        {
            null => -1,
            < -1 => throw DevToolsProtocolException.InvalidParams("Parameter 'depth' must be -1 or a non-negative integer.",
                new JsonObject { ["parameter"] = "depth" }),
            > int.MaxValue => int.MaxValue,
            _ => (int)requestedDepth.Value,
        };

        int maxDepth = ctx.Agent.Options.MaxTreeDepthPerResponse;
        int effectiveDepth = depth < 0 ? maxDepth : Math.Min(depth, maxDepth);
        int budget = ctx.Agent.Options.MaxTreeNodesPerResponse;

        var roots = inspector.GetTree(depth);
        var arr = new JsonArray();
        if (roots != null)
        {
            foreach (var r in roots)
            {
                if (r == null) continue;
                arr.Add(SerializeComponentTree(r, effectiveDepth, ref budget));
            }
        }
        return new JsonObject { ["roots"] = arr };
    }

    static JsonValue? GetState(DevToolsCallContext ctx)
    {
        var inspector = InspectionProtocol.RequireComponents(ctx);
        long componentId = RequireComponentId(ctx);
        var state = inspector.GetState(componentId);
        if (state is null) throw InspectionProtocol.ComponentNotFound(componentId);
        return new JsonObject { ["state"] = ValuesJson(state) };
    }

    static JsonValue? GetProps(DevToolsCallContext ctx)
    {
        var inspector = InspectionProtocol.RequireComponents(ctx);
        long componentId = RequireComponentId(ctx);
        var props = inspector.GetProps(componentId);
        if (props is null) throw InspectionProtocol.ComponentNotFound(componentId);
        return new JsonObject { ["props"] = ValuesJson(props) };
    }

    static JsonValue? GetSourceLocation(DevToolsCallContext ctx)
    {
        var inspector = InspectionProtocol.RequireComponents(ctx);
        long componentId = RequireComponentId(ctx);
        if (!inspector.ContainsComponent(componentId)) throw InspectionProtocol.ComponentNotFound(componentId);
        var source = inspector.GetSourceLocation(componentId);
        return new JsonObject
        {
            ["source"] = source is { } s ? InspectionProtocol.SourceJson(s) : JsonValue.Null,
        };
    }

    static long RequireComponentId(DevToolsCallContext ctx)
    {
        long id = ctx.GetInt64("componentId");
        if (id <= 0 || id > InspectionProtocol.MaxSafeId)
            throw DevToolsProtocolException.InvalidParams("Parameter 'componentId' must be a positive safe integer.",
                new JsonObject { ["parameter"] = "componentId" });
        return id;
    }

    static JsonObject SerializeComponentTree(ComponentNodeInfo root, int maxDepth, ref int budget)
    {
        var rootJson = NodeToJson(root);
        budget = Math.Max(0, budget - 1);

        var stack = new Stack<(ComponentNodeInfo Info, JsonObject Json, int Depth)>();
        stack.Push((root, rootJson, 0));
        while (stack.Count > 0)
        {
            var (info, json, depth) = stack.Pop();
            if (depth >= maxDepth || info.Children is null) continue;
            var childrenJson = new JsonArray();
            var toPush = new List<(ComponentNodeInfo, JsonObject, int)>();
            foreach (var child in info.Children)
            {
                if (child == null) continue;
                var cj = NodeToJson(child);
                childrenJson.Add(cj);
                if (budget > 0)
                {
                    budget--;
                    toPush.Add((child, cj, depth + 1));
                }
            }
            json["children"] = childrenJson;
            for (int i = toPush.Count - 1; i >= 0; i--) stack.Push(toPush[i]);
        }
        return rootJson;
    }

    static JsonObject NodeToJson(ComponentNodeInfo n)
    {
        InspectionProtocol.ValidateId(n.Id);
        int childCount = n.Children != null ? n.Children.Count : Math.Max(0, n.ChildCount);
        var o = new JsonObject
        {
            ["id"] = n.Id,
            ["type"] = n.Type,
            ["childCount"] = childCount,
        };
        if (n.Key != null) o["key"] = n.Key;
        if (n.RootNodeId != 0) o["rootNodeId"] = n.RootNodeId;
        if (n.Source is { } src) o["source"] = InspectionProtocol.SourceJson(src);
        return o;
    }

    static JsonArray ValuesJson(IReadOnlyList<ComponentValueInfo> values)
    {
        var arr = new JsonArray();
        foreach (var v in values)
        {
            if (v == null) continue;
            var o = new JsonObject
            {
                ["name"] = v.Name,
                ["type"] = v.Type,
                ["preview"] = v.Preview,
                ["editable"] = v.Editable,
                ["expandable"] = v.Expandable,
            };
            if (v.Handle != null) o["handle"] = v.Handle;
            arr.Add(o);
        }
        return arr;
    }
}
