using System;
using System.IO;
using System.Text.Json;
using AwAUI.AgentDebug;
using Xunit;

namespace AwAUI.Cli.UnitTests;

public class AgentDebugTests
{
    [Fact]
    public void Init_preserves_notes_and_installs_the_same_skill_idempotently()
    {
        using var temp = new TempDirectory();
        string notes = temp.WriteFile("AGENTS.md", "existing instructions");
        Assert.Equal(0, CliHarness.Run("agent", "init", temp.Path, "--target", "codex").ExitCode);
        Assert.False(File.Exists(Path.Combine(temp.Path, "CLAUDE.md")));
        string updated = File.ReadAllText(notes);
        Assert.StartsWith("existing instructions", updated);
        Assert.Contains(".agents/skills/awaui-debug/SKILL.md", updated);
        Assert.Contains("<!-- awaui-rules -->", updated);
        Assert.Contains("BindVisual", updated);
        Assert.Contains("ItemsRepeater", updated);
        Assert.Contains("https://awaui.com/llms/rules.txt", updated);
        Assert.Equal(0, CliHarness.Run("agent", "init", temp.Path).ExitCode);
        Assert.Equal(updated, File.ReadAllText(notes));
        string skill = File.ReadAllText(Path.Combine(temp.Path, ".agents/skills/awaui-debug/SKILL.md"));
        Assert.Equal(skill, File.ReadAllText(Path.Combine(temp.Path, ".claude/skills/awaui-debug/SKILL.md")));
        Assert.Contains("awaui debug snapshot", skill);
        Assert.Contains("awaui debug verify", skill);
    }

    [Fact]
    public void Conflict_does_not_install_the_other_agent_or_replace_a_user_skill()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(".claude/skills/awaui-debug/SKILL.md", "custom");
        Assert.NotEqual(0, CliHarness.Run("agent", "init", temp.Path).ExitCode);
        Assert.Equal("custom", File.ReadAllText(path));
        Assert.False(Directory.Exists(Path.Combine(temp.Path, ".agents")));
        Assert.False(File.Exists(Path.Combine(temp.Path, "CLAUDE.md")));
    }

    [Fact]
    public void Verify_rejects_unscoped_or_stale_revisions_in_machine_mode()
    {
        using var temp = new TempDirectory();
        foreach (string token in new[] { "42", "bad:1", Guid.NewGuid().ToString("N") + ":0" })
        {
            var result = CliHarness.Run("debug", "verify", "--since", token, "--project", temp.Path, "--json");
            Assert.NotEqual(0, result.ExitCode);
            Assert.Empty(result.Error);
            using var json = JsonDocument.Parse(result.Output);
            Assert.NotEmpty(json.RootElement.GetProperty("error").GetString()!);
        }
    }

    [Fact]
    public void Assertions_compare_text_box_and_computed_styles_and_do_not_pass_when_missing()
    {
        var reply = new AgentReply
        {
            Nodes = new() { new AgentNode("e7", null, "text", null, "title", "x=y", null, null, 30.5f, 20, 0) },
            Styles = new() { ["font-size"] = "22px" },
        };
        DebugCommand.CheckExpectation(reply, "text=x=y");
        DebugCommand.CheckExpectation(reply, "width=30.5");
        DebugCommand.CheckExpectation(reply, "font-size=22px");
        Assert.Throws<InvalidOperationException>(() => DebugCommand.CheckExpectation(reply, "font-size=30px"));
        Assert.Throws<InvalidOperationException>(() => DebugCommand.CheckExpectation(reply, "missing="));
    }

    [Fact]
    public void Invalid_early_expectation_is_not_silently_replaced_by_a_later_one()
    {
        var result = CliHarness.Run("debug", "verify", "#target", "--since", Guid.NewGuid().ToString("N") + ":1",
            "--expect", "bad", "--expect", "height=20", "--json");
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("invalid_arguments", result.Output);
    }

    [Theory]
    [InlineData("trace", "start", "--label", "no")]
    [InlineData("trace", "stop", "--baseline", "1")]
    [InlineData("memory", "diff", "--baseline", "2")]
    [InlineData("memory", "diff", "--baseline", "1", "--current", "1")]
    [InlineData("memory", "take", "--label", " ")]
    [InlineData("memory", "forceGc")]
    public void Invalid_capture_never_contacts_a_window(params string[] args)
    {
        var result = CliHarness.Run(["debug", .. args, "--session", Guid.NewGuid().ToString("N"), "--json"]);
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("invalid_arguments", result.Output);
    }

    [Fact]
    public void Discovery_filters_projects_and_requires_a_window_choice()
    {
        using var temp = new TempDirectory();
        using var run = new AgentLog();
        var one = new AgentWindow(Guid.NewGuid().ToString("N"), run.Id, Environment.ProcessId, temp.WriteFile("sample.csproj", "<Project/>"));
        var two = one with { Id = Guid.NewGuid().ToString("N") };
        try
        {
            File.WriteAllText(one.Marker, JsonSerializer.Serialize(one, AgentJson.Default.AgentWindow));
            File.WriteAllText(two.Marker, JsonSerializer.Serialize(two, AgentJson.Default.AgentWindow));
            run.Append("test line");
            var list = CliHarness.Run("debug", "sessions", "--project", temp.Path, "--json");
            Assert.Equal(0, list.ExitCode);
            using var result = JsonDocument.Parse(list.Output);
            var sessions = result.RootElement.GetProperty("sessions");
            Assert.Equal(2, sessions.GetArrayLength());
            Assert.Contains(one.Id, list.Output);
            Assert.Contains(two.Id, list.Output);
            Assert.DoesNotContain("test line", list.Output);
            var noChoice = CliHarness.Run("debug", "metrics", "--project", temp.Path, "--json");
            Assert.NotEqual(0, noChoice.ExitCode);
            Assert.Contains("multiple_windows", noChoice.Output);
            var ambiguous = CliHarness.Run("debug", "logs", "--project", temp.Path);
            Assert.NotEqual(0, ambiguous.ExitCode);
            Assert.Contains(two.Id, ambiguous.Error);
            var selected = CliHarness.Run("debug", "logs", "--project", one.Project, "--session", one.Id);
            Assert.Equal(0, selected.ExitCode);
            Assert.Contains("test line", selected.Output);
            Assert.NotEqual(0, CliHarness.Run("debug", "logs", "--session", one.Id, "--project", temp.Path + "-other").ExitCode);
        }
        finally
        {
            File.Delete(one.Marker);
            File.Delete(two.Marker);
        }
    }
}
