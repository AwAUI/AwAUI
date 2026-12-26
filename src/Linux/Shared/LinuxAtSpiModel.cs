using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using AwAUI.Platform;

namespace AwAUI.Linux.Shared;

// Linux AT-SPI2 的纯逻辑模型（X11 / Wayland 无障碍桥共用，design/10「Linux AT-SPI2」）：
// 对象路径、ARIA → AT-SPI 角色 / 状态 / 动作 / 接口 / 关系映射、快照差分事件与事件信号体。
// 不依赖原生 API；坐标换算在 LinuxAtSpiGeometry（X11 有全局坐标，Wayland 没有），内省 XML 在 LinuxAtSpiIntrospection。

/// <summary>
/// AT-SPI2 可访问对象路径：<c>/org/a11y/atspi/accessible/&lt;稳定 id&gt;</c>。应用对象（ROLE_APPLICATION）固定为
/// <c>.../root</c>，它唯一的子项——窗口（快照根，ROLE_FRAME）——固定为 <c>.../window</c>；其他 id 以段前缀
/// <c>n</c> + 可逆转义编码（仅 A-Za-z0-9 原样保留，其余 UTF-8 字节写成 <c>_xx</c>），因此任何 ARIA id
/// 都能成为合法且不冲突的对象路径。
/// </summary>
internal static class LinuxAtSpiPaths
{
    public const string Prefix = "/org/a11y/atspi/accessible/";
    /// <summary>应用对象（<see cref="LinuxAtSpiApplicationObject"/>）：注册表桌面的子项。</summary>
    public const string Root = "/org/a11y/atspi/accessible/root";

    /// <summary>窗口：快照根节点，应用对象唯一的子项。</summary>
    public const string Window = "/org/a11y/atspi/accessible/window";

    /// <summary>org.a11y.atspi.Cache 的固定对象路径（libatspi 发现应用后立即调用其 GetItems）。</summary>
    public const string Cache = "/org/a11y/atspi/cache";
    const char NodeMarker = 'n';

    /// <summary>快照根节点（窗口）用 <see cref="Window"/>，其余节点用带 <c>n</c> 前缀的编码路径。</summary>
    public static string ForNode(string? id, string? rootId)
    {
        if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(rootId)
            && string.Equals(id, rootId, StringComparison.Ordinal))
            return Window;
        return Prefix + NodeMarker + EncodeId(id ?? "");
    }

    /// <summary>把任意 id 编码为一个对象路径段（非空，只含 [A-Za-z0-9_]）。</summary>
    public static string EncodeId(string id)
    {
        if (id is null) throw new ArgumentNullException(nameof(id));
        if (id.Length == 0) return "_";
        byte[] bytes = Encoding.UTF8.GetBytes(id);
        var sb = new StringBuilder(bytes.Length);
        for (int i = 0; i < bytes.Length; i++)
        {
            byte b = bytes[i];
            if (b >= (byte)'a' && b <= (byte)'z' || b >= (byte)'A' && b <= (byte)'Z'
                || b >= (byte)'0' && b <= (byte)'9')
            {
                sb.Append((char)b);
            }
            else
            {
                sb.Append('_');
                sb.Append("0123456789abcdef"[b >> 4]);
                sb.Append("0123456789abcdef"[b & 0xF]);
            }
        }
        return sb.ToString();
    }

    /// <summary>还原 <see cref="EncodeId"/> 的结果。格式不合法时返回 false。</summary>
    public static bool TryDecodeId(string encoded, out string? id)
    {
        id = null;
        if (string.IsNullOrEmpty(encoded)) return false;
        if (encoded == "_") { id = ""; return true; }
        var bytes = new List<byte>(encoded.Length);
        for (int i = 0; i < encoded.Length; i++)
        {
            char c = encoded[i];
            if (c == '_')
            {
                if (i + 2 >= encoded.Length) return false;
                int hi = HexValue(encoded[i + 1]);
                int lo = HexValue(encoded[i + 2]);
                if (hi < 0 || lo < 0) return false;
                bytes.Add((byte)((hi << 4) | lo));
                i += 2;
            }
            else if (c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9')
            {
                bytes.Add((byte)c);
            }
            else
            {
                return false;
            }
        }
        id = Encoding.UTF8.GetString(bytes.ToArray());
        return true;
    }

    /// <summary>对象路径 → 节点 id；窗口路径返回 <paramref name="rootId"/>（可能为 null），应用对象路径不是节点。</summary>
    public static bool TryGetNodeId(string path, string? rootId, out string? id)
    {
        id = null;
        if (string.IsNullOrEmpty(path)) return false;
        // 应用对象（Root）不是快照节点；快照根是窗口
        if (string.Equals(path, Window, StringComparison.Ordinal))
        {
            id = rootId;
            return rootId is not null;
        }
        if (!path!.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        string segment = path.Substring(Prefix.Length);
        if (segment.Length < 2 || segment[0] != NodeMarker) return false;
        return TryDecodeId(segment.Substring(1), out id);
    }

    static int HexValue(char c)
    {
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'a' && c <= 'f') return c - 'a' + 10;
        if (c >= 'A' && c <= 'F') return c - 'A' + 10;
        return -1;
    }
}

// 纯逻辑：ARIA 语义快照 → AT-SPI2 的角色枚举、64 位状态位域（两个 uint32）、动作、接口与关系。
// 不依赖 D-Bus 或原生 API，单测直接传入假快照。

/// <summary>AT-SPI2 <c>AtspiStateType</c> 的位序号（共 64 位，低 32 位在前）。</summary>
internal static class LinuxAtSpiStates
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
internal struct LinuxAtSpiStateSet : IEquatable<LinuxAtSpiStateSet>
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

    public bool Equals(LinuxAtSpiStateSet other) => Lo == other.Lo && Hi == other.Hi;

    public override bool Equals(object? obj) => obj is LinuxAtSpiStateSet other && Equals(other);

    public override int GetHashCode() => unchecked((int)(Lo ^ (Lo >> 16) ^ Hi * 31));

    public static bool operator ==(LinuxAtSpiStateSet a, LinuxAtSpiStateSet b) => a.Equals(b);

    public static bool operator !=(LinuxAtSpiStateSet a, LinuxAtSpiStateSet b) => !a.Equals(b);
}

/// <summary>AT-SPI2 角色枚举值（<c>AtspiRole</c>）。</summary>
internal static class LinuxAtSpiRoles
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
    public const int PasswordText = 40;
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
    public const int Application = 75;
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
internal static class LinuxAtSpiRelations
{
    public const int ControllerFor = 3;
    public const int LabelledBy = 2;
    public const int DescriptionFor = 17;
    public const int DescribedBy = 18;
}

/// <summary>一条 ARIA 关系映射到 AT-SPI 关系（类型 + 目标节点 id）。</summary>
internal sealed class LinuxAtSpiRelation
{
    public LinuxAtSpiRelation(int type, IReadOnlyList<string> targets)
    {
        Type = type;
        Targets = targets;
    }

    public int Type { get; }

    public IReadOnlyList<string> Targets { get; }
}

