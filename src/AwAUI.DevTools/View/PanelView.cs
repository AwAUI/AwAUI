using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using AwAUI.Css.Values;
using AwAUI.Platform;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.DevTools;

/// <summary>视图需要在布局之后量取的元素（滚动区域的视口与内容）。</summary>
internal sealed class PanelRefs
{
    public readonly Ref<Element> TreeViewport = new();
    public readonly Ref<Element> SideViewport = new();
    public readonly Ref<Element> BoxPane = new();
    public readonly Ref<Element> SearchInput = new();

    /// <summary>面板根元素（可聚焦，面板快捷键挂在它的 keydown 上）。</summary>
    public readonly Ref<Element> Root = new();
}

/// <summary>停靠模式下面板工具栏所需的宿主动作（切换停靠方位、弹出独立窗口、关闭停靠面板）。</summary>
internal sealed class DockChromeActions
{
    public DockChromeActions(Func<DockPosition> getPosition, Action<DockPosition> setPosition, Action close, Action? undock = null)
    {
        GetPosition = getPosition;
        SetPosition = setPosition;
        Close = close;
        Undock = undock;
    }

    public Func<DockPosition> GetPosition { get; }
    public Action<DockPosition> SetPosition { get; }
    public Action Close { get; }
    public Action? Undock { get; }

    public DockPosition NextPosition() => GetPosition() switch
    {
        DockPosition.Right => DockPosition.Bottom,
        DockPosition.Bottom => DockPosition.Left,
        _ => DockPosition.Right,
    };
}

/// <summary>面板根组件：工具栏、元素树 | 右侧页签（样式 / 计算值 / 事件）+ 盒模型、状态栏。</summary>
internal sealed class PanelView : Component
{
    readonly InspectorModel _m;
    readonly PanelRefs _refs;
    readonly Action<KeyEvent>? _onKey;
    readonly DockChromeActions? _dock;
    readonly Action? _redock;

    public PanelView(InspectorModel model, PanelRefs refs, Action<KeyEvent>? onKey = null, DockChromeActions? dock = null, Action? redock = null)
    {
        _m = model;
        _refs = refs;
        _onKey = onKey;
        _dock = dock;
        _redock = redock;
    }

    protected override Node Build()
    {
        _ = _m.ChromeRevision.Value;
        return new Div
        {
            Class = _m.DarkTheme ? "dt dt-dark" : "dt",
            // 可程序聚焦（不在 Tab 顺序中）：点击面板的任何地方都让焦点落在面板内，按键冒泡到这里
            TabIndex = -1,
            Ref = _refs.Root,
            OnKeyDown = _onKey,
            Children =
            [
                new Toolbar(_m, _dock, _redock),
                new PanelBody(_m, _refs),
                new StatusBar(_m),
            ],
        };
    }
}

/// <summary>主内容区：根据顶层页签切换 Elements / Network / Console / Performance / Memory。</summary>
internal sealed class PanelBody : Component
{
    readonly InspectorModel _m;
    readonly PanelRefs _refs;
    PointerDragSession<float> _splitDrag;

    public PanelBody(InspectorModel model, PanelRefs refs)
    {
        _m = model;
        _refs = refs;
    }

    protected override Node Build()
    {
        _ = _m.ChromeRevision.Value;
        return _m.ActivePanel switch
        {
            PanelTab.Network => new Div { Class = "dt-main", Children = [new NetworkView(_m, _refs)] },
            PanelTab.Console => new Div { Class = "dt-main", Children = [new ConsoleView(_m, _refs)] },
            PanelTab.Performance => new Div { Class = "dt-main", Children = [new PerformanceView(_m, _refs)] },
            PanelTab.Memory => new Div { Class = "dt-main", Children = [new MemoryView(_m, _refs)] },
            _ => BuildElementsLayout(),
        };
    }

    Node BuildElementsLayout()
    {
        if (_m.IsStackedLayout)
        {
            float topPct = Math.Clamp(_m.ElementsTopRatio * 100f, 22f, 78f);
            return new Div
            {
                Class = "dt-main stacked",
                Children =
                [
                    new Div
                    {
                        Class = "dt-left",
                        Style = string.Create(CultureInfo.InvariantCulture, $"height:{topPct:0.##}%;flex-shrink:0"),
                        Children =
                        [
                            new SearchBar(_m, _refs),
                            new TreeView(_m, _refs),
                        ],
                    },
                    new Div
                    {
                        Class = "dt-hsplit",
                        Id = "dt-elements-splitter",
                        OnPointerDown = e =>
                        {
                            if (e.CurrentTarget is { } target) _splitDrag.Begin(target, e, _m.ElementsTopRatio);
                            e.PreventDefault();
                        },
                        OnPointerMove = e =>
                        {
                            if (!_splitDrag.IsActiveFor(e)) return;
                            float totalH = (_refs.Root.Current?.BoundingRect.Height ?? 600f) - 60f;
                            if (totalH <= 100f) totalH = 540f;
                            float deltaRatio = (e.Position.Y - _splitDrag.StartPosition.Y) / totalH;
                            _m.SetElementsTopRatio(_splitDrag.State + deltaRatio);
                        },
                        OnPointerUp = e => _splitDrag.EndIfMatches(e),
                        OnPointerCancel = _ => _splitDrag.End(),
                    },
                    new SidePane(_m, _refs),
                ],
            };
        }

        float pct = Math.Clamp(_m.ElementsLeftRatio * 100f, 25f, 78f);
        return new Div
        {
            Class = "dt-main",
            Children =
            [
                new Div
                {
                    Class = "dt-left",
                    Style = string.Create(CultureInfo.InvariantCulture, $"width:{pct:0.##}%;flex-shrink:0"),
                    Children =
                    [
                        new SearchBar(_m, _refs),
                        new TreeView(_m, _refs),
                    ],
                },
                new Div
                {
                    Class = "dt-vsplit",
                    Id = "dt-elements-splitter",
                    OnPointerDown = e =>
                    {
                        if (e.CurrentTarget is { } target) _splitDrag.Begin(target, e, _m.ElementsLeftRatio);
                        e.PreventDefault();
                    },
                    OnPointerMove = e =>
                    {
                        if (!_splitDrag.IsActiveFor(e)) return;
                        float totalW = _refs.Root.Current?.BoundingRect.Width ?? 980f;
                        if (totalW <= 100f) totalW = 980f;
                        float deltaRatio = (e.Position.X - _splitDrag.StartPosition.X) / totalW;
                        _m.SetElementsLeftRatio(_splitDrag.State + deltaRatio);
                    },
                    OnPointerUp = e => _splitDrag.EndIfMatches(e),
                    OnPointerCancel = _ => _splitDrag.End(),
                },
                new SidePane(_m, _refs),
            ],
        };
    }
}

/// <summary>工具栏：拾取按钮、顶层页签（Elements / Network / Console / Performance / Memory）、主题切换与连接状态。</summary>
internal sealed class Toolbar : Component
{
    readonly InspectorModel _m;
    readonly DockChromeActions? _dock;
    readonly Action? _redock;

    public Toolbar(InspectorModel m, DockChromeActions? dock = null, Action? redock = null)
    {
        _m = m;
        _dock = dock;
        _redock = redock;
    }

    protected override Node Build()
    {
        _ = _m.ChromeRevision.Value;
        var active = _m.ActivePanel;
        Node PanelButton(string label, PanelTab tab, string id, Node? badge = null)
        {
            var content = new NodeList { label };
            if (badge is not null) content.Add(badge);
            return new Button
            {
                Key = id,
                Id = id,
                Class = active == tab ? "dt-panel-tab on" : "dt-panel-tab",
                OnClick = _ => _m.SetPanelTab(tab),
                Children = content,
            };
        }

        var pickButton = new Button
        {
            Id = "dt-pick",
            Class = _m.Picking ? "dt-tool on" : "dt-tool",
            OnClick = _ => _m.TogglePick(),
            Children =
            [
                new AwAUI.UI.Svg(DevToolsIcons.Pick(_m.Picking, _m.DarkTheme))
                {
                    Class = "dt-pick-icon",
                    Width = 14,
                    Height = 14,
                },
                "Select",
            ],
        };

        var themeButton = new Button
        {
            Id = "dt-theme-toggle",
            Class = "dt-icon-btn",
            AriaLabel = _m.DarkTheme ? "Switch to light theme" : "Switch to dark theme",
            OnClick = _ => _m.ToggleTheme(),
            Children = [new AwAUI.UI.Svg(_m.DarkTheme ? DevToolsIcons.Sun : DevToolsIcons.Moon) { Width = 13, Height = 13 }],
        };

        if (_dock is { } dock)
        {
            var currentPos = dock.GetPosition();
            var nextPos = dock.NextPosition();
            var actions = new NodeList
            {
                new Button
                {
                    Id = "dt-copy-agent",
                    Class = "dt-icon-btn",
                    AriaLabel = _m.AgentCopyLabel,
                    Disabled = _m.AgentClipboard is null || _m.ActivePanel is PanelTab.Console or PanelTab.Network,
                    OnClick = _ => _m.CopyForAgent(),
                    Children = [new AwAUI.UI.Svg(DevToolsIcons.Copy(_m.DarkTheme)) { Width = 13, Height = 13 }],
                },
                themeButton,
                new Button
                {
                    Id = "dt-dock-position",
                    Class = "dt-icon-btn",
                    AriaLabel = "Dock to " + nextPos,
                    OnClick = _ => dock.SetPosition(dock.NextPosition()),
                    Children = [new AwAUI.UI.Svg(DevToolsIcons.Dock(currentPos, _m.DarkTheme)) { Width = 13, Height = 13 }],
                },
            };
            if (dock.Undock is { } undock)
            {
                actions.Add(new Button
                {
                    Id = "dt-dock-undock",
                    Class = "dt-icon-btn",
                    AriaLabel = "Undock into separate window",
                    OnClick = _ => undock(),
                    Children = [new AwAUI.UI.Svg(DevToolsIcons.Undock(_m.DarkTheme)) { Width = 13, Height = 13 }],
                });
            }
            actions.Add(new Button
            {
                Id = "dt-dock-close",
                Class = "dt-icon-btn",
                AriaLabel = "Close DevTools",
                OnClick = _ => dock.Close(),
                Children = [new AwAUI.UI.Svg(DevToolsIcons.Close(_m.DarkTheme)) { Width = 13, Height = 13 }],
            });
            return new Div
            {
                Class = "dt-toolbar",
                Children =
                [
                    new Div
                    {
                        Class = "dt-toolbar-scroll",
                        Children =
                        [
                            pickButton,
                            new Div { Class = "dt-sep" },
                            PanelButton("Elements", PanelTab.Elements, "dt-panel-elements"),
                            PanelButton("Network", PanelTab.Network, "dt-panel-network", _m.NetworkRecording ? new Div { Class = "dt-tab-dot" } : null),
                            PanelButton("Console", PanelTab.Console, "dt-panel-console"),
                            PanelButton("Performance", PanelTab.Performance, "dt-panel-performance"),
                            PanelButton("Memory", PanelTab.Memory, "dt-panel-memory"),
                        ],
                    },
                    new Div
                    {
                        Class = "dt-dock-actions",
                        Children = actions,
                    },
                ],
            };
        }

        return new Div
        {
            Class = "dt-toolbar",
            Children =
            [
                pickButton,
                new Div { Class = "dt-sep" },
                PanelButton("Elements", PanelTab.Elements, "dt-panel-elements"),
                PanelButton("Network", PanelTab.Network, "dt-panel-network", _m.NetworkRecording ? new Div { Class = "dt-tab-dot" } : null),
                PanelButton("Console", PanelTab.Console, "dt-panel-console"),
                PanelButton("Performance", PanelTab.Performance, "dt-panel-performance"),
                PanelButton("Memory", PanelTab.Memory, "dt-panel-memory"),
                new Div { Class = "dt-spacer" },
                new Button
                {
                    Id = "dt-copy-agent",
                    Class = "dt-btn",
                    Disabled = _m.AgentClipboard is null || _m.ActivePanel is PanelTab.Console or PanelTab.Network,
                    OnClick = _ => _m.CopyForAgent(),
                    Children = [_m.AgentCopyLabel],
                },
                themeButton,
                _redock is { } redock
                    ? new Button
                    {
                        Id = "dt-panel-redock",
                        Class = "dt-icon-btn",
                        AriaLabel = "Dock to window",
                        OnClick = _ => redock(),
                        Children = [new AwAUI.UI.Svg(DevToolsIcons.Dock(DockPosition.Right, _m.DarkTheme)) { Width = 13, Height = 13 }],
                    }
                    : null,
                !_m.Connected && _m.ReconnectHandler is not null
                    ? new Button
                    {
                        Id = "dt-reconnect",
                        Class = "dt-btn primary",
                        Disabled = _m.Reconnecting,
                        OnClick = _ => _m.RequestReconnect(),
                        Children = [_m.Reconnecting ? "Reconnecting…" : "Reconnect"],
                    }
                    : null,
                _m.Connected && _m.Targets.Count > 1
                    ? new Button
                    {
                        Id = "dt-target-picker",
                        Class = "dt-conn-btn",
                        AriaLabel = "Switch target window",
                        OnClick = _ => _m.CycleTarget(),
                        Children =
                        [
                            new Div { Class = "dt-dot ok" },
                            new UIText
                            {
                                Id = "dt-connection",
                                Children = [(_m.AppName ?? "app") + " · " + (_m.TargetId ?? "") + " ▾"],
                            },
                        ],
                    }
                    : new Div
                    {
                        Class = "dt-conn",
                        Children =
                        [
                            new Div { Class = _m.Connected ? "dt-dot ok" : "dt-dot" },
                            new UIText
                            {
                                Id = "dt-connection",
                                Children = [_m.Connected ? (_m.AppName ?? "app") + " · " + (_m.TargetId ?? "") : _m.Status],
                            },
                        ],
                    },
            ],
        };
    }
}

/// <summary>
/// 元素面板顶部的搜索框：输入去抖 / 回车调用 <c>Tree.search</c>，结果按「命中原因 + 短标签」列出；
/// 选中一条会展开祖先、选中节点并滚动到应用里的元素。空查询清空结果。
/// </summary>
internal sealed class SearchBar : Component
{
    readonly InspectorModel _m;
    readonly PanelRefs _refs;

    public SearchBar(InspectorModel m, PanelRefs refs)
    {
        _m = m;
        _refs = refs;
    }

