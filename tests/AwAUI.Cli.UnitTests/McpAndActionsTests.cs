using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.AgentDebug;
using Xunit;

namespace AwAUI.Cli.UnitTests;

public class McpAndActionsTests
{
    [Theory]
    [InlineData("click")]
    [InlineData("click", "--x", "10")]
    [InlineData("click", "#btn", "--x", "10", "--y", "20")]
    [InlineData("hover")]
    [InlineData("scroll", "#list")]
    [InlineData("scroll", "#list", "--delta-y", "0")]
    [InlineData("type", "#input")]
    [InlineData("key")]
    [InlineData("resize", "0x500")]
    [InlineData("resize", "800x600", "--width", "400")]
    [InlineData("resize", "800x600", "--scale", "20")]
    [InlineData("theme", "neon")]
    [InlineData("wait-frames", "0")]
    [InlineData("wait-frames", "200")]
    [InlineData("a11y", "#extra")]
    [InlineData("status", "--x", "1", "--y", "2")]
    [InlineData("status", "--text", "hi")]
    [InlineData("status", "--delta-y", "10")]
    [InlineData("status", "--width", "100", "--height", "100")]
    public void Invalid_action_arguments_fail_before_contacting_any_window(params string[] args)
    {
        var result = CliHarness.Run(["debug", .. args, "--json"]);
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("invalid_arguments", result.Output);
    }

    [Fact]
    public void Replay_plan_accepts_key_steps_and_validates_key_length()
    {
        var plan = DebugCommand.ReadPlan("""
            {
              "steps": [
                { "op": "key", "key": "Enter" },
                { "op": "key", "target": "#input", "key": "Ctrl+A" }
              ]
            }
            """);
        Assert.Equal(2, plan.Steps.Length);
        Assert.Equal("Enter", plan.Steps[0].Key);
        Assert.Null(plan.Steps[0].Target);
        Assert.Equal("#input", plan.Steps[1].Target);

        Assert.Throws<ArgumentException>(() => DebugCommand.ReadPlan("""{"steps":[{"op":"key"}]}"""));
        Assert.Throws<ArgumentException>(() => DebugCommand.ReadPlan("""{"steps":[{"op":"click","target":"#x","key":"Enter"}]}"""));
    }

    [Fact]
    public void Mcp_help_succeeds_and_option_validation_catches_conflicts()
    {
        var help = CliHarness.Run("debug", "mcp", "--help");
        Assert.Equal(0, help.ExitCode);
        Assert.Contains("--headless", help.Output);
        Assert.Contains("--remote", help.Output);

        Assert.Throws<ArgumentException>(() => DebugCommand.ParseMcpOptions(new List<string> { "--remote", "http://127.0.0.1:9230" }));
        Assert.Throws<ArgumentException>(() => DebugCommand.ParseMcpOptions(new List<string> { "--headless", "--remote", "ws://127.0.0.1:9230/devtools" }));
        Assert.Throws<ArgumentException>(() => DebugCommand.ParseMcpOptions(new List<string> { "--no-watch" }));
        Assert.Throws<ArgumentException>(() => DebugCommand.ParseMcpOptions(new List<string> { "--unknown" }));

        var parsed = DebugCommand.ParseMcpOptions(new List<string>
        {
            "--project", "./App",
            "--headless",
            "--no-watch",
            "--no-check",
            "--configuration", "Release",
            "--startup-timeout", "30000",
            "--timeout", "10000",
        });
        Assert.Equal("./App", parsed.Project);
        Assert.True(parsed.Headless);
        Assert.True(parsed.NoWatch);
        Assert.True(parsed.NoCheck);
        Assert.Equal("Release", parsed.Configuration);
        Assert.Equal(30000, parsed.StartupTimeoutMs);
        Assert.Equal(10000, parsed.TimeoutMs);
    }

    [Fact]
    public async Task Mcp_server_handles_lifecycle_tools_list_errors_and_sessions()
    {
        using var temp = new TempDirectory();
        using var run = new AgentLog();
        var window = new AgentWindow(Guid.NewGuid().ToString("N"), run.Id, Environment.ProcessId,
            temp.WriteFile("Sample.csproj", "<Project/>"), "ws://127.0.0.1:9230/devtools/abc");
        File.WriteAllText(window.Marker, JsonSerializer.Serialize(window, AgentJson.Default.AgentWindow));

        try
        {
            string requests = string.Join("\n", new[]
            {
                """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"test","version":"1.0"}}}""",
                """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
                """{"jsonrpc":"2.0","id":2,"method":"ping"}""",
                """{"jsonrpc":"2.0","id":3,"method":"tools/list"}""",
                """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"list_sessions","arguments":{}}}""",
                """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"nonexistent_tool","arguments":{}}}""",
                """{"jsonrpc":"2.0","id":6,"method":"unknown/method"}""",
                """{bad json""",
            });

            using var input = new StringReader(requests);
            using var output = new StringWriter();
            using var stderr = new StringWriter();
            using var server = new DebugCommand.McpServer(new DebugCommand.McpOptions { Project = temp.Path }, stderr);

            await server.RunAsync(input, output, CancellationToken.None);

            string[] lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            // 8 messages minus 1 notification = 7 responses
            Assert.Equal(7, lines.Length);

            var init = JsonNode.Parse(lines[0])!.AsObject();
            Assert.Equal(1, (int)init["id"]!);
            Assert.Equal("awaui-debug", (string)init["result"]!["serverInfo"]!["name"]!);
            Assert.Equal("2024-11-05", (string)init["result"]!["protocolVersion"]!);

            var ping = JsonNode.Parse(lines[1])!.AsObject();
            Assert.Equal(2, (int)ping["id"]!);
            Assert.NotNull(ping["result"]);

            var toolsList = JsonNode.Parse(lines[2])!.AsObject();
            var tools = toolsList["result"]!["tools"]!.AsArray().Select(t => (string)t!["name"]!).ToHashSet(StringComparer.Ordinal);
            foreach (string expected in new[]
            {
                "list_sessions", "screenshot", "get_tree", "get_accessibility_tree", "get_computed_style",
                "click", "hover", "type_text", "press_key", "scroll", "resize", "set_theme",
                "wait_frames", "verify_hot_reload", "get_console_logs", "invoke_console_command", "devtools_call",
            })
            {
                Assert.Contains(expected, tools);
            }

            var sessionsCall = JsonNode.Parse(lines[3])!.AsObject();
            string sessionsText = (string)sessionsCall["result"]!["content"]![0]!["text"]!;
            Assert.Contains(window.Id, sessionsText);

            var badTool = JsonNode.Parse(lines[4])!.AsObject();
            Assert.True((bool)badTool["result"]!["isError"]!);

            var badMethod = JsonNode.Parse(lines[5])!.AsObject();
            Assert.Equal(-32601, (int)badMethod["error"]!["code"]!);

            var badJson = JsonNode.Parse(lines[6])!.AsObject();
            Assert.Equal(-32700, (int)badJson["error"]!["code"]!);
        }
        finally
        {
            File.Delete(window.Marker);
        }
    }
}
