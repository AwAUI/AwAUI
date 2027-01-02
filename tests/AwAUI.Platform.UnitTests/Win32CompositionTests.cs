using System;
using System.Collections.Generic;
using AwAUI.Win32;
using AwAUI.Win32.Interop;
using Xunit;

namespace AwAUI.Platform.UnitTests;

public sealed class Win32CompositionTests
{
    [Fact]
    public void DirectComposition_vtable_slots_and_iids_match_windows_sdk_including_msvc_overload_order()
    {
        // IUnknown
        Assert.Equal(0, Win32DCompVtables.IUnknown.QueryInterface);
        Assert.Equal(1, Win32DCompVtables.IUnknown.AddRef);
        Assert.Equal(2, Win32DCompVtables.IUnknown.Release);

        // IDCompositionDevice2 / IDCompositionDesktopDevice
        Assert.Equal(3, Win32DCompVtables.Device2.Commit);
        Assert.Equal(4, Win32DCompVtables.Device2.WaitForCommitCompletion);
        Assert.Equal(5, Win32DCompVtables.Device2.GetFrameStatistics);
        Assert.Equal(6, Win32DCompVtables.Device2.CreateVisual);
        Assert.Equal(21, Win32DCompVtables.Device2.CreateEffectGroup);
        Assert.Equal(22, Win32DCompVtables.Device2.CreateRectangleClip);
        Assert.Equal(24, Win32DCompVtables.DesktopDevice.CreateTargetForHwnd);

        // IDCompositionTarget
        Assert.Equal(3, Win32DCompVtables.Target.SetRoot);

        // IDCompositionVisual / Visual2 / EffectGroup（MSVC 对同名重载按反序排入 vtable：float 在 Animation* 之后，Clip* 在 D2D_RECT_F 之前）
        Assert.Equal(3, Win32DCompVtables.Visual.SetOffsetXAnimation);
        Assert.Equal(4, Win32DCompVtables.Visual.SetOffsetXFloat);
        Assert.Equal(5, Win32DCompVtables.Visual.SetOffsetYAnimation);
        Assert.Equal(6, Win32DCompVtables.Visual.SetOffsetYFloat);
        Assert.Equal(10, Win32DCompVtables.Visual.SetEffect);
        Assert.Equal(11, Win32DCompVtables.Visual.SetBitmapInterpolationMode);
        Assert.Equal(12, Win32DCompVtables.Visual.SetBorderMode);
        Assert.Equal(13, Win32DCompVtables.Visual.SetClip);
        Assert.Equal(14, Win32DCompVtables.Visual.SetClipRect);
        Assert.Equal(15, Win32DCompVtables.Visual.SetContent);
        Assert.Equal(16, Win32DCompVtables.Visual.AddVisual);
        Assert.Equal(17, Win32DCompVtables.Visual.RemoveVisual);
        Assert.Equal(18, Win32DCompVtables.Visual.RemoveAllVisuals);
        Assert.Equal(20, Win32DCompVtables.Visual2.SetOpacityMode);
        Assert.Equal(3, Win32DCompVtables.EffectGroup.SetOpacityAnimation);
        Assert.Equal(4, Win32DCompVtables.EffectGroup.SetOpacityFloat);

        // IDCompositionRectangleClip（全部 float 重载位于偶数槽 4..26）
        Assert.Equal(4, Win32DCompVtables.RectangleClip.SetLeftFloat);
        Assert.Equal(6, Win32DCompVtables.RectangleClip.SetTopFloat);
        Assert.Equal(8, Win32DCompVtables.RectangleClip.SetRightFloat);
        Assert.Equal(10, Win32DCompVtables.RectangleClip.SetBottomFloat);
        Assert.Equal(12, Win32DCompVtables.RectangleClip.SetTopLeftRadiusXFloat);
        Assert.Equal(14, Win32DCompVtables.RectangleClip.SetTopLeftRadiusYFloat);
        Assert.Equal(16, Win32DCompVtables.RectangleClip.SetTopRightRadiusXFloat);
        Assert.Equal(18, Win32DCompVtables.RectangleClip.SetTopRightRadiusYFloat);
        Assert.Equal(20, Win32DCompVtables.RectangleClip.SetBottomLeftRadiusXFloat);
        Assert.Equal(22, Win32DCompVtables.RectangleClip.SetBottomLeftRadiusYFloat);
        Assert.Equal(24, Win32DCompVtables.RectangleClip.SetBottomRightRadiusXFloat);
        Assert.Equal(26, Win32DCompVtables.RectangleClip.SetBottomRightRadiusYFloat);

        // IID 与枚举常量
        Assert.Equal(new Guid("75F6468D-1B8E-447C-9BC6-75FEA80B5B25"), Win32DCompIids.IDCompositionDevice2);
        Assert.Equal(new Guid("5F4633FE-1E08-4CB8-8C75-CE24333F5602"), Win32DCompIids.IDCompositionDesktopDevice);
        Assert.Equal(new Guid("EACDD04C-117E-4E17-88F4-D1B12B0E3D89"), Win32DCompIids.IDCompositionTarget);
        Assert.Equal(new Guid("4D93059D-097B-4651-9A60-F0F25116E2F3"), Win32DCompIids.IDCompositionVisual);
        Assert.Equal(new Guid("9842AD7D-D9CF-4908-AED7-48B51DA5E7C2"), Win32DCompIids.IDCompositionRectangleClip);
        Assert.Equal(0, Win32DCompConstants.BorderModeSoft);
        Assert.Equal(1, Win32DCompConstants.BorderModeHard);
        Assert.Equal(1, Win32DCompConstants.BitmapInterpolationLinear);
        Assert.Equal(0, Win32DCompConstants.OpacityModeLayer);
        Assert.Equal(1, Win32DCompConstants.OpacityModeMultiply);
        Assert.Equal(-1, Win32DCompConstants.OpacityModeInherit);
        Assert.InRange(Win32DCompConstants.RoundedClipLayerOpacity, 0.999f, 0.99999f);
    }

