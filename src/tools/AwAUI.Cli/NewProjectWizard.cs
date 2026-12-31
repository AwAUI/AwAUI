using System;
using System.Collections.Generic;
using System.IO;

namespace AwAUI.Cli;

/// <summary>
/// <c>awaui new --interactive</c>（或终端无参执行 <c>awaui new</c>）的交互式项目创建向导：
/// 引导选择项目名、模板类型（桌面、跨端多端、NetWasm 独立浏览器、Mono WebAssembly 等）与常用选项，
/// 最后直接复用 <see cref="NewProjectCommand"/> 生成项目。
/// </summary>
internal static class NewProjectWizard
{
    readonly record struct Choice(string Template, string Label);

    static readonly Choice[] s_templates =
    [
        new("awaui-app", "桌面应用（AwA.Arc + Tailwind v4，推荐）"),
        new("awaui-cross", "跨端多端方案（Desktop / Browser / NetWasm / iOS / Android / HarmonyOS）"),
        new("awaui-netwasm-app", "NetWasm 独立浏览器应用（net10.0-netwasm，无 Mono 运行时）"),
        new("awaui-browser-app", "WebAssembly 浏览器应用（Mono WASM，net10.0-browser）"),
        new("awaui-shadcn", "桌面应用（AwAUI.Shadcn + Tailwind v4 + Lucide）"),
        new("awaui-mvvm", "桌面应用（Fluent + AwAUI.Mvvm）"),
        new("awaui-csharp", "桌面应用（纯 C# 代码优先）"),
        new("awaui-lib", "共享组件库"),
    ];

