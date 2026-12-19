using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using AwAUI.Platform;

namespace AwAUI.Linux.Shared;

/// <summary><c>com.canonical.dbusmenu</c> 与 <c>com.canonical.AppMenu.Registrar</c> 的常量（design/59 §4.2）。</summary>
internal static class LinuxDBusMenuConstants
{
    public const string DBusMenuInterface = "com.canonical.dbusmenu";
    public const string RegistrarService = "com.canonical.AppMenu.Registrar";
    public const string RegistrarPath = "/com/canonical/AppMenu/Registrar";
    public const string RegistrarInterface = "com.canonical.AppMenu.Registrar";
    public const string PropertiesInterface = "org.freedesktop.DBus.Properties";
    public const string IntrospectableInterface = "org.freedesktop.DBus.Introspectable";
    public const string PeerInterface = "org.freedesktop.DBus.Peer";

    /// <summary>注册器（全局菜单面板）启动 / 重启 / 退出时的通知。</summary>
    public const string RegistrarMatchRule =
        "type='signal',interface='org.freedesktop.DBus',member='NameOwnerChanged',arg0='com.canonical.AppMenu.Registrar'";

    /// <summary>窗口菜单对象路径（与 libdbusmenu / Qt 的惯例一致，每个窗口一个对象）。</summary>
    public static string ObjectPathFor(uint windowId) =>
        "/com/canonical/menu/" + windowId.ToString("X", CultureInfo.InvariantCulture);
}

/// <summary>
/// <c>com.canonical.dbusmenu</c> 的纯逻辑菜单模型（design/59 §4.2，与总线无关，可离线测试）：
/// <list type="bullet">
/// <item><b>稳定 ID</b>：同一个 <see cref="NativeMenuItem"/> 实例在多次重建之间保持同一 ID（根为 0），新项分配递增 ID，从不复用；</item>
/// <item><b>增量通知</b>：重建后结构（任一节点的子 ID 序列）变化时给出 <c>LayoutUpdated</c>，否则只给出属性差异
/// （<c>ItemsPropertiesUpdated</c> 的已更新 / 已移除属性）；</item>
/// <item><b>属性映射</b>：<c>type</c>、带 <c>_</c> 助记符的 <c>label</c>、<c>enabled</c>、<c>visible</c>、
/// <c>toggle-type</c> / <c>toggle-state</c>、<c>shortcut</c>、<c>children-display</c>；</item>
/// <item><b>方法</b>：GetLayout / GetGroupProperties / GetProperty / Event / EventGroup / AboutToShow / AboutToShowGroup
/// 以及 Properties / Introspectable / Peer。</item>
/// </list>
/// 只在 UI 线程上访问（宿主负责把总线读线程上的调用转发过来）。
/// 宿主：<c>LinuxNativeMenuBar</c>（窗口全局菜单）与 <c>LinuxSniTrayIcon</c>（托盘上下文菜单）。
/// </summary>
internal sealed class LinuxDBusMenuModel
{
    sealed class Node
    {
        public Node(int id, NativeMenuItem? item)
        {
            Id = id;
            Item = item;
        }

        public readonly int Id;
        public readonly NativeMenuItem? Item;
        public readonly List<Node> Children = new();
        public SortedDictionary<string, object> Properties = new(StringComparer.Ordinal);
    }

    readonly Dictionary<NativeMenuItem, int> _idsByItem = new(ReferenceEqualityComparer.Instance);
    Dictionary<int, Node> _byId = new();
    int _nextId = 1;
    uint _revision = 1;

    public LinuxDBusMenuModel()
    {
        _byId[0] = new Node(0, null) { Properties = ComputeProperties(null, hasChildren: false) };
    }

    /// <summary>当前布局修订号（<c>GetLayout</c> 与 <c>LayoutUpdated</c> 的 revision）。</summary>
    public uint Revision => _revision;

    /// <summary>当前项数（不含根）。</summary>
    public int ItemCount => _byId.Count - 1;