    protected override Node Build()
    {
        _ = _m.SearchRevision.Value;
        var children = new NodeList
        {
            new Input
            {
                Id = "dt-search",
                Class = "dt-search-input",
                Ref = _refs.SearchInput,
                Value = _m.SearchQuery,
                Placeholder = "Search tag, id, class, text or selector",
                OnInput = e => _m.SetSearchQuery(e.Value),
                OnSubmit = e => _m.SubmitSearch(e.Value),
                OnKeyDown = e =>
                {
                    if (e.PhysicalKey != PhysicalKey.Escape) return;
                    e.PreventDefault();
                    _m.ClearSearch();
                },
            },
        };
        if (_m.SearchQuery.Length > 0 || _m.SearchResults is not null)
            children.Add(new Button
            {
                Id = "dt-search-clear",
                Class = "dt-search-clear",
                OnClick = _ => _m.ClearSearch(),
                Children = ["×"],
            });
        if (Results() is { } results) children.Add(results);
        return new Div { Class = "dt-search", Children = children };
    }

    Node? Results()
    {
        if (_m.SearchError is null && !_m.Searching && _m.SearchResults is null) return null;
        var list = new NodeList();
        if (_m.SearchError is { } error)
        {
            list.Add(new UIText { Class = "dt-error", Id = "dt-search-error", Children = [error] });
        }
        else if (_m.Searching)
        {
            list.Add(new UIText { Class = "dt-search-note", Children = ["Searching…"] });
        }
        else if (_m.SearchResults is { Count: 0 } && !_m.SearchTruncated)
        {
            list.Add(new UIText { Class = "dt-search-note", Id = "dt-search-empty", Children = ["No results for \"" + TreeView.Clip(_m.SearchQuery, 60) + "\"."] });
        }
        else if (_m.SearchResults is { } found)
        {
            foreach (var result in found) list.Add(ResultRow(result));
            if (_m.SearchTruncated)
                list.Add(new UIText { Class = "dt-search-note", Children = ["More results are not shown."] });
        }
        return new Div { Class = "dt-search-results", Id = "dt-search-results", Children = list };
    }

    Node ResultRow(SearchResult result)
    {
        var button = new Button
        {
            Key = result.NodeId,
            Class = "dt-search-result",
            OnClick = _ => _m.SelectSearchResult(result),
            Children =
            [
                new Span { Class = "dt-search-match", Children = [result.Match] },
                new Span { Class = "dt-search-label", Children = [TreeView.Clip(result.Label, 120)] },
            ],
        };
        button.Id = "dt-search-result-" + result.NodeId.ToString(CultureInfo.InvariantCulture);
        button.Attributes["data-search-node"] = result.NodeId.ToString(CultureInfo.InvariantCulture);
        return button;
    }
}

/// <summary>
/// 元素树（虚拟化）：只为视口内的行（加一行余量）创建元素，滚动只改变哪些行被描述，元素数量与树的大小无关。
/// 行按节点 id 作 Key，滚动时复用存活元素。
/// </summary>
internal sealed class TreeView : Component
{
    readonly InspectorModel _m;
    readonly PanelRefs _refs;
    PointerDragSession<float> _drag;

    public TreeView(InspectorModel m, PanelRefs refs)
    {
        _m = m;
        _refs = refs;
    }

    /// <summary>缩进封顶的层数（更深的节点不再右移，避免极深的树把内容推出视口）。</summary>
    const int MaxIndentLevels = 48;

    /// <summary>属性值在行内显示的最大长度。</summary>
    const int MaxShownValue = 60;

    protected override Node Build()
    {
        _ = _m.TreeRevision.Value;
        _ = _m.TreeScrollRevision.Value;
        _m.ApplyPendingTreeClamp();
        var rows = _m.Tree.Rows;
        const float rh = InspectorModel.RowHeight;
        var children = new NodeList();
        if (!_m.Loaded)
        {
            children.Add(new UIText { Class = "dt-empty", Children = [_m.Status] });
        }
        else
        {
            int first = Math.Max(0, (int)(_m.TreeScrollTop / rh));
            int count = (int)Math.Ceiling(_m.TreeViewportHeight / rh) + 1;
            int last = Math.Min(rows.Count, first + count);
            var list = new NodeList();
            for (int i = first; i < last; i++) list.Add(Row(rows[i]));
            float offset = first * rh - _m.TreeScrollTop;
            children.Add(new Div
            {
                Class = "dt-rows",
                Style = "top:" + Px(offset),
                Children = list,
            });
            if (Scrollbar(rows.Count * rh) is { } bar) children.Add(bar);
        }
        return new Div
        {
            Class = "dt-tree",
            Id = "dt-tree",
            Ref = _refs.TreeViewport,
            OnPointerLeave = _ => _m.Hover(0),
            // 虚拟化的树由模型自己滚动（只描述可见的行）：接管滚轮，阻止滚动系统的默认滚动
            OnWheel = e =>
            {
                _m.ScrollTreeBy(e.DeltaY);
                e.PreventDefault();
            },
            Children = children,
        };
    }

    Node Row(in TreeRow row)
    {
        var n = row.Node;
        bool twisty = n.HasChildren && n.InlineText is null;
        var arrow = twisty
            ? new Div
            {
                Class = "dt-twisty",
                OnClick = e =>
                {
                    e.StopPropagation();
                    _m.Toggle(n);
                },
                Children = [new Div { Class = n.Expanded ? "dt-arrow-down" : "dt-arrow-right" }],
            }
            : new Div { Class = "dt-twisty" };
        int indent = 4 + Math.Min(row.Depth, MaxIndentLevels) * 12;
        var div = new Div
        {
            Key = n.Id,
            Class = ReferenceEquals(n, _m.Selected) ? "dt-row selected" : "dt-row",
            Style = "padding-left:" + indent.ToString(CultureInfo.InvariantCulture) + "px",
            OnClick = _ => _m.Select(n),
            OnPointerEnter = _ => _m.Hover(n.Id),
            Children = [arrow, Label(n)],
        };
        div.Attributes["data-node"] = n.Id.ToString(CultureInfo.InvariantCulture);
        return div;
    }

    static Node Label(DomNode n)
    {
        var t = new UIText { Class = "dt-label" };
        if (n.IsText)
        {
            t.Children.Add(new Span { Class = "t-text", Children = ["\"" + Clip(n.Text ?? "", 120) + (n.TextTruncated ? "…" : "") + "\""] });
            return t;
        }
        string tag = n.Tag ?? "?";
        t.Children.Add(new Span { Class = "t-tag", Children = ["<" + tag] });
        if (n.ElementId is { } id) Attr(t, "id", id);
        if (n.Classes is { Length: > 0 } cls) Attr(t, "class", string.Join(" ", cls));
        if (n.Attributes is { } attrs)
            foreach (var kv in attrs) Attr(t, kv.Key, kv.Value);
        t.Children.Add(new Span { Class = "t-tag", Children = [">"] });
        if (n.InlineText is { } text)
        {
            t.Children.Add(new Span { Class = "t-text", Children = [Clip(text.Text ?? "", TreeMirror.MaxInlineTextLength)] });
            t.Children.Add(new Span { Class = "t-tag", Children = ["</" + tag + ">"] });
        }
        else if (!n.HasChildren)
        {
            t.Children.Add(new Span { Class = "t-tag", Children = ["</" + tag + ">"] });
        }
        else if (!n.Expanded)
        {
            t.Children.Add(new Span { Class = "t-dim", Children = ["…"] });
            t.Children.Add(new Span { Class = "t-tag", Children = ["</" + tag + ">"] });
        }
        // 组件的第一个元素旁标出组件名（元素属于哪个组件）
        if (n.ComponentName is { } comp && n.Parent?.ComponentName != comp)
            t.Children.Add(new Span { Class = "t-comp", Children = ["  " + Clip(comp, 60)] });
        return t;
    }

    static void Attr(UIText t, string name, string value)
    {
        t.Children.Add(new Span { Class = "t-attr", Children = [" " + Clip(name, MaxShownValue)] });
        t.Children.Add(new Span { Class = "t-tag", Children = ["=\""] });
        t.Children.Add(new Span { Class = "t-val", Children = [Clip(value, MaxShownValue)] });
        t.Children.Add(new Span { Class = "t-tag", Children = ["\""] });
    }

    internal static string Clip(string s, int max)
    {
        // 快速路径：短文本且不含控制字符时零分配直接返回原字符串
        if (s.Length <= max)
        {
            bool clean = true;
            for (int i = 0; i < s.Length; i++)
            {
                if (char.IsControl(s[i])) { clean = false; break; }
            }
            if (clean) return s;
        }
        // 控制字符（换行等）显示成空格，避免一行变多行
        var sb = new StringBuilder(Math.Min(s.Length, max + 1));
        foreach (char c in s)
        {
            if (sb.Length >= max)
            {
                sb.Append('…');
                break;
            }
            sb.Append(char.IsControl(c) ? ' ' : c);
        }
        if (sb.Length > 0 && char.IsHighSurrogate(sb[sb.Length - 1])) sb.Length--;
        return sb.ToString();
    }

    Node? Scrollbar(float contentHeight)
    {
        float vh = _m.TreeViewportHeight;
        if (contentHeight <= vh + 0.5f) return null;
        float thumb = Math.Max(24, vh * vh / contentHeight);
        float max = _m.MaxTreeScroll;
        float top = max <= 0 ? 0 : _m.TreeScrollTop / max * (vh - thumb);
        return new Div
        {
            Key = "scrollbar",
            Class = "dt-scrollbar",
            OnPointerDown = e =>
            {
                // 点在滑块外：翻一页
                if (e.Target is { } t && t.HasClass("dt-thumb")) return;
                var box = _refs.TreeViewport.Current?.BoundingRect ?? default;
                float y = e.Position.Y - box.Y;
                _m.ScrollTreeBy(y < top ? -vh : vh);
            },
            Children =
            [
                new Div
                {
                    Key = "thumb",
                    Class = "dt-thumb",
                    Style = "top:" + Px(top) + ";height:" + Px(thumb),
                    OnPointerDown = e =>
                    {
                        if (e.CurrentTarget is { } target) _drag.Begin(target, e, _m.TreeScrollTop);
                    },
                    OnPointerMove = e =>
                    {
                        if (!_drag.IsActiveFor(e)) return;
                        float track = Math.Max(1, _m.TreeViewportHeight - thumb);
                        _m.ScrollTreeTo(_drag.State + (e.Position.Y - _drag.StartPosition.Y) / track * _m.MaxTreeScroll);
                    },
                    OnPointerUp = e => _drag.EndIfMatches(e),
                    OnPointerCancel = _ => _drag.End(),
                },
            ],
        };
    }

    internal static string Px(float v) =>
        (float.IsNaN(v) || float.IsInfinity(v) ? 0 : v).ToString("0.##", CultureInfo.InvariantCulture) + "px";
}

/// <summary>右侧：页签、可滚动的内容区、盒模型图。</summary>
internal sealed class SidePane : Component
{
    readonly InspectorModel _m;
    readonly PanelRefs _refs;

    public SidePane(InspectorModel m, PanelRefs refs)
    {
        _m = m;
        _refs = refs;
    }

    protected override Node Build()
    {
        _ = _m.StylesRevision.Value;
        _ = _m.ChromeRevision.Value;
        var tab = _m.Tab;
        Node Tab(string label, SideTab t) => new Div
        {
            Key = label,
            Id = "dt-tab-" + label.ToLowerInvariant(),
            Class = tab == t ? "dt-tab on" : "dt-tab",
            OnClick = _ => _m.SetTab(t),
            Children = [new UIText { Children = [label] }],
        };
        Node? actionBar = tab switch
        {
            SideTab.Styles => new Div
            {
                Class = "dt-side-actions",
                Children =
                [
                    new UIText { Class = "dt-side-actions-label", Children = ["Matched rules"] },
                    new Div
                    {
                        Class = "dt-side-actions-btns",
                        Children =
                        [
                            new Button
                            {
                                Class = "dt-mini", Id = "dt-scroll-into-view", Disabled = _m.Selected is null,
                                OnClick = _ => _m.ScrollSelectedIntoView(),
                                Children = ["Scroll"],
                            },
                            new Button
                            {
                                Class = "dt-mini", Id = "dt-copy-selector", Disabled = _m.Selected is null || _m.AgentClipboard is null,
                                OnClick = _ => _m.CopySelectedSelector(),
                                Children = [_m.SelectorCopyLabel],
                            },
                            new Button
                            {
                                Class = "dt-mini", Id = "dt-toggle-hide", Disabled = _m.Selected is null,
                                OnClick = _ => _m.ToggleSelectedVisibility(),
                                Children = [_m.IsSelectedHidden ? "Show" : "Hide"],
                            },
                            new Button
                            {
                                Class = "dt-mini", Id = "dt-why-layout", Disabled = _m.Selected is null,
                                OnClick = _ => _m.ToggleLayoutExplanation(),
                                Children = [_m.ExplainLayout ? "Hide reasons" : "Why this size?"],
                            },
                            new Button { Class = "dt-mini", Id = "dt-reset", OnClick = _ => _m.ClearOverrides(), Children = ["Reset edits"] },
                        ],
                    },
                ],
            },
            SideTab.Computed => new Div
            {
                Class = "dt-side-actions",
                Children =
                [
                    new Input
                    {
                        Id = "dt-computed-filter",
                        Class = "dt-computed-filter",
                        Placeholder = "Filter computed styles…",
                        Value = _m.ComputedFilter,
                        OnInput = e => _m.SetComputedFilter(e.Value),
                    },
                    string.IsNullOrEmpty(_m.ComputedFilter)
                        ? null
                        : new Button { Class = "dt-mini", Id = "dt-computed-filter-clear", OnClick = _ => _m.SetComputedFilter(""), Children = ["Clear"] },
                    new Button { Class = "dt-mini", OnClick = _ => _m.ToggleShowAllComputed(), Children = [_m.ShowAllComputed ? "Hide initial" : "Show all"] },
                ],
            },
            SideTab.Stylesheets => new Div
            {
                Class = "dt-side-actions",
                Children =
                [
                    new UIText { Class = "dt-side-actions-label", Children = ["Live CSS stylesheets"] },
                    new Button { Class = "dt-mini", Id = "dt-sheets-reload", OnClick = _ => _m.ReloadStyleSheets(), Children = ["Reload"] },
                ],
            },
            _ => null,
        };
        return new Div
        {
            Class = "dt-side",
            Children =
            [
                new Div
                {
                    Class = "dt-tabs",
                    Children =
                    [
                        Tab("Styles", SideTab.Styles), Tab("Computed", SideTab.Computed), Tab("Attributes", SideTab.Attributes),
                        Tab("Events", SideTab.Events), Tab("Stylesheets", SideTab.Stylesheets), Tab("Components", SideTab.Components),
                    ],
                },
                actionBar,
                new Div
                {
                    Class = "dt-scroll",
                    Id = "dt-side",
                    Ref = _refs.SideViewport,
                    OnWheel = e =>
                    {
                        _m.ScrollSideBy(e.DeltaY);
                        e.PreventDefault();
                    },
                    Children =
                    [
                        tab switch
                        {
                            SideTab.Computed => new ComputedView(_m, _refs),
                            SideTab.Attributes => new AttributesView(_m, _refs),
                            SideTab.Events => new EventsView(_m, _refs),
                            SideTab.Stylesheets => new StylesheetsView(_m, _refs),
                            SideTab.Components => new ComponentsView(_m, _refs),
                            _ => new StylesView(_m, _refs),
                        },
                    ],
                },
                new BoxModelView(_m, _refs),
            ],
        };
    }
}