/// <summary>AT-SPI2 与 D-Bus 的标准接口名。</summary>
internal static class LinuxAtSpiInterfaces
{
    public const string Accessible = "org.a11y.atspi.Accessible";
    public const string Application = "org.a11y.atspi.Application";
    public const string Component = "org.a11y.atspi.Component";
    public const string Action = "org.a11y.atspi.Action";
    public const string Value = "org.a11y.atspi.Value";
    public const string Text = "org.a11y.atspi.Text";
    public const string EditableText = "org.a11y.atspi.EditableText";
    public const string Cache = "org.a11y.atspi.Cache";
    public const string Properties = "org.freedesktop.DBus.Properties";
    public const string Introspectable = "org.freedesktop.DBus.Introspectable";
    public const string Peer = "org.freedesktop.DBus.Peer";
    public const string Registry = "org.a11y.atspi.Registry";
    public const string Socket = "org.a11y.atspi.Socket";
    public const string EventObject = "org.a11y.atspi.Event.Object";
    public const string EventFocus = "org.a11y.atspi.Event.Focus";
    public const string EventWindow = "org.a11y.atspi.Event.Window";
}

/// <summary>
/// ARIA 角色 / 状态 / 动作 / 接口 → AT-SPI2 的映射。所有规则都是纯函数。
/// </summary>
internal static class LinuxAtSpiMapping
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
            case "root": case "application": return LinuxAtSpiRoles.Frame;
            case "button": case "summary": return LinuxAtSpiRoles.PushButton;
            case "link": return LinuxAtSpiRoles.Link;
            case "checkbox": case "switch": return LinuxAtSpiRoles.CheckBox;
            case "radio": return LinuxAtSpiRoles.RadioButton;
            case "textbox": case "searchbox": case "textarea": case "edit": return LinuxAtSpiRoles.Text;
            case "combobox": return LinuxAtSpiRoles.ComboBox;
            case "list": case "listbox": return LinuxAtSpiRoles.List;
            case "listitem": case "option": return LinuxAtSpiRoles.ListItem;
            case "tab": return LinuxAtSpiRoles.PageTab;
            case "tablist": return LinuxAtSpiRoles.PageTabList;
            case "menu": return LinuxAtSpiRoles.Menu;
            case "menubar": return LinuxAtSpiRoles.MenuBar;
            case "menuitem": return LinuxAtSpiRoles.MenuItem;
            case "menuitemcheckbox": return LinuxAtSpiRoles.CheckMenuItem;
            case "menuitemradio": return LinuxAtSpiRoles.RadioMenuItem;
            case "tree": return LinuxAtSpiRoles.Tree;
            case "treeitem": return LinuxAtSpiRoles.TreeItem;
            case "slider": return LinuxAtSpiRoles.Slider;
            case "spinbutton": return LinuxAtSpiRoles.SpinButton;
            case "progressbar": return LinuxAtSpiRoles.ProgressBar;
            case "meter": return LinuxAtSpiRoles.ProgressBar;
            case "scrollbar": return LinuxAtSpiRoles.ScrollBar;
            case "heading": return LinuxAtSpiRoles.Heading;
            case "text": case "statictext": case "label": case "paragraph": case "code": case "emphasis":
            case "strong": case "time": return LinuxAtSpiRoles.Static;
            case "img": case "image": case "figure": return LinuxAtSpiRoles.Image;
            case "dialog": case "alertdialog": return LinuxAtSpiRoles.Dialog;
            case "alert": return LinuxAtSpiRoles.Alert;
            case "table": return LinuxAtSpiRoles.Table;
            case "grid": case "treegrid": case "spreadsheet": return LinuxAtSpiRoles.TreeTable;
            case "row": return LinuxAtSpiRoles.TableRow;
            case "cell": case "gridcell": case "dataitem": return LinuxAtSpiRoles.TableCell;
            case "columnheader": return LinuxAtSpiRoles.ColumnHeader;
            case "rowheader": return LinuxAtSpiRoles.RowHeader;
            case "separator": case "hr": return LinuxAtSpiRoles.Separator;
            case "tooltip": return LinuxAtSpiRoles.ToolTip;
            case "toolbar": return LinuxAtSpiRoles.ToolBar;
            case "document": return LinuxAtSpiRoles.DocumentFrame;
            case "statusbar": case "status": return LinuxAtSpiRoles.StatusBar;
            case "log": return LinuxAtSpiRoles.Log;
            case "marquee": return LinuxAtSpiRoles.Marquee;
            case "timer": return LinuxAtSpiRoles.Timer;
            case "form": return LinuxAtSpiRoles.Form;
            case "navigation": case "main": case "banner": case "contentinfo": case "complementary":
            case "aside": case "article": case "region": case "search": return LinuxAtSpiRoles.Landmark;
            case "group": case "radiogroup": return LinuxAtSpiRoles.Panel;
            case "presentation": case "none": case "generic": return LinuxAtSpiRoles.Panel;
            default: return LinuxAtSpiRoles.Unknown;
        }
    }

    public static int Role(AccessibilityNodeSnapshot? node, bool isRoot = false)
    {
        if (isRoot) return LinuxAtSpiRoles.Frame;
        if (HasState(node, "password")) return LinuxAtSpiRoles.PasswordText;
        return Role(node?.Role);
    }

    public static string RoleName(AccessibilityNodeSnapshot node) => LinuxAtSpiRoles.Name(Role(node));

    public static bool HasState(AccessibilityNodeSnapshot? node, string state)
    {
        var states = node?.States;
        if (states is null) return false;
        for (int i = 0; i < states.Count; i++)
            if (string.Equals(states[i], state, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static bool HasAction(AccessibilityNodeSnapshot? node, AccessibilityActionKind action)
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
    public static LinuxAtSpiStateSet States(AccessibilityNodeSnapshot? node)
    {
        var set = default(LinuxAtSpiStateSet);
        if (node is null) return set;
        string role = (node.Role ?? "").ToLowerInvariant();
        bool hidden = HasState(node, "hidden");
        bool disabled = HasState(node, "disabled");
        bool focused = HasState(node, "focused");
        bool readOnly = HasState(node, "readonly");

        bool showing = !hidden && !node.IsOffscreen
            && (node.VisibleBounds is not { } visibleBounds || (visibleBounds.IsFinite && visibleBounds.Width > 0 && visibleBounds.Height > 0));
        set.Set(LinuxAtSpiStates.Enabled, !disabled);
        set.Set(LinuxAtSpiStates.Sensitive, !disabled);
        set.Set(LinuxAtSpiStates.Showing, showing);
        set.Set(LinuxAtSpiStates.Visible, !hidden);
        set.Set(LinuxAtSpiStates.Active, !hidden && (focused || HasState(node, "active")));
        set.Set(LinuxAtSpiStates.Armed, HasState(node, "armed"));
        set.Set(LinuxAtSpiStates.Busy, HasState(node, "busy"));
        set.Set(LinuxAtSpiStates.Modal, HasState(node, "modal"));
        set.Set(LinuxAtSpiStates.Multiselectable, HasState(node, "multiselectable"));
        set.Set(LinuxAtSpiStates.Horizontal, HasState(node, "horizontal"));
        set.Set(LinuxAtSpiStates.Vertical, HasState(node, "vertical"));
        set.Set(LinuxAtSpiStates.Required, HasState(node, "required") || HasState(node, "aria-required"));
        set.Set(LinuxAtSpiStates.InvalidEntry, HasState(node, "invalid"));
        set.Set(LinuxAtSpiStates.IsDefault, HasState(node, "default"));
        set.Set(LinuxAtSpiStates.Visited, HasState(node, "visited"));
        set.Set(LinuxAtSpiStates.Checkable,
            HasState(node, "checkable") || HasState(node, "checked") || HasState(node, "mixed")
            || IsCheckableRole(role) || HasAction(node, AccessibilityActionKind.Toggle));
        set.Set(LinuxAtSpiStates.HasPopup, HasState(node, "haspopup"));
        set.Set(LinuxAtSpiStates.Iconified, HasState(node, "iconified"));
        set.Set(LinuxAtSpiStates.Resizable, HasState(node, "resizable"));
        set.Set(LinuxAtSpiStates.Transient, HasState(node, "transient"));
        set.Set(LinuxAtSpiStates.Stale, HasState(node, "stale"));

        set.Set(LinuxAtSpiStates.Focusable,
            HasState(node, "focusable") || HasAction(node, AccessibilityActionKind.Focus) || IsInteractiveRole(role));
        set.Set(LinuxAtSpiStates.Focused, focused && !disabled && !hidden);

        bool checkedState = HasState(node, "checked");
        bool mixed = HasState(node, "mixed");
        set.Set(LinuxAtSpiStates.Checked, checkedState);
        set.Set(LinuxAtSpiStates.Indeterminate, mixed);
        set.Set(LinuxAtSpiStates.Pressed, HasState(node, "pressed"));

        bool selected = HasState(node, "selected");
        set.Set(LinuxAtSpiStates.Selected, selected);
        set.Set(LinuxAtSpiStates.Selectable, selected || IsItemRole(role));

        bool expanded = HasState(node, "expanded");
        bool collapsed = HasState(node, "collapsed");
        bool expandable = expanded || collapsed
            || HasAction(node, AccessibilityActionKind.Expand) || HasAction(node, AccessibilityActionKind.Collapse);
        set.Set(LinuxAtSpiStates.Expanded, expanded);
        set.Set(LinuxAtSpiStates.Collapsed, collapsed || (expandable && !expanded));
        set.Set(LinuxAtSpiStates.Expandable, expandable);

        bool text = node.Text is not null;
        set.Set(LinuxAtSpiStates.SelectableText, text);
        set.Set(LinuxAtSpiStates.Editable,
            text && !readOnly && (HasAction(node, AccessibilityActionKind.SetValue) || IsTextRole(role)));
        set.Set(LinuxAtSpiStates.ReadOnly, readOnly);
        if (text)
        {
            bool multiLine = role == "textarea" || (node.Text!.Value.IndexOf('\n') >= 0);
            set.Set(LinuxAtSpiStates.MultiLine, multiLine);
            set.Set(LinuxAtSpiStates.SingleLine, !multiLine);
        }
        return set;
    }

    /// <summary>
    /// 窗口（快照根）的状态：节点自身的状态，没有快照时按可见、可用处理；ACTIVE 只跟随平台窗口是否为活动窗口
    /// （Orca 用它找活动窗口），不受内部焦点影响。
    /// </summary>
    public static LinuxAtSpiStateSet WindowStates(AccessibilityNodeSnapshot? node, bool windowActive)
    {
        var set = States(node);
        if (node is null)
        {
            set.Set(LinuxAtSpiStates.Enabled);
            set.Set(LinuxAtSpiStates.Sensitive);
            set.Set(LinuxAtSpiStates.Showing);
            set.Set(LinuxAtSpiStates.Visible);
        }
        set.Set(LinuxAtSpiStates.Active, windowActive);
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

    /// <summary>节点暴露的 AT-SPI 接口名，角色取自节点本身。</summary>
    public static IReadOnlyList<string> Interfaces(AccessibilityNodeSnapshot? node) => Interfaces(node, node?.Role);

    /// <summary>
    /// 节点暴露的 AT-SPI 接口名（Accessible 与 Component 总是有）。角色名不区分大小写。
    /// Application 只属于应用对象（<see cref="LinuxAtSpiApplicationObject"/>），窗口与其他节点都没有。
    /// </summary>
    public static IReadOnlyList<string> Interfaces(AccessibilityNodeSnapshot? node, string? role)
    {
        role = role?.ToLowerInvariant();
        var result = new List<string> { LinuxAtSpiInterfaces.Accessible };
        result.Add(LinuxAtSpiInterfaces.Component);
        if (node is not null)
        {
            if (node.Actions is { Count: > 0 }) result.Add(LinuxAtSpiInterfaces.Action);
            if (IsValueRole(role) || (node.Value is not null && IsRangeRole(role)))
                result.Add(LinuxAtSpiInterfaces.Value);
            if (node.Text is not null)
            {
                result.Add(LinuxAtSpiInterfaces.Text);
                if (!HasState(node, "readonly"))
                    result.Add(LinuxAtSpiInterfaces.EditableText);
            }
        }
        return result;
    }

    /// <summary>ARIA 关系 → AT-SPI 关系；只保留目标 id 列表里实际存在的节点。</summary>
    public static IReadOnlyList<LinuxAtSpiRelation> Relations(AccessibilityNodeSnapshot? node)
    {
        var result = new List<LinuxAtSpiRelation>();
        if (node is null) return result;
        AddRelation(result, LinuxAtSpiRelations.LabelledBy, node.LabelledBy);
        AddRelation(result, LinuxAtSpiRelations.DescribedBy, node.DescribedBy);
        AddRelation(result, LinuxAtSpiRelations.ControllerFor, node.Controls);
        return result;
    }

    static void AddRelation(List<LinuxAtSpiRelation> list, int type, IReadOnlyList<string>? targets)
    {
        if (targets is null || targets.Count == 0) return;
        var values = new List<string>(targets.Count);
        for (int i = 0; i < targets.Count; i++)
            if (!string.IsNullOrEmpty(targets[i])) values.Add(targets[i]);
        if (values.Count > 0) list.Add(new LinuxAtSpiRelation(type, values));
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

    // 以下 Text / EditableText 偏移都是码位（AT-SPI 的“字符”），快照里的 UTF-16 下标经 LinuxAtSpiText 换算。

    /// <summary>Text.CharacterCount：文本的码位数。</summary>
    public static int CharacterCount(AccessibilityNodeSnapshot? node) => LinuxAtSpiText.Length(TextValue(node));

    /// <summary>
    /// Text.GetText 的切片：<paramref name="endOffset"/> 为 -1（或越界）表示到末尾；偏移按码位，越界时收敛到文本范围。
    /// </summary>
    public static string SliceText(AccessibilityNodeSnapshot? node, int startOffset, int endOffset) =>
        LinuxAtSpiText.Slice(TextValue(node), startOffset, endOffset);

    /// <summary>Text.GetCharacterAtOffset：码位偏移处的码位（代理对返回完整码位），越界为 -1。</summary>
    public static int CharacterAt(string text, int offset) => LinuxAtSpiText.CharacterAt(text, offset);

    /// <summary>选区起点（码位，收敛到文本范围）；没有文本时为 0。</summary>
    public static int SelectionStart(AccessibilityNodeSnapshot? node) =>
        node?.Text is AccessibilityTextSnapshot text ? LinuxAtSpiText.ToCodePoints(text.Value, text.SelectionStart) : 0;

    /// <summary>选区终点（码位，不小于起点、收敛到文本范围）；没有文本时为 0。</summary>
    public static int SelectionEnd(AccessibilityNodeSnapshot? node) =>
        node?.Text is AccessibilityTextSnapshot text
            ? Math.Max(SelectionStart(node), LinuxAtSpiText.ToCodePoints(text.Value, text.SelectionEnd))
            : 0;

    /// <summary>选区长度（码位）。</summary>
    public static int SelectionLength(AccessibilityNodeSnapshot? node) => SelectionEnd(node) - SelectionStart(node);

    /// <summary>光标偏移（码位；选区焦点端，收敛到文本范围）。</summary>
    public static int CaretOffset(AccessibilityNodeSnapshot? node) =>
        node?.Text is AccessibilityTextSnapshot text ? LinuxAtSpiText.ToCodePoints(text.Value, text.SelectionFocus) : 0;

    /// <summary>EditableText.InsertText 之后的完整文本（码位偏移，收敛到文本范围）。</summary>
    public static string InsertText(string current, int offset, string inserted)
    {
        int at = LinuxAtSpiText.ToUtf16(current, offset);
        return current.Substring(0, at) + inserted + current.Substring(at);
    }

    /// <summary>EditableText.DeleteText 之后的完整文本（码位区间，收敛到文本范围）。</summary>
    public static string DeleteText(string current, int start, int end)
    {
        int from = LinuxAtSpiText.ToUtf16(current, start);
        int to = Math.Max(from, LinuxAtSpiText.ToUtf16(current, end));
        return current.Remove(from, to - from);
    }

    /// <summary>进程区域设置（<c>LC_ALL</c>，否则 <c>LANG</c>）；Accessible.Locale 与 Application.GetLocale 共用。</summary>
    public static string Locale(Func<string, string?>? envReader = null)
    {
        envReader ??= Environment.GetEnvironmentVariable;
        string? value = envReader("LC_ALL");
        if (string.IsNullOrEmpty(value)) value = envReader("LANG");
        return value ?? "";
    }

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

/// <summary>Properties.Set 解析出的一次合法写入。</summary>
internal enum LinuxAtSpiPropertyWriteKind
{
    /// <summary>注册器写入 <c>Application.Id</c>（<see cref="LinuxAtSpiPropertyWrite.ApplicationId"/>）。</summary>
    ApplicationId,

    /// <summary>辅助技术写入 <c>Value.CurrentValue</c>（<see cref="LinuxAtSpiPropertyWrite.Value"/> 为不变区域格式的数值）。</summary>
    CurrentValue,
}

internal readonly record struct LinuxAtSpiPropertyWrite(LinuxAtSpiPropertyWriteKind Kind, int ApplicationId, string Value);

/// <summary>
/// AT-SPI 对象在 <c>org.freedesktop.DBus.Properties</c> 上暴露的属性（Get / GetAll / Set）。
/// 纯函数；父引用与注册器分配的应用 id 由各桥传入。属性名与类型对应 <see cref="LinuxAtSpiIntrospection"/> 的 XML。
/// </summary>
internal static class LinuxAtSpiProperties
{
    static readonly string[] s_accessible =
    {
        "version", "Name", "Description", "Parent", "ChildCount", "Locale", "AccessibleId", "HelpText",
    };

    static readonly string[] s_application =
    {
        "ToolkitName", "ToolkitVersion", "Version", "AtspiVersion", "InterfaceVersion", "Id",
    };

    static readonly string[] s_action = { "version", "NActions" };

    static readonly string[] s_value =
    {
        "version", "CurrentValue", "MinimumValue", "MaximumValue", "MinimumIncrement", "Text",
    };

    static readonly string[] s_text = { "version", "CaretOffset", "CharacterCount" };

    static readonly string[] s_editableText = { "version" };

    /// <summary>GetAll 按此顺序列出某接口的属性。</summary>
    public static IReadOnlyList<string> Names(string iface)
    {
        switch (iface)
        {
            case LinuxAtSpiInterfaces.Accessible: return s_accessible;
            case LinuxAtSpiInterfaces.Application: return s_application;
            case LinuxAtSpiInterfaces.Action: return s_action;
            case LinuxAtSpiInterfaces.Value: return s_value;
            case LinuxAtSpiInterfaces.Text: return s_text;
            case LinuxAtSpiInterfaces.EditableText: return s_editableText;
            default: return Array.Empty<string>();
        }
    }

    /// <summary>读取一个属性值；接口或属性未知时返回 false。</summary>
    public static bool TryGet(string iface, string property, AccessibilityNodeSnapshot? node, bool isRoot,
        int applicationId, Func<LinuxDBusValue> parentReference, out LinuxDBusValue? value) =>
        TryGet(iface, property, node, isRoot, null, applicationId, parentReference, out value);

    /// <summary>
    /// 读取一个属性值；接口或属性未知时返回 false。<paramref name="isRoot"/> 表示窗口（快照根），
    /// 它没有可访问名称时用 <paramref name="rootName"/>（窗口标题），再退回 "AwAUI"。
    /// </summary>
    public static bool TryGet(string iface, string property, AccessibilityNodeSnapshot? node, bool isRoot, string? rootName,
        int applicationId, Func<LinuxDBusValue> parentReference, out LinuxDBusValue? value)
    {
        value = null;
        // 每个接口的 version 属性（Atspi 接口版本）；桥实现的是第一版。
        if (property == "version" && (iface == LinuxAtSpiInterfaces.Accessible
            || iface == LinuxAtSpiInterfaces.Action
            || iface == LinuxAtSpiInterfaces.Value
            || iface == LinuxAtSpiInterfaces.Text
            || iface == LinuxAtSpiInterfaces.EditableText))
        {
            value = LinuxDBusValue.UInt32(1);
            return true;
        }
        switch (iface)
        {
            case LinuxAtSpiInterfaces.Accessible:
                switch (property)
                {
                    case "Name": value = LinuxDBusValue.String(node?.Name ?? (isRoot ? RootName(rootName) : "")); return true;
                    case "Description": value = LinuxDBusValue.String(node?.Description ?? ""); return true;
                    case "Parent": value = parentReference(); return true;
                    case "ChildCount": value = LinuxDBusValue.Int32(node?.ChildIds.Count ?? 0); return true;
                    case "Locale": value = LinuxDBusValue.String(LinuxAtSpiMapping.Locale()); return true;
                    case "AccessibleId": value = LinuxDBusValue.String(node?.Id ?? (isRoot ? "root" : "")); return true;
                    case "HelpText": value = LinuxDBusValue.String(node?.Description ?? ""); return true;
                }
                return false;
            case LinuxAtSpiInterfaces.Application:
                switch (property)
                {
                    case "ToolkitName": value = LinuxDBusValue.String("AwAUI"); return true;
                    case "ToolkitVersion":
                    case "Version": value = LinuxDBusValue.String("0.1.0"); return true;
                    case "AtspiVersion": value = LinuxDBusValue.String("2.1"); return true;
                    case "InterfaceVersion": value = LinuxDBusValue.UInt32(1); return true;
                    case "Id": value = LinuxDBusValue.Int32(applicationId); return true;
                }
                return false;
            case LinuxAtSpiInterfaces.Action:
                if (property != "NActions") return false;
                value = LinuxDBusValue.Int32(node?.Actions.Count ?? 0);
                return true;
            case LinuxAtSpiInterfaces.Value:
            {
                double number = LinuxAtSpiMapping.Number(node) ?? 0;
                switch (property)
                {
                    case "CurrentValue": value = LinuxDBusValue.Double(number); return true;
                    case "MinimumValue": value = LinuxDBusValue.Double(0); return true;
                    case "MaximumValue": value = LinuxDBusValue.Double(100); return true;
                    case "MinimumIncrement": value = LinuxDBusValue.Double(1); return true;
                    case "Text": value = LinuxDBusValue.String(LinuxAtSpiMapping.TextValue(node)); return true;
                }
                return false;
            }
            case LinuxAtSpiInterfaces.Text:
                switch (property)
                {
                    case "CaretOffset": value = LinuxDBusValue.Int32(LinuxAtSpiMapping.CaretOffset(node)); return true;
                    case "CharacterCount": value = LinuxDBusValue.Int32(LinuxAtSpiMapping.CharacterCount(node)); return true;
                }
                return false;
            default:
                return false;
        }
    }

    static string RootName(string? rootName) => string.IsNullOrEmpty(rootName) ? "AwAUI" : rootName!;

    /// <summary>GetAll 的 <c>a{sv}</c> 字典。</summary>
    public static LinuxDBusValue All(string iface, AccessibilityNodeSnapshot? node, bool isRoot, int applicationId,
        Func<LinuxDBusValue> parentReference) => All(iface, node, isRoot, null, applicationId, parentReference);

    /// <summary>GetAll 的 <c>a{sv}</c> 字典；<paramref name="rootName"/> 同 <see cref="TryGet(string, string, AccessibilityNodeSnapshot?, bool, string?, int, Func{LinuxDBusValue}, out LinuxDBusValue?)"/>。</summary>
    public static LinuxDBusValue All(string iface, AccessibilityNodeSnapshot? node, bool isRoot, string? rootName,
        int applicationId, Func<LinuxDBusValue> parentReference)
    {
        var names = Names(iface);
        var entries = new List<LinuxDBusValue>(names.Count);
        for (int i = 0; i < names.Count; i++)
        {
            if (TryGet(iface, names[i], node, isRoot, rootName, applicationId, parentReference, out LinuxDBusValue? value))
                entries.Add(LinuxDBusValue.DictEntry(LinuxDBusValue.String(names[i]), LinuxDBusValue.Variant(value!)));
        }
        return LinuxDBusValue.Array("{sv}", entries);
    }

    /// <summary>
    /// 解析 Properties.Set：只有 <c>Application.Id</c>（int32）与 <c>Value.CurrentValue</c>（double）可写。
    /// 失败时给出 D-Bus 错误名与说明。
    /// </summary>
    public static bool TryParseSet(string iface, string property, LinuxDBusValue variant,
        out LinuxAtSpiPropertyWrite write, out string errorName, out string errorMessage)
    {
        write = default;
        errorName = "";
        errorMessage = "";
        var payload = variant.Inner;
        if (iface == LinuxAtSpiInterfaces.Application && property == "Id")
        {
            if (payload is null || payload.Signature != "i")
            {
                errorName = "org.freedesktop.DBus.Error.InvalidArgs";
                errorMessage = "Application.Id expects an int32.";
                return false;
            }
            write = new LinuxAtSpiPropertyWrite(LinuxAtSpiPropertyWriteKind.ApplicationId, payload.AsInt32(), "");
            return true;
        }
        if (iface == LinuxAtSpiInterfaces.Value && property == "CurrentValue")
        {
            if (payload is null || payload.Signature != "d")
            {
                errorName = "org.freedesktop.DBus.Error.InvalidArgs";
                errorMessage = "Value.CurrentValue expects a double.";
                return false;
            }
            write = new LinuxAtSpiPropertyWrite(LinuxAtSpiPropertyWriteKind.CurrentValue, 0,
                payload.AsDouble().ToString("R", CultureInfo.InvariantCulture));
            return true;
        }
        errorName = "org.freedesktop.DBus.Error.PropertyReadOnly";
        errorMessage = $"Property '{iface}.{property}' is read-only.";
        return false;
    }
}

/// <summary>
/// AT-SPI 应用对象（<see cref="LinuxAtSpiPaths.Root"/>，ROLE_APPLICATION）：注册表桌面的直接子项，唯一的子项是窗口
/// （快照根，<see cref="LinuxAtSpiPaths.Window"/>，ROLE_FRAME）。与 at-spi2-atk / Qt 的层次一致——Orca 把“父对象是
/// application 的对象”当作顶层窗口，用它确定活动窗口、播报窗口标题；窗口本身直接挂在桌面下时 Orca 找不到顶层窗口，
/// 会把获得焦点的控件当成活动窗口。纯逻辑，X11 / Wayland 共用；回复签名由各桥按内省表校验。
/// </summary>
internal static class LinuxAtSpiApplicationObject
{
    static readonly string[] s_interfaces = { LinuxAtSpiInterfaces.Accessible, LinuxAtSpiInterfaces.Application };

    /// <summary>应用名：可执行文件名；经 <c>dotnet app.dll</c> 启动时取入口程序集名；都拿不到时为 "AwAUI"。</summary>
    public static string DefaultName()
    {
        try
        {
            string? path = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(path))
            {
                // Linux 可执行文件没有扩展名：不能用 GetFileNameWithoutExtension（会把 App.Smoke 截成 App）
                string name = System.IO.Path.GetFileName(path);
                if (name.Length > 0 && !string.Equals(name, "dotnet", StringComparison.Ordinal)) return name;
            }
            string? assembly = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name;
            if (!string.IsNullOrEmpty(assembly)) return assembly!;
        }
        catch
        {
            // 拿不到进程信息时用工具包名
        }
        return "AwAUI";
    }

    /// <summary>
    /// 处理发往应用对象的 Accessible / Application / Properties 调用（Introspectable 与 Peer 由桥统一处理）。
    /// <paramref name="hasWindow"/> 为 false（还没有快照）时没有子项；注册表写入的 Application.Id 经
    /// <paramref name="applicationId"/> 带回。
    /// </summary>
    public static LinuxDBusMessage Handle(LinuxDBusMessage call, string uniqueName, string name, bool hasWindow,
        ref int applicationId)
    {
        string iface = call.Interface ?? "";
        string member = call.Member ?? "";
        switch (iface)
        {
            case LinuxAtSpiInterfaces.Accessible:
                return HandleAccessible(call, member, uniqueName, hasWindow);
            case LinuxAtSpiInterfaces.Application:
                return member switch
                {
                    "GetLocale" => LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.String(LinuxAtSpiMapping.Locale())),
                    "GetApplicationBusAddress" => LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.String("")),
                    _ => UnknownMethod(call, iface, member),
                };
            case LinuxAtSpiInterfaces.Properties:
                return HandleProperties(call, member, uniqueName, name, hasWindow, ref applicationId);
            default:
                return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownInterface",
                    $"The application object does not implement '{iface}'.");
        }
    }

    static LinuxDBusMessage HandleAccessible(LinuxDBusMessage call, string member, string uniqueName, bool hasWindow)
    {
        switch (member)
        {
            case "GetChildren":
                return LinuxDBusMessage.MethodReturn(call.Serial, hasWindow
                    ? LinuxDBusValue.Array("(so)", new[] { WindowReference(uniqueName) })
                    : LinuxDBusValue.EmptyArray("(so)"));
            case "GetChildAtIndex":
            {
                bool first = call.Body.Count > 0 && call.Body[0].Signature == "i" && call.Body[0].AsInt32() == 0;
                return LinuxDBusMessage.MethodReturn(call.Serial, first && hasWindow ? WindowReference(uniqueName) : NullReference());
            }
            case "GetIndexInParent":
                // 与 at-spi2-atk 一致：应用根不知道自己在桌面中的位置
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Int32(-1));
            case "GetRole":
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.UInt32(LinuxAtSpiRoles.Application));
            case "GetRoleName":
            case "GetLocalizedRoleName":
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.String(LinuxAtSpiRoles.Name(LinuxAtSpiRoles.Application)));
            case "GetState":
                return LinuxDBusMessage.MethodReturn(call.Serial,
                    LinuxDBusValue.Array("u", new[] { LinuxDBusValue.UInt32(0), LinuxDBusValue.UInt32(0) }));
            case "GetAttributes":
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Array("{ss}", new[]
                {
                    LinuxDBusValue.DictEntry(LinuxDBusValue.String("toolkit"), LinuxDBusValue.String("AwAUI")),
                }));
            case "GetApplication":
                return LinuxDBusMessage.MethodReturn(call.Serial, Reference(uniqueName, LinuxAtSpiPaths.Root));
            case "GetInterfaces":
            {
                var values = new LinuxDBusValue[s_interfaces.Length];
                for (int i = 0; i < values.Length; i++) values[i] = LinuxDBusValue.String(s_interfaces[i]);
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Array("s", values));
            }
            case "GetRelationSet":
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.EmptyArray("(ua(so))"));
            default:
                return UnknownMethod(call, LinuxAtSpiInterfaces.Accessible, member);
        }
    }

    static LinuxDBusMessage HandleProperties(LinuxDBusMessage call, string member, string uniqueName, string name,
        bool hasWindow, ref int applicationId)
    {
        string iface = call.Body.Count > 0 ? call.Body[0].AsString() : "";
        switch (member)
        {
            case "Get" when call.Body.Count >= 2:
            {
                string property = call.Body[1].AsString();
                return TryGet(iface, property, uniqueName, name, hasWindow, applicationId, out LinuxDBusValue? value)
                    ? LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Variant(value!))
                    : LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownProperty",
                        $"Unknown property '{iface}.{property}'.");
            }
            case "GetAll" when call.Body.Count >= 1:
            {
                var entries = new List<LinuxDBusValue>();
                if (iface == LinuxAtSpiInterfaces.Accessible || iface == LinuxAtSpiInterfaces.Application)
                {
                    var names = LinuxAtSpiProperties.Names(iface);
                    for (int i = 0; i < names.Count; i++)
                    {
                        if (TryGet(iface, names[i], uniqueName, name, hasWindow, applicationId, out LinuxDBusValue? value))
                            entries.Add(LinuxDBusValue.DictEntry(LinuxDBusValue.String(names[i]), LinuxDBusValue.Variant(value!)));
                    }
                }
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Array("{sv}", entries));
            }
            case "Set" when call.Body.Count >= 3:
            {
                string property = call.Body[1].AsString();
                if (!LinuxAtSpiProperties.TryParseSet(iface, property, call.Body[2], out var write,
                        out string errorName, out string errorMessage))
                    return LinuxDBusMessage.Error(call.Serial, errorName, errorMessage);
                if (write.Kind != LinuxAtSpiPropertyWriteKind.ApplicationId)
                    return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.PropertyReadOnly",
                        $"Property '{iface}.{property}' is read-only on the application object.");
                applicationId = write.ApplicationId;
                return LinuxDBusMessage.MethodReturn(call.Serial);
            }
            case "Get":
            case "GetAll":
            case "Set":
                return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.InvalidArgs",
                    $"Missing arguments for Properties.{member}.");
            default:
                return UnknownMethod(call, LinuxAtSpiInterfaces.Properties, member);
        }
    }

    static bool TryGet(string iface, string property, string uniqueName, string name, bool hasWindow, int applicationId,
        out LinuxDBusValue? value)
    {
        value = null;
        if (iface == LinuxAtSpiInterfaces.Application)
            return LinuxAtSpiProperties.TryGet(iface, property, null, true, applicationId, RegistryReference, out value);
        if (iface != LinuxAtSpiInterfaces.Accessible) return false;
        switch (property)
        {
            case "version": value = LinuxDBusValue.UInt32(1); return true;
            case "Name": value = LinuxDBusValue.String(name ?? ""); return true;
            case "Description":
            case "AccessibleId":
            case "HelpText": value = LinuxDBusValue.String(""); return true;
            case "Parent": value = RegistryReference(); return true;
            case "ChildCount": value = LinuxDBusValue.Int32(hasWindow ? 1 : 0); return true;
            case "Locale": value = LinuxDBusValue.String(LinuxAtSpiMapping.Locale()); return true;
            default: return false;
        }
    }

    /// <summary>窗口（快照根）的对象引用。</summary>
    public static LinuxDBusValue WindowReference(string uniqueName) => Reference(uniqueName, LinuxAtSpiPaths.Window);

    /// <summary>应用对象的父对象：注册表的桌面根。</summary>
    public static LinuxDBusValue RegistryReference() => Reference(LinuxAtSpiInterfaces.Registry, LinuxAtSpiPaths.Root);

    static LinuxDBusValue NullReference() => Reference("", "/org/a11y/atspi/null");

    static LinuxDBusValue Reference(string bus, string path) =>
        LinuxDBusValue.Struct(LinuxDBusValue.String(bus), LinuxDBusValue.ObjectPath(path));

    static LinuxDBusMessage UnknownMethod(LinuxDBusMessage call, string iface, string member) =>
        LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown {iface} method '{member}'.");
}

