using System.Collections.Generic;
using AwAUI.Platform;

namespace AwAUI.Browser;

/// <summary><see cref="TextInputOptions"/> 到 DOM 输入提示（lang / inputmode / enterkeyhint）的纯逻辑映射。</summary>
static class TextInputHintsMapping
{
    public static string? FirstLocaleHint(IReadOnlyList<string>? hints) =>
        hints is { Count: > 0 } && !string.IsNullOrWhiteSpace(hints[0]) ? hints[0] : null;

    public static string InputModeFor(in TextInputOptions options)
    {
        if (options.InputMode != TextInputMode.Default)
        {
            return options.InputMode switch
            {
                TextInputMode.None => "none",
                TextInputMode.Decimal => "decimal",
                TextInputMode.Numeric => "numeric",
                TextInputMode.Tel => "tel",
                TextInputMode.Search => "search",
                TextInputMode.Email => "email",
                TextInputMode.Url => "url",
                _ => "text",
            };
        }
        // 多行输入总是用 text（软键盘回车插入换行）；单行按内容类型选择键盘布局
        if (options.Multiline) return "text";
        return options.ContentType switch
        {
            TextInputContentType.Number => "numeric",
            TextInputContentType.Email => "email",
            TextInputContentType.Url => "url",
            TextInputContentType.Search => "search",
            TextInputContentType.Phone => "tel",
            // 密码与普通文本都没有专用的 inputmode：浏览器不会把 textarea 当成密码框
            _ => "text",
        };
    }

    public static string? EnterKeyHintFor(in TextInputOptions options) => options.ReturnKeyType switch
    {
        TextInputReturnKeyType.Done => "done",
        TextInputReturnKeyType.Go => "go",
        TextInputReturnKeyType.Next => "next",
        TextInputReturnKeyType.Previous => "previous",
        TextInputReturnKeyType.Return => "enter",
        TextInputReturnKeyType.Search => "search",
        TextInputReturnKeyType.Send => "send",
        _ => null, // Default：不设置，由浏览器决定
    };
}