    /// <summary>按 ID 查菜单项；根或未知 ID 返回 false。</summary>
    public bool TryGetItem(int id, out NativeMenuItem? item)
    {
        item = null;
        if (!_byId.TryGetValue(id, out var node) || node.Item is null) return false;
        item = node.Item;
        return true;
    }

    /// <summary>菜单项当前的 ID；不在模型中时返回 -1。</summary>
    public int GetId(NativeMenuItem item) =>
        item is not null && _idsByItem.TryGetValue(item, out int id) && _byId.ContainsKey(id) ? id : -1;

    // ------------------------------------------------------------ 重建与差异

    /// <summary>
    /// 按新的菜单模型重建树。返回需要发出的信号：结构变化时为 <c>LayoutUpdated(revision, 0)</c>；
    /// 只有属性变化时为 <c>ItemsPropertiesUpdated</c>；完全没变化时为 null。
    /// </summary>
    public LinuxDBusMenuUpdate? Rebuild(NativeMenu? menu)
    {
        var oldById = _byId;
        var newById = new Dictionary<int, Node>();
        var root = new Node(0, null);
        newById[0] = root;
        var seen = new HashSet<NativeMenuItem>(ReferenceEqualityComparer.Instance);
        if (menu is not null) Populate(root, menu, newById, seen);
        root.Properties = ComputeProperties(null, root.Children.Count > 0);

        // 移除不再出现的项的 ID（ID 不复用，_nextId 单调递增）
        if (_idsByItem.Count > seen.Count)
        {
            var stale = new List<NativeMenuItem>();
            foreach (var kv in _idsByItem)
                if (!seen.Contains(kv.Key)) stale.Add(kv.Key);
            for (int i = 0; i < stale.Count; i++) _idsByItem.Remove(stale[i]);
        }

        bool structureChanged = oldById.Count != newById.Count;
        if (!structureChanged)
        {
            foreach (var kv in newById)
            {
                if (!oldById.TryGetValue(kv.Key, out var old) || !SameChildren(old, kv.Value))
                {
                    structureChanged = true;
                    break;
                }
            }
        }

        _byId = newById;

        if (structureChanged)
        {
            unchecked { _revision++; }
            if (_revision == 0) _revision = 1;
            return LinuxDBusMenuUpdate.Layout(_revision, 0);
        }

        var updated = new List<KeyValuePair<int, IReadOnlyList<string>>>();
        var removed = new List<KeyValuePair<int, IReadOnlyList<string>>>();
        foreach (var kv in newById)
        {
            var old = oldById[kv.Key];
            DiffProperties(old.Properties, kv.Value.Properties, out var changedKeys, out var removedKeys);
            if (changedKeys.Count > 0) updated.Add(new KeyValuePair<int, IReadOnlyList<string>>(kv.Key, changedKeys));
            if (removedKeys.Count > 0) removed.Add(new KeyValuePair<int, IReadOnlyList<string>>(kv.Key, removedKeys));
        }
        if (updated.Count == 0 && removed.Count == 0) return null;
        return LinuxDBusMenuUpdate.Properties(updated, removed);
    }

    void Populate(Node parent, NativeMenu menu, Dictionary<int, Node> byId, HashSet<NativeMenuItem> seen)
    {
        for (int i = 0; i < menu.Items.Count; i++)
        {
            var item = menu.Items[i];
            // null 项或同一实例重复出现（含子菜单环）时跳过：一个 dbusmenu ID 只能对应树中的一个位置
            if (item is null || !seen.Add(item)) continue;
            if (!_idsByItem.TryGetValue(item, out int id))
            {
                id = _nextId++;
                _idsByItem[item] = id;
            }
            var node = new Node(id, item);
            parent.Children.Add(node);
            byId[id] = node;
            if (!item.IsSeparator && item.Submenu is { } sub) Populate(node, sub, byId, seen);
            node.Properties = ComputeProperties(item, node.Children.Count > 0);
        }
    }

    static bool SameChildren(Node a, Node b)
    {
        if (a.Children.Count != b.Children.Count) return false;
        for (int i = 0; i < a.Children.Count; i++)
            if (a.Children[i].Id != b.Children[i].Id) return false;
        return true;
    }