/// <summary>一版快照相对上一版产生的一条 AT-SPI 事件（C# 15 封闭继承层次）。</summary>
internal closed record class LinuxAtSpiEvent(string NodeId);

internal sealed record class LinuxAtSpiStateChangedEvent(string NodeId, int StateBit, bool StateValue)
    : LinuxAtSpiEvent(NodeId);

internal sealed record class LinuxAtSpiChildrenChangedEvent(string NodeId, string ChildId, bool Added, int Index)
    : LinuxAtSpiEvent(NodeId);

internal sealed record class LinuxAtSpiPropertyChangedEvent(string NodeId, string Property, string Value)
    : LinuxAtSpiEvent(NodeId);

/// <summary>文本插入（<see cref="Inserted"/> 为 true）或删除：从 <see cref="Index"/>（码位偏移，与 Text 接口一致）起的 <see cref="Text"/>。</summary>
internal sealed record class LinuxAtSpiTextChangedEvent(string NodeId, bool Inserted, int Index, string Text)
    : LinuxAtSpiEvent(NodeId);

/// <summary>光标移动到 <see cref="Index"/>（码位偏移）。</summary>
internal sealed record class LinuxAtSpiTextCaretMovedEvent(string NodeId, int Index)
    : LinuxAtSpiEvent(NodeId);

