using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using AwAUI.Graphics;
using AwAUI.Platform;

namespace AwAUI.HarmonyOS;

/// <summary>
/// HarmonyOS PC / 2-in-1 窗口级原生菜单栏实现（<see cref="NativeMenuBar"/>）：
/// 将 <see cref="NativeMenu"/> / <see cref="NativeMenuItem"/> 树扁平化为稳定的整数项 ID 映射表，
/// 使用零反射、NativeAOT 安全的 JSON 序列化推送给 <see cref="OhosHostBridge.SetWindowMenuBar"/>，
/// 并接收 ArkTS / NAPI 的 <c>awaui_ohos_menu_item_clicked</c> 回调派发 <see cref="NativeMenuItem.Click"/>。
/// </summary>
public sealed class OhosNativeMenuBar : NativeMenuBar, IDisposable
{
    readonly int _windowId;
    readonly OhosHostBridge _hostBridge;
    readonly object _gate = new();
    readonly OhosMenuTreeState _tree;
    NativeMenu? _menu;
    string _currentMenuJson = OhosMenuTreeState.EmptyMenuJson;
    bool _disposed;

    internal OhosNativeMenuBar(int windowId, OhosHostBridge hostBridge)
    {
        _windowId = windowId;
        _hostBridge = hostBridge ?? throw new ArgumentNullException(nameof(hostBridge));
        _tree = new OhosMenuTreeState(OnMenuChanged);
    }

    /// <summary>所属窗口 ID。</summary>
    public int WindowId => _windowId;

    /// <summary>最近一次同步给宿主的 JSON 菜单树快照。</summary>
    public string CurrentMenuJson
    {
        get { lock (_gate) return _currentMenuJson; }
    }

    public override NativeMenu? Menu
    {
        get { lock (_gate) return _menu; }
        set
        {
            string json;
            lock (_gate)
            {
                if (_disposed) return;
                _menu = value;
                _currentMenuJson = _tree.Rebuild(value) ?? OhosMenuTreeState.EmptyMenuJson;
                json = _currentMenuJson;
            }
            _hostBridge.SetWindowMenuBar(_windowId, json);
        }
    }

    /// <summary>查询已注册菜单项对应的稳定整数 ID；未找到时返回 false。</summary>
    public bool TryGetItemId(NativeMenuItem item, out int itemId)
    {
        if (item is null)
        {
            itemId = 0;
            return false;
        }
        lock (_gate)
            return _tree.TryGetItemId(item, out itemId);
    }

    /// <summary>按整数 ID 查找当前菜单树中的菜单项。</summary>
    public NativeMenuItem? FindItemById(int itemId)
    {
        lock (_gate)
            return _tree.FindItemById(itemId);
    }

    /// <summary>由 ArkTS / NAPI 回调调用指定 ID 的菜单项；禁用项、分隔线或不存在项返回 false。</summary>
    public bool InvokeItem(int itemId)
    {
        NativeMenuItem? item;
        lock (_gate)
        {
            if (_disposed) return false;
            item = _tree.FindItemById(itemId);
        }
        if (item is null || item.IsSeparator || !item.IsEnabled)
            return false;

        item.RaiseClick();
        return true;
    }

    void OnMenuChanged()
    {
        string json;
        lock (_gate)
        {
            if (_disposed) return;
            _currentMenuJson = _tree.Rebuild(_menu) ?? OhosMenuTreeState.EmptyMenuJson;
            json = _currentMenuJson;
        }
        _hostBridge.SetWindowMenuBar(_windowId, json);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _menu = null;
            _tree.Clear();
            _currentMenuJson = OhosMenuTreeState.EmptyMenuJson;
        }
    }
}

/// <summary>
/// HarmonyOS PC / 2-in-1 系统托盘图标工厂（<see cref="TrayIconProvider"/>），
/// 经 <see cref="OhosPlatform.GetService{T}"/> 查询并维护全部活跃 <see cref="OhosTrayIcon"/> 路由表。
/// </summary>
public sealed class OhosTrayIconProvider : TrayIconProvider
{
    readonly OhosHostBridge _hostBridge;
    readonly object _gate = new();
    readonly Dictionary<int, OhosTrayIcon> _icons = new();
    int _nextTrayId;

