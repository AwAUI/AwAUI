using System;
using System.Collections.Generic;
using System.Globalization;
using AwAUI.Diagnostics.Json;
using AwAUI.UI;

namespace AwAUI.DevTools;

/// <summary>在停靠/独立窗口关闭重开之间保留的用户偏好。</summary>
internal sealed class InspectorPreferences
{
    public bool DarkTheme { get; set; }
    public PanelTab ActivePanel { get; set; } = PanelTab.Elements;
    public SideTab Tab { get; set; } = SideTab.Styles;
    public float ElementsLeftRatio { get; set; } = 0.54f;
    public float ElementsTopRatio { get; set; } = 0.46f;
    public bool BoxModelExpanded { get; set; } = true;
}

internal sealed partial class InspectorModel
{
    public const int MaxNetworkEntries = 500;
    public const int MaxConsoleEntries = 500;
    public const float NetworkRowHeight = 26f;

    bool _hasNetworkDomain = true;
    bool _networkEnabled;
    bool _networkEnabling;
    bool _hasConsoleDomain = true;
    bool _consoleEnabled;
    bool _consoleEnabling;

    readonly List<NetworkRequestEntry> _networkRequests = new();
    readonly Dictionary<string, NetworkRequestEntry> _networkById = new(StringComparer.Ordinal);
    readonly List<ConsoleLogEntry> _consoleEntries = new();
    readonly List<ConsoleCommandInfo> _consoleCommands = new();
    long _consoleSeq;

    int _networkDataVersion;
    int _networkCacheVersion = -1;
    NetworkFilteredView _networkFilteredCache = NetworkFilteredView.Empty;

    int _consoleDataVersion;
    int _consoleCacheVersion = -1;
    IReadOnlyList<ConsoleLogEntry> _consoleFilteredCache = Array.Empty<ConsoleLogEntry>();

    // ------------------------------------------------------------ 视图状态（主题、分栏、盒模型折叠、Network、Console）

    public readonly State<int> NetworkRevision = new(0);
    public readonly State<int> ConsoleRevision = new(0);
    public readonly State<int> ThemeRevision = new(0);

    /// <summary>是否启用深色主题（Dark Mode）。</summary>
    public bool DarkTheme { get; private set; }

    /// <summary>Elements 右侧底部盒模型是否展开。</summary>
    public bool BoxModelExpanded { get; private set; } = true;

    /// <summary>Elements 左侧元素树占比（0.25–0.78，宽屏左右分栏时可拖拽调整）。</summary>
    public float ElementsLeftRatio { get; private set; } = 0.54f;

    /// <summary>Elements 上方元素树占比（0.22–0.78，窄屏上下分栏时可拖拽调整）。</summary>
    public float ElementsTopRatio { get; private set; } = 0.46f;

    /// <summary>面板当前宽度（逻辑像素）；小于 <see cref="StackedLayoutBreakpoint"/> 时自动切换为上下分栏。</summary>
    public float PanelWidth { get; private set; } = 980f;

    /// <summary>自动切换上下分栏的宽度阈值（逻辑像素）。</summary>
    public const float StackedLayoutBreakpoint = 560f;

    /// <summary>是否因面板较窄而启用上下分栏（元素树在上、Styles/BoxModel 在下）。</summary>
    public bool IsStackedLayout => PanelWidth > 1f && PanelWidth < StackedLayoutBreakpoint;

    /// <summary>Network 面板是否正在拦截（仅在处于 Network Tab 且未手动暂停时为 true）。</summary>
    public bool NetworkRecording { get; private set; }
    public bool NetworkEnabled => _networkEnabled;
    public string? NetworkError { get; private set; }
    public string NetworkFilterQuery { get; private set; } = "";
    public NetworkFilterKind NetworkFilterKind { get; private set; } = NetworkFilterKind.All;
    public string? SelectedNetworkId { get; private set; }
    public NetworkDetailTab NetworkDetailTab { get; private set; } = NetworkDetailTab.Headers;
    public float NetworkDetailWidth { get; private set; } = 420f;
    public float NetworkScrollTop { get; private set; }
    public float NetworkViewportHeight => _sideViewport > 1f ? _sideViewport : 480f;
    public IReadOnlyList<NetworkRequestEntry> NetworkRequests => _networkRequests;

