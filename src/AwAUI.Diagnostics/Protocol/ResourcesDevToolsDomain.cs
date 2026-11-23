using System;
using System.Collections.Generic;
using AwAUI.Diagnostics.Inspection;
using AwAUI.Diagnostics.Json;

namespace AwAUI.Diagnostics.Protocol;

/// <summary>
/// Resources 域（design/20 <c>Resources</c>）：图片、字体、图集与内存。数据源是 <see cref="DevToolsTarget.Resources"/>。
/// </summary>
/// <remarks>
/// <para><b>方法</b>（都需要 enable，在目标的 UI 线程上执行）：</para>
/// <list type="bullet">
/// <item><c>getImages() → { images: { id, source, size, decodedBytes, usedBy }[] }</c>。</item>
/// <item><c>getFonts() → { fonts: { family, face, source, loadedTables }[] }</c>。</item>
/// <item><c>getAtlas({ kind: "glyph" | "color" | "mask", page }) → { blobId, usage }</c>：图集页的 PNG 与占用率。
/// 运行时没有暴露对应图集（当前 UI 运行时没有）时返回 -32004。</item>
/// <item><c>getMemory() → { managedBytes, textureBytes, displayListBytes, breakdown }</c>：不可得的字段为 JSON null。</item>
/// </list>
/// <para>不可得的数据（图片来源与引用元素、字体 face / 来源 / 已加载表、纹理内存、字形图集）如实省略或写成 null，不猜测。</para>
/// </remarks>
public sealed class ResourcesDevToolsDomain : DevToolsDomain
{
    internal ResourcesDevToolsDomain() : base("Resources", DiagnosticCategory.Resources) { }

    protected override void RegisterMethods(DevToolsMethodTable methods)
    {
        InspectionProtocol.Add(methods, "getImages", GetImages, requiresEnable: true);
        InspectionProtocol.Add(methods, "getFonts", GetFonts, requiresEnable: true);
        InspectionProtocol.Add(methods, "getAtlas", GetAtlas, requiresEnable: true);
        InspectionProtocol.Add(methods, "getMemory", GetMemory, requiresEnable: true);
    }

    static JsonValue? GetImages(DevToolsCallContext ctx)
    {
        var resources = InspectionProtocol.RequireResources(ctx);
        var images = new JsonArray();
        foreach (var image in resources.GetImages())
        {
            images.Add(new JsonObject
            {
                ["id"] = image.Id,
                ["source"] = image.Source,
                ["size"] = new JsonObject
                {
                    ["width"] = InspectionProtocol.Number(image.Size.Width),
                    ["height"] = InspectionProtocol.Number(image.Size.Height),
                },
                ["decodedBytes"] = image.DecodedBytes,
                ["usedBy"] = NodeIdsJson(image.UsedBy),
            });
        }
        return new JsonObject { ["images"] = images };
    }

    static JsonValue? GetFonts(DevToolsCallContext ctx)
    {
        var resources = InspectionProtocol.RequireResources(ctx);
        var fonts = new JsonArray();
        foreach (var font in resources.GetFonts())
        {
            fonts.Add(new JsonObject
            {
                ["family"] = font.Family,
                ["face"] = font.Face,
                ["source"] = font.Source,
                ["loadedTables"] = InspectionProtocol.StringArray(font.LoadedTables),
            });
        }
        return new JsonObject { ["fonts"] = fonts };
    }

    static JsonValue? GetAtlas(DevToolsCallContext ctx)
    {
        var resources = InspectionProtocol.RequireResources(ctx);
        string kind = ctx.GetString("kind");
        if (kind is not ("glyph" or "color" or "mask"))
            throw DevToolsProtocolException.InvalidParams(
                "Parameter 'kind' must be \"glyph\", \"color\" or \"mask\".", new JsonObject { ["parameter"] = "kind" });
        long page = ctx.GetInt64("page");
        if (page < 0 || page > int.MaxValue)
            throw DevToolsProtocolException.InvalidParams("Parameter 'page' must be a non-negative integer.", new JsonObject { ["parameter"] = "page" });
        var atlas = resources.GetAtlas(kind, (int)page);
        return new JsonObject
        {
            ["blobId"] = ctx.AttachBlob(atlas.Png, "image/png"),
            ["usage"] = double.IsNaN(atlas.Usage) || double.IsInfinity(atlas.Usage) ? 0 : atlas.Usage,
        };
    }

    static JsonValue? GetMemory(DevToolsCallContext ctx)
    {
        var resources = InspectionProtocol.RequireResources(ctx);
        var memory = resources.GetMemory();
        var breakdown = new JsonObject();
        foreach (KeyValuePair<string, long> kv in memory.Breakdown)
            breakdown[kv.Key] = kv.Value;
        return new JsonObject
        {
            ["managedBytes"] = memory.ManagedBytes,
            ["textureBytes"] = InspectionProtocol.NullableLong(memory.TextureBytes),
            ["displayListBytes"] = memory.DisplayListBytes,
            ["breakdown"] = breakdown,
        };
    }

    static JsonArray NodeIdsJson(IReadOnlyList<long> ids)
    {
        var a = new JsonArray();
        if (ids != null)
            foreach (var id in ids) a.Add(id);
        return a;
    }
}
