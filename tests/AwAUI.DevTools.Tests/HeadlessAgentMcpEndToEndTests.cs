using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.AgentDebug;
using AwAUI.Cli;
using AwAUI.Css;
using AwAUI.Desktop;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.UI;
using Xunit;

namespace AwAUI.DevTools.Tests;

/// <summary>
/// 测试期间设置进程级的 AWAUI_AGENT_* 环境变量，此时创建的任何 <see cref="UIHost"/> 都会挂上调试会话
/// （其他测试的 DevTools 选项因此被忽略，这里也会找到不止一个窗口），所以不能与其他测试并行。
/// </summary>
[CollectionDefinition(nameof(AgentEnvironmentCollection), DisableParallelization = true)]
public sealed class AgentEnvironmentCollection;

[Collection(nameof(AgentEnvironmentCollection))]
public partial class HeadlessAgentMcpEndToEndTests
{
    static readonly object s_envGate = new();

    sealed partial class DemoInteractiveApp : Component
    {
        readonly State<int> _count = new(0);
        readonly State<string> _draft = new("");
        readonly State<string> _submitted = new("none");

        protected override Node Build() =>
            new Div
            {
                Id = "root-box",
                Class = "surface",
                Children =
                {
                    new AwAUI.UI.Text($"Count:{_count.Value}") { Id = "count-label" },
                    new Button("Add")
                    {
                        Id = "inc-btn",
                        Class = "btn",
                        Attributes = { ["aria-label"] = "Increment counter" },
                        OnClick = _ => _count.Value++,
                    },
                    new Input
                    {
                        Id = "name-input",
                        Class = "field",
                        Value = _draft.Value,
                        OnInput = e => _draft.Value = e.Value,
                        OnKeyDown = e =>
                        {
                            if (e.Key == "Enter")
                            {
                                _submitted.Value = _draft.Peek();
                                e.PreventDefault();
                            }
                        },
                    },
                    new AwAUI.UI.Text($"Submitted:{_submitted.Value}") { Id = "submitted-label" },
                },
            };
    }

    const string DemoCss = """
        .surface {
            display: flex;
            flex-direction: column;
            width: 100%;
            height: 100%;
            padding: 16px;
            gap: 12px;
            background-color: #ffffff;
            color: #111111;
        }
        @media (prefers-color-scheme: dark) {
            .surface {
                background-color: #111827;
                color: #f9fafb;
            }
        }
        .btn {
            width: 160px;
            height: 40px;
            background-color: #2563eb;
            color: #ffffff;
        }
        .field {
            width: 240px;
            height: 36px;
            border: 1px solid #888888;
        }
        """;

    [Fact]
    public async Task Headless_app_supports_full_cli_and_mcp_closed_loop_debugging()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "awaui-e2e-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string fakeProject = Path.Combine(tempDir, "DemoApp.csproj");
        File.WriteAllText(fakeProject, "<Project />");

        using var agentLog = new AgentLog();
        agentLog.Append("booted headless demo");

        HeadlessPlatform? platform = null;
        UIHost? host = null;
        SoftwareRenderBackend? renderer = null;
        TextEngine? textEngine = null;
        Exception? uiError = null;
        using var started = new ManualResetEventSlim(false);
        using var stopped = new ManualResetEventSlim(false);

        Thread uiThread = new(() =>
        {
            try
            {
                string? prevRun, prevInput, prevProject;
                lock (s_envGate)
                {
                    prevRun = Environment.GetEnvironmentVariable("AWAUI_AGENT_RUN");
                    prevInput = Environment.GetEnvironmentVariable("AWAUI_AGENT_INPUT");
                    prevProject = Environment.GetEnvironmentVariable("AWAUI_AGENT_PROJECT");
                    Environment.SetEnvironmentVariable("AWAUI_AGENT_RUN", agentLog.Id);
                    Environment.SetEnvironmentVariable("AWAUI_AGENT_INPUT", agentLog.Id);
                    Environment.SetEnvironmentVariable("AWAUI_AGENT_PROJECT", fakeProject);
                    try
                    {
                        platform = new HeadlessPlatform();
                        renderer = new SoftwareRenderBackend();
                        textEngine = Harness.CreateTextEngine();

                        var window = platform.CreateWindow(new WindowOptions { Size = new Size(640, 480), Title = "Demo" });
                        host = new UIHost(window, renderer, textEngine, platform.Dispatcher) { PlatformBackend = platform };
                        host.Pipeline.AddStyleSheet(StyleSheet.Parse(DemoCss));
                        host.Mount(new DemoInteractiveApp());
                    }
                    finally
                    {
                        Environment.SetEnvironmentVariable("AWAUI_AGENT_RUN", prevRun);
                        Environment.SetEnvironmentVariable("AWAUI_AGENT_INPUT", prevInput);
                        Environment.SetEnvironmentVariable("AWAUI_AGENT_PROJECT", prevProject);
                    }
                }

                started.Set();
                platform.Run();
            }
            catch (Exception ex)
            {
                uiError = ex;
                started.Set();
            }
            finally
            {
                host?.Dispose();
                renderer?.Dispose();
                stopped.Set();
            }
        }) { IsBackground = true, Name = "HeadlessE2E-UI" };