/// <summary>样式页：<c>element.style</c>、匹配的规则（按级联优先级从高到低）与继承的规则；值可点击编辑，勾选框开关声明。</summary>
internal sealed class StylesView : Component
{
    readonly InspectorModel _m;
    readonly PanelRefs _refs;

    public StylesView(InspectorModel m, PanelRefs refs)
    {
        _m = m;
        _refs = refs;
    }

    protected override Node Build()
    {
        _ = _m.StylesRevision.Value;
        var content = new NodeList();
        if (_m.StylesError is { } err) content.Add(new UIText { Class = "dt-error", Id = "dt-styles-error", Children = [err] });
        if (_m.PseudoError is { } pseudoError) content.Add(new UIText { Class = "dt-error", Id = "dt-pseudo-error", Children = [pseudoError] });
        if (_m.Selected is not null)
        {
            content.Add(PseudoBar());
            if (_m.ExplainLayout)
            {
                var rows = new NodeList();
                foreach (string reason in _m.LayoutReasons()) rows.Add(new UIText { Class = "dt-reason", Children = [reason] });
                content.Add(new Div { Class = "dt-section", Id = "dt-layout-reasons", Children = rows });
            }
        }
        if (_m.Selected is null)
        {
            content.Add(new UIText { Class = "dt-note", Children = ["Select an element in the tree, or click Select and pick one in the app."] });
        }
        else if (_m.Styles is { } styles)
        {
            if (_m.Selected.IsText) content.Add(new UIText { Class = "dt-note", Children = ["Text node: showing the styles of its parent element."] });
            foreach (var section in styles.Sections)
            {
                if (section.Title is { } title) content.Add(new UIText { Class = "dt-section-title", Children = [title] });
                for (int i = 0; i < section.Blocks.Count; i++) content.Add(Block(section.Blocks[i], i));
            }
        }
        return new Div
        {
            Class = "dt-scroll-content",
            Style = "top:" + TreeView.Px(-_m.SideScrollTop),
            Children = content,
        };
    }

    /// <summary>强制伪状态的开关（状态列表取自 <c>StyleInspector.ForceablePseudoStates</c>）；全部关闭时发空数组。</summary>
    Node PseudoBar()
    {
        var toggles = new NodeList();
        foreach (var state in InspectorModel.ForceablePseudoStates)
        {
            var button = new Button
            {
                Key = state,
                Class = _m.IsPseudoStateForced(state) ? "dt-pseudo on" : "dt-pseudo",
                OnClick = _ => _m.TogglePseudoState(state),
                Children = [":" + state],
            };
            button.Id = "dt-pseudo-" + state;
            button.Attributes["data-pseudo"] = state;
            toggles.Add(button);
        }
        return new Div
        {
            Class = "dt-pseudo-bar",
            Children =
            [
                new Div
                {
                    Class = "dt-pseudo-head",
                    Children =
                    [
                        new UIText { Class = "dt-pseudo-title", Children = ["Force state"] },
                        new Div { Class = "dt-spacer" },
                        new UIText { Class = "dt-pseudo-clear", Children = ["clear"], OnClick = _ => _m.ClearPseudoStates() },
                    ],
                },
                new Div { Class = "dt-pseudo-list", Children = toggles },
            ],
        };
    }

    Node Block(StyleBlock b, int index)
    {
        var lines = new NodeList();
        var head = new Div
        {
            Class = "dt-rule-head",
            Children =
            [
                new Div
                {
                    Class = "dt-selector-wrap",
                    Children =
                    [
                        new UIText
                        {
                            Class = "dt-selector",
                            Children = [TreeView.Clip(b.Selector, 200) + (b.Media is { } media ? "  @media " + TreeView.Clip(media, 60) : "") + " {"],
                        },
                    ],
                },
                b.Source is { } src
                    ? new Button
                    {
                        Class = "dt-source-btn",
                        OnClick = _ => _m.CopySourceLocation(src),
                        Children = [_m.LastCopiedSource == src ? "Copied: " + TreeView.Clip(src, 48) : TreeView.Clip(src, 60)],
                    }
                    : null,
            ],
        };
        lines.Add(head);
        for (int i = 0; i < b.Decls.Count; i++)
        {
            var d = b.Decls[i];
            if (b.Inherited && !StylesSnapshot.IsInheritedProperty(d.Name)) continue;
            lines.Add(Decl(b, d, i));
        }
        if (_m.Editing is { } edit && edit.Matches(b, -1))
            lines.Add(new Div { Key = "new", Class = "dt-decl dt-decl-edit", Children = [new EditBox(_m, "name: value", autocompleteProperty: true) { Key = "edit" }] });
        else if (b.Editable && !b.Inherited)
            lines.Add(new Div
            {
                Key = "add",
                Class = "dt-add",
                OnClick = _ => _m.BeginEdit(b, -1),
                Children = [new UIText { Children = ["+ add property"] }],
            });
        lines.Add(new UIText { Class = "dt-brace", Children = ["}"] });
        var div = new Div
        {
            Key = (b.RuleId ?? "inline") + "@" + index.ToString(CultureInfo.InvariantCulture),
            Class = "dt-rule",
            Children = lines,
        };
        div.Attributes["data-rule"] = b.RuleId ?? "inline";
        return div;
    }

    Node Decl(StyleBlock b, StyleDecl d, int i)
    {
        bool editing = _m.Editing is { } edit && edit.Matches(b, i);
        bool overridden = d.Status == "overridden" && !d.Disabled;
        bool bad = d.Status is "invalid" or "unsupported";
        var cls = "dt-decl" + (d.Disabled || d.Status == "inactive" ? " off" : "") + (bad ? " bad" : "");
        var parts = new NodeList();
        if (b.Editable && !b.Inherited)
        {
            var check = new Div
            {
                Class = d.Disabled ? "dt-check" : "dt-check on",
                Role = AwAUI.UI.Role.CheckBox,
                AriaLabel = (d.Disabled ? "Enable " : "Disable ") + d.Name,
                OnClick = _ => _m.ToggleDeclaration(b, i),
                Children = d.Disabled ? [] : [new AwAUI.UI.Svg(DevToolsIcons.CheckWhite) { Width = 10, Height = 10 }],
            };
            check.Attributes["aria-checked"] = d.Disabled ? "false" : "true";
            parts.Add(check);
        }
        else parts.Add(new Div { Style = "width:19px;flex-shrink:0" });

        var text = new NodeList
        {
            new UIText { Class = "dt-prop", Children = [TreeView.Clip(d.Name, 80)] },
            new UIText { Class = "dt-colon", Children = [": "] },
        };
        if (Swatch(d) is { } sw) text.Add(sw);
        if (editing) text.Add(new EditBox(_m, d.Value) { Key = "edit" });
        else
        {
            var value = new UIText
            {
                Class = "dt-value",
                Children = [TreeView.Clip(d.Value, 200) + (d.Important ? " !important" : "")],
            };
            if (b.Editable && !b.Inherited) value.OnClick = _ => _m.BeginEdit(b, i);
            value.Attributes["data-prop"] = d.Name;
            text.Add(value);
        }
        if (!editing) text.Add(new UIText { Class = "dt-colon", Children = [";"] });
        if (!editing && (overridden || d.Disabled)) text.Add(new Div { Class = "dt-strike", Style = "left:0;right:0" });
        parts.Add(new Div { Style = "position:relative;display:flex;align-items:center", Children = text });
        if (bad) parts.Add(new UIText { Class = "dt-warn", Children = [d.Status + (d.Reason is { } r ? ": " + TreeView.Clip(r, 80) : "")] });
        var div = new Div { Key = d.Name + "#" + i.ToString(CultureInfo.InvariantCulture), Class = cls, Children = parts };
        div.Attributes["data-decl"] = d.Name;
        if (d.Disabled) div.Attributes["data-disabled"] = "true";
        return div;
    }

    /// <summary>颜色值旁的色块（值先经 CSS 颜色解析器规范化，不会把对端的文本拼进面板的内联样式）。</summary>
    internal static Node? Swatch(StyleDecl d) => Swatch(d.Value);

    internal static Node? Swatch(string? rawValue)
    {
        if (string.IsNullOrEmpty(rawValue) || rawValue.Length > 64 || !CssColorParser.TryParse(rawValue.Trim(), out var color) || color.IsCurrentColor) return null;
        return new Div { Class = "dt-swatch", Style = "background-color:" + color };
    }
}

/// <summary>CSS 属性名自动补全目录（直接读取 <see cref="CssProperties.All"/>，零反射、AOT 安全）。</summary>
internal static class CssPropertySuggestions
{
    static readonly string[] s_allNames = BuildSortedNames();

    static string[] BuildSortedNames()
    {
        var all = CssProperties.All;
        var names = new string[all.Count];
        for (int i = 0; i < all.Count; i++) names[i] = all[i].Name;
        Array.Sort(names, StringComparer.Ordinal);
        return names;
    }

    /// <summary>
    /// 当新增声明尚未输入冒号时，按前缀优先、子串其次返回最多 <paramref name="max"/> 条匹配的属性名。
    /// </summary>
    public static List<string> Match(string? draft, int max = 8)
    {
        var result = new List<string>(max);
        if (string.IsNullOrWhiteSpace(draft) || max <= 0) return result;
        if (draft.IndexOf(':') >= 0) return result;
        string query = draft.Trim();
        if (query.Length == 0) return result;

        for (int i = 0; i < s_allNames.Length && result.Count < max; i++)
        {
            if (s_allNames[i].StartsWith(query, StringComparison.OrdinalIgnoreCase))
                result.Add(s_allNames[i]);
        }
        if (result.Count < max)
        {
            for (int i = 0; i < s_allNames.Length && result.Count < max; i++)
            {
                string name = s_allNames[i];
                if (!name.StartsWith(query, StringComparison.OrdinalIgnoreCase)
                    && name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                    result.Add(name);
            }
        }
        return result;
    }
}

/// <summary>声明的编辑框：挂载时获得焦点；回车提交，Esc 取消，失去焦点时提交（同浏览器）；新增属性时支持 CSS 属性名自动补全。</summary>
internal sealed class EditBox : Component
{
    readonly InspectorModel _m;
    readonly string _placeholder;
    readonly bool _autocompleteProperty;
    readonly Ref<Element> _inputRef = new();
    readonly State<string> _draft;
    readonly State<int> _selected = new(0);
    bool _suppressBlurCommit;

    public EditBox(InspectorModel m, string placeholder, bool autocompleteProperty = false)
    {
        _m = m;
        _placeholder = placeholder;
        _autocompleteProperty = autocompleteProperty;
        _draft = new State<string>(m.EditDraft ?? "");
    }

    void ApplySuggestion(string propertyName)
    {
        string completed = propertyName + ": ";
        _m.EditDraft = completed;
        _draft.Value = completed;
        _selected.Value = 0;
        _inputRef.Current?.Focus();
    }

    protected override Node Build()
    {
        string current = _draft.Value;
        List<string>? suggestions = _autocompleteProperty ? CssPropertySuggestions.Match(current) : null;
        int selected = _selected.Value;
        if (suggestions is { Count: > 0 })
        {
            if (selected < 0 || selected >= suggestions.Count) selected = 0;
        }
        else
        {
            selected = 0;
        }

        var input = new Input
        {
            Class = "dt-edit",
            Id = "dt-edit",
            Ref = _inputRef,
            Value = current,
            Placeholder = _placeholder,
            OnInput = e =>
            {
                _m.EditDraft = e.Value;
                _draft.Value = e.Value;
                _selected.Value = 0;
            },
            OnSubmit = e =>
            {
                if (suggestions is { Count: > 0 } && e.Value.IndexOf(':') < 0)
                {
                    ApplySuggestion(suggestions[selected]);
                    return;
                }
                _m.CommitEdit(e.Value);
            },
            OnKeyDown = e =>
            {
                if (e.PhysicalKey == PhysicalKey.Escape)
                {
                    e.PreventDefault();
                    _m.CancelEdit();
                    return;
                }
                if (suggestions is { Count: > 0 })
                {
                    if (e.PhysicalKey == PhysicalKey.ArrowDown)
                    {
                        e.PreventDefault();
                        _selected.Value = (selected + 1) % suggestions.Count;
                        return;
                    }
                    if (e.PhysicalKey == PhysicalKey.ArrowUp)
                    {
                        e.PreventDefault();
                        _selected.Value = (selected - 1 + suggestions.Count) % suggestions.Count;
                        return;
                    }
                    if (e.PhysicalKey == PhysicalKey.Tab)
                    {
                        e.PreventDefault();
                        ApplySuggestion(suggestions[selected]);
                        return;
                    }
                }
                if (e.PhysicalKey is PhysicalKey.ArrowUp or PhysicalKey.ArrowDown)
                {
                    int dir = e.PhysicalKey == PhysicalKey.ArrowUp ? 1 : -1;
                    bool fast = (e.Modifiers & KeyModifiers.Shift) != 0;
                    bool fine = (e.Modifiers & KeyModifiers.Alt) != 0;
                    if (_m.TryNudgeEditValue(dir, fast, fine))
                    {
                        _draft.Value = _m.EditDraft;
                        e.PreventDefault();
                    }
                }
            },
            OnBlur = _ =>
            {
                if (_suppressBlurCommit)
                {
                    _suppressBlurCommit = false;
                    return;
                }
                _m.CommitEdit(_m.EditDraft);
            },
        };

        if (suggestions is not { Count: > 0 })
            return input;

        var items = new NodeList();
        for (int i = 0; i < suggestions.Count; i++)
        {
            string name = suggestions[i];
            int idx = i;
            var item = new Div
            {
                Key = name,
                Class = idx == selected ? "dt-suggest-item on" : "dt-suggest-item",
                OnPointerDown = e =>
                {
                    e.PreventDefault();
                    _suppressBlurCommit = true;
                    ApplySuggestion(name);
                },
                Children = [new UIText { Children = [name] }],
            };
            item.Attributes["data-suggest"] = name;
            items.Add(item);
        }

        return new Div
        {
            Class = "dt-edit-wrap",
            Children =
            [
                input,
                new Div { Id = "dt-suggest-list", Class = "dt-suggest-list", Children = items },
            ],
        };
    }

