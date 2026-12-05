using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using AwAUI.Platform;
using AwAUI.Threading;

namespace AwAUI.Wayland;

/// <summary>
/// Stable reversible AT-SPI2 object path encoding: <c>/org/a11y/atspi/accessible/root</c> for the root node
/// and <c>/org/a11y/atspi/accessible/n&lt;encoded&gt;</c> for descendant nodes.
/// </summary>
internal static class WaylandAccessibilityPaths
{
    public const string Prefix = "/org/a11y/atspi/accessible/";
    public const string Root = "/org/a11y/atspi/accessible/root";
    const char NodeMarker = 'n';

    public static string ForNode(string? id, string? rootId)
    {
        if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(rootId)
            && string.Equals(id, rootId, StringComparison.Ordinal))
            return Root;
        return Prefix + NodeMarker + EncodeId(id ?? "");
    }

    public static string EncodeId(string id)
    {
        if (id is null) throw new ArgumentNullException(nameof(id));
        if (id.Length == 0) return "_";
        byte[] bytes = Encoding.UTF8.GetBytes(id);
        var sb = new StringBuilder(bytes.Length);
        for (int i = 0; i < bytes.Length; i++)
        {
            byte b = bytes[i];
            if ((b >= (byte)'a' && b <= (byte)'z') || (b >= (byte)'A' && b <= (byte)'Z') || (b >= (byte)'0' && b <= (byte)'9'))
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
            else if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))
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

    public static bool TryGetNodeId(string path, string? rootId, out string? id)
    {
        id = null;
        if (string.IsNullOrEmpty(path)) return false;
        if (string.Equals(path, Root, StringComparison.Ordinal))
        {
            id = rootId;
            return rootId is not null;
        }
        if (!path.StartsWith(Prefix, StringComparison.Ordinal)) return false;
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

internal static class WaylandAccessibilityStates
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

    public static string Name(int bit) => bit >= 0 && bit < s_names.Length ? s_names[bit] : "invalid";
    public static int Count => s_names.Length;
}

internal struct WaylandAccessibilityStateSet : IEquatable<WaylandAccessibilityStateSet>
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

    public bool Equals(WaylandAccessibilityStateSet other) => Lo == other.Lo && Hi == other.Hi;
    public override bool Equals(object? obj) => obj is WaylandAccessibilityStateSet other && Equals(other);
    public override int GetHashCode() => unchecked((int)(Lo ^ (Hi * 31)));
}

internal static class WaylandAccessibilityRoles
{
    public const int Invalid = 0;
    public const int Alert = 2;
    public const int CheckBox = 7;
    public const int CheckMenuItem = 8;
    public const int ColumnHeader = 10;
    public const int ComboBox = 11;
    public const int Dialog = 16;
    public const int Frame = 23;
    public const int Image = 27;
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
    public const int Text = 61;
    public const int ToggleButton = 62;
    public const int ToolBar = 63;
    public const int ToolTip = 64;
    public const int Tree = 65;
    public const int TreeTable = 66;
    public const int Unknown = 67;
    public const int Window = 69;
    public const int DocumentFrame = 82;
    public const int Heading = 83;
    public const int Form = 87;
    public const int Link = 88;
    public const int TableRow = 90;
    public const int TreeItem = 91;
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
        "log", "marquee", "math", "rating", "timer", "static",
    };

    public static string Name(int role) => role >= 0 && role < s_names.Length ? s_names[role] : "unknown";
}

internal static class WaylandAccessibilityInterfaces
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
}

/// <summary>Pure ARIA → AT-SPI2 mapping functions (roles, states, actions, interfaces, relations, text).</summary>
internal static class WaylandAccessibilityMapping
{
    static readonly string[] s_itemRoles = { "listitem", "option", "tab", "treeitem", "menuitem", "menuitemcheckbox", "menuitemradio", "radio", "row" };
    static readonly string[] s_rangeRoles = { "slider", "spinbutton", "progressbar", "meter", "scrollbar" };
    static readonly string[] s_valueRoles = { "textbox", "searchbox", "combobox", "slider", "spinbutton", "progressbar", "meter", "scrollbar" };
    static readonly string[] s_textRoles = { "textbox", "searchbox", "textarea", "edit", "combobox", "statictext", "text" };
    static readonly string[] s_checkableRoles = { "checkbox", "radio", "switch", "menuitemcheckbox", "menuitemradio", "togglebutton", "option" };
    static readonly string[] s_interactiveRoles =
    {
        "button", "link", "checkbox", "switch", "radio", "textbox", "searchbox", "combobox", "listitem",
        "option", "tab", "menuitem", "menuitemcheckbox", "menuitemradio", "treeitem", "slider", "spinbutton", "scrollbar",
    };

    public static int Role(string? role) => (role ?? "").ToLowerInvariant() switch
    {
        "root" or "application" => WaylandAccessibilityRoles.Frame,
        "button" or "summary" => WaylandAccessibilityRoles.PushButton,
        "link" => WaylandAccessibilityRoles.Link,
        "checkbox" or "switch" => WaylandAccessibilityRoles.CheckBox,
        "radio" => WaylandAccessibilityRoles.RadioButton,
        "textbox" or "searchbox" or "textarea" or "edit" => WaylandAccessibilityRoles.Text,
        "combobox" => WaylandAccessibilityRoles.ComboBox,
        "list" or "listbox" => WaylandAccessibilityRoles.List,
        "listitem" or "option" => WaylandAccessibilityRoles.ListItem,
        "tab" => WaylandAccessibilityRoles.PageTab,
        "tablist" => WaylandAccessibilityRoles.PageTabList,
        "menu" => WaylandAccessibilityRoles.Menu,
        "menubar" => WaylandAccessibilityRoles.MenuBar,
        "menuitem" => WaylandAccessibilityRoles.MenuItem,
        "menuitemcheckbox" => WaylandAccessibilityRoles.CheckMenuItem,
        "menuitemradio" => WaylandAccessibilityRoles.RadioMenuItem,
        "tree" => WaylandAccessibilityRoles.Tree,
        "treeitem" => WaylandAccessibilityRoles.TreeItem,
        "slider" => WaylandAccessibilityRoles.Slider,
        "spinbutton" => WaylandAccessibilityRoles.SpinButton,
        "progressbar" or "meter" => WaylandAccessibilityRoles.ProgressBar,
        "scrollbar" => WaylandAccessibilityRoles.ScrollBar,
        "heading" => WaylandAccessibilityRoles.Heading,
        "text" or "statictext" or "label" or "paragraph" or "code" or "emphasis" or "strong" or "time" => WaylandAccessibilityRoles.Static,
        "img" or "image" or "figure" => WaylandAccessibilityRoles.Image,
        "dialog" or "alertdialog" => WaylandAccessibilityRoles.Dialog,
        "alert" => WaylandAccessibilityRoles.Alert,
        "table" => WaylandAccessibilityRoles.Table,
        "grid" or "treegrid" or "spreadsheet" => WaylandAccessibilityRoles.TreeTable,
        "row" => WaylandAccessibilityRoles.TableRow,
        "cell" or "gridcell" or "dataitem" => WaylandAccessibilityRoles.TableCell,
        "columnheader" => WaylandAccessibilityRoles.ColumnHeader,
        "rowheader" => WaylandAccessibilityRoles.RowHeader,
        "separator" or "hr" => WaylandAccessibilityRoles.Separator,
        "tooltip" => WaylandAccessibilityRoles.ToolTip,
        "toolbar" => WaylandAccessibilityRoles.ToolBar,
        "document" => WaylandAccessibilityRoles.DocumentFrame,
        "statusbar" or "status" => WaylandAccessibilityRoles.StatusBar,
        "log" => WaylandAccessibilityRoles.Log,
        "marquee" => WaylandAccessibilityRoles.Marquee,
        "timer" => WaylandAccessibilityRoles.Timer,
        "form" => WaylandAccessibilityRoles.Form,
        "navigation" or "main" or "banner" or "contentinfo" or "complementary" or "aside" or "article" or "region" or "search" => WaylandAccessibilityRoles.Landmark,
        "group" or "radiogroup" or "presentation" or "none" or "generic" => WaylandAccessibilityRoles.Panel,
        _ => WaylandAccessibilityRoles.Unknown,
    };

