using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Graphics;

namespace AwAUI.Platform;

/// <summary>
/// 接收平台原生粘贴事件，例如浏览器在用户粘贴的当次事件中提供的文件。
/// 供 <see cref="TextInputMethod.HandlesClipboardShortcuts"/> 为 true 的后端使用。
/// </summary>
public interface IWindowClipboardEvents
{
    /// <summary>返回 true 时控件已阻止默认粘贴，平台不再向文本客户端插入文本。</summary>
    bool OnPaste(string? text, IReadOnlyList<StorageFile> files);
}

/// <summary>
/// 系统剪贴板（design/04）。接口全异步：Web 上的剪贴板只能异步访问且受权限与用户手势限制；桌面平台的实现通常同步完成并返回已完成的任务。
/// 只在 UI 线程上调用；返回的任务可能在 UI 线程之外完成，调用方自行回到 UI 线程。文本是基线能力；HTML、图片与文件以虚成员追加，
/// 不支持的平台返回 null / false / 空列表。
/// <para>
/// 剪贴板内容来自其他程序，视为不可信：读取的文本长度不超过 <see cref="MaxTextLength"/>（超出时截断，不切开代理对），
/// 实现不得因对方声明的尺寸而无界分配或等待。
/// </para>
/// </summary>
public abstract class Clipboard
{
    /// <summary>读取与写入的文本长度上限（UTF-16 码元，16M）。</summary>
    public const int MaxTextLength = 1 << 24;

    /// <summary>平台是否真正提供这项服务；<see cref="PlatformServices"/> 在平台缺失时返回的占位实现为 false。</summary>
    public virtual bool IsSupported => true;

    /// <summary>读取纯文本；剪贴板为空、没有文本格式、被拒绝或超时时返回 null。</summary>
    public abstract Task<string?> GetTextAsync();

    /// <summary>写入纯文本（替换剪贴板的全部内容）；返回是否成功。超过 <see cref="MaxTextLength"/> 的文本被截断。</summary>
    public abstract Task<bool> SetTextAsync(string text);

    /// <summary>读取 HTML 片段；没有 HTML 格式时返回 null。</summary>
    public virtual Task<string?> GetHtmlAsync() => Task.FromResult<string?>(null);

    /// <summary>写入 HTML 片段（同时保留纯文本回退）；不支持时返回 false。</summary>
    public virtual Task<bool> SetHtmlAsync(string html) => Task.FromResult(false);

    /// <summary>读取图片；没有图片格式或平台不支持时返回 null。调用方负责释放返回的位图。</summary>
    public virtual Task<Bitmap?> GetImageAsync() => Task.FromResult<Bitmap?>(null);

    /// <summary>写入图片；不支持时返回 false。</summary>
    public virtual Task<bool> SetImageAsync(Bitmap image) => Task.FromResult(false);

    /// <summary>读取文件列表；没有文件格式或平台不支持时返回空列表。</summary>
    public virtual Task<IReadOnlyList<StorageFile>> GetFilesAsync() =>
        Task.FromResult<IReadOnlyList<StorageFile>>(Array.Empty<StorageFile>());

    /// <summary>写入文件列表；不支持时返回 false。</summary>
    public virtual Task<bool> SetFilesAsync(IReadOnlyList<StorageFile> files) => Task.FromResult(false);

    /// <summary>清空剪贴板；默认写入空文本。</summary>
    public virtual Task<bool> ClearAsync() => SetTextAsync(string.Empty);

    /// <summary>剪贴板支持的格式。默认只声明文本；支持更多格式的后端覆盖。</summary>
    public virtual ClipboardFormats SupportedFormats => ClipboardFormats.Text;

    /// <summary>读取纯文本；<paramref name="cancellationToken"/> 取消时不再等待。</summary>
    public Task<string?> GetTextAsync(CancellationToken cancellationToken) =>
        cancellationToken.CanBeCanceled ? GetTextAsync().WaitAsync(cancellationToken) : GetTextAsync();

    /// <summary>写入纯文本；<paramref name="cancellationToken"/> 取消时不再等待。</summary>
    public Task<bool> SetTextAsync(string text, CancellationToken cancellationToken) =>
        cancellationToken.CanBeCanceled ? SetTextAsync(text).WaitAsync(cancellationToken) : SetTextAsync(text);

    /// <summary>
    /// 读取应用自定义格式（MIME 风格名称，例如 <c>application/x-myapp-node</c>）。没有该格式或平台不支持时返回 null。
    /// 数据来自其他程序，视为不可信；长度不超过 <see cref="MaxDataLength"/>。
    /// </summary>
    public virtual Task<byte[]?> GetDataAsync(string format) => Task.FromResult<byte[]?>(null);

    /// <summary>
    /// 以自定义格式写入数据，可同时附带纯文本以便其他程序粘贴。成功返回 true；平台不支持自定义格式时返回 false
    /// （检查 <see cref="SupportedFormats"/> 是否含 <see cref="ClipboardFormats.Custom"/>）。
    /// </summary>
    public virtual Task<bool> SetDataAsync(string format, byte[] data, string? text = null) => Task.FromResult(false);

    /// <summary>自定义格式数据的长度上限（64 MiB）。</summary>
    public const int MaxDataLength = 64 << 20;

    /// <summary>校验自定义格式名称：非空、可打印 ASCII、不超过 128 个字符。</summary>
    protected static void ValidateFormat(string format)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(format);
        if (format.Length > 128) throw new ArgumentException("Clipboard format names are limited to 128 characters.", nameof(format));
        foreach (char c in format)
            if (c < 0x21 || c > 0x7e) throw new ArgumentException("Clipboard format names must be printable ASCII without spaces.", nameof(format));
    }

    /// <summary>截断到 <see cref="MaxTextLength"/> 以内且不切开代理对（实现的公共辅助）。</summary>
    public static string LimitLength(string text, int max = MaxTextLength)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));
        if (text.Length <= max) return text;
        int n = Math.Max(0, max);
        if (n > 0 && char.IsHighSurrogate(text[n - 1])) n--;
        return text.Substring(0, n);
    }

    /// <summary>把 CRLF 与单独的 CR 规范为 LF（Windows 剪贴板文本是 CRLF）。</summary>
    public static string NormalizeNewlines(string text)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));
        if (text.IndexOf('\r') < 0) return text;
        var sb = new System.Text.StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r')
            {
                sb.Append('\n');
                if (i + 1 < text.Length && text[i + 1] == '\n') i++;
            }
            else sb.Append(c);
        }
        return sb.ToString();
    }
}

/// <summary>剪贴板支持的格式。</summary>
[Flags]
public enum ClipboardFormats
{
    None = 0,
    Text = 1,
    Html = 2,
    Image = 4,
    Files = 8,
    /// <summary>应用自定义格式（<see cref="Clipboard.GetDataAsync"/> / <see cref="Clipboard.SetDataAsync"/>）。</summary>
    Custom = 16,
}
