using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using AwAUI;
using AwAUI.Svg;
using StreamMark.AwAUI.Extensions;
using StreamMark.Mermaid;
using StreamMark.Mermaid.Engine;

namespace AwAUI.Markdown.Mermaid.UnitTests;

/// <summary>
/// Regression tests for GitHub Issue #117: complex branching flowcharts with CJK+ASCII labels,
/// multi-branch convergence to shared error nodes, corner-fillet edge routing, edge label pill
/// borders, and modern light/dark Native theme styling.
/// </summary>
public sealed class FlowchartOptimizationTests
{
    private const string Issue117ReproDiagram = """
        flowchart TD
            A[开始执行生产环境 Database & Host 一致性巡检任务] --> B[加载目标集群配置文件 cluster-prod/topology.yaml 与凭据]
            B --> C{校验数据库连接串与 TLS 证书是否有效?}
            C -->|校验失败| ERR[记录异常上下文并触发告警通知 / 中止本次巡检流程]
            C -->|通过| D{检查主从延迟 Replication Lag 是否低于阈值 500ms?}
            D -->|延迟过高| ERR
            D -->|正常| E[拉取远端 PostgreSQL schema_migrations 与表结构快照]
            E --> F{比对基准库与目标库 Schema / 索引定义是否一致?}
            F -->|查询异常| ERR
            F -->|存在差异| DBDIFF[输出 Database Schema Diff 报告并标记待人工审批]
            F -->|完全一致| G{校验目标 Host 节点 sysctl / systemd 与容器运行时配置?}
            G -->|SSH 超时| ERR
            G -->|配置漂移| HOSTDIFF[生成 Host 配置漂移明细并推送至运维工单系统]
            G -->|一致| H[汇总数据库与宿主机巡检指标并写入审计日志]
            H --> I[执行最终一致性签名校验 SHA-256 Digest]
            I --> J{归档巡检快照至对象存储 OSS/S3 是否成功?}
            J -->|上传失败| ERR
            J -->|成功| OK[巡检通过：所有 Database 与 Host 状态健康且一致]
            DBDIFF --> ERR
            HOSTDIFF --> ERR
        """;

    private static double SvgWidth(string svg) =>
        double.Parse(Regex.Match(svg, "width=\"([\\d.]+)\"").Groups[1].Value, CultureInfo.InvariantCulture);

    private static double SvgHeight(string svg) =>
        double.Parse(Regex.Match(svg, "height=\"([\\d.]+)\"").Groups[1].Value, CultureInfo.InvariantCulture);

    private static IEnumerable<(string Command, double[] Values)> ParsePathCommands(string d)
    {
        foreach (Match m in Regex.Matches(d, "([MLC])([^MLC]*)"))
        {
            double[] values = [.. Regex.Matches(m.Groups[2].Value, @"-?[\d.]+").Select(n => double.Parse(n.Value, CultureInfo.InvariantCulture))];
            yield return (m.Groups[1].Value, values);
        }
    }

    [Fact]
    public void Issue117Repro_EliminatesWavyCubicSCurvesAndUsesCleanCornerFillets()
    {
        string svg = MermaidRenderer.RenderSvg(Issue117ReproDiagram, new MermaidRenderOptions
        {
            Theme = MermaidTheme.Native,
            IsDark = false,
            RoundedEdges = true,
        });

        var parsed = SvgDocument.Parse(svg);
        Assert.True(parsed.IntrinsicSize.Width > 0 && parsed.IntrinsicSize.Height > 0);

        // Extract edge paths (drawn with fill="none" and marker-end)
        var edgePaths = Regex.Matches(svg, "<path d=\"([^\"]+)\" fill=\"none\"[^>]*marker-end=")
            .Select(m => m.Groups[1].Value)
            .ToList();
        Assert.True(edgePaths.Count >= 18, $"Expected at least 18 edge paths, got {edgePaths.Count}");

        int straightSegments = 0;
        int cornerFillets = 0;
        foreach (string d in edgePaths)
        {
            double x = 0, y = 0;
            foreach (var (cmd, v) in ParsePathCommands(d))
            {
                switch (cmd)
                {
                    case "M":
                        (x, y) = (v[0], v[1]);
                        break;
                    case "L":
                        straightSegments++;
                        (x, y) = (v[0], v[1]);
                        break;
                    case "C":
                        cornerFillets++;
                        double dx = Math.Abs(v[4] - x);
                        double dy = Math.Abs(v[5] - y);
                        // Small-radius corner fillets stay within MaxCornerRadius (6px), never full-height S-curves
                        Assert.True(dx <= 7.0 && dy <= 7.0, $"Found oversized cubic curve ({dx:F2} x {dy:F2}) in path: {d}");
                        (x, y) = (v[4], v[5]);
                        break;
                }
            }
        }

        Assert.True(straightSegments > cornerFillets, "Edges should consist primarily of crisp straight segments with small corner fillets.");
    }