    [Fact]
    public void Composition_mouse_mapping_handles_all_standard_and_double_click_events()
    {
        Assert.True(Win32CompositionMouse.TryMapEventKind(0x0200, false, out uint move));
        Assert.Equal(Win32CompositionMouse.Move, move);

        Assert.True(Win32CompositionMouse.TryMapEventKind(0x0201, false, out uint lDown));
        Assert.Equal(Win32CompositionMouse.LeftDown, lDown);

        Assert.True(Win32CompositionMouse.TryMapEventKind(0x0201, true, out uint lDbl));
        Assert.Equal(Win32CompositionMouse.LeftDoubleClick, lDbl);

        Assert.True(Win32CompositionMouse.TryMapEventKind(0x0204, true, out uint rDbl));
        Assert.Equal(Win32CompositionMouse.RightDoubleClick, rDbl);

        Assert.True(Win32CompositionMouse.TryMapEventKind(0x0207, true, out uint mDbl));
        Assert.Equal(Win32CompositionMouse.MiddleDoubleClick, mDbl);

        Assert.True(Win32CompositionMouse.TryMapEventKind(0x020B, true, out uint xDbl));
        Assert.Equal(Win32CompositionMouse.XDoubleClick, xDbl);

        Assert.True(Win32CompositionMouse.TryMapEventKind(0x020A, false, out uint wheel));
        Assert.Equal(Win32CompositionMouse.Wheel, wheel);

        Assert.True(Win32CompositionMouse.TryMapEventKind(0x020E, false, out uint hWheel));
        Assert.Equal(Win32CompositionMouse.HorizontalWheel, hWheel);

        Assert.True(Win32CompositionMouse.TryMapEventKind(0x02A3, false, out uint leave));
        Assert.Equal(Win32CompositionMouse.Leave, leave);

        Assert.False(Win32CompositionMouse.TryMapEventKind(0x0100, false, out _));
        Assert.Equal(0x004Du, Win32CompositionMouse.ExtractVirtualKeys(new IntPtr(0x0078_004D)));
    }

    [Fact]
    public void Double_click_tracker_synthesizes_double_click_and_resets_for_triple_click()
    {
        var tracker = new Win32CompositionDoubleClickTracker();

        // 首次点击不触发双击
        Assert.False(tracker.RegisterButtonDown(1, 1000, 100, 200, maxTimeMs: 500, maxWidthPx: 4, maxHeightPx: 4));
        // 时间与距离都在阈值内（halfW=2, halfH=2）→ 触发双击
        Assert.True(tracker.RegisterButtonDown(1, 1250, 102, 198, maxTimeMs: 500, maxWidthPx: 4, maxHeightPx: 4));
        // 紧接着第三次点击不重复触发双击（重新作为新序列首次点击）
        Assert.False(tracker.RegisterButtonDown(1, 1350, 102, 198, maxTimeMs: 500, maxWidthPx: 4, maxHeightPx: 4));
        // 第四次点击构成新双击
        Assert.True(tracker.RegisterButtonDown(1, 1500, 102, 198, maxTimeMs: 500, maxWidthPx: 4, maxHeightPx: 4));
    }

