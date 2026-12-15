using System;
using System.Collections.Generic;
using System.Globalization;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.DevTools;

/// <summary>
/// Network 面板（对标浏览器 DevTools Network）：
/// 仅在用户切换到此页签时自动调用 <c>Network.enable</c> 开始拦截 .NET 全量请求，离开即停。
/// </summary>
internal sealed class NetworkView : Component
{
    readonly InspectorModel _m;
    readonly PanelRefs _refs;

    public NetworkView(InspectorModel m, PanelRefs refs)
    {
        _m = m;
        _refs = refs;
    }

    protected override Node Build()
    {
        _ = _m.NetworkRevision.Value;
        _ = _m.ThemeRevision.Value;
        var view = _m.GetFilteredNetworkView();
        var filtered = view.Rows;
        var selected = _m.SelectedNetworkRequest;

        var tableChildren = new NodeList();
        if (_m.NetworkError is { } err)
            tableChildren.Add(new UIText { Class = "dt-error", Id = "dt-net-error", Children = [err] });

        tableChildren.Add(TableHeader());
        tableChildren.Add(TableBody(filtered, view.MinTs, view.SpanMs));

        var splitChildren = new NodeList
        {
            new Div { Class = "dt-net-table-wrap", Children = tableChildren },
        };
        if (selected is not null)
            splitChildren.Add(DetailPane(selected));

        return new Div
        {
            Class = "dt-full-pane",
            Id = "dt-network-view",
            Children =
            [
                SubBar(),
                new Div { Class = "dt-net-split", Children = splitChildren },
                SummaryBar(filtered.Count, _m.NetworkRequests.Count, view.TotalBytes, view.AvgMs),
            ],
        };
    }

    Node SubBar()
    {
        Node Chip(string label, NetworkFilterKind kind, string id) => new Button
        {
            Key = id,
            Id = id,
            Class = _m.NetworkFilterKind == kind ? "dt-chip on" : "dt-chip",
            OnClick = _ => _m.SetNetworkFilterKind(kind),
            Children = [label],
        };

        return new Div
        {
            Class = "dt-subbar",
            Children =
            [
                new Button
                {
                    Id = "dt-net-record",
                    Class = _m.NetworkRecording ? "dt-btn danger" : "dt-btn",
                    OnClick = _ => _m.ToggleNetworkRecording(),
                    Children = [_m.NetworkRecording ? "● Recording" : "○ Paused"],
                },
                new Button
                {
                    Id = "dt-net-clear",
                    Class = "dt-btn",
                    OnClick = _ => _m.ClearNetwork(),
                    Children =
                    [
                        new AwAUI.UI.Svg(DevToolsIcons.Clear(_m.DarkTheme)) { Width = 13, Height = 13 },
                        "Clear",
                    ],
                },
                new Div { Class = "dt-sep" },
                new Input
                {
                    Id = "dt-net-filter",
                    Class = "dt-search-input",
                    Style = "max-width:240px",
                    Value = _m.NetworkFilterQuery,
                    Placeholder = "Filter URL, method, status…",
                    OnInput = e => _m.SetNetworkFilterQuery(e.Value),
                },
                new Div
                {
                    Class = "dt-filter-group",
                    Children =
                    [
                        Chip("All", NetworkFilterKind.All, "dt-net-filter-all"),
                        Chip("JSON", NetworkFilterKind.Json, "dt-net-filter-json"),
                        Chip("Text", NetworkFilterKind.Text, "dt-net-filter-text"),
                        Chip("Media", NetworkFilterKind.Media, "dt-net-filter-media"),
                        Chip("Errors", NetworkFilterKind.Errors, "dt-net-filter-errors"),
                    ],
                },
                new Div { Class = "dt-spacer" },
                new UIText
                {
                    Class = _m.NetworkRecording ? "dt-pill ok" : "dt-pill warn",
                    Id = "dt-net-capture-state",
                    Children = [_m.NetworkRecording ? "Intercepting .NET HTTP" : "Paused"],
                },
            ],
        };
    }

