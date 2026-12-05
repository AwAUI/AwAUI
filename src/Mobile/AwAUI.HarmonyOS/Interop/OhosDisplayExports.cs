using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Platform;

namespace AwAUI.HarmonyOS.Interop;

/// <summary>
/// 供 OpenHarmony NAPI 壳层传递多物理显示器拓扑的 blittable 原生结构体（与 <c>awaui_ohos_napi.cpp</c> 逐字段对齐）。
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct OhosNativeDisplayInfo
{
    public int DisplayId;
    public byte IsPrimary;
    public int PixelWidth;
    public int PixelHeight;
    public double Density;
    public double RefreshRate;
    public float WorkAreaX;
    public float WorkAreaY;
    public float WorkAreaWidth;
    public float WorkAreaHeight;
}

/// <summary>
/// NativeAOT C ABI 导出函数：接收宿主 <c>@ohos.display</c> 多显示器变更事件并同步到 <see cref="OhosPlatform.Screens"/>。
/// </summary>
public static unsafe class OhosDisplayExports
{
    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_displays_changed", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void DisplaysChanged(OhosNativeDisplayInfo* displays, int count)
    {
        if (displays == null || count <= 0)
            return;

        var platform = OhosNativeHost.CurrentPlatform;
        if (platform is null)
            return;

        var list = new OhosDisplayInfo[count];
        for (int i = 0; i < count; i++)
        {
            OhosNativeDisplayInfo native = displays[i];
            Rect workArea = native.WorkAreaWidth > 0f && native.WorkAreaHeight > 0f
                ? new Rect(native.WorkAreaX, native.WorkAreaY, native.WorkAreaWidth, native.WorkAreaHeight)
                : default;
            double refreshRate = native.RefreshRate > 0 && !double.IsNaN(native.RefreshRate) && !double.IsInfinity(native.RefreshRate)
                ? native.RefreshRate
                : 60.0;

            list[i] = new OhosDisplayInfo(
                displayId: native.DisplayId,
                name: string.Empty,
                isPrimary: native.IsPrimary != 0,
                pixelWidth: native.PixelWidth,
                pixelHeight: native.PixelHeight,
                density: native.Density,
                refreshRate: refreshRate,
                workingAreaDip: workArea);
        }

        platform.NotifyDisplaysChanged(list);
    }
}