        uiThread.Start();
        Assert.True(started.Wait(TimeSpan.FromSeconds(10)), "UI thread failed to start.");
        Assert.Null(uiError);

        try
        {
            // Wait until the AgentSession marker file is published
            string? sessionId = null;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.Elapsed < TimeSpan.FromSeconds(10))
            {
                var (code, stdout, _) = RunCli("debug", "sessions", "--project", fakeProject, "--json");
                if (code == 0)
                {
                    var doc = JsonNode.Parse(stdout)!.AsObject();
                    var arr = doc["sessions"]!.AsArray();
                    if (arr.Count == 1)
                    {
                        sessionId = (string)arr[0]!["session"]!;
                        break;
                    }
                }
                await Task.Delay(50);
            }
            Assert.NotNull(sessionId);

            // 1. CLI snapshot with bounding boxes (x, y, width, height)
            var snap = RunCliJson("debug", "snapshot", "--project", fakeProject, "--session", sessionId!, "--json");
            var btnNode = snap["nodes"]!.AsArray().First(n => (string?)n!["id"] == "inc-btn")!.AsObject();
            Assert.Equal(160, (float)btnNode["width"]!, 1);
            Assert.Equal(40, (float)btnNode["height"]!, 1);
            Assert.NotNull(btnNode["x"]);
            Assert.NotNull(btnNode["y"]);

            // 2. CLI accessibility tree
            var a11y = RunCliJson("debug", "a11y", "--project", fakeProject, "--session", sessionId!, "--json");
            Assert.Contains(a11y["a11yNodes"]!.AsArray(), n => (string?)n!["role"] == "button" && (string?)n["name"] == "Increment counter");

            // 3. CLI click by selector, then by coordinates
            RunCliJson("debug", "click", "#inc-btn", "--project", fakeProject, "--session", sessionId!, "--json");
            float clickX = (float)btnNode["x"]! + 20;
            float clickY = (float)btnNode["y"]! + 20;
            RunCliJson("debug", "click", "--x", clickX.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
                "--y", clickY.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
                "--project", fakeProject, "--session", sessionId!, "--json");
            var afterClicks = RunCliJson("debug", "inspect", "#count-label", "--project", fakeProject, "--session", sessionId!, "--json");
            Assert.Equal("Count:2", (string)afterClicks["nodes"]![0]!["text"]!);

            // 4. CLI click input -> type -> press Enter
            RunCliJson("debug", "click", "#name-input", "--project", fakeProject, "--session", sessionId!, "--json");
            RunCliJson("debug", "type", "--text", "AwAUI", "--project", fakeProject, "--session", sessionId!, "--json");
            RunCliJson("debug", "key", "Enter", "--project", fakeProject, "--session", sessionId!, "--json");
            var submitted = RunCliJson("debug", "inspect", "#submitted-label", "--project", fakeProject, "--session", sessionId!, "--json");
            Assert.Equal("Submitted:AwAUI", (string)submitted["nodes"]![0]!["text"]!);

            // 5. CLI resize + DPI scale + screenshot to explicit path
            var resized = RunCliJson("debug", "resize", "1024x640", "--scale", "2", "--project", fakeProject, "--session", sessionId!, "--json");
            Assert.Equal(1024, (float)resized["width"]!, 1);
            Assert.Equal(640, (float)resized["height"]!, 1);
            Assert.Equal(2.0, (double)resized["scale"]!, 2);

            string pngPath = Path.Combine(tempDir, "shot.png");
            var shot = RunCliJson("debug", "screenshot", "--output", pngPath, "--project", fakeProject, "--session", sessionId!, "--json");
            Assert.Equal(pngPath, (string)shot["screenshot"]!);
            Assert.True(File.Exists(pngPath));
            using (var bmp = PngCodec.Decode(File.ReadAllBytes(pngPath)))
            {
                Assert.Equal(2048, bmp.Size.Width);
                Assert.Equal(1280, bmp.Size.Height);
            }