    static Node TableHeader() => new Div
    {
        Class = "dt-net-head",
        Children =
        [
            new UIText { Class = "dt-net-col-name", Children = ["Name"] },
            new UIText { Class = "dt-net-col-method", Children = ["Method"] },
            new UIText { Class = "dt-net-col-status", Children = ["Status"] },
            new UIText { Class = "dt-net-col-type", Children = ["Type"] },
            new UIText { Class = "dt-net-col-size", Children = ["Size"] },
            new UIText { Class = "dt-net-col-time", Children = ["Time"] },
            new UIText { Class = "dt-net-col-wf", Children = ["Waterfall"] },
        ],
    };

    Node TableBody(IReadOnlyList<NetworkRequestEntry> rows, double minTs, double spanMs)
    {
        var list = new NodeList();
        float offset = 0f;
        if (rows.Count == 0)
        {
            list.Add(new Div
            {
                Class = "dt-net-empty",
                Id = "dt-net-empty",
                Children =
                [
                    new UIText
                    {
                        Class = "dt-net-empty-title",
                        Children = [_m.NetworkRequests.Count == 0 ? "Recording .NET network activity…" : "No matching requests"],
                    },
                    new UIText
                    {
                        Children =
                        [
                            _m.NetworkRequests.Count == 0
                                ? "Perform any HttpClient request in the app. Interception is only active while this tab is open."
                                : "Adjust or clear the filter to view captured requests.",
                        ],
                    },
                ],
            });
        }
        else
        {
            // O(可见行数) 虚拟化：无论 50 条还是 500 条请求，每帧仅构建视口内的行
            const float rh = InspectorModel.NetworkRowHeight;
            float scrollTop = Math.Min(_m.NetworkScrollTop, Math.Max(0f, rows.Count * rh - _m.NetworkViewportHeight));
            int first = Math.Max(0, (int)(scrollTop / rh));
            int visible = (int)Math.Ceiling(_m.NetworkViewportHeight / rh) + 2;
            int last = Math.Min(rows.Count, first + visible);
            for (int i = first; i < last; i++) list.Add(RequestRow(rows[i], minTs, spanMs));
            offset = first * rh - scrollTop;
        }

        int rowCount = rows.Count;
        return new Div
        {
            Class = "dt-scroll",
            Ref = _refs.SideViewport,
            OnWheel = e =>
            {
                _m.ScrollNetworkBy(e.DeltaY, rowCount);
                e.PreventDefault();
            },
            Children =
            [
                new Div
                {
                    Class = "dt-scroll-content",
                    Style = "top:" + TreeView.Px(offset),
                    Children = list,
                },
            ],
        };
    }

    Node RequestRow(NetworkRequestEntry r, double minTs, double spanMs)
    {
        bool isSelected = _m.SelectedNetworkId == r.Id;
        bool isErr = r.Failed || r.Status >= 400;
        string cls = "dt-net-row" + (isSelected ? " selected" : "") + (isErr ? " err" : "");
        string methodCls = r.MethodCssClass;

        string statusText = r.Failed ? (r.Canceled ? "canceled" : "failed") : (r.Status > 0 ? r.Status.ToString(CultureInfo.InvariantCulture) : "pending");
        string statusCls = r.Failed || r.Status >= 500 ? "dt-status-badge s5"
            : r.Status >= 400 ? "dt-status-badge s4"
            : r.Status >= 300 ? "dt-status-badge s3"
            : r.Status >= 200 ? "dt-status-badge s2"
            : "dt-status-badge pending";

        string sizeText = r.ResponseBodyBytes > 0 ? DevToolsFormat.Bytes(r.ResponseBodyBytes) : "—";
        string timeText = r.Completed || r.DurationMs > 0 ? DevToolsFormat.Ms(r.DurationMs) : "…";

        var row = new Div
        {
            Key = r.Id,
            Id = "dt-net-row-" + r.Id,
            Class = cls,
            OnClick = _ => _m.SelectNetworkRequest(r.Id),
            Children =
            [
                new Div
                {
                    Class = "dt-net-col-name",
                    Children =
                    [
                        new UIText { Class = "dt-net-name", Children = [TreeView.Clip(string.IsNullOrEmpty(r.Name) ? r.Url : r.Name, 80)] },
                        string.IsNullOrEmpty(r.Host) ? null : new UIText { Class = "dt-net-host", Children = [TreeView.Clip(r.Host, 40)] },
                    ],
                },
                new UIText { Class = methodCls, Children = [r.Method] },
                new Div { Class = "dt-net-col-status", Children = [new UIText { Class = statusCls, Children = [statusText] }] },
                new UIText { Class = "dt-net-col-type", Children = [r.ResourceType] },
                new UIText { Class = "dt-net-col-size", Children = [sizeText] },
                new UIText { Class = "dt-net-col-time", Children = [timeText] },
                WaterfallBar(r, minTs, spanMs),
            ],
        };
        return row;
    }

