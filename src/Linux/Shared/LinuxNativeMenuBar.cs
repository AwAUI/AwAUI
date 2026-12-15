using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AwAUI.Platform;
using AwAUI.Threading;

namespace AwAUI.Linux.Shared;

/// <summary>
/// Linux 全局菜单栏（design/59 §4.2）：把窗口的 <see cref="NativeMenu"/> 以 <c>com.canonical.dbusmenu</c> 导出到会话总线，
/// 并经 <c>com.canonical.AppMenu.Registrar.RegisterWindow(windowId, objectPath)</c> 把窗口（X11 为 XID）登记给全局菜单面板
/// （KDE Plasma 全局菜单、Unity / vala-panel-appmenu 等）。
/// <para>
/// 菜单模型、ID 分配、属性映射与布局序列化在纯逻辑的 <see cref="LinuxDBusMenuModel"/> 中；本类只负责总线连接、线程转发与注册器生命周期：
/// 总线读线程上收到的方法调用一律转发到 UI 线程处理；注册器（面板）重启时根据 <c>NameOwnerChanged</c> 自动重新登记。
/// 设置 <see cref="Menu"/> 为 null 时注销窗口，让面板回退到默认菜单。
/// </para>
/// 运行时没有注册器时 <see cref="TryCreate"/> 返回 null（与「X11 无全局菜单时 <c>GetFeature&lt;NativeMenuBar&gt;()</c> 为 null」的约定一致）。
/// </summary>
internal sealed class LinuxNativeMenuBar : NativeMenuBar, IDisposable
{
    readonly IDispatcher? _dispatcher;
    readonly Action<LinuxDBusMessage>? _signalSink;
    readonly LinuxDBusMenuModel _model = new();
    readonly uint _windowId;
    readonly string _objectPath;

    LinuxDBusClient? _bus;
    NativeMenu? _menu;
    bool _registered;
    int _registerCount;
    bool _disposed;

    /// <param name="dispatcher">UI 线程调度器；为 null 时就地处理（测试）。</param>
    /// <param name="windowId">窗口标识（X11 为顶层窗口 XID）。</param>
    /// <param name="bus">已连接的会话总线；为 null 时离线工作（只维护模型并把信号交给 <paramref name="signalSink"/>，供测试）。</param>
    /// <param name="signalSink">每个发出的信号的旁路观察者（测试）。</param>
    internal LinuxNativeMenuBar(IDispatcher? dispatcher, uint windowId, LinuxDBusClient? bus, Action<LinuxDBusMessage>? signalSink = null)
    {
        _dispatcher = dispatcher;
        _windowId = windowId;
        _objectPath = LinuxDBusMenuConstants.ObjectPathFor(windowId);
        _signalSink = signalSink;
        _bus = bus;
        if (_bus is not null)
        {
            _bus.StartReader(OnIncomingBusMessage);
            try { _bus.AddMatch(LinuxDBusMenuConstants.RegistrarMatchRule); } catch { }
        }
    }

