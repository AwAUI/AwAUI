using System;
using System.Collections.Generic;
using System.IO;
using AwAUI.Markup.Compiler;

namespace AwAUI.Cli;

/// <summary><c>check</c> 的选项。</summary>
public sealed class CheckOptions
{
    public CheckOptions(IReadOnlyList<string> paths)
    {
        Paths = paths ?? throw new ArgumentNullException(nameof(paths));
    }

    /// <summary>输入文件或目录（目录递归查找 <c>*.awaui</c>）。</summary>
    public IReadOnlyList<string> Paths { get; }
}

/// <summary>
/// <c>awaui check</c>：完整编译每个文件（含代码生成阶段的 AW4012），逐条输出诊断；
/// 有任何错误时返回 1，只有警告时返回 0。
/// </summary>
public sealed class CheckCommand
{
    public int Execute(CheckOptions options, TextWriter output, TextWriter error)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (output is null) throw new ArgumentNullException(nameof(output));
        if (error is null) throw new ArgumentNullException(nameof(error));

        var files = MarkupInputs.Expand(options.Paths, error);
        if (files is null) return CliApplication.ExitFailure;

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
        }

        return hasErrors ? CliApplication.ExitFailure : CliApplication.ExitSuccess;
    }
}
