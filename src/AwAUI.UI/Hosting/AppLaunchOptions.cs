using System;

namespace AwAUI.UI;

/// <summary>
/// 框架统一识别的启动约定（命令行参数与环境变量）。应用不需要自己解析这些参数：
/// <list type="bullet">
/// <item><c>--software</c> 或 <c>AWAUI_RENDERER=software</c>：强制使用软件渲染（驱动问题时的应急开关）。</item>
/// <item><c>--headless</c> 或 <c>AWAUI_PLATFORM=headless</c>：强制使用无窗口离屏后端（搭配软件渲染，用于无桌面环境的控制台 / CI / AI 调试）。</item>
/// <item><c>--devtools</c> 或 <c>AWAUI_DEVTOOLS=open</c>：DevTools 面板挂载后立即打开。浏览器页面用查询参数 <c>?devtools</c>
/// （<c>BrowserAppBuilder</c> 把它转换成 <c>--devtools</c> 启动参数）。</item>
/// </list>
/// </summary>
public static class AppLaunchOptions
{
    /// <summary>强制软件渲染的命令行参数。</summary>
    public const string SoftwareRendererArgument = "--software";

    /// <summary>强制使用无窗口离屏后端的命令行参数。</summary>
    public const string HeadlessArgument = "--headless";

    /// <summary>启动时打开 DevTools 面板的命令行参数。</summary>
    public const string DevToolsArgument = "--devtools";

    /// <summary>浏览器页面地址里要求启动时打开 DevTools 面板的查询参数（<c>?devtools</c>、<c>?devtools=1</c>）。</summary>
    public const string DevToolsQueryParameter = "devtools";

    /// <summary>选择渲染后端的环境变量；值为 <c>software</c> 时强制软件渲染。</summary>
    public const string RendererEnvironmentVariable = "AWAUI_RENDERER";

    /// <summary>选择平台后端的环境变量；值为 <c>headless</c> 时强制使用无窗口离屏后端。</summary>
    public const string PlatformEnvironmentVariable = "AWAUI_PLATFORM";

    /// <summary>值为 <c>open</c>、<c>1</c> 或 <c>true</c> 时，DevTools 面板挂载后立即打开。</summary>
    public const string DevToolsEnvironmentVariable = "AWAUI_DEVTOOLS";

    /// <summary>是否通过命令行或环境变量要求软件渲染。</summary>
    public static bool SoftwareRendererRequested =>
        HasArgument(SoftwareRendererArgument)
        || string.Equals(ReadEnvironment(RendererEnvironmentVariable), "software", StringComparison.OrdinalIgnoreCase);

    /// <summary>是否通过命令行或环境变量要求无窗口离屏后端（<c>--headless</c> 或 <c>AWAUI_PLATFORM=headless</c>）。</summary>
    public static bool HeadlessRequested =>
        HasArgument(HeadlessArgument)
        || string.Equals(ReadEnvironment(PlatformEnvironmentVariable), "headless", StringComparison.OrdinalIgnoreCase);

    /// <summary>是否通过命令行或环境变量要求启动时打开 DevTools 面板。</summary>
    public static bool OpenDevToolsRequested =>
        HasArgument(DevToolsArgument) || IsTruthy(ReadEnvironment(DevToolsEnvironmentVariable));

    /// <summary>进程命令行（不含可执行文件本身）是否包含 <paramref name="argument"/>（区分大小写）。</summary>
    public static bool HasArgument(string argument)
    {
        if (argument is null) throw new ArgumentNullException(nameof(argument));
        string[] args;
        try
        {
            args = Environment.GetCommandLineArgs();
        }
        catch (NotSupportedException)
        {
            return false;
        }
        for (int i = 1; i < args.Length; i++)
        {
            if (string.Equals(args[i], argument, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    /// <summary>
    /// 页面查询串（<c>location.search</c>，可带或不带开头的 <c>?</c>）是否要求打开 DevTools 面板：
    /// 有 <see cref="DevToolsQueryParameter"/> 参数且值为空、<c>1</c>、<c>true</c> 或 <c>open</c>。
    /// </summary>
    public static bool DevToolsRequestedByQuery(string? search)
    {
        if (string.IsNullOrEmpty(search)) return false;
        int start = search![0] == '?' ? 1 : 0;
        while (start < search.Length)
        {
            int end = search.IndexOf('&', start);
            if (end < 0) end = search.Length;
            int eq = search.IndexOf('=', start, end - start);
            int nameEnd = eq < 0 ? end : eq;
            if (string.CompareOrdinal(search, start, DevToolsQueryParameter, 0, DevToolsQueryParameter.Length) == 0
                && nameEnd - start == DevToolsQueryParameter.Length)
            {
                if (eq < 0 || eq + 1 == end) return true;
                string value = search.Substring(eq + 1, end - eq - 1);
                return IsTruthy(value);
            }
            start = end + 1;
        }
        return false;
    }

    static string? ReadEnvironment(string name)
    {
        try
        {
            return Environment.GetEnvironmentVariable(name)?.Trim();
        }
        catch (System.Security.SecurityException)
        {
            return null;
        }
    }

    static bool IsTruthy(string? value) =>
        value is not null
        && (value.Equals("open", StringComparison.OrdinalIgnoreCase)
            || value.Equals("1", StringComparison.Ordinal)
            || value.Equals("true", StringComparison.OrdinalIgnoreCase));
}
