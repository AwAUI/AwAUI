using System.Collections.Generic;
using AwAUI.UI;

namespace AwAUI.Localization;

/// <summary>
/// 本地化文本组件：渲染为 <c>text</c> 元素，内容为 <see cref="TextKey"/> 的翻译；文化切换或来源热重载时自动更新。
/// <code>
/// new LocalizedText { TextKey = "inbox.unread", Count = unread }
/// </code>
/// <c>.awaui</c>：<c>&lt;LocalizedText TextKey="greeting" NamedArgs="@(new Dictionary&lt;string, object?&gt; { ["name"] = user })" /&gt;</c>。
/// <para>
/// 说明：属性名使用 <see cref="TextKey"/> 而非 <c>Key</c>，因为 <see cref="Node.Key"/> 是协调器的同级身份（<c>@key</c>），不能复用。
/// </para>
/// </summary>
public sealed partial class LocalizedText : Component
{
    /// <summary>翻译键。</summary>
    public string? TextKey { get; set; }

    /// <summary>可选的消息上下文（gettext <c>msgctxt</c>），与键组合为 <see cref="LocalizationCatalog.ComposeKey"/>。</summary>
    public string? MessageContext { get; set; }

    /// <summary>位置参数（<c>{0}</c>、<c>{1}</c> ...）。</summary>
    public IReadOnlyList<object?>? Args { get; set; }

    /// <summary>命名参数（<c>{name}</c>）。</summary>
    public IReadOnlyDictionary<string, object?>? NamedArgs { get; set; }

    /// <summary>复数数量：设置后按复数条目选择形式，模板中的 <c>{count}</c> 亦解析为它。</summary>
    public object? Count { get; set; }

    /// <summary>找不到翻译时使用的默认模板（同样参与插值）；为 null 时按管理器的缺键策略处理。</summary>
    public string? Default { get; set; }

    /// <summary>显式指定的管理器；为 null 时使用最近的 <see cref="LocalizationProvider"/> 或 <see cref="LocalizationManager.Default"/>。</summary>
    public LocalizationManager? Manager { get; set; }

    /// <summary>元素 id。</summary>
    public string? Id { get; set; }

    /// <summary>元素 class。</summary>
    public ClassValue Class { get; set; }

    /// <summary>元素内联样式。</summary>
    public StyleValue Style { get; set; }

    /// <inheritdoc />
    protected override Node Build()
    {
        var manager = Manager ?? LocalizationComponentExtensions.Resolve(this);
        string text;
        if (string.IsNullOrEmpty(TextKey))
        {
            text = Default is null ? string.Empty : manager.Formatter.Format(Default, manager.Culture, new LocalizationArguments(Args, NamedArgs, Count));
        }
        else
        {
            var key = LocalizationCatalog.ComposeKey(MessageContext, TextKey!);
            text = manager.Format(key, Default, new LocalizationArguments(Args, NamedArgs, Count));
        }
        return new UI.Text(text) { Id = Id, Class = Class, Style = Style };
    }
}