    static void DiffProperties(SortedDictionary<string, object> before, SortedDictionary<string, object> after,
        out List<string> changed, out List<string> removed)
    {
        changed = new List<string>();
        removed = new List<string>();
        foreach (var kv in after)
            if (!before.TryGetValue(kv.Key, out var old) || !ValueEquals(old, kv.Value)) changed.Add(kv.Key);
        foreach (var kv in before)
            if (!after.ContainsKey(kv.Key)) removed.Add(kv.Key);
    }

    static bool ValueEquals(object a, object b)
    {
        if (a is string[] sa && b is string[] sb)
        {
            if (sa.Length != sb.Length) return false;
            for (int i = 0; i < sa.Length; i++)
                if (!string.Equals(sa[i], sb[i], StringComparison.Ordinal)) return false;
            return true;
        }
        return a.Equals(b);
    }

    // ------------------------------------------------------------ 属性映射

    /// <summary>
    /// 菜单项 → dbusmenu 属性（值为 string / bool / int / string[]（单个快捷键和弦））。
    /// <paramref name="item"/> 为 null 表示根节点。
    /// </summary>
    internal static SortedDictionary<string, object> ComputeProperties(NativeMenuItem? item, bool hasChildren)
    {
        var props = new SortedDictionary<string, object>(StringComparer.Ordinal);
        if (item is null)
        {
            props["children-display"] = "submenu";
            return props;
        }
        if (item.IsSeparator)
        {
            props["type"] = "separator";
            props["visible"] = true;
            return props;
        }

        props["type"] = "standard";
        props["label"] = FormatLabel(item.Text);
        props["enabled"] = item.IsEnabled;
        props["visible"] = true;
        if (item.IsChecked is bool isChecked)
        {
            props["toggle-type"] = "checkmark";
            props["toggle-state"] = isChecked ? 1 : 0;
        }
        var shortcut = ParseShortcut(item.Gesture);
        if (shortcut.Length > 0) props["shortcut"] = shortcut;
        if (hasChildren || item.Submenu is not null) props["children-display"] = "submenu";
        return props;
    }

