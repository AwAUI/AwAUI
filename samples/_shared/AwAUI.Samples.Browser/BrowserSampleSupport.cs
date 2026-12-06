using System;
using System.IO;
using System.Runtime.InteropServices.JavaScript;
using AwAUI.Text;

namespace AwAUI.Samples.Browser;

/// <summary>
/// 浏览器示例头的轻量辅助：为 WASM 提供随附字体集合，并读取页面查询参数（例如 <c>?renderer=software</c>）。
/// </summary>
public static class BrowserSampleSupport
{
    const string FontResourceName = "AwAUI.Samples.Browser.NotoSans-Regular.ttf";
    static readonly string[] GenericFamilies = ["sans-serif", "system-ui", "ui-sans-serif", "serif", "monospace", "ui-monospace"];

    /// <summary>创建注册了内嵌 Noto Sans 的文本引擎（WebAssembly 无法枚举操作系统字体目录）。</summary>
    public static TextEngine CreateTextEngine()
    {
        var fonts = new FontCollection();
        using var stream = typeof(BrowserSampleSupport).Assembly.GetManifestResourceStream(FontResourceName)
            ?? throw new InvalidOperationException("Missing embedded font resource: " + FontResourceName);
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        fonts.Register(bytes);
        foreach (string family in GenericFamilies)
            fonts.SetGenericFamily(family, "Noto Sans");
        return new DefaultTextEngine(fonts);
    }

    /// <summary>检查当前页面是否应使用 WebGL2 渲染器；默认启用，可用 <c>?renderer=software</c> 回退软件渲染。</summary>
    public static bool WantsWebGL() =>
        !HasQueryToken("renderer=software") && !HasQueryToken("renderer=canvas");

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
