using System;
using System.Collections.Generic;
using System.Diagnostics;
using AwAUI.Win32.Interop;

namespace AwAUI.Win32;

/// <summary>
/// 窗口级 DirectComposition 视觉树宿主（design/60 D101、#351）：
/// 使用 <c>DCompositionCreateDevice2(nullptr, IID_IDCompositionDesktopDevice)</c> 在主 <c>HWND</c> 上建立合成目标
/// （优先 <c>topmost = FALSE</c>；若宿主应用已占用非置顶目标返回 <c>0x88980800</c>，自动回退到 <c>topmost = TRUE</c>），
/// 统一承载三层视觉槽位：<see cref="_backgroundContainerVisual"/>（交换链下方自定义背景）&lt;
/// <see cref="_swapChainVisual"/>（AwAUI 交换链）&lt;
/// <see cref="_overlayContainerVisual"/>（上层合成原生子视图，如 WebView2）。
/// 与 D3D11 设备完全解耦：D3D11 设备丢失、交换链重建或回退到软件 GDI 渲染均不影响已挂载的背景/上层视觉树。
/// </summary>
internal sealed class Win32CompositionHost : IDisposable
{
    IntPtr _device;
    IntPtr _target;
    IntPtr _rootVisual;
    IntPtr _backgroundContainerVisual;
    IntPtr _swapChainVisual;
    IntPtr _overlayContainerVisual;
    IntPtr _roundedClipLayerEffect;
    readonly List<IntPtr> _attachedOverlays = new();
    readonly bool _isTopmostTarget;
    bool _hasAttachedSwapChain;
    bool _disposed;

    Win32CompositionHost(
        IntPtr device,
        IntPtr target,
        IntPtr rootVisual,
        IntPtr backgroundContainerVisual,
        IntPtr swapChainVisual,
        IntPtr overlayContainerVisual,
        bool isTopmostTarget)
    {
        _device = device;
        _target = target;
        _rootVisual = rootVisual;
        _backgroundContainerVisual = backgroundContainerVisual;
        _swapChainVisual = swapChainVisual;
        _overlayContainerVisual = overlayContainerVisual;
        _isTopmostTarget = isTopmostTarget;
    }

    internal bool IsDisposed => _disposed;
    internal bool HasAttachedSwapChain => _hasAttachedSwapChain;
    internal bool IsTopmostTarget => _isTopmostTarget;
    internal IntPtr DesktopDevice => _disposed ? IntPtr.Zero : _device;
    internal IntPtr BackgroundContainerVisual => _disposed ? IntPtr.Zero : _backgroundContainerVisual;

    static void LogDiagnostic(string message)
    {
        string line = "[AwAUI.Win32.DComp] " + message;
        try { Trace.TraceWarning(line); } catch { }
        try { Console.Error.WriteLine(line); } catch { }
    }

    internal static Win32CompositionHost? TryCreate(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !OperatingSystem.IsWindowsVersionAtLeast(10, 0))
            return null;

        IntPtr device = IntPtr.Zero;
        IntPtr target = IntPtr.Zero;
        IntPtr rootVisual = IntPtr.Zero;
        IntPtr backgroundContainerVisual = IntPtr.Zero;
        IntPtr swapChainVisual = IntPtr.Zero;
        IntPtr overlayContainerVisual = IntPtr.Zero;