    public void ScrollNetworkBy(float dy, int rowCount)
    {
        float max = Math.Max(0f, rowCount * NetworkRowHeight - NetworkViewportHeight);
        float next = Math.Clamp(NetworkScrollTop + dy, 0f, max);
        if (Math.Abs(next - NetworkScrollTop) < 0.01f) return;
        NetworkScrollTop = next;
        BumpNetwork();
    }

    public NetworkRequestEntry? SelectedNetworkRequest =>
        SelectedNetworkId is not null && _networkById.TryGetValue(SelectedNetworkId, out var r) ? r : null;

    public string? ConsoleError { get; private set; }
    public string ConsoleFilterQuery { get; private set; } = "";
    public ConsoleLevelFilter ConsoleLevelFilter { get; private set; } = ConsoleLevelFilter.All;
    public string ConsoleCommandDraft { get; private set; } = "";
    public IReadOnlyList<ConsoleLogEntry> ConsoleEntries => _consoleEntries;
    public IReadOnlyList<ConsoleCommandInfo> ConsoleCommands => _consoleCommands;

    // ------------------------------------------------------------ 主题 / 布局操作

    public void ToggleTheme()
    {
        DarkTheme = !DarkTheme;
        ThemeRevision.Value++;
        ChromeRevision.Value++;
    }

    public void SetDarkTheme(bool dark)
    {
        if (DarkTheme == dark) return;
        DarkTheme = dark;
        ThemeRevision.Value++;
        ChromeRevision.Value++;
    }

    public void ToggleBoxModel()
    {
        BoxModelExpanded = !BoxModelExpanded;
        StylesRevision.Value++;
    }

    public void SetElementsLeftRatio(float ratio)
    {
        float clamped = Math.Clamp(ratio, 0.25f, 0.78f);
        if (Math.Abs(clamped - ElementsLeftRatio) < 0.002f) return;
        ElementsLeftRatio = clamped;
        ChromeRevision.Value++;
    }

    public void SetElementsTopRatio(float ratio)
    {
        float clamped = Math.Clamp(ratio, 0.22f, 0.78f);
        if (Math.Abs(clamped - ElementsTopRatio) < 0.002f) return;
        ElementsTopRatio = clamped;
        ChromeRevision.Value++;
    }

    public void SetPanelWidth(float width)
    {
        if (width <= 1f || float.IsNaN(width) || float.IsInfinity(width)) return;
        bool wasStacked = IsStackedLayout;
        PanelWidth = width;
        if (wasStacked != IsStackedLayout) ChromeRevision.Value++;
    }

    internal InspectorPreferences CapturePreferences() => new()
    {
        DarkTheme = DarkTheme,
        ActivePanel = ActivePanel,
        Tab = Tab,
        ElementsLeftRatio = ElementsLeftRatio,
        ElementsTopRatio = ElementsTopRatio,
        BoxModelExpanded = BoxModelExpanded,
    };

    internal void ApplyPreferences(InspectorPreferences prefs)
    {
        DarkTheme = prefs.DarkTheme;
        ActivePanel = prefs.ActivePanel;
        Tab = prefs.Tab;
        ElementsLeftRatio = Math.Clamp(prefs.ElementsLeftRatio, 0.25f, 0.78f);
        ElementsTopRatio = Math.Clamp(prefs.ElementsTopRatio, 0.22f, 0.78f);
        BoxModelExpanded = prefs.BoxModelExpanded;
    }

    public void SetNetworkDetailWidth(float width)
    {
        float clamped = Math.Clamp(width, 260f, 760f);
        if (Math.Abs(clamped - NetworkDetailWidth) < 1f) return;
        NetworkDetailWidth = clamped;
        BumpNetwork();
    }

    void BumpNetwork() => NetworkRevision.Value++;
    void BumpConsole() => ConsoleRevision.Value++;

    // ------------------------------------------------------------ Network 面板（严格懒拦截）

    void ActivateNetworkPanel()
    {
        if (!Connected) return;
        if (!_hasNetworkDomain)
        {
            NetworkError = "Network domain is not advertised by this target.";
            BumpNetwork();
            return;
        }
        EnableNetworkCapture();
    }

    void DeactivateNetworkPanel()
    {
        if (!Connected)
        {
            _networkEnabled = false;
            _networkEnabling = false;
            NetworkRecording = false;
            return;
        }
        if (!_networkEnabled && !_networkEnabling) return;
        DisableNetworkCapture();
    }