internal sealed record class LinuxAtSpiFocusEvent(string NodeId)
    : LinuxAtSpiEvent(NodeId);

internal sealed record class LinuxAtSpiAnnouncementEvent(string NodeId, string Value, AccessibilityPoliteness Politeness)
    : LinuxAtSpiEvent(NodeId);

/// <summary>
/// 按 <see cref="AccessibilitySnapshot.Version"/> 比较两版快照，产出 AT-SPI 事件：
/// 结构增删、状态位、名称 / 描述 / 值、文本与光标、焦点、实时区域播报。纯逻辑，单测覆盖。
/// </summary>
internal static class LinuxAtSpiDiff
{
    public static IReadOnlyList<LinuxAtSpiEvent> Compute(AccessibilitySnapshot? previous,
        AccessibilitySnapshot? current)
    {
        var events = new List<LinuxAtSpiEvent>();
        if (current is null) return events;
        if (previous is null || previous.Version == current.Version) return events;

        var before = new Dictionary<string, AccessibilityNodeSnapshot>(StringComparer.Ordinal);
        for (int i = 0; i < previous.Nodes.Count; i++)
            before[previous.Nodes[i].Id] = previous.Nodes[i];
        var after = new Dictionary<string, AccessibilityNodeSnapshot>(StringComparer.Ordinal);
        for (int i = 0; i < current.Nodes.Count; i++)
            after[current.Nodes[i].Id] = current.Nodes[i];

        AddChildrenChanged(events, before, after, added: true);
        AddChildrenChanged(events, before, after, added: false);

        for (int i = 0; i < current.Nodes.Count; i++)
        {
            var node = current.Nodes[i];
            if (!before.TryGetValue(node.Id, out var old))
            {
                AddNewNodeEvents(events, node);
                continue;
            }
            AddStateChanges(events, old, node);
            AddPropertyChanges(events, old, node);
            AddTextEvents(events, old, node);
            AddAnnouncement(events, old, node);
        }
        return events;
    }