    public static string RoleName(AccessibilityNodeSnapshot node) => WaylandAccessibilityRoles.Name(Role(node.Role));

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

    public static WaylandAccessibilityStateSet States(AccessibilityNodeSnapshot? node)
    {
        var set = default(WaylandAccessibilityStateSet);
        if (node is null) return set;
        string role = (node.Role ?? "").ToLowerInvariant();
        bool hidden = HasState(node, "hidden");
        bool disabled = HasState(node, "disabled");
        bool focused = HasState(node, "focused");
        bool readOnly = HasState(node, "readonly");

        set.Set(WaylandAccessibilityStates.Enabled, !disabled);
        set.Set(WaylandAccessibilityStates.Sensitive, !disabled);
        set.Set(WaylandAccessibilityStates.Showing, !hidden);
        set.Set(WaylandAccessibilityStates.Visible, !hidden);
        set.Set(WaylandAccessibilityStates.Active, !hidden && (focused || HasState(node, "active")));
        set.Set(WaylandAccessibilityStates.Busy, HasState(node, "busy"));
        set.Set(WaylandAccessibilityStates.Modal, HasState(node, "modal"));
        set.Set(WaylandAccessibilityStates.Multiselectable, HasState(node, "multiselectable"));
        set.Set(WaylandAccessibilityStates.Horizontal, HasState(node, "horizontal"));
        set.Set(WaylandAccessibilityStates.Vertical, HasState(node, "vertical"));
        set.Set(WaylandAccessibilityStates.Required, HasState(node, "required") || HasState(node, "aria-required"));
        set.Set(WaylandAccessibilityStates.InvalidEntry, HasState(node, "invalid"));
        set.Set(WaylandAccessibilityStates.IsDefault, HasState(node, "default"));
        set.Set(WaylandAccessibilityStates.Visited, HasState(node, "visited"));
        set.Set(WaylandAccessibilityStates.Checkable,
            HasState(node, "checkable") || HasState(node, "checked") || HasState(node, "mixed")
            || Contains(s_checkableRoles, role) || HasAction(node, AccessibilityActionKind.Toggle));
        set.Set(WaylandAccessibilityStates.HasPopup, HasState(node, "haspopup"));
        set.Set(WaylandAccessibilityStates.Focusable,
            HasState(node, "focusable") || HasAction(node, AccessibilityActionKind.Focus) || Contains(s_interactiveRoles, role));
        set.Set(WaylandAccessibilityStates.Focused, focused && !disabled && !hidden);
        set.Set(WaylandAccessibilityStates.Checked, HasState(node, "checked"));
        set.Set(WaylandAccessibilityStates.Indeterminate, HasState(node, "mixed"));
        set.Set(WaylandAccessibilityStates.Pressed, HasState(node, "pressed"));

        bool selected = HasState(node, "selected");
        set.Set(WaylandAccessibilityStates.Selected, selected);
        set.Set(WaylandAccessibilityStates.Selectable, selected || Contains(s_itemRoles, role));

        bool expanded = HasState(node, "expanded");
        bool collapsed = HasState(node, "collapsed");
        bool expandable = expanded || collapsed || HasAction(node, AccessibilityActionKind.Expand) || HasAction(node, AccessibilityActionKind.Collapse);
        set.Set(WaylandAccessibilityStates.Expanded, expanded);
        set.Set(WaylandAccessibilityStates.Collapsed, collapsed || (expandable && !expanded));
        set.Set(WaylandAccessibilityStates.Expandable, expandable);

        bool hasText = node.Text is not null;
        set.Set(WaylandAccessibilityStates.SelectableText, hasText);
        set.Set(WaylandAccessibilityStates.Editable, hasText && !readOnly && (HasAction(node, AccessibilityActionKind.SetValue) || Contains(s_textRoles, role)));
        set.Set(WaylandAccessibilityStates.ReadOnly, readOnly);
        if (hasText)
        {
            bool multiLine = role == "textarea" || node.Text!.Value.IndexOf('\n') >= 0;
            set.Set(WaylandAccessibilityStates.MultiLine, multiLine);
            set.Set(WaylandAccessibilityStates.SingleLine, !multiLine);
        }
        return set;
    }

    public static string ActionName(AccessibilityActionKind action) => action switch
    {
        AccessibilityActionKind.Invoke => "click",
        AccessibilityActionKind.Focus => "focus",
        AccessibilityActionKind.Toggle => "toggle",
        AccessibilityActionKind.SetValue => "set value",
        AccessibilityActionKind.Increment => "increment",
        AccessibilityActionKind.Decrement => "decrement",
        AccessibilityActionKind.ScrollIntoView => "scroll into view",
        AccessibilityActionKind.Expand => "expand",
        AccessibilityActionKind.Collapse => "collapse",
        _ => "action",
    };

    public static IReadOnlyList<string> Interfaces(AccessibilityNodeSnapshot? node, bool isRoot)
    {
        var list = new List<string> { WaylandAccessibilityInterfaces.Accessible };
        if (isRoot) list.Add(WaylandAccessibilityInterfaces.Application);
        list.Add(WaylandAccessibilityInterfaces.Component);
        if (node is not null)
        {
            string role = (node.Role ?? "").ToLowerInvariant();
            if (node.Actions is { Count: > 0 }) list.Add(WaylandAccessibilityInterfaces.Action);
            if (Contains(s_valueRoles, role) || (node.Value is not null && Contains(s_rangeRoles, role)))
                list.Add(WaylandAccessibilityInterfaces.Value);
            if (node.Text is not null)
            {
                list.Add(WaylandAccessibilityInterfaces.Text);
                if (!HasState(node, "readonly"))
                    list.Add(WaylandAccessibilityInterfaces.EditableText);
            }
        }
        return list;
    }

    public static IReadOnlyList<KeyValuePair<string, string>> Attributes(AccessibilityNodeSnapshot? node)
    {
        var list = new List<KeyValuePair<string, string>>();
        if (node is null) return list;
        list.Add(new KeyValuePair<string, string>("toolkit", "AwAUI"));
        if (!string.IsNullOrEmpty(node.Role)) list.Add(new KeyValuePair<string, string>("xml-roles", node.Role));
        if (node.HeadingLevel is int lvl) list.Add(new KeyValuePair<string, string>("level", lvl.ToString(CultureInfo.InvariantCulture)));
        if (node.PosInSet is int pos) list.Add(new KeyValuePair<string, string>("posinset", pos.ToString(CultureInfo.InvariantCulture)));
        if (node.SetSize is int sz) list.Add(new KeyValuePair<string, string>("setsize", sz.ToString(CultureInfo.InvariantCulture)));
        if (node.LiveRegion != AccessibilityPoliteness.Off)
            list.Add(new KeyValuePair<string, string>("live", node.LiveRegion == AccessibilityPoliteness.Assertive ? "assertive" : "polite"));
        if (!string.IsNullOrEmpty(node.Id)) list.Add(new KeyValuePair<string, string>("id", node.Id));
        return list;
    }