    [Fact]
    public void Double_click_tracker_rejects_timeout_distance_mismatch_button_change_and_handles_wraparound()
    {
        var tracker = new Win32CompositionDoubleClickTracker();

        // 超时拒绝
        Assert.False(tracker.RegisterButtonDown(1, 1000, 50, 50, maxTimeMs: 500, maxWidthPx: 4, maxHeightPx: 4));
        Assert.False(tracker.RegisterButtonDown(1, 1600, 50, 50, maxTimeMs: 500, maxWidthPx: 4, maxHeightPx: 4));

        // 距离越界拒绝（halfW=2）
        Assert.False(tracker.RegisterButtonDown(1, 1700, 53, 50, maxTimeMs: 500, maxWidthPx: 4, maxHeightPx: 4));

        // 换键拒绝
        Assert.False(tracker.RegisterButtonDown(2, 1750, 53, 50, maxTimeMs: 500, maxWidthPx: 4, maxHeightPx: 4));

        // Reset 清空状态
        tracker.Reset();
        Assert.False(tracker.RegisterButtonDown(2, 1760, 53, 50, maxTimeMs: 500, maxWidthPx: 4, maxHeightPx: 4));

        // 32 位时间戳回绕（uint.MaxValue → 50）
        tracker.Reset();
        Assert.False(tracker.RegisterButtonDown(1, uint.MaxValue - 100, 10, 10, maxTimeMs: 500, maxWidthPx: 4, maxHeightPx: 4));
        Assert.True(tracker.RegisterButtonDown(1, 50, 10, 10, maxTimeMs: 500, maxWidthPx: 4, maxHeightPx: 4));
    }

    [Fact]
    public void DComp_target_creation_uses_non_topmost_when_available()
    {
        var calls = new List<bool>();
        var fakeTarget = new IntPtr(0x1111);

        var result = Win32CompositionHostLogic.TryCreateTargetWithConflictFallback(
            new IntPtr(0x2222),
            (bool topmost, out IntPtr target) =>
            {
                calls.Add(topmost);
                target = fakeTarget;
                return 0;
            });

        Assert.True(result.Succeeded);
        Assert.Equal(fakeTarget, result.Target);
        Assert.False(result.IsTopmost);
        Assert.False(result.RetriedWithTopmost);
        Assert.Equal(0, result.HResult);
        Assert.Null(result.Diagnostic);
        Assert.Equal([false], calls);
    }

