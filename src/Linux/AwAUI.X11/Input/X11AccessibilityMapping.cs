using System;
using System.Collections.Generic;
using System.Globalization;
using AwAUI.Platform;

namespace AwAUI.X11;

// 纯逻辑：ARIA 语义快照 → AT-SPI2 的角色枚举、64 位状态位域（两个 uint32）、动作、接口与关系。
// 不依赖 D-Bus 或原生 API，单测直接传入假快照。

/// <summary>AT-SPI2 <c>AtspiStateType</c> 的位序号（共 64 位，低 32 位在前）。</summary>
internal static class X11AccessibilityStates
{
    public const int Active = 1;
    public const int Armed = 2;
    public const int Busy = 3;
    public const int Checked = 4;
    public const int Collapsed = 5;
    public const int Defunct = 6;
    public const int Editable = 7;
    public const int Enabled = 8;
    public const int Expandable = 9;
    public const int Expanded = 10;
    public const int Focusable = 11;
    public const int Focused = 12;
    public const int HasTooltip = 13;
    public const int Horizontal = 14;
    public const int Iconified = 15;
    public const int Modal = 16;
    public const int MultiLine = 17;
    public const int Multiselectable = 18;
    public const int Opaque = 19;
    public const int Pressed = 20;
    public const int Resizable = 21;
    public const int Selectable = 22;
    public const int Selected = 23;
    public const int Sensitive = 24;
    public const int Showing = 25;
    public const int SingleLine = 26;
    public const int Stale = 27;
    public const int Transient = 28;
    public const int Vertical = 29;
    public const int Visible = 30;
    public const int ManagesDescendants = 31;
    public const int Indeterminate = 32;
    public const int Required = 33;
    public const int Truncated = 34;
    public const int Animated = 35;
    public const int InvalidEntry = 36;
    public const int SupportsAutocompletion = 37;
    public const int SelectableText = 38;
    public const int IsDefault = 39;
    public const int Visited = 40;
    public const int Checkable = 41;
    public const int HasPopup = 42;
    public const int ReadOnly = 43;

    static readonly string[] s_names =
    {
        "invalid", "active", "armed", "busy", "checked", "collapsed", "defunct", "editable",
        "enabled", "expandable", "expanded", "focusable", "focused", "has tooltip",
        "horizontal", "iconified", "modal", "multi line", "multiselectable", "opaque", "pressed",
        "resizable", "selectable", "selected", "sensitive", "showing", "single line", "stale",
        "transient", "vertical", "visible", "manages descendants", "indeterminate", "required",
        "truncated", "animated", "invalid entry", "supports autocompletion", "selectable text",
        "is default", "visited", "checkable", "has popup", "read only",
    };

    /// <summary>AT-SPI 事件 detail1 / GetState 状态名。</summary>
    public static string Name(int bit) => bit >= 0 && bit < s_names.Length ? s_names[bit] : "invalid";

    public static bool IsValid(int bit) => bit > 0 && bit < s_names.Length;
}

/// <summary>AT-SPI 的 64 位状态位域（<c>GetState</c> 返回的两个 uint32）。</summary>
internal struct X11AccessibilityStateSet : IEquatable<X11AccessibilityStateSet>
{
    public uint Lo;
    public uint Hi;

    public bool IsSet(int bit)
    {
        if (bit < 0 || bit >= 64) return false;
        return bit < 32 ? (Lo & (1u << bit)) != 0 : (Hi & (1u << (bit - 32))) != 0;
    }

    public void Set(int bit, bool value = true)
    {
        if (bit < 0 || bit >= 64) return;
        if (bit < 32)
        {
            if (value) Lo |= 1u << bit;
            else Lo &= ~(1u << bit);
        }
        else
        {
            if (value) Hi |= 1u << (bit - 32);
            else Hi &= ~(1u << (bit - 32));
        }
    }

    public bool Equals(X11AccessibilityStateSet other) => Lo == other.Lo && Hi == other.Hi;

    public override bool Equals(object? obj) => obj is X11AccessibilityStateSet other && Equals(other);

    public override int GetHashCode() => unchecked((int)(Lo ^ (Lo >> 16) ^ Hi * 31));

    public static bool operator ==(X11AccessibilityStateSet a, X11AccessibilityStateSet b) => a.Equals(b);

