using System;
using AwAUI.Platform;

namespace AwAUI.Win32;

/// <summary>Windows 分享面板的纯逻辑（可在任意系统上单元测试）。</summary>
internal static class Win32ShareLogic
{
    /// <summary>
    /// <c>TypedEventHandler&lt;DataTransferManager, DataRequestedEventArgs&gt;</c> 的 IID。参数化接口的 IID 由签名按 WinRT 规则
    /// （UUID v5 / SHA-1）算出，单元测试按 <see cref="DataRequestedHandlerSignature"/> 重新计算核对。
    /// </summary>
    public static readonly Guid DataRequestedHandlerIid = new("EC6F9CC8-46D0-5E0E-B4D2-7D7773AE37A0");

    public const string DataRequestedHandlerSignature =
        "pinterface({9de1c534-6ae1-11e0-84e1-18a905bcc53f};"
        + "rc(Windows.ApplicationModel.DataTransfer.DataTransferManager;{a5caee9b-8708-49d1-8d36-67d25a8da00c});"
        + "rc(Windows.ApplicationModel.DataTransfer.DataRequestedEventArgs;{cb8ba807-6ac5-43c9-8ac5-9ba232163182}))";

    /// <summary>Windows 分享面板只接收文本和链接；只有文件时不支持。</summary>
    public static bool CanShare(ShareRequest? request) =>
        request is not null && (!string.IsNullOrEmpty(request.Text) || request.Uri is not null);

    /// <summary>
    /// DataPackage 必须有标题，否则分享面板会报「无法分享」。依次取：显式标题、链接主机名、正文第一行（截断）、"Share"。
    /// </summary>
    public static string Title(ShareRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.Title)) return request.Title!.Trim();
        if (request.Uri is { IsAbsoluteUri: true } uri && !string.IsNullOrEmpty(uri.Host)) return uri.Host;
        if (!string.IsNullOrWhiteSpace(request.Text))
        {
            string text = request.Text!.Trim();
            int nl = text.IndexOfAny(new[] { '\r', '\n' });
            if (nl >= 0) text = text.Substring(0, nl).TrimEnd();
            const int Max = 60;
            return text.Length <= Max ? text : text.Substring(0, Max - 1) + "…";
        }
        return "Share";
    }
}
