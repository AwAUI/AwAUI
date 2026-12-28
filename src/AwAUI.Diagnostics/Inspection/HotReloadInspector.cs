using System;
using AwAUI.Diagnostics.Protocol;

namespace AwAUI.Diagnostics.Inspection;

/// <summary>
/// 运行时热重载能力与计数快照（<c>HotReload.getStatus</c>）。
/// </summary>
public sealed class HotReloadStatusInfo
{
    public HotReloadStatusInfo(
        bool enabled,
        bool dynamicCodeSupported,
        long patchCount,
        long metadataUpdateCount,
        int activeRoots)
    {
        Enabled = enabled;
        DynamicCodeSupported = dynamicCodeSupported;
        PatchCount = patchCount;
        MetadataUpdateCount = metadataUpdateCount;
        ActiveRoots = activeRoots;
    }

    /// <summary>当前进程是否已启用 <c>HotReloadFeature</c>。</summary>
    public bool Enabled { get; }

    /// <summary>当前运行时是否支持动态 IL 加载（CoreCLR JIT Debug 为 true；NativeAOT / 静态 AOT 为 false）。</summary>
    public bool DynamicCodeSupported { get; }

    /// <summary>已应用的组件/样式热替换补丁累计版本号。</summary>
    public long PatchCount { get; }

    /// <summary>已处理的元数据更新通知次数。</summary>
    public long MetadataUpdateCount { get; }

    /// <summary>当前挂载接收热重载更新的活跃 <c>UIRoot</c> 数量。</summary>
    public int ActiveRoots { get; }
}

/// <summary>
/// 单次热重载补丁应用的结果（<c>HotReload.applyStylePatch</c> / <c>applyComponentPatch</c> / <c>notifyMetadataUpdate</c>）。
/// </summary>
public sealed class HotReloadPatchResult
{
    public HotReloadPatchResult(bool ok, long elapsedMs, string? error = null)
    {
        Ok = ok;
        ElapsedMs = elapsedMs;
        Error = error;
    }

    public bool Ok { get; }
    public long ElapsedMs { get; }
    public string? Error { get; }
}

/// <summary>
/// 远程热重载接缝：<c>HotReload</c> 域的数据与执行源。UI 层实现派生类并赋给 <see cref="DevToolsTarget.HotReload"/>，
/// 使通过 <c>UseRemoteDevTools()</c> 暴露的移动端（如 Android CoreCLR Debug）与远程设备无需 <c>DOTNET_STARTUP_HOOKS</c>
/// 即可经同一条 DevTools WebSocket 通道接收样式与组件热替换补丁。
/// </summary>
public abstract class HotReloadInspector
{
    internal DevToolsTarget? Owner;

    /// <summary>所属目标（赋给 <see cref="DevToolsTarget.HotReload"/> 后设置）。</summary>
    public DevToolsTarget? Target => Owner;

    /// <summary>读取当前热重载启用状态、动态代码支持能力与统计计数。</summary>
    public abstract HotReloadStatusInfo GetStatus();

    /// <summary>应用全局样式表、应用样式表或单个组件的作用域/全局样式补丁，保留活体组件状态。</summary>
    public abstract HotReloadPatchResult ApplyStylePatch(
        string key,
        string css,
        bool isAppStyleSheet = false,
        string? componentTypeName = null,
        bool isGlobalComponentStyle = false);

    /// <summary>加载纯 IL 组件热替换补丁程序集（及可选 Portable PDB）并接管目标组件的 <c>Build()</c>。</summary>
    public abstract HotReloadPatchResult ApplyComponentPatch(
        string targetTypeName,
        string patchId,
        byte[] dllBytes,
        byte[]? pdbBytes,
        string? scopedCss,
        string? globalCss,
        bool overrideStyles);

    /// <summary>通知活跃 UI 根触发元数据热更新重建。</summary>
    public abstract HotReloadPatchResult NotifyMetadataUpdate(string? targetTypeName = null);
}
