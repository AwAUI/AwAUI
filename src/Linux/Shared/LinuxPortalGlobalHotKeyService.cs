using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Platform;
using AwAUI.Threading;
using Value = AwAUI.Linux.Shared.LinuxDBusValue;

namespace AwAUI.Linux.Shared;

/// <summary>
/// 基于 xdg-desktop-portal <c>org.freedesktop.portal.GlobalShortcuts</c> 的全局快捷键（Wayland、GTK 宿主）。
/// <para>
/// Wayland 不允许应用抓取全局键盘，只能向 portal 申请：<c>CreateSession</c> → <c>BindShortcuts</c>（桌面可能弹出确认框，
/// 并允许用户改绑），之后经 <c>Activated</c> 信号回调。因此 <see cref="Register"/> 立即返回句柄，绑定在后台异步完成；
/// 用户拒绝或改绑时句柄仍然有效，只是按下的组合键可能与请求的不同。
/// </para>
/// <para>
/// 早期 portal 版本每个会话只允许绑定一次，所以注册集合变化时关闭旧会话、用完整列表重新建立会话。
/// 没有 portal 或 portal 不提供 GlobalShortcuts 时 <see cref="IsSupported"/> 为 false，<see cref="Register"/> 返回 null。
/// </para>
/// </summary>
internal sealed class LinuxPortalGlobalHotKeyService : GlobalHotKeyService
{
    const string Service = "org.freedesktop.portal.Desktop";
    const string DesktopPath = "/org/freedesktop/portal/desktop";
    const string Interface = "org.freedesktop.portal.GlobalShortcuts";
    const string Request = "org.freedesktop.portal.Request";
    const string Session = "org.freedesktop.portal.Session";
    static readonly TimeSpan ResponseTimeout = TimeSpan.FromMinutes(2);

    readonly IDispatcher _dispatcher;
    readonly Func<string> _parentWindow;
    readonly object _gate = new();
    readonly Dictionary<string, Registration> _registrations = new(StringComparer.Ordinal);
    readonly Dictionary<string, TaskCompletionSource<IReadOnlyList<Value>>> _pendingRequests = new(StringComparer.Ordinal);
    LinuxDBusClient? _client;
    bool? _supported;
    string? _session;
    int _nextId;
    int _bindGeneration;
    bool _disposed;