    static void AddChildrenChanged(List<LinuxAtSpiEvent> events,
        Dictionary<string, AccessibilityNodeSnapshot> before,
        Dictionary<string, AccessibilityNodeSnapshot> after, bool added)
    {
        var source = added ? after : before;
        foreach (var pair in source)
        {
            if (added ? before.ContainsKey(pair.Key) : after.ContainsKey(pair.Key)) continue;
            var node = pair.Value;
            if (node.ParentId is not string parentId) continue;
            if (added && !before.ContainsKey(parentId)) continue; // 整棵新子树的顶层事件已覆盖
            if (!after.ContainsKey(parentId)) continue;          // 父节点也一起消失：顶层事件已覆盖
            var parent = added ? after[parentId] : before[parentId];
            int index = IndexOf(parent.ChildIds, node.Id);
            if (index < 0) continue;
            events.Add(new LinuxAtSpiChildrenChangedEvent(parentId, node.Id, added, index));
        }
    }

    /// <summary>
    /// 新出现的节点：已聚焦时发焦点事件（如打开对话框后焦点落在新按钮上）；
    /// 带内容的实时区域（如新弹出的 alert / 提示）发播报。
    /// </summary>
    static void AddNewNodeEvents(List<LinuxAtSpiEvent> events, AccessibilityNodeSnapshot node)
    {
        if (LinuxAtSpiMapping.States(node).IsSet(LinuxAtSpiStates.Focused))
            events.Add(new LinuxAtSpiFocusEvent(node.Id));
        if (node.LiveRegion == AccessibilityPoliteness.Off) return;
        string text = node.Name ?? "";
        if (text.Length == 0) text = LinuxAtSpiMapping.TextValue(node);
        if (text.Length > 0) events.Add(new LinuxAtSpiAnnouncementEvent(node.Id, text, node.LiveRegion));
    }

