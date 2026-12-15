using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using AwAUI.Diagnostics.Json;
using AwAUI.Platform;

namespace AwAUI.DevTools;

internal sealed partial class InspectorModel
{
    public Clipboard? AgentClipboard { get; init; }
    public string AgentCopyLabel { get; private set; } = "Copy for Agent";
    public string SnapshotLabel { get; set; } = "";
    public void CaptureNamedSnapshot()
    {
        string label = SnapshotLabel.Trim();
        SnapshotLabel = "";
        TakeMemorySnapshot(label.Length > 80 ? label[..80] : label);
    }

    public bool BaselineLocked { get; private set; }
    public bool ReviewingRecording { get; private set; }
    public bool RecordingTruncated { get; private set; }
    public IReadOnlyList<PerfFrameEntry> RecordedFrames { get; private set; } = Array.Empty<PerfFrameEntry>();
    public const int ReviewPageSize = 60;
    public int ReviewStart { get; private set; }
    public PerfFrameEntry? DisplayFrame => PinnedFrame ?? (ReviewingRecording ? null : PerfLastFrame);

    public void SetBaselineLock(bool locked)
    {
        BaselineLocked = locked && BaselineSnapshotId > 0;
        BumpMemory();
    }

    public void LoadRecording()
    {
        if (!Connected || PerfRecording) return;
        EnsurePerfEnabled(() => Call("Perf.getRecording", null, r =>
        {
            if (r.IsError) PerfError = DescribeProtocolError("Loading recording", r);
            else AcceptRecording(r.ResultObject);
            BumpPerf();
        }));
    }

    void AcceptRecording(JsonObject o)
    {
        PerfError = null;
        var summary = o["summary"] as JsonObject;
        LastRecording = new PerfRecordingSummary
        {
            FrameCount = (int)Math.Max(0, PerfFrameEntry.ReadInt64(o["frameCount"])),
            Fps = PerfFrameEntry.ReadNullableDouble(summary?["fps"]),
            AvgFrameMs = PerfFrameEntry.ReadNullableDouble(summary?["avgFrameMs"]) ?? 0,
            P95FrameMs = PerfFrameEntry.ReadNullableDouble(summary?["p95FrameMs"]) ?? 0,
            MaxFrameMs = PerfFrameEntry.ReadNullableDouble(summary?["maxFrameMs"]) ?? 0,
            DroppedFrames = (int)Math.Max(0, PerfFrameEntry.ReadInt64(summary?["droppedFrames"])),
        };
        var frames = new List<PerfFrameEntry>();
        if (o["frames"] is JsonArray array)
            foreach (var item in array)
                if (PerfFrameEntry.Parse(item) is { } frame) frames.Add(frame);
        RecordedFrames = frames;
        RecordingTruncated = o["truncated"] is JsonBoolean b && b.GetBoolean();
        ReviewSlowest();
    }

    public IReadOnlyList<PerfFrameEntry> ChartFrames
    {
        get
        {
            if (!ReviewingRecording) return PerfHistory;
            int end = Math.Min(ReviewStart + ReviewPageSize, RecordedFrames.Count);
            var frames = new List<PerfFrameEntry>(end - ReviewStart);
            for (int i = ReviewStart; i < end; i++) frames.Add(RecordedFrames[i]);
            return frames;
        }
    }

    public void ReviewSlowest()
    {
        int peak = 0;
        for (int i = 1; i < RecordedFrames.Count; i++)
            if (RecordedFrames[i].TotalMs > RecordedFrames[peak].TotalMs) peak = i;
        if (RecordedFrames.Count == 0) FollowLatest();
        else ReviewFrame(peak);
    }

    public void ReviewFrame(int index)
    {
        if (index < 0 || index >= RecordedFrames.Count) return;
        ReviewingRecording = true;
        ReviewStart = index / ReviewPageSize * ReviewPageSize;
        PinFrame(RecordedFrames[index]);
    }

    public void FollowLatest()
    {
        ReviewingRecording = false;
        PinFrame(null);
    }

    // Only copy diagnostic values. Never include UI text, input values, logs, request data or screenshots.
    internal string AgentReport()
    {
        var result = new StringBuilder("AwAUI DevTools | ").Append(ActivePanel).Append(" | target ").AppendLine(TargetId);
        if (ActivePanel == PanelTab.Performance)
        {
            result.AppendLine(ReviewingRecording ? "Recorded frame" : PinnedFrame != null ? "Pinned live sample" : "Latest live sample");
            if (DisplayFrame is { } f)
                result.AppendLine(FormattableString.Invariant($"Frame #{f.FrameId} total={f.TotalMs:0.###}ms dropped={f.Dropped} build={f.BuildMs:0.###} style={f.StyleMs:0.###} layout={f.LayoutMs:0.###} paint={f.PaintMs:0.###} raster={f.RasterMs:0.###} (ms)"));
            else result.AppendLine("No frame sampled.");
            if (ReviewingRecording && LastRecording is { } rec)
                result.AppendLine(FormattableString.Invariant($"Recording: {rec.FrameCount} frames; P95={rec.P95FrameMs:0.###}ms; truncated={RecordingTruncated}"));
        }
        else if (ActivePanel == PanelTab.Memory)
        {
            if (MemoryDiff is { } d)
                result.AppendLine(FormattableString.Invariant($"Snapshot #{d.BaselineId} to #{d.CurrentId}: managedBytesDelta={d.ManagedBytesDelta}, elementsDelta={d.ElementsDelta}, componentsDelta={d.ComponentsDelta}, bitmapsDelta={d.BitmapsDelta}. Growth alone does not prove a leak."));
            else if (Memory is { } mem)
                result.AppendLine(FormattableString.Invariant($"Managed bytes={mem.ManagedBytes}, components={mem.Components}. No comparison selected."));
            else result.AppendLine("No memory sample.");
        }
        else if (Selected is { } node)
        {
            result.AppendLine("Selected element: e" + node.Id.ToString(CultureInfo.InvariantCulture) + " (window-local; confirm the matching window before inspecting).");
            if (Box is { } box)
                result.AppendLine(FormattableString.Invariant($"Border box: {box.Width:0.##} x {box.Height:0.##} px; content: {box.ContentWidth:0.##} x {box.ContentHeight:0.##} px."));
            if (ExplainLayout && _parentBox is { } parent)
                result.AppendLine(FormattableString.Invariant($"Parent content: {parent.ContentWidth:0.##} x {parent.ContentHeight:0.##} px."));
        }
        return result.Append("Resolve the app window with awaui debug sessions --probe --json.").ToString();
    }

    public async void CopyForAgent()
    {
        if (AgentClipboard is null) return;
        var panel = ActivePanel;
        bool copied;
        try { copied = await AgentClipboard.SetTextAsync(AgentReport()).ConfigureAwait(false); }
        catch (Exception) { copied = false; }
        _dispatcher.Post(() =>
        {
            if (panel != ActivePanel) return;
            AgentCopyLabel = copied ? "Copied for Agent" : "Copy failed";
            ChromeRevision.Value++;
        });
    }
}
