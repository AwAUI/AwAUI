using System.Globalization;

namespace AwAUI.Localization;

/// <summary>
/// 插值引擎（抽象基类，开放自定义）：把翻译模板与参数格式化为最终文本。
/// 默认实现为 <see cref="DefaultLocalizationFormatter"/>；需要 printf 风格（<c>%s</c>）、Fluent 或其他语法时派生本类，
/// 并赋给 <see cref="LocalizationManager.Formatter"/>。
/// </summary>
public abstract class LocalizationFormatter
{
    /// <summary>
    /// 格式化模板。<paramref name="culture"/> 是消息所属语言（决定数字 / 日期格式与复数规则）。
    /// 实现必须线程安全、不抛出因模板错误导致的异常（模板错误应尽量原样输出）。
    /// </summary>
    public abstract string Format(string pattern, CultureInfo culture, in LocalizationArguments arguments);
}