    public static int Run(
        string? initialName,
        string? initialTemplate,
        string? outputDirectory,
        string? templateRoot,
        bool force,
        Dictionary<string, string> parameters,
        TextReader input,
        TextWriter output,
        TextWriter error)
    {
        output.WriteLine("AwAUI 项目创建向导");
        output.WriteLine("------------------");

        string? name = initialName;
        while (string.IsNullOrWhiteSpace(name) || !NewProjectCommand.IsValidProjectName(name))
        {
            if (!string.IsNullOrWhiteSpace(name))
                error.WriteLine("项目名 '" + name + "' 不是合法的 C# 标识符（字母或下划线开头，仅含字母/数字/下划线）。");
            string? entered = Prompt(input, output, "项目名（例如 MyApp）", defaultValue: null);
            if (entered is null)
            {
                error.WriteLine("awaui: 已取消创建。");
                return CliApplication.ExitFailure;
            }
            name = entered.Trim();
        }

        string template = initialTemplate ?? "";
        if (string.IsNullOrWhiteSpace(template))
        {
            output.WriteLine();
            output.WriteLine("选择项目类型:");
            for (int i = 0; i < s_templates.Length; i++)
                output.WriteLine($"  {i + 1}. {s_templates[i].Template,-20} {s_templates[i].Label}");

            string? choice = Prompt(input, output, "输入序号或模板名", defaultValue: "1");
            if (choice is null)
            {
                error.WriteLine("awaui: 已取消创建。");
                return CliApplication.ExitFailure;
            }
            template = ResolveTemplateChoice(choice.Trim());
        }

        bool isCross = string.Equals(template, "awaui-cross", StringComparison.OrdinalIgnoreCase)
            || string.Equals(template, "awaui-multi", StringComparison.OrdinalIgnoreCase)
            || string.Equals(template, "awaui-cross-platform", StringComparison.OrdinalIgnoreCase);
        bool isNetWasmOnly = string.Equals(template, "awaui-netwasm-app", StringComparison.OrdinalIgnoreCase)
            || string.Equals(template, "awaui-netwasm", StringComparison.OrdinalIgnoreCase);

        if (isCross)
        {
            if (!parameters.ContainsKey("Desktop") && !parameters.ContainsKey("Browser") && !parameters.ContainsKey("NetWasm"))
            {
                string? platforms = Prompt(input, output, "目标平台（逗号分隔：desktop,browser,netwasm,ios,android,harmony 或 all）", "desktop,netwasm");
                if (platforms is null)
                {
                    error.WriteLine("awaui: 已取消创建。");
                    return CliApplication.ExitFailure;
                }
                if (!CliApplication.ApplyPlatformsParameter(platforms, parameters, error))
                    return CliApplication.ExitFailure;
            }

            if (!parameters.ContainsKey("UiStack"))
            {
                string? ui = Prompt(input, output, "UI 组件栈（arc / shadcn / fluent）", "arc");
                if (ui is null) return Cancel(error);
                ui = ui.Trim().ToLowerInvariant();
                if (ui is not ("arc" or "shadcn" or "fluent"))
                {
                    error.WriteLine("awaui: 不支持的组件栈 '" + ui + "'。");
                    return CliApplication.ExitFailure;
                }
                parameters["UiStack"] = ui;
            }

            if (!parameters.ContainsKey("Framework"))
            {
                string? fw = Prompt(input, output, "目标框架（net10.0 / net11.0）", "net10.0");
                if (fw is null) return Cancel(error);
                fw = fw.Trim();
                if (fw is not ("net10.0" or "net11.0"))
                {
                    error.WriteLine("awaui: 不支持的框架 '" + fw + "'。");
                    return CliApplication.ExitFailure;
                }
                parameters["Framework"] = fw;
            }

            if (!parameters.ContainsKey("IncludeDevTools"))
            {
                bool? dt = PromptYesNo(input, output, "Debug 构建启用内置 DevTools", defaultYes: true);
                if (dt is null) return Cancel(error);
                parameters["IncludeDevTools"] = dt.Value ? "true" : "false";
            }
        }
        else
        {
            if (!isNetWasmOnly && !parameters.ContainsKey("Framework"))
            {
                string? fw = Prompt(input, output, "目标框架（net10.0 / net11.0）", "net10.0");
                if (fw is null) return Cancel(error);
                fw = fw.Trim();
                if (fw is not ("net10.0" or "net11.0"))
                {
                    error.WriteLine("awaui: 不支持的框架 '" + fw + "'。");
                    return CliApplication.ExitFailure;
                }
                parameters["Framework"] = fw;
            }

            if (!parameters.ContainsKey("IncludeDevTools")
                && !string.Equals(template, "awaui-lib", StringComparison.OrdinalIgnoreCase))
            {
                bool? dt = PromptYesNo(input, output, "Debug 构建启用内置 DevTools", defaultYes: false);
                if (dt is null) return Cancel(error);
                parameters["IncludeDevTools"] = dt.Value ? "true" : "false";
            }
        }

        string outDir = outputDirectory ?? Environment.CurrentDirectory;
        output.WriteLine();
        int exit = new NewProjectCommand().Execute(
            new NewProjectOptions(
                name,
                outDir,
                template,
                templateRoot,
                force,
                parameters.Count > 0 ? parameters : null),
            output, error);

        if (exit == CliApplication.ExitSuccess)
        {
            output.WriteLine();
            output.WriteLine("下一步:");
            output.WriteLine("  cd " + name);
            if (isNetWasmOnly)
                output.WriteLine("  dotnet run          # 启动本地 NetWasm 开发服务器（http://localhost:5080/）");
            else if (isCross && parameters.TryGetValue("NetWasm", out string? nw) && nw == "true")
                output.WriteLine($"  dotnet run --project src/{name}.NetWasm");
            else
                output.WriteLine("  dotnet run");
        }
        return exit;
    }

    static string ResolveTemplateChoice(string raw)
    {
        if (int.TryParse(raw, out int index) && index >= 1 && index <= s_templates.Length)
            return s_templates[index - 1].Template;
        return raw;
    }

    static string? Prompt(TextReader input, TextWriter output, string label, string? defaultValue)
    {
        output.Write(defaultValue is null ? $"{label}: " : $"{label} [{defaultValue}]: ");
        string? line = input.ReadLine();
        if (line is null) return null;
        return string.IsNullOrWhiteSpace(line) && defaultValue is not null ? defaultValue : line;
    }

    static bool? PromptYesNo(TextReader input, TextWriter output, string label, bool defaultYes)
    {
        string hint = defaultYes ? "Y/n" : "y/N";
        output.Write($"{label} [{hint}]: ");
        string? line = input.ReadLine();
        if (line is null) return null;
        string trimmed = line.Trim().ToLowerInvariant();
        if (trimmed.Length == 0) return defaultYes;
        return trimmed is "y" or "yes" or "1" or "true";
    }

    static int Cancel(TextWriter error)
    {
        error.WriteLine("awaui: 已取消创建。");
        return CliApplication.ExitFailure;
    }
}