    public static string SliceText(AccessibilityNodeSnapshot? node, int startOffset, int endOffset)
    {
        string value = node?.Text?.Value ?? node?.Value ?? "";
        if (value.Length == 0) return "";
        int start = Math.Max(0, Math.Min(startOffset, value.Length));
        int end = endOffset < 0 || endOffset > value.Length ? value.Length : endOffset;
        return end <= start ? "" : value.Substring(start, end - start);
    }

    public static double? Number(AccessibilityNodeSnapshot? node)
    {
        string? val = node?.Value;
        if (string.IsNullOrEmpty(val)) return null;
        string trimmed = val!.Trim();
        if (trimmed.EndsWith("%", StringComparison.Ordinal)) trimmed = trimmed.Substring(0, trimmed.Length - 1).Trim();
        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) ? parsed : null;
    }

    static bool Contains(string[] arr, string? value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        for (int i = 0; i < arr.Length; i++)
            if (string.Equals(arr[i], value, StringComparison.Ordinal)) return true;
        return false;
    }
}

internal enum WaylandAccessibilityEventKind
{
    Focus,
    StateChanged,
    PropertyChanged,
    ChildrenAdded,
    ChildrenRemoved,
    TextChanged,
    TextCaretMoved,
    Announcement,
}

internal sealed class WaylandAccessibilityEvent
{
    public WaylandAccessibilityEvent(
        WaylandAccessibilityEventKind kind,
        string nodeId,
        string detail = "",
        int index = 0,
        string value = "",
        bool stateFlag = false,
        int stateBit = 0,
        AccessibilityPoliteness politeness = AccessibilityPoliteness.Off)
    {
        Kind = kind;
        NodeId = nodeId;
        Detail = detail;
        Index = index;
        Value = value;
        StateFlag = stateFlag;
        StateBit = stateBit;
        Politeness = politeness;
    }

    public WaylandAccessibilityEventKind Kind { get; }
    public string NodeId { get; }
    public string Detail { get; }
    public int Index { get; }
    public string Value { get; }
    public bool StateFlag { get; }
    public int StateBit { get; }
    public AccessibilityPoliteness Politeness { get; }
}

internal static class WaylandAccessibilityDiff
{
    static readonly int[] TrackedStateBits =
    {
        WaylandAccessibilityStates.Focused,
        WaylandAccessibilityStates.Checked,
        WaylandAccessibilityStates.Indeterminate,
        WaylandAccessibilityStates.Pressed,
        WaylandAccessibilityStates.Selected,
        WaylandAccessibilityStates.Expanded,
        WaylandAccessibilityStates.Enabled,
        WaylandAccessibilityStates.Busy,
    };

    public static IReadOnlyList<WaylandAccessibilityEvent> Compute(AccessibilitySnapshot? previous, AccessibilitySnapshot current)
    {
        var events = new List<WaylandAccessibilityEvent>();
        if (current is null) return events;

        var prevById = new Dictionary<string, AccessibilityNodeSnapshot>(StringComparer.Ordinal);
        if (previous is not null)
        {
            for (int i = 0; i < previous.Nodes.Count; i++)
                prevById[previous.Nodes[i].Id] = previous.Nodes[i];
        }

        for (int i = 0; i < current.Nodes.Count; i++)
        {
            var cur = current.Nodes[i];
            if (!prevById.TryGetValue(cur.Id, out var old))
            {
                if (WaylandAccessibilityMapping.HasState(cur, "focused"))
                    events.Add(new WaylandAccessibilityEvent(WaylandAccessibilityEventKind.Focus, cur.Id));
                if (cur.LiveRegion != AccessibilityPoliteness.Off && !string.IsNullOrEmpty(cur.Name))
                    events.Add(new WaylandAccessibilityEvent(WaylandAccessibilityEventKind.Announcement, cur.Id, value: cur.Name!, politeness: cur.LiveRegion));
                continue;
            }

            if (!string.Equals(old.Name, cur.Name, StringComparison.Ordinal))
            {
                events.Add(new WaylandAccessibilityEvent(WaylandAccessibilityEventKind.PropertyChanged, cur.Id, detail: "accessible-name", value: cur.Name ?? ""));
                if (cur.LiveRegion != AccessibilityPoliteness.Off && !string.IsNullOrEmpty(cur.Name))
                    events.Add(new WaylandAccessibilityEvent(WaylandAccessibilityEventKind.Announcement, cur.Id, value: cur.Name!, politeness: cur.LiveRegion));
            }

            if (!string.Equals(old.Description, cur.Description, StringComparison.Ordinal))
                events.Add(new WaylandAccessibilityEvent(WaylandAccessibilityEventKind.PropertyChanged, cur.Id, detail: "accessible-description", value: cur.Description ?? ""));

            if (!string.Equals(old.Value, cur.Value, StringComparison.Ordinal))
                events.Add(new WaylandAccessibilityEvent(WaylandAccessibilityEventKind.PropertyChanged, cur.Id, detail: "accessible-value", value: cur.Value ?? ""));

            var oldStates = WaylandAccessibilityMapping.States(old);
            var curStates = WaylandAccessibilityMapping.States(cur);
            if (!oldStates.Equals(curStates))
            {
                for (int b = 0; b < TrackedStateBits.Length; b++)
                {
                    int bit = TrackedStateBits[b];
                    bool before = oldStates.IsSet(bit);
                    bool after = curStates.IsSet(bit);
                    if (before != after)
                    {
                        events.Add(new WaylandAccessibilityEvent(WaylandAccessibilityEventKind.StateChanged, cur.Id,
                            detail: WaylandAccessibilityStates.Name(bit), stateFlag: after, stateBit: bit));
                        if (bit == WaylandAccessibilityStates.Focused && after)
                            events.Add(new WaylandAccessibilityEvent(WaylandAccessibilityEventKind.Focus, cur.Id));
                    }
                }
            }

            string oldText = old.Text?.Value ?? "";
            string curText = cur.Text?.Value ?? "";
            if (!string.Equals(oldText, curText, StringComparison.Ordinal))
                events.Add(new WaylandAccessibilityEvent(WaylandAccessibilityEventKind.TextChanged, cur.Id, value: curText));

            int oldCaret = old.Text?.SelectionFocus ?? 0;
            int curCaret = cur.Text?.SelectionFocus ?? 0;
            if (cur.Text is not null && oldCaret != curCaret)
                events.Add(new WaylandAccessibilityEvent(WaylandAccessibilityEventKind.TextCaretMoved, cur.Id, index: curCaret));

            DiffChildren(events, cur.Id, old.ChildIds, cur.ChildIds);
        }

        return events;
    }