    protected override void OnMount()
    {
        if (_inputRef.Current is { } el) el.Focus();
        else foreach (var e in GetRootElements()) e.Focus();
    }
}

/// <summary>
/// 属性页：id、class 与元素的其它属性，点值即编辑（回车提交、Esc 取消、失焦提交），用
/// <c>Tree.setAttribute</c> / <c>Tree.removeAttribute</c> / <c>Tree.setClasses</c> 写回。只读属性的错误（-32004）直接显示。
/// </summary>
internal sealed class AttributesView : Component
{
    readonly InspectorModel _m;
    readonly PanelRefs _refs;

    public AttributesView(InspectorModel m, PanelRefs refs)
    {
        _m = m;
        _refs = refs;
    }

    protected override Node Build()
    {
        _ = _m.StylesRevision.Value;
        var content = new NodeList();
        if (_m.AttributesError is { } error)
            content.Add(new UIText { Class = "dt-error", Id = "dt-attributes-error", Children = [error] });
        if (_m.Selected is null)
        {
            content.Add(new UIText { Class = "dt-note", Children = ["Select an element in the tree, or click Select and pick one in the app."] });
        }
        else if (_m.Selected.IsText)
        {
            content.Add(new UIText { Class = "dt-note", Children = ["Text nodes have no attributes."] });
        }
        else
        {
            var node = _m.Selected;
            content.Add(new UIText { Class = "dt-section-title", Children = ["Attributes"] });
            content.Add(Row(new IdAttributeEdit(), "id", node.ElementId ?? ""));
            content.Add(Row(new ClassAttributeEdit(), "class", node.Classes is { Length: > 0 } classes ? string.Join(" ", classes) : ""));
            if (node.Attributes is { } attrs)
                foreach (var kv in attrs)
                    content.Add(Row(new CustomAttributeEdit(kv.Key), kv.Key, kv.Value));
            if (_m.AttributeEditing is NewAttributeEdit)
                content.Add(new Div { Class = "dt-attr-row", Children = [new AttrEditBox(_m, "name=value") { Key = "new" }] });
            else
                content.Add(new Div
                {
                    Class = "dt-attr-add",
                    Id = "dt-attr-add",
                    OnClick = _ => _m.BeginAddAttribute(),
                    Children = [new UIText { Children = ["+ add attribute"] }],
                });
        }
        return new Div
        {
            Class = "dt-scroll-content",
            Style = "top:" + TreeView.Px(-_m.SideScrollTop),
            Children = content,
        };
    }

    Node Row(AttributeEditState target, string name, string value)
    {
        bool editing = target.Equals(_m.AttributeEditing);
        Node shown;
        if (editing)
        {
            shown = new AttrEditBox(_m, target is CustomAttributeEdit ? "value" : name) { Key = "edit" };
        }
        else
        {
            var text = new UIText
            {
                Class = "dt-attr-value",
                Children = [value.Length == 0 ? "\"\"" : TreeView.Clip(value, 160)],
            };
            text.OnClick = _ => Begin(target, value);
            text.Attributes["data-attr-value"] = name;
            shown = text;
        }
        var row = new Div
        {
            Key = name,
            Class = "dt-attr-row",
            Children =
            [
                new UIText { Class = "dt-attr-name", Children = [name] },
                new UIText { Class = "dt-attr-eq", Children = ["="] },
                shown,
                new Button
                {
                    Class = "dt-attr-remove",
                    OnClick = _ => _m.RemoveAttribute(name),
                    Children = ["×"],
                },
            ],
        };
        row.Attributes["data-attr"] = name;
        return row;
    }

    void Begin(AttributeEditState target, string value)
    {
        switch (target)
        {
            case IdAttributeEdit: _m.BeginIdEdit(); break;
            case ClassAttributeEdit: _m.BeginClassEdit(); break;
            case CustomAttributeEdit custom: _m.BeginAttributeEdit(custom.Name, value); break;
            case NewAttributeEdit: _m.BeginAddAttribute(); break;
        }
    }
}

/// <summary>属性编辑框：挂载时获得焦点；回车提交，Esc 取消，失去焦点时提交。</summary>
internal sealed class AttrEditBox : Component
{
    readonly InspectorModel _m;
    readonly string _placeholder;

    public AttrEditBox(InspectorModel m, string placeholder)
    {
        _m = m;
        _placeholder = placeholder;
    }

    protected override Node Build() => new Input
    {
        Class = "dt-attr-edit",
        Id = "dt-attr-edit",
        Value = _m.AttributeDraft,
        Placeholder = _placeholder,
        OnInput = e => _m.AttributeDraft = e.Value,
        OnSubmit = e => _m.CommitAttributeEdit(e.Value),
        OnKeyDown = e =>
        {
            if (e.PhysicalKey != PhysicalKey.Escape) return;
            e.PreventDefault();
            _m.CancelAttributeEdit();
        },
        OnBlur = _ => _m.CommitAttributeEdit(_m.AttributeDraft),
    };

    protected override void OnMount()
    {
        foreach (var e in GetRootElements()) e.Focus();
    }
}

/// <summary>计算值页：默认只列出有声明设置的属性，「Show all」列出全部。</summary>
internal sealed class ComputedView : Component
{
    readonly InspectorModel _m;
    readonly PanelRefs _refs;

    public ComputedView(InspectorModel m, PanelRefs refs)
    {
        _m = m;
        _refs = refs;
    }

    protected override Node Build()
    {
        _ = _m.StylesRevision.Value;
        var list = new NodeList();
        if (_m.Selected is null) list.Add(new UIText { Class = "dt-note", Children = ["No element selected."] });
        else if (_m.Computed is { } computed)
        {
            string filter = _m.ComputedFilter.Trim();
            foreach (var p in computed)
            {
                if (!_m.ShowAllComputed && p.Origin is "initial" or "default") continue;
                if (filter.Length > 0
                    && p.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0
                    && p.Value.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                var valParts = new NodeList();
                if (StylesView.Swatch(p.Value) is { } swatch) valParts.Add(swatch);
                valParts.Add(new UIText { Class = "dt-computed-value", Children = [TreeView.Clip(p.Value, 200)] });
                list.Add(new Div
                {
                    Key = p.Name,
                    Class = "dt-computed-row",
                    Children =
                    [
                        new UIText { Class = "dt-computed-name", Children = [TreeView.Clip(p.Name, 60)] },
                        new Div { Style = "flex:1;min-width:0;display:flex;align-items:center", Children = valParts },
                        new UIText { Class = "dt-computed-origin", Children = [p.Origin] },
                    ],
                });
            }
            if (list.Count == 0 && filter.Length > 0)
                list.Add(new UIText { Class = "dt-note", Children = ["No matching computed properties."] });
        }
        return new Div
        {
            Class = "dt-scroll-content",
            Style = "top:" + TreeView.Px(-_m.SideScrollTop),
            Children = list,
        };
    }
}

/// <summary>事件页：最近的协议事件（方法名 + 截断的参数），新的在上。</summary>
internal sealed class EventsView : Component
{
    readonly InspectorModel _m;
    readonly PanelRefs _refs;

    public EventsView(InspectorModel m, PanelRefs refs)
    {
        _m = m;
        _refs = refs;
    }

    protected override Node Build()
    {
        _ = _m.LogRevision.Value;
        _ = _m.StylesRevision.Value;
        var entries = new List<LogEntry>(_m.Log);
        var list = new NodeList();
        if (entries.Count == 0) list.Add(new UIText { Class = "dt-note", Children = ["No protocol events yet."] });
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            var e = entries[i];
            list.Add(new Div
            {
                Key = e.Seq,
                Class = "dt-log-row",
                Children =
                [
                    new UIText { Class = "dt-log-method", Children = [e.Method] },
                    new UIText { Class = "dt-log-detail", Children = [TreeView.Clip(e.Detail, 160)] },
                ],
            });
        }
        return new Div
        {
            Class = "dt-scroll-content",
            Style = "top:" + TreeView.Px(-_m.SideScrollTop),
            Children = list,
        };
    }
}

/// <summary>
/// 样式表页：列出 <c>Css.getStyleSheets</c> 的样式表（来源 / 标题、origin、disabled、editable），
/// 选中后经 <c>Css.getStyleSheetText</c> 载入文本，在等宽多行编辑器里修改，Apply 调用 <c>Css.setStyleSheetText</c> 并显示诊断。
/// 只读样式表的编辑器不可编辑。外部修改（<c>Css.styleSheetChanged</c>）会刷新文本，但不会覆盖未保存的草稿。
/// </summary>
internal sealed class StylesheetsView : Component
{
    readonly InspectorModel _m;
    readonly PanelRefs _refs;

    public StylesheetsView(InspectorModel m, PanelRefs refs)
    {
        _m = m;
        _refs = refs;
    }

    protected override Node Build()
    {
        _ = _m.SheetsRevision.Value;
        var content = new NodeList();
        if (_m.StyleSheetsError is { } error)
            content.Add(new UIText { Class = "dt-error", Id = "dt-sheets-error", Children = [error] });
        if (_m.StyleSheets is not { } sheets)
        {
            content.Add(new UIText { Class = "dt-note", Id = "dt-sheets-loading", Children = ["Loading style sheets…"] });
        }
        else if (sheets.Count == 0)
        {
            content.Add(new UIText { Class = "dt-note", Id = "dt-sheets-empty", Children = ["No style sheets."] });
        }
        else
        {
            content.Add(new UIText { Class = "dt-section-title", Id = "dt-sheets-count", Children = [sheets.Count + (sheets.Count == 1 ? " style sheet" : " style sheets")] });
            var list = new NodeList();
            for (int i = 0; i < sheets.Count; i++) list.Add(SheetRow(sheets[i], i));
            content.Add(new Div { Class = "dt-sheet-list", Id = "dt-sheet-list", Children = list });
        }
        if (_m.SelectedSheetId is { } selected)
            content.Add(EditorPane(selected, _m.StyleSheets?.Find(e => e.SheetId == selected)));
        else if (_m.StyleSheets is { Count: > 0 })
            content.Add(new UIText { Class = "dt-note", Children = ["Select a style sheet to edit its text."] });
        return new Div
        {
            Class = "dt-scroll-content",
            Style = "top:" + TreeView.Px(-_m.SideScrollTop),
            Children = content,
        };
    }

    Node SheetRow(StyleSheetEntry sheet, int index)
    {
        var parts = new NodeList
        {
            new UIText { Class = "dt-sheet-name", Children = [TreeView.Clip(sheet.DisplayName, 100)] },
            new UIText { Class = "dt-sheet-origin", Children = [sheet.Origin] },
        };
        if (sheet.Disabled) parts.Add(new UIText { Class = "dt-sheet-badge", Children = ["disabled"] });
        if (!sheet.Editable) parts.Add(new UIText { Class = "dt-sheet-badge", Children = ["read-only"] });
        var row = new Button
        {
            Key = sheet.SheetId,
            Id = "dt-sheet-" + index.ToString(CultureInfo.InvariantCulture),
            Class = sheet.SheetId == _m.SelectedSheetId ? "dt-sheet-row on" : "dt-sheet-row",
            OnClick = _ => _m.SelectStyleSheet(sheet.SheetId),
            Children = parts,
        };
        row.Attributes["data-sheet"] = sheet.SheetId;
        return row;
    }

    Node EditorPane(string sheetId, StyleSheetEntry? sheet)
    {
        var content = new NodeList();
        if (sheet is null)
        {
            content.Add(new UIText { Class = "dt-note", Children = ["Style sheet " + TreeView.Clip(sheetId, 60) + " is not in the list any more."] });
            return new Div { Class = "dt-sheet-editor-pane", Children = content };
        }
        content.Add(new UIText
        {
            Class = "dt-sheet-editor-title",
            Id = "dt-sheet-editor-title",
            Children = [TreeView.Clip(sheet.DisplayName, 100) + (sheet.Editable ? "" : "  (read-only)")],
        });
        content.Add(new TextArea
        {
            Id = "dt-sheet-editor",
            Class = "dt-sheet-editor",
            Value = _m.SheetDraft,
            ReadOnly = !sheet.Editable,
            OnInput = e => _m.SetSheetDraft(e.Value),
        });
        var actions = new NodeList
        {
            new Button
            {
                Id = "dt-sheet-apply",
                Class = "dt-sheet-apply",
                Disabled = _m.SheetApplying || !sheet.Editable,
                OnClick = _ => _m.ApplyStyleSheet(),
                Children = [_m.SheetApplying ? "Applying…" : "Apply"],
            },
        };
        if (_m.SheetTextLoading) actions.Add(new UIText { Class = "dt-sheet-note", Id = "dt-sheet-text-loading", Children = ["Loading text…"] });
        else if (_m.SheetDirty) actions.Add(new UIText { Class = "dt-sheet-dirty", Id = "dt-sheet-dirty", Children = ["Unsaved changes"] });
        else if (_m.SheetExternalChange) actions.Add(new UIText { Class = "dt-sheet-note", Id = "dt-sheet-external", Children = ["Changed on the page; Apply keeps your text."] });
        content.Add(new Div { Class = "dt-sheet-actions", Children = actions });

        if (_m.SheetTextError is { } error)
            content.Add(new UIText { Class = "dt-error", Id = "dt-sheet-text-error", Children = [error] });
        if (_m.SheetDiagnostics is { } diagnostics)
        {
            var rows = new NodeList();
            if (diagnostics.Count == 0)
                rows.Add(new UIText { Class = "dt-sheet-note", Id = "dt-sheet-no-diagnostics", Children = ["Applied, no diagnostics."] });
            else
                foreach (var d in diagnostics) rows.Add(DiagnosticRow(d));
            content.Add(new Div { Class = "dt-sheet-diagnostics", Id = "dt-sheet-diagnostics", Children = rows });
        }
        return new Div { Class = "dt-sheet-editor-pane", Id = "dt-sheet-editor-pane", Children = content };
    }

    static Node DiagnosticRow(StyleSheetDiagnostic d)
    {
        var parts = new NodeList
        {
            new UIText { Class = "dt-sheet-diag-severity", Children = [d.Severity] },
        };
        if (d.Code is { Length: > 0 } code)
            parts.Add(new UIText { Class = "dt-sheet-diag-code", Children = [code] });
        if (d.Line > 0)
            parts.Add(new UIText
            {
                Class = "dt-sheet-diag-pos",
                Children = [d.Line.ToString(CultureInfo.InvariantCulture) + ":" + d.Column.ToString(CultureInfo.InvariantCulture)],
            });
        parts.Add(new UIText { Class = "dt-sheet-diag-message", Children = [TreeView.Clip(d.Message, 200)] });
        return new Div
        {
            Key = d.Code ?? d.Message,
            Class = "dt-sheet-diag " + d.Severity,
            Children = parts,
        };
    }
}

/// <summary>
/// 组件页：把镜像里带 <c>ComponentName</c> 的元素折叠成组件实例树（最近的组件祖先为父实例），
/// 顶部显示实例总数（超过上限时标注截断）；点击一项在元素树里选中它的代表节点。
/// </summary>
internal sealed class ComponentsView : Component
{
    readonly InspectorModel _m;
    readonly PanelRefs _refs;