    public LinuxPortalGlobalHotKeyService(IDispatcher dispatcher, Func<string>? parentWindow = null)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _parentWindow = parentWindow ?? (() => "");
    }

    /// <summary>portal 是否提供 GlobalShortcuts（首次访问时探测一次，最多阻塞约 3 秒）。</summary>
    public override bool IsSupported
    {
        get
        {
            lock (_gate)
            {
                if (_supported is { } known) return known;
                _supported = Connect();
                return _supported.Value;
            }
        }
    }

    public override GlobalHotKeyRegistration? Register(GlobalHotKeyGesture gesture, Action callback)
    {
        if (callback is null) throw new ArgumentNullException(nameof(callback));
        if (!IsSupported) return null;
        Registration registration;
        lock (_gate)
        {
            if (_disposed) return null;
            foreach (var existing in _registrations.Values)
                if (existing.Gesture == gesture) return null; // 与其他平台一致：同一组合只能注册一次
            string id = "awaui-" + (++_nextId).ToString(System.Globalization.CultureInfo.InvariantCulture);
            registration = new Registration(this, id, gesture, callback);
            _registrations[id] = registration;
        }
        ScheduleBind();
        return registration;
    }

    void Unregister(Registration registration)
    {
        lock (_gate)
        {
            if (!_registrations.Remove(registration.Id)) return;
        }
        ScheduleBind();
    }

    bool Connect()
    {
        try
        {
            var client = LinuxDBusTransport.TryConnectSessionBus();
            if (client is null) return false;
            client.AddMatch($"type='signal',sender='{Service}',interface='{Request}',member='Response'");
            client.AddMatch($"type='signal',sender='{Service}',interface='{Interface}',member='Activated'");
            client.StartReader(OnMessage);
            var version = client.Call(Service, DesktopPath, "org.freedesktop.DBus.Properties", "Get",
                Value.String(Interface), Value.String("version"));
            if (version.Type != LinuxDBusMessageType.MethodReturn)
            {
                client.Dispose();
                LinuxDiagnosticsLog.Write("HotKeys", "Desktop portal has no GlobalShortcuts interface.");
                return false;
            }
            _client = client;
            return true;
        }
        catch (Exception e) when (e is IOException or LinuxDBusException or UnauthorizedAccessException)
        {
            LinuxDiagnosticsLog.Write("HotKeys", $"GlobalShortcuts portal unavailable ({e.GetType().Name}).");
            return false;
        }
    }

    void ScheduleBind()
    {
        int generation = Interlocked.Increment(ref _bindGeneration);
        // 合并同一轮里的多次注册：稍等片刻再用完整列表绑定一次
        _ = Task.Run(async () =>
        {
            await Task.Delay(50).ConfigureAwait(false);
            if (generation != Volatile.Read(ref _bindGeneration)) return;
            try { await RebindAsync(generation).ConfigureAwait(false); }
            catch (Exception e) when (e is IOException or LinuxDBusException or TimeoutException or OperationCanceledException or InvalidOperationException)
            {
                LinuxDiagnosticsLog.Write("HotKeys", $"BindShortcuts failed ({e.GetType().Name}).");
            }
        });
    }

    async Task RebindAsync(int generation)
    {
        LinuxDBusClient client;
        string? oldSession;
        List<Registration> snapshot;
        lock (_gate)
        {
            if (_disposed || _client is null) return;
            client = _client;
            oldSession = _session;
            _session = null;
            snapshot = new List<Registration>(_registrations.Values);
        }
        if (oldSession is not null) CloseSession(client, oldSession);
        if (snapshot.Count == 0) return;

        string sender = client.UniqueName!.TrimStart(':').Replace('.', '_');
        string sessionToken = "awaui_s" + Guid.NewGuid().ToString("N");
        var created = await RequestAsync(client, sender, token => LinuxDBusMessage.MethodCall(Service, DesktopPath, Interface, "CreateSession",
            Options(("handle_token", Value.String(token)), ("session_handle_token", Value.String(sessionToken))))).ConfigureAwait(false);
        string? session = LookupString(created, "session_handle") ?? $"{DesktopPath}/session/{sender}/{sessionToken}";
        if (generation != Volatile.Read(ref _bindGeneration))
        {
            CloseSession(client, session);
            return;
        }

        var shortcuts = new List<Value>(snapshot.Count);
        foreach (var registration in snapshot)
        {
            var fields = new List<(string, Value)> { ("description", Value.String(registration.Gesture.ToString())) };
            if (LinuxShortcutTrigger.Format(registration.Gesture) is { } trigger) fields.Add(("preferred_trigger", Value.String(trigger)));
            shortcuts.Add(Value.Struct(Value.String(registration.Id), Options(fields.ToArray())));
        }
        lock (_gate) _session = session;
        await RequestAsync(client, sender, token => LinuxDBusMessage.MethodCall(Service, DesktopPath, Interface, "BindShortcuts",
            Value.ObjectPath(session), Value.Array("(sa{sv})", shortcuts), Value.String(_parentWindow()),
            Options(("handle_token", Value.String(token))))).ConfigureAwait(false);
        LinuxDiagnosticsLog.Write("HotKeys", $"Bound {snapshot.Count} global shortcut(s) through the portal.");
    }

    /// <summary>发起 portal 请求并等待对应 Request 对象的 Response 信号；返回结果字典（a{sv}）的条目。</summary>
    async Task<IReadOnlyList<Value>> RequestAsync(LinuxDBusClient client, string sender, Func<string, LinuxDBusMessage> create)
    {
        string token = "awaui_r" + Guid.NewGuid().ToString("N");
        string expected = $"{DesktopPath}/request/{sender}/{token}";
        var tcs = new TaskCompletionSource<IReadOnlyList<Value>>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate) _pendingRequests[expected] = tcs;
        try
        {
            var call = create(token);
            var reply = client.Call(call.Destination!, call.Path!, call.Interface!, call.Member!, ToArray(call.Body));
            if (reply.Type != LinuxDBusMessageType.MethodReturn)
                throw new LinuxDBusException(reply.ErrorName ?? "portal request failed");
            // 旧版 portal 不遵守 handle_token：以返回的句柄为准
            if (reply.Body.Count == 1 && reply.Body[0].AsString() is { Length: > 0 } handle && handle != expected)
            {
                lock (_gate)
                {
                    _pendingRequests.Remove(expected);
                    _pendingRequests[handle] = tcs;
                    expected = handle;
                }
            }
            return await tcs.Task.WaitAsync(ResponseTimeout).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate) _pendingRequests.Remove(expected);
        }
    }

    static LinuxDBusValue[] ToArray(IReadOnlyList<Value> body)
    {
        var array = new Value[body.Count];
        for (int i = 0; i < array.Length; i++) array[i] = body[i];
        return array;
    }

    void OnMessage(LinuxDBusMessage msg)
    {
        if (msg.Type != LinuxDBusMessageType.Signal) return;
        if (msg.Interface == Request && msg.Member == "Response" && msg.Path is { } path && msg.Body.Count == 2)
        {
            TaskCompletionSource<IReadOnlyList<Value>>? pending;
            lock (_gate) _pendingRequests.TryGetValue(path, out pending);
            if (pending is null) return;
            uint response = msg.Body[0].AsUInt32();
            if (response == 0) pending.TrySetResult(msg.Body[1].Items);
            else pending.TrySetException(new InvalidOperationException(response == 1 ? "The user cancelled the shortcut request." : "The portal rejected the shortcut request."));
            return;
        }
        if (msg.Interface == Interface && msg.Member == "Activated" && msg.Body.Count >= 2)
        {
            string session = msg.Body[0].AsString();
            string id = msg.Body[1].AsString();
            Registration? registration;
            lock (_gate)
            {
                if (session != _session || !_registrations.TryGetValue(id, out registration)) return;
            }
            _dispatcher.Post(() =>
            {
                if (!registration.IsDisposed) registration.Callback();
            });
        }
    }

    static void CloseSession(LinuxDBusClient client, string session)
    {
        try { client.SendCallNoReply(Service, session, Session, "Close"); }
        catch (Exception e) when (e is IOException or LinuxDBusException) { }
    }

    static Value Options(params (string Key, Value Value)[] entries)
    {
        var items = new List<Value>(entries.Length);
        foreach (var (key, value) in entries) items.Add(Value.DictEntry(Value.String(key), Value.Variant(value)));
        return Value.Array("{sv}", items);
    }

    static string? LookupString(IReadOnlyList<Value> dict, string key)
    {
        foreach (var entry in dict)
        {
            if (entry.Items.Count == 2 && entry.Items[0].AsString() == key)
            {
                var value = entry.Items[1];
                while (value.Signature == "v" && value.Inner is { } inner) value = inner;
                return value.StringVal;
            }
        }
        return null;
    }

    public override void Dispose()
    {
        LinuxDBusClient? client;
        string? session;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            client = _client;
            session = _session;
            _client = null;
            _session = null;
            _registrations.Clear();
            foreach (var pending in _pendingRequests.Values) pending.TrySetCanceled();
            _pendingRequests.Clear();
        }
        if (client is not null)
        {
            if (session is not null) CloseSession(client, session);
            client.Dispose();
        }
    }

    sealed class Registration : GlobalHotKeyRegistration
    {
        readonly LinuxPortalGlobalHotKeyService _owner;
        int _disposed;

        public Registration(LinuxPortalGlobalHotKeyService owner, string id, GlobalHotKeyGesture gesture, Action callback) : base(gesture)
        {
            _owner = owner;
            Id = id;
            Callback = callback;
        }

        public string Id { get; }
        public Action Callback { get; }
        public override bool IsDisposed => Volatile.Read(ref _disposed) != 0;

        public override void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _owner.Unregister(this);
        }
    }
}