    static void AddStateChanges(List<LinuxAtSpiEvent> events, AccessibilityNodeSnapshot before,
        AccessibilityNodeSnapshot after)
    {
        var oldStates = LinuxAtSpiMapping.States(before);
        var newStates = LinuxAtSpiMapping.States(after);
        if (oldStates == newStates) return;
        for (int bit = 1; bit < 64; bit++)
        {
            if (!LinuxAtSpiStates.IsValid(bit)) continue;
            bool was = oldStates.IsSet(bit);
            bool now = newStates.IsSet(bit);
            if (was == now) continue;
            events.Add(new LinuxAtSpiStateChangedEvent(after.Id, bit, now));
        }
        if (!oldStates.IsSet(LinuxAtSpiStates.Focused) && newStates.IsSet(LinuxAtSpiStates.Focused))
            events.Add(new LinuxAtSpiFocusEvent(after.Id));
    }

    static void AddPropertyChanges(List<LinuxAtSpiEvent> events, AccessibilityNodeSnapshot before,
        AccessibilityNodeSnapshot after)
    {
        if (!string.Equals(before.Name ?? "", after.Name ?? "", StringComparison.Ordinal))
            events.Add(new LinuxAtSpiPropertyChangedEvent(after.Id, "accessible-name", after.Name ?? ""));
        if (!string.Equals(before.Description ?? "", after.Description ?? "", StringComparison.Ordinal))
            events.Add(new LinuxAtSpiPropertyChangedEvent(after.Id, "accessible-description", after.Description ?? ""));
        string oldValue = LinuxAtSpiMapping.TextValue(before);
        string newValue = LinuxAtSpiMapping.TextValue(after);
        if (!string.Equals(oldValue, newValue, StringComparison.Ordinal))
            events.Add(new LinuxAtSpiPropertyChangedEvent(after.Id, "accessible-value", newValue));
    }

