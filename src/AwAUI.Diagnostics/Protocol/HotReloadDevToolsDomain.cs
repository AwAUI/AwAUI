using System;
using AwAUI.Diagnostics.Inspection;
using AwAUI.Diagnostics.Json;

namespace AwAUI.Diagnostics.Protocol;

/// <summary>
/// HotReload 域：经由 DevTools JSON-RPC 2.0 通道（如移动端的 <c>UseRemoteDevTools()</c> + <c>adb forward</c>）
/// 查询热重载能力并推送样式补丁、组件热替换补丁（纯 IL + Portable PDB）与元数据更新通知。
/// 数据源是 <see cref="DevToolsTarget.HotReload"/>。
/// </summary>
public sealed class HotReloadDevToolsDomain : DevToolsDomain
{
    internal HotReloadDevToolsDomain() : base("HotReload") { }

    protected override void RegisterMethods(DevToolsMethodTable methods)
    {
        InspectionProtocol.Add(methods, "getStatus", GetStatus);
        InspectionProtocol.Add(methods, "applyStylePatch", ApplyStylePatch);
        InspectionProtocol.Add(methods, "applyComponentPatch", ApplyComponentPatch);
        InspectionProtocol.Add(methods, "notifyMetadataUpdate", NotifyMetadataUpdate);
    }

    static JsonValue? GetStatus(DevToolsCallContext ctx)
    {
        var inspector = InspectionProtocol.RequireHotReload(ctx);
        HotReloadStatusInfo status = inspector.GetStatus();
        return new JsonObject
        {
            ["enabled"] = status.Enabled,
            ["dynamicCodeSupported"] = status.DynamicCodeSupported,
            ["patchCount"] = status.PatchCount,
            ["metadataUpdateCount"] = status.MetadataUpdateCount,
            ["activeRoots"] = status.ActiveRoots,
        };
    }

    static JsonValue? ApplyStylePatch(DevToolsCallContext ctx)
    {
        var inspector = InspectionProtocol.RequireHotReload(ctx);
        string key = ctx.GetOptionalString("key") ?? "hotreload";
        string css = ctx.GetString("css");
        bool isAppStyleSheet = ctx.GetBoolean("isAppStyleSheet", false);
        string? componentTypeName = ctx.GetOptionalString("componentTypeName");
        bool isGlobalComponentStyle = ctx.GetBoolean("isGlobalComponentStyle", false);

        HotReloadPatchResult result = inspector.ApplyStylePatch(
            key,
            css,
            isAppStyleSheet,
            componentTypeName,
            isGlobalComponentStyle);
        return PatchResultJson(result);
    }

    static JsonValue? ApplyComponentPatch(DevToolsCallContext ctx)
    {
        var inspector = InspectionProtocol.RequireHotReload(ctx);
        string targetTypeName = ctx.GetString("targetTypeName");
        string patchId = ctx.GetOptionalString("patchId") ?? Guid.NewGuid().ToString("N");
        string dllBase64 = ctx.GetString("dllBase64");
        string? pdbBase64 = ctx.GetOptionalString("pdbBase64");
        string? scopedCss = ctx.GetOptionalString("scopedCss");
        string? globalCss = ctx.GetOptionalString("globalCss");
        bool overrideStyles = ctx.GetBoolean("overrideStyles", false);

        if (string.IsNullOrWhiteSpace(targetTypeName))
        {
            throw DevToolsProtocolException.InvalidParams(
                "Parameter 'targetTypeName' must not be empty.",
                new JsonObject { ["parameter"] = "targetTypeName" });
        }
        if (string.IsNullOrWhiteSpace(dllBase64))
        {
            throw DevToolsProtocolException.InvalidParams(
                "Parameter 'dllBase64' must not be empty.",
                new JsonObject { ["parameter"] = "dllBase64" });
        }

        byte[] dllBytes = Convert.FromBase64String(dllBase64);
        byte[]? pdbBytes = string.IsNullOrEmpty(pdbBase64) ? null : Convert.FromBase64String(pdbBase64);

        HotReloadPatchResult result = inspector.ApplyComponentPatch(
            targetTypeName,
            patchId,
            dllBytes,
            pdbBytes,
            scopedCss,
            globalCss,
            overrideStyles);
        return PatchResultJson(result);
    }

    static JsonValue? NotifyMetadataUpdate(DevToolsCallContext ctx)
    {
        var inspector = InspectionProtocol.RequireHotReload(ctx);
        string? targetTypeName = ctx.GetOptionalString("targetTypeName");
        HotReloadPatchResult result = inspector.NotifyMetadataUpdate(targetTypeName);
        return PatchResultJson(result);
    }

    static JsonObject PatchResultJson(HotReloadPatchResult result)
    {
        var obj = new JsonObject
        {
            ["ok"] = result.Ok,
            ["elapsedMs"] = result.ElapsedMs,
        };
        if (!string.IsNullOrEmpty(result.Error))
            obj["error"] = result.Error;
        return obj;
    }
}
