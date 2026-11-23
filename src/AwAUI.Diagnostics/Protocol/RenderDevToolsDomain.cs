using System;
using AwAUI.Diagnostics.Inspection;
using AwAUI.Diagnostics.Json;

namespace AwAUI.Diagnostics.Protocol;

/// <summary>
/// Render 域（design/20 <c>Render / Perf</c>）：层树、DisplayList 导出、回放、截图、调试叠加与渲染统计。
/// 数据源是 <see cref="DevToolsTarget.Render"/>。
/// </summary>
/// <remarks>
/// <para><b>方法</b>（都需要 enable，在目标的 UI 线程上执行）：</para>
/// <list type="bullet">
/// <item><c>getLayerTree() → { root: Layer }</c>：<c>Layer = { id, kind, nodeId?, bounds, reasons, memoryBytes, repaintedFrame, children, note? }</c>。
/// 当前帧管线不维护层树，如实返回单个 <c>root</c> 层并在 <c>note</c> 中说明，不伪造子层。</item>
/// <item><c>getDisplayList({ nodeId?, layerId?, format: "summary" | "commands" | "binary" }) → { bounds, commandCount, commands?, blobId? }</c>：
/// <c>Command = { index, op, bounds?, nodeId?, summary }</c>。可选的 <c>nodeId</c> 只保留归属该元素的命令（依赖 <c>Annotation</c> 命令；
/// 当前绘制管线不产生注解，此时 <c>commands</c> 为空）；<c>layerId</c> 只接受 <c>root</c>。二进制格式只导出命令流，
/// 资源表未序列化（design/13 的导出格式尚未实现）。</item>
/// <item><c>replay({ layerId, toCommand, scale? }) → { blobId }</c>：把 DisplayList 回放到第 N 条并光栅化为 PNG，
/// 向下取整到最近的状态栈平衡边界。层不存在或帧为空返回 -32602。</item>
/// <item><c>captureScreenshot({ nodeId?, format: "png", scale? }) → { blobId }</c>：整帧或裁剪到元素边框盒的 PNG。
/// 节点没有布局盒返回 -32602。</item>
/// <item><c>setDebugOptions({ paintFlashing?, layerBorders?, tileBorders?, overdraw?, batchColors?, forceSoftware? })</c>：
/// 当前渲染后端做不到的项（true）返回 -32004；关闭（false / 省略）总是成功。</item>
/// <item><c>getStats() → { layers, textureBytes, atlasPages, drawCalls, batches, degradations }</c>：后端不报告的字段为 JSON null。</item>
/// </list>
/// </remarks>
public sealed class RenderDevToolsDomain : DevToolsDomain
{
    internal RenderDevToolsDomain() : base("Render", DiagnosticCategory.Paint, DiagnosticCategory.Compositor, DiagnosticCategory.Backend) { }

    protected override void RegisterMethods(DevToolsMethodTable methods)
    {
        InspectionProtocol.Add(methods, "getLayerTree", GetLayerTree, requiresEnable: true);
        InspectionProtocol.Add(methods, "getDisplayList", GetDisplayList, requiresEnable: true);
        InspectionProtocol.Add(methods, "replay", Replay, requiresEnable: true);
        InspectionProtocol.Add(methods, "captureScreenshot", CaptureScreenshot, requiresEnable: true);
        InspectionProtocol.Add(methods, "setDebugOptions", SetDebugOptions, requiresEnable: true);
        InspectionProtocol.Add(methods, "getStats", GetStats, requiresEnable: true);
    }

    static JsonValue? GetLayerTree(DevToolsCallContext ctx)
    {
        var render = InspectionProtocol.RequireRender(ctx);
        var layer = render.GetLayerTree();
        if (layer is null)
            return new JsonObject
            {
                ["root"] = new JsonObject
                {
                    ["id"] = "root",
                    ["kind"] = "root",
                    ["bounds"] = InspectionProtocol.RectJson(Rect.Empty),
                    ["reasons"] = new JsonArray(),
                    ["memoryBytes"] = JsonValue.Null,
                    ["repaintedFrame"] = 0L,
                    ["children"] = new JsonArray(),
                    ["note"] = "No frame has been rendered yet.",
                },
            };
        return new JsonObject { ["root"] = LayerJson(layer) };
    }