    static void DiffChildren(List<WaylandAccessibilityEvent> events, string parentId, IReadOnlyList<string> oldChildren, IReadOnlyList<string> newChildren)
    {
        var oldSet = new HashSet<string>(oldChildren, StringComparer.Ordinal);
        var newSet = new HashSet<string>(newChildren, StringComparer.Ordinal);

        for (int i = 0; i < oldChildren.Count; i++)
        {
            if (!newSet.Contains(oldChildren[i]))
                events.Add(new WaylandAccessibilityEvent(WaylandAccessibilityEventKind.ChildrenRemoved, parentId, index: i, value: oldChildren[i]));
        }
        for (int i = 0; i < newChildren.Count; i++)
        {
            if (!oldSet.Contains(newChildren[i]))
                events.Add(new WaylandAccessibilityEvent(WaylandAccessibilityEventKind.ChildrenAdded, parentId, index: i, value: newChildren[i]));
        }
    }
}

/// <summary>
/// Lazy-activated Wayland AT-SPI2 accessibility bridge over D-Bus.
/// <para>
/// <see cref="NeedsUpdates"/> starts <c>false</c> so zero semantic tree snapshots are built while no screen reader
/// or assistive technology is querying the window. On first AT-SPI2 client request (or explicit <see cref="Activate"/>),
/// the bridge activates, pulls the current snapshot from <see cref="AccessibilityBridge.SnapshotFactory"/>, and serves
/// AT-SPI2 Accessible / Application / Component / Action / Value / Text / EditableText queries.
/// </para>
/// </summary>
internal sealed class WaylandAccessibilityBridge : AccessibilityBridge, IDisposable
{
    public const string DisableEnvVar = "AWAUI_WAYLAND_A11Y";
    public const string A11yAddressEnvVar = "AT_SPI_BUS_ADDRESS";
    public const string SessionAddressEnvVar = "DBUS_SESSION_BUS_ADDRESS";

    readonly IDispatcher? _dispatcher;
    readonly WaylandDBusClient? _bus;
    readonly Action<WaylandDBusMessage>? _signalSink;
    readonly Func<double> _scaleProvider;
    readonly string _uniqueName;
    readonly string _machineId;
    readonly object _gate = new();
    readonly Dictionary<string, string> _pathToId = new(StringComparer.Ordinal);

    AccessibilitySnapshot? _snapshot;
    string? _rootId;
    volatile bool _activated;
    bool _disposed;

    internal WaylandAccessibilityBridge(
        string uniqueName,
        Func<double>? scaleProvider = null,
        Action<WaylandDBusMessage>? signalSink = null,
        bool activateImmediately = false,
        IDispatcher? dispatcher = null,
        WaylandDBusClient? bus = null)
    {
        _uniqueName = string.IsNullOrEmpty(uniqueName) ? ":1.awaui" : uniqueName;
        _scaleProvider = scaleProvider ?? (static () => 1.0);
        _signalSink = signalSink;
        _activated = activateImmediately;
        _dispatcher = dispatcher;
        _bus = bus;
        _machineId = ReadMachineId();
    }

    /// <summary>True once an assistive technology client has queried the bridge or <see cref="Activate"/> was called.</summary>
    public override bool NeedsUpdates => _activated && !_disposed;

    /// <summary>Unique D-Bus connection name used in AT-SPI2 object references.</summary>
    public string UniqueName => _uniqueName;

    public bool IsConnectedToBus => _bus is not null && !_bus.IsClosed;

