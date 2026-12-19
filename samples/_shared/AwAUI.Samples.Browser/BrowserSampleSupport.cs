using System;
using System.Runtime.InteropServices.JavaScript;

namespace AwAUI.Samples.Browser;

/// <summary>
/// 浏览器示例头的轻量辅助：读取页面查询参数。字体、渲染器选择（<c>?renderer=software</c>）与挂载都由
/// <c>AwAUI.Browser.App</c> 的 <c>BrowserAppBuilder</c> 负责。
/// </summary>
public static class BrowserSampleSupport
{
    /// <summary>检查查询参数是否包含暗色开关（<c>?dark=1</c> 或 <c>?theme=dark</c>）。</summary>
    public static bool WantsDarkTheme() =>
        HasQueryToken("dark=1") || HasQueryToken("theme=dark");

    static bool HasQueryToken(string token) =>
        GetLocationSearch().IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0;

    static string GetLocationSearch()
    {
        if (!OperatingSystem.IsBrowser()) return "";
        try
        {
            using var location = JSHost.GlobalThis.GetPropertyAsJSObject("location");
            return location?.GetPropertyAsString("search") ?? "";
        }
        catch (Exception)
        {
            return "";
        }
    }
}
