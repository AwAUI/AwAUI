using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.Localization;

/// <summary>
/// 基于字节流的翻译来源（抽象基类）：内容从哪里来交给 <see cref="LocalizationContentProvider"/>，
/// 派生类只需实现 <see cref="Parse"/> 把流解析进目录。JSON / XML / PO 格式包都建立在它之上，
/// 自定义格式（YAML、ARB、CSV、自有二进制）同样只需几十行。
/// </summary>
public abstract class StreamLocalizationSource : LocalizationSource
{
    readonly Action _onContentChanged;

    /// <summary>创建来源。<paramref name="ownsContent"/> 为 true 时释放本来源会一并释放内容提供者。</summary>
    protected StreamLocalizationSource(LocalizationContentProvider content, bool ownsContent = true)
    {
        Content = content ?? throw new ArgumentNullException(nameof(content));
        OwnsContent = ownsContent;
        _onContentChanged = RaiseChanged;
        Content.Changed += _onContentChanged;
    }

    /// <summary>内容提供者。</summary>
    public LocalizationContentProvider Content { get; }

    /// <summary>是否拥有（负责释放）<see cref="Content"/>。</summary>
    public bool OwnsContent { get; }

    /// <inheritdoc />
    public override IReadOnlyList<string> GetAvailableCultures() => Content.GetAvailableCultures();

    /// <inheritdoc />
    public override LocalizationCatalog? Load(CultureInfo culture)
    {
        if (culture is null) throw new ArgumentNullException(nameof(culture));
        using var stream = Content.Open(culture);
        if (stream is null) return null;
        var catalog = new LocalizationCatalog(culture);
        Parse(stream, culture, catalog);
        return catalog;
    }

    /// <inheritdoc />
    public override async ValueTask<LocalizationCatalog?> LoadAsync(CultureInfo culture, CancellationToken cancellationToken = default)
    {
        if (culture is null) throw new ArgumentNullException(nameof(culture));
        var stream = await Content.OpenAsync(culture, cancellationToken).ConfigureAwait(false);
        if (stream is null) return null;
        await using (stream.ConfigureAwait(false))
        {
            Stream input = stream;
            MemoryStream? buffered = null;
            if (stream is not MemoryStream)
            {
                // 网络等慢速流先异步读入内存，解析器保持同步实现
                buffered = new MemoryStream();
                await stream.CopyToAsync(buffered, cancellationToken).ConfigureAwait(false);
                buffered.Position = 0;
                input = buffered;
            }
            using (buffered)
            {
                var catalog = new LocalizationCatalog(culture);
                Parse(input, culture, catalog);
                return catalog;
            }
        }
    }

    /// <summary>把 <paramref name="stream"/> 解析进 <paramref name="catalog"/>。格式错误时抛出 <see cref="FormatException"/>。</summary>
    protected abstract void Parse(Stream stream, CultureInfo culture, LocalizationCatalog catalog);

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Content.Changed -= _onContentChanged;
            if (OwnsContent) Content.Dispose();
        }
        base.Dispose(disposing);
    }
}
