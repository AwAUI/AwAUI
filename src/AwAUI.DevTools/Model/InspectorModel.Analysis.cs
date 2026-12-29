using System;
using System.Collections.Generic;
using System.Globalization;
using AwAUI.Diagnostics.Json;

namespace AwAUI.DevTools;

internal sealed partial class InspectorModel
{
    public bool ExplainLayout { get; private set; }
    BoxSnapshot? _parentBox;
    JsonObject? _layoutDetails;
    string? _parentDisplay;

    public void ToggleLayoutExplanation()
    {
        ExplainLayout = !ExplainLayout;
        if (ExplainLayout) RefreshStyles();
        BumpStyles();
    }

    void RefreshLayoutExplanation(DomNode node, int token)
    {
        _layoutDetails = null;
        _parentBox = null;
        _parentDisplay = null;
        if (!ExplainLayout) return;
        var styled = node.IsText ? node.Parent : node;
        if (styled is null) return;
        Call("Layout.getLayoutInfo", new JsonObject { ["nodeId"] = styled.Id }, r =>
        {
            if (token != _stylesToken || r.IsError) return;
            _layoutDetails = r.ResultObject;
            BumpStyles();
        });
        if (styled.Parent is not { } parent) return;
        Call("Layout.getBoxModel", new JsonObject { ["nodeId"] = parent.Id }, r =>
        {
            if (token != _stylesToken || r.IsError) return;
            _parentBox = BoxSnapshot.Parse(r.ResultObject);
            BumpStyles();
        });
        Call("Css.getComputedStyle", new JsonObject { ["nodeId"] = parent.Id }, r =>
        {
            if (token != _stylesToken || r.IsError || r.ResultObject["properties"] is not JsonArray props) return;
            foreach (var item in props)
                if (item is JsonObject p && p.GetStringOrDefault("name") == "display")
                    _parentDisplay = p.GetStringOrDefault("value");
            BumpStyles();
        });
    }

    static readonly string[] s_constraintNames = { "minWidth", "maxWidth", "minHeight", "maxHeight" };

    public List<string> LayoutReasons()
    {
        var rows = new List<string>();
        if (Box is not { } box) { rows.Add("Box measurements unavailable."); return rows; }
        static string Px(double value) => value.ToString("0.##", CultureInfo.InvariantCulture) + "px";
        rows.Add("Border box: " + Px(box.Width) + " × " + Px(box.Height) + "  ·  Content: " + Px(box.ContentWidth) + " × " + Px(box.ContentHeight));
        double horizontal = box.Padding.Left + box.Padding.Right + box.Border.Left + box.Border.Right;
        double vertical = box.Padding.Top + box.Padding.Bottom + box.Border.Top + box.Border.Bottom;
        if (horizontal > 0 || vertical > 0)
            rows.Add("Padding + border: width +" + Px(horizontal) + ", height +" + Px(vertical));
        if (_parentBox is { } parent)
        {
            rows.Add("Parent (" + (_parentDisplay ?? "display unknown") + ") content: " + Px(parent.ContentWidth) + " × " + Px(parent.ContentHeight));
            double available = parent.ContentWidth - box.Margin.Left - box.Margin.Right;
            double excess = box.Width - available;
            if (Math.Abs(excess) < 0.5 && Computed?.Exists(x => x.Name == "width" && x.Value == "auto") == true)
                rows.Add("Auto width fills the available " + Px(available) + " after horizontal margins.");
            if (box.Height + box.Margin.Top + box.Margin.Bottom > parent.ContentHeight + 0.5)
                rows.Add("Taller than parent content. Check min-height and overflow.");
            if (excess > 0.5) rows.Add("Margin box is " + Px(excess) + " wider than parent content. Check min-width and shrink.");
        }
        if (_layoutDetails?["constraints"] is JsonObject limits)
        {
            foreach (string name in s_constraintNames)
                if (PerfFrameEntry.ReadNullableDouble(limits[name]) is { } limit && double.IsFinite(limit) && limit < 1e8 && (limit > 0 || name.StartsWith("max", StringComparison.Ordinal)))
                {
                    double actual = name.EndsWith("Width", StringComparison.Ordinal) ? box.Width : box.Height;
                    rows.Add("Constraint: " + name + " " + Px(limit) + (Math.Abs(limit - actual) < 0.5 ? " (at limit)" : ""));
                }
        }
        if (_layoutDetails?["invalidatedBy"] is JsonObject by)
            rows.Add("Last invalidation: e" + PerfFrameEntry.ReadInt64(by["nodeId"]) + " · " + (by.GetStringOrDefault("property") ?? "unknown property"));
        if (Computed is null) return rows;
        foreach (var property in Computed)
        {
            string key = property.Name;
            if (key is not ("width" or "height" or "min-width" or "max-width" or "min-height" or "max-height" or "flex-grow" or "flex-shrink" or "flex-basis" or "box-sizing" or "position" or "display" or "overflow")) continue;
            if (property.Origin == "initial" && key is not ("width" or "height" or "display")) continue;
            string source = property.Origin;
            int overridden = 0;
            if (Styles != null)
                foreach (var section in Styles.Sections)
                    foreach (var block in section.Blocks)
                        foreach (var decl in block.Decls)
                        {
                            if (block.Inherited || decl.Name != key || decl.Disabled) continue;
                            if (!decl.IsActive) { overridden++; continue; }
                            source = block.IsInline ? "inline" : block.Selector;
                            if (!string.IsNullOrEmpty(block.Source)) source += " · " + block.Source;
                        }
            rows.Add(key + ": " + property.Value + "  ·  " + source + (overridden > 0 ? " (" + overridden + " overridden)" : ""));
        }
        return rows;
    }

