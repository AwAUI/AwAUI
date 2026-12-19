using System;

namespace AwAUI.Platform;

/// <summary>
/// 桌面分享共用的文本规则（纯逻辑）。以源码链接方式编进 Win32 与 Linux 后端（各自程序集内部类型），
/// 保证 Windows 分享面板标题与 Linux 邮件主题的回退顺序一致。
/// </summary>
internal static class ShareRequestText
{
    /// <summary>正文首行作为标题时的最大长度（含省略号）。</summary>
    public const int MaxTitleLength = 60;

    /// <summary>默认标题。</summary>
    public const string DefaultTitle = "Share";

    /// <summary>依次取：显式标题、链接主机名、正文第一行（截断）、<see cref="DefaultTitle"/>。</summary>
    public static string Title(ShareRequest request) => TitleOrNull(request) ?? DefaultTitle;

    /// <summary>同 <see cref="Title"/>，但没有可用文本时返回 null，供调用方追加自己的回退（如附件文件名）。</summary>
    public static string? TitleOrNull(ShareRequest request)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        if (!string.IsNullOrWhiteSpace(request.Title)) return request.Title!.Trim();
        if (request.Uri is { IsAbsoluteUri: true } uri && !string.IsNullOrEmpty(uri.Host)) return uri.Host;
        if (!string.IsNullOrWhiteSpace(request.Text))
        {
            string text = request.Text!.Trim();
            int nl = text.IndexOfAny(new[] { '\r', '\n' });
            if (nl >= 0) text = text.Substring(0, nl).TrimEnd();
            return text.Length <= MaxTitleLength ? text : text.Substring(0, MaxTitleLength - 1) + "…";
        }
        return null;
    }
}
