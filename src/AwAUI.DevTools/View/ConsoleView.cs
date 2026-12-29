using System;
using System.Globalization;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.DevTools;

/// <summary>Console 面板：接入 <c>Console</c> 协议域的实时日志流与交互式命令执行器。</summary>
internal sealed class ConsoleView : Component
{
    readonly InspectorModel _m;
    readonly PanelRefs _refs;

    public ConsoleView(InspectorModel m, PanelRefs refs)
    {
        _m = m;
        _refs = refs;
    }

    protected override Node Build()
    {
        _ = _m.ConsoleRevision.Value;
        _ = _m.ThemeRevision.Value;
        var entries = _m.GetFilteredConsoleEntries();

        var rows = new NodeList();
        if (_m.ConsoleError is { } err)
            rows.Add(new UIText { Class = "dt-error", Id = "dt-console-error", Children = [err] });

        if (entries.Count == 0)
        {
            rows.Add(new Div
            {
                Class = "dt-net-empty",
                Id = "dt-console-empty",
                Children =
                [
                    new UIText { Class = "dt-net-empty-title", Children = ["Console is empty"] },
                    new UIText { Children = ["Application logs from Console domain appear here. Type 'help' below to list target commands."] },
                ],
            });
        }
        else
        {
            foreach (var e in entries)
            {
                string msg = e.Exception is { Length: > 0 } ex ? e.Message + "\n" + ex : e.Message;
                rows.Add(new Div
                {
                    Key = e.Seq,
                    Class = "dt-console-row " + e.Level,
                    Children =
                    [
                        new UIText { Class = "dt-console-lvl", Children = [e.Level] },
                        new UIText { Class = "dt-console-msg", Children = [msg] },
                        e.Source is { Length: > 0 } src ? new UIText { Class = "dt-console-src", Children = [src] } : null,
                    ],
                });
            }
        }

        return new Div
        {
            Class = "dt-full-pane",
            Id = "dt-console-view",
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
                            Class = "dt-scroll-content",
                            Style = "top:" + TreeView.Px(-_m.SideScrollTop),
                            Children = rows,
                        },
                    ],
                },
                new ConsoleCommandPrompt(_m),
            ],
        };
    }

    Node SubBar()
    {
        Node Chip(string label, ConsoleLevelFilter lvl, string id) => new Button
        {
            Key = id,
            Id = id,
            Class = _m.ConsoleLevelFilter == lvl ? "dt-chip on" : "dt-chip",
            OnClick = _ => _m.SetConsoleLevelFilter(lvl),
            Children = [label],
        };

        return new Div
        {
            Class = "dt-subbar",
            Children =
            [
                new Button
                {
                    Id = "dt-console-clear",
                    Class = "dt-btn",
                    OnClick = _ => _m.ClearConsole(),
                    Children =
                    [
                        new AwAUI.UI.Svg(DevToolsIcons.Clear(_m.DarkTheme)) { Width = 13, Height = 13 },
                        "Clear",
                    ],
                },
                new Div { Class = "dt-sep" },
                new Input
                {
                    Id = "dt-console-filter",
                    Class = "dt-search-input",
                    Style = "max-width:240px",
                    Value = _m.ConsoleFilterQuery,
                    Placeholder = "Filter logs…",
                    OnInput = e => _m.SetConsoleFilterQuery(e.Value),
                },
                new Div
                {
                    Class = "dt-filter-group",
                    Children =
                    [
                        Chip("All", ConsoleLevelFilter.All, "dt-console-lvl-all"),
                        Chip("Errors", ConsoleLevelFilter.Error, "dt-console-lvl-error"),
                        Chip("Warnings", ConsoleLevelFilter.Warning, "dt-console-lvl-warn"),
                        Chip("Info", ConsoleLevelFilter.Info, "dt-console-lvl-info"),
                        Chip("Debug", ConsoleLevelFilter.Debug, "dt-console-lvl-debug"),
                    ],
                },
                new Div { Class = "dt-spacer" },
                new UIText
                {
                    Class = "dt-subbar-meta",
                    Children = [_m.ConsoleEntries.Count.ToString(CultureInfo.InvariantCulture) + " entries"],
                },
            ],
        };
    }

}

/// <summary>独立命令输入组件：仅订阅 <see cref="InspectorModel.ConsolePromptRevision"/>，敲字不重建日志列表。</summary>
internal sealed class ConsoleCommandPrompt : Component
{
    readonly InspectorModel _m;

    public ConsoleCommandPrompt(InspectorModel m) => _m = m;

    protected override Node Build()
    {
        _ = _m.ConsolePromptRevision.Value;
        return new Div
        {
            Class = "dt-console-prompt",
            Children =
            [
                new UIText { Class = "dt-console-caret", Children = ["›"] },
                new Input
                {
                    Id = "dt-console-input",
                    Class = "dt-console-input",
                    Value = _m.ConsoleCommandDraft,
                    Placeholder = "Run Console command (type 'help' to list)…",
                    OnInput = e => _m.SetConsoleCommandDraft(e.Value),
                    OnSubmit = e => _m.SubmitConsoleCommand(e.Value),
                },
            ],
        };
    }
}