    static Node WaterfallBar(NetworkRequestEntry r, double minTs, double spanMs)
    {
        double leftPct = minTs < double.MaxValue && r.TimestampMs >= minTs
            ? Math.Clamp((r.TimestampMs - minTs) * 100.0 / spanMs, 0, 96)
            : 0;
        double widthPct = Math.Clamp(Math.Max(1, r.DurationMs) * 100.0 / spanMs, 2, 100 - leftPct);

        var segs = new NodeList();
        if (r.Failed)
        {
            segs.Add(new Div { Class = "dt-wf-seg-err", Style = "flex:1" });
        }
        else
        {
            var t = r.Timing;
            double sum = t.QueuedMs + t.DnsMs + t.ConnectMs + t.TlsMs + t.SendMs + t.WaitMs + t.ReceiveMs;
            if (sum > 0.05)
            {
                AddSeg(segs, "dt-wf-seg-queue", t.QueuedMs);
                AddSeg(segs, "dt-wf-seg-dns", t.DnsMs);
                AddSeg(segs, "dt-wf-seg-conn", t.ConnectMs);
                AddSeg(segs, "dt-wf-seg-tls", t.TlsMs);
                AddSeg(segs, "dt-wf-seg-send", t.SendMs);
                AddSeg(segs, "dt-wf-seg-wait", t.WaitMs);
                AddSeg(segs, "dt-wf-seg-recv", t.ReceiveMs);
            }
            else
            {
                segs.Add(new Div { Class = "dt-wf-seg-wait", Style = "flex:1" });
            }
        }

        string style = string.Create(CultureInfo.InvariantCulture, $"left:{leftPct:0.##}%;width:{widthPct:0.##}%");
        return new Div
        {
            Class = "dt-net-col-wf",
            Children =
            [
                new Div
                {
                    Class = "dt-wf-track",
                    Children = [new Div { Class = "dt-wf-bar", Style = style, Children = segs }],
                },
            ],
        };
    }

    static void AddSeg(NodeList segs, string cls, double ms)
    {
        if (ms <= 0.01) return;
        segs.Add(new Div { Class = cls, Style = string.Create(CultureInfo.InvariantCulture, $"flex:{ms:0.##}") });
    }

