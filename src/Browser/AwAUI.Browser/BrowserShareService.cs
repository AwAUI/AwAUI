using System;
using System.Threading.Tasks;
using AwAUI.Browser.Interop;
using AwAUI.Platform;

namespace AwAUI.Browser;

/// <summary>
/// Web Share API（<c>navigator.share</c>）：标题、文本与链接。文件不经 Web Share 传递（浏览器端拿不到本地路径），
/// 只有文件的请求返回 false。<see cref="IsSupported"/> 反映浏览器是否提供该 API；调用需要安全上下文和用户手势，
/// 用户取消或浏览器拒绝时返回 false。
/// </summary>
internal sealed class BrowserShareService : IShareService
{
    public bool IsSupported => BrowserInterop.CanShare();

    public async Task<bool> ShareAsync(ShareRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrEmpty(request.Text) && request.Uri is null) return false;
        if (!BrowserInterop.CanShare()) return false;
        int result = await BrowserInterop.Share(request.Title, request.Text, request.Uri?.AbsoluteUri).ConfigureAwait(true);
        return result == 1;
    }
}
