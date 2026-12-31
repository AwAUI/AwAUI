using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using AwAUI.Diagnostics.Json;
using AwAUI.Platform;
using AwAUI.UI;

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
    public IReadOnlyList<PerfFrameScreenshotEntry> RecordedScreenshots { get; private set; } = Array.Empty<PerfFrameScreenshotEntry>();
    public int SelectedScreenshotIndex { get; private set; } = -1;
    public PerfFrameScreenshotEntry? SelectedScreenshot =>
        SelectedScreenshotIndex >= 0 && SelectedScreenshotIndex < RecordedScreenshots.Count
            ? RecordedScreenshots[SelectedScreenshotIndex]
            : null;
    public bool FilmstripPlaying { get; private set; }
    public int FilmstripReplayFps { get; private set; } = 2;
    public bool FilmstripLightboxOpen { get; private set; }
    public bool FilmstripActualSize { get; private set; }
    int _screenshotEpoch;
    int _screenshotInFlight;
    readonly Queue<PerfFrameScreenshotEntry> _screenshotQueue = new();
    Timer? _filmstripTimer;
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

        ClearRecordedScreenshots();
        var shots = new List<PerfFrameScreenshotEntry>();
        if (o["screenshots"] is JsonArray shotArr)
            foreach (var item in shotArr)
                if (PerfFrameScreenshotEntry.Parse(item) is { } shot) shots.Add(shot);
        RecordedScreenshots = shots;
        SelectedScreenshotIndex = shots.Count > 0 ? 0 : -1;

        ReviewSlowest();
        // 最慢帧可能在录制末尾；横向列表首屏也要有缩略图。
        PrefetchScreenshotsAround(0);
    }

    void ClearRecordedScreenshots()
    {
        StopFilmstripReplay();
        FilmstripLightboxOpen = false;
        FilmstripActualSize = false;
        _screenshotEpoch++;
        _screenshotQueue.Clear();
        _screenshotInFlight = 0;
        RecordedScreenshots = Array.Empty<PerfFrameScreenshotEntry>();
        SelectedScreenshotIndex = -1;
    }

    public void OpenFilmstripLightbox()
    {
        if (SelectedScreenshot is null) return;
        FilmstripLightboxOpen = true;
        BumpPerf();
    }

    public void CloseFilmstripLightbox()
    {
        if (!FilmstripLightboxOpen) return;
        FilmstripLightboxOpen = false;
        BumpPerf();
    }

    public void ToggleFilmstripActualSize()
    {
        FilmstripActualSize = !FilmstripActualSize;
        BumpPerf();
    }

    public void SelectScreenshot(int index)
    {
        if (index < 0 || index >= RecordedScreenshots.Count) return;
        SelectedScreenshotIndex = index;
        var shot = RecordedScreenshots[index];
        PrefetchScreenshotsAround(index);
        // 同步选中该截图对应的录制帧，使帧柱状图和阶段耗时拆解联动
        for (int i = 0; i < RecordedFrames.Count; i++)
        {
            if (RecordedFrames[i].FrameId == shot.FrameId)
            {
                ReviewingRecording = true;
                ReviewStart = i / ReviewPageSize * ReviewPageSize;
                PinnedFrame = RecordedFrames[i];
                break;
            }
        }
        BumpPerf();
    }

    public void StepScreenshot(int delta)
    {
        if (RecordedScreenshots.Count == 0) return;
        int cur = SelectedScreenshotIndex < 0 ? 0 : SelectedScreenshotIndex;
        int next = Math.Clamp(cur + delta, 0, RecordedScreenshots.Count - 1);
        if (next != SelectedScreenshotIndex) SelectScreenshot(next);
    }

    public void ToggleFilmstripReplay()
    {
        if (FilmstripPlaying)
        {
            StopFilmstripReplay();
            BumpPerf();
            return;
        }
        if (RecordedScreenshots.Count < 2) return;
        FilmstripPlaying = true;
        if (SelectedScreenshotIndex < 0 || SelectedScreenshotIndex >= RecordedScreenshots.Count - 1)
            SelectScreenshot(0);
        ScheduleFilmstripTick();
        BumpPerf();
    }

    public void CycleFilmstripReplayFps()
    {
        FilmstripReplayFps = FilmstripReplayFps switch
        {
            1 => 2,
            2 => 5,
            _ => 1,
        };
        if (FilmstripPlaying) ScheduleFilmstripTick();
        BumpPerf();
    }

    void ScheduleFilmstripTick()
    {
        _filmstripTimer?.Dispose();
        int intervalMs = Math.Max(100, 1000 / Math.Max(1, FilmstripReplayFps));
        _filmstripTimer = new Timer(static state =>
        {
            var self = (InspectorModel)state!;
            self._dispatcher.Post(self.OnFilmstripTick);
        }, this, intervalMs, intervalMs);
    }

    void OnFilmstripTick()
    {
        if (_disposed || !FilmstripPlaying || RecordedScreenshots.Count < 2)
        {
            StopFilmstripReplay();
            return;
        }
        int next = (SelectedScreenshotIndex + 1) % RecordedScreenshots.Count;
        SelectScreenshot(next);
    }

    void StopFilmstripReplay()
    {
        FilmstripPlaying = false;
        _filmstripTimer?.Dispose();
        _filmstripTimer = null;
    }

    void SyncScreenshotSelectionToFrame(PerfFrameEntry frame)
    {
        if (RecordedScreenshots.Count == 0) return;
        int best = -1;
        long bestDiff = long.MaxValue;
        for (int i = 0; i < RecordedScreenshots.Count; i++)
        {
            var shot = RecordedScreenshots[i];
            if (shot.FrameId == frame.FrameId)
            {
                best = i;
                break;
            }
            long diff = Math.Abs(shot.Timestamp - frame.Timestamp);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                best = i;
            }
        }
        if (best >= 0)
        {
            SelectedScreenshotIndex = best;
            PrefetchScreenshotsAround(best);
        }
    }

    public void PrefetchScreenshotsAround(int center)
    {
        if (RecordedScreenshots.Count == 0 || !Connected) return;
        int c = Math.Clamp(center, 0, RecordedScreenshots.Count - 1);
        EnqueueScreenshotLoad(RecordedScreenshots[c]);
        int radius = 12;
        for (int offset = 1; offset <= radius; offset++)
        {
            if (c + offset < RecordedScreenshots.Count) EnqueueScreenshotLoad(RecordedScreenshots[c + offset]);
            if (c - offset >= 0) EnqueueScreenshotLoad(RecordedScreenshots[c - offset]);
        }
        PumpScreenshotQueue();
    }

    void EnqueueScreenshotLoad(PerfFrameScreenshotEntry entry)
    {
        if (entry.Image is not null || entry.Loading) return;
        entry.Loading = true;
        _screenshotQueue.Enqueue(entry);
    }

    void PumpScreenshotQueue()
    {
        const int maxConcurrent = 4;
        if (!Connected || !_perfEnabled) return;
        int epoch = _screenshotEpoch;
        while (_screenshotInFlight < maxConcurrent && _screenshotQueue.Count > 0)
        {
            var entry = _screenshotQueue.Dequeue();
            if (entry.Image is not null)
            {
                entry.Loading = false;
                continue;
            }
            _screenshotInFlight++;
            Call("Perf.getFrameScreenshot", new JsonObject { ["id"] = entry.Id }, r =>
            {
                if (epoch != _screenshotEpoch) return;
                _screenshotInFlight = Math.Max(0, _screenshotInFlight - 1);
                entry.Loading = false;
                if (!r.IsError && r.Blobs.Count > 0)
                {
                    var bytes = r.Blobs[0].Data.ToArray();
                    entry.Image = ImageSource.FromBytes(bytes, "dt-filmstrip-" + (TargetId ?? "t") + "-" + entry.Id.ToString(CultureInfo.InvariantCulture));
                    BumpPerf();
                }
                PumpScreenshotQueue();
            });
        }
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
        StopFilmstripReplay();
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
        if (_disposed || AgentClipboard is null) return;
        var panel = ActivePanel;
        bool copied;
        try { copied = await AgentClipboard.SetTextAsync(AgentReport()).ConfigureAwait(false); }
        catch (Exception) { copied = false; }
        if (_disposed) return;
        _dispatcher.Post(() =>
        {
            if (_disposed || panel != ActivePanel) return;
            AgentCopyLabel = copied ? "Copied for Agent" : "Copy failed";
            ChromeRevision.Value++;
        });
    }

    // ------------------------------------------------------------ 快捷操作（显隐、滚动定位、复制选择器 / 源码位置、数值微调）

    readonly HashSet<long> _hiddenNodes = new();

    public string SelectorCopyLabel { get; private set; } = "Copy selector";
    public string? LastCopiedSource { get; private set; }

    public bool IsSelectedHidden
    {
        get
        {
            var el = EffectiveSelectedElement();
            if (el is null) return false;
            if (_hiddenNodes.Contains(el.Id)) return true;
            if (FindInlineBlock(el.Id) is { } inline)
            {
                foreach (var d in inline.Decls)
                    if (!d.Disabled && string.Equals(d.Name, "visibility", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(d.Value.Trim(), "hidden", StringComparison.OrdinalIgnoreCase))
                        return true;
            }
            return false;
        }
    }

    DomNode? EffectiveSelectedElement()
    {
        var n = Selected;
        if (n is null) return null;
        return n.IsText ? n.Parent : n;
    }

    StyleBlock? FindInlineBlock(long nodeId)
    {
        if (Styles is null) return null;
        foreach (var section in Styles.Sections)
            foreach (var block in section.Blocks)
                if (block.RuleId is null && block.NodeId == nodeId)
                    return block;
        return null;
    }

    /// <summary>切换选中元素的临时显隐（通过内联覆盖写回 <c>visibility: hidden !important</c>，不改动源码）。</summary>
    public void ToggleSelectedVisibility()
    {
        var el = EffectiveSelectedElement();
        if (el is null || !Connected) return;
        CancelEdit();
        bool currentlyHidden = IsSelectedHidden;
        var inline = FindInlineBlock(el.Id);
        string nextText;
        if (inline is not null)
        {
            var sb = new StringBuilder();
            bool removed = false;
            for (int i = 0; i < inline.Decls.Count; i++)
            {
                var d = inline.Decls[i];
                if (currentlyHidden && !d.Disabled
                    && string.Equals(d.Name, "visibility", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(d.Value.Trim(), "hidden", StringComparison.OrdinalIgnoreCase))
                {
                    removed = true;
                    continue;
                }
                if (sb.Length > 0) sb.Append(' ');
                if (d.Disabled) sb.Append("/* ");
                sb.Append(d.Name).Append(": ").Append(d.Value);
                if (d.Important) sb.Append(" !important");
                sb.Append(';');
                if (d.Disabled) sb.Append(" */");
            }
            if (!currentlyHidden)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append("visibility: hidden !important;");
            }
            else if (!removed)
            {
                // 节点被外部标记隐藏但内联中未出现，确保写回可见
                if (sb.Length > 0) sb.Append(' ');
                sb.Append("visibility: visible;");
            }
            nextText = sb.ToString();
            // 服务端拒绝以 '/' 结尾的声明块（包括注释闭合 "*/"），与 StyleBlock.BuildText 保持一致
            if (nextText.EndsWith("*/", StringComparison.Ordinal)) nextText += ";";
        }
        else
        {
            nextText = currentlyHidden ? "" : "visibility: hidden !important;";
        }

        if (currentlyHidden) _hiddenNodes.Remove(el.Id);
        else _hiddenNodes.Add(el.Id);

        long targetNodeId = el.Id;
        var target = new JsonObject { ["nodeId"] = targetNodeId };
        Call("Css.setStyleText", new JsonObject { ["target"] = target, ["text"] = nextText }, r =>
        {
            if (r.IsError)
            {
                if (currentlyHidden) _hiddenNodes.Add(targetNodeId);
                else _hiddenNodes.Remove(targetNodeId);
                StylesError = "Visibility toggle rejected: " + r.ErrorMessage;
            }
            else
            {
                StylesError = null;
            }
            RefreshStyles();
        });
        BumpStyles();
    }

    /// <summary>将选中元素滚动到视口可见区域（<c>Tree.scrollIntoView</c>）。</summary>
    public void ScrollSelectedIntoView()
    {
        var el = EffectiveSelectedElement();
        if (el is null || !Connected) return;
        Call("Tree.scrollIntoView", new JsonObject { ["nodeId"] = el.Id }, null);
    }

    /// <summary>为节点生成简洁稳定的 CSS 选择器（优先 <c>#id</c>，否则向上拼接最多 4 层路径）。</summary>
    public static string BuildSelector(DomNode node)
    {
        if (node.IsText && node.Parent is not null) node = node.Parent;
        if (!string.IsNullOrEmpty(node.ElementId)) return "#" + node.ElementId;

        var parts = new List<string>(4);
        for (var cur = node; cur is not null && parts.Count < 4; cur = cur.Parent)
        {
            if (cur.Tag is null || string.Equals(cur.Tag, "root", StringComparison.OrdinalIgnoreCase)) break;
            if (!string.IsNullOrEmpty(cur.ElementId))
            {
                parts.Add("#" + cur.ElementId);
                break;
            }
            var sb = new StringBuilder(cur.Tag);
            if (cur.Classes is { Length: > 0 } classes)
            {
                int added = 0;
                for (int i = 0; i < classes.Length && added < 3; i++)
                {
                    if (string.IsNullOrWhiteSpace(classes[i])) continue;
                    sb.Append('.').Append(classes[i]);
                    added++;
                }
            }
            parts.Add(sb.ToString());
        }
        if (parts.Count == 0) return node.Tag ?? "*";
        parts.Reverse();
        return string.Join(" > ", parts);
    }

    /// <summary>复制选中元素的 CSS 选择器到剪贴板。</summary>
    public async void CopySelectedSelector()
    {
        var el = EffectiveSelectedElement();
        if (_disposed || el is null || AgentClipboard is null) return;
        string selector = BuildSelector(el);
        long nodeId = el.Id;
        bool copied;
        try { copied = await AgentClipboard.SetTextAsync(selector).ConfigureAwait(false); }
        catch (Exception) { copied = false; }
        if (_disposed) return;
        _dispatcher.Post(() =>
        {
            if (_disposed || EffectiveSelectedElement()?.Id != nodeId) return;
            SelectorCopyLabel = copied ? "Copied!" : "Copy failed";
            BumpStyles();
        });
    }

    /// <summary>复制源码位置（<c>File.awaui:42</c>）到剪贴板。</summary>
    public async void CopySourceLocation(string location)
    {
        if (_disposed || string.IsNullOrWhiteSpace(location) || AgentClipboard is null) return;
        bool copied;
        try { copied = await AgentClipboard.SetTextAsync(location).ConfigureAwait(false); }
        catch (Exception) { copied = false; }
        if (!copied || _disposed) return;
        _dispatcher.Post(() =>
        {
            if (_disposed) return;
            LastCopiedSource = location;
            BumpStyles();
            ComponentsRevision.Value++;
        });
    }

    /// <summary>
    /// 样式值编辑框方向键微调（↑ / ↓ 按 ±1，Shift 按 ±10，Alt 或无单位小数按 ±0.1），并实时推送预览。
    /// </summary>
    public bool TryNudgeEditValue(int direction, bool fast, bool fine)
    {
        if (Editing is not { } edit) return false;
        string draft = EditDraft ?? "";
        if (!TryNudgeCssNumber(draft, direction, fast, fine, out string updated)) return false;
        EditDraft = updated;
        PreviewEdit(edit, updated);
        BumpStyles();
        return true;
    }

    internal static bool TryNudgeCssNumber(string input, int direction, bool fast, bool fine, out string updated)
    {
        updated = input;
        if (string.IsNullOrEmpty(input) || direction == 0) return false;

        int searchStart = 0;
        int colon = input.IndexOf(':');
        if (colon >= 0) searchStart = colon + 1;

        int numStart = -1;
        for (int i = searchStart; i < input.Length; i++)
        {
            char c = input[i];
            if (c == '#')
            {
                // 跳过整个十六进制颜色字面量 #rgb / #rrggbb / #rrggbbaa
                while (i + 1 < input.Length && IsHexDigit(input[i + 1])) i++;
                continue;
            }
            if (char.IsDigit(c) || ((c == '-' || c == '+') && i + 1 < input.Length && (char.IsDigit(input[i + 1]) || input[i + 1] == '.'))
                || (c == '.' && i + 1 < input.Length && char.IsDigit(input[i + 1])))
            {
                numStart = i;
                break;
            }
        }
        if (numStart < 0) return false;

        int numEnd = numStart;
        if (input[numEnd] is '-' or '+') numEnd++;
        bool hasDot = false;
        while (numEnd < input.Length)
        {
            char c = input[numEnd];
            if (char.IsDigit(c)) { numEnd++; continue; }
            if (c == '.' && !hasDot) { hasDot = true; numEnd++; continue; }
            break;
        }

        string numSlice = input.Substring(numStart, numEnd - numStart);
        if (!double.TryParse(numSlice, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
            return false;

        bool hasUnit = numEnd < input.Length && (char.IsLetter(input[numEnd]) || input[numEnd] == '%');
        double step = fast ? 10.0 : (fine || (!hasUnit && hasDot)) ? 0.1 : 1.0;
        double next = Math.Round(value + direction * step, 4, MidpointRounding.AwayFromZero);
        if (Math.Abs(next) < 1e-9) next = 0;
        string formatted = next.ToString("0.####", CultureInfo.InvariantCulture);
        updated = input.Substring(0, numStart) + formatted + input.Substring(numEnd);
        return true;
    }

    static bool IsHexDigit(char c) =>
        (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

    void PreviewEdit(EditState edit, string text)
    {
        if (!Connected || !edit.Block.Editable) return;
        string trimmed = text.Trim();
        if (trimmed.Length == 0) return;
        if (edit.Index < 0)
        {
            int colon = trimmed.IndexOf(':');
            if (colon <= 0) return;
            string name = trimmed.Substring(0, colon).Trim();
            string value = trimmed.Substring(colon + 1).Trim().TrimEnd(';').Trim();
            if (name.Length == 0 || value.Length == 0) return;
            ApplyBlockText(edit.Block, edit.Block.BuildText(-1, ParseValue(name, value, disabled: false)));
        }
        else
        {
            var old = edit.Block.Decls[edit.Index];
            ApplyBlockText(edit.Block, edit.Block.BuildText(edit.Index, ParseValue(old.Name, trimmed, old.Disabled)));
        }
    }
}