    public ComponentsView(InspectorModel m, PanelRefs refs)
    {
        _m = m;
        _refs = refs;
    }

    protected override Node Build()
    {
        _ = _m.TreeRevision.Value;
        _ = _m.ComponentsRevision.Value;
        var content = new NodeList();
        int count = _m.ComponentCount;
        string summary = count + (count == 1 ? " component instance" : " component instances") + (_m.ComponentsTruncated ? " (truncated)" : "");
        content.Add(new UIText { Class = "dt-section-title", Id = "dt-components-count", Children = [summary] });
        if (_m.SelectedComponentNodeId != 0)
        {
            var node = _m.Tree.Get(_m.SelectedComponentNodeId);
            string label = node is null ? "node " + _m.SelectedComponentNodeId.ToString(CultureInfo.InvariantCulture) : "<" + (node.Tag ?? "?") + (node.ElementId is { } eid ? "#" + eid : "") + ">";
            content.Add(new UIText
            {
                Class = "dt-components-detail",
                Id = "dt-components-detail",
                Children = [(_m.SelectedComponentName ?? "?") + "  ·  node " + _m.SelectedComponentNodeId.ToString(CultureInfo.InvariantCulture) + "  ·  " + label],
            });
            var details = _m.SelectedComponentDetails;
            var source = details?.Source ?? node?.Source;
            if (source is { } src)
            {
                string formattedSrc = FormatSource(src);
                content.Add(new Button
                {
                    Class = "dt-source-btn dt-component-source",
                    Id = "dt-component-source",
                    OnClick = _ => _m.CopySourceLocation(formattedSrc),
                    Children = [_m.LastCopiedSource == formattedSrc ? "Copied: " + formattedSrc : "Source: " + formattedSrc],
                });
            }
            if (details is not null && details.Props.Count > 0)
            {
                content.Add(new UIText { Class = "dt-section-title", Children = ["Props"] });
                content.Add(ValueList("dt-component-props", details.Props));
            }
            if (details is not null && details.State.Count > 0)
            {
                content.Add(new UIText { Class = "dt-section-title", Children = ["State"] });
                content.Add(ValueList("dt-component-state", details.State));
            }
        }
        else
        {
            content.Add(new UIText { Class = "dt-note", Children = ["Select a component instance to reveal it in the element tree."] });
        }
        var roots = _m.Components;
        if (roots.Count == 0)
        {
            content.Add(new UIText { Class = "dt-note", Id = "dt-components-empty", Children = ["No component instances."] });
        }
        else
        {
            var rows = new NodeList();
            // 实例树已展开为列表（迭代，避免很深的组件嵌套耗尽栈）
            var stack = new Stack<ComponentInstance>();
            for (int i = roots.Count - 1; i >= 0; i--) stack.Push(roots[i]);
            while (stack.Count > 0)
            {
                var instance = stack.Pop();
                rows.Add(Row(instance));
                for (int i = instance.Children.Count - 1; i >= 0; i--) stack.Push(instance.Children[i]);
            }
            content.Add(new Div { Class = "dt-component-list", Id = "dt-component-list", Children = rows });
        }
        return new Div
        {
            Class = "dt-scroll-content",
            Style = "top:" + TreeView.Px(-_m.SideScrollTop),
            Children = content,
        };
    }

    Node Row(ComponentInstance instance)
    {
        var node = instance.Node;
        string label = "<" + (node.Tag ?? "?") + (node.ElementId is { } eid ? "#" + eid : "") + ">";
        var row = new Button
        {
            Key = node.Id,
            Id = "dt-component-" + node.Id.ToString(CultureInfo.InvariantCulture),
            Class = instance.Node.Id == _m.SelectedComponentNodeId ? "dt-component-row on" : "dt-component-row",
            Style = "padding-left:" + (6 + Math.Min(instance.Depth, 40) * 12).ToString(CultureInfo.InvariantCulture) + "px",
            OnClick = _ => _m.SelectComponent(instance),
            Children =
            [
                new Span { Class = "dt-component-name", Children = [TreeView.Clip(instance.Name, 80)] },
                new Span { Class = "dt-component-node", Children = ["  " + TreeView.Clip(label, 80)] },
            ],
        };
        row.Attributes["data-component-node"] = node.Id.ToString(CultureInfo.InvariantCulture);
        return row;
    }

    static Node ValueList(string id, IReadOnlyList<ComponentValueEntry> values)
    {
        var list = new NodeList();
        foreach (var v in values)
        {
            list.Add(new Div
            {
                Class = "dt-component-kv",
                Children =
                [
                    new Span { Class = "dt-prop", Children = [v.Name] },
                    new Span { Class = "dt-punct", Children = [": "] },
                    new Span { Class = "dt-val", Children = [TreeView.Clip(v.Preview, 120)] },
                    new Span { Class = "dt-component-type", Children = [" (" + v.Type + ")"] },
                ],
            });
        }
        return new Div { Class = "dt-component-values", Id = id, Children = list };
    }

    static string FormatSource(AwAUI.Diagnostics.Inspection.SourceLocation src)
    {
        if (src.Line <= 0) return src.File;
        return src.Column > 0
            ? src.File + ":" + src.Line.ToString(CultureInfo.InvariantCulture) + ":" + src.Column.ToString(CultureInfo.InvariantCulture)
            : src.File + ":" + src.Line.ToString(CultureInfo.InvariantCulture);
    }
}

/// <summary>盒模型图：margin / border / padding / content 四层，各边数值取自 <c>Layout.getBoxModel</c>。</summary>
internal sealed class BoxModelView : Component
{
    readonly InspectorModel _m;
    readonly PanelRefs _refs;

    public BoxModelView(InspectorModel m, PanelRefs refs)
    {
        _m = m;
        _refs = refs;
    }

    protected override Node Build()
    {
        _ = _m.StylesRevision.Value;
        Node body;
        if (_m.Box is { } b)
        {
            var content = new Div
            {
                Class = "dt-box-content",
                Id = "dt-box-content",
                Children = [new UIText { Children = [BoxSnapshot.Format(b.ContentWidth) + " × " + BoxSnapshot.Format(b.ContentHeight)] }],
            };
            var padding = Layer("padding", "dt-box-padding", b.Padding, content);
            var border = Layer("border", "dt-box-border", b.Border, padding);
            body = Layer("margin", "dt-box-margin", b.Margin, border);
            // 文字行中的行内元素：逐行片段与行内方向的起止间距（四层是片段之并）
            if (b.Fragments is { } frags) body = new Div { Class = "dt-box-inline-wrap", Children = [body, InlineFragments(b, frags)] };
        }
        else
        {
            body = new UIText { Class = "dt-note", Children = [_m.Selected is null ? "Box model" : "No layout box for this node."] };
        }
        string dimText = _m.Box is { } bx
            ? BoxSnapshot.Format(bx.ContentWidth) + " × " + BoxSnapshot.Format(bx.ContentHeight)
            : "";
        var header = new Div
        {
            Class = "dt-boxheader",
            Id = "dt-box-toggle",
            OnClick = _ => _m.ToggleBoxModel(),
            Children =
            [
                new UIText { Children = [_m.BoxModelExpanded ? "▾  Box Model" : "▸  Box Model"] },
                dimText.Length > 0 ? new UIText { Class = "dt-boxheader-dim", Children = [dimText] } : null,
            ],
        };
        if (!_m.BoxModelExpanded)
            return header;
        return new Div
        {
            Style = "flex-shrink:0;display:flex;flex-direction:column",
            Children =
            [
                header,
                new Div { Class = "dt-boxpane", Ref = _refs.BoxPane, Children = [body] },
            ],
        };
    }

    static Node InlineFragments(BoxSnapshot b, List<BoxSnapshot.InlineFragment> frags)
    {
        var rows = new NodeList
        {
            new UIText { Class = "dt-box-inline-title", Children = ["inline · " + frags.Count.ToString(CultureInfo.InvariantCulture) + (frags.Count == 1 ? " fragment" : " fragments")] },
            new UIText { Class = "dt-box-inline-row", Children = ["start " + BoxSnapshot.Format(b.InlineStart) + " · end " + BoxSnapshot.Format(b.InlineEnd)] },
        };
        for (int i = 0; i < frags.Count; i++)
        {
            var f = frags[i];
            string marks = f.IsStart && f.IsEnd ? "  [start, end]" : f.IsStart ? "  [start" : f.IsEnd ? "  end]" : "";
            rows.Add(new UIText
            {
                Class = "dt-box-inline-row",
                Children = ["#" + (i + 1).ToString(CultureInfo.InvariantCulture) + "  " + BoxSnapshot.Format(f.Width) + " × " + BoxSnapshot.Format(f.Height) + marks],
            });
        }
        return new Div { Class = "dt-box-inline", Id = "dt-box-inline", Children = rows };
    }

    static Node Layer(string label, string cls, BoxSnapshot.Thickness t, Node inner) =>
        new Div
        {
            Class = "dt-box " + cls,
            Children =
            [
                new UIText { Class = "dt-box-label", Children = [label] },
                new Div { Class = "dt-box-row", Children = [new UIText { Children = [BoxSnapshot.Format(t.Top)] }] },
                new Div
                {
                    Class = "dt-box-mid",
                    Children =
                    [
                        new UIText { Class = "dt-box-side", Children = [BoxSnapshot.Format(t.Left)] },
                        inner,
                        new UIText { Class = "dt-box-side", Children = [BoxSnapshot.Format(t.Right)] },
                    ],
                },
                new Div { Class = "dt-box-row", Children = [new UIText { Children = [BoxSnapshot.Format(t.Bottom)] }] },
            ],
        };
}

/// <summary>状态栏：选中元素的祖先路径与镜像中的节点数。</summary>
internal sealed class StatusBar : Component
{
    readonly InspectorModel _m;

    public StatusBar(InspectorModel m) => _m = m;

    protected override Node Build()
    {
        _ = _m.TreeRevision.Value;
        _ = _m.ChromeRevision.Value;
        if (_m.ActivePanel != PanelTab.Elements)
        {
            string hint = _m.ActivePanel switch
            {
                PanelTab.Performance => "Select a bar to pin its phases. Pinning does not change live sampling.",
                PanelTab.Memory => "Compare the same app state before and after an action. Growth alone does not prove a leak.",
                PanelTab.Network => "Network capture is scoped to this panel. Select a request to inspect it.",
                _ => "Filter messages to narrow down the issue.",
            };
            return new Div { Class = "dt-status", Children = [new UIText { Id = "dt-panel-hint", Children = [hint] }] };
        }
        var crumbs = new List<DomNode>();
        for (var n = _m.Selected; n is not null && crumbs.Count < 8; n = n.Parent) crumbs.Add(n);
        crumbs.Reverse();
        var crumbNodes = new NodeList();
        for (int i = 0; i < crumbs.Count; i++)
        {
            var ancestor = crumbs[i];
            if (i > 0) crumbNodes.Add(new UIText { Class = "dt-crumb-sep", Children = ["›"] });
            bool current = i == crumbs.Count - 1;
            var btn = new Button
            {
                Key = ancestor.Id,
                Id = "dt-crumb-" + ancestor.Id.ToString(CultureInfo.InvariantCulture),
                Class = current ? "dt-crumb-btn on" : "dt-crumb-btn",
                OnClick = _ => _m.Select(ancestor),
                OnPointerEnter = _ => _m.Hover(ancestor.Id),
                OnPointerLeave = _ => _m.Hover(0),
                Children = [TreeView.Clip(_m.Describe(ancestor.Id), 32)],
            };
            crumbNodes.Add(btn);
        }
        string count = _m.Tree.Count.ToString(CultureInfo.InvariantCulture) + " nodes" + (_m.Tree.Truncated ? " (truncated)" : "");
        return new Div
        {
            Class = "dt-status",
            Children =
            [
                new Div { Class = "dt-crumb-bar", Id = "dt-crumbs", Children = crumbNodes },
                new UIText { Id = "dt-count", Children = ["Tree: " + count] },
            ],
        };
    }
}

/// <summary>
/// 性能监控面板：实时 FPS、CPU%、平均 / P95 / 最大帧耗时、掉帧计数、最近帧时间柱状图、阶段耗时拆解与录制控制。
/// </summary>
internal sealed class PerformanceView : Component
{
    const double FrameBudgetMs = 16.67;
    const int MaxChartBars = 60;

    readonly InspectorModel _m;
    readonly PanelRefs _refs;

    public PerformanceView(InspectorModel m, PanelRefs refs)
    {
        _m = m;
        _refs = refs;
    }

    protected override Node Build()
    {
        _ = _m.PerfRevision.Value;
        var content = new NodeList();
        if (_m.PerfError is { } err)
            content.Add(new UIText { Class = "dt-error", Id = "dt-perf-error", Children = [err] });

        if (!_m.ReviewingRecording) content.Add(KpiGrid());

        if (_m.LastRecording is { } rec)
        {
            string cadence = _m.RecordedFrames.Count >= 2 &&
                _m.RecordedFrames[^1].Timestamp - _m.RecordedFrames[0].Timestamp < 250
                ? "Short sample" : "FPS " + DevToolsFormat.Fps(rec.Fps);
            string summary = (_m.RecordingTruncated ? "Recording (truncated): " : "Last recording: ") + rec.FrameCount.ToString(CultureInfo.InvariantCulture) + " frames  ·  "
                + cadence + "  ·  Avg " + DevToolsFormat.Ms(rec.AvgFrameMs)
                + "  ·  P95 " + DevToolsFormat.Ms(rec.P95FrameMs)
                + "  ·  Max " + DevToolsFormat.Ms(rec.MaxFrameMs)
                + "  ·  Dropped " + rec.DroppedFrames.ToString(CultureInfo.InvariantCulture);
            content.Add(new Div
            {
                Class = "dt-banner info",
                Id = "dt-perf-recording-summary",
                Children = [new UIText { Children = [summary] }],
            });
        }

        if (_m.ReviewingRecording) content.Add(RecordingNavigation());
        content.Add(FrameChartSection());
        if (_m.RecordedScreenshots.Count > 0) content.Add(FilmstripSection());
        if (_m.DisplayFrame is { } selected && (_m.PinnedFrame != null || _m.LinkEvents))
            content.Add(new RelatedTimeline(_m, selected) { Key = selected.FrameId });
        content.Add(PhaseBreakdownSection());

        var children = new NodeList
        {
            SubBar(),
            SlowMotionBar(),
            new Div
            {
                Class = "dt-scroll",
                Ref = _refs.SideViewport,
                OnWheel = e =>
                {
                    _m.ScrollSideBy(e.DeltaY);
                    e.PreventDefault();
                },
                Children =
                [
                    new Div
                    {
                        Class = "dt-scroll-content dt-pane-body",
                        Style = "top:" + TreeView.Px(-_m.SideScrollTop),
                        Children = content,
                    },
                ],
            },
        };
        if (_m.FilmstripLightboxOpen && _m.SelectedScreenshot is not null)
            children.Add(FilmstripLightbox());

        return new Div
        {
            Class = "dt-full-pane",
            Id = "dt-perf-view",
            Children = children,
        };
    }

