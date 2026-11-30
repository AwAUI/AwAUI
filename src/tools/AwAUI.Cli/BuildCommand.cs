using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace AwAUI.Cli;

/// <summary><c>build</c> 的选项。</summary>
public sealed class BuildOptions
{
    public BuildOptions(string targetPath, string? configuration, bool noRestore, bool checkOnly)
    {
        TargetPath = targetPath ?? throw new ArgumentNullException(nameof(targetPath));
        Configuration = configuration;
        NoRestore = noRestore;
        CheckOnly = checkOnly;
    }

    public string TargetPath { get; }
    public string? Configuration { get; }
    public bool NoRestore { get; }
    public bool CheckOnly { get; }
}

/// <summary>
/// <c>awaui build</c>：先执行 <c>awaui check</c>（<c>.awaui</c> + CSS 校验），再调用 <c>dotnet build</c>。
/// </summary>
public sealed class BuildCommand
{
    static readonly string[] s_inheritedBuildVariables =
    {
        "MSBUILDENSURESTDOUTFORTASKPROCESSES",
        "MSBUILDUSESERVER",
        "MSBuildExtensionsPath",
        "MSBuildSDKsPath",
        "MSBUILD_EXE_PATH",
        "MSBuildLoadMicrosoftTargetsReadOnly",
        "MSBUILD_NOLOGO",
    };

    public int Execute(BuildOptions options, TextWriter output, TextWriter error)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (output is null) throw new ArgumentNullException(nameof(output));
        if (error is null) throw new ArgumentNullException(nameof(error));

        string fullTarget;
        try
        {
            fullTarget = Path.GetFullPath(options.TargetPath);
        }
        catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
        {
            error.WriteLine("awaui: 无效的路径 '" + options.TargetPath + "': " + ex.Message);
            return CliApplication.ExitFailure;
        }

        string projectDir;
        if (Directory.Exists(fullTarget))
        {
            projectDir = fullTarget;
        }
        else if (File.Exists(fullTarget))
        {
            projectDir = Path.GetDirectoryName(fullTarget) ?? Environment.CurrentDirectory;
        }
        else
        {
            error.WriteLine("awaui: 找不到项目文件或目录 '" + options.TargetPath + "'。");
            return CliApplication.ExitFailure;
        }

        // 1. .awaui 校验
        var awauiFiles = CollectFiles(projectDir, "*.awaui", error);
        if (awauiFiles is null) return CliApplication.ExitFailure;

        if (awauiFiles.Count > 0)
        {
            int checkExit = new CheckCommand().Execute(new CheckOptions(awauiFiles), output, error);
            if (checkExit != CliApplication.ExitSuccess)
                return CliApplication.ExitFailure;
        }

        // 2. CSS 校验
        if (!ValidateCss(projectDir, error))
            return CliApplication.ExitFailure;

        if (options.CheckOnly)
        {
            output.WriteLine("检查通过。");
            return CliApplication.ExitSuccess;
        }