    static JsonObject LayerJson(RenderLayerInfo layer)
    {
        var o = new JsonObject
        {
            ["id"] = layer.Id,
            ["kind"] = layer.Kind,
            ["bounds"] = InspectionProtocol.RectJson(layer.Bounds),
            ["reasons"] = InspectionProtocol.StringArray(layer.Reasons),
            ["memoryBytes"] = InspectionProtocol.NullableLong(layer.MemoryBytes),
            ["repaintedFrame"] = layer.RepaintedFrame,
            ["children"] = LayersJson(layer.Children),
        };
        if (layer.NodeId != 0) o["nodeId"] = layer.NodeId;
        if (layer.Note != null) o["note"] = layer.Note;
        return o;
    }

    static JsonArray LayersJson(System.Collections.Generic.IReadOnlyList<RenderLayerInfo>? layers)
    {
        var a = new JsonArray();
        if (layers != null)
            foreach (var l in layers) a.Add(LayerJson(l));
        return a;
    }

    static JsonValue? GetDisplayList(DevToolsCallContext ctx)
    {
        var render = InspectionProtocol.RequireRender(ctx);
        DisplayListFormat format = ctx.GetString("format") switch
        {
            "summary" => DisplayListFormat.Summary,
            "commands" => DisplayListFormat.Commands,
            "binary" => DisplayListFormat.Binary,
            _ => throw DevToolsProtocolException.InvalidParams(
                "Parameter 'format' must be \"summary\", \"commands\" or \"binary\".", new JsonObject { ["parameter"] = "format" }),
        };
        long? nodeId = ctx.GetOptionalInt64("nodeId");
        if (nodeId is { } id && id <= 0)
            throw DevToolsProtocolException.InvalidParams("Parameter 'nodeId' must be a positive node id.", new JsonObject { ["parameter"] = "nodeId" });
        string? layerId = ctx.GetOptionalString("layerId");
        if (layerId is not null && layerId != "root")
            throw DevToolsProtocolException.InvalidParams("Unknown layer; only \"root\" exists in this pipeline.", new JsonObject { ["layerId"] = layerId });
        if (nodeId is { } n && !InspectionProtocol.RequireTree(ctx).ContainsNode(n))
            throw InspectionProtocol.NodeNotFound(n);

        var info = render.GetDisplayList(nodeId ?? 0, layerId, format);
        if (info is null)
            return new JsonObject { ["bounds"] = InspectionProtocol.RectJson(Rect.Empty), ["commandCount"] = 0L };

        var o = new JsonObject
        {
            ["bounds"] = InspectionProtocol.RectJson(info.Bounds),
            ["commandCount"] = info.CommandCount,
        };
        if (format == DisplayListFormat.Commands)
        {
            var commands = new JsonArray();
            if (info.Commands != null)
                foreach (var c in info.Commands) commands.Add(CommandJson(c));
            o["commands"] = commands;
        }
        else if (format == DisplayListFormat.Binary)
        {
            o["blobId"] = ctx.AttachBlob(info.Binary, "application/x-awaui-displaylist");
        }
        return o;
    }

    static JsonObject CommandJson(RenderDisplayListCommand c)
    {
        var o = new JsonObject
        {
            ["index"] = c.Index,
            ["op"] = c.Op,
            ["summary"] = c.Summary,
        };
        if (c.Bounds is { } b) o["bounds"] = InspectionProtocol.RectJson(b);
        if (c.NodeId != 0) o["nodeId"] = c.NodeId;
        return o;
    }