    static void AddTextEvents(List<LinuxAtSpiEvent> events, AccessibilityNodeSnapshot before,
        AccessibilityNodeSnapshot after)
    {
        if (after.Text is null) return;
        string oldText = before.Text?.Value ?? "";
        string newText = after.Text.Value;
        if (!string.Equals(oldText, newText, StringComparison.Ordinal))
        {
            // 屏幕阅读器按 insert / delete 播报改动的那一段：先删除旧片段，再插入新片段
            var (start, removed, inserted) = TextEdit(oldText, newText);
            if (removed.Length > 0) events.Add(new LinuxAtSpiTextChangedEvent(after.Id, false, start, removed));
            if (inserted.Length > 0) events.Add(new LinuxAtSpiTextChangedEvent(after.Id, true, start, inserted));
        }
        int oldCaret = CaretOffset(before.Text);
        int newCaret = CaretOffset(after.Text);
        if (oldCaret != newCaret)
            events.Add(new LinuxAtSpiTextCaretMovedEvent(after.Id, newCaret));
    }

    static void AddAnnouncement(List<LinuxAtSpiEvent> events, AccessibilityNodeSnapshot before,
        AccessibilityNodeSnapshot after)
    {
        if (after.LiveRegion == AccessibilityPoliteness.Off) return;
        bool changed = !string.Equals(before.Name ?? "", after.Name ?? "", StringComparison.Ordinal)
            || !string.Equals(LinuxAtSpiMapping.TextValue(before),
                LinuxAtSpiMapping.TextValue(after), StringComparison.Ordinal);
        if (!changed) return;
        string text = after.Name ?? "";
        if (text.Length == 0) text = LinuxAtSpiMapping.TextValue(after);
        if (text.Length == 0) return;
        events.Add(new LinuxAtSpiAnnouncementEvent(after.Id, text, after.LiveRegion));
    }

