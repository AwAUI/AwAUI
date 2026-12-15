using System.Globalization;

namespace AwAUI.Localization;

/// <summary>找不到翻译键时的处理策略。</summary>
public enum MissingKeyBehavior
{
    /// <summary>返回键本身（默认；gettext 风格以原文为键时即显示原文）。</summary>
    ReturnKey = 0,

    /// <summary>返回带标记的键 <c>[key]</c>，便于在界面上发现遗漏的翻译。</summary>
    ReturnMarkedKey = 1,

    /// <summary>调用 <see cref="LocalizationManager.MissingKeyHandler"/>（未设置时等同 <see cref="ReturnKey"/>）。</summary>
    Custom = 2,
}

/// <summary>自定义缺键处理：返回要显示的文本（可在此记录日志 / 上报）。</summary>
public delegate string MissingKeyHandler(string key, CultureInfo culture);