        try
        {
            Guid iid = Win32DCompIids.IDCompositionDesktopDevice;
            int hr = Win32DComp.DCompositionCreateDevice2(IntPtr.Zero, ref iid, out device);
            if (hr < 0 || device == IntPtr.Zero)
            {
                LogDiagnostic($"DCompositionCreateDevice2 failed for hwnd=0x{hwnd.ToInt64():X} (HRESULT 0x{hr:X8}).");
                return null;
            }

            var targetResult = Win32CompositionHostLogic.TryCreateTargetWithConflictFallback(
                hwnd,
                (bool topmost, out IntPtr createdTarget) => Win32DComp.CreateTargetForHwnd(device, hwnd, topmost, out createdTarget));
            if (targetResult.Diagnostic is not null)
                LogDiagnostic(targetResult.Diagnostic);
            if (!targetResult.Succeeded)
                return null;
            target = targetResult.Target;

            hr = Win32DComp.CreateVisual(device, out rootVisual);
            if (hr < 0 || rootVisual == IntPtr.Zero)
            {
                LogDiagnostic($"CreateVisual(root) failed for hwnd=0x{hwnd.ToInt64():X} (HRESULT 0x{hr:X8}).");
                return null;
            }

            hr = Win32DComp.CreateVisual(device, out backgroundContainerVisual);
            if (hr < 0 || backgroundContainerVisual == IntPtr.Zero)
            {
                LogDiagnostic($"CreateVisual(backgroundContainer) failed for hwnd=0x{hwnd.ToInt64():X} (HRESULT 0x{hr:X8}).");
                return null;
            }

            hr = Win32DComp.CreateVisual(device, out swapChainVisual);
            if (hr < 0 || swapChainVisual == IntPtr.Zero)
            {
                LogDiagnostic($"CreateVisual(swapChain) failed for hwnd=0x{hwnd.ToInt64():X} (HRESULT 0x{hr:X8}).");
                return null;
            }

            hr = Win32DComp.CreateVisual(device, out overlayContainerVisual);
            if (hr < 0 || overlayContainerVisual == IntPtr.Zero)
            {
                LogDiagnostic($"CreateVisual(overlayContainer) failed for hwnd=0x{hwnd.ToInt64():X} (HRESULT 0x{hr:X8}).");
                return null;
            }

            hr = Win32CompositionHostLogic.AssembleRootVisualHierarchy(
                rootVisual,
                backgroundContainerVisual,
                swapChainVisual,
                overlayContainerVisual,
                Win32DComp.VisualAddVisual);
            if (hr < 0)
            {
                LogDiagnostic($"AssembleRootVisualHierarchy failed for hwnd=0x{hwnd.ToInt64():X} (HRESULT 0x{hr:X8}).");
                return null;
            }

            hr = Win32DComp.TargetSetRoot(target, rootVisual);
            if (hr < 0)
            {
                LogDiagnostic($"IDCompositionTarget::SetRoot failed for hwnd=0x{hwnd.ToInt64():X} (HRESULT 0x{hr:X8}).");
                return null;
            }

            hr = Win32DComp.Commit(device);
            if (hr < 0)
            {
                LogDiagnostic($"IDCompositionDevice2::Commit failed for hwnd=0x{hwnd.ToInt64():X} (HRESULT 0x{hr:X8}).");
                return null;
            }

            var host = new Win32CompositionHost(
                device,
                target,
                rootVisual,
                backgroundContainerVisual,
                swapChainVisual,
                overlayContainerVisual,
                targetResult.IsTopmost);
            device = target = rootVisual = backgroundContainerVisual = swapChainVisual = overlayContainerVisual = IntPtr.Zero;
            return host;
        }
        catch (DllNotFoundException ex)
        {
            LogDiagnostic($"DirectComposition unavailable (DllNotFoundException: {ex.Message}).");
            return null;
        }
        catch (EntryPointNotFoundException ex)
        {
            LogDiagnostic($"DirectComposition unavailable (EntryPointNotFoundException: {ex.Message}).");
            return null;
        }
        finally
        {
            if (overlayContainerVisual != IntPtr.Zero) Win32DComp.Release(overlayContainerVisual);
            if (swapChainVisual != IntPtr.Zero) Win32DComp.Release(swapChainVisual);
            if (backgroundContainerVisual != IntPtr.Zero) Win32DComp.Release(backgroundContainerVisual);
            if (rootVisual != IntPtr.Zero) Win32DComp.Release(rootVisual);
            if (target != IntPtr.Zero) Win32DComp.Release(target);
            if (device != IntPtr.Zero) Win32DComp.Release(device);
        }
    }

    internal bool TryAttachBackgroundVisual(IntPtr visual, bool insertAbove = true, IntPtr referenceVisual = default)
    {
        if (_disposed || _device == IntPtr.Zero || _backgroundContainerVisual == IntPtr.Zero || visual == IntPtr.Zero)
            return false;

        int hr = Win32DComp.VisualAddVisual(_backgroundContainerVisual, visual, insertAbove, referenceVisual);
        if (hr < 0)
        {
            LogDiagnostic($"BackgroundContainerVisual::AddVisual failed (HRESULT 0x{hr:X8}).");
            return false;
        }

        hr = Win32DComp.Commit(_device);
        if (hr < 0)
        {
            _ = Win32DComp.VisualRemoveVisual(_backgroundContainerVisual, visual);
            LogDiagnostic($"IDCompositionDevice2::Commit failed after attaching background visual (HRESULT 0x{hr:X8}).");
            return false;
        }

        return true;
    }

    internal bool TryDetachBackgroundVisual(IntPtr visual)
    {
        if (_disposed || _device == IntPtr.Zero || _backgroundContainerVisual == IntPtr.Zero || visual == IntPtr.Zero)
            return false;

        int hr = Win32DComp.VisualRemoveVisual(_backgroundContainerVisual, visual);
        if (hr < 0)
        {
            LogDiagnostic($"BackgroundContainerVisual::RemoveVisual failed (HRESULT 0x{hr:X8}).");
            return false;
        }

        hr = Win32DComp.Commit(_device);
        if (hr < 0)
        {
            LogDiagnostic($"IDCompositionDevice2::Commit failed after detaching background visual (HRESULT 0x{hr:X8}).");
            return false;
        }

        return true;
    }

    internal bool TryAttachSwapChain(IntPtr swapChain)
    {
        if (_disposed || _device == IntPtr.Zero || _swapChainVisual == IntPtr.Zero || swapChain == IntPtr.Zero)
            return false;

        if (Win32DComp.VisualSetContent(_swapChainVisual, swapChain) < 0)
            return false;

        if (Win32DComp.Commit(_device) < 0)
            return false;

        _hasAttachedSwapChain = true;
        return true;
    }

    internal void DetachSwapChain()
    {
        if (_disposed || _device == IntPtr.Zero || _swapChainVisual == IntPtr.Zero)
            return;

        _hasAttachedSwapChain = false;
        _ = Win32DComp.VisualSetContent(_swapChainVisual, IntPtr.Zero);
        _ = Win32DComp.Commit(_device);
    }

    internal bool TryCreateOverlaySlotVisuals(out IntPtr clipVisual, out IntPtr contentVisual, out IntPtr rectClip)
    {
        clipVisual = IntPtr.Zero;
        contentVisual = IntPtr.Zero;
        rectClip = IntPtr.Zero;
        if (_disposed || _device == IntPtr.Zero)
            return false;

        IntPtr clip = IntPtr.Zero;
        IntPtr content = IntPtr.Zero;
        IntPtr rclip = IntPtr.Zero;
        try
        {
            if (Win32DComp.CreateVisual(_device, out clip) < 0 || clip == IntPtr.Zero)
                return false;
            if (Win32DComp.CreateVisual(_device, out content) < 0 || content == IntPtr.Zero)
                return false;
            if (Win32DComp.CreateRectangleClip(_device, out rclip) < 0 || rclip == IntPtr.Zero)
                return false;

            // SOFT 边缘模式使 IDCompositionRectangleClip 的圆角按 GPU 抗锯齿合成（design/60 D104）
            if (Win32DComp.VisualSetBorderMode(clip, Win32DCompConstants.BorderModeSoft) < 0)
                return false;
            _ = Win32DComp.VisualSetBitmapInterpolationMode(clip, Win32DCompConstants.BitmapInterpolationLinear);
            if (Win32DComp.VisualSetClip(clip, rclip) < 0)
                return false;
            if (Win32DComp.VisualAddVisual(clip, content, insertAbove: true, IntPtr.Zero) < 0)
                return false;

            clipVisual = clip;
            contentVisual = content;
            rectClip = rclip;
            clip = content = rclip = IntPtr.Zero;
            return true;
        }
        finally
        {
            if (rclip != IntPtr.Zero) Win32DComp.Release(rclip);
            if (content != IntPtr.Zero) Win32DComp.Release(content);
            if (clip != IntPtr.Zero) Win32DComp.Release(clip);
        }
    }

    internal void ReleaseOverlaySlotVisuals(IntPtr clipVisual, IntPtr contentVisual, IntPtr rectClip)
    {
        if (!_disposed && _overlayContainerVisual != IntPtr.Zero && clipVisual != IntPtr.Zero)
        {
            if (_attachedOverlays.Remove(clipVisual))
                _ = Win32DComp.VisualRemoveVisual(_overlayContainerVisual, clipVisual);
        }
        if (clipVisual != IntPtr.Zero)
        {
            _ = Win32DComp.VisualRemoveAllVisuals(clipVisual);
            _ = Win32DComp.VisualSetEffect(clipVisual, IntPtr.Zero);
            _ = Win32DComp.VisualSetClip(clipVisual, IntPtr.Zero);
        }
        if (contentVisual != IntPtr.Zero)
            _ = Win32DComp.VisualSetContent(contentVisual, IntPtr.Zero);

        if (rectClip != IntPtr.Zero) Win32DComp.Release(rectClip);
        if (contentVisual != IntPtr.Zero) Win32DComp.Release(contentVisual);
        if (clipVisual != IntPtr.Zero) Win32DComp.Release(clipVisual);
    }

    IntPtr EnsureRoundedClipLayerEffect()
    {
        if (_disposed || _device == IntPtr.Zero) return IntPtr.Zero;
        if (_roundedClipLayerEffect != IntPtr.Zero) return _roundedClipLayerEffect;
        if (Win32DComp.CreateEffectGroup(_device, out IntPtr effect) < 0 || effect == IntPtr.Zero)
            return IntPtr.Zero;
        if (Win32DComp.EffectGroupSetOpacity(effect, Win32DCompConstants.RoundedClipLayerOpacity) < 0)
        {
            Win32DComp.Release(effect);
            return IntPtr.Zero;
        }
        _roundedClipLayerEffect = effect;
        return effect;
    }

    internal void UpdateOverlaySlotGeometry(
        IntPtr clipVisual,
        IntPtr contentVisual,
        IntPtr rectClip,
        in Win32NativeViewLayoutMath.Frames frames,
        ref bool hasRoundedLayerEffect)
    {
        if (_disposed || clipVisual == IntPtr.Zero || contentVisual == IntPtr.Zero || rectClip == IntPtr.Zero)
            return;

        _ = Win32DComp.VisualSetOffsetX(clipVisual, frames.ClipContainer.X);
        _ = Win32DComp.VisualSetOffsetY(clipVisual, frames.ClipContainer.Y);
        _ = Win32DComp.VisualSetOffsetX(contentVisual, frames.ChildInClip.X);
        _ = Win32DComp.VisualSetOffsetY(contentVisual, frames.ChildInClip.Y);

        Win32DComp.RectClipSetFloat(rectClip, Win32DCompVtables.RectangleClip.SetLeftFloat, 0f);
        Win32DComp.RectClipSetFloat(rectClip, Win32DCompVtables.RectangleClip.SetTopFloat, 0f);
        Win32DComp.RectClipSetFloat(rectClip, Win32DCompVtables.RectangleClip.SetRightFloat, frames.ClipContainer.Width);
        Win32DComp.RectClipSetFloat(rectClip, Win32DCompVtables.RectangleClip.SetBottomFloat, frames.ClipContainer.Height);

        var r = frames.RadiiPx;
        Win32DComp.RectClipSetFloat(rectClip, Win32DCompVtables.RectangleClip.SetTopLeftRadiusXFloat, r.TopLeft);
        Win32DComp.RectClipSetFloat(rectClip, Win32DCompVtables.RectangleClip.SetTopLeftRadiusYFloat, r.TopLeft);
        Win32DComp.RectClipSetFloat(rectClip, Win32DCompVtables.RectangleClip.SetTopRightRadiusXFloat, r.TopRight);
        Win32DComp.RectClipSetFloat(rectClip, Win32DCompVtables.RectangleClip.SetTopRightRadiusYFloat, r.TopRight);
        Win32DComp.RectClipSetFloat(rectClip, Win32DCompVtables.RectangleClip.SetBottomLeftRadiusXFloat, r.BottomLeft);
        Win32DComp.RectClipSetFloat(rectClip, Win32DCompVtables.RectangleClip.SetBottomLeftRadiusYFloat, r.BottomLeft);
        Win32DComp.RectClipSetFloat(rectClip, Win32DCompVtables.RectangleClip.SetBottomRightRadiusXFloat, r.BottomRight);
        Win32DComp.RectClipSetFloat(rectClip, Win32DCompVtables.RectangleClip.SetBottomRightRadiusYFloat, r.BottomRight);

        // 仅在存在非零圆角时挂接中间层效果以阻断跨进程子视觉树的 BORDER_MODE_HARD 下推覆盖（Windows 11 DWM 实测），
        // 直角槽位自动摘除效果以保持零拷贝直通合成。
        bool needsRoundedLayer = !r.IsZero;
        if (needsRoundedLayer != hasRoundedLayerEffect)
        {
            if (needsRoundedLayer)
            {
                IntPtr effect = EnsureRoundedClipLayerEffect();
                if (effect != IntPtr.Zero)
                {
                    _ = Win32DComp.VisualSetOpacityMode(clipVisual, Win32DCompConstants.OpacityModeLayer);
                    _ = Win32DComp.VisualSetEffect(clipVisual, effect);
                    hasRoundedLayerEffect = true;
                }
            }
            else
            {
                _ = Win32DComp.VisualSetEffect(clipVisual, IntPtr.Zero);
                _ = Win32DComp.VisualSetOpacityMode(clipVisual, Win32DCompConstants.OpacityModeInherit);
                hasRoundedLayerEffect = false;
            }
        }
    }

    internal void SyncOverlayOrder(IReadOnlyList<IntPtr> orderedVisibleClipVisuals)
    {
        if (_disposed || _overlayContainerVisual == IntPtr.Zero)
            return;

        if (SequenceMatches(_attachedOverlays, orderedVisibleClipVisuals))
            return;

        _ = Win32DComp.VisualRemoveAllVisuals(_overlayContainerVisual);
        _attachedOverlays.Clear();
        IntPtr prev = IntPtr.Zero;
        for (int i = 0; i < orderedVisibleClipVisuals.Count; i++)
        {
            IntPtr visual = orderedVisibleClipVisuals[i];
            if (visual == IntPtr.Zero) continue;
            if (Win32DComp.VisualAddVisual(_overlayContainerVisual, visual, insertAbove: true, prev) >= 0)
            {
                _attachedOverlays.Add(visual);
                prev = visual;
            }
        }
    }

    static bool SequenceMatches(List<IntPtr> current, IReadOnlyList<IntPtr> desired)
    {
        if (current.Count != desired.Count) return false;
        for (int i = 0; i < current.Count; i++)
        {
            if (current[i] != desired[i]) return false;
        }
        return true;
    }

    internal bool TryCommit()
    {
        if (_disposed || _device == IntPtr.Zero) return false;
        int hr = Win32DComp.Commit(_device);
        if (hr < 0)
        {
            LogDiagnostic($"IDCompositionDevice2::Commit failed (HRESULT 0x{hr:X8}).");
            return false;
        }
        return true;
    }

    internal void Commit() => _ = TryCommit();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _hasAttachedSwapChain = false;
        _attachedOverlays.Clear();

        if (_overlayContainerVisual != IntPtr.Zero)
            _ = Win32DComp.VisualRemoveAllVisuals(_overlayContainerVisual);
        if (_backgroundContainerVisual != IntPtr.Zero)
            _ = Win32DComp.VisualRemoveAllVisuals(_backgroundContainerVisual);
        if (_swapChainVisual != IntPtr.Zero)
            _ = Win32DComp.VisualSetContent(_swapChainVisual, IntPtr.Zero);
        if (_rootVisual != IntPtr.Zero)
            _ = Win32DComp.VisualRemoveAllVisuals(_rootVisual);
        if (_target != IntPtr.Zero)
            _ = Win32DComp.TargetSetRoot(_target, IntPtr.Zero);
        if (_device != IntPtr.Zero)
            _ = Win32DComp.Commit(_device);

        if (_roundedClipLayerEffect != IntPtr.Zero) { Win32DComp.Release(_roundedClipLayerEffect); _roundedClipLayerEffect = IntPtr.Zero; }
        if (_overlayContainerVisual != IntPtr.Zero) { Win32DComp.Release(_overlayContainerVisual); _overlayContainerVisual = IntPtr.Zero; }
        if (_swapChainVisual != IntPtr.Zero) { Win32DComp.Release(_swapChainVisual); _swapChainVisual = IntPtr.Zero; }
        if (_backgroundContainerVisual != IntPtr.Zero) { Win32DComp.Release(_backgroundContainerVisual); _backgroundContainerVisual = IntPtr.Zero; }
        if (_rootVisual != IntPtr.Zero) { Win32DComp.Release(_rootVisual); _rootVisual = IntPtr.Zero; }
        if (_target != IntPtr.Zero) { Win32DComp.Release(_target); _target = IntPtr.Zero; }
        if (_device != IntPtr.Zero) { Win32DComp.Release(_device); _device = IntPtr.Zero; }
    }
}