    internal OhosTrayIconProvider(OhosHostBridge hostBridge)
    {
        _hostBridge = hostBridge ?? throw new ArgumentNullException(nameof(hostBridge));
    }

    public override TrayIcon Create()
    {
        int trayId = Interlocked.Increment(ref _nextTrayId);
        var icon = new OhosTrayIcon(this, trayId, _hostBridge);
        lock (_gate)
            _icons[trayId] = icon;
        icon.NotifyShown();
        return icon;
    }

    /// <summary>按 <see cref="OhosTrayIcon.TrayId"/> 查找活跃托盘图标。</summary>
    public OhosTrayIcon? FindTrayIcon(int trayId)
    {
        lock (_gate)
            return _icons.TryGetValue(trayId, out var icon) ? icon : null;
    }

    /// <summary>当前活跃的托盘图标快照。</summary>
    public IReadOnlyList<OhosTrayIcon> ActiveIcons
    {
        get
        {
            lock (_gate)
            {
                if (_icons.Count == 0) return Array.Empty<OhosTrayIcon>();
                var list = new OhosTrayIcon[_icons.Count];
                int idx = 0;
                foreach (var icon in _icons.Values)
                    list[idx++] = icon;
                return list;
            }
        }
    }

    internal void Unregister(int trayId, OhosTrayIcon icon)
    {
        lock (_gate)
        {
            if (_icons.TryGetValue(trayId, out var current) && ReferenceEquals(current, icon))
                _icons.Remove(trayId);
        }
    }

    internal void DisposeAll()
    {
        OhosTrayIcon[] snapshot;
        lock (_gate)
        {
            if (_icons.Count == 0) return;
            snapshot = new OhosTrayIcon[_icons.Count];
            int idx = 0;
            foreach (var icon in _icons.Values)
                snapshot[idx++] = icon;
            _icons.Clear();
        }

        for (int i = 0; i < snapshot.Length; i++)
            snapshot[i].Dispose();
    }
}

/// <summary>
/// HarmonyOS PC / 2-in-1 系统托盘 / 状态栏图标（<see cref="TrayIcon"/>）：
/// 管理托盘提示文本、可见性、右键上下文 <see cref="NativeMenu"/> 与左键点击回调，
/// 通过 <see cref="OhosHostBridge"/> 同步至 ArkTS 宿主层。
/// </summary>
public sealed class OhosTrayIcon : TrayIcon
{
    readonly OhosTrayIconProvider _provider;
    readonly OhosHostBridge _hostBridge;
    readonly object _gate = new();
    readonly OhosMenuTreeState _menuTree;
    Bitmap? _icon;
    string? _toolTip;
    NativeMenu? _menu;
    string? _currentMenuJson;
    bool _isVisible = true;
    bool _disposed;

    internal OhosTrayIcon(OhosTrayIconProvider provider, int trayId, OhosHostBridge hostBridge)
    {
        _provider = provider;
        TrayId = trayId;
        _hostBridge = hostBridge;
        _menuTree = new OhosMenuTreeState(OnMenuChanged);
    }

    /// <summary>托盘图标在当前 <see cref="OhosPlatform"/> 内的唯一 ID。</summary>
    public int TrayId { get; }

    /// <summary>当前托盘图标是否已释放。</summary>
    public bool IsDisposed
    {
        get { lock (_gate) return _disposed; }
    }

    /// <summary>最近一次同步给宿主的上下文菜单 JSON（无菜单时为 null）。</summary>
    public string? CurrentMenuJson
    {
        get { lock (_gate) return _currentMenuJson; }
    }

    public override Bitmap? Icon
    {
        get { lock (_gate) return _icon; }
        set
        {
            string tooltip;
            bool visible;
            string? menuJson;
            lock (_gate)
            {
                if (_disposed) return;
                _icon = value;
                tooltip = _toolTip ?? string.Empty;
                visible = _isVisible;
                menuJson = _currentMenuJson;
            }
            // 像素在锁外编码：位图可能较大，避免阻塞其它托盘属性更新。
            _hostBridge.SetTrayIconImage(TrayId, OhosImagePayload.FromBitmap(value));
            _hostBridge.UpdateTrayIcon(TrayId, tooltip, visible, menuJson);
        }
    }