    [Fact]
    public void Issue117Repro_MultiErrorBranchesShareTidyStraightChannelsWithoutOscillation()
    {
        var limits = new MermaidResourceLimits();
        var doc = MermaidPreprocessor.Process(Issue117ReproDiagram, limits);
        var chart = new FlowchartParser(limits);
        chart.Parse(doc);

        var options = new MermaidRenderOptions { Theme = MermaidTheme.Native };
        List<LayoutNode> nodes = [];
        foreach (var n in chart.Nodes)
        {
            var lines = SvgBuilder.LayoutLabelLines(n.Label, options.FontSize, options.MaxNodeLabelWidth);
            var (tw, th) = SvgBuilder.MeasureLines(lines, options.FontSize);
            nodes.Add(new LayoutNode { Id = n.Id, Width = Math.Max(76, tw + 28), Height = Math.Max(38, th + 20), Shape = n.Shape });
        }
        List<LayoutEdge> edges = [.. chart.Edges.Select(e => new LayoutEdge { SourceId = e.Source, TargetId = e.Target, Label = e.Link.Label, MinLength = e.Link.Length })];

        var layout = LayeredGraphLayout.Compute(nodes, edges, chart.Subgraphs, chart.Direction, limits);
        var errEdges = layout.Edges.Where(e => e.TargetId == "ERR" && e.SourceId is "C" or "D" or "F" or "G" or "J").ToList();
        Assert.Equal(5, errEdges.Count);

        foreach (var edge in errEdges)
        {
            // Count horizontal segments (|dx| > 1): a tidy channel from source -> vertical channel -> target
            // needs at most 2 horizontal legs (exit to channel, enter ERR), never oscillating back and forth.
            int horizontalLegs = 0;
            for (int i = 1; i < edge.Points.Count; i++)
            {
                if (Math.Abs(edge.Points[i].X - edge.Points[i - 1].X) > 1.0) horizontalLegs++;
            }
            Assert.True(horizontalLegs <= 2, $"{edge.SourceId} -> ERR had {horizontalLegs} horizontal bends (oscillating): {string.Join(" -> ", edge.Points)}");
        }
    }

