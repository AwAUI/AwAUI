using System;
using System.Collections.Generic;
using System.IO;
using AwAUI.Markup.Compiler;
using AwAUI.Markup.Compiler.Formatting;

namespace AwAUI.Cli;

/// <summary><c>format</c> 的选项。</summary>
public sealed class FormatOptions
{
    public FormatOptions(IReadOnlyList<string> paths, bool check, MarkupFormatOptions? formatOptions = null)
    {
        Paths = paths ?? throw new ArgumentNullException(nameof(paths));
        Check = check;
        Format = formatOptions ?? MarkupFormatOptions.Default;
    }

    /// <summary>输入文件或目录（目录递归查找 <c>*.awaui</c>，自动跳过 <c>bin</c>/<c>obj</c>/<c>.git</c>/<c>node_modules</c>）。</summary>
    public IReadOnlyList<string> Paths { get; }

    /// <summary>只检查、不改写；有未格式化的文件时退出码为 2。</summary>
    public bool Check { get; }

    /// <summary>缩进与换行选项。</summary>
    public MarkupFormatOptions Format { get; }
}

/// <summary>
/// <c>awaui format</c>：用 <see cref="MarkupFormatter"/> 规范化文本。
/// 有语法错误时报告诊断并返回 1（不覆盖用户的文件）；<c>--check</c> 下有文件未格式化时返回 2。
/// </summary>
public sealed class FormatCommand
{
    public int Execute(FormatOptions options, TextWriter output, TextWriter error)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (output is null) throw new ArgumentNullException(nameof(output));
        if (error is null) throw new ArgumentNullException(nameof(error));

        var files = MarkupInputs.Expand(options.Paths, error);
        if (files is null) return CliApplication.ExitFailure;

        bool hasErrors = false;
        bool hasUnformatted = false;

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

            MarkupSyntaxTree tree = MarkupSyntaxTree.Parse(text, file);
            if (!MarkupFormatter.TryFormat(tree, options.Format, out string formatted))
            {
                // 错误恢复得到的树会丢内容，格式化器拒绝改写；把语法诊断报出来。
                Diagnostics.Write(tree.Diagnostics, error);
                hasErrors = true;
                continue;
            }

            bool changed = !string.Equals(formatted, text, StringComparison.Ordinal);
            if (options.Check)
            {
                if (changed)
                {
                    hasUnformatted = true;
                    output.WriteLine("需要格式化: " + file);
                }
                continue;
            }

            if (!changed) continue;

            try
            {
                File.WriteAllText(file, formatted);
                output.WriteLine("已格式化: " + file);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                error.WriteLine("awaui: 无法写入 '" + file + "': " + ex.Message);
                hasErrors = true;
            }
        }

        if (hasErrors) return CliApplication.ExitFailure;
        return options.Check && hasUnformatted ? CliApplication.ExitNotFormatted : CliApplication.ExitSuccess;
    }
}