    /// <summary>
    /// 新旧文本之间被替换的一段：去掉公共前缀与公共后缀（两者不重叠），且不在代理对中间切开。
    /// <c>Start</c> 是码位偏移（AT-SPI 事件的 detail1）；被替换的文本本身是原样的 UTF-16 字符串。
    /// </summary>
    internal static (int Start, string Removed, string Inserted) TextEdit(string oldText, string newText)
    {
        int prefix = 0;
        int maxPrefix = Math.Min(oldText.Length, newText.Length);
        while (prefix < maxPrefix && oldText[prefix] == newText[prefix]) prefix++;
        // 公共前缀以高代理结尾：两边的低代理不同，整个代理对都属于改动
        if (prefix > 0 && char.IsHighSurrogate(oldText[prefix - 1])) prefix--;

        int suffix = 0;
        int maxSuffix = maxPrefix - prefix;
        while (suffix < maxSuffix && oldText[oldText.Length - 1 - suffix] == newText[newText.Length - 1 - suffix]) suffix++;
        // 公共后缀以低代理开头：两边的高代理不同，同理把它划进改动
        if (suffix > 0 && char.IsLowSurrogate(oldText[oldText.Length - suffix])) suffix--;

        return (LinuxAtSpiText.ToCodePoints(oldText, prefix),
            oldText.Substring(prefix, oldText.Length - suffix - prefix),
            newText.Substring(prefix, newText.Length - suffix - prefix));
    }

    static int CaretOffset(AccessibilityTextSnapshot? text) =>
        text is null ? 0 : LinuxAtSpiText.ToCodePoints(text.Value, text.SelectionFocus);

    static int IndexOf(IReadOnlyList<string>? ids, string id)
    {
        if (ids is null) return -1;
        for (int i = 0; i < ids.Count; i++)
            if (string.Equals(ids[i], id, StringComparison.Ordinal)) return i;
        return -1;
    }
}

/// <summary>
/// 差分事件 → AT-SPI 事件信号（纯函数）。信号体 <c>siiva{sv}</c> 依次为：minor（如状态名、<c>add</c>）、
/// detail1、detail2、any_data、属性字典；与 at-spi2-atk 一致，状态值、子项索引、文本 / 光标偏移都放在 detail1，
/// 文本改动的长度放在 detail2（偏移与长度都按码位计）。
/// </summary>
internal static class LinuxAtSpiSignals
{
    public static LinuxDBusMessage Build(LinuxAtSpiEvent evt, string? rootId, string uniqueName)
    {
        string path = LinuxAtSpiPaths.ForNode(evt.NodeId, rootId);
        return evt switch
        {
            LinuxAtSpiFocusEvent => LinuxDBusMessage.Signal(path, LinuxAtSpiInterfaces.EventFocus, "Focus",
                EventBody("", 0, 0, LinuxDBusValue.Variant(LinuxDBusValue.Int32(0)))),
            LinuxAtSpiStateChangedEvent state => Object(path, "StateChanged",
                LinuxAtSpiStates.Name(state.StateBit), state.StateValue ? 1 : 0, 0,
                LinuxDBusValue.Variant(LinuxDBusValue.Int32(state.StateValue ? 1 : 0))),
            LinuxAtSpiChildrenChangedEvent children => Object(path, "ChildrenChanged",
                children.Added ? "add" : "remove", children.Index, 0,
                LinuxDBusValue.Variant(LinuxDBusValue.Struct(
                    LinuxDBusValue.String(uniqueName),
                    LinuxDBusValue.ObjectPath(LinuxAtSpiPaths.ForNode(children.ChildId, rootId))))),
            LinuxAtSpiPropertyChangedEvent prop => Object(path, "PropertyChange", prop.Property, 0, 0,
                LinuxDBusValue.Variant(LinuxDBusValue.String(prop.Value))),
            LinuxAtSpiTextChangedEvent text => Object(path, "TextChanged", text.Inserted ? "insert" : "delete",
                text.Index, LinuxAtSpiText.Length(text.Text), LinuxDBusValue.Variant(LinuxDBusValue.String(text.Text))),
            LinuxAtSpiTextCaretMovedEvent caret => Object(path, "TextCaretMoved", "", caret.Index, 0,
                LinuxDBusValue.Variant(LinuxDBusValue.Int32(0))),
            LinuxAtSpiAnnouncementEvent announce => Object(path, "Announcement",
                announce.Politeness == AccessibilityPoliteness.Assertive ? "assertive" : "polite", 0, 0,
                LinuxDBusValue.Variant(LinuxDBusValue.String(announce.Value))),
        };
    }

    /// <summary>
    /// 窗口激活 / 失活：窗口上的 <c>object:state-changed:active</c> 与 <c>window:activate</c> / <c>window:deactivate</c>
    /// （any_data 为窗口标题，同 at-spi2-atk）。Orca 据此切换活动窗口并播报标题。
    /// </summary>
    public static LinuxDBusMessage[] WindowActivation(bool active, string? title) => new[]
    {
        Object(LinuxAtSpiPaths.Window, "StateChanged", LinuxAtSpiStates.Name(LinuxAtSpiStates.Active), active ? 1 : 0, 0,
            LinuxDBusValue.Variant(LinuxDBusValue.Int32(active ? 1 : 0))),
        LinuxDBusMessage.Signal(LinuxAtSpiPaths.Window, LinuxAtSpiInterfaces.EventWindow, active ? "Activate" : "Deactivate",
            EventBody("", 0, 0, LinuxDBusValue.Variant(LinuxDBusValue.String(title ?? "")))),
    };

    /// <summary>AT-SPI 事件信号体 <c>siiva{sv}</c>。</summary>
    public static LinuxDBusValue[] EventBody(string minor, int detail1, int detail2, LinuxDBusValue anyData) => new[]
    {
        LinuxDBusValue.String(minor),
        LinuxDBusValue.Int32(detail1),
        LinuxDBusValue.Int32(detail2),
        anyData,
        LinuxDBusValue.EmptyArray("{sv}"),
    };

    static LinuxDBusMessage Object(string path, string member, string minor, int detail1, int detail2, LinuxDBusValue anyData) =>
        LinuxDBusMessage.Signal(path, LinuxAtSpiInterfaces.EventObject, member, EventBody(minor, detail1, detail2, anyData));
}
