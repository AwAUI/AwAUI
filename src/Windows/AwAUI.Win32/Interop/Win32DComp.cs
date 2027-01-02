using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AwAUI.Win32.Interop;

/// <summary>
/// DirectComposition（<c>dcomp.dll</c>，Windows 8.1+）裸 COM vtable 槽位表（design/60 §7.1）：
/// 对照 Windows SDK <c>dcomp.h</c> / <c>win32metadata</c> 逐项核验。
/// 注意 MSVC 对同名重载方法的 vtable 反转规则：<c>float</c> 重载位于 <c>IDCompositionAnimation*</c> 重载之后。
/// </summary>
internal static class Win32DCompVtables
{
    internal static class IUnknown
    {
        public const int QueryInterface = 0;
        public const int AddRef = 1;
        public const int Release = 2;
    }

    /// <summary>IDCompositionDevice2（继承 IUnknown，dcomp.h）。</summary>
    internal static class Device2
    {
        public const int Commit = 3;
        public const int WaitForCommitCompletion = 4;
        public const int GetFrameStatistics = 5;
        public const int CreateVisual = 6;
        public const int CreateEffectGroup = 21;
        public const int CreateRectangleClip = 22;
    }

    /// <summary>IDCompositionDesktopDevice（继承 IDCompositionDevice2，dcomp.h）。</summary>
    internal static class DesktopDevice
    {
        public const int CreateTargetForHwnd = 24;
        public const int CreateSurfaceFromHandle = 25;
        public const int CreateSurfaceFromHwnd = 26;
    }

    /// <summary>IDCompositionTarget（继承 IUnknown，dcomp.h）。</summary>
    internal static class Target
    {
        public const int SetRoot = 3;
    }

    /// <summary>IDCompositionVisual（继承 IUnknown，dcomp.h）。</summary>
    internal static class Visual
    {
        public const int SetOffsetXAnimation = 3;
        public const int SetOffsetXFloat = 4;
        public const int SetOffsetYAnimation = 5;
        public const int SetOffsetYFloat = 6;
        public const int SetTransformObject = 7;
        public const int SetTransformMatrix = 8;
        public const int SetTransformParent = 9;
        public const int SetEffect = 10;
        public const int SetBitmapInterpolationMode = 11;
        public const int SetBorderMode = 12;
        public const int SetClip = 13;
        public const int SetClipRect = 14;
        public const int SetContent = 15;
        public const int AddVisual = 16;
        public const int RemoveVisual = 17;
        public const int RemoveAllVisuals = 18;
        public const int SetCompositeMode = 19;
    }

    /// <summary>IDCompositionVisual2（继承 IDCompositionVisual，dcomp.h）。</summary>
    internal static class Visual2
    {
        public const int SetOpacityMode = 20;
        public const int SetBackFaceVisibility = 21;
    }

    /// <summary>IDCompositionEffectGroup（继承 IDCompositionEffect → IUnknown，dcomp.h）。</summary>
    internal static class EffectGroup
    {
        public const int SetOpacityAnimation = 3;
        public const int SetOpacityFloat = 4;
        public const int SetTransform3D = 5;
    }

    /// <summary>IDCompositionRectangleClip（继承 IDCompositionClip → IUnknown，dcomp.h）。</summary>
    internal static class RectangleClip
    {
        public const int SetLeftFloat = 4;
        public const int SetTopFloat = 6;
        public const int SetRightFloat = 8;
        public const int SetBottomFloat = 10;
        public const int SetTopLeftRadiusXFloat = 12;
        public const int SetTopLeftRadiusYFloat = 14;
        public const int SetTopRightRadiusXFloat = 16;
        public const int SetTopRightRadiusYFloat = 18;
        public const int SetBottomLeftRadiusXFloat = 20;
        public const int SetBottomLeftRadiusYFloat = 22;
        public const int SetBottomRightRadiusXFloat = 24;
        public const int SetBottomRightRadiusYFloat = 26;
    }
}

internal static class Win32DCompIids
{
    public static readonly Guid IDCompositionDevice2 = new("75F6468D-1B8E-447C-9BC6-75FEA80B5B25");
    public static readonly Guid IDCompositionDesktopDevice = new("5F4633FE-1E08-4CB8-8C75-CE24333F5602");
    public static readonly Guid IDCompositionTarget = new("EACDD04C-117E-4E17-88F4-D1B12B0E3D89");
    public static readonly Guid IDCompositionVisual = new("4D93059D-097B-4651-9A60-F0F25116E2F3");
    public static readonly Guid IDCompositionRectangleClip = new("9842AD7D-D9CF-4908-AED7-48B51DA5E7C2");
}

internal static class Win32DCompConstants
{
    public const int BorderModeSoft = 0;
    public const int BorderModeHard = 1;
    public const int BorderModeInherit = -1;

    public const int BitmapInterpolationNearestNeighbor = 0;
    public const int BitmapInterpolationLinear = 1;
    public const int BitmapInterpolationInherit = -1;

    public const int OpacityModeLayer = 0;
    public const int OpacityModeMultiply = 1;
    public const int OpacityModeInherit = -1;

