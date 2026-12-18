using System;

namespace AwAUI.UI;

/// <summary>
/// 框架统一识别的启动约定（命令行参数与环境变量）。应用不需要自己解析这些参数：
/// <list type="bullet">
/// <item><c>--software</c> 或 <c>AWAUI_RENDERER=software</c>：强制使用软件渲染（驱动问题时的应急开关）。</item>
/// <item><c>--devtools</c> 或 <c>AWAUI_DEVTOOLS=open</c>：DevTools 面板挂载后立即打开。</item>
/// </list>
/// </summary>
public static class AppLaunchOptions
{
    /// <summary>强制软件渲染的命令行参数。</summary>
    public const string SoftwareRendererArgument = "--software";

    /// <summary>启动时打开 DevTools 面板的命令行参数。</summary>
    public const string DevToolsArgument = "--devtools";

    /// <summary>选择渲染后端的环境变量；值为 <c>software</c> 时强制软件渲染。</summary>
    public const string RendererEnvironmentVariable = "AWAUI_RENDERER";

    /// <summary>值为 <c>open</c>、<c>1</c> 或 <c>true</c> 时，DevTools 面板挂载后立即打开。</summary>
    public const string DevToolsEnvironmentVariable = "AWAUI_DEVTOOLS";

    /// <summary>是否通过命令行或环境变量要求软件渲染。</summary>
    public static bool SoftwareRendererRequested =>
        HasArgument(SoftwareRendererArgument)
        || string.Equals(ReadEnvironment(RendererEnvironmentVariable), "software", StringComparison.OrdinalIgnoreCase);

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