    /// <summary>
    /// 连接会话总线并确认 <c>com.canonical.AppMenu.Registrar</c> 存在；非 Linux、没有会话总线或没有注册器时返回 null。
    /// 设置环境变量 <c>AWAUI_GLOBAL_MENU=0</c> 可强制关闭。
    /// </summary>
    public static LinuxNativeMenuBar? TryCreate(IDispatcher dispatcher, uint windowId)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux) || windowId == 0) return null;
        if (Environment.GetEnvironmentVariable("AWAUI_GLOBAL_MENU") == "0") return null;
        var client = LinuxDBusTransport.TryConnectSessionBus();
        if (client is null) return null;
        try
        {
            if (!client.NameHasOwner(LinuxDBusMenuConstants.RegistrarService))
            {
                client.Dispose();
                return null;
            }
            return new LinuxNativeMenuBar(dispatcher, windowId, client);
        }
        catch
        {
            client.Dispose();
            return null;
        }
    }

    /// <summary>导出的 dbusmenu 对象路径。</summary>
    public string ObjectPath => _objectPath;

    /// <summary>当前是否已向注册器登记了窗口。</summary>
    internal bool IsRegistered => _registered;

    /// <summary>调用 RegisterWindow 的次数（测试 / 诊断：面板重启后会再次登记）。</summary>
    internal int RegisterCount => _registerCount;

    internal LinuxDBusMenuModel Model => _model;

    public override NativeMenu? Menu
    {
        get => _menu;
        set
        {
            if (_disposed) return;
            if (_dispatcher is null || _dispatcher.CheckAccess()) SetMenu(value);
            else _dispatcher.Post(() => SetMenu(value));
        }
    }

    void SetMenu(NativeMenu? menu)
    {
        if (_disposed) return;
        if (!ReferenceEquals(_menu, menu))
        {
            if (_menu is not null) _menu.Changed -= OnMenuChanged;
            _menu = menu;
            if (_menu is not null) _menu.Changed += OnMenuChanged;
        }
        RebuildAndEmit();
        if (_menu is not null) RegisterWindow();
        else UnregisterWindow();
    }

    void OnMenuChanged()
    {
        if (_disposed) return;
        if (_dispatcher is null || _dispatcher.CheckAccess()) RebuildAndEmit();
        else _dispatcher.Post(RebuildAndEmit);
    }

    void RebuildAndEmit()
    {
        if (_disposed) return;
        var update = _model.Rebuild(_menu);
        if (update is not null) Emit(_model.BuildSignal(_objectPath, update));
    }

    void Emit(LinuxDBusMessage signal)
    {
        _signalSink?.Invoke(signal);
        var bus = _bus;
        if (bus is not null && !bus.IsClosed)
        {
            try { bus.Send(signal); } catch { }
        }
    }

    void RegisterWindow()
    {
        if (_disposed || _menu is null) return;
        _registerCount++;
        var bus = _bus;
        if (bus is null || bus.IsClosed) return;
        try
        {
            bus.SendCallNoReply(LinuxDBusMenuConstants.RegistrarService, LinuxDBusMenuConstants.RegistrarPath,
                LinuxDBusMenuConstants.RegistrarInterface, "RegisterWindow",
                LinuxDBusValue.UInt32(_windowId), LinuxDBusValue.ObjectPath(_objectPath));
            _registered = true;
        }
        catch
        {
            _registered = false;
        }
    }

    void UnregisterWindow()
    {
        if (!_registered) return;
        _registered = false;
        var bus = _bus;
        if (bus is null || bus.IsClosed) return;
        try
        {
            bus.SendCallNoReply(LinuxDBusMenuConstants.RegistrarService, LinuxDBusMenuConstants.RegistrarPath,
                LinuxDBusMenuConstants.RegistrarInterface, "UnregisterWindow", LinuxDBusValue.UInt32(_windowId));
        }
        catch { }
    }

    /// <summary>总线读线程上的入站消息：信号就地处理，方法调用转发到 UI 线程。</summary>
    void OnIncomingBusMessage(LinuxDBusMessage message)
    {
        if (_disposed) return;
        if (message.Type == LinuxDBusMessageType.Signal)
        {
            if (IsRegistrarRestart(message))
            {
                if (_dispatcher is null || _dispatcher.CheckAccess()) RegisterWindow();
                else _dispatcher.Post(RegisterWindow);
            }
            return;
        }
        if (message.Type != LinuxDBusMessageType.MethodCall) return;

        void Dispatch()
        {
            var bus = _bus;
            if (_disposed || bus is null) return;
            try
            {
                var reply = HandleDBusCall(message);
                if (reply.Type == LinuxDBusMessageType.Error)
                    bus.ReplyError(message, reply.ErrorName ?? "org.freedesktop.DBus.Error.Failed",
                        reply.Body.Count > 0 ? reply.Body[0].AsString() : "");
                else
                    bus.Reply(message, ToArray(reply.Body));
            }
            catch (Exception e)
            {
                try { bus.ReplyError(message, "org.freedesktop.DBus.Error.Failed", e.Message); } catch { }
            }
        }

        if (_dispatcher is null || _dispatcher.CheckAccess()) Dispatch();
        else _dispatcher.Post(Dispatch);
    }

    /// <summary><c>NameOwnerChanged(Registrar, old, new)</c> 且新所有者非空：面板（重新）出现，需要重新登记。</summary>
    internal static bool IsRegistrarRestart(LinuxDBusMessage signal)
    {
        if (signal.Type != LinuxDBusMessageType.Signal || signal.Member != "NameOwnerChanged" || signal.Body.Count < 3) return false;
        return signal.Body[0].AsString() == LinuxDBusMenuConstants.RegistrarService && signal.Body[2].AsString().Length > 0;
    }

    /// <summary>处理一个方法调用（UI 线程）。路径不是本菜单对象时返回 UnknownObject 错误。</summary>
    internal LinuxDBusMessage HandleDBusCall(LinuxDBusMessage call)
    {
        if (_disposed)
            return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.Disconnected", "Menu bar disposed.");
        if (call.Interface == LinuxDBusMenuConstants.PeerInterface) return _model.HandleCall(call);
        if (!string.Equals(call.Path, _objectPath, StringComparison.Ordinal))
            return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownObject", $"Unknown path '{call.Path}'.");
        return _model.HandleCall(call);
    }

    static LinuxDBusValue[] ToArray(IReadOnlyList<LinuxDBusValue> items)
    {
        if (items is LinuxDBusValue[] arr) return arr;
        var res = new LinuxDBusValue[items.Count];
        for (int i = 0; i < items.Count; i++) res[i] = items[i];
        return res;
    }

    public void Dispose()
    {
        if (_disposed) return;
        UnregisterWindow();
        _disposed = true;
        if (_menu is not null)
        {
            _menu.Changed -= OnMenuChanged;
            _menu = null;
        }
        try { _bus?.Dispose(); } catch { }
        _bus = null;
    }
}