    void EnableNetworkCapture()
    {
        if (_networkEnabled || _networkEnabling) return;
        _networkEnabling = true;
        NetworkError = null;
        BumpNetwork();
        Call("Network.enable", null, r =>
        {
            _networkEnabling = false;
            if (r.IsError)
            {
                NetworkError = DescribeProtocolError("Enabling Network", r);
                NetworkRecording = false;
                BumpNetwork();
                return;
            }
            // 若在异步启用期间用户已经切离了 Network Tab，立即停用，绝不残留后台拦截
            if (ActivePanel != PanelTab.Network && !(ActivePanel == PanelTab.Performance && LinkEvents))
            {
                _networkEnabled = false;
                NetworkRecording = false;
                Call("Network.disable", null, null);
                BumpNetwork();
                return;
            }
            _networkEnabled = true;
            NetworkRecording = true;
            NetworkError = null;
            ChromeRevision.Value++;
            BumpNetwork();
        });
    }

    void DisableNetworkCapture()
    {
        _networkEnabled = false;
        _networkEnabling = false;
        NetworkRecording = false;
        Call("Network.disable", null, null);
        ChromeRevision.Value++;
        BumpNetwork();
    }

    /// <summary>在 Network Tab 内手动暂停/恢复拦截。</summary>
    public void ToggleNetworkRecording()
    {
        if (!Connected) return;
        if (NetworkRecording || _networkEnabled) DisableNetworkCapture();
        else if (ActivePanel == PanelTab.Network) EnableNetworkCapture();
    }

    public void ClearNetwork()
    {
        _networkRequests.Clear();
        _networkById.Clear();
        SelectedNetworkId = null;
        NetworkScrollTop = 0;
        SideScrollTop = 0;
        _networkDataVersion++;
        if (Connected && _hasNetworkDomain) Call("Network.clear", null, null);
        BumpNetwork();
    }

    public void SetNetworkFilterQuery(string? query)
    {
        query ??= "";
        if (string.Equals(query, NetworkFilterQuery, StringComparison.Ordinal)) return;
        NetworkFilterQuery = query;
        NetworkScrollTop = 0;
        SideScrollTop = 0;
        _networkDataVersion++;
        BumpNetwork();
    }

    public void SetNetworkFilterKind(NetworkFilterKind kind)
    {
        if (NetworkFilterKind == kind) return;
        NetworkFilterKind = kind;
        NetworkScrollTop = 0;
        SideScrollTop = 0;
        _networkDataVersion++;
        BumpNetwork();
    }

    public void SelectNetworkRequest(string? requestId)
    {
        if (SelectedNetworkId == requestId) return;
        SelectedNetworkId = requestId;
        BumpNetwork();
        EnsureSelectedNetworkBodyLoaded();
    }

    public void SetNetworkDetailTab(NetworkDetailTab tab)
    {
        if (NetworkDetailTab == tab) return;
        NetworkDetailTab = tab;
        BumpNetwork();
        EnsureSelectedNetworkBodyLoaded();
    }

    void EnsureSelectedNetworkBodyLoaded()
    {
        // 允许在暂停抓包后继续查看已捕获请求的 body（服务端 getRequestBody/getResponseBody 不强制 requiresEnable）
        if (!Connected || !_hasNetworkDomain) return;
        var req = SelectedNetworkRequest;
        if (req is null) return;

        if (NetworkDetailTab == NetworkDetailTab.Payload && req.HasRequestBody && !req.RequestBodyLoaded && !req.RequestBodyLoading)
        {
            req.RequestBodyLoading = true;
            string id = req.Id;
            Call("Network.getRequestBody", new JsonObject { ["requestId"] = id }, r =>
            {
                if (!_networkById.TryGetValue(id, out var target)) return;
                target.RequestBodyLoading = false;
                if (!r.IsError)
                {
                    target.RequestBodyLoaded = true;
                    target.RequestBodyText = r.ResultObject.GetStringOrDefault("body");
                    target.RequestBodyTruncated = r.ResultObject["truncated"] is JsonBoolean tb && tb.GetBoolean();
                    target.RequestBodyContentType = r.ResultObject.GetStringOrDefault("contentType");
                }
                else
                {
                    NetworkError = DescribeProtocolError("Loading request body", r);
                }
                BumpNetwork();
            });
        }
        else if (NetworkDetailTab is NetworkDetailTab.Preview or NetworkDetailTab.Response && req.HasResponseBody && !req.ResponseBodyLoaded && !req.ResponseBodyLoading)
        {
            req.ResponseBodyLoading = true;
            string id = req.Id;
            Call("Network.getResponseBody", new JsonObject { ["requestId"] = id }, r =>
            {
                if (!_networkById.TryGetValue(id, out var target)) return;
                target.ResponseBodyLoading = false;
                if (!r.IsError)
                {
                    target.ResponseBodyLoaded = true;
                    target.ResponseBodyText = r.ResultObject.GetStringOrDefault("body");
                    target.ResponseBodyBase64 = r.ResultObject["base64Encoded"] is JsonBoolean bb && bb.GetBoolean();
                    target.ResponseBodyTruncated = r.ResultObject["truncated"] is JsonBoolean tb && tb.GetBoolean();
                    target.ResponseBodyContentType = r.ResultObject.GetStringOrDefault("contentType");
                }
                else
                {
                    NetworkError = DescribeProtocolError("Loading response body", r);
                }
                BumpNetwork();
            });
        }
    }