    /// <summary>
    /// 助记符转换：AwAUI 模型用 <c>&amp;</c> 标记助记符（<c>&amp;&amp;</c> 为字面 &amp;），dbusmenu 用 <c>_</c>（<c>__</c> 为字面下划线）。
    /// </summary>
    internal static string FormatLabel(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string src = text!;
        var sb = new StringBuilder(src.Length + 4);
        for (int i = 0; i < src.Length; i++)
        {
            char c = src[i];
            if (c == '_') sb.Append("__");
            else if (c == '&')
            {
                if (i + 1 < src.Length && src[i + 1] == '&') { sb.Append('&'); i++; }
                else if (i + 1 < src.Length) sb.Append('_');
                // 末尾孤立的 & 没有可标记的字符，直接丢弃
            }
            else sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>
    /// <c>aria-keyshortcuts</c> 风格的快捷键（<c>Control+Shift+S</c>、<c>Meta+Plus</c>、<c>Control++</c>）→ dbusmenu 单个和弦：
    /// 修饰键规范为 <c>Control</c> / <c>Alt</c> / <c>Shift</c> / <c>Super</c>（按此顺序），键名采用 GDK keyval 名称
    /// （<c>S</c>、<c>F5</c>、<c>Delete</c>、<c>Up</c>、<c>Page_Down</c>、<c>plus</c>……）。
    /// 空格分隔的多个备选只取第一个；无法解析（没有非修饰键）时返回空数组。
    /// </summary>
    internal static string[] ParseShortcut(string? gesture)
    {
        if (string.IsNullOrWhiteSpace(gesture)) return Array.Empty<string>();
        string g = gesture!.Trim();
        int space = g.IndexOf(' ');
        if (space > 0) g = g.Substring(0, space);

        // 拆分 '+'，但末尾的 "++" 表示按键本身是 '+'
        var parts = new List<string>();
        string? trailingKey = null;
        if (g == "+") trailingKey = "+";
        else if (g.EndsWith("++", StringComparison.Ordinal))
        {
            trailingKey = "+";
            g = g.Substring(0, g.Length - 2);
        }
        foreach (var raw in g.Split('+'))
        {
            string t = raw.Trim();
            if (t.Length > 0) parts.Add(t);
        }
        if (trailingKey is not null) parts.Add(trailingKey);

        bool control = false, alt = false, shift = false, super = false;
        string? key = null;
        for (int i = 0; i < parts.Count; i++)
        {
            string t = parts[i];
            switch (t.ToLowerInvariant())
            {
                case "control": case "ctrl": control = true; continue;
                case "alt": case "option": case "altgraph": alt = true; continue;
                case "shift": shift = true; continue;
                case "meta": case "super": case "cmd": case "command": case "win": case "os": super = true; continue;
            }
            key = MapKeyName(t); // 多个非修饰键时以最后一个为准
        }
        if (string.IsNullOrEmpty(key)) return Array.Empty<string>();

        var chord = new List<string>(5);
        if (control) chord.Add("Control");
        if (alt) chord.Add("Alt");
        if (shift) chord.Add("Shift");
        if (super) chord.Add("Super");
        chord.Add(key!);
        return chord.ToArray();
    }

    static string MapKeyName(string token)
    {
        if (token.Length == 1)
        {
            char c = token[0];
            if (c is >= 'a' and <= 'z') return char.ToUpperInvariant(c).ToString();
            switch (c)
            {
                case '+': return "plus";
                case '-': return "minus";
                case '=': return "equal";
                case ',': return "comma";
                case '.': return "period";
                case '/': return "slash";
                case '\\': return "backslash";
                case ';': return "semicolon";
                case '\'': return "apostrophe";
                case '`': return "grave";
                case '[': return "bracketleft";
                case ']': return "bracketright";
                case ' ': return "space";
            }
            return token;
        }
        switch (token.ToLowerInvariant())
        {
            case "arrowup": case "up": return "Up";
            case "arrowdown": case "down": return "Down";
            case "arrowleft": case "left": return "Left";
            case "arrowright": case "right": return "Right";
            case "enter": case "return": return "Return";
            case "escape": case "esc": return "Escape";
            case "backspace": return "BackSpace";
            case "pageup": return "Page_Up";
            case "pagedown": return "Page_Down";
            case "space": case "spacebar": return "space";
            case "plus": return "plus";
            case "minus": return "minus";
            case "delete": case "del": return "Delete";
            case "insert": case "ins": return "Insert";
            case "home": return "Home";
            case "end": return "End";
            case "tab": return "Tab";
            case "printscreen": return "Print";
            case "pause": return "Pause";
            case "contextmenu": return "Menu";
        }
        // F1–F24 及其余命名键原样保留
        return token;
    }

    // ------------------------------------------------------------ 序列化

    static LinuxDBusValue ToDBus(object value) => value switch
    {
        string s => LinuxDBusValue.String(s),
        bool b => LinuxDBusValue.Boolean(b),
        int i => LinuxDBusValue.Int32(i),
        string[] chord => LinuxDBusValue.Array("as", new[] { LinuxDBusValue.Array("s", ToStrings(chord)) }),
        _ => LinuxDBusValue.String(value.ToString() ?? ""),
    };

    static LinuxDBusValue[] ToStrings(string[] values)
    {
        var items = new LinuxDBusValue[values.Length];
        for (int i = 0; i < values.Length; i++) items[i] = LinuxDBusValue.String(values[i]);
        return items;
    }

    static LinuxDBusValue PropertiesDict(Node node, HashSet<string>? filter, IReadOnlyList<string>? only = null)
    {
        var entries = new List<LinuxDBusValue>(node.Properties.Count);
        if (only is not null)
        {
            for (int i = 0; i < only.Count; i++)
            {
                if (node.Properties.TryGetValue(only[i], out var v))
                    entries.Add(LinuxDBusValue.DictEntry(LinuxDBusValue.String(only[i]), LinuxDBusValue.Variant(ToDBus(v))));
            }
        }
        else
        {
            foreach (var kv in node.Properties)
            {
                if (filter is not null && filter.Count > 0 && !filter.Contains(kv.Key)) continue;
                entries.Add(LinuxDBusValue.DictEntry(LinuxDBusValue.String(kv.Key), LinuxDBusValue.Variant(ToDBus(kv.Value))));
            }
        }
        return LinuxDBusValue.Array("{sv}", entries);
    }

    LinuxDBusValue SerializeNode(Node node, int depth, HashSet<string>? filter)
    {
        var children = new List<LinuxDBusValue>(depth == 0 ? 0 : node.Children.Count);
        if (depth != 0)
        {
            int next = depth < 0 ? -1 : depth - 1;
            for (int i = 0; i < node.Children.Count; i++)
                children.Add(LinuxDBusValue.Variant(SerializeNode(node.Children[i], next, filter)));
        }
        return LinuxDBusValue.Struct(LinuxDBusValue.Int32(node.Id), PropertiesDict(node, filter), LinuxDBusValue.Array("v", children));
    }

    /// <summary><c>GetLayout</c> 的布局 <c>(ia{sv}av)</c>；未知父 ID 返回 null。depth：-1 为全部，0 为不含子项。</summary>
    public LinuxDBusValue? BuildLayout(int parentId, int depth, HashSet<string>? filter = null) =>
        _byId.TryGetValue(parentId, out var node) ? SerializeNode(node, depth, filter) : null;

    /// <summary><c>GetGroupProperties</c> 的结果 <c>a(ia{sv})</c>；ID 列表为空时返回全部项。未知 ID 被跳过。</summary>
    public LinuxDBusValue BuildGroupProperties(IReadOnlyList<int> ids, HashSet<string>? filter = null)
    {
        var results = new List<LinuxDBusValue>();
        if (ids.Count == 0)
        {
            foreach (var node in _byId.Values)
                results.Add(LinuxDBusValue.Struct(LinuxDBusValue.Int32(node.Id), PropertiesDict(node, filter)));
        }
        else
        {
            for (int i = 0; i < ids.Count; i++)
                if (_byId.TryGetValue(ids[i], out var node))
                    results.Add(LinuxDBusValue.Struct(LinuxDBusValue.Int32(node.Id), PropertiesDict(node, filter)));
        }
        return LinuxDBusValue.Array("(ia{sv})", results);
    }

    /// <summary>单个属性值（未包 variant）；ID 或属性不存在时返回 null。</summary>
    public LinuxDBusValue? GetProperty(int id, string name) =>
        _byId.TryGetValue(id, out var node) && node.Properties.TryGetValue(name, out var v) ? ToDBus(v) : null;

    /// <summary>为 <see cref="LinuxDBusMenuUpdate"/> 生成信号消息（LayoutUpdated 或 ItemsPropertiesUpdated）。</summary>
    public LinuxDBusMessage BuildSignal(string objectPath, LinuxDBusMenuUpdate update)
    {
        if (update.IsLayout)
        {
            return LinuxDBusMessage.Signal(objectPath, LinuxDBusMenuConstants.DBusMenuInterface, "LayoutUpdated",
                LinuxDBusValue.UInt32(update.Revision), LinuxDBusValue.Int32(update.ParentId));
        }
        var updated = new List<LinuxDBusValue>(update.Updated.Count);
        for (int i = 0; i < update.Updated.Count; i++)
        {
            var kv = update.Updated[i];
            if (!_byId.TryGetValue(kv.Key, out var node)) continue;
            updated.Add(LinuxDBusValue.Struct(LinuxDBusValue.Int32(kv.Key), PropertiesDict(node, null, kv.Value)));
        }
        var removed = new List<LinuxDBusValue>(update.Removed.Count);
        for (int i = 0; i < update.Removed.Count; i++)
        {
            var kv = update.Removed[i];
            var names = new LinuxDBusValue[kv.Value.Count];
            for (int j = 0; j < names.Length; j++) names[j] = LinuxDBusValue.String(kv.Value[j]);
            removed.Add(LinuxDBusValue.Struct(LinuxDBusValue.Int32(kv.Key), LinuxDBusValue.Array("s", names)));
        }
        return LinuxDBusMessage.Signal(objectPath, LinuxDBusMenuConstants.DBusMenuInterface, "ItemsPropertiesUpdated",
            LinuxDBusValue.Array("(ia{sv})", updated), LinuxDBusValue.Array("(ias)", removed));
    }

    // ------------------------------------------------------------ 方法分发

    /// <summary>
    /// 处理发到菜单对象上的方法调用，返回 MethodReturn 或 Error 消息（ReplySerial 已填好）。
    /// <c>Event("clicked")</c> 在当前线程同步触发 <see cref="NativeMenuItem.RaiseClick"/>，调用方须保证在 UI 线程上调用。
    /// </summary>
    public LinuxDBusMessage HandleCall(LinuxDBusMessage call)
    {
        string iface = call.Interface ?? "";
        string member = call.Member ?? "";
        var body = call.Body;

        if (iface == LinuxDBusMenuConstants.PeerInterface)
        {
            if (member == "Ping") return LinuxDBusMessage.MethodReturn(call.Serial);
            if (member == "GetMachineId") return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.String(""));
            return UnknownMethod(call, iface, member);
        }

        if (iface == LinuxDBusMenuConstants.IntrospectableInterface)
        {
            return member == "Introspect"
                ? LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.String(IntrospectionXml))
                : UnknownMethod(call, iface, member);
        }

        if (iface == LinuxDBusMenuConstants.PropertiesInterface)
        {
            if (member == "Get" && body.Count >= 2)
            {
                var value = GetObjectProperty(body[1].AsString());
                return value is not null
                    ? LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Variant(value))
                    : LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.InvalidArgs", $"Unknown property '{body[1].AsString()}'.");
            }
            if (member == "GetAll")
            {
                var entries = new List<LinuxDBusValue>(ObjectPropertyNames.Length);
                foreach (var name in ObjectPropertyNames)
                    entries.Add(LinuxDBusValue.DictEntry(LinuxDBusValue.String(name), LinuxDBusValue.Variant(GetObjectProperty(name)!)));
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Array("{sv}", entries));
            }
            if (member == "Set")
                return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.PropertyReadOnly", "dbusmenu properties are read-only.");
            return UnknownMethod(call, iface, member);
        }

        // 部分客户端不带接口名调用；按 dbusmenu 处理
        if (iface.Length != 0 && iface != LinuxDBusMenuConstants.DBusMenuInterface)
            return UnknownMethod(call, iface, member);

        switch (member)
        {
            case "GetLayout":
            {
                int parentId = body.Count > 0 ? body[0].AsInt32() : 0;
                int depth = body.Count > 1 ? body[1].AsInt32() : -1;
                var filter = body.Count > 2 ? StringSet(body[2]) : null;
                var layout = BuildLayout(parentId, depth, filter);
                return layout is not null
                    ? LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.UInt32(_revision), layout)
                    : LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.InvalidArgs", $"Unknown menu id {parentId}.");
            }
            case "GetGroupProperties":
            {
                var ids = body.Count > 0 ? IntList(body[0]) : new List<int>();
                var filter = body.Count > 1 ? StringSet(body[1]) : null;
                return LinuxDBusMessage.MethodReturn(call.Serial, BuildGroupProperties(ids, filter));
            }
            case "GetProperty":
            {
                int id = body.Count > 0 ? body[0].AsInt32() : -1;
                string name = body.Count > 1 ? body[1].AsString() : "";
                var value = GetProperty(id, name);
                return value is not null
                    ? LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Variant(value))
                    : LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.InvalidArgs", $"Unknown property '{name}' on item {id}.");
            }
            case "Event":
            {
                int id = body.Count > 0 ? body[0].AsInt32() : -1;
                string eventId = body.Count > 1 ? body[1].AsString() : "";
                if (!_byId.ContainsKey(id))
                    return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.InvalidArgs", $"Unknown menu id {id}.");
                DispatchEvent(id, eventId);
                return LinuxDBusMessage.MethodReturn(call.Serial);
            }
            case "EventGroup":
            {
                // a(isvu)：逐项分发，返回找不到的 ID；全部找不到时按规范报错
                var errors = new List<LinuxDBusValue>();
                int total = 0;
                if (body.Count > 0)
                {
                    foreach (var ev in body[0].Items)
                    {
                        if (ev.Items.Count < 2) continue;
                        total++;
                        int id = ev.Items[0].AsInt32();
                        if (!_byId.ContainsKey(id)) { errors.Add(LinuxDBusValue.Int32(id)); continue; }
                        DispatchEvent(id, ev.Items[1].AsString());
                    }
                }
                if (total > 0 && errors.Count == total)
                    return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.InvalidArgs", "None of the menu ids exist.");
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Array("i", errors));
            }
            case "AboutToShow":
            {
                int id = body.Count > 0 ? body[0].AsInt32() : -1;
                if (!_byId.ContainsKey(id))
                    return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.InvalidArgs", $"Unknown menu id {id}.");
                // 模型变化总是经 NativeMenu.Changed 主动推送，展开前不需要再更新布局
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Boolean(false));
            }
            case "AboutToShowGroup":
            {
                var errors = new List<LinuxDBusValue>();
                if (body.Count > 0)
                    foreach (var v in body[0].Items)
                        if (!_byId.ContainsKey(v.AsInt32())) errors.Add(LinuxDBusValue.Int32(v.AsInt32()));
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.EmptyArray("i"), LinuxDBusValue.Array("i", errors));
            }
        }
        return UnknownMethod(call, iface, member);
    }

    void DispatchEvent(int id, string eventId)
    {
        // 规范的事件：clicked / hovered / opened / closed；只有 clicked 对应 NativeMenuItem 的行为
        if (!string.Equals(eventId, "clicked", StringComparison.Ordinal)) return;
        if (_byId.TryGetValue(id, out var node) && node.Item is { } item && node.Item.Submenu is null)
            item.RaiseClick();
    }

    static readonly string[] ObjectPropertyNames = { "Version", "TextDirection", "Status", "IconThemePath" };

    static LinuxDBusValue? GetObjectProperty(string name) => name switch
    {
        "Version" => LinuxDBusValue.UInt32(3u),
        "TextDirection" => LinuxDBusValue.String("ltr"),
        "Status" => LinuxDBusValue.String("normal"),
        "IconThemePath" => LinuxDBusValue.EmptyArray("s"),
        _ => null,
    };

    static HashSet<string>? StringSet(LinuxDBusValue array)
    {
        if (array.Items.Count == 0) return null;
        var set = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < array.Items.Count; i++) set.Add(array.Items[i].AsString());
        return set;
    }

    static List<int> IntList(LinuxDBusValue array)
    {
        var list = new List<int>(array.Items.Count);
        for (int i = 0; i < array.Items.Count; i++) list.Add(array.Items[i].AsInt32());
        return list;
    }

    static LinuxDBusMessage UnknownMethod(LinuxDBusMessage call, string iface, string member) =>
        LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown method '{iface}.{member}'.");

    internal const string IntrospectionXml = """
        <!DOCTYPE node PUBLIC "-//freedesktop//DTD D-BUS Object Introspection 1.0//EN"
         "http://www.freedesktop.org/standards/dbus/1.0/introspect.dtd">
        <node>
          <interface name="com.canonical.dbusmenu">
            <property name="Version" type="u" access="read"/>
            <property name="TextDirection" type="s" access="read"/>
            <property name="Status" type="s" access="read"/>
            <property name="IconThemePath" type="as" access="read"/>
            <method name="GetLayout">
              <arg type="i" name="parentId" direction="in"/><arg type="i" name="recursionDepth" direction="in"/>
              <arg type="as" name="propertyNames" direction="in"/>
              <arg type="u" name="revision" direction="out"/><arg type="(ia{sv}av)" name="layout" direction="out"/>
            </method>
            <method name="GetGroupProperties">
              <arg type="ai" name="ids" direction="in"/><arg type="as" name="propertyNames" direction="in"/>
              <arg type="a(ia{sv})" name="properties" direction="out"/>
            </method>
            <method name="GetProperty">
              <arg type="i" name="id" direction="in"/><arg type="s" name="name" direction="in"/>
              <arg type="v" name="value" direction="out"/>
            </method>
            <method name="Event">
              <arg type="i" name="id" direction="in"/><arg type="s" name="eventId" direction="in"/>
              <arg type="v" name="data" direction="in"/><arg type="u" name="timestamp" direction="in"/>
            </method>
            <method name="EventGroup">
              <arg type="a(isvu)" name="events" direction="in"/><arg type="ai" name="idErrors" direction="out"/>
            </method>
            <method name="AboutToShow">
              <arg type="i" name="id" direction="in"/><arg type="b" name="needUpdate" direction="out"/>
            </method>
            <method name="AboutToShowGroup">
              <arg type="ai" name="ids" direction="in"/>
              <arg type="ai" name="updatesNeeded" direction="out"/><arg type="ai" name="idErrors" direction="out"/>
            </method>
            <signal name="ItemsPropertiesUpdated">
              <arg type="a(ia{sv})" name="updatedProps"/><arg type="a(ias)" name="removedProps"/>
            </signal>
            <signal name="LayoutUpdated"><arg type="u" name="revision"/><arg type="i" name="parent"/></signal>
            <signal name="ItemActivationRequested"><arg type="i" name="id"/><arg type="u" name="timestamp"/></signal>
          </interface>
          <interface name="org.freedesktop.DBus.Properties">
            <method name="Get"><arg type="s" direction="in"/><arg type="s" direction="in"/><arg type="v" direction="out"/></method>
            <method name="GetAll"><arg type="s" direction="in"/><arg type="a{sv}" direction="out"/></method>
          </interface>
          <interface name="org.freedesktop.DBus.Introspectable">
            <method name="Introspect"><arg type="s" direction="out"/></method>
          </interface>
        </node>
        """;
}