    public static bool operator !=(X11AccessibilityStateSet a, X11AccessibilityStateSet b) => !a.Equals(b);
}

/// <summary>AT-SPI2 角色枚举值（<c>AtspiRole</c>）。</summary>
internal static class X11AccessibilityRoles
{
    public const int Invalid = 0;
    public const int Alert = 2;
    public const int CheckBox = 7;
    public const int CheckMenuItem = 8;
    public const int ColumnHeader = 10;
    public const int ComboBox = 11;
    public const int Dialog = 16;
    public const int Frame = 23;
    public const int Label = 29;
    public const int List = 31;
    public const int ListItem = 32;
    public const int Menu = 33;
    public const int MenuBar = 34;
    public const int MenuItem = 35;
    public const int PageTab = 37;
    public const int PageTabList = 38;
    public const int Panel = 39;
    public const int ProgressBar = 42;
    public const int PushButton = 43;
    public const int RadioButton = 44;
    public const int RadioMenuItem = 45;
    public const int RowHeader = 47;
    public const int ScrollBar = 48;
    public const int Separator = 50;
    public const int Slider = 51;
    public const int SpinButton = 52;
    public const int StatusBar = 54;
    public const int Table = 55;
    public const int TableCell = 56;
    public const int TableRow = 90;
    public const int Text = 61;
    public const int ToggleButton = 62;
    public const int ToolBar = 63;
    public const int ToolTip = 64;
    public const int Tree = 65;
    public const int TreeTable = 66;
    public const int Unknown = 67;
    public const int Window = 69;
    public const int Header = 71;
    public const int Heading = 83;
    public const int Form = 87;
    public const int Link = 88;
    public const int TreeItem = 91;
    public const int DocumentFrame = 82;
    public const int Image = 27;
    public const int Landmark = 110;
    public const int Log = 111;
    public const int Marquee = 112;
    public const int Timer = 115;
    public const int Static = 116;

    static readonly string[] s_names =
    {
        "invalid", "accelerator label", "alert", "animation", "arrow", "calendar", "canvas", "check box",
        "check menu item", "color chooser", "column header", "combo box", "date editor", "desktop icon",
        "desktop frame", "dial", "dialog", "directory pane", "drawing area", "file chooser", "filler",
        "focus traversable", "font chooser", "frame", "glass pane", "html container", "icon", "image",
        "internal frame", "label", "layered pane", "list", "list item", "menu", "menu bar", "menu item",
        "option pane", "page tab", "page tab list", "panel", "password text", "popup menu", "progress bar",
        "push button", "radio button", "radio menu item", "root pane", "row header", "scroll bar",
        "scroll pane", "separator", "slider", "spin button", "split pane", "status bar", "table",
        "table cell", "table column header", "table row header", "tearoff menu item", "terminal", "text",
        "toggle button", "tool bar", "tool tip", "tree", "tree table", "unknown", "viewport", "window",
        "extended", "header", "footer", "paragraph", "ruler", "application", "autocomplete", "editbar",
        "embedded", "entry", "chart", "caption", "document frame", "heading", "page", "section",
        "redundant object", "form", "link", "input method window", "table row", "tree item",
        "document spreadsheet", "document presentation", "document text", "document web",
        "document email", "comment", "list box", "grouping", "image map", "notification", "info bar",
        "level bar", "title bar", "block quote", "audio", "video", "definition", "article", "landmark",
        "log", "marquee", "math", "rating", "timer", "static", "math fraction", "math root", "subscript",
        "superscript", "description list", "description term", "description value",
    };

    /// <summary>AT-SPI 的规范角色名（小写、空格分隔）。</summary>
    public static string Name(int role) => role >= 0 && role < s_names.Length ? s_names[role] : "unknown";
}

/// <summary>AT-SPI 关系枚举值。</summary>
internal static class X11AccessibilityRelations
{
    public const int ControllerFor = 3;
    public const int LabelledBy = 2;
    public const int DescriptionFor = 17;
    public const int DescribedBy = 18;
}

/// <summary>一条 ARIA 关系映射到 AT-SPI 关系（类型 + 目标节点 id）。</summary>
internal sealed class X11AccessibilityRelation
{
    public X11AccessibilityRelation(int type, IReadOnlyList<string> targets)
    {
        Type = type;
        Targets = targets;
    }

    public int Type { get; }

    public IReadOnlyList<string> Targets { get; }
}