    /// <summary>获取过滤后的请求列表与时间轴汇总（按数据版本缓存，滚动/选中零分配）。</summary>
    public NetworkFilteredView GetFilteredNetworkView()
    {
        if (_networkCacheVersion == _networkDataVersion) return _networkFilteredCache;
        _networkCacheVersion = _networkDataVersion;

        string q = NetworkFilterQuery.Trim();
        IReadOnlyList<NetworkRequestEntry> rows;
        if (NetworkFilterKind == NetworkFilterKind.All && q.Length == 0)
        {
            rows = _networkRequests;
        }
        else
        {
            var filtered = new List<NetworkRequestEntry>(_networkRequests.Count);
            for (int i = 0; i < _networkRequests.Count; i++)
            {
                var r = _networkRequests[i];
                if (!MatchesNetworkKind(r, NetworkFilterKind)) continue;
                if (q.Length > 0 && !MatchesNetworkQuery(r, q)) continue;
                filtered.Add(r);
            }
            rows = filtered;
        }

        double minTs = double.MaxValue;
        double maxEnd = 0;
        long totalBytes = 0;
        double sumMs = 0;
        int completedCount = 0;
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            if (r.TimestampMs > 0 && r.TimestampMs < minTs) minTs = r.TimestampMs;
            double end = r.TimestampMs + Math.Max(1, r.DurationMs);
            if (end > maxEnd) maxEnd = end;
            totalBytes += r.ResponseBodyBytes;
            if (r.Completed && r.DurationMs > 0)
            {
                sumMs += r.DurationMs;
                completedCount++;
            }
        }
        double spanMs = minTs < double.MaxValue ? Math.Max(10, maxEnd - minTs) : 100;
        double avgMs = completedCount > 0 ? sumMs / completedCount : 0;
        _networkFilteredCache = new NetworkFilteredView(rows, minTs, spanMs, totalBytes, avgMs);
        return _networkFilteredCache;
    }

    public IReadOnlyList<NetworkRequestEntry> GetFilteredNetworkRequests() => GetFilteredNetworkView().Rows;

    static bool MatchesNetworkKind(NetworkRequestEntry r, NetworkFilterKind kind) => kind switch
    {
        NetworkFilterKind.All => true,
        NetworkFilterKind.Json => r.ResourceType is "json" or "fetch" or "grpc",
        NetworkFilterKind.Text => r.ResourceType is "text" or "html" or "xml" or "script" or "stylesheet",
        NetworkFilterKind.Media => r.ResourceType is "image" or "font" or "binary",
        NetworkFilterKind.Errors => r.Failed || r.Status >= 400,
        _ => true,
    };

    static bool MatchesNetworkQuery(NetworkRequestEntry r, string q) =>
        r.Url.Contains(q, StringComparison.OrdinalIgnoreCase)
        || r.Method.Contains(q, StringComparison.OrdinalIgnoreCase)
        || r.ResourceType.Contains(q, StringComparison.OrdinalIgnoreCase)
        || (r.Status > 0 && r.Status.ToString(CultureInfo.InvariantCulture).Contains(q, StringComparison.OrdinalIgnoreCase))
        || (r.ErrorText is not null && r.ErrorText.Contains(q, StringComparison.OrdinalIgnoreCase));

    void OnNetworkEvent(string name, JsonObject p)
    {
        string? id = p.GetStringOrDefault("requestId");
        if (string.IsNullOrEmpty(id)) return;

        switch (name)
        {
            case "requestWillBeSent":
            {
                var entry = GetOrCreateNetworkEntry(id);
                if (p.GetStringOrDefault("method") is { Length: > 0 } m) entry.Method = m;
                if (p.GetStringOrDefault("url") is { } u) entry.UpdateUrl(u);
                if (p.GetStringOrDefault("protocol") is { Length: > 0 } proto) entry.Protocol = proto;
                if (p.GetStringOrDefault("resourceType") is { Length: > 0 } rt) entry.ResourceType = rt;
                entry.TimestampMs = PerfFrameEntry.ReadNullableDouble(p["timestamp"]) ?? entry.TimestampMs;
                entry.RequestBodyBytes = PerfFrameEntry.ReadInt64(p["requestBodyBytes"]);
                if (p["hasHeaders"] is JsonBoolean hb && hb.GetBoolean()) entry.HasHeaders = true;
                if (p["hasRequestBody"] is JsonBoolean hrb && hrb.GetBoolean()) entry.HasRequestBody = true;
                NetworkRequestEntry.ParseHeaders(p["requestHeaders"], entry.RequestHeaders);
                _networkDataVersion++;
                BumpNetwork();
                break;
            }
            case "responseReceived":
            {
                var entry = GetOrCreateNetworkEntry(id);
                entry.Status = (int)PerfFrameEntry.ReadInt64(p["status"]);
                entry.StatusText = p.GetStringOrDefault("statusText") ?? entry.StatusText;
                if (p.GetStringOrDefault("protocol") is { Length: > 0 } proto) entry.Protocol = proto;
                if (p.GetStringOrDefault("mimeType") is { Length: > 0 } mt) entry.MimeType = mt;
                if (p.GetStringOrDefault("resourceType") is { Length: > 0 } rt) entry.ResourceType = rt;
                if (p["hasHeaders"] is JsonBoolean hb && hb.GetBoolean()) entry.HasHeaders = true;
                NetworkRequestEntry.ParseHeaders(p["responseHeaders"], entry.ResponseHeaders);
                if (p["timing"] is not null) entry.Timing = NetworkTimingInfo.Parse(p["timing"]);
                _networkDataVersion++;
                BumpNetwork();
                break;
            }
            case "loadingFinished":
            {
                var entry = GetOrCreateNetworkEntry(id);
                if (p.GetStringOrDefault("method") is { Length: > 0 } m) entry.Method = m;
                if (p.GetStringOrDefault("url") is { Length: > 0 } u && (string.IsNullOrEmpty(entry.Url) || entry.Url.Contains("?*", StringComparison.Ordinal)))
                    entry.UpdateUrl(u);
                int status = (int)PerfFrameEntry.ReadInt64(p["status"]);
                if (status > 0) entry.Status = status;
                if (p.GetStringOrDefault("protocol") is { Length: > 0 } proto) entry.Protocol = proto;
                if (p.GetStringOrDefault("resourceType") is { Length: > 0 } rt) entry.ResourceType = rt;
                entry.ResponseBodyBytes = PerfFrameEntry.ReadInt64(p["encodedDataLength"]);
                entry.DurationMs = PerfFrameEntry.ReadNullableDouble(p["durationMs"]) ?? entry.DurationMs;
                if (p["hasRequestBody"] is JsonBoolean hrb && hrb.GetBoolean()) entry.HasRequestBody = true;
                if (p["hasResponseBody"] is JsonBoolean hresp && hresp.GetBoolean()) entry.HasResponseBody = true;
                if (p["timing"] is not null) entry.Timing = NetworkTimingInfo.Parse(p["timing"]);
                entry.Completed = true;
                _networkDataVersion++;
                BumpNetwork();
                if (SelectedNetworkId == id) EnsureSelectedNetworkBodyLoaded();
                break;
            }
            case "loadingFailed":
            {
                var entry = GetOrCreateNetworkEntry(id);
                entry.Failed = true;
                entry.Completed = true;
                entry.Canceled = p["canceled"] is JsonBoolean cb && cb.GetBoolean();
                entry.ErrorText = p.GetStringOrDefault("errorText") ?? "Request failed";
                entry.DurationMs = PerfFrameEntry.ReadNullableDouble(p["durationMs"]) ?? entry.DurationMs;
                if (p["timing"] is not null) entry.Timing = NetworkTimingInfo.Parse(p["timing"]);
                _networkDataVersion++;
                BumpNetwork();
                break;
            }
        }
    }

    NetworkRequestEntry GetOrCreateNetworkEntry(string id)
    {
        if (_networkById.TryGetValue(id, out var existing)) return existing;
        var entry = new NetworkRequestEntry(id);
        _networkRequests.Add(entry);
        _networkById[id] = entry;
        while (_networkRequests.Count > MaxNetworkEntries)
        {
            var oldest = _networkRequests[0];
            _networkRequests.RemoveAt(0);
            _networkById.Remove(oldest.Id);
            if (SelectedNetworkId == oldest.Id) SelectedNetworkId = null;
        }
        return entry;
    }

    // ------------------------------------------------------------ Console 面板（接入 Console 域）

    void ActivateConsolePanel()
    {
        if (!Connected) return;
        if (!_hasConsoleDomain)
        {
            ConsoleError = "Console domain is not advertised by this target.";
            BumpConsole();
            return;
        }
        if (_consoleEnabled || _consoleEnabling) return;
        _consoleEnabling = true;
        ConsoleError = null;
        Call("Console.enable", null, r =>
        {
            _consoleEnabling = false;
            if (r.IsError)
            {
                ConsoleError = DescribeProtocolError("Enabling Console", r);
                BumpConsole();
                return;
            }
            _consoleEnabled = true;
            LoadConsoleCommands();
            BumpConsole();
        });
    }

    void LoadConsoleCommands()
    {
        Call("Console.getCommands", null, r =>
        {
            if (r.IsError) return;
            _consoleCommands.Clear();
            if (r.ResultObject["commands"] is JsonArray arr)
            {
                foreach (var item in arr)
                {
                    if (item is JsonObject o && o.GetStringOrDefault("name") is { } name)
                        _consoleCommands.Add(new ConsoleCommandInfo(name, o.GetStringOrDefault("description") ?? ""));
                }
            }
            BumpConsole();
        });
    }

    void OnConsoleEvent(string name, JsonObject p)
    {
        if (name != "entry") return;
        string level = p.GetStringOrDefault("level") ?? "info";
        string message = p.GetStringOrDefault("message") ?? "";
        double ts = PerfFrameEntry.ReadNullableDouble(p["timestamp"]) ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string? exception = p.GetStringOrDefault("exception");
        string? source = null;
        if (p["source"] is JsonObject src && src.GetStringOrDefault("file") is { } file)
        {
            long line = PerfFrameEntry.ReadInt64(src["line"]);
            int slash = Math.Max(file.LastIndexOf('/'), file.LastIndexOf('\\'));
            string shortFile = slash >= 0 ? file.Substring(slash + 1) : file;
            source = line > 0 ? shortFile + ":" + line.ToString(CultureInfo.InvariantCulture) : shortFile;
        }
        AppendConsoleEntry(level, message, ts, source, exception);
    }

    void AppendConsoleEntry(string level, string message, double timestampMs, string? source = null, string? exception = null)
    {
        _consoleEntries.Add(new ConsoleLogEntry(++_consoleSeq, level, message, timestampMs, source, exception));
        while (_consoleEntries.Count > MaxConsoleEntries) _consoleEntries.RemoveAt(0);
        _consoleDataVersion++;
        BumpConsole();
    }

    public void SetConsoleFilterQuery(string? query)
    {
        query ??= "";
        if (string.Equals(query, ConsoleFilterQuery, StringComparison.Ordinal)) return;
        ConsoleFilterQuery = query;
        SideScrollTop = 0;
        _consoleDataVersion++;
        BumpConsole();
    }

    public void SetConsoleLevelFilter(ConsoleLevelFilter filter)
    {
        if (ConsoleLevelFilter == filter) return;
        ConsoleLevelFilter = filter;
        SideScrollTop = 0;
        _consoleDataVersion++;
        BumpConsole();
    }

    /// <summary>Console 命令输入框草稿版本（与 ConsoleRevision 分离，避免每次敲字重建全部 500 行日志）。</summary>
    public readonly State<int> ConsolePromptRevision = new(0);

    public void SetConsoleCommandDraft(string? draft)
    {
        ConsoleCommandDraft = draft ?? "";
        ConsolePromptRevision.Value++;
    }

    public void ClearConsole()
    {
        _consoleEntries.Clear();
        SideScrollTop = 0;
        _consoleDataVersion++;
        if (Connected && _consoleEnabled) Call("Console.clear", null, null);
        BumpConsole();
    }

    public void SubmitConsoleCommand(string? raw)
    {
        string input = (raw ?? ConsoleCommandDraft).Trim();
        ConsoleCommandDraft = "";
        ConsolePromptRevision.Value++;
        if (input.Length == 0)
        {
            BumpConsole();
            return;
        }
        double now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        AppendConsoleEntry("command", "> " + input, now);
        if (!Connected || !_consoleEnabled)
        {
            AppendConsoleEntry("error", "Not connected to Console domain.", now);
            return;
        }
        if (string.Equals(input, "help", StringComparison.OrdinalIgnoreCase))
        {
            if (_consoleCommands.Count == 0)
                AppendConsoleEntry("info", "No custom Console commands registered by target.", now);
            else
            {
                foreach (var cmd in _consoleCommands)
                    AppendConsoleEntry("info", cmd.Name + (cmd.Description.Length > 0 ? " — " + cmd.Description : ""), now);
            }
            return;
        }
        // 解析简单命令名 + key=value 参数
        var parts = input.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string cmdName = parts[0];
        var args = new JsonObject();
        for (int i = 1; i < parts.Length; i++)
        {
            int eq = parts[i].IndexOf('=');
            if (eq > 0)
            {
                string k = parts[i].Substring(0, eq);
                string v = parts[i].Substring(eq + 1);
                if (bool.TryParse(v, out bool bv)) args[k] = bv;
                else if (long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out long lv)) args[k] = lv;
                else if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double dv)) args[k] = dv;
                else args[k] = v;
            }
        }
        Call("Console.invoke", new JsonObject { ["name"] = cmdName, ["args"] = args }, r =>
        {
            double ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (r.IsError)
                AppendConsoleEntry("error", r.ErrorMessage ?? "Command failed.", ts);
            else if (r.ResultObject.GetStringOrDefault("result") is { } res)
                AppendConsoleEntry("result", res, ts);
            else
                AppendConsoleEntry("result", "OK", ts);
        });
    }

    public IReadOnlyList<ConsoleLogEntry> GetFilteredConsoleEntries()
    {
        if (_consoleCacheVersion == _consoleDataVersion) return _consoleFilteredCache;
        _consoleCacheVersion = _consoleDataVersion;

        string q = ConsoleFilterQuery.Trim();
        if (ConsoleLevelFilter == ConsoleLevelFilter.All && q.Length == 0)
        {
            _consoleFilteredCache = _consoleEntries;
            return _consoleFilteredCache;
        }
        var list = new List<ConsoleLogEntry>(_consoleEntries.Count);
        for (int i = 0; i < _consoleEntries.Count; i++)
        {
            var e = _consoleEntries[i];
            bool levelOk = ConsoleLevelFilter switch
            {
                ConsoleLevelFilter.All => true,
                ConsoleLevelFilter.Error => e.Level == "error",
                ConsoleLevelFilter.Warning => e.Level == "warning",
                ConsoleLevelFilter.Info => e.Level is "info" or "command" or "result",
                ConsoleLevelFilter.Debug => e.Level == "debug",
                _ => true,
            };
            if (!levelOk) continue;
            if (q.Length > 0 && !e.Message.Contains(q, StringComparison.OrdinalIgnoreCase)
                && (e.Source is null || !e.Source.Contains(q, StringComparison.OrdinalIgnoreCase)))
                continue;
            list.Add(e);
        }
        _consoleFilteredCache = list;
        return _consoleFilteredCache;
    }

    void ResetNetworkAndConsoleOnDisconnect()
    {
        _networkEnabled = false;
        _networkEnabling = false;
        NetworkRecording = false;
        _consoleEnabled = false;
        _consoleEnabling = false;
    }

    void ResetNetworkAndConsoleForTargetSwitch()
    {
        ResetNetworkAndConsoleOnDisconnect();
        _networkRequests.Clear();
        _networkById.Clear();
        SelectedNetworkId = null;
        NetworkError = null;
        NetworkScrollTop = 0;
        _networkDataVersion++;
        _consoleEntries.Clear();
        ConsoleError = null;
        _consoleDataVersion++;
    }

    void DisposeNetworkAndConsole()
    {
        if (_networkEnabled || _networkEnabling)
            _client.Call("Network.disable", null, TargetId, null);
        if (_consoleEnabled || _consoleEnabling)
            _client.Call("Console.disable", null, TargetId, null);
    }
}
