using System;
using AwAUI.Win32.Interop;

namespace AwAUI.Win32;

/// <summary>
/// 窗口级 DirectComposition 合成宿主的公开互操作句柄（NativeAOT 友好，借用引用，生命周期由 <see cref="Win32Window"/> 管理）。
/// 调用方若需跨窗口生命周期持久保存原始 COM 指针，须自行按 COM 规则调用 <c>AddRef</c> / <c>Release</c>。
/// </summary>
public readonly struct Win32CompositionHostHandles : IEquatable<Win32CompositionHostHandles>
{
    public Win32CompositionHostHandles(IntPtr desktopDevice, IntPtr backgroundContainerVisual, bool isTopmostTarget)
    {
        DesktopDevice = desktopDevice;
        BackgroundContainerVisual = backgroundContainerVisual;
        IsTopmostTarget = isTopmostTarget;
    }

    /// <summary>窗口级 <c>IDCompositionDesktopDevice*</c> 借用指针；窗口销毁前有效。</summary>
    public IntPtr DesktopDevice { get; }

    /// <summary>
    /// 位于 AwAUI 交换链视觉节点下方的容器 <c>IDCompositionVisual*</c> 借用指针
    /// （视觉树顺序：<c>BackgroundContainerVisual &lt; SwapChainVisual &lt; OverlayContainerVisual</c>）。
    /// </summary>
    public IntPtr BackgroundContainerVisual { get; }

    /// <summary>
    /// 当前窗口级 DirectComposition 目标是否因 <c>topmost = false</c> 已被占用（<c>0x88980800</c>）而自动回退到 <c>topmost = true</c>。
    /// </summary>
    public bool IsTopmostTarget { get; }

    /// <summary>是否持有有效的设备与背景容器视觉指针。</summary>
    public bool IsValid => DesktopDevice != IntPtr.Zero && BackgroundContainerVisual != IntPtr.Zero;

    public bool Equals(Win32CompositionHostHandles other) =>
        DesktopDevice == other.DesktopDevice
        && BackgroundContainerVisual == other.BackgroundContainerVisual
        && IsTopmostTarget == other.IsTopmostTarget;

    public override bool Equals(object? obj) => obj is Win32CompositionHostHandles other && Equals(other);

    public override int GetHashCode() =>
        unchecked(((DesktopDevice.GetHashCode() * 397) ^ BackgroundContainerVisual.GetHashCode()) * 397 ^ IsTopmostTarget.GetHashCode());

    public static bool operator ==(Win32CompositionHostHandles left, Win32CompositionHostHandles right) => left.Equals(right);
    public static bool operator !=(Win32CompositionHostHandles left, Win32CompositionHostHandles right) => !left.Equals(right);
}

internal delegate int TryCreateDCompTargetCallback(bool topmost, out IntPtr target);

internal delegate int AddDCompVisualCallback(IntPtr parent, IntPtr visual, bool insertAbove, IntPtr referenceVisual);

internal readonly struct Win32DCompTargetCreationResult
{
    public Win32DCompTargetCreationResult(
        IntPtr target,
        bool isTopmost,
        int hresult,
        bool retriedWithTopmost,
        string? diagnostic)
    {
        Target = target;
        IsTopmost = isTopmost;
        HResult = hresult;
        RetriedWithTopmost = retriedWithTopmost;
        Diagnostic = diagnostic;
    }

    public IntPtr Target { get; }
    public bool IsTopmost { get; }
    public int HResult { get; }
    public bool RetriedWithTopmost { get; }
    public string? Diagnostic { get; }
    public bool Succeeded => HResult >= 0 && Target != IntPtr.Zero;
}

