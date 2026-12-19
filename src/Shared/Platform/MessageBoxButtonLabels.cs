namespace AwAUI.Platform;

/// <summary>
/// 原生消息框「是 / 否」按钮的内置文字表（纯逻辑，全仓库唯一的一份）。以源码链接方式编进 macOS 与 Android / iOS / HarmonyOS 后端
/// （各自程序集内部类型）：系统字符串表里拿不到本地化「是 / 否」时用它兜底。
/// Android 的 <c>android.R.string.yes / no</c> 在 AOSP 中就是「OK / Cancel」的别名，UIKit 字符串表只有 No 没有 Yes，
/// AppKit 的 Yes / No 在私有字符串表里、不保证每个系统版本都有。
/// </summary>
internal static class MessageBoxButtonLabels
{
    /// <summary>
    /// 按界面语言（<c>zh-Hans</c>、<c>zh_CN</c>、<c>ja</c> 这类标签，取主语言子标签）查内置表，未收录的语言用英文。
    /// </summary>
    public static (string Yes, string No) YesNo(string? language)
    {
        string primary = language ?? "";
        int separator = primary.IndexOfAny(new[] { '-', '_' });
        if (separator >= 0) primary = primary.Substring(0, separator);
        return primary.ToLowerInvariant() switch
        {
            "zh" => ("是", "否"),
            "ja" => ("はい", "いいえ"),
            "ko" => ("예", "아니요"),
            "de" => ("Ja", "Nein"),
            "fr" => ("Oui", "Non"),
            "es" => ("Sí", "No"),
            "it" => ("Sì", "No"),
            "pt" => ("Sim", "Não"),
            "ru" => ("Да", "Нет"),
            _ => ("Yes", "No"),
        };
    }
}