            // 6. CLI theme dark + inspect computed background color
            var themed = RunCliJson("debug", "theme", "dark", "--project", fakeProject, "--session", sessionId!, "--json");
            Assert.Equal("dark", (string)themed["theme"]!);
            var darkStyle = RunCliJson("debug", "inspect", "#root-box", "--project", fakeProject, "--session", sessionId!, "--json");
            string bg = (string)darkStyle["styles"]!["background-color"]!;
            Assert.Contains("17", bg); // #111827 -> rgb(17, 24, 39)

            // 7. CLI wait-frames
            var waited = RunCliJson("debug", "wait-frames", "2", "--project", fakeProject, "--session", sessionId!, "--json");
            Assert.True((long)waited["frame"]! >= (long)themed["frame"]! + 2);

            // 8. Live MCP end-to-end over stdio JSON-RPC against the same headless window
            string mcpInput = string.Join("\n", new[]
            {
                """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""",
                new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 2, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = "click", ["arguments"] = new JsonObject { ["target"] = "#inc-btn", ["session"] = sessionId } } }.ToJsonString(),
                new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 3, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = "get_tree", ["arguments"] = new JsonObject { ["target"] = "#count-label", ["session"] = sessionId } } }.ToJsonString(),
                new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 4, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = "get_accessibility_tree", ["arguments"] = new JsonObject { ["session"] = sessionId } } }.ToJsonString(),
                new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 5, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = "set_theme", ["arguments"] = new JsonObject { ["theme"] = "light", ["session"] = sessionId } } }.ToJsonString(),
                new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 6, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = "screenshot", ["arguments"] = new JsonObject { ["scale"] = 1, ["session"] = sessionId } } }.ToJsonString(),
                new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 7, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = "get_console_logs", ["arguments"] = new JsonObject { ["session"] = sessionId } } }.ToJsonString(),
                new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 8, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = "devtools_call", ["arguments"] = new JsonObject { ["method"] = "App.getInfo", ["session"] = sessionId } } }.ToJsonString(),
            });

            using var reader = new StringReader(mcpInput);
            using var writer = new StringWriter();
            using var stderr = new StringWriter();
            using var mcp = new DebugCommand.McpServer(new DebugCommand.McpOptions { Project = fakeProject }, stderr);
            await mcp.RunAsync(reader, writer, CancellationToken.None);

            string[] responses = writer.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Assert.Equal(8, responses.Length);

            // Click incremented count from 2 -> 3
            var treeResp = JsonNode.Parse(responses[2])!.AsObject();
            string treePayload = (string)treeResp["result"]!["content"]![0]!["text"]!;
            Assert.Contains("Count:3", treePayload);

            // Accessibility tree returned button
            var a11yResp = JsonNode.Parse(responses[3])!.AsObject();
            Assert.Contains("Increment counter", (string)a11yResp["result"]!["content"]![0]!["text"]!);

            // Theme switched back to light
            var themeResp = JsonNode.Parse(responses[4])!.AsObject();
            Assert.Contains("\"theme\":\"light\"", (string)themeResp["result"]!["content"]![0]!["text"]!);

            // Screenshot returned inline base64 PNG image
            var shotResp = JsonNode.Parse(responses[5])!.AsObject();
            var shotContent = shotResp["result"]!["content"]!.AsArray();
            Assert.Equal(2, shotContent.Count);
            Assert.Equal("image", (string)shotContent[1]!["type"]!);
            Assert.Equal("image/png", (string)shotContent[1]!["mimeType"]!);
            byte[] pngBytes = Convert.FromBase64String((string)shotContent[1]!["data"]!);
            using (var mcpBmp = PngCodec.Decode(pngBytes))
            {
                Assert.Equal(1024, mcpBmp.Size.Width);
                Assert.Equal(640, mcpBmp.Size.Height);
            }

            // Console logs returned our boot message
            var logsResp = JsonNode.Parse(responses[6])!.AsObject();
            Assert.Contains("booted headless demo", (string)logsResp["result"]!["content"]![0]!["text"]!);

            // Raw DevTools RPC returned app info
            var rpcResp = JsonNode.Parse(responses[7])!.AsObject();
            Assert.Null(rpcResp["result"]!["isError"]);
            Assert.Contains("renderBackend", (string)rpcResp["result"]!["content"]![0]!["text"]!);
        }
        finally
        {
            platform?.Exit();
            stopped.Wait(TimeSpan.FromSeconds(5));
            try { Directory.Delete(tempDir, recursive: true); } catch (IOException) { }
        }
    }

    static (int ExitCode, string Output, string Error) RunCli(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int code = CliApplication.Run(args, output, error);
        return (code, output.ToString(), error.ToString());
    }

    static JsonObject RunCliJson(params string[] args)
    {
        var (code, output, error) = RunCli(args);
        Assert.True(code == 0, $"CLI failed ({code}): {output}\n{error}");
        return JsonNode.Parse(output)!.AsObject();
    }
}
