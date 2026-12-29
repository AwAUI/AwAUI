using System;
using System.Collections.Generic;
using System.IO;
using AwAUI.Markup.Compiler;

namespace AwAUI.Cli;

/// <summary><c>compile</c> 的选项。</summary>
public sealed class CompileOptions
{
    public CompileOptions(IReadOnlyList<string> paths, string? outputDirectory)
    {
        Paths = paths ?? throw new ArgumentNullException(nameof(paths));
        OutputDirectory = outputDirectory;
    }

    /// <summary>输入文件或目录（目录递归查找 <c>*.awaui</c>）。</summary>
    public IReadOnlyList<string> Paths { get; }

    /// <summary>输出目录；null 表示写到标准输出。</summary>
    public string? OutputDirectory { get; }
}

/// <summary>
/// <c>awaui compile</c>：调用 <see cref="MarkupCompiler"/> 把每个 <c>.awaui</c> 编译为 C#，
/// 有编译错误时仍输出（尽量生成的）代码并返回 <see cref="CliApplication.ExitFailure"/>。
/// </summary>
public sealed class CompileCommand
{
    public int Execute(CompileOptions options, TextWriter output, TextWriter error)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (output is null) throw new ArgumentNullException(nameof(output));
        if (error is null) throw new ArgumentNullException(nameof(error));

        var files = MarkupInputs.Expand(options.Paths, error);
        if (files is null) return CliApplication.ExitFailure;

        var results = new List<KeyValuePair<string, string>>(files.Count);
        bool hasErrors = false;

        foreach (string file in files)
        {
            string text;
            try
            {
                text = File.ReadAllText(file);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                error.WriteLine("awaui: 无法读取 '" + file + "': " + ex.Message);
                hasErrors = true;
                continue;
            }

            MarkupCompilation compilation = MarkupCompiler.Compile(text, file);
            hasErrors |= Diagnostics.Write(compilation.Diagnostics, error) > 0;
            results.Add(new KeyValuePair<string, string>(file, compilation.GeneratedCode));
        }

        if (options.OutputDirectory is { } directory)
        {
            // 输出名只取自输入的文件名：不同目录下的同名 .awaui 会写到同一个文件，
            // 后写的覆盖前面的。开工前先报冲突，避免静默丢失已生成的代码。
            // 大小写敏感性跟随文件系统：Linux 上 Index.awaui 与 index.awaui 是不同文件，不应误报。
            var outputNames = new Dictionary<string, string>(
                OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
            foreach (var result in results)
            {
                string name = Path.GetFileName(result.Key) + ".g.cs";
                if (outputNames.TryGetValue(name, out string? existing))
                {
                    error.WriteLine("awaui: 输出文件名冲突: '" + existing + "' 与 '" + result.Key +
                        "' 都会写到 '" + name + "'。请重命名其中一个文件，或分别用 -o 输出到不同的目录。");
                    return CliApplication.ExitFailure;
                }
                outputNames.Add(name, result.Key);
            }

            try
            {
                Directory.CreateDirectory(directory);
                foreach (var result in results)
                {
                    string path = Path.Combine(directory, Path.GetFileName(result.Key) + ".g.cs");
                    File.WriteAllText(path, result.Value);
                    output.WriteLine(path);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException)
            {
                error.WriteLine("awaui: 无法写入输出目录 '" + directory + "': " + ex.Message);
                return CliApplication.ExitFailure;
            }
        }
        else
        {
            for (int i = 0; i < results.Count; i++)
            {
                if (results.Count > 1)
                    output.WriteLine("// ---- " + results[i].Key + " ----");
                output.Write(results[i].Value);
                if (i + 1 < results.Count && !results[i].Value.EndsWith("\n", StringComparison.Ordinal) &&
                    !results[i].Value.EndsWith("\r", StringComparison.Ordinal))
                    output.WriteLine();
            }
        }

        return hasErrors ? CliApplication.ExitFailure : CliApplication.ExitSuccess;
    }
}

/// <summary>展开输入路径：目录递归收集 <c>*.awaui</c>，文件按给定路径收集并去重排序。</summary>
static class MarkupInputs
{
    /// <summary>返回按序排列的绝对路径；有路径不存在时写错误并返回 null。</summary>
    public static List<string>? Expand(IReadOnlyList<string> inputs, TextWriter error)
    {
        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (string input in inputs)
        {
            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(input);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                error.WriteLine("awaui: 无效的路径 '" + input + "': " + ex.Message);
                return null;
            }

            if (Directory.Exists(fullPath))
            {
                // 目录枚举是惰性的：权限 / IO 错误在迭代过程中才抛出，必须在这里接住，
                // 否则 compile / format / check 会以未处理异常退出（无 "awaui:" 消息，退出码也不是 1）。
                // 跳过常见的构建产物与依赖目录（bin / obj / .git / node_modules），避免在项目根目录执行时误扫生成物。
                try
                {
                    var pending = new Stack<string>();
                    pending.Push(fullPath);
                    while (pending.Count > 0)
                    {
                        string current = pending.Pop();
                        foreach (string file in Directory.EnumerateFiles(current, "*.awaui", SearchOption.TopDirectoryOnly))
                            Add(file);
                        foreach (string subDir in Directory.EnumerateDirectories(current, "*", SearchOption.TopDirectoryOnly))
                        {
                            string name = Path.GetFileName(subDir);
                            if (IsIgnoredDirectory(name)) continue;
                            pending.Push(subDir);
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                {
                    error.WriteLine("awaui: 无法展开目录 '" + fullPath + "': " + ex.Message);
                    return null;
                }
            }
            else if (File.Exists(fullPath))
            {
                Add(fullPath);
            }
            else
            {
                error.WriteLine("awaui: 找不到文件或目录 '" + input + "'。");
                return null;
            }
        }

        files.Sort(StringComparer.Ordinal);
        return files;

        void Add(string file)
        {
            string full = Path.GetFullPath(file);
            if (seen.Add(full)) files.Add(full);
        }
    }

    static bool IsIgnoredDirectory(string name) =>
        string.Equals(name, "bin", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, "obj", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, ".git", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, "node_modules", StringComparison.OrdinalIgnoreCase);
}

/// <summary>诊断输出：每条按 MSBuild 风格写一行，返回错误数量。</summary>
static class Diagnostics
{
    public static int Write(IReadOnlyList<MarkupDiagnostic> diagnostics, TextWriter writer)
    {
        int errors = 0;
        foreach (MarkupDiagnostic diagnostic in diagnostics)
        {
            writer.WriteLine(diagnostic.ToString());
            if (diagnostic.IsError) errors++;
        }
        return errors;
    }
}
