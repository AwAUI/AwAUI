using System;
using System.Collections.Generic;
using System.IO;

namespace AwAUI.Cli;

/// <summary><c>diff</c> 的选项。</summary>
public sealed class DiffOptions
{
    public DiffOptions(
        IReadOnlyList<string> components,
        string directory,
        string? outputDirectory,
        string? registry)
    {
        Components = components ?? throw new ArgumentNullException(nameof(components));
        Directory = directory ?? throw new ArgumentNullException(nameof(directory));
        OutputDirectory = outputDirectory;
        Registry = registry;
    }

    public IReadOnlyList<string> Components { get; }
    public string Directory { get; }
    public string? OutputDirectory { get; }
    public string? Registry { get; }
}

/// <summary>
/// <c>awaui diff</c>：比较本地已安装的组件文件与目录/注册表版本，输出统一差异（有差异时返回 1，无差异返回 0）。
/// </summary>
public sealed class DiffCommand
{
    public int Execute(DiffOptions options, TextWriter output, TextWriter error)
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

        AwAuiConfig? config;
        try
        {
            config = AwAuiConfig.TryLoadFromDirectory(projectDir);
        }
        catch (ConfigException ex)
        {
            error.WriteLine("awaui: " + ex.Message);
            return CliApplication.ExitFailure;
        }

        string? registrySource = options.Registry ?? config?.Registry;
        IReadOnlyList<ComponentDefinition> catalog;
        try
        {
            catalog = ComponentRegistry.Load(registrySource);
        }
        catch (RegistryException ex)
        {
            error.WriteLine("awaui: " + ex.Message);
            return CliApplication.ExitFailure;
        }

        string componentsDir;
        try
        {
            componentsDir = !string.IsNullOrWhiteSpace(options.OutputDirectory)
                ? Path.GetFullPath(options.OutputDirectory)
                : (config is not null
                    ? config.ResolveComponentsDirectory(projectDir)
                    : Path.GetFullPath(Path.Combine(projectDir, AwAuiConfig.DefaultComponentsDirectory)));
        }
        catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
        {
            error.WriteLine("awaui: 无效的组件目录: " + ex.Message);
            return CliApplication.ExitFailure;
        }

        var targets = new List<ComponentDefinition>();
        if (options.Components.Count > 0)
        {
            foreach (string name in options.Components)
            {
                ComponentDefinition? component = ComponentRegistry.Find(catalog, name);
                if (component is null)
                {
                    error.WriteLine("awaui: 未知组件 '" + name + "'。");
                    return CliApplication.ExitFailure;
                }
                targets.Add(component);
            }
        }
        else
        {
            foreach (ComponentDefinition component in catalog)
            {
                if (HasAnyLocalFile(componentsDir, component))
                    targets.Add(component);
            }

            if (targets.Count == 0)
            {
                output.WriteLine("未在 '" + componentsDir + "' 中检测到已安装的组件。");
                return CliApplication.ExitSuccess;
            }
        }

        bool hasDiff = false;
        foreach (ComponentDefinition component in targets)
        {
            foreach (ComponentFile file in component.Files)
            {
                string localPath = AddCommand.ResolveSafeTarget(componentsDir, file.RelativePath);
                string localText;
                if (!File.Exists(localPath))
                {
                    localText = string.Empty;
                }
                else
                {
                    try
                    {
                        localText = File.ReadAllText(localPath);
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        error.WriteLine("awaui: 无法读取 '" + localPath + "': " + ex.Message);
                        return CliApplication.ExitFailure;
                    }
                }

                string normalizedLocal = NormalizeNewlines(localText);
                string normalizedUpstream = NormalizeNewlines(file.Content);
                if (string.Equals(normalizedLocal, normalizedUpstream, StringComparison.Ordinal))
                    continue;

                hasDiff = true;
                WriteUnifiedDiff(output, "a/" + file.RelativePath, "b/" + file.RelativePath, normalizedLocal, normalizedUpstream);
            }
        }

        if (!hasDiff)
            output.WriteLine("所有检查的组件均与目录版本一致。");

        return hasDiff ? CliApplication.ExitFailure : CliApplication.ExitSuccess;
    }

    static bool HasAnyLocalFile(string componentsDir, ComponentDefinition component)
    {
        foreach (ComponentFile file in component.Files)
        {
            string localPath = AddCommand.ResolveSafeTarget(componentsDir, file.RelativePath);
            if (File.Exists(localPath)) return true;
        }
        return false;
    }

    static string NormalizeNewlines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    static void WriteUnifiedDiff(TextWriter output, string leftLabel, string rightLabel, string left, string right)
    {
        string[] leftLines = SplitLines(left);
        string[] rightLines = SplitLines(right);

        output.WriteLine("--- " + leftLabel);
        output.WriteLine("+++ " + rightLabel);

        // 计算 LCS 表以生成行级统一差异
        int m = leftLines.Length;
        int n = rightLines.Length;
        int[,] lcs = new int[m + 1, n + 1];
        for (int i = m - 1; i >= 0; i--)
        {
            for (int j = n - 1; j >= 0; j--)
            {
                lcs[i, j] = string.Equals(leftLines[i], rightLines[j], StringComparison.Ordinal)
                    ? lcs[i + 1, j + 1] + 1
                    : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            }
        }

        output.WriteLine("@@ -1," + m + " +1," + n + " @@");

        int x = 0, y = 0;
        while (x < m && y < n)
        {
            if (string.Equals(leftLines[x], rightLines[y], StringComparison.Ordinal))
            {
                output.WriteLine(" " + leftLines[x]);
                x++;
                y++;
            }
            else if (lcs[x + 1, y] >= lcs[x, y + 1])
            {
                output.WriteLine("-" + leftLines[x]);
                x++;
            }
            else
            {
                output.WriteLine("+" + rightLines[y]);
                y++;
            }
        }
        while (x < m)
        {
            output.WriteLine("-" + leftLines[x]);
            x++;
        }
        while (y < n)
        {
            output.WriteLine("+" + rightLines[y]);
            y++;
        }
    }

    static string[] SplitLines(string text)
    {
        if (text.Length == 0) return Array.Empty<string>();
        string[] lines = text.Split('\n');
        if (lines.Length > 0 && lines[^1].Length == 0)
            Array.Resize(ref lines, lines.Length - 1);
        return lines;
    }
}
