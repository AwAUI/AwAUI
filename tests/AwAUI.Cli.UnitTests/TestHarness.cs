using System;
using System.IO;

namespace AwAUI.Cli.UnitTests;

/// <summary>调用 <see cref="CliApplication.Run"/> 并捕获标准输出、标准错误与退出码。</summary>
internal static class CliHarness
{
    public static CliRun Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApplication.Run(args, output, error);
        return new CliRun(exitCode, output.ToString(), error.ToString());
    }
}

internal readonly struct CliRun
{
    public CliRun(int exitCode, string output, string error)
    {
        ExitCode = exitCode;
        Output = output;
        Error = error;
    }

    public int ExitCode { get; }
    public string Output { get; }
    public string Error { get; }
}

/// <summary>测试用的临时目录，释放时递归删除。</summary>
internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "awaui-cli-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string WriteFile(string relativePath, string content)
    {
        // 规范化分隔符：relativePath 用 '/'，Windows 上要与工具报告的路径（'\'）一致
        string path = System.IO.Path.GetFullPath(System.IO.Path.Combine(Path, relativePath));
        string? directory = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, true);
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响测试结论。
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>仓库内路径（测试程序集在 tests/…/bin/… 下，向上找到 AwAUI.slnx）。</summary>
internal static class TestRepository
{
    public static string Root { get; } = FindRoot();

    public static string TemplatesRoot => System.IO.Path.Combine(Root, "templates");

    public static string TemplatesProject => System.IO.Path.Combine(TemplatesRoot, "AwAUI.Templates.csproj");

    public static string MetaProject => System.IO.Path.Combine(Root, "src", "AwAUI", "AwAUI.csproj");

    public static string CliTestProject => System.IO.Path.Combine(Root, "tests", "AwAUI.Cli.UnitTests", "AwAUI.Cli.UnitTests.csproj");

    static string FindRoot()
    {
        DirectoryInfo? directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (int depth = 0; directory is not null && depth < 12; depth++, directory = directory.Parent)
        {
            if (File.Exists(System.IO.Path.Combine(directory.FullName, "AwAUI.slnx")))
                return directory.FullName;
        }
        throw new InvalidOperationException("找不到仓库根目录（AwAUI.slnx）。");
    }
}