    Node SubBar()
    {
        var items = new NodeList
        {
            new Button
            {
                Id = "dt-perf-record",
                Class = _m.PerfRecording ? "dt-btn danger" : "dt-btn primary",
                OnClick = _ => _m.TogglePerfRecording(),
                Children = [_m.PerfRecording ? "Stop Recording" : "Start Recording"],
            },
            new Button
            {
                Id = "dt-perf-screenshots",
                Class = _m.CaptureScreenshots ? "dt-btn on" : "dt-btn",
                Disabled = _m.PerfRecording,
                OnClick = _ => _m.ToggleCaptureScreenshots(),
                Children = [_m.CaptureScreenshots ? "Screenshots: On" : "Screenshots: Off"],
            },
            new Button
            {
                Id = "dt-perf-review",
                Class = _m.ReviewingRecording ? "dt-btn on" : "dt-btn",
                Disabled = _m.PerfRecording,
                OnClick = _ => _m.LoadRecording(),
                Children = ["Last recording"],
            },
            new Button
            {
                Id = "dt-perf-live",
                Class = _m.PerfLiveWanted ? "dt-btn on" : "dt-btn",
                OnClick = _ => _m.TogglePerfRealtime(),
                Children = [_m.PerfLiveWanted ? "Live: On" : "Live: Off"],
            },
            new Button
            {
                Id = "dt-link-events", Class = _m.LinkEvents ? "dt-btn on" : "dt-btn",
                OnClick = _ => _m.ToggleEventLinks(), Children = [_m.LinkEvents ? "Events: On" : "Link events"],
            },
            new Button
            {
                Id = "dt-perf-refresh",
                Class = "dt-btn",
                OnClick = _ => _m.RefreshPerf(),
                Children = ["Refresh"],
            },
            new Button
            {
                Id = "dt-perf-clear",
                Class = "dt-btn",
                OnClick = _ => _m.ClearPerfHistory(),
                Children = ["Clear"],
            },
            new Div { Class = "dt-spacer" },
        };
        if (_m.PerfRecording)
            items.Add(new UIText { Class = "dt-pill danger", Id = "dt-perf-rec-badge", Children = ["● Recording"] });
        else
            items.Add(new UIText
            {
                Class = "dt-subbar-meta",
                Children = [_m.PerfTotalFrames.ToString(CultureInfo.InvariantCulture) + " frames observed"],
            });
        return new Div { Class = "dt-subbar dt-perf-bar", Children = items };
    }

    Node SlowMotionBar()
    {
        var p = _m.FramePacing;
        Button Preset(string id, string label, double? fps, double scale)
        {
            bool active = p.TargetFps == fps && Math.Abs(p.TimeScale - scale) < 1e-6;
            return new Button
            {
                Id = "dt-slowmo-" + id,
                Disabled = !p.Supported,
                Class = active && !p.Paused ? "dt-btn on" : "dt-btn",
                OnClick = _ => _m.SetSlowMotionPreset(fps, scale, paused: false),
                Children = [label],
            };
        }

        var items = new NodeList
        {
            new UIText { Class = "dt-slowmo-label", Children = ["Slow-Mo"] },
            Preset("1x", "1x", null, 1.0),
            Preset("05x", "0.5x", 30.0, 0.5),
            Preset("025x", "0.25x", 15.0, 0.25),
            Preset("01x", "0.1x", 6.0, 0.1),
            Preset("1fps", "1 FPS", 1.0, 1.0 / 60.0),
            new Div { Class = "dt-sep" },
            new Button
            {
                Id = "dt-slowmo-pause",
                Disabled = !p.Supported,
                Class = p.Paused ? "dt-btn danger" : "dt-btn",
                OnClick = _ => _m.ToggleFramePause(),
                Children = [p.Paused ? "Resume" : "Pause"],
            },
            new Button
            {
                Id = "dt-slowmo-step",
                Disabled = !p.Supported || !p.Paused,
                Class = "dt-btn",
                OnClick = _ => _m.StepOneFrame(),
                Children = ["Step +1"],
            },
            new Div { Class = "dt-spacer" },
        };

        if (p.IsActive)
        {
            string badge = p.Paused
                ? "Paused"
                : p.TargetFps is { } fps
                    ? string.Format(CultureInfo.InvariantCulture, "{0:0.#} FPS · {1:0.###}x", fps, p.TimeScale)
                    : string.Format(CultureInfo.InvariantCulture, "{0:0.##}x", p.TimeScale);
            items.Add(new UIText
            {
                Class = p.Paused ? "dt-pill danger" : "dt-pill warn",
                Id = "dt-slowmo-badge",
                Children = [badge],
            });
        }
        return new Div { Class = "dt-subbar dt-slowmo-bar", Id = "dt-perf-slowmo", Children = items };
    }

    Node FilmstripSection()
    {
        var shots = _m.RecordedScreenshots;
        var selected = _m.SelectedScreenshot;
        int selIdx = _m.SelectedScreenshotIndex;
        long baseTs = shots.Count > 0 ? shots[0].Timestamp : 0;

        var header = new Div
        {
            Class = "dt-subbar dt-perf-bar",
            Children =
            [
                new UIText
                {
                    Class = "dt-section-title dt-filmstrip-title",
                    Children = ["Frame Filmstrip  ·  " + shots.Count.ToString(CultureInfo.InvariantCulture) + " screenshots"],
                },
                new Div { Class = "dt-spacer" },
                new Button
                {
                    Id = "dt-filmstrip-prev",
                    Class = "dt-btn",
                    Disabled = selIdx <= 0,
                    OnClick = _ => _m.StepScreenshot(-1),
                    Children = ["Prev"],
                },
                new Button
                {
                    Id = "dt-filmstrip-next",
                    Class = "dt-btn",
                    Disabled = selIdx < 0 || selIdx >= shots.Count - 1,
                    OnClick = _ => _m.StepScreenshot(1),
                    Children = ["Next"],
                },
                new Button
                {
                    Id = "dt-filmstrip-play",
                    Class = _m.FilmstripPlaying ? "dt-btn danger" : "dt-btn on",
                    Disabled = shots.Count < 2,
                    OnClick = _ => _m.ToggleFilmstripReplay(),
                    Children = [_m.FilmstripPlaying ? "Stop" : "Replay"],
                },
                new Button
                {
                    Id = "dt-filmstrip-rate",
                    Class = "dt-btn",
                    OnClick = _ => _m.CycleFilmstripReplayFps(),
                    Children = [_m.FilmstripReplayFps.ToString(CultureInfo.InvariantCulture) + " FPS"],
                },
                new Button
                {
                    Id = "dt-filmstrip-zoom",
                    Class = "dt-btn",
                    Disabled = selected is null,
                    OnClick = _ => _m.OpenFilmstripLightbox(),
                    Children = ["Zoom"],
                },
            ],
        };

        var body = new NodeList { header };

        var strip = new NodeList();
        for (int i = 0; i < shots.Count; i++)
        {
            int idx = i;
            var shot = shots[i];
            long offsetMs = Math.Max(0, shot.Timestamp - baseTs);
            bool isSel = idx == selIdx;
            strip.Add(new Div
            {
                Key = "shot-" + shot.Id.ToString(CultureInfo.InvariantCulture),
                Id = "dt-filmstrip-item-" + shot.Id.ToString(CultureInfo.InvariantCulture),
                Class = isSel ? "dt-filmstrip-card selected" : "dt-filmstrip-card",
                OnClick = _ => _m.SelectScreenshot(idx),
                Children =
                [
                    shot.Image is { } thumbImg
                        ? new AwAUI.UI.Image
                        {
                            Class = "dt-filmstrip-thumb",
                            Source = thumbImg,
                            Alt = "Frame #" + shot.FrameId.ToString(CultureInfo.InvariantCulture),
                        }
                        : new Div
                        {
                            Class = "dt-filmstrip-thumb dt-filmstrip-thumb-empty",
                            Children = [new UIText { Children = ["#" + shot.FrameId.ToString(CultureInfo.InvariantCulture)] }],
                        },
                    new UIText
                    {
                        Class = "dt-filmstrip-meta",
                        Children = ["#" + shot.FrameId.ToString(CultureInfo.InvariantCulture) + " · +" + offsetMs.ToString(CultureInfo.InvariantCulture) + "ms"],
                    },
                ],
            });
        }
        body.Add(new Div
        {
            Class = "dt-filmstrip-strip",
            Id = "dt-filmstrip-strip",
            // 卡片宽 128px + 间隔 8px。滚动时预取可见区域，不必先逐个点选占位符。
            OnScroll = e => _m.PrefetchScreenshotsAround((int)(e.Offset.X / 136)),
            Children = strip,
        });

        if (selected is not null)
        {
            long relMs = Math.Max(0, selected.Timestamp - baseTs);
            string meta = string.Format(
                CultureInfo.InvariantCulture,
                "#{0}  ·  +{1} ms  ·  {2}×{3}  ·  ({4}/{5})  ·  Click image to zoom",
                selected.FrameId,
                relMs,
                selected.Width,
                selected.Height,
                selIdx + 1,
                shots.Count);
            body.Add(new Div
            {
                Class = "dt-filmstrip-preview",
                Id = "dt-filmstrip-preview",
                Children =
                [
                    selected.Image is { } previewImg
                        ? new AwAUI.UI.Image
                        {
                            Id = "dt-filmstrip-preview-img",
                            Class = "dt-filmstrip-img",
                            Source = previewImg,
                            Alt = "Frame #" + selected.FrameId.ToString(CultureInfo.InvariantCulture),
                            OnClick = _ => _m.OpenFilmstripLightbox(),
                        }
                        : new Div
                        {
                            Class = "dt-filmstrip-placeholder",
                            Children = [new UIText { Children = ["Loading frame screenshot…"] }],
                        },
                    new UIText { Class = "dt-filmstrip-caption", Id = "dt-filmstrip-caption", Children = [meta] },
                ],
            });
        }

        return new Div { Class = "dt-section", Id = "dt-perf-filmstrip", Children = body };
    }

    Node FilmstripLightbox()
    {
        var shots = _m.RecordedScreenshots;
        var selected = _m.SelectedScreenshot!;
        int selIdx = _m.SelectedScreenshotIndex;
        long baseTs = shots.Count > 0 ? shots[0].Timestamp : 0;
        long relMs = Math.Max(0, selected.Timestamp - baseTs);
        bool actual = _m.FilmstripActualSize;

        string meta = string.Format(
            CultureInfo.InvariantCulture,
            "Frame #{0}  ·  +{1} ms  ·  {2}×{3}  ·  ({4}/{5})",
            selected.FrameId,
            relMs,
            selected.Width,
            selected.Height,
            selIdx + 1,
            shots.Count);

        var bar = new Div
        {
            Class = "dt-lightbox-bar",
            OnClick = e => e.StopPropagation(),
            Children =
            [
                new UIText { Class = "dt-lightbox-meta", Id = "dt-lightbox-caption", Children = [meta] },
                new Div { Class = "dt-spacer" },
                new Button
                {
                    Id = "dt-lightbox-prev",
                    Class = "dt-btn",
                    Disabled = selIdx <= 0,
                    OnClick = _ => _m.StepScreenshot(-1),
                    Children = ["Prev"],
                },
                new Button
                {
                    Id = "dt-lightbox-next",
                    Class = "dt-btn",
                    Disabled = selIdx < 0 || selIdx >= shots.Count - 1,
                    OnClick = _ => _m.StepScreenshot(1),
                    Children = ["Next"],
                },
                new Button
                {
                    Id = "dt-lightbox-play",
                    Class = _m.FilmstripPlaying ? "dt-btn danger" : "dt-btn on",
                    Disabled = shots.Count < 2,
                    OnClick = _ => _m.ToggleFilmstripReplay(),
                    Children = [_m.FilmstripPlaying ? "Stop" : "Replay"],
                },
                new Button
                {
                    Id = "dt-lightbox-scale",
                    Class = actual ? "dt-btn on" : "dt-btn",
                    OnClick = _ => _m.ToggleFilmstripActualSize(),
                    Children = [actual ? "Fit" : "100%"],
                },
                new Button
                {
                    Id = "dt-lightbox-close",
                    Class = "dt-btn danger",
                    OnClick = _ => _m.CloseFilmstripLightbox(),
                    Children = ["Close"],
                },
            ],
        };

        Node content = selected.Image is { } img
            ? new AwAUI.UI.Image
            {
                Id = "dt-lightbox-img",
                Class = actual ? "dt-lightbox-img actual" : "dt-lightbox-img",
                Style = actual && selected.Width > 0 && selected.Height > 0
                    ? string.Create(CultureInfo.InvariantCulture, $"width:{selected.Width}px;height:{selected.Height}px")
                    : null,
                Source = img,
                Alt = "Frame #" + selected.FrameId.ToString(CultureInfo.InvariantCulture),
                OnClick = e =>
                {
                    e.StopPropagation();
                    _m.ToggleFilmstripActualSize();
                },
            }
            : new Div
            {
                Class = "dt-filmstrip-placeholder",
                OnClick = e => e.StopPropagation(),
                Children = [new UIText { Children = ["Loading frame screenshot…"] }],
            };

        return new Div
        {
            Id = "dt-filmstrip-lightbox",
            Class = "dt-lightbox",
            OnClick = _ => _m.CloseFilmstripLightbox(),
            Children =
            [
                bar,
                new Div
                {
                    Id = "dt-lightbox-stage",
                    Class = actual ? "dt-lightbox-stage actual" : "dt-lightbox-stage",
                    Children = [content],
                },
            ],
        };
    }

