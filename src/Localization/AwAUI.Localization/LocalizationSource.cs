using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.Localization;

/// <summary>
/// 翻译数据来源（抽象基类，开放给用户自行扩展：数据库、远程 API、YAML、ARB 或自有二进制格式）。
/// <para>
/// <see cref="LocalizationManager"/> 按回退链（如 <c>zh-Hans-CN → zh-Hans → zh → en</c>）逐个文化调用 <see cref="Load"/>，
/// 因此实现只需返回「恰好该文化」的目录；没有该文化的数据时返回 null。
/// </para>
/// <para>
/// 基于文件 / 流的格式请派生 <see cref="StreamLocalizationSource"/>（只需实现解析），内存数据可用 <see cref="DictionaryLocalizationSource"/>。
/// </para>
/// </summary>
public abstract class LocalizationSource : IDisposable
{
    /// <summary>
    /// 数据变化（文件热重载、远程配置推送）时触发；<see cref="LocalizationManager"/> 收到后丢弃缓存并让界面重新渲染。
    /// 可以在任意线程触发。
    /// </summary>
    public event Action? Changed;

    /// <summary>可选的名称（诊断用）。</summary>
    public string? Name { get; set; }

    /// <summary>本来源提供的文化名称列表（如 <c>"en"</c>、<c>"zh-Hans"</c>）；无法枚举时返回空列表。</summary>
    public abstract IReadOnlyList<string> GetAvailableCultures();

    /// <summary>同步加载恰好 <paramref name="culture"/> 的目录；没有该文化的数据时返回 null。必须线程安全。</summary>
    public abstract LocalizationCatalog? Load(CultureInfo culture);

    /// <summary>
    /// 异步加载（默认转发同步 <see cref="Load"/>）。远程 / 数据库来源重写本方法；
    /// <see cref="LocalizationManager.SetCultureAsync"/> 与 <see cref="LocalizationManager.PreloadAsync"/> 会优先使用它。
    /// </summary>
    public virtual ValueTask<LocalizationCatalog?> LoadAsync(CultureInfo culture, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested) return ValueTask.FromCanceled<LocalizationCatalog?>(cancellationToken);
        return new ValueTask<LocalizationCatalog?>(Load(culture));
    }

    /// <summary>触发 <see cref="Changed"/>（派生类在数据更新后调用）。</summary>
    protected void RaiseChanged() => Changed?.Invoke();

    /// <summary>释放资源（文件监视器等）。</summary>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>派生类释放资源。</summary>
    protected virtual void Dispose(bool disposing) { }

    /// <inheritdoc />
    public override string ToString() => Name ?? GetType().Name;

    /// <summary>
    /// 规范化文化名称：下划线转连字符（<c>zh_CN → zh-CN</c>），去掉首尾空白。供实现匹配文件名 / 字典键时使用。
    /// </summary>
    public static string NormalizeCultureName(string? name) => (name ?? string.Empty).Trim().Replace('_', '-');
}