    Node DetailPane(NetworkRequestEntry r)
    {
        var tab = _m.NetworkDetailTab;
        Node TabBtn(string label, NetworkDetailTab t, string id) => new Div
        {
            Key = id,
            Id = id,
            Class = tab == t ? "dt-tab on" : "dt-tab",
            OnClick = _ => _m.SetNetworkDetailTab(t),
            Children = [new UIText { Children = [label] }],
        };

        Node body = tab switch
        {
            NetworkDetailTab.Payload => PayloadTab(r),
            NetworkDetailTab.Preview => PreviewTab(r),
            NetworkDetailTab.Response => ResponseTab(r),
            NetworkDetailTab.Timing => TimingTab(r),
            _ => HeadersTab(r),
        };

        return new Div
        {
            Class = "dt-net-detail",
            Id = "dt-net-detail",
            Children =
            [
                new Div
                {
                    Class = "dt-net-detail-head",
                    Children =
                    [
                        TabBtn("Headers", NetworkDetailTab.Headers, "dt-net-tab-headers"),
                        TabBtn("Payload", NetworkDetailTab.Payload, "dt-net-tab-payload"),
                        TabBtn("Preview", NetworkDetailTab.Preview, "dt-net-tab-preview"),
                        TabBtn("Response", NetworkDetailTab.Response, "dt-net-tab-response"),
                        TabBtn("Timing", NetworkDetailTab.Timing, "dt-net-tab-timing"),
                        new Div { Class = "dt-spacer" },
                        new Button
                        {
                            Id = "dt-net-detail-close",
                            Class = "dt-search-clear",
                            OnClick = _ => _m.SelectNetworkRequest(null),
                            Children = ["×"],
                        },
                    ],
                },
                new Div { Class = "dt-net-detail-body", Children = [body] },
            ],
        };
    }

    static Node HeadersTab(NetworkRequestEntry r)
    {
        var cards = new NodeList();
        var general = new List<KeyValuePair<string, string>>
        {
            new("Request URL", r.Url),
            new("Request Method", r.Method),
            new("Status Code", r.Failed ? (r.ErrorText ?? "Failed") : (r.Status > 0 ? $"{r.Status} {r.StatusText}".Trim() : "Pending")),
            new("Protocol", r.Protocol),
            new("Resource Type", r.ResourceType),
            new("Duration", DevToolsFormat.Ms(r.DurationMs)),
        };
        if (r.MimeType is not null) general.Add(new("Content-Type", r.MimeType));
        cards.Add(KvCard("General", general));

        if (r.ResponseHeaders.Count > 0)
            cards.Add(KvCard("Response Headers (" + r.ResponseHeaders.Count.ToString(CultureInfo.InvariantCulture) + ")", r.ResponseHeaders));
        if (r.RequestHeaders.Count > 0)
            cards.Add(KvCard("Request Headers (" + r.RequestHeaders.Count.ToString(CultureInfo.InvariantCulture) + ")", r.RequestHeaders));

        if (!r.HasHeaders)
        {
            cards.Add(new Div
            {
                Class = "dt-banner info",
                Children =
                [
                    new UIText { Children = ["Captured via automatic .NET EventSource/Activity listener. Wrap HttpClient with DevToolsHttpHandler to also inspect full Headers and Body."] },
                ],
            });
        }
        return new Div { Style = "display:flex;flex-direction:column;gap:10px", Children = cards };
    }

    static Node PayloadTab(NetworkRequestEntry r)
    {
        var items = new NodeList();
        if (r.QueryParams.Count > 0)
            items.Add(KvCard("Query String Parameters (" + r.QueryParams.Count.ToString(CultureInfo.InvariantCulture) + ")", r.QueryParams));

        if (r.RequestBodyLoading)
            items.Add(new UIText { Class = "dt-note", Children = ["Loading request payload…"] });
        else if (r.RequestBodyText is { Length: > 0 })
        {
            items.Add(new UIText { Class = "dt-net-code", Children = [r.GetPrettyRequestBody()] });
            if (r.RequestBodyTruncated)
                items.Add(new UIText { Class = "dt-note", Children = ["Request payload truncated at capture limit."] });
        }
        else if (r.QueryParams.Count == 0)
        {
            items.Add(new UIText { Class = "dt-note", Children = ["No query parameters or request body captured for this request."] });
        }
        return new Div { Style = "display:flex;flex-direction:column;gap:10px", Children = items };
    }

    static Node PreviewTab(NetworkRequestEntry r)
    {
        if (r.ResponseBodyLoading) return new UIText { Class = "dt-note", Children = ["Loading response preview…"] };
        if (r.ResponseBodyText is not { Length: > 0 })
            return new UIText { Class = "dt-note", Children = [r.HasResponseBody ? "Empty response body." : "No response body captured (attach DevToolsHttpHandler to capture bodies)."] };
        if (r.ResponseBodyBase64)
            return new UIText { Class = "dt-note", Children = ["Binary response (" + DevToolsFormat.Bytes(r.ResponseBodyBytes) + ")."] };
        return new UIText { Class = "dt-net-code", Children = [r.GetPrettyResponseBody()] };
    }