    /// <summary>Checks whether Wayland accessibility is enabled via environment variables.</summary>
    public static bool IsEnabled(Func<string, string?>? envReader = null)
    {
        string? value = (envReader ?? Environment.GetEnvironmentVariable)(DisableEnvVar);
        if (string.IsNullOrEmpty(value)) return true;
        return !(string.Equals(value, "0", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "off", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "no", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Resolves the session D-Bus address from <c>DBUS_SESSION_BUS_ADDRESS</c> or <c>XDG_RUNTIME_DIR</c>.</summary>
    public static string? ResolveSessionBusAddress(string uid, Func<string, string?>? envReader = null)
    {
        var read = envReader ?? Environment.GetEnvironmentVariable;
        string? session = read(SessionAddressEnvVar);
        if (!string.IsNullOrEmpty(session)) return session;
        string? runtimeDir = read("XDG_RUNTIME_DIR");
        return string.IsNullOrEmpty(runtimeDir)
            ? $"unix:path=/run/user/{uid}/bus"
            : $"unix:path={runtimeDir}/bus";
    }

    /// <summary>
    /// Attempts to connect to the AT-SPI2 bus on Linux and register this window's accessible root.
    /// Returns <c>null</c> cleanly when disabled, on non-Linux hosts, or when D-Bus/AT-SPI2 is unavailable.
    /// </summary>
    public static WaylandAccessibilityBridge? TryCreate(WaylandWindow window, IDispatcher dispatcher)
    {
        if (window is null || dispatcher is null) return null;
        if (!IsEnabled()) return null;
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return null;

        WaylandDBusClient? client = null;
        try
        {
            string uid = WaylandDBusUnixSocket.GetUid().ToString(CultureInfo.InvariantCulture);
            string? a11yAddress = Environment.GetEnvironmentVariable(A11yAddressEnvVar);
            if (string.IsNullOrEmpty(a11yAddress))
                a11yAddress = QueryA11yAddressFromSessionBus(uid);
            if (string.IsNullOrEmpty(a11yAddress)) return null;
            if (a11yAddress!.IndexOf(':') < 0) a11yAddress = "unix:path=" + a11yAddress;

            if (!WaylandDBusAddressParser.TryParse(a11yAddress, out var parsed) || parsed is null) return null;
            var stream = WaylandDBusUnixSocket.TryConnect(parsed);
            if (stream is null) return null;

            client = new WaylandDBusClient(stream);
            client.Authenticate(uid);
            string uniqueName = client.Hello();

            var bridge = new WaylandAccessibilityBridge(
                uniqueName,
                scaleProvider: () => window.RenderScale,
                signalSink: null,
                activateImmediately: false,
                dispatcher: dispatcher,
                bus: client);

            client.StartReader(bridge.OnIncomingBusMessage);
            bridge.RegisterWithRegistry();
            client = null;
            return bridge;
        }
        catch
        {
            client?.Dispose();
            return null;
        }
    }

    static string? QueryA11yAddressFromSessionBus(string uid)
    {
        string? sessionAddr = ResolveSessionBusAddress(uid);
        if (!WaylandDBusAddressParser.TryParse(sessionAddr, out var parsed) || parsed is null) return null;
        var stream = WaylandDBusUnixSocket.TryConnect(parsed);
        if (stream is null) return null;
        using var session = new WaylandDBusClient(stream);
        session.Authenticate(uid);
        session.Hello();
        return session.GetA11yBusAddress();
    }

    void RegisterWithRegistry()
    {
        if (_bus is null) return;
        var rootRef = WaylandDBusValue.Struct(
            WaylandDBusValue.String(_uniqueName),
            WaylandDBusValue.ObjectPath(WaylandAccessibilityPaths.Root));
        _bus.SendCallNoReply(
            WaylandAccessibilityInterfaces.Registry,
            WaylandAccessibilityPaths.Root,
            WaylandAccessibilityInterfaces.Socket,
            "Embed",
            rootRef);
    }

    /// <summary>Activates the bridge and lazily pulls the initial snapshot if <see cref="AccessibilityBridge.SnapshotFactory"/> is set.</summary>
    public void Activate()
    {
        if (_disposed) return;
        bool wasActive = _activated;
        _activated = true;
        if (!wasActive || _snapshot is null)
        {
            var factory = SnapshotFactory;
            if (factory is not null)
            {
                var snap = factory();
                if (snap is not null) Update(snap);
            }
        }
    }

    public override void Update(AccessibilitySnapshot snapshot)
    {
        if (snapshot is null) return;
        IReadOnlyList<WaylandAccessibilityEvent> diffEvents;
        lock (_gate)
        {
            if (_disposed) return;
            var prev = _snapshot;
            if (prev is not null && prev.Version == snapshot.Version) return;
            _snapshot = snapshot;
            _rootId = snapshot.RootId;
            RebuildPathIndex(snapshot);
            diffEvents = WaylandAccessibilityDiff.Compute(prev, snapshot);
        }

        for (int i = 0; i < diffEvents.Count; i++)
            EmitEvent(diffEvents[i]);
    }

    /// <summary>Looks up a node by its stable AT-SPI2 object path.</summary>
    public bool TryGetNodeByPath(string? path, out AccessibilityNodeSnapshot? node)
    {
        node = null;
        if (string.IsNullOrEmpty(path)) return false;
        lock (_gate)
        {
            if (string.Equals(path, WaylandAccessibilityPaths.Root, StringComparison.Ordinal))
            {
                node = _rootId is not null ? _snapshot?.Find(_rootId) : null;
                return true;
            }
            if (!_pathToId.TryGetValue(path!, out string? id)) return false;
            node = _snapshot?.Find(id);
            return node is not null;
        }
    }

    /// <summary>
    /// Pure testable AT-SPI2 D-Bus method call handler. Automatically activates lazy snapshot tracking on first query.
    /// </summary>
    public WaylandDBusMessage HandleDBusCall(WaylandDBusMessage call)
    {
        if (call is null) throw new ArgumentNullException(nameof(call));
        if (_disposed)
            return WaylandDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.Disconnected", "Accessibility bridge disposed.");

        Activate();

        string iface = call.Interface ?? "";
        string member = call.Member ?? "";

        if (iface == WaylandAccessibilityInterfaces.Peer)
            return HandlePeer(call, member);
        if (iface == WaylandAccessibilityInterfaces.Introspectable && member == "Introspect")
            return WaylandDBusMessage.MethodReturn(call.Serial, WaylandDBusValue.String(IntrospectionXml));
        if (iface == WaylandAccessibilityInterfaces.Properties)
            return HandleProperties(call, member);

        if (!TryGetNodeByPath(call.Path, out var node))
            return WaylandDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownObject", $"Unknown path '{call.Path}'.");

        return iface switch
        {
            WaylandAccessibilityInterfaces.Accessible => HandleAccessible(call, member, node),
            WaylandAccessibilityInterfaces.Application => HandleApplication(call, member),
            WaylandAccessibilityInterfaces.Component => HandleComponent(call, member, node),
            WaylandAccessibilityInterfaces.Action => HandleAction(call, member, node),
            WaylandAccessibilityInterfaces.Value => HandleValue(call, member, node),
            WaylandAccessibilityInterfaces.Text => HandleText(call, member, node),
            WaylandAccessibilityInterfaces.EditableText => HandleEditableText(call, member, node),
            _ => WaylandDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownInterface", $"Unknown interface '{iface}'."),
        };
    }

    void OnIncomingBusMessage(WaylandDBusMessage message)
    {
        if (_disposed || message.Type != WaylandDBusMessageType.MethodCall) return;
        void Dispatch()
        {
            if (_disposed || _bus is null) return;
            try
            {
                var reply = HandleDBusCall(message);
                if (reply.Type == WaylandDBusMessageType.Error)
                    _bus.ReplyError(message, reply.ErrorName ?? "org.freedesktop.DBus.Error.Failed",
                        reply.Body.Count > 0 ? reply.Body[0].AsString() : "");
                else
                    _bus.Reply(message, ToArray(reply.Body));
            }
            catch (Exception e)
            {
                try { _bus.ReplyError(message, "org.freedesktop.DBus.Error.Failed", e.Message); } catch { }
            }
        }

        if (_dispatcher is null || _dispatcher.CheckAccess()) Dispatch();
        else _dispatcher.Post(Dispatch);
    }

    WaylandDBusMessage HandlePeer(WaylandDBusMessage call, string member) => member switch
    {
        "Ping" => WaylandDBusMessage.MethodReturn(call.Serial),
        "GetMachineId" => WaylandDBusMessage.MethodReturn(call.Serial, WaylandDBusValue.String(_machineId)),
        _ => WaylandDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown Peer method '{member}'."),
    };

    WaylandDBusMessage HandleProperties(WaylandDBusMessage call, string member)
    {
        if (!TryGetNodeByPath(call.Path, out var node))
            return WaylandDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownObject", "Unknown object.");

        if (member == "Get" && call.Body.Count >= 2)
        {
            string iface = call.Body[0].AsString();
            string prop = call.Body[1].AsString();
            var value = GetPropertyValue(iface, prop, node);
            return value is not null
                ? WaylandDBusMessage.MethodReturn(call.Serial, WaylandDBusValue.Variant(value))
                : WaylandDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.InvalidArgs", $"Unknown property '{iface}.{prop}'.");
        }
        if (member == "GetAll" && call.Body.Count >= 1)
        {
            string iface = call.Body[0].AsString();
            return WaylandDBusMessage.MethodReturn(call.Serial, GetAllProperties(iface, node));
        }
        return WaylandDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown Properties method '{member}'.");
    }

    WaylandDBusValue? GetPropertyValue(string iface, string prop, AccessibilityNodeSnapshot? node)
    {
        if (iface == WaylandAccessibilityInterfaces.Accessible)
        {
            return prop switch
            {
                "Name" => WaylandDBusValue.String(node?.Name ?? ""),
                "Description" => WaylandDBusValue.String(node?.Description ?? ""),
                "Parent" => ParentReference(node),
                "ChildCount" => WaylandDBusValue.Int32(node?.ChildIds.Count ?? 0),
                "AccessibleId" => WaylandDBusValue.String(node?.Id ?? ""),
                _ => null,
            };
        }
        if (iface == WaylandAccessibilityInterfaces.Application)
        {
            return prop switch
            {
                "ToolkitName" => WaylandDBusValue.String("AwAUI"),
                "Version" => WaylandDBusValue.String("0.1.0"),
                "AtspiVersion" => WaylandDBusValue.String("2.1"),
                "Id" => WaylandDBusValue.Int32(0),
                _ => null,
            };
        }
        if (iface == WaylandAccessibilityInterfaces.Action && prop == "NActions")
            return WaylandDBusValue.Int32(node?.Actions.Count ?? 0);
        if (iface == WaylandAccessibilityInterfaces.Text)
        {
            return prop switch
            {
                "CharacterCount" => WaylandDBusValue.Int32((node?.Text?.Value ?? node?.Value ?? "").Length),
                "CaretOffset" => WaylandDBusValue.Int32(node?.Text?.SelectionFocus ?? 0),
                _ => null,
            };
        }
        if (iface == WaylandAccessibilityInterfaces.Value)
        {
            return prop switch
            {
                "CurrentValue" => WaylandDBusValue.Double(WaylandAccessibilityMapping.Number(node) ?? 0.0),
                "MinimumValue" => WaylandDBusValue.Double(0.0),
                "MaximumValue" => WaylandDBusValue.Double(100.0),
                "MinimumIncrement" => WaylandDBusValue.Double(1.0),
                _ => null,
            };
        }
        return null;
    }

    WaylandDBusValue GetAllProperties(string iface, AccessibilityNodeSnapshot? node)
    {
        var entries = new List<WaylandDBusValue>();
        void Add(string name)
        {
            var v = GetPropertyValue(iface, name, node);
            if (v is not null)
                entries.Add(WaylandDBusValue.DictEntry(WaylandDBusValue.String(name), WaylandDBusValue.Variant(v)));
        }

        if (iface == WaylandAccessibilityInterfaces.Accessible)
        {
            Add("Name"); Add("Description"); Add("Parent"); Add("ChildCount"); Add("AccessibleId");
        }
        else if (iface == WaylandAccessibilityInterfaces.Application)
        {
            Add("ToolkitName"); Add("Version"); Add("AtspiVersion"); Add("Id");
        }
        else if (iface == WaylandAccessibilityInterfaces.Action)
        {
            Add("NActions");
        }
        else if (iface == WaylandAccessibilityInterfaces.Text)
        {
            Add("CharacterCount"); Add("CaretOffset");
        }
        else if (iface == WaylandAccessibilityInterfaces.Value)
        {
            Add("CurrentValue"); Add("MinimumValue"); Add("MaximumValue"); Add("MinimumIncrement");
        }
        return WaylandDBusValue.Array("{sv}", entries);
    }

    WaylandDBusMessage HandleAccessible(WaylandDBusMessage call, string member, AccessibilityNodeSnapshot? node)
    {
        switch (member)
        {
            case "GetRole":
                return WaylandDBusMessage.MethodReturn(call.Serial,
                    WaylandDBusValue.UInt32((uint)(node is null ? WaylandAccessibilityRoles.Frame : WaylandAccessibilityMapping.Role(node.Role))));
            case "GetRoleName":
            case "GetLocalizedRoleName":
                return WaylandDBusMessage.MethodReturn(call.Serial,
                    WaylandDBusValue.String(node is null ? "frame" : WaylandAccessibilityMapping.RoleName(node)));
            case "GetState":
            {
                var st = WaylandAccessibilityMapping.States(node);
                return WaylandDBusMessage.MethodReturn(call.Serial,
                    WaylandDBusValue.Array("u", new[] { WaylandDBusValue.UInt32(st.Lo), WaylandDBusValue.UInt32(st.Hi) }));
            }
            case "GetChildAtIndex":
            {
                int idx = call.Body.Count > 0 ? call.Body[0].AsInt32() : -1;
                var children = node?.ChildIds;
                if (children is null || idx < 0 || idx >= children.Count)
                    return WaylandDBusMessage.MethodReturn(call.Serial, NullReference());
                return WaylandDBusMessage.MethodReturn(call.Serial, NodeReference(children[idx]));
            }
            case "GetChildren":
            {
                var children = node?.ChildIds ?? Array.Empty<string>();
                var refs = new List<WaylandDBusValue>(children.Count);
                for (int i = 0; i < children.Count; i++) refs.Add(NodeReference(children[i]));
                return WaylandDBusMessage.MethodReturn(call.Serial, WaylandDBusValue.Array("(so)", refs));
            }
            case "GetIndexInParent":
                return WaylandDBusMessage.MethodReturn(call.Serial, WaylandDBusValue.Int32(ComputeIndexInParent(node)));
            case "GetInterfaces":
            {
                bool isRoot = string.Equals(call.Path, WaylandAccessibilityPaths.Root, StringComparison.Ordinal);
                var ifaces = WaylandAccessibilityMapping.Interfaces(node, isRoot);
                var vals = new List<WaylandDBusValue>(ifaces.Count);
                for (int i = 0; i < ifaces.Count; i++) vals.Add(WaylandDBusValue.String(ifaces[i]));
                return WaylandDBusMessage.MethodReturn(call.Serial, WaylandDBusValue.Array("s", vals));
            }
            case "GetAttributes":
            {
                var attrs = WaylandAccessibilityMapping.Attributes(node);
                var entries = new List<WaylandDBusValue>(attrs.Count);
                for (int i = 0; i < attrs.Count; i++)
                    entries.Add(WaylandDBusValue.DictEntry(WaylandDBusValue.String(attrs[i].Key), WaylandDBusValue.String(attrs[i].Value)));
                return WaylandDBusMessage.MethodReturn(call.Serial, WaylandDBusValue.Array("{ss}", entries));
            }
            case "GetApplication":
                return WaylandDBusMessage.MethodReturn(call.Serial, RootReference());
            default:
                return WaylandDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown Accessible method '{member}'.");
        }
    }

    WaylandDBusMessage HandleApplication(WaylandDBusMessage call, string member) =>
        WaylandDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown Application method '{member}'.");

    WaylandDBusMessage HandleComponent(WaylandDBusMessage call, string member, AccessibilityNodeSnapshot? node)
    {
        double scale = _scaleProvider();
        if (!(scale > 0) || double.IsNaN(scale) || double.IsInfinity(scale)) scale = 1.0;
        Rect b = node?.Bounds ?? default;
        int x = (int)Math.Round(b.X * scale);
        int y = (int)Math.Round(b.Y * scale);
        int w = Math.Max(0, (int)Math.Round(b.Width * scale));
        int h = Math.Max(0, (int)Math.Round(b.Height * scale));

        switch (member)
        {
            case "GetExtents":
                return WaylandDBusMessage.MethodReturn(call.Serial,
                    WaylandDBusValue.Struct(WaylandDBusValue.Int32(x), WaylandDBusValue.Int32(y), WaylandDBusValue.Int32(w), WaylandDBusValue.Int32(h)));
            case "GetPosition":
                return WaylandDBusMessage.MethodReturn(call.Serial, WaylandDBusValue.Int32(x), WaylandDBusValue.Int32(y));
            case "GetSize":
                return WaylandDBusMessage.MethodReturn(call.Serial, WaylandDBusValue.Int32(w), WaylandDBusValue.Int32(h));
            case "Contains":
            {
                int px = call.Body.Count > 0 ? call.Body[0].AsInt32() : 0;
                int py = call.Body.Count > 1 ? call.Body[1].AsInt32() : 0;
                bool inside = px >= x && px < x + w && py >= y && py < y + h;
                return WaylandDBusMessage.MethodReturn(call.Serial, WaylandDBusValue.Boolean(inside));
            }
            case "GrabFocus":
            {
                bool ok = node is not null && RaiseActionRequested(new AccessibilityActionRequest(node.Id, AccessibilityActionKind.Focus));
                return WaylandDBusMessage.MethodReturn(call.Serial, WaylandDBusValue.Boolean(ok));
            }
            case "ScrollTo":
            {
                bool ok = node is not null && RaiseActionRequested(new AccessibilityActionRequest(node.Id, AccessibilityActionKind.ScrollIntoView));
                return WaylandDBusMessage.MethodReturn(call.Serial, WaylandDBusValue.Boolean(ok));
            }
            default:
                return WaylandDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown Component method '{member}'.");
        }
    }

    WaylandDBusMessage HandleAction(WaylandDBusMessage call, string member, AccessibilityNodeSnapshot? node)
    {
        var actions = node?.Actions ?? Array.Empty<AccessibilityActionKind>();
        switch (member)
        {
            case "GetName":
            {
                int idx = call.Body.Count > 0 ? call.Body[0].AsInt32() : -1;
                string name = idx >= 0 && idx < actions.Count ? WaylandAccessibilityMapping.ActionName(actions[idx]) : "";
                return WaylandDBusMessage.MethodReturn(call.Serial, WaylandDBusValue.String(name));
            }
            case "GetDescription":
            case "GetKeyBinding":
                return WaylandDBusMessage.MethodReturn(call.Serial, WaylandDBusValue.String(""));
            case "GetActions":
            {
                var items = new List<WaylandDBusValue>(actions.Count);
                for (int i = 0; i < actions.Count; i++)
                {
                    items.Add(WaylandDBusValue.Struct(
                        WaylandDBusValue.String(WaylandAccessibilityMapping.ActionName(actions[i])),
                        WaylandDBusValue.String(""),
                        WaylandDBusValue.String("")));
                }
                return WaylandDBusMessage.MethodReturn(call.Serial, WaylandDBusValue.Array("(sss)", items));
            }
            case "DoAction":
            {
                int idx = call.Body.Count > 0 ? call.Body[0].AsInt32() : -1;
                bool ok = node is not null && idx >= 0 && idx < actions.Count
                    && RaiseActionRequested(new AccessibilityActionRequest(node.Id, actions[idx]));
                return WaylandDBusMessage.MethodReturn(call.Serial, WaylandDBusValue.Boolean(ok));
            }
            default:
                return WaylandDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown Action method '{member}'.");
        }
    }

    WaylandDBusMessage HandleValue(WaylandDBusMessage call, string member, AccessibilityNodeSnapshot? node) =>
        WaylandDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown Value method '{member}'.");

    WaylandDBusMessage HandleText(WaylandDBusMessage call, string member, AccessibilityNodeSnapshot? node)
    {
        switch (member)
        {
            case "GetText":
            {
                int start = call.Body.Count > 0 ? call.Body[0].AsInt32() : 0;
                int end = call.Body.Count > 1 ? call.Body[1].AsInt32() : -1;
                return WaylandDBusMessage.MethodReturn(call.Serial,
                    WaylandDBusValue.String(WaylandAccessibilityMapping.SliceText(node, start, end)));
            }
            case "GetNSelections":
            {
                bool hasSel = node?.Text is { } t && t.SelectionEnd > t.SelectionStart;
                return WaylandDBusMessage.MethodReturn(call.Serial, WaylandDBusValue.Int32(hasSel ? 1 : 0));
            }
            case "GetSelection":
            {
                int start = node?.Text?.SelectionStart ?? 0;
                int end = node?.Text?.SelectionEnd ?? 0;
                return WaylandDBusMessage.MethodReturn(call.Serial, WaylandDBusValue.Int32(start), WaylandDBusValue.Int32(end));
            }
            default:
                return WaylandDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown Text method '{member}'.");
        }
    }

    WaylandDBusMessage HandleEditableText(WaylandDBusMessage call, string member, AccessibilityNodeSnapshot? node)
    {
        if (member == "SetTextContents" && call.Body.Count >= 1)
        {
            string newText = call.Body[0].AsString();
            bool ok = node is not null && RaiseActionRequested(new AccessibilityActionRequest(node.Id, AccessibilityActionKind.SetValue, newText));
            return WaylandDBusMessage.MethodReturn(call.Serial, WaylandDBusValue.Boolean(ok));
        }
        return WaylandDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown EditableText method '{member}'.");
    }

    void EmitEvent(WaylandAccessibilityEvent evt)
    {
        string path = WaylandAccessibilityPaths.ForNode(evt.NodeId, _rootId);
        WaylandDBusMessage signal = evt.Kind switch
        {
            WaylandAccessibilityEventKind.Focus => WaylandDBusMessage.Signal(
                path, WaylandAccessibilityInterfaces.EventFocus, "Focus",
                EventBody("", 0, WaylandDBusValue.Variant(WaylandDBusValue.Int32(0)))),
            WaylandAccessibilityEventKind.StateChanged => WaylandDBusMessage.Signal(
                path, WaylandAccessibilityInterfaces.EventObject, "StateChanged",
                EventBody(evt.Detail, evt.StateFlag ? 1 : 0, WaylandDBusValue.Variant(WaylandDBusValue.Int32(evt.StateFlag ? 1 : 0)))),
            WaylandAccessibilityEventKind.PropertyChanged => WaylandDBusMessage.Signal(
                path, WaylandAccessibilityInterfaces.EventObject, "PropertyChange",
                EventBody(evt.Detail, 0, WaylandDBusValue.Variant(WaylandDBusValue.String(evt.Value)))),
            WaylandAccessibilityEventKind.ChildrenAdded or WaylandAccessibilityEventKind.ChildrenRemoved => WaylandDBusMessage.Signal(
                path, WaylandAccessibilityInterfaces.EventObject, "ChildrenChanged",
                EventBody(evt.Kind == WaylandAccessibilityEventKind.ChildrenAdded ? "add" : "remove", evt.Index,
                    WaylandDBusValue.Variant(NodeReference(evt.Value)))),
            WaylandAccessibilityEventKind.TextChanged => WaylandDBusMessage.Signal(
                path, WaylandAccessibilityInterfaces.EventObject, "TextChanged",
                EventBody("update", evt.Index, WaylandDBusValue.Variant(WaylandDBusValue.String(evt.Value)))),
            WaylandAccessibilityEventKind.TextCaretMoved => WaylandDBusMessage.Signal(
                path, WaylandAccessibilityInterfaces.EventObject, "TextCaretMoved",
                EventBody("", evt.Index, WaylandDBusValue.Variant(WaylandDBusValue.Int32(0)))),
            WaylandAccessibilityEventKind.Announcement => WaylandDBusMessage.Signal(
                path, WaylandAccessibilityInterfaces.EventObject, "Announcement",
                EventBody(evt.Politeness == AccessibilityPoliteness.Assertive ? "assertive" : "polite", 0,
                    WaylandDBusValue.Variant(WaylandDBusValue.String(evt.Value)))),
            _ => WaylandDBusMessage.Signal(path, WaylandAccessibilityInterfaces.EventObject, "StateChanged",
                EventBody("", 0, WaylandDBusValue.Variant(WaylandDBusValue.Int32(0)))),
        };

        _signalSink?.Invoke(signal);
        if (_bus is not null && !_bus.IsClosed)
        {
            try { _bus.Send(signal); } catch { }
        }
    }

    static WaylandDBusValue[] EventBody(string detail1, int detail2, WaylandDBusValue variant) => new[]
    {
        WaylandDBusValue.String(detail1),
        WaylandDBusValue.Int32(detail2),
        WaylandDBusValue.Int32(0),
        variant,
        WaylandDBusValue.EmptyArray("{sv}"),
    };

    void RebuildPathIndex(AccessibilitySnapshot snapshot)
    {
        _pathToId.Clear();
        for (int i = 0; i < snapshot.Nodes.Count; i++)
        {
            var node = snapshot.Nodes[i];
            _pathToId[WaylandAccessibilityPaths.ForNode(node.Id, snapshot.RootId)] = node.Id;
        }
    }

    int ComputeIndexInParent(AccessibilityNodeSnapshot? node)
    {
        if (node?.ParentId is null) return -1;
        lock (_gate)
        {
            var parent = _snapshot?.Find(node.ParentId);
            if (parent is null) return -1;
            for (int i = 0; i < parent.ChildIds.Count; i++)
                if (string.Equals(parent.ChildIds[i], node.Id, StringComparison.Ordinal)) return i;
            return -1;
        }
    }

    WaylandDBusValue NodeReference(string nodeId) =>
        WaylandDBusValue.Struct(WaylandDBusValue.String(_uniqueName), WaylandDBusValue.ObjectPath(WaylandAccessibilityPaths.ForNode(nodeId, _rootId)));

    WaylandDBusValue RootReference() =>
        WaylandDBusValue.Struct(WaylandDBusValue.String(_uniqueName), WaylandDBusValue.ObjectPath(WaylandAccessibilityPaths.Root));

    WaylandDBusValue RegistryReference() =>
        WaylandDBusValue.Struct(WaylandDBusValue.String(WaylandAccessibilityInterfaces.Registry), WaylandDBusValue.ObjectPath(WaylandAccessibilityPaths.Root));

    static WaylandDBusValue NullReference() =>
        WaylandDBusValue.Struct(WaylandDBusValue.String(""), WaylandDBusValue.ObjectPath("/org/a11y/atspi/null"));

    WaylandDBusValue ParentReference(AccessibilityNodeSnapshot? node)
    {
        if (node?.ParentId is string pid) return NodeReference(pid);
        if (node is null || string.Equals(node.Id, _rootId, StringComparison.Ordinal)) return RegistryReference();
        return RootReference();
    }

    static WaylandDBusValue[] ToArray(IReadOnlyList<WaylandDBusValue> items)
    {
        if (items is WaylandDBusValue[] arr) return arr;
        var res = new WaylandDBusValue[items.Count];
        for (int i = 0; i < items.Count; i++) res[i] = items[i];
        return res;
    }

    static string ReadMachineId()
    {
        string[] paths = { "/etc/machine-id", "/var/lib/dbus/machine-id" };
        for (int i = 0; i < paths.Length; i++)
        {
            try
            {
                if (File.Exists(paths[i]))
                {
                    string v = File.ReadAllText(paths[i]).Trim();
                    if (v.Length > 0) return v;
                }
            }
            catch { }
        }
        return "";
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _activated = false;
            _snapshot = null;
            _pathToId.Clear();
        }
        try { _bus?.Dispose(); } catch { }
    }

    const string IntrospectionXml = """
        <!DOCTYPE node PUBLIC "-//freedesktop//DTD D-BUS Object Introspection 1.0//EN"
         "http://www.freedesktop.org/standards/dbus/1.0/introspect.dtd">
        <node>
          <interface name="org.freedesktop.DBus.Peer">
            <method name="Ping"/>
            <method name="GetMachineId"><arg type="s" direction="out"/></method>
          </interface>
          <interface name="org.freedesktop.DBus.Introspectable">
            <method name="Introspect"><arg type="s" direction="out"/></method>
          </interface>
          <interface name="org.freedesktop.DBus.Properties">
            <method name="Get"><arg type="s" direction="in"/><arg type="s" direction="in"/><arg type="v" direction="out"/></method>
            <method name="GetAll"><arg type="s" direction="in"/><arg type="a{sv}" direction="out"/></method>
          </interface>
          <interface name="org.a11y.atspi.Accessible">
            <property name="Name" type="s" access="read"/>
            <property name="Description" type="s" access="read"/>
            <property name="Parent" type="(so)" access="read"/>
            <property name="ChildCount" type="i" access="read"/>
            <property name="AccessibleId" type="s" access="read"/>
            <method name="GetRole"><arg type="u" direction="out"/></method>
            <method name="GetRoleName"><arg type="s" direction="out"/></method>
            <method name="GetLocalizedRoleName"><arg type="s" direction="out"/></method>
            <method name="GetState"><arg type="au" direction="out"/></method>
            <method name="GetChildAtIndex"><arg type="i" direction="in"/><arg type="(so)" direction="out"/></method>
            <method name="GetChildren"><arg type="a(so)" direction="out"/></method>
            <method name="GetIndexInParent"><arg type="i" direction="out"/></method>
            <method name="GetInterfaces"><arg type="as" direction="out"/></method>
            <method name="GetAttributes"><arg type="a{ss}" direction="out"/></method>
            <method name="GetApplication"><arg type="(so)" direction="out"/></method>
          </interface>
          <interface name="org.a11y.atspi.Application">
            <property name="ToolkitName" type="s" access="read"/>
            <property name="Version" type="s" access="read"/>
            <property name="AtspiVersion" type="s" access="read"/>
            <property name="Id" type="i" access="read"/>
          </interface>
          <interface name="org.a11y.atspi.Component">
            <method name="GetExtents"><arg type="u" direction="in"/><arg type="(iiii)" direction="out"/></method>
            <method name="GetPosition"><arg type="u" direction="in"/><arg type="i" direction="out"/><arg type="i" direction="out"/></method>
            <method name="GetSize"><arg type="i" direction="out"/><arg type="i" direction="out"/></method>
            <method name="Contains"><arg type="i" direction="in"/><arg type="i" direction="in"/><arg type="u" direction="in"/><arg type="b" direction="out"/></method>
            <method name="GrabFocus"><arg type="b" direction="out"/></method>
            <method name="ScrollTo"><arg type="u" direction="in"/><arg type="b" direction="out"/></method>
          </interface>
          <interface name="org.a11y.atspi.Action">
            <property name="NActions" type="i" access="read"/>
            <method name="GetName"><arg type="i" direction="in"/><arg type="s" direction="out"/></method>
            <method name="GetDescription"><arg type="i" direction="in"/><arg type="s" direction="out"/></method>
            <method name="GetKeyBinding"><arg type="i" direction="in"/><arg type="s" direction="out"/></method>
            <method name="GetActions"><arg type="a(sss)" direction="out"/></method>
            <method name="DoAction"><arg type="i" direction="in"/><arg type="b" direction="out"/></method>
          </interface>
          <interface name="org.a11y.atspi.Value">
            <property name="CurrentValue" type="d" access="read"/>
            <property name="MinimumValue" type="d" access="read"/>
            <property name="MaximumValue" type="d" access="read"/>
            <property name="MinimumIncrement" type="d" access="read"/>
          </interface>
          <interface name="org.a11y.atspi.Text">
            <property name="CharacterCount" type="i" access="read"/>
            <property name="CaretOffset" type="i" access="read"/>
            <method name="GetText"><arg type="i" direction="in"/><arg type="i" direction="in"/><arg type="s" direction="out"/></method>
            <method name="GetNSelections"><arg type="i" direction="out"/></method>
            <method name="GetSelection"><arg type="i" direction="in"/><arg type="i" direction="out"/><arg type="i" direction="out"/></method>
          </interface>
          <interface name="org.a11y.atspi.EditableText">
            <method name="SetTextContents"><arg type="s" direction="in"/><arg type="b" direction="out"/></method>
          </interface>
        </node>
        """;
}