/// <summary>AT-SPI2 与 D-Bus 的标准接口名（纯字符串常量，测试也编译这份文件）。</summary>
internal static class X11AccessibilityInterfaces
{
    public const string Accessible = "org.a11y.atspi.Accessible";
    public const string Application = "org.a11y.atspi.Application";
    public const string Component = "org.a11y.atspi.Component";
    public const string Action = "org.a11y.atspi.Action";
    public const string Value = "org.a11y.atspi.Value";
    public const string Text = "org.a11y.atspi.Text";
    public const string EditableText = "org.a11y.atspi.EditableText";
    public const string Properties = "org.freedesktop.DBus.Properties";
    public const string Introspectable = "org.freedesktop.DBus.Introspectable";
    public const string Peer = "org.freedesktop.DBus.Peer";
    public const string Registry = "org.a11y.atspi.Registry";
    public const string Socket = "org.a11y.atspi.Socket";
    public const string EventObject = "org.a11y.atspi.Event.Object";
    public const string EventFocus = "org.a11y.atspi.Event.Focus";
    public const string A11yBusService = "org.a11y.Bus";
    public const string A11yBusPath = "/org/a11y/bus";
    public const string DBusService = "org.freedesktop.DBus";
    public const string DBusPath = "/org/freedesktop/DBus";
}

/// <summary>
/// ARIA 角色 / 状态 / 动作 / 接口 → AT-SPI2 的映射。所有规则都是纯函数。
/// </summary>
internal static class X11AccessibilityMapping
{
    static readonly string[] s_itemRoles =
    {
        "listitem", "option", "tab", "treeitem", "menuitem", "menuitemcheckbox", "menuitemradio", "radio", "row",
    };

    static readonly string[] s_rangeRoles = { "slider", "spinbutton", "progressbar", "meter", "scrollbar" };

    static readonly string[] s_valueRoles =
    {
        "textbox", "searchbox", "combobox", "slider", "spinbutton", "progressbar", "meter", "scrollbar",
    };

    static readonly string[] s_textRoles = { "textbox", "searchbox", "textarea", "edit", "combobox", "statictext", "text" };

    static readonly string[] s_checkableRoles =
    {
        "checkbox", "radio", "switch", "menuitemcheckbox", "menuitemradio", "togglebutton", "option",
    };

    static readonly string[] s_interactiveRoles =
    {
        "button", "link", "checkbox", "switch", "radio", "textbox", "searchbox", "combobox", "listitem",
        "option", "tab", "menuitem", "menuitemcheckbox", "menuitemradio", "treeitem", "slider", "spinbutton",
        "scrollbar",
    };

