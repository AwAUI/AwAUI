using System.IO;
using Xunit;

namespace AwAUI.Cli.UnitTests;

public class CheckCommandTests
{
    [Fact]
    public void Check_succeeds_for_a_valid_file()
    {
        using var temp = new TempDirectory();
        string file = temp.WriteFile("Good.awaui", "<div class=\"page\"><text>Hello</text></div>\n");

        CliRun run = CliHarness.Run("check", file);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(string.Empty, run.Error);
    }

    [Fact]
    public void Check_reports_errors_and_fails()
    {
        using var temp = new TempDirectory();
        string file = temp.WriteFile("Bad.awaui", "<foo>Hello</foo>\n");

        CliRun run = CliHarness.Run("check", file);

        Assert.Equal(CliApplication.ExitFailure, run.ExitCode);
        Assert.Contains("AW4002", run.Error);
    }

    [Fact]
    public void Check_reports_unreadable_directories_as_a_failure_instead_of_crashing()
    {
        if (OperatingSystem.IsWindows()) return; // Windows 上没有简单的 chmod；该行为由共享的 MarkupInputs 覆盖。

        using var temp = new TempDirectory();
        temp.WriteFile("Pages/Ok.awaui", "<div><text>ok</text></div>\n");
        string locked = Path.Combine(temp.Path, "Pages", "locked");
        temp.WriteFile("Pages/locked/Hidden.awaui", "<div><text>hidden</text></div>\n");
        File.SetUnixFileMode(locked, UnixFileMode.None);
        try
        {
            // 以 root 运行时权限位不生效：先确认枚举真的会失败，否则这个测试没有意义。
            try
            {
                foreach (string _ in Directory.EnumerateFiles(locked, "*", SearchOption.AllDirectories)) { }
                return;
            }
            catch (UnauthorizedAccessException)
            {
            }

            CliRun run = CliHarness.Run("check", Path.Combine(temp.Path, "Pages"));

            Assert.Equal(CliApplication.ExitFailure, run.ExitCode);
            Assert.StartsWith("awaui: ", run.Error);
            Assert.Contains("无法展开目录", run.Error);
        }
        finally
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public void Check_warnings_do_not_fail()
    {
        using var temp = new TempDirectory();
        string file = temp.WriteFile("Loop.awaui",
            "<div>\n" +
            "    @foreach (var item in items)\n" +
            "    {\n" +
            "        <div>@item</div>\n" +
            "    }\n" +
            "</div>\n" +
            "\n" +
            "@code {\n" +
            "    readonly string[] items = new[] { \"a\" };\n" +
            "}\n");

        CliRun run = CliHarness.Run("check", file);

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("AW4008", run.Error);
        Assert.Contains("warning", run.Error);
    }
}