    Node KpiGrid()
    {
        // An on-demand UI can render infrequently without missing a single presentation.
        string cpuTone = _m.PerfCpuUsagePercent is not { } cpu ? "" : cpu >= 80 ? " bad" : cpu >= 50 ? " warn" : "";
        string frameTone = _m.PerfP95FrameMs is not { } p95 ? "" : p95 <= FrameBudgetMs ? "" : p95 <= 33.33 ? " warn" : " bad";
        int count = _m.PerfHistory.Count;
        string dropTone = _m.PerfWindowDroppedFrames > 0 ? " bad" : "";
        string frameSub = "Avg " + DevToolsFormat.Ms(_m.PerfAvgFrameMs) + "  ·  Max " + DevToolsFormat.Ms(_m.PerfMaxFrameMs);
        string dropSub = "Last " + count.ToString(CultureInfo.InvariantCulture) + " frames  ·  Total " + _m.PerfDroppedFrames.ToString(CultureInfo.InvariantCulture);
        return new Div
        {
            Class = "dt-kpi-grid",
            Children =
            [
                KpiCard("dt-perf-fps", "Observed FPS", DevToolsFormat.Fps(_m.PerfFps), "May fall when idle", ""),
                KpiCard("dt-perf-cpu", "CPU Usage", DevToolsFormat.Percent(_m.PerfCpuUsagePercent),
                    _m.PerfProcessorCount.ToString(CultureInfo.InvariantCulture) + " logical cores", cpuTone),
                KpiCard("dt-perf-frametime", "P95 · Last " + count.ToString(CultureInfo.InvariantCulture) + " frames", DevToolsFormat.Ms(_m.PerfP95FrameMs), frameSub, frameTone),
                KpiCard("dt-perf-dropped", "Dropped Frames", count == 0 ? "—" : _m.PerfWindowDroppedFrames.ToString(CultureInfo.InvariantCulture), dropSub, dropTone),
            ],
        };
    }

    Node RecordingNavigation()
    {
        int start = _m.ReviewStart;
        int count = _m.RecordedFrames.Count;
        int end = Math.Min(start + InspectorModel.ReviewPageSize, count);
        return new Div
        {
            Class = "dt-subbar", Id = "dt-review-nav",
            Children =
            [
                new UIText { Children = ["Recording: " + (start + 1) + " - " + end + " of " + count] },
                new Button { Class = "dt-btn", Id = "dt-review-prev", Disabled = start == 0,
                    OnClick = _ => _m.ReviewFrame(start - InspectorModel.ReviewPageSize), Children = ["Previous"] },
                new Button { Class = "dt-btn", Id = "dt-review-next", Disabled = end == count,
                    OnClick = _ => _m.ReviewFrame(end), Children = ["Next"] },
                new Button { Class = "dt-btn", Id = "dt-review-peak", OnClick = _ => _m.ReviewSlowest(), Children = ["Recording peak"] },
                new Div { Class = "dt-spacer" },
                new UIText { Class = "dt-subbar-meta", Children = ["Reviewing saved frames"] },
            ],
        };
    }

    Node FrameChartSection()
    {
        var history = _m.ChartFrames;
        int start = Math.Max(0, history.Count - MaxChartBars);
        int shown = history.Count - start;

        var body = new NodeList
        {
            new UIText
            {
                Class = "dt-section-title",
                Children = [(_m.ReviewingRecording ? "Recorded frame times  ·  " : "Frame times  ·  Last ") + shown.ToString(CultureInfo.InvariantCulture) + " samples  ·  16.7 ms budget"],
            },
        };

        if (shown == 0)
        {
            body.Add(new UIText { Class = "dt-note", Id = "dt-perf-empty", Children = ["No frames captured yet. Interact with the app or click Start Recording."] });
            return new Div { Class = "dt-section", Id = "dt-perf-chart", Children = body };
        }

        var slowest = history[start];
        int overBudget = 0;
        for (int i = start; i < history.Count; i++)
        {
            if (history[i].TotalMs >= slowest.TotalMs) slowest = history[i];
            if (history[i].TotalMs > FrameBudgetMs) overBudget++;
        }
        double maxMs = slowest.TotalMs;
        double ceiling = Math.Max(33.34, maxMs * 1.1);
        const float chartHeight = 96f;
        float budgetBottom = (float)Math.Clamp(FrameBudgetMs / ceiling * chartHeight, 2, chartHeight - 2);

        var bars = new NodeList();
        for (int i = start; i < history.Count; i++)
        {
            var f = history[i];
            float h = (float)Math.Clamp(f.TotalMs / ceiling * chartHeight, 2, chartHeight);
            string cls = f.Dropped || f.TotalMs > 33.33 ? "dt-bar bad" : f.TotalMs > FrameBudgetMs ? "dt-bar warn" : "dt-bar ok";
            bars.Add(new Div
            {
                Key = f.FrameId.ToString(CultureInfo.InvariantCulture) + ":" + i.ToString(CultureInfo.InvariantCulture),
                Id = "dt-sample-" + f.FrameId.ToString(CultureInfo.InvariantCulture),
                Class = _m.PinnedFrame?.FrameId == f.FrameId ? "dt-sample selected" : "dt-sample",
                OnClick = _ => _m.PinFrame(f),
                Children = [new Div { Class = cls, Style = "height:" + TreeView.Px(h) }],
            });
        }

        body.Add(new Div
        {
            Class = "dt-subbar",
            Children =
            [
                new Button
                {
                    Id = "dt-perf-slowest", Class = "dt-btn", OnClick = _ => _m.PinFrame(slowest),
                    Children = [(_m.ReviewingRecording ? "Page peak · " : "Pin slowest · ") + DevToolsFormat.Ms(maxMs)],
                },
                new Button
                {
                    Id = "dt-perf-follow", Class = "dt-btn", Disabled = _m.PinnedFrame is null,
                    OnClick = _ => _m.FollowLatest(), Children = [_m.ReviewingRecording ? "Back to live" : "Follow latest"],
                },
                new Div { Class = "dt-spacer" },
                new UIText { Id = "dt-perf-over", Children = [overBudget.ToString(CultureInfo.InvariantCulture) + " over budget"] },
            ],
        });
        body.Add(new Div
        {
            Class = "dt-chart-wrap",
            Children =
            [
                new Div
                {
                    Class = "dt-chart-budget",
                    Style = "bottom:" + TreeView.Px(budgetBottom),
                },
                new Div { Class = "dt-chart-bars", Children = bars },
            ],
        });
        body.Add(new Div
        {
            Class = "dt-legend",
            Children =
            [
                LegendItem("ok", "Within budget"),
                LegendItem("warn", "Over budget"),
                LegendItem("bad", "> 33.3 ms / Dropped"),
                new Div { Class = "dt-spacer" },
                new UIText { Class = "dt-legend-scale", Children = ["0 – " + ceiling.ToString("0.0", CultureInfo.InvariantCulture) + " ms"] },
            ],
        });
        return new Div { Class = "dt-section", Id = "dt-perf-chart", Children = body };
    }

    Node PhaseBreakdownSection()
    {
        var last = _m.DisplayFrame;
        var body = new NodeList
        {
            new UIText
            {
                Class = "dt-section-title",
                Children =
                [
                    last is null
                        ? "Latest Frame Phase Breakdown"
                        : (_m.PinnedFrame is null ? "Latest frame #" : "Pinned frame #") + last.FrameId.ToString(CultureInfo.InvariantCulture)
                            + "  ·  Total " + DevToolsFormat.Ms(last.TotalMs)
                        + (last.TotalMs > FrameBudgetMs ? "  ·  Over budget" : "  ·  Within budget")
                        + (last.Dropped ? "  ·  Dropped" : ""),
                ],
            },
        };

        if (last is null)
        {
            body.Add(new UIText { Class = "dt-note", Children = ["Waiting for frame sample…"] });
            return new Div { Class = "dt-section", Id = "dt-perf-phases", Children = body };
        }

        double denom = Math.Max(0.1, last.TotalMs);
        var rows = new NodeList
        {
            PhaseRow("Build", last.BuildMs, denom, "#0969da"),
            PhaseRow("Style", last.StyleMs, denom, "#8250df"),
            PhaseRow("Layout", last.LayoutMs, denom, "#bf8700"),
            PhaseRow("Paint", last.PaintMs, denom, "#2da44e"),
            PhaseRow("Raster", last.RasterMs, denom, "#5284c4"),
        };
        if (last.InputMs is not null) rows.Add(PhaseRow("Input", last.InputMs, denom, "#57606a"));
        if (last.AnimateMs is not null) rows.Add(PhaseRow("Animate", last.AnimateMs, denom, "#0e8a16"));
        if (last.CompositeMs is not null) rows.Add(PhaseRow("Composite", last.CompositeMs, denom, "#fb8500"));
        if (last.PresentMs is not null) rows.Add(PhaseRow("Present", last.PresentMs, denom, "#6e7781"));

        body.Add(new Div { Class = "dt-phase-list", Children = rows });
        body.Add(new Div
        {
            Class = "dt-dirty-bar",
            Id = "dt-perf-dirty",
            Children =
            [
                new UIText { Children = ["Dirty  ·  Styled: " + last.Styled.ToString(CultureInfo.InvariantCulture)] },
                new UIText { Children = ["Laid out: " + last.LaidOut.ToString(CultureInfo.InvariantCulture)] },
                new UIText { Children = ["Painted: " + last.Painted.ToString(CultureInfo.InvariantCulture)] },
                new UIText { Children = ["Components: " + last.Components.ToString(CultureInfo.InvariantCulture)] },
            ],
        });
        return new Div { Class = "dt-section", Id = "dt-perf-phases", Children = body };
    }

    static Node PhaseRow(string name, double? ms, double total, string color)
    {
        double pct = ms is { } v && total > 0 ? Math.Clamp(v / total * 100.0, 0, 100) : 0;
        return new Div
        {
            Key = name,
            Class = "dt-phase-row",
            Children =
            [
                new UIText { Class = "dt-phase-name", Children = [name] },
                new Div
                {
                    Class = "dt-phase-track",
                    Children =
                    [
                        new Div
                        {
                            Class = "dt-phase-fill",
                            Style = "width:" + pct.ToString("0.#", CultureInfo.InvariantCulture) + "%;background-color:" + color,
                        },
                    ],
                },
                new UIText { Class = "dt-phase-val", Children = [DevToolsFormat.Ms(ms)] },
            ],
        };
    }

    static Node LegendItem(string tone, string label) => new Div
    {
        Class = "dt-legend-item",
        Children =
        [
            new Div { Class = "dt-legend-dot " + tone },
            new UIText { Children = [label] },
        ],
    };

    internal static Node KpiCard(string id, string label, string value, string sub, string toneClass) => new Div
    {
        Class = "dt-kpi" + toneClass,
        Id = id,
        Children =
        [
            new UIText { Class = "dt-kpi-label", Children = [label] },
            new UIText { Class = "dt-kpi-value", Children = [value] },
            new UIText { Class = "dt-kpi-sub", Children = [sub] },
        ],
    };
}

/// <summary>
/// 内存监控与泄漏追踪面板：托管堆、WorkingSet、GC Gen0/1/2、分配速率、存活对象/资源明细、
/// 快照捕获与 Diff 对比、强制 GC 及泄漏增长趋势告警。
/// </summary>
internal sealed class MemoryView : Component
{
    readonly InspectorModel _m;
    readonly PanelRefs _refs;

    public MemoryView(InspectorModel m, PanelRefs refs)
    {
        _m = m;
        _refs = refs;
    }

    protected override Node Build()
    {
        _ = _m.MemoryRevision.Value;
        var content = new NodeList();
        if (_m.MemoryError is { } err)
            content.Add(new UIText { Class = "dt-error", Id = "dt-mem-error", Children = [err] });

        if (LeakAlertBanner() is { } leakAlert) content.Add(leakAlert);

        if (_m.LastGcSummary is { } gc)
        {
            string msg = "Force GC: Managed " + DevToolsFormat.Bytes(gc.BeforeManagedBytes)
                + " to " + DevToolsFormat.Bytes(gc.AfterManagedBytes)
                + "  (reclaimed " + DevToolsFormat.Bytes(gc.ReclaimedManagedBytes) + ")"
                + (gc.ReclaimedWorkingSetBytes is { } ws ? "  ·  WorkingSet reclaimed " + DevToolsFormat.Bytes(ws) : "");
            content.Add(new Div
            {
                Class = "dt-banner ok",
                Id = "dt-mem-gc-result",
                Children = [new UIText { Children = [msg] }],
            });
        }

        content.Add(KpiGrid());
        if (_m.MemoryDiff is { } diff) content.Add(DiffSection(diff));
        content.Add(SnapshotsSection());
        content.Add(ResourcesSection());

        return new Div
        {
            Class = "dt-full-pane",
            Id = "dt-mem-view",
            Children =
            [
                SubBar(),
                new Div
                {
                    Class = "dt-scroll",
                    Ref = _refs.SideViewport,
                    OnWheel = e =>
                    {
                        _m.ScrollSideBy(e.DeltaY);
                        e.PreventDefault();
                    },
                    Children =
                    [
                        new Div
                        {
                            Class = "dt-scroll-content dt-pane-body",
                            Style = "top:" + TreeView.Px(-_m.SideScrollTop),
                            Children = content,
                        },
                    ],
                },
            ],
        };
    }

    Node SubBar() => new Div
    {
        Class = "dt-subbar",
        Children =
        [
            new Input
            {
                Id = "dt-mem-label", Class = "dt-search-input dt-mem-label",
                Value = _m.SnapshotLabel, Placeholder = "Snapshot name",
                OnInput = e => _m.SnapshotLabel = e.Value,
                OnSubmit = e => { _m.SnapshotLabel = e.Value; _m.CaptureNamedSnapshot(); },
            },
            new Button
            {
                Id = "dt-mem-snapshot",
                Class = "dt-btn primary",
                OnClick = _ => _m.CaptureNamedSnapshot(),
                Children = [_m.MemorySnapshots.Count == 0 ? "Capture baseline" : "Capture & compare"],
            },
            new Button
            {
                Id = "dt-mem-lock",
                Class = _m.BaselineLocked ? "dt-btn on" : "dt-btn",
                Disabled = _m.BaselineSnapshotId == 0,
                OnClick = _ => _m.SetBaselineLock(!_m.BaselineLocked),
                Children = [_m.BaselineLocked ? "Unlock #" + _m.BaselineSnapshotId : "Lock baseline"],
            },
            new Button
            {
                Id = "dt-mem-gc",
                Class = "dt-btn",
                Disabled = _m.MemoryGcRunning,
                OnClick = _ => _m.ForceGc(),
                Children = [_m.MemoryGcRunning ? "Running GC…" : "Force GC"],
            },
            new Button
            {
                Id = "dt-mem-refresh",
                Class = "dt-btn",
                OnClick = _ => _m.RefreshMemory(),
                Children = ["Refresh"],
            },
            new Button
            {
                Id = "dt-mem-clear",
                Class = "dt-btn",
                Disabled = _m.MemorySnapshots.Count == 0,
                OnClick = _ => _m.ClearMemorySnapshots(),
                Children = ["Clear Snapshots"],
            },
            new Div { Class = "dt-spacer" },
            new UIText
            {
                Class = "dt-subbar-meta",
                Children = [_m.MemoryLoading ? "Sampling…" : _m.MemorySnapshots.Count == 1 ? "1 snapshot" : _m.MemorySnapshots.Count.ToString(CultureInfo.InvariantCulture) + " snapshots"],
            },
        ],
    };

