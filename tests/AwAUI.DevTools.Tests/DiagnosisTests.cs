using System;
using System.Linq;
using AwAUI.Diagnostics;
using AwAUI.Diagnostics.Protocol;

namespace AwAUI.DevTools.Tests;

public class DiagnosisTests
{
    [Fact]
    public void Reasons_follow_selection_and_report_measured_parent_box()
    {
        using var h = new Harness();
        h.Open();
        h.ClickPanel(h.PanelRow(h.AppById("count").UniqueId)!);
        h.ClickPanel(h.PanelById("dt-why-layout")!);
        h.Settle();
        var reasons = h.PanelById("dt-layout-reasons")!.TextContent;
        Assert.Contains("Border box:", reasons);
        Assert.Contains("Parent (", reasons);
        Assert.Contains("width:", reasons);
        h.ClickPanel(h.PanelById("dt-why-layout")!);
        Assert.Null(h.PanelById("dt-layout-reasons"));
    }

    [Fact]
    public void Correlation_opens_a_matching_log_and_excludes_outside_entries()
    {
        using var h = new Harness();
        h.Open();
        var m = h.Model;
        h.ClickPanel(h.PanelById("dt-panel-performance")!);
        Assert.False(m.NetworkEnabled);
        h.ClickPanel(h.PanelById("dt-link-events")!);
        h.Settle();
        Assert.True(m.NetworkEnabled);
        h.App.DevTools!.Agent.Console.Log(LogLevel.Info, "layout sample");
        h.Settle();
        var ts = m.ConsoleEntries.Last(e => e.Message == "layout sample").TimestampMs;
        var frame = new PerfFrameEntry { Timestamp = (long)ts, FrameId = 72, TotalMs = 8 };
        m.PinFrame(frame);
        h.Settle();
        Assert.Contains("layout sample", h.PanelById("dt-related-timeline")!.TextContent);
        Assert.DoesNotContain(m.RelatedEvents(new PerfFrameEntry { Timestamp = (long)ts + 1000 }), e => e.Message == "layout sample");
        m.OpenRelatedEvent(m.RelatedEvents(frame).Single(e => e.Message == "layout sample"));
        h.Settle();
        Assert.Equal(PanelTab.Console, m.ActivePanel);
        Assert.False(m.NetworkEnabled);
        Assert.Equal("layout sample", m.ConsoleFilterQuery);
    }
}