    /// <summary>ARIA 角色名 → AT-SPI <c>AtspiRole</c>。</summary>
    public static int Role(string? role)
    {
        switch ((role ?? "").ToLowerInvariant())
        {
            case "root": case "application": return X11AccessibilityRoles.Frame;
            case "button": case "summary": return X11AccessibilityRoles.PushButton;
            case "link": return X11AccessibilityRoles.Link;
            case "checkbox": case "switch": return X11AccessibilityRoles.CheckBox;
            case "radio": return X11AccessibilityRoles.RadioButton;
            case "textbox": case "searchbox": case "textarea": case "edit": return X11AccessibilityRoles.Text;
            case "combobox": return X11AccessibilityRoles.ComboBox;
            case "list": case "listbox": return X11AccessibilityRoles.List;
            case "listitem": case "option": return X11AccessibilityRoles.ListItem;
            case "tab": return X11AccessibilityRoles.PageTab;
            case "tablist": return X11AccessibilityRoles.PageTabList;
            case "menu": return X11AccessibilityRoles.Menu;
            case "menubar": return X11AccessibilityRoles.MenuBar;
            case "menuitem": return X11AccessibilityRoles.MenuItem;
            case "menuitemcheckbox": return X11AccessibilityRoles.CheckMenuItem;
            case "menuitemradio": return X11AccessibilityRoles.RadioMenuItem;
            case "tree": return X11AccessibilityRoles.Tree;
            case "treeitem": return X11AccessibilityRoles.TreeItem;
            case "slider": return X11AccessibilityRoles.Slider;
            case "spinbutton": return X11AccessibilityRoles.SpinButton;
            case "progressbar": return X11AccessibilityRoles.ProgressBar;
            case "meter": return X11AccessibilityRoles.ProgressBar;
            case "scrollbar": return X11AccessibilityRoles.ScrollBar;
            case "heading": return X11AccessibilityRoles.Heading;
            case "text": case "statictext": case "label": case "paragraph": case "code": case "emphasis":
            case "strong": case "time": return X11AccessibilityRoles.Static;
            case "img": case "image": case "figure": return X11AccessibilityRoles.Image;
            case "dialog": case "alertdialog": return X11AccessibilityRoles.Dialog;
            case "alert": return X11AccessibilityRoles.Alert;
            case "table": return X11AccessibilityRoles.Table;
            case "grid": case "treegrid": case "spreadsheet": return X11AccessibilityRoles.TreeTable;
            case "row": return X11AccessibilityRoles.TableRow;
            case "cell": case "gridcell": case "dataitem": return X11AccessibilityRoles.TableCell;
            case "columnheader": return X11AccessibilityRoles.ColumnHeader;
            case "rowheader": return X11AccessibilityRoles.RowHeader;
            case "separator": case "hr": return X11AccessibilityRoles.Separator;
            case "tooltip": return X11AccessibilityRoles.ToolTip;
            case "toolbar": return X11AccessibilityRoles.ToolBar;
            case "document": return X11AccessibilityRoles.DocumentFrame;
            case "statusbar": case "status": return X11AccessibilityRoles.StatusBar;
            case "log": return X11AccessibilityRoles.Log;
            case "marquee": return X11AccessibilityRoles.Marquee;
            case "timer": return X11AccessibilityRoles.Timer;
            case "form": return X11AccessibilityRoles.Form;
            case "navigation": case "main": case "banner": case "contentinfo": case "complementary":
            case "aside": case "article": case "region": case "search": return X11AccessibilityRoles.Landmark;
            case "group": case "radiogroup": return X11AccessibilityRoles.Panel;
            case "presentation": case "none": case "generic": return X11AccessibilityRoles.Panel;
            default: return X11AccessibilityRoles.Unknown;
        }
    }

    public static string RoleName(AccessibilityNodeSnapshot node) => X11AccessibilityRoles.Name(Role(node.Role));