    [Fact]
    public void DComp_target_creation_retries_topmost_true_on_window_already_composed_conflict()
    {
        Assert.Equal(unchecked((int)0x88980800), Win32DCompConstants.DCompositionErrorWindowAlreadyComposed);

        var calls = new List<bool>();
        var fakeTarget = new IntPtr(0x3333);

        var result = Win32CompositionHostLogic.TryCreateTargetWithConflictFallback(
            new IntPtr(0xABCD),
            (bool topmost, out IntPtr target) =>
            {
                calls.Add(topmost);
                if (!topmost)
                {
                    target = IntPtr.Zero;
                    return Win32DCompConstants.DCompositionErrorWindowAlreadyComposed;
                }
                target = fakeTarget;
                return 0;
            });

        Assert.True(result.Succeeded);
        Assert.Equal(fakeTarget, result.Target);
        Assert.True(result.IsTopmost);
        Assert.True(result.RetriedWithTopmost);
        Assert.Equal(0, result.HResult);
        Assert.NotNull(result.Diagnostic);
        Assert.Contains("88980800", result.Diagnostic!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("topmost=true", result.Diagnostic!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal([false, true], calls);
    }

    [Fact]
    public void DComp_target_creation_does_not_retry_topmost_on_non_conflict_error()
    {
        const int eAccessDenied = unchecked((int)0x80070005);
        var calls = new List<bool>();

        var result = Win32CompositionHostLogic.TryCreateTargetWithConflictFallback(
            new IntPtr(0x4444),
            (bool topmost, out IntPtr target) =>
            {
                calls.Add(topmost);
                target = IntPtr.Zero;
                return eAccessDenied;
            });

        Assert.False(result.Succeeded);
        Assert.Equal(IntPtr.Zero, result.Target);
        Assert.False(result.IsTopmost);
        Assert.False(result.RetriedWithTopmost);
        Assert.Equal(eAccessDenied, result.HResult);
        Assert.NotNull(result.Diagnostic);
        Assert.Contains("80070005", result.Diagnostic!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal([false], calls);
    }

    [Fact]
    public void DComp_target_creation_reports_both_hresults_when_non_topmost_and_topmost_both_fail()
    {
        const int eFail = unchecked((int)0x80004005);
        var calls = new List<bool>();

        var result = Win32CompositionHostLogic.TryCreateTargetWithConflictFallback(
            new IntPtr(0x5555),
            (bool topmost, out IntPtr target) =>
            {
                calls.Add(topmost);
                target = IntPtr.Zero;
                return topmost ? eFail : Win32DCompConstants.DCompositionErrorWindowAlreadyComposed;
            });

        Assert.False(result.Succeeded);
        Assert.Equal(IntPtr.Zero, result.Target);
        Assert.True(result.IsTopmost);
        Assert.True(result.RetriedWithTopmost);
        Assert.Equal(eFail, result.HResult);
        Assert.NotNull(result.Diagnostic);
        Assert.Contains("88980800", result.Diagnostic!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("80004005", result.Diagnostic!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal([false, true], calls);
    }

    [Fact]
    public void DComp_root_visual_hierarchy_orders_background_below_swapchain_below_overlay()
    {
        var root = new IntPtr(0x100);
        var background = new IntPtr(0x200);
        var swapChain = new IntPtr(0x300);
        var overlay = new IntPtr(0x400);
        var ops = new List<(IntPtr Parent, IntPtr Child, bool InsertAbove, IntPtr Reference)>();

        int hr = Win32CompositionHostLogic.AssembleRootVisualHierarchy(
            root,
            background,
            swapChain,
            overlay,
            (parent, visual, insertAbove, reference) =>
            {
                ops.Add((parent, visual, insertAbove, reference));
                return 0;
            });

        Assert.Equal(0, hr);
        Assert.Equal(
            [
                (root, background, true, IntPtr.Zero),
                (root, swapChain, true, background),
                (root, overlay, true, swapChain),
            ],
            ops);
    }

    [Fact]
    public void DComp_root_visual_hierarchy_stops_immediately_when_add_visual_fails()
    {
        const int eInvalidArg = unchecked((int)0x80070057);
        var root = new IntPtr(0x100);
        var background = new IntPtr(0x200);
        var swapChain = new IntPtr(0x300);
        var overlay = new IntPtr(0x400);
        int calls = 0;

        int hr = Win32CompositionHostLogic.AssembleRootVisualHierarchy(
            root,
            background,
            swapChain,
            overlay,
            (_, visual, _, _) =>
            {
                calls++;
                return visual == swapChain ? eInvalidArg : 0;
            });

        Assert.Equal(eInvalidArg, hr);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void Composition_host_handles_validate_non_zero_pointers_and_equality()
    {
        var valid = new Win32CompositionHostHandles(new IntPtr(0xA1), new IntPtr(0xB2), isTopmostTarget: true);
        var same = new Win32CompositionHostHandles(new IntPtr(0xA1), new IntPtr(0xB2), isTopmostTarget: true);
        var different = new Win32CompositionHostHandles(new IntPtr(0xA1), new IntPtr(0xB2), isTopmostTarget: false);
        var missingDevice = new Win32CompositionHostHandles(IntPtr.Zero, new IntPtr(0xB2), isTopmostTarget: false);
        var missingBg = new Win32CompositionHostHandles(new IntPtr(0xA1), IntPtr.Zero, isTopmostTarget: false);

        Assert.True(valid.IsValid);
        Assert.True(valid == same);
        Assert.True(valid != different);
        Assert.False(missingDevice.IsValid);
        Assert.False(missingBg.IsValid);
        Assert.False(default(Win32CompositionHostHandles).IsValid);
    }
}