    public override string? ToolTip
    {
        get { lock (_gate) return _toolTip; }
        set
        {
            string tooltip;
            bool visible;
            string? menuJson;
            lock (_gate)
            {
                if (_disposed) return;
                if (string.Equals(_toolTip, value, StringComparison.Ordinal)) return;
                _toolTip = value;
                tooltip = _toolTip ?? string.Empty;
                visible = _isVisible;
                menuJson = _currentMenuJson;
            }
            _hostBridge.UpdateTrayIcon(TrayId, tooltip, visible, menuJson);
        }
    }

    public override NativeMenu? Menu
    {
        get { lock (_gate) return _menu; }
        set
        {
            string tooltip;
            bool visible;
            string? menuJson;
            lock (_gate)
            {
                if (_disposed) return;
                _menu = value;
                _currentMenuJson = _menuTree.Rebuild(value);
                tooltip = _toolTip ?? string.Empty;
                visible = _isVisible;
                menuJson = _currentMenuJson;
            }
            _hostBridge.UpdateTrayIcon(TrayId, tooltip, visible, menuJson);
        }
    }

    public override bool IsVisible
    {
        get { lock (_gate) return _isVisible; }
        set
        {
            string tooltip;
            string? menuJson;
            lock (_gate)
            {
                if (_disposed || _isVisible == value) return;
                _isVisible = value;
                tooltip = _toolTip ?? string.Empty;
                menuJson = _currentMenuJson;
            }
            _hostBridge.UpdateTrayIcon(TrayId, tooltip, value, menuJson);
        }
    }

    /// <summary>查询托盘上下文菜单项的稳定整数 ID；未找到时返回 false。</summary>
    public bool TryGetMenuItemId(NativeMenuItem item, out int itemId)
    {
        if (item is null)
        {
            itemId = 0;
            return false;
        }
        lock (_gate)
            return _menuTree.TryGetItemId(item, out itemId);
    }

    /// <summary>由 ArkTS / NAPI 回调派发托盘左键点击事件。</summary>
    public bool InvokeClick()
    {
        lock (_gate)
        {
            if (_disposed) return false;
        }
        OnClicked();
        return true;
    }

    /// <summary>由 ArkTS / NAPI 回调派发托盘上下文菜单项点击；禁用项、分隔线或不存在项返回 false。</summary>
    public bool InvokeMenuItem(int itemId)
    {
        NativeMenuItem? item;
        lock (_gate)
        {
            if (_disposed) return false;
            item = _menuTree.FindItemById(itemId);
        }
        if (item is null || item.IsSeparator || !item.IsEnabled)
            return false;

        item.RaiseClick();
        return true;
    }

    internal void NotifyShown()
    {
        string tooltip;
        string? menuJson;
        lock (_gate)
        {
            if (_disposed) return;
            tooltip = _toolTip ?? string.Empty;
            menuJson = _currentMenuJson;
        }
        _hostBridge.ShowTrayIcon(TrayId, tooltip, menuJson);
    }

    void OnMenuChanged()
    {
        string tooltip;
        bool visible;
        string? menuJson;
        lock (_gate)
        {
            if (_disposed) return;
            _currentMenuJson = _menuTree.Rebuild(_menu);
            tooltip = _toolTip ?? string.Empty;
            visible = _isVisible;
            menuJson = _currentMenuJson;
        }
        _hostBridge.UpdateTrayIcon(TrayId, tooltip, visible, menuJson);
    }

    public override void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _isVisible = false;
            _menu = null;
            _currentMenuJson = null;
            _menuTree.Clear();
        }
        _provider.Unregister(TrayId, this);
        _hostBridge.HideTrayIcon(TrayId);
    }
}

/// <summary>
/// 内部菜单树扁平化与确定性 AOT-safe JSON 序列化器（零反射、支持嵌套子菜单与循环保护）。
/// </summary>
internal sealed class OhosMenuTreeState
{
    public const string EmptyMenuJson = "{\"items\":[]}";

