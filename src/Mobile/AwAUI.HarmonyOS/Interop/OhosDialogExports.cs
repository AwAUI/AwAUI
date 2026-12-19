using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AwAUI.HarmonyOS.Interop;

/// <summary>NativeAOT C ABI 导出函数：接收 ArkTS 原生消息框（<c>promptAction.showDialog</c>）的结果。</summary>
public static class OhosDialogExports
{
    /// <summary>
    /// 消息框关闭时由 ArkTS / NAPI 壳层调用：<paramref name="buttonIndex"/> 为请求 JSON 中 <c>buttons</c> 的下标，
    /// -1 表示被返回手势 / 点遮罩关闭。已派发返回 1；请求未知或已取消返回 0。
    /// </summary>
    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_message_box_result", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static byte MessageBoxClosed(int requestId, int buttonIndex) =>
        OhosNativeHost.CurrentPlatform?.DialogService.HandleResult(requestId, buttonIndex) == true ? (byte)1 : (byte)0;
}
