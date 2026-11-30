using System;
using System.IO;

namespace AwAUI.Cli;

/// <summary><c>init</c> 的选项。</summary>
public sealed class InitOptions
{
    public InitOptions(
        string directory,
        string style,
        string cssPath,
        string componentsDirectory,
        string registry,
        bool force,
        bool yes)
    {
        Directory = directory ?? throw new ArgumentNullException(nameof(directory));
        Style = style ?? throw new ArgumentNullException(nameof(style));
        CssPath = cssPath ?? throw new ArgumentNullException(nameof(cssPath));
        ComponentsDirectory = componentsDirectory ?? throw new ArgumentNullException(nameof(componentsDirectory));
        Registry = registry ?? throw new ArgumentNullException(nameof(registry));
        Force = force;
        Yes = yes;
    }

    public string Directory { get; }
    public string Style { get; }
    public string CssPath { get; }
    public string ComponentsDirectory { get; }
    public string Registry { get; }
    public bool Force { get; }
    public bool Yes { get; }
}

/// <summary>
/// <c>awaui init</c>：初始化 AwAUI 项目配置 <c>awaui.json</c> 及默认样式/组件目录脚手架。
/// </summary>
public sealed class InitCommand
{
    const string DefaultCssContent =
        "/* AwAUI Tailwind CSS entry */\n" +
        "@import \"tailwindcss\";\n" +
        "\n" +
        ":root {\n" +
        "  --radius: 0.625rem;\n" +
        "  --background: oklch(1 0 0);\n" +
        "  --foreground: oklch(0.145 0 0);\n" +
        "  --primary: oklch(0.205 0 0);\n" +
        "  --primary-foreground: oklch(0.985 0 0);\n" +
        "  --secondary: oklch(0.97 0 0);\n" +
        "  --secondary-foreground: oklch(0.205 0 0);\n" +
        "  --muted: oklch(0.97 0 0);\n" +
        "  --muted-foreground: oklch(0.556 0 0);\n" +
        "  --accent: oklch(0.97 0 0);\n" +
        "  --accent-foreground: oklch(0.205 0 0);\n" +
        "  --destructive: oklch(0.577 0.245 27.325);\n" +
        "  --border: oklch(0.922 0 0);\n" +
        "  --input: oklch(0.922 0 0);\n" +
        "  --ring: oklch(0.708 0 0);\n" +
        "}\n";

    public int Execute(InitOptions options, TextWriter output, TextWriter error)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (output is null) throw new ArgumentNullException(nameof(output));
        if (error is null) throw new ArgumentNullException(nameof(error));

        string projectDir;
        try
        {
            projectDir = Path.GetFullPath(options.Directory);
        }
        catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
        {
            error.WriteLine("awaui: 无效的目录 '" + options.Directory + "': " + ex.Message);
            return CliApplication.ExitFailure;
        }

        if (File.Exists(projectDir))
        {
            error.WriteLine("awaui: 目标路径是文件而不是目录 '" + projectDir + "'。");
            return CliApplication.ExitFailure;
        }

        string configPath = Path.Combine(projectDir, AwAuiConfig.FileName);
        if (File.Exists(configPath) && !options.Force)
        {
            error.WriteLine("awaui: 配置文件已存在 '" + configPath + "'；使用 --force 覆盖。");
            return CliApplication.ExitFailure;
        }

        var config = new AwAuiConfig
        {
            Schema = AwAuiConfig.DefaultSchema,
            Style = string.IsNullOrWhiteSpace(options.Style) ? AwAuiConfig.DefaultStyle : options.Style,
            Tailwind = new TailwindConfig
            {
                Css = string.IsNullOrWhiteSpace(options.CssPath) ? AwAuiConfig.DefaultCssPath : options.CssPath,
            },
            Aliases = new AliasesConfig
            {
                Components = "Components",
                Ui = string.IsNullOrWhiteSpace(options.ComponentsDirectory)
                    ? AwAuiConfig.DefaultComponentsDirectory
                    : options.ComponentsDirectory,
            },
            Registry = string.IsNullOrWhiteSpace(options.Registry) ? AwAuiConfig.DefaultRegistry : options.Registry,
        };

        try
        {
            Directory.CreateDirectory(projectDir);
            config.Save(configPath);
            output.WriteLine("已写入配置: " + configPath);

            string componentsDir = config.ResolveComponentsDirectory(projectDir);
            if (!Directory.Exists(componentsDir))
            {
                Directory.CreateDirectory(componentsDir);
                output.WriteLine("已创建组件目录: " + componentsDir);
            }

            string cssPath = config.ResolveCssPath(projectDir);
            if (!File.Exists(cssPath) || options.Force)
            {
                string? cssDir = Path.GetDirectoryName(cssPath);
                if (!string.IsNullOrEmpty(cssDir)) Directory.CreateDirectory(cssDir);
                File.WriteAllText(cssPath, DefaultCssContent);
                output.WriteLine("已创建样式入口: " + cssPath);
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException)
        {
            error.WriteLine("awaui: 初始化失败: " + ex.Message);
            return CliApplication.ExitFailure;
        }

        output.WriteLine("AwAUI 项目初始化完成。");
        return CliApplication.ExitSuccess;
    }
}