    /// <summary>
    /// <c>DCOMPOSITION_ERROR_WINDOW_ALREADY_COMPOSED</c>：目标 <c>HWND</c> 在同一 <c>topmost</c> 层级已绑定其他 DirectComposition / WinComp 目标。
    /// </summary>
    public const int DCompositionErrorWindowAlreadyComposed = unchecked((int)0x88980800);

    /// <summary>
    /// 触发 DWM 为圆角裁剪子树分配中间合成层、防止跨进程子视觉树（如 Chromium <c>transform_visual_</c> 的
    /// <c>DCOMPOSITION_BORDER_MODE_HARD</c>）覆盖父级 <c>DCOMPOSITION_BORDER_MODE_SOFT</c> 的不透明度阈值。
    /// 在 8-bit UNORM 输出中 <c>round(0.9999 * 255) == 255</c>，不产生可见色偏。
    /// </summary>
    public const float RoundedClipLayerOpacity = 0.9999f;
}

/// <summary>DirectComposition 裸 P/Invoke 与 vtable 调派辅助（零外部依赖，NativeAOT 友好）。</summary>
internal static unsafe class Win32DComp
{
    [DllImport("dcomp.dll", ExactSpelling = true)]
    public static extern int DCompositionCreateDevice2(IntPtr renderingDevice, ref Guid iid, out IntPtr dcompositionDevice);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static IntPtr Slot(IntPtr obj, int slot) => ((IntPtr*)*(IntPtr*)obj)[slot];

    public static void Release(IntPtr obj)
    {
        if (obj == IntPtr.Zero) return;
        ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(obj, Win32DCompVtables.IUnknown.Release))(obj);
    }

    public static int Commit(IntPtr device) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(device, Win32DCompVtables.Device2.Commit))(device);

    public static int CreateVisual(IntPtr device, out IntPtr visual)
    {
        IntPtr value = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(device, Win32DCompVtables.Device2.CreateVisual))(device, &value);
        visual = value;
        return hr;
    }

    public static int CreateEffectGroup(IntPtr device, out IntPtr effectGroup)
    {
        IntPtr value = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(device, Win32DCompVtables.Device2.CreateEffectGroup))(device, &value);
        effectGroup = value;
        return hr;
    }

    public static int EffectGroupSetOpacity(IntPtr effectGroup, float opacity) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, float, int>)Slot(effectGroup, Win32DCompVtables.EffectGroup.SetOpacityFloat))(effectGroup, opacity);

    public static int CreateRectangleClip(IntPtr device, out IntPtr clip)
    {
        IntPtr value = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(device, Win32DCompVtables.Device2.CreateRectangleClip))(device, &value);
        clip = value;
        return hr;
    }

    public static int CreateTargetForHwnd(IntPtr desktopDevice, IntPtr hwnd, bool topmost, out IntPtr target)
    {
        IntPtr value = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, IntPtr*, int>)Slot(desktopDevice, Win32DCompVtables.DesktopDevice.CreateTargetForHwnd))(
            desktopDevice, hwnd, topmost ? 1 : 0, &value);
        target = value;
        return hr;
    }

    public static int TargetSetRoot(IntPtr target, IntPtr visual) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Slot(target, Win32DCompVtables.Target.SetRoot))(target, visual);

    public static int VisualSetOffsetX(IntPtr visual, float offsetX) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, float, int>)Slot(visual, Win32DCompVtables.Visual.SetOffsetXFloat))(visual, offsetX);

    public static int VisualSetOffsetY(IntPtr visual, float offsetY) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, float, int>)Slot(visual, Win32DCompVtables.Visual.SetOffsetYFloat))(visual, offsetY);

    public static int VisualSetEffect(IntPtr visual, IntPtr effect) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Slot(visual, Win32DCompVtables.Visual.SetEffect))(visual, effect);

    public static int VisualSetOpacityMode(IntPtr visual, int mode) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Slot(visual, Win32DCompVtables.Visual2.SetOpacityMode))(visual, mode);

    public static int VisualSetBitmapInterpolationMode(IntPtr visual, int mode) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Slot(visual, Win32DCompVtables.Visual.SetBitmapInterpolationMode))(visual, mode);

    public static int VisualSetBorderMode(IntPtr visual, int mode) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Slot(visual, Win32DCompVtables.Visual.SetBorderMode))(visual, mode);

    public static int VisualSetClip(IntPtr visual, IntPtr clip) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Slot(visual, Win32DCompVtables.Visual.SetClip))(visual, clip);

    public static int VisualSetContent(IntPtr visual, IntPtr content) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Slot(visual, Win32DCompVtables.Visual.SetContent))(visual, content);

    public static int VisualAddVisual(IntPtr parent, IntPtr visual, bool insertAbove, IntPtr referenceVisual) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, IntPtr, int>)Slot(parent, Win32DCompVtables.Visual.AddVisual))(
            parent, visual, insertAbove ? 1 : 0, referenceVisual);

    public static int VisualRemoveVisual(IntPtr parent, IntPtr visual) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Slot(parent, Win32DCompVtables.Visual.RemoveVisual))(parent, visual);

    public static int VisualRemoveAllVisuals(IntPtr parent) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(parent, Win32DCompVtables.Visual.RemoveAllVisuals))(parent);

    public static void RectClipSetFloat(IntPtr clip, int slot, float value) =>
        _ = ((delegate* unmanaged[Stdcall]<IntPtr, float, int>)Slot(clip, slot))(clip, value);
}