    static JsonValue? Replay(DevToolsCallContext ctx)
    {
        var render = InspectionProtocol.RequireRender(ctx);
        string layerId = ctx.GetString("layerId");
        if (layerId != "root")
            throw DevToolsProtocolException.InvalidParams("Unknown layer; only \"root\" exists in this pipeline.", new JsonObject { ["layerId"] = layerId });
        long toCommand = ctx.GetInt64("toCommand");
        if (toCommand < 0 || toCommand > int.MaxValue)
            throw DevToolsProtocolException.InvalidParams("Parameter 'toCommand' must be a non-negative integer.", new JsonObject { ["parameter"] = "toCommand" });
        float scale = Scale(ctx);
        var png = render.Replay(layerId, (int)toCommand, scale);
        if (png is null)
            throw DevToolsProtocolException.InvalidParams("Layer 'root' has no display list to replay.", new JsonObject { ["layerId"] = layerId });
        return new JsonObject { ["blobId"] = ctx.AttachBlob(png, "image/png") };
    }

    static JsonValue? CaptureScreenshot(DevToolsCallContext ctx)
    {
        var render = InspectionProtocol.RequireRender(ctx);
        string format = ctx.GetString("format");
        if (format != "png")
            throw DevToolsProtocolException.InvalidParams("Parameter 'format' must be \"png\".", new JsonObject { ["parameter"] = "format" });
        long? nodeId = ctx.GetOptionalInt64("nodeId");
        if (nodeId is { } id && id <= 0)
            throw DevToolsProtocolException.InvalidParams("Parameter 'nodeId' must be a positive node id.", new JsonObject { ["parameter"] = "nodeId" });
        if (nodeId is { } n && !InspectionProtocol.RequireTree(ctx).ContainsNode(n))
            throw InspectionProtocol.NodeNotFound(n);
        float scale = Scale(ctx);
        var png = render.CaptureScreenshot(nodeId ?? 0, scale);
        if (png is null)
            throw DevToolsProtocolException.InvalidParams(
                nodeId is { } missing ? $"Node {missing} has no layout box." : "The frame has no pixels to capture.",
                new JsonObject { ["nodeId"] = nodeId ?? 0 });
        return new JsonObject { ["blobId"] = ctx.AttachBlob(png, "image/png") };
    }

    static float Scale(DevToolsCallContext ctx)
    {
        double scale = ctx.Params["scale"] is null or JsonNull ? 1 : ctx.GetFiniteDouble("scale");
        if (!(scale > 0) || scale > 8)
            throw DevToolsProtocolException.InvalidParams("Parameter 'scale' must be in (0, 8].", new JsonObject { ["parameter"] = "scale" });
        return (float)scale;
    }

    static JsonValue? SetDebugOptions(DevToolsCallContext ctx)
    {
        var render = InspectionProtocol.RequireRender(ctx);
        // 对请求中出现的每一项都把值转给接缝：显式 false 也必须转发，否则一个已开启的选项永远关不掉。
        // 只对开启（true）检查是否支持；关闭（false）总是成功。
        string[] options = { "paintFlashing", "layerBorders", "tileBorders", "overdraw", "batchColors", "forceSoftware" };
        foreach (var name in options)
        {
            if (ctx.Params[name] is not { IsNull: false }) continue;
            bool value = ctx.GetBoolean(name, false);
            if (!render.TrySetDebugOption(name, value) && value)
                throw new DevToolsProtocolException(DevToolsErrorCodes.NotSupported,
                    $"Debug option '{name}' is not supported by the current renderer.", new JsonObject { ["option"] = name });
        }
        return null;
    }

    static JsonValue? GetStats(DevToolsCallContext ctx)
    {
        var render = InspectionProtocol.RequireRender(ctx);
        var s = render.GetStats();
        return new JsonObject
        {
            ["layers"] = s.Layers,
            ["textureBytes"] = InspectionProtocol.NullableLong(s.TextureBytes),
            ["atlasPages"] = InspectionProtocol.NullableInt(s.AtlasPages),
            ["drawCalls"] = s.DrawCalls,
            ["batches"] = InspectionProtocol.NullableInt(s.Batches),
            ["degradations"] = InspectionProtocol.StringArray(s.Degradations),
        };
    }
}