/// <summary>
/// <c>Win32CompositionHost</c> 的纯逻辑辅助（置于 <c>Input/</c> 目录，可在任意平台上单元测试）：
/// 封装 <c>CreateTargetForHwnd</c> 冲突检测与 <c>topmost = true</c> 自动回退（#351），以及根视觉树三层挂载顺序。
/// </summary>
internal static class Win32CompositionHostLogic
{
    /// <summary>
    /// 优先创建 <c>topmost = false</c> 合成目标；若返回 <c>0x88980800 (DCOMPOSITION_ERROR_WINDOW_ALREADY_COMPOSED)</c>
    /// （说明宿主应用已在该 HWND 上先挂载了非置顶背景合成目标，如 WinComp <c>HostBackdropBrush</c>），
    /// 则输出诊断信息并自动改试 <c>topmost = true</c>，让 AwAUI 整棵视觉树干净叠放于其上方。
    /// 其它 HRESULT 不重试并直接产出带精确错误码的诊断消息。
    /// </summary>
    public static Win32DCompTargetCreationResult TryCreateTargetWithConflictFallback(
        IntPtr hwnd,
        TryCreateDCompTargetCallback createTarget)
    {
        int hr = createTarget(topmost: false, out IntPtr target);
        if (hr >= 0 && target != IntPtr.Zero)
            return new Win32DCompTargetCreationResult(target, isTopmost: false, hr, retriedWithTopmost: false, diagnostic: null);

        if (hr == Win32DCompConstants.DCompositionErrorWindowAlreadyComposed)
        {
            int retryHr = createTarget(topmost: true, out IntPtr retryTarget);
            if (retryHr >= 0 && retryTarget != IntPtr.Zero)
            {
                return new Win32DCompTargetCreationResult(
                    retryTarget,
                    isTopmost: true,
                    retryHr,
                    retriedWithTopmost: true,
                    diagnostic: $"CreateTargetForHwnd(hwnd=0x{hwnd.ToInt64():X}, topmost=false) returned 0x{hr:X8} (DCOMPOSITION_ERROR_WINDOW_ALREADY_COMPOSED); retrying with topmost=true succeeded so AwAUI composes above the existing non-topmost target.");
            }

            string retryDetail = retryHr >= 0
                ? $"returned null target (HRESULT 0x{retryHr:X8})"
                : $"failed with HRESULT 0x{retryHr:X8}";
            return new Win32DCompTargetCreationResult(
                IntPtr.Zero,
                isTopmost: true,
                retryHr,
                retriedWithTopmost: true,
                diagnostic: $"CreateTargetForHwnd(hwnd=0x{hwnd.ToInt64():X}, topmost=false) returned 0x{hr:X8} (DCOMPOSITION_ERROR_WINDOW_ALREADY_COMPOSED), and topmost=true fallback {retryDetail}.");
        }

        string detail = hr >= 0
            ? $"returned null target (HRESULT 0x{hr:X8})"
            : $"failed with HRESULT 0x{hr:X8}";
        return new Win32DCompTargetCreationResult(
            IntPtr.Zero,
            isTopmost: false,
            hr,
            retriedWithTopmost: false,
            diagnostic: $"CreateTargetForHwnd(hwnd=0x{hwnd.ToInt64():X}, topmost=false) {detail}.");
    }

    /// <summary>
    /// 按严格自底向上顺序挂载根视觉树：
    /// <c>RootVisual -> [BackgroundContainerVisual, SwapChainVisual, OverlayContainerVisual]</c>。
    /// </summary>
    public static int AssembleRootVisualHierarchy(
        IntPtr rootVisual,
        IntPtr backgroundContainerVisual,
        IntPtr swapChainVisual,
        IntPtr overlayContainerVisual,
        AddDCompVisualCallback addVisual)
    {
        int hr = addVisual(rootVisual, backgroundContainerVisual, insertAbove: true, IntPtr.Zero);
        if (hr < 0) return hr;

        hr = addVisual(rootVisual, swapChainVisual, insertAbove: true, backgroundContainerVisual);
        if (hr < 0) return hr;

        return addVisual(rootVisual, overlayContainerVisual, insertAbove: true, swapChainVisual);
    }
}