    [Fact]
    public void AutoNodeLabelWrapping_BoundsWidthAndHandlesCjkAsciiAndExplicitBreaks()
    {
        string wrappedSvg = MermaidRenderer.RenderSvg(Issue117ReproDiagram, new MermaidRenderOptions
        {
            Theme = MermaidTheme.Native,
            MaxNodeLabelWidth = 200,
        });
        string unwrappedSvg = MermaidRenderer.RenderSvg(Issue117ReproDiagram, new MermaidRenderOptions
        {
            Theme = MermaidTheme.Native,
            MaxNodeLabelWidth = 0,
        });

        double wrappedWidth = SvgWidth(wrappedSvg);
        double unwrappedWidth = SvgWidth(unwrappedSvg);
        Assert.True(wrappedWidth < unwrappedWidth * 0.85, $"Expected wrapped width ({wrappedWidth:F0}) to be much smaller than unwrapped ({unwrappedWidth:F0})");
        Assert.True(SvgHeight(wrappedSvg) > SvgHeight(unwrappedSvg), "Auto-wrapped multi-line nodes should trade excess width for balanced vertical height.");

        // Every wrapped node text line should stay within MaxNodeLabelWidth (with tolerance for a single wide glyph)
        foreach (Match m in Regex.Matches(wrappedSvg, "<text [^>]*font-size=\"14\"[^>]*>([^<]*)</text>"))
        {
            string line = WebUtility.HtmlDecode(m.Groups[1].Value);
            double lineWidth = SvgBuilder.MeasureText(line, 14);
            Assert.True(lineWidth <= 200 + 16, $"Node line \"{line}\" exceeded MaxNodeLabelWidth ({lineWidth:F1}px)");
        }

        // Explicit <br> and \n breaks must be preserved both when wrapping is enabled and when disabled
        const string explicitBreaks = """
            flowchart TD
                A["第一行标题<br>第二行较长的 PostgreSQL/Host 状态校验说明文本用于验证自动换行"] --> B["Line One\nLine Two"]
            """;
        foreach (double maxWidth in new[] { 180.0, 0.0 })
        {
            string svg = MermaidRenderer.RenderSvg(explicitBreaks, new MermaidRenderOptions { MaxNodeLabelWidth = maxWidth });
            string[] texts = [.. Regex.Matches(svg, "<text [^>]*>([^<]*)</text>").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value))];
            Assert.Contains("第一行标题", texts);
            Assert.Contains("Line One", texts);
            Assert.Contains("Line Two", texts);
            if (maxWidth > 0)
            {
                Assert.True(texts.Length >= 5, $"Expected long second line to wrap at maxWidth={maxWidth}, got {texts.Length} lines.");
            }
            else
            {
                Assert.Equal(4, texts.Length);
            }
        }
    }

    [Fact]
    public void EdgeLabelPill_RendersCrispBorderAndHonorsOverridesInLightAndDark()
    {
        const string diagram = """
            flowchart TD
                A[开始] -->|校验失败| ERR[异常]
                A -->|通过| OK[完成]
            """;

        foreach (var theme in Enum.GetValues<MermaidTheme>())
        {
            foreach (bool isDark in new[] { false, true })
            {
                var options = new MermaidRenderOptions { Theme = theme, IsDark = isDark };
                var palette = MermaidPalette.Resolve(options);
                string svg = MermaidRenderer.RenderSvg(diagram, options);

                Assert.Contains($"fill=\"{palette.EdgeLabelHex}\" stroke=\"{palette.EdgeLabelBorderHex}\" stroke-width=\"1\"", svg, StringComparison.Ordinal);
                Assert.Contains($"fill=\"{palette.EdgeLabelTextHex}\" font-size=\"12\"", svg, StringComparison.Ordinal);
                SvgDocument.Parse(svg);
            }
        }

        // Custom edge label overrides
        string customSvg = MermaidRenderer.RenderSvg(diagram, new MermaidRenderOptions
        {
            Theme = MermaidTheme.Native,
            EdgeLabelBg = "#fef3c7",
            EdgeLabelBorder = "#f59e0b",
            EdgeLabelText = "#92400e",
        });
        Assert.Contains("fill=\"#fef3c7\" stroke=\"#f59e0b\" stroke-width=\"1\"", customSvg, StringComparison.Ordinal);
        Assert.Contains("fill=\"#92400e\" font-size=\"12\"", customSvg, StringComparison.Ordinal);
    }

    [Fact]
    public void MermaidDiagramRenderer_DefaultsToModernNativeThemeAcrossLightAndDark()
    {
        var renderer = new MermaidDiagramRenderer();
        Assert.Equal(MermaidTheme.Native, renderer.Theme);

        var lightCtx = new DiagramRenderContext(
            IsDark: false,
            Foreground: Color.FromRgb(0x18, 0x18, 0x1B),
            Background: Color.White,
            Accent: Color.FromRgb(0x3B, 0x82, 0xF6),
            FontFamily: "Inter",
            FontSize: 14);
        var darkCtx = new DiagramRenderContext(
            IsDark: true,
            Foreground: Color.FromRgb(0xE6, 0xED, 0xF3),
            Background: Color.FromRgb(0x16, 0x1B, 0x22),
            Accent: Color.FromRgb(0x58, 0xA6, 0xFF),
            FontFamily: "Inter",
            FontSize: 14);

        using var lightResult = Assert.IsType<SvgDiagramResult>(renderer.Render(Issue117ReproDiagram, lightCtx));
        using var darkResult = Assert.IsType<SvgDiagramResult>(renderer.Render(Issue117ReproDiagram, darkCtx));

        // Modern Native light mode should avoid the pale-purple mermaid.js default fill
        Assert.DoesNotContain("fill=\"#ececff\"", lightResult.Svg, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("stroke=\"#9370db\"", lightResult.Svg, StringComparison.OrdinalIgnoreCase);
        // Dark mode uses distinct dark node surface and light text
        Assert.NotEqual(lightResult.Svg, darkResult.Svg);
        Assert.Contains("fill=\"#e6edf3\"", darkResult.Svg, StringComparison.OrdinalIgnoreCase);

        // Explicit MermaidJs theme remains available and coherent
        var classicRenderer = new MermaidDiagramRenderer { Theme = MermaidTheme.MermaidJs };
        using var classicLight = Assert.IsType<SvgDiagramResult>(classicRenderer.Render("flowchart TD\nA --> B", lightCtx));
        Assert.Contains("fill=\"#ececff\"", classicLight.Svg, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AppendEdgePath_SimplifiesCollinearPointsAndClampsCornerFillets()
    {
        // Collinear points merge into a single straight segment with no curves
        var straight = new LayoutEdge
        {
            SourceId = "A",
            TargetId = "B",
            Points = [(10, 0), (10, 20), (10, 40), (10, 100)],
        };
        Assert.Equal("M 10 0 L 10 100", LayeredGraphLayout.BuildEdgePath(straight, rounded: true));

        // Short lateral offset clamps fillet radius to half the shorter segment (4px -> radius 2px)
        var shortJog = new LayoutEdge
        {
            SourceId = "A",
            TargetId = "B",
            Points = [(10, 0), (10, 30), (14, 30), (14, 60)],
        };
        string roundedPath = LayeredGraphLayout.BuildEdgePath(shortJog, rounded: true);
        string sharpPath = LayeredGraphLayout.BuildEdgePath(shortJog, rounded: false);
        Assert.Equal("M 10 0 L 10 30 L 14 30 L 14 60", sharpPath);
        Assert.Contains("L 10 28", roundedPath, StringComparison.Ordinal);
        Assert.Contains("L 14 60", roundedPath, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Matches(roundedPath, " C ").Count);
    }

    [Fact]
    public void BackEdgesAndConvergenceToSharedNode_RenderWithoutWavyCurves()
    {
        const string cyclic = """
            flowchart TD
                A[初始化巡检任务] --> C{连接检查}
                C -->|失败| ERR[统一错误处理与告警]
                C -->|通过| D{延迟检查}
                D -->|失败| ERR
                D -->|通过| F{Schema 比对}
                F -->|差异| DBDIFF[数据库差异报告]
                F -->|失败| ERR
                F -->|一致| G{Host 配置比对}
                G -->|差异| HOSTDIFF[主机配置差异报告]
                G -->|失败| ERR
                G -->|一致| J{结果归档}
                J -->|失败| ERR
                J -->|成功| OK[巡检完成]
                ERR -.->|自动重试| C
            """;

        string svg = MermaidRenderer.RenderSvg(cyclic, new MermaidRenderOptions { Theme = MermaidTheme.Native, IsDark = true });
        SvgDocument.Parse(svg);
        var edgePaths = Regex.Matches(svg, "<path d=\"([^\"]+)\" fill=\"none\"[^>]*marker-end=")
            .Select(m => m.Groups[1].Value)
            .ToList();
        Assert.Equal(14, edgePaths.Count);
        foreach (string d in edgePaths)
        {
            double x = 0, y = 0;
            foreach (var (cmd, v) in ParsePathCommands(d))
            {
                if (cmd == "M") (x, y) = (v[0], v[1]);
                else if (cmd == "L") (x, y) = (v[0], v[1]);
                else if (cmd == "C")
                {
                    Assert.True(Math.Abs(v[4] - x) <= 7.0 && Math.Abs(v[5] - y) <= 7.0, $"Oversized cubic segment in cyclic path: {d}");
                    (x, y) = (v[4], v[5]);
                }
            }
        }
    }
}