    public bool LinkEvents { get; private set; }
    public void ToggleEventLinks()
    {
        LinkEvents = !LinkEvents;
        if (LinkEvents) { ActivateNetworkPanel(); ActivateConsolePanel(); }
        else if (ActivePanel != PanelTab.Network) DeactivateNetworkPanel();
        BumpPerf();
    }

    internal sealed record RelatedEvent(double Offset, string Text, string? RequestId, string? Message);

    // All three protocols use UTC Unix milliseconds. A frame timestamp marks its end.
    internal List<RelatedEvent> RelatedEvents(PerfFrameEntry frame)
    {
        var events = new List<RelatedEvent>();
        if (frame.Timestamp <= 0) return events;
        double from = frame.Timestamp - frame.TotalMs - 100;
        double to = frame.Timestamp + 100;
        foreach (var item in NetworkRequests)
        {
            if (item.TimestampMs <= 0 || item.TimestampMs > to) continue;
            if (item.Completed && item.TimestampMs + item.DurationMs < from) continue;
            string path = Uri.TryCreate(item.Url, UriKind.Absolute, out var uri) ? uri.AbsolutePath : "request";
            events.Add(new(item.TimestampMs - frame.Timestamp, item.Method + " " + path + " · " +
                (item.Failed ? "failed" : !item.Completed ? "pending" : item.Status + " · " + DevToolsFormat.Ms(item.DurationMs)), item.Id, null));
        }
        foreach (var log in ConsoleEntries)
            if (log.TimestampMs >= from && log.TimestampMs <= to)
                events.Add(new(log.TimestampMs - frame.Timestamp, log.Level + " · " + log.Message, null, log.Message));
        events.Sort((a, b) => a.Offset.CompareTo(b.Offset));
        return events;
    }

    /// <summary>
    /// 最多取 <paramref name="max"/> 个离帧最近（|偏移| 最小）的事件，再按时间顺序返回。帧附近日志很多时，
    /// 取“最早的若干条”会把恰好与帧重叠的请求挤掉，而它正是最相关的一条。
    /// </summary>
    internal static List<RelatedEvent> NearestEvents(List<RelatedEvent> events, int max)
    {
        if (events.Count <= max) return events;
        var nearest = new List<RelatedEvent>(events);
        nearest.Sort((a, b) => Math.Abs(a.Offset).CompareTo(Math.Abs(b.Offset)));
        nearest.RemoveRange(max, nearest.Count - max);
        nearest.Sort((a, b) => a.Offset.CompareTo(b.Offset));
        return nearest;
    }

    public void OpenRelatedEvent(RelatedEvent item)
    {
        if (item.RequestId is { } id)
        {
            SetPanelTab(PanelTab.Network);
            SetNetworkFilterQuery("");
            SetNetworkFilterKind(NetworkFilterKind.All);
            SelectNetworkRequest(id);
        }
        else
        {
            SetPanelTab(PanelTab.Console);
            SetConsoleLevelFilter(ConsoleLevelFilter.All);
            SetConsoleFilterQuery(item.Message);
        }
    }
}