/// <summary><see cref="LinuxDBusMenuModel.Rebuild"/> 的结果：一次 LayoutUpdated，或一次 ItemsPropertiesUpdated。</summary>
internal sealed class LinuxDBusMenuUpdate
{
    static readonly IReadOnlyList<KeyValuePair<int, IReadOnlyList<string>>> None = Array.Empty<KeyValuePair<int, IReadOnlyList<string>>>();

    LinuxDBusMenuUpdate(bool isLayout, uint revision, int parentId,
        IReadOnlyList<KeyValuePair<int, IReadOnlyList<string>>> updated,
        IReadOnlyList<KeyValuePair<int, IReadOnlyList<string>>> removed)
    {
        IsLayout = isLayout;
        Revision = revision;
        ParentId = parentId;
        Updated = updated;
        Removed = removed;
    }

    public static LinuxDBusMenuUpdate Layout(uint revision, int parentId) => new(true, revision, parentId, None, None);

    public static LinuxDBusMenuUpdate Properties(
        IReadOnlyList<KeyValuePair<int, IReadOnlyList<string>>> updated,
        IReadOnlyList<KeyValuePair<int, IReadOnlyList<string>>> removed) => new(false, 0, 0, updated, removed);

    /// <summary>true：结构变化，发 <c>LayoutUpdated(Revision, ParentId)</c>；false：发 <c>ItemsPropertiesUpdated</c>。</summary>
    public bool IsLayout { get; }
    public uint Revision { get; }
    public int ParentId { get; }

    /// <summary>每项变化（新增或值改变）的属性名。</summary>
    public IReadOnlyList<KeyValuePair<int, IReadOnlyList<string>>> Updated { get; }

    /// <summary>每项被移除的属性名。</summary>
    public IReadOnlyList<KeyValuePair<int, IReadOnlyList<string>>> Removed { get; }
}