    readonly Action _onChanged;
    readonly Dictionary<int, NativeMenuItem> _itemsById = new();
    readonly Dictionary<NativeMenuItem, int> _idsByItem = new();
    readonly List<NativeMenu> _subscribedMenus = new();

    public OhosMenuTreeState(Action onChanged)
    {
        _onChanged = onChanged;
    }

    public string? Rebuild(NativeMenu? root)
    {
        UnsubscribeAll();
        _itemsById.Clear();
        _idsByItem.Clear();

        if (root is null)
            return null;

        int nextId = 1;
        var visited = new HashSet<NativeMenu>();
        var sb = new StringBuilder(256);
        sb.Append("{\"items\":");
        AppendMenuItems(sb, root, ref nextId, visited);
        sb.Append('}');
        return sb.ToString();
    }

    public bool TryGetItemId(NativeMenuItem item, out int itemId) =>
        _idsByItem.TryGetValue(item, out itemId);

    public NativeMenuItem? FindItemById(int itemId) =>
        _itemsById.TryGetValue(itemId, out var item) ? item : null;

    public void Clear()
    {
        UnsubscribeAll();
        _itemsById.Clear();
        _idsByItem.Clear();
    }

    void AppendMenuItems(StringBuilder sb, NativeMenu menu, ref int nextId, HashSet<NativeMenu> visited)
    {
        if (!visited.Add(menu))
        {
            sb.Append("[]");
            return;
        }

        menu.Changed += _onChanged;
        _subscribedMenus.Add(menu);

        sb.Append('[');
        bool first = true;
        var items = menu.Items;
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item is null) continue;

            if (!first) sb.Append(',');
            first = false;

            if (item.IsSeparator)
            {
                sb.Append("{\"separator\":true}");
                continue;
            }

            int id = nextId++;
            _itemsById[id] = item;
            _idsByItem[item] = id;

            sb.Append("{\"id\":");
            sb.Append(id.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"text\":\"");
            AppendJsonEscaped(sb, StripMnemonic(item.Text));
            sb.Append("\",\"enabled\":");
            sb.Append(item.IsEnabled ? "true" : "false");

            if (item.IsChecked.HasValue)
            {
                sb.Append(",\"checked\":");
                sb.Append(item.IsChecked.Value ? "true" : "false");
            }

            if (!string.IsNullOrEmpty(item.Gesture))
            {
                sb.Append(",\"shortcut\":\"");
                AppendJsonEscaped(sb, item.Gesture!);
                sb.Append('"');
            }

            if (item.Role != NativeMenuItemRole.None)
            {
                sb.Append(",\"role\":\"");
                sb.Append(FormatRole(item.Role));
                sb.Append('"');
            }

            if (item.Submenu is not null)
            {
                sb.Append(",\"items\":");
                AppendMenuItems(sb, item.Submenu, ref nextId, visited);
            }

            sb.Append('}');
        }
        sb.Append(']');
    }

    void UnsubscribeAll()
    {
        for (int i = 0; i < _subscribedMenus.Count; i++)
            _subscribedMenus[i].Changed -= _onChanged;
        _subscribedMenus.Clear();
    }

    static string FormatRole(NativeMenuItemRole role) => role switch
    {
        NativeMenuItemRole.About => "about",
        NativeMenuItemRole.Preferences => "preferences",
        NativeMenuItemRole.Services => "services",
        NativeMenuItemRole.Hide => "hide",
        NativeMenuItemRole.HideOthers => "hideOthers",
        NativeMenuItemRole.ShowAll => "showAll",
        NativeMenuItemRole.Quit => "quit",
        _ => "none",
    };

    static string StripMnemonic(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        if (text!.IndexOf('&') < 0) return text;
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '&' && i + 1 < text.Length && text[i + 1] == '&')
            {
                sb.Append('&');
                i++;
            }
            else if (c != '&')
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    internal static void AppendJsonEscaped(StringBuilder sb, string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20)
                    {
                        sb.Append("\\u");
                        sb.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(c);
                    }
                    break;
            }
        }
    }
}
