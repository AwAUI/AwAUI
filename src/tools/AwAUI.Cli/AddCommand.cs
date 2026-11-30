using System;
using System.Collections.Generic;
using System.IO;

namespace AwAUI.Cli;

/// <summary><c>add</c> 的选项。</summary>
public sealed class AddOptions
{
    public AddOptions(
        IReadOnlyList<string> components,
        string directory,
        string? outputDirectory,
        string? registry,
        bool list,
        bool all,
        bool overwrite)
    {
        Components = components ?? throw new ArgumentNullException(nameof(components));
        Directory = directory ?? throw new ArgumentNullException(nameof(directory));
        OutputDirectory = outputDirectory;
        Registry = registry;
        List = list;
        All = all;
        Overwrite = overwrite;
    }

    public IReadOnlyList<string> Components { get; }
    public string Directory { get; }
    public string? OutputDirectory { get; }
    public string? Registry { get; }
    public bool List { get; }
    public bool All { get; }
    public bool Overwrite { get; }
}

/// <summary>
/// <c>awaui add</c>：从内置 Shadcn/AwAUI 目录或指定注册表安装组件到项目组件目录。
/// </summary>
public sealed class AddCommand
{
    public int Execute(AddOptions options, TextWriter output, TextWriter error)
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

        AwAuiConfig? config = null;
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

        if (options.List)
        {
            output.WriteLine("可用组件 (" + catalog.Count + "):");
            foreach (ComponentDefinition item in catalog)
            {
                if (string.IsNullOrWhiteSpace(item.Description))
                    output.WriteLine("  " + item.Name);
                else
                    output.WriteLine("  " + item.Name.PadRight(14) + " " + item.Description);
            }
            return CliApplication.ExitSuccess;
        }

        var toInstall = new List<ComponentDefinition>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (options.All)
        {
            foreach (ComponentDefinition item in catalog)
            {
                if (visited.Add(item.Name))
                    toInstall.Add(item);
            }
        }
        else
        {
            foreach (string name in options.Components)
            {
                if (!CollectWithDependencies(catalog, name, visited, toInstall, error))
                    return CliApplication.ExitFailure;
            }
        }

        if (toInstall.Count == 0)
        {
            error.WriteLine("awaui: 未选择任何要安装的组件。");
            return CliApplication.ExitFailure;
        }

        string destinationDir;
        try
        {
            destinationDir = !string.IsNullOrWhiteSpace(options.OutputDirectory)
                ? Path.GetFullPath(options.OutputDirectory)
                : (config is not null
                    ? config.ResolveComponentsDirectory(projectDir)
                    : Path.GetFullPath(Path.Combine(projectDir, AwAuiConfig.DefaultComponentsDirectory)));
        }
        catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
        {
            error.WriteLine("awaui: 无效的输出目录: " + ex.Message);
            return CliApplication.ExitFailure;
        }

        // 先检查所有目标文件是否会冲突，避免部分写入后失败。
        if (!options.Overwrite)
        {
            foreach (ComponentDefinition component in toInstall)
            {
                foreach (ComponentFile file in component.Files)
                {
                    string target = ResolveSafeTarget(destinationDir, file.RelativePath);
                    if (File.Exists(target))
                    {
                        error.WriteLine("awaui: 文件已存在 '" + target + "'；使用 --overwrite 覆盖。");
                        return CliApplication.ExitFailure;
                    }
                }
            }
        }

        try
        {
            Directory.CreateDirectory(destinationDir);
            foreach (ComponentDefinition component in toInstall)
            {
                foreach (ComponentFile file in component.Files)
                {
                    string target = ResolveSafeTarget(destinationDir, file.RelativePath);
                    string? parent = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    File.WriteAllText(target, file.Content);
                    output.WriteLine("已安装 [" + component.Name + "]: " + target);
                }
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is InvalidOperationException)
        {
            error.WriteLine("awaui: 安装组件失败: " + ex.Message);
            return CliApplication.ExitFailure;
        }

        return CliApplication.ExitSuccess;
    }

    static bool CollectWithDependencies(
        IReadOnlyList<ComponentDefinition> catalog,
        string name,
        HashSet<string> visited,
        List<ComponentDefinition> result,
        TextWriter error)
    {
        ComponentDefinition? component = ComponentRegistry.Find(catalog, name);
        if (component is null)
        {
            error.WriteLine("awaui: 未知组件 '" + name + "'。使用 --list 查看可用组件。");
            return false;
        }

        if (!visited.Add(component.Name))
            return true;

        foreach (string dep in component.Dependencies)
        {
            if (!CollectWithDependencies(catalog, dep, visited, result, error))
                return false;
        }

        result.Add(component);
        return true;
    }

    internal static string ResolveSafeTarget(string root, string relativePath)
    {
        string fullRoot = Path.GetFullPath(root);
        string target = Path.GetFullPath(Path.Combine(fullRoot, relativePath));
        if (!target.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
            !string.Equals(target, fullRoot, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("组件文件路径超出目标目录: " + relativePath);
        }
        return target;
    }
}