    public static bool HasState(AccessibilityNodeSnapshot node, string state)
    {
        var states = node?.States;
        if (states is null) return false;
        for (int i = 0; i < states.Count; i++)
            if (string.Equals(states[i], state, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static bool HasAction(AccessibilityNodeSnapshot node, AccessibilityActionKind action)
    {
        var actions = node?.Actions;
        if (actions is null) return false;
        for (int i = 0; i < actions.Count; i++)
            if (actions[i] == action) return true;
        return false;
    }

    public static bool IsItemRole(string? role) => Contains(s_itemRoles, role);

    public static bool IsTextRole(string? role) => Contains(s_textRoles, role);

    public static bool IsRangeRole(string? role) => Contains(s_rangeRoles, role);

    public static bool IsValueRole(string? role) => Contains(s_valueRoles, role);

    public static bool IsCheckableRole(string? role) => Contains(s_checkableRoles, role);

    public static bool IsInteractiveRole(string? role) => Contains(s_interactiveRoles, role);

    /// <summary>ARIA 状态集合 → AT-SPI 64 位状态位域。</summary>
    public static X11AccessibilityStateSet States(AccessibilityNodeSnapshot? node)
    {
        var set = default(X11AccessibilityStateSet);
        if (node is null) return set;
        string role = (node.Role ?? "").ToLowerInvariant();
        bool hidden = HasState(node, "hidden");
        bool disabled = HasState(node, "disabled");
        bool focused = HasState(node, "focused");
        bool readOnly = HasState(node, "readonly");

        set.Set(X11AccessibilityStates.Enabled, !disabled);
        set.Set(X11AccessibilityStates.Sensitive, !disabled);
        set.Set(X11AccessibilityStates.Showing, !hidden);
        set.Set(X11AccessibilityStates.Visible, !hidden);
        set.Set(X11AccessibilityStates.Active, !hidden && (focused || HasState(node, "active")));
        set.Set(X11AccessibilityStates.Armed, HasState(node, "armed"));
        set.Set(X11AccessibilityStates.Busy, HasState(node, "busy"));
        set.Set(X11AccessibilityStates.Modal, HasState(node, "modal"));
        set.Set(X11AccessibilityStates.Multiselectable, HasState(node, "multiselectable"));
        set.Set(X11AccessibilityStates.Horizontal, HasState(node, "horizontal"));
        set.Set(X11AccessibilityStates.Vertical, HasState(node, "vertical"));
        set.Set(X11AccessibilityStates.Required, HasState(node, "required") || HasState(node, "aria-required"));
        set.Set(X11AccessibilityStates.InvalidEntry, HasState(node, "invalid"));
        set.Set(X11AccessibilityStates.IsDefault, HasState(node, "default"));
        set.Set(X11AccessibilityStates.Visited, HasState(node, "visited"));
        set.Set(X11AccessibilityStates.Checkable,
            HasState(node, "checkable") || HasState(node, "checked") || HasState(node, "mixed")
            || IsCheckableRole(role) || HasAction(node, AccessibilityActionKind.Toggle));
        set.Set(X11AccessibilityStates.HasPopup, HasState(node, "haspopup"));
        set.Set(X11AccessibilityStates.Iconified, HasState(node, "iconified"));
        set.Set(X11AccessibilityStates.Resizable, HasState(node, "resizable"));
        set.Set(X11AccessibilityStates.Transient, HasState(node, "transient"));
        set.Set(X11AccessibilityStates.Stale, HasState(node, "stale"));

        set.Set(X11AccessibilityStates.Focusable,
            HasState(node, "focusable") || HasAction(node, AccessibilityActionKind.Focus) || IsInteractiveRole(role));
        set.Set(X11AccessibilityStates.Focused, focused && !disabled && !hidden);

        bool checkedState = HasState(node, "checked");
        bool mixed = HasState(node, "mixed");
        set.Set(X11AccessibilityStates.Checked, checkedState);
        set.Set(X11AccessibilityStates.Indeterminate, mixed);
        set.Set(X11AccessibilityStates.Pressed, HasState(node, "pressed"));

        bool selected = HasState(node, "selected");
        set.Set(X11AccessibilityStates.Selected, selected);
        set.Set(X11AccessibilityStates.Selectable, selected || IsItemRole(role));

        bool expanded = HasState(node, "expanded");
        bool collapsed = HasState(node, "collapsed");
        bool expandable = expanded || collapsed
            || HasAction(node, AccessibilityActionKind.Expand) || HasAction(node, AccessibilityActionKind.Collapse);
        set.Set(X11AccessibilityStates.Expanded, expanded);
        set.Set(X11AccessibilityStates.Collapsed, collapsed || (expandable && !expanded));
        set.Set(X11AccessibilityStates.Expandable, expandable);

        bool text = node.Text is not null;
        set.Set(X11AccessibilityStates.SelectableText, text);
        set.Set(X11AccessibilityStates.Editable,
            text && !readOnly && (HasAction(node, AccessibilityActionKind.SetValue) || IsTextRole(role)));
        set.Set(X11AccessibilityStates.ReadOnly, readOnly);
        if (text)
        {
            bool multiLine = role == "textarea" || (node.Text!.Value.IndexOf('\n') >= 0);
            set.Set(X11AccessibilityStates.MultiLine, multiLine);
            set.Set(X11AccessibilityStates.SingleLine, !multiLine);
        }
        return set;
    }

    /// <summary>快照动作 → AT-SPI Action 的 (name, description)。索引与 <see cref="AccessibilityNodeSnapshot.Actions"/> 一致。</summary>
    public static string ActionName(AccessibilityActionKind action)
    {
        switch (action)
        {
            case AccessibilityActionKind.Invoke: return "click";
            case AccessibilityActionKind.Focus: return "focus";
            case AccessibilityActionKind.Toggle: return "toggle";
            case AccessibilityActionKind.SetValue: return "set value";
            case AccessibilityActionKind.Increment: return "increment";
            case AccessibilityActionKind.Decrement: return "decrement";
            case AccessibilityActionKind.ScrollIntoView: return "scroll into view";
            case AccessibilityActionKind.Expand: return "expand";
            case AccessibilityActionKind.Collapse: return "collapse";
            default: return "action";
        }
    }

    public static AccessibilityActionKind? ActionAt(AccessibilityNodeSnapshot? node, int index)
    {
        var actions = node?.Actions;
        if (actions is null || index < 0 || index >= actions.Count) return null;
        return actions[index];
    }

    /// <summary>节点暴露的 AT-SPI 接口名（Accessible 总是有；root 额外有 Application）。</summary>
    public static IReadOnlyList<string> Interfaces(AccessibilityNodeSnapshot? node, bool isRoot, string? role)
    {
        var result = new List<string> { X11AccessibilityInterfaces.Accessible };
        if (isRoot) result.Add(X11AccessibilityInterfaces.Application);
        result.Add(X11AccessibilityInterfaces.Component);
        if (node is not null)
        {
            if (node.Actions is { Count: > 0 }) result.Add(X11AccessibilityInterfaces.Action);
            if (IsValueRole(role) || (node.Value is not null && IsRangeRole(role)))
                result.Add(X11AccessibilityInterfaces.Value);
            if (node.Text is not null)
            {
                result.Add(X11AccessibilityInterfaces.Text);
                if (!HasState(node, "readonly"))
                    result.Add(X11AccessibilityInterfaces.EditableText);
            }
        }
        return result;
    }

    /// <summary>ARIA 关系 → AT-SPI 关系；只保留目标 id 列表里实际存在的节点。</summary>
    public static IReadOnlyList<X11AccessibilityRelation> Relations(AccessibilityNodeSnapshot? node)
    {
        var result = new List<X11AccessibilityRelation>();
        if (node is null) return result;
        AddRelation(result, X11AccessibilityRelations.LabelledBy, node.LabelledBy);
        AddRelation(result, X11AccessibilityRelations.DescribedBy, node.DescribedBy);
        AddRelation(result, X11AccessibilityRelations.ControllerFor, node.Controls);
        return result;
    }

    static void AddRelation(List<X11AccessibilityRelation> list, int type, IReadOnlyList<string>? targets)
    {
        if (targets is null || targets.Count == 0) return;
        var values = new List<string>(targets.Count);
        for (int i = 0; i < targets.Count; i++)
            if (!string.IsNullOrEmpty(targets[i])) values.Add(targets[i]);
        if (values.Count > 0) list.Add(new X11AccessibilityRelation(type, values));
    }

    /// <summary>GetAttributes 返回的键值对（role / level / posinset / setsize / live / toolkit 等）。</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Attributes(AccessibilityNodeSnapshot? node)
    {
        var result = new List<KeyValuePair<string, string>>();
        if (node is null) return result;
        result.Add(new KeyValuePair<string, string>("toolkit", "AwAUI"));
        if (!string.IsNullOrEmpty(node.Role))
            result.Add(new KeyValuePair<string, string>("xml-roles", node.Role));
        if (node.HeadingLevel is int level)
            result.Add(new KeyValuePair<string, string>("level", level.ToString(CultureInfo.InvariantCulture)));
        if (node.PosInSet is int position)
            result.Add(new KeyValuePair<string, string>("posinset", position.ToString(CultureInfo.InvariantCulture)));
        if (node.SetSize is int size)
            result.Add(new KeyValuePair<string, string>("setsize", size.ToString(CultureInfo.InvariantCulture)));
        if (node.LiveRegion != AccessibilityPoliteness.Off)
            result.Add(new KeyValuePair<string, string>("live",
                node.LiveRegion == AccessibilityPoliteness.Assertive ? "assertive" : "polite"));
        if (!string.IsNullOrEmpty(node.Id))
            result.Add(new KeyValuePair<string, string>("id", node.Id));
        if (node.Description is { Length: > 0 })
            result.Add(new KeyValuePair<string, string>("description", node.Description));
        return result;
    }

    /// <summary>可编辑文本或普通值。</summary>
    public static string TextValue(AccessibilityNodeSnapshot? node) => node?.Text?.Value ?? node?.Value ?? "";

    /// <summary>节点数值（无法解析时为 null）。</summary>
    public static double? Number(AccessibilityNodeSnapshot? node)
    {
        string? value = node?.Value;
        if (string.IsNullOrEmpty(value)) return null;
        string trimmed = value!.Trim();
        if (trimmed.EndsWith("%", StringComparison.Ordinal)) trimmed = trimmed.Substring(0, trimmed.Length - 1).Trim();
        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
            ? parsed
            : (double?)null;
    }

    static bool Contains(string[] values, string? value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        for (int i = 0; i < values.Length; i++)
            if (string.Equals(values[i], value, StringComparison.Ordinal)) return true;
        return false;
    }
}