        // 3. 调用 dotnet build
        return RunDotnetBuild(fullTarget, projectDir, options, output, error);
    }

    static bool ValidateCss(string projectDir, TextWriter error)
    {
        AwAuiConfig? config;
        try
        {
            config = AwAuiConfig.TryLoadFromDirectory(projectDir);
        }
        catch (ConfigException ex)
        {
            error.WriteLine("awaui: " + ex.Message);
            return false;
        }

        var cssFiles = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        if (config is not null && !string.IsNullOrWhiteSpace(config.Tailwind.Css))
        {
            string entryCss = config.ResolveCssPath(projectDir);
            if (!File.Exists(entryCss))
            {
                error.WriteLine("awaui: 找不到配置的样式入口文件 '" + entryCss + "'。");
                return false;
            }
            if (seen.Add(entryCss)) cssFiles.Add(entryCss);
        }

        var discovered = CollectFiles(projectDir, "*.css", error);
        if (discovered is null) return false;
        foreach (string file in discovered)
        {
            if (seen.Add(file)) cssFiles.Add(file);
        }

        bool valid = true;
        foreach (string cssFile in cssFiles)
        {
            string text;
            try
            {
                text = File.ReadAllText(cssFile);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                error.WriteLine("awaui: 无法读取样式文件 '" + cssFile + "': " + ex.Message);
                valid = false;
                continue;
            }

            if (!CssSyntaxValidator.Validate(text, out string? message))
            {
                error.WriteLine(cssFile + ": error CSS001: " + message);
                valid = false;
            }
        }

        return valid;
    }

    static List<string>? CollectFiles(string rootDir, string pattern, TextWriter error)
    {
        var files = new List<string>();
        try
        {
            foreach (string file in Directory.EnumerateFiles(rootDir, pattern, SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(rootDir, file);
                if (IsBuildOutputPath(relative)) continue;
                files.Add(Path.GetFullPath(file));
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
        {
            error.WriteLine("awaui: 无法展开目录 '" + rootDir + "': " + ex.Message);
            return null;
        }

        files.Sort(StringComparer.Ordinal);
        return files;
    }

    static bool IsBuildOutputPath(string relativePath)
    {
        string[] segments = relativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        foreach (string segment in segments)
        {
            if (string.Equals(segment, "bin", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(segment, "obj", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(segment, "node_modules", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    static int RunDotnetBuild(string fullTarget, string workingDirectory, BuildOptions options, TextWriter output, TextWriter error)
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        startInfo.ArgumentList.Add("build");
        if (File.Exists(fullTarget))
            startInfo.ArgumentList.Add(fullTarget);
        if (!string.IsNullOrWhiteSpace(options.Configuration))
        {
            startInfo.ArgumentList.Add("--configuration");
            startInfo.ArgumentList.Add(options.Configuration);
        }
        if (options.NoRestore)
            startInfo.ArgumentList.Add("--no-restore");

        var env = startInfo.Environment;
        env["DOTNET_NOLOGO"] = "1";
        env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        env["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
        env["MSBUILDDISABLENODEREUSE"] = "1";
        env["UseSharedCompilation"] = "false";
        foreach (string name in s_inheritedBuildVariables) env.Remove(name);

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        using var process = new Process { StartInfo = startInfo };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (stdout) stdout.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (stderr) stderr.AppendLine(e.Data); };

        try
        {
            if (!process.Start())
            {
                error.WriteLine("awaui: 无法启动 dotnet build。");
                return CliApplication.ExitFailure;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
        {
            error.WriteLine("awaui: 无法启动 dotnet build: " + ex.Message);
            return CliApplication.ExitFailure;
        }

        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.WaitForExit();

        if (stdout.Length > 0) output.Write(stdout.ToString());
        if (stderr.Length > 0) error.Write(stderr.ToString());

        return process.ExitCode == 0 ? CliApplication.ExitSuccess : CliApplication.ExitFailure;
    }
}

/// <summary>轻量级 CSS 语法校验（括号平衡、未闭合注释与字符串）。</summary>
internal static class CssSyntaxValidator
{
    public static bool Validate(string css, out string? errorMessage)
    {
        int braceDepth = 0;
        int parenDepth = 0;
        bool inComment = false;
        char quote = '\0';

        for (int i = 0; i < css.Length; i++)
        {
            char c = css[i];
            char next = i + 1 < css.Length ? css[i + 1] : '\0';

            if (inComment)
            {
                if (c == '*' && next == '/')
                {
                    inComment = false;
                    i++;
                }
                continue;
            }

            if (quote != '\0')
            {
                if (c == '\\')
                {
                    i++;
                    continue;
                }
                if (c == quote)
                    quote = '\0';
                continue;
            }

            if (c == '/' && next == '*')
            {
                inComment = true;
                i++;
                continue;
            }

            if (c == '"' || c == '\'')
            {
                quote = c;
                continue;
            }

            if (c == '{')
            {
                braceDepth++;
            }
            else if (c == '}')
            {
                braceDepth--;
                if (braceDepth < 0)
                {
                    errorMessage = "多余的右花括号 '}'。";
                    return false;
                }
            }
            else if (c == '(')
            {
                parenDepth++;
            }
            else if (c == ')')
            {
                parenDepth--;
                if (parenDepth < 0)
                {
                    errorMessage = "多余的右括号 ')'。";
                    return false;
                }
            }
        }

        if (inComment)
        {
            errorMessage = "未闭合的 CSS 注释 '/*'。";
            return false;
        }
        if (quote != '\0')
        {
            errorMessage = "未闭合的字符串字面量。";
            return false;
        }
        if (braceDepth != 0)
        {
            errorMessage = "花括号未闭合（缺少 '}'）。";
            return false;
        }
        if (parenDepth != 0)
        {
            errorMessage = "圆括号未闭合（缺少 ')'）。";
            return false;
        }

        errorMessage = null;
        return true;
    }
}