/// <summary>
/// 把 <see cref="GlobalHotKeyGesture"/> 写成 XDG 快捷键规范的触发串（<c>CTRL+SHIFT+a</c>）：修饰键为
/// CTRL / ALT / SHIFT / LOGO，主键为 xkb keysym 名称。无法表达的键返回 null（由用户在系统设置里指定）。
/// </summary>
internal static class LinuxShortcutTrigger
{
    public static string? Format(GlobalHotKeyGesture gesture)
    {
        string? key = KeysymName(gesture.Key);
        if (key is null) return null;
        var text = new System.Text.StringBuilder();
        if ((gesture.Modifiers & KeyModifiers.Control) != 0) text.Append("CTRL+");
        if ((gesture.Modifiers & KeyModifiers.Alt) != 0) text.Append("ALT+");
        if ((gesture.Modifiers & KeyModifiers.Shift) != 0) text.Append("SHIFT+");
        if ((gesture.Modifiers & KeyModifiers.Meta) != 0) text.Append("LOGO+");
        return text.Append(key).ToString();
    }

    internal static string? KeysymName(PhysicalKey key)
    {
        if (key >= PhysicalKey.KeyA && key <= PhysicalKey.KeyZ) return ((char)('a' + (key - PhysicalKey.KeyA))).ToString();
        if (key >= PhysicalKey.Digit0 && key <= PhysicalKey.Digit9) return ((char)('0' + (key - PhysicalKey.Digit0))).ToString();
        if (key >= PhysicalKey.F1 && key <= PhysicalKey.F12) return "F" + (1 + (key - PhysicalKey.F1)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (key >= PhysicalKey.F13 && key <= PhysicalKey.F24) return "F" + (13 + (key - PhysicalKey.F13)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return key switch
        {
            PhysicalKey.Enter => "Return",
            PhysicalKey.Escape => "Escape",
            PhysicalKey.Backspace => "BackSpace",
            PhysicalKey.Tab => "Tab",
            PhysicalKey.Space => "space",
            PhysicalKey.Minus => "minus",
            PhysicalKey.Equal => "equal",
            PhysicalKey.BracketLeft => "bracketleft",
            PhysicalKey.BracketRight => "bracketright",
            PhysicalKey.Backslash => "backslash",
            PhysicalKey.Semicolon => "semicolon",
            PhysicalKey.Quote => "apostrophe",
            PhysicalKey.Backquote => "grave",
            PhysicalKey.Comma => "comma",
            PhysicalKey.Period => "period",
            PhysicalKey.Slash => "slash",
            PhysicalKey.Insert => "Insert",
            PhysicalKey.Delete => "Delete",
            PhysicalKey.Home => "Home",
            PhysicalKey.End => "End",
            PhysicalKey.PageUp => "Prior",
            PhysicalKey.PageDown => "Next",
            PhysicalKey.ArrowLeft => "Left",
            PhysicalKey.ArrowRight => "Right",
            PhysicalKey.ArrowUp => "Up",
            PhysicalKey.ArrowDown => "Down",
            PhysicalKey.PrintScreen => "Print",
            PhysicalKey.Pause => "Pause",
            _ => null,
        };
    }
}