    static Node ResponseTab(NetworkRequestEntry r)
    {
        if (r.ResponseBodyLoading) return new UIText { Class = "dt-note", Children = ["Loading response body…"] };
        if (r.ResponseBodyText is not { Length: > 0 } body)
            return new UIText { Class = "dt-note", Children = [r.HasResponseBody ? "Empty response body." : "No response body captured (attach DevToolsHttpHandler to capture bodies)."] };
        return new UIText { Class = "dt-net-code", Children = [body] };
    }

    static Node TimingTab(NetworkRequestEntry r)
    {
        var t = r.Timing;
        double total = Math.Max(0.1, Math.Max(r.DurationMs, t.TotalMs));
        var rows = new NodeList
        {
            PhaseBar("Queued", t.QueuedMs, total, "#94a3b8"),
            PhaseBar("DNS Lookup", t.DnsMs, total, "#06b6d4"),
            PhaseBar("TCP Connect", t.ConnectMs, total, "#f97316"),
            PhaseBar("TLS Handshake", t.TlsMs, total, "#a855f7"),
            PhaseBar("Request Sent", t.SendMs, total, "#3b82f6"),
            PhaseBar("Waiting (TTFB)", t.WaitMs, total, "#22c55e"),
            PhaseBar("Download", t.ReceiveMs, total, "#0ea5e9"),
        };

        return new Div
        {
            Class = "dt-net-card",
            Children =
            [
                new UIText { Class = "dt-net-card-title", Children = ["Request Timing · Total " + DevToolsFormat.Ms(r.DurationMs)] },
                new Div { Class = "dt-phase-list", Children = rows },
            ],
        };
    }

    static Node PhaseBar(string label, double ms, double total, string color)
    {
        double pct = Math.Clamp(ms * 100.0 / total, ms > 0 ? 2 : 0, 100);
        return new Div
        {
            Class = "dt-phase-row",
            Children =
            [
                new UIText { Class = "dt-phase-name", Style = "width:96px", Children = [label] },
                new Div
                {
                    Class = "dt-phase-track",
                    Children =
                    [
                        new Div
                        {
                            Class = "dt-phase-fill",
                            Style = string.Create(CultureInfo.InvariantCulture, $"width:{pct:0.##}%;background-color:{color}"),
                        },
                    ],
                },
                new UIText { Class = "dt-phase-val", Children = [DevToolsFormat.Ms(ms)] },
            ],
        };
    }

    static Node KvCard(string title, List<KeyValuePair<string, string>> items)
    {
        var list = new NodeList { new UIText { Class = "dt-net-card-title", Children = [title] } };
        foreach (var kv in items)
        {
            list.Add(new Div
            {
                Class = "dt-net-kv",
                Children =
                [
                    new UIText { Class = "dt-net-kv-k", Children = [kv.Key] },
                    new UIText { Class = "dt-net-kv-v", Children = [kv.Value] },
                ],
            });
        }
        return new Div { Class = "dt-net-card", Children = list };
    }

    Node SummaryBar(int shown, int total, long bytes, double avgMs) => new Div
    {
        Class = "dt-net-summary",
        Id = "dt-net-summary",
        Children =
        [
            new UIText { Children = [shown == total ? $"{total} requests" : $"{shown} / {total} requests"] },
            new UIText { Children = [DevToolsFormat.Bytes(bytes) + " transferred"] },
            new UIText { Children = [avgMs > 0 ? "Avg " + DevToolsFormat.Ms(avgMs) : "Avg —"] },
            new Div { Class = "dt-spacer" },
            new UIText { Children = [_m.NetworkRecording ? "Lazy Capture: ON" : "Lazy Capture: OFF"] },
        ],
    };
}