    Node? LeakAlertBanner()
    {
        var suspects = new List<MemoryLeakSuspectEntry>();
        if (_m.MemoryTrendSuspected && _m.MemoryTrendSuspects.Count > 0)
            suspects.AddRange(_m.MemoryTrendSuspects);
        else if (_m.MemoryDiff is { HasSuspectedLeak: true } diff)
            suspects.AddRange(diff.Suspects);
        if (suspects.Count == 0) return null;

        var rows = new NodeList
        {
            new UIText
            {
                Class = "dt-leak-title",
                Children = [_m.MemoryTrendSuspected ? "Repeated growth across snapshots" : "Growth since baseline"],
            },
        };
        foreach (var s in suspects)
        {
            rows.Add(new Div
            {
                Class = "dt-leak-row",
                Children =
                [
                    new UIText { Class = "dt-leak-badge " + s.Severity, Children = [s.Category] },
                    new UIText { Class = "dt-leak-msg", Children = [s.Message] },
                ],
            });
        }
        return new Div { Class = "dt-banner warn", Id = "dt-mem-leak-alert", Children = rows };
    }

    Node KpiGrid()
    {
        var mem = _m.Memory;
        string managed = mem is null ? "—" : DevToolsFormat.Bytes(mem.ManagedBytes);
        string managedSub = mem?.GcHeapSizeBytes is { } heap ? "GC Heap: " + DevToolsFormat.Bytes(heap) : "GC.GetTotalMemory";
        string ws = mem is null ? "—" : DevToolsFormat.Bytes(mem.WorkingSetBytes);
        string wsSub = mem?.PrivateMemoryBytes is { } priv && priv > 0 ? "Private: " + DevToolsFormat.Bytes(priv) : "Process WorkingSet";
        string gcCounts = mem is null
            ? "—"
            : (mem.Gen0?.ToString(CultureInfo.InvariantCulture) ?? "—") + " / "
                + (mem.Gen1?.ToString(CultureInfo.InvariantCulture) ?? "—") + " / "
                + (mem.Gen2?.ToString(CultureInfo.InvariantCulture) ?? "—");
        string rate = mem is null ? "—" : DevToolsFormat.Rate(mem.AllocationRateBytesPerSec);
        string allocSub = mem?.AllocatedBytes is { } total ? "Total: " + DevToolsFormat.Bytes(total) : "Cumulative allocated";

        return new Div
        {
            Class = "dt-kpi-grid",
            Children =
            [
                PerformanceView.KpiCard("dt-mem-managed", "Managed Heap", managed, managedSub, ""),
                PerformanceView.KpiCard("dt-mem-workingset", "Working Set", ws, wsSub, ""),
                PerformanceView.KpiCard("dt-mem-gc-counts", "GC Gen 0 / 1 / 2", gcCounts, "Collection counts", ""),
                PerformanceView.KpiCard("dt-mem-alloc-rate", "Allocation Rate", rate, allocSub, ""),
            ],
        };
    }

    Node ResourcesSection()
    {
        var mem = _m.Memory;
        var rows = new NodeList
        {
            MetricRow("Mounted Elements", mem?.Elements?.ToString(CultureInfo.InvariantCulture) ?? "N/A"),
            MetricRow("Live Components", mem?.Components?.ToString(CultureInfo.InvariantCulture) ?? "N/A"),
            MetricRow("Decoded Bitmaps",
                mem?.Bitmaps is { } bc
                    ? bc.ToString(CultureInfo.InvariantCulture) + "  (" + DevToolsFormat.Bytes(mem.BitmapDecodedBytes ?? 0) + ")"
                    : _m.MemoryImages.Count.ToString(CultureInfo.InvariantCulture)),
            MetricRow("Retained Image Cache",
                mem?.RetainedImages is { } rc
                    ? rc.ToString(CultureInfo.InvariantCulture) + "  (" + DevToolsFormat.Bytes(mem.RetainedImageBytes ?? 0) + ")"
                    : "N/A"),
            MetricRow("DisplayList Bytes", mem is null ? "—" : DevToolsFormat.Bytes(mem.DisplayListBytes)),
            MetricRow("Texture Memory", mem is null ? "—" : DevToolsFormat.Bytes(mem.TextureBytes)),
            MetricRow("Loaded Fonts", _m.MemoryFonts.Count.ToString(CultureInfo.InvariantCulture)),
        };

        if (mem is not null)
        {
            AppendCacheBudgetRow(rows, "Render Image Cache", mem.Breakdown, "renderImageCache", "renderImageCacheBudget");
            AppendCacheBudgetRow(rows, "GPU Layer Cache", mem.Breakdown, "gpuLayerCache", "gpuLayerCacheBudget");
            AppendCacheBudgetRow(rows, "Glyph Cache", mem.Breakdown, "glyphCache", "glyphCacheBudget");
        }

        return new Div
        {
            Class = "dt-section",
            Id = "dt-mem-resources",
            Children =
            [
                new UIText { Class = "dt-section-title", Children = ["Live Objects & Resources"] },
                new Div { Class = "dt-kv-grid", Children = rows },
            ],
        };
    }

    static void AppendCacheBudgetRow(
        NodeList rows,
        string label,
        List<KeyValuePair<string, long>> breakdown,
        string usedKey,
        string budgetKey)
    {
        long? used = null, budget = null;
        for (int i = 0; i < breakdown.Count; i++)
        {
            var kv = breakdown[i];
            if (string.Equals(kv.Key, usedKey, StringComparison.Ordinal)) used = kv.Value;
            else if (string.Equals(kv.Key, budgetKey, StringComparison.Ordinal)) budget = kv.Value;
        }
        if (used is null && budget is null) return;
        string text = budget is long b && b > 0
            ? DevToolsFormat.Bytes(used ?? 0) + " / " + DevToolsFormat.Bytes(b)
            : DevToolsFormat.Bytes(used);
        rows.Add(MetricRow(label, text));
    }

    Node SnapshotsSection()
    {
        var snaps = _m.MemorySnapshots;
        var body = new NodeList
        {
            new UIText
            {
                Class = "dt-section-title",
                Children = ["Memory Snapshots (" + snaps.Count.ToString(CultureInfo.InvariantCulture) + ")"],
            },
        };

        if (snaps.Count == 0)
        {
            body.Add(new UIText { Class = "dt-note", Id = "dt-mem-snapshots-empty", Children = ["Capture a baseline. Perform the action, return to the same screen, then compare."] });
            return new Div { Class = "dt-section", Id = "dt-mem-snapshots", Children = body };
        }

        if (snaps.Count == 1)
            body.Add(new UIText { Class = "dt-note", Id = "dt-mem-next", Children = ["Baseline saved. Repeat the action, return here and choose Capture & compare."] });
        var list = new NodeList();
        foreach (var s in snaps)
        {
            bool isBase = s.Id == _m.BaselineSnapshotId;
            bool isCurr = s.Id == _m.CompareSnapshotId;
            string idStr = s.Id.ToString(CultureInfo.InvariantCulture);
            list.Add(new Div
            {
                Key = s.Id,
                Id = "dt-mem-snap-" + idStr,
                Class = isBase || isCurr ? "dt-snap-row on" : "dt-snap-row",
                Children =
                [
                    new UIText { Class = "dt-snap-label", Children = [TreeView.Clip(s.Label, 40)] },
                    new UIText { Class = "dt-snap-stat", Children = ["Heap " + DevToolsFormat.Bytes(s.ManagedBytes)] },
                    new UIText { Class = "dt-snap-stat", Children = ["WS " + DevToolsFormat.Bytes(s.WorkingSetBytes)] },
                    new UIText { Class = "dt-snap-stat", Children = ["El " + s.Elements.ToString(CultureInfo.InvariantCulture)] },
                    new UIText { Class = "dt-snap-stat", Children = ["Comp " + s.Components.ToString(CultureInfo.InvariantCulture)] },
                    new UIText { Class = "dt-snap-stat", Children = ["Img " + s.Bitmaps.ToString(CultureInfo.InvariantCulture)] },
                    new Div { Class = "dt-spacer" },
                    new Button
                    {
                        Id = "dt-mem-base-" + idStr,
                        Class = isBase ? "dt-snap-btn on" : "dt-snap-btn",
                        Disabled = _m.BaselineLocked,
                        OnClick = _ => _m.SelectBaselineSnapshot(s.Id),
                        Children = ["Base"],
                    },
                    new Button
                    {
                        Id = "dt-mem-curr-" + idStr,
                        Class = isCurr ? "dt-snap-btn on" : "dt-snap-btn",
                        Disabled = isBase,
                        OnClick = _ => _m.SelectCompareSnapshot(s.Id),
                        Children = ["Diff"],
                    },
                ],
            });
        }
        body.Add(new Div { Class = "dt-snap-list", Children = list });
        return new Div { Class = "dt-section", Id = "dt-mem-snapshots", Children = body };
    }

    Node DiffSection(MemoryDiffEntry diff)
    {
        var rows = new NodeList
        {
            DeltaRow("Managed Heap", DevToolsFormat.SignedBytes(diff.ManagedBytesDelta), diff.ManagedBytesDelta),
            DeltaRow("Working Set", DevToolsFormat.SignedBytes(diff.WorkingSetBytesDelta), diff.WorkingSetBytesDelta ?? 0),
            DeltaRow("DisplayList", DevToolsFormat.SignedBytes(diff.DisplayListBytesDelta), diff.DisplayListBytesDelta),
            DeltaRow("Mounted Elements", DevToolsFormat.SignedCount(diff.ElementsDelta), diff.ElementsDelta),
            DeltaRow("Live Components", DevToolsFormat.SignedCount(diff.ComponentsDelta), diff.ComponentsDelta),
            DeltaRow("Decoded Bitmaps",
                DevToolsFormat.SignedCount(diff.BitmapsDelta) + "  (" + DevToolsFormat.SignedBytes(diff.BitmapDecodedBytesDelta) + ")",
                diff.BitmapsDelta != 0 ? diff.BitmapsDelta : diff.BitmapDecodedBytesDelta),
            DeltaRow("Retained Images",
                DevToolsFormat.SignedCount(diff.RetainedImagesDelta) + "  (" + DevToolsFormat.SignedBytes(diff.RetainedImageBytesDelta) + ")",
                diff.RetainedImagesDelta != 0 ? diff.RetainedImagesDelta : diff.RetainedImageBytesDelta),
        };

        var body = new NodeList
        {
            new UIText
            {
                Class = "dt-section-title",
                Children = ["Snapshot Diff: " + diff.BaselineLabel + "  to  " + diff.CurrentLabel],
            },
            new Div { Class = "dt-kv-grid", Children = rows },
        };

        if (diff.ElementTagDeltas.Count > 0)
            body.Add(TypeDeltaList("Element Tag Deltas", "dt-mem-diff-tags", diff.ElementTagDeltas));
        if (diff.ComponentTypeDeltas.Count > 0)
            body.Add(TypeDeltaList("Component Type Deltas", "dt-mem-diff-components", diff.ComponentTypeDeltas));

        return new Div { Class = "dt-section", Id = "dt-mem-diff", Children = body };
    }

    static Node TypeDeltaList(string title, string id, List<MemoryCountDeltaEntry> deltas)
    {
        var rows = new NodeList { new UIText { Class = "dt-sub-heading", Children = [title] } };
        int limit = Math.Min(deltas.Count, 8);
        for (int i = 0; i < limit; i++)
        {
            var d = deltas[i];
            string text = DevToolsFormat.SignedCount(d.Delta) + "  (" + d.Baseline.ToString(CultureInfo.InvariantCulture)
                + " to " + d.Current.ToString(CultureInfo.InvariantCulture) + ")";
            rows.Add(DeltaRow(d.Name, text, d.Delta));
        }
        return new Div { Class = "dt-delta-sub", Id = id, Children = rows };
    }

    static Node MetricRow(string label, string value) => new Div
    {
        Key = label,
        Class = "dt-kv-row",
        Children =
        [
            new UIText { Class = "dt-kv-label", Children = [label] },
            new UIText { Class = "dt-kv-value", Children = [value] },
        ],
    };

    static Node DeltaRow(string label, string formattedDelta, long numericDelta)
    {
        string cls = numericDelta > 0 ? "dt-delta up" : numericDelta < 0 ? "dt-delta down" : "dt-delta flat";
        return new Div
        {
            Key = label,
            Class = "dt-kv-row",
            Children =
            [
                new UIText { Class = "dt-kv-label", Children = [label] },
                new UIText { Class = cls, Children = [formattedDelta] },
            ],
        };
    }
}


internal sealed class RelatedTimeline(InspectorModel model, PerfFrameEntry frame) : Component
{
    internal const int MaxRows = 12;

    protected override Node Build()
    {
        _ = model.ConsoleRevision.Value;
        _ = model.NetworkRevision.Value;
        var related = model.RelatedEvents(frame);
        var rows = new NodeList
        {
            new UIText { Class = "dt-section-title", Children = ["Frame #" + frame.FrameId + " · Nearby requests and logs (±100 ms) · " + related.Count + " events"] },
        };
        if (related.Count == 0)
            rows.Add(new UIText { Class = "dt-reason", Children = [model.LinkEvents ? "No matching events in the captured history." : "Enable Link events before reproducing to capture requests and logs."] });
        if (model.LinkEvents && (model.NetworkError ?? model.ConsoleError) is { } error)
            rows.Add(new UIText { Class = "dt-error", Children = [error] });
        var shown = InspectorModel.NearestEvents(related, MaxRows);
        for (int i = 0; i < shown.Count; i++)
        {
            var item = shown[i];
            string offset = item.Offset.ToString("+0.0;-0.0;0", CultureInfo.InvariantCulture);
            rows.Add(new Button
            {
                Class = "dt-btn dt-related", Id = "dt-related-" + i,
                OnClick = _ => model.OpenRelatedEvent(item),
                Children = [offset + " ms · " + (item.RequestId == null ? "Console" : "Network") + " · " + TreeView.Clip(item.Text, 82)],
            });
        }
        if (related.Count > MaxRows) rows.Add(new UIText { Class = "dt-reason", Children = ["Showing the " + MaxRows + " events closest to the frame."] });
        return new Div { Class = "dt-section", Id = "dt-related-timeline", Children = rows };
    }
}
