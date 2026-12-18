using System;
using System.IO;
using AwAUI.Platform;
using Value = AwAUI.Linux.Shared.LinuxDBusValue;

namespace AwAUI.Linux.Shared;

/// <summary>
/// xdg-desktop-portal 的 <c>org.freedesktop.portal.Settings</c>：读取桌面外观（深浅色、强调色、高对比）与动效偏好，
/// 并订阅 <c>SettingChanged</c> 信号。Wayland 上没有 XSETTINGS，这是 GNOME / KDE / wlroots 通用的来源。
/// <para>D-Bus 读线程上触发 <see cref="Changed"/>；调用方负责切回 UI 线程。</para>
/// </summary>
internal sealed class LinuxPortalSettings : IDisposable
{
    const string Service = "org.freedesktop.portal.Desktop";
    const string Path = "/org/freedesktop/portal/desktop";
    const string Interface = "org.freedesktop.portal.Settings";
    const string Appearance = "org.freedesktop.appearance";
    const string GnomeInterface = "org.gnome.desktop.interface";

    readonly LinuxDBusClient? _client;
    readonly object _gate = new();

    LinuxPortalSettings(LinuxDBusClient? client) => _client = client;

    /// <summary>不连接总线的实例（测试 <see cref="Apply"/> 的解析）。</summary>
    internal static LinuxPortalSettings CreateDetached() => new(null);

    /// <summary>深色偏好；null 表示桌面没有表态（<c>color-scheme</c> 为 0 或不可读）。</summary>
    public bool? PrefersDark { get; private set; }

    /// <summary>桌面强调色；null 表示未设置。</summary>
    public Color? AccentColor { get; private set; }

    /// <summary>高对比度。</summary>
    public bool HighContrast { get; private set; }

    /// <summary>减少动态效果；null 表示不可读。</summary>
    public bool? PrefersReducedMotion { get; private set; }

    /// <summary>任一设置变化（D-Bus 读线程）。</summary>
    public event Action? Changed;

    /// <summary>连接会话总线并读取初始值；没有会话总线或没有 portal 时返回 null。</summary>
    public static LinuxPortalSettings? TryCreate()
    {
        LinuxDBusClient? client = null;
        try
        {
            client = LinuxDBusTransport.TryConnectSessionBus();
            if (client is null) return null;
            var settings = new LinuxPortalSettings(client);
            client.AddMatch($"type='signal',sender='{Service}',interface='{Interface}',member='SettingChanged'");
            client.StartReader(settings.OnMessage);
            if (!settings.ReadInitial())
            {
                settings.Dispose();
                return null;
            }
            client = null;
            return settings;
        }
        catch (Exception e) when (e is IOException or LinuxDBusException or UnauthorizedAccessException)
        {
            LinuxDiagnosticsLog.Write("Settings", $"Portal settings unavailable ({e.GetType().Name}).");
            client?.Dispose();
            return null;
        }
    }

    bool ReadInitial()
    {
        var scheme = Read(Appearance, "color-scheme");
        if (scheme is null) return false; // portal 不存在或没有 Settings 接口
        Apply(Appearance, "color-scheme", scheme);
        if (Read(Appearance, "accent-color") is { } accent) Apply(Appearance, "accent-color", accent);
        if (Read(Appearance, "contrast") is { } contrast) Apply(Appearance, "contrast", contrast);
        if (Read(GnomeInterface, "enable-animations") is { } animations) Apply(GnomeInterface, "enable-animations", animations);
        return true;
    }

    Value? Read(string ns, string key)
    {
        if (_client is null) return null;
        var reply = _client.Call(Service, Path, Interface, "ReadOne", Value.String(ns), Value.String(key));
        if (reply.Type == LinuxDBusMessageType.MethodReturn && reply.Body.Count == 1) return Unwrap(reply.Body[0]);
        if (reply.ErrorName == "org.freedesktop.DBus.Error.UnknownMethod")
        {
            // Settings v1：只有 Read，返回值多包了一层 variant
            reply = _client.Call(Service, Path, Interface, "Read", Value.String(ns), Value.String(key));
            if (reply.Type == LinuxDBusMessageType.MethodReturn && reply.Body.Count == 1) return Unwrap(reply.Body[0]);
        }
        return null;
    }

    static Value Unwrap(Value value)
    {
        while (value.Signature == "v" && value.Inner is { } inner) value = inner;
        return value;
    }

    void OnMessage(LinuxDBusMessage msg)
    {
        if (msg.Type != LinuxDBusMessageType.Signal || msg.Interface != Interface || msg.Member != "SettingChanged" || msg.Body.Count != 3)
            return;
        bool changed;
        lock (_gate) changed = Apply(msg.Body[0].AsString(), msg.Body[1].AsString(), Unwrap(msg.Body[2]));
        if (changed) Changed?.Invoke();
    }

    /// <summary>应用一项设置；值有变化时返回 true。</summary>
    internal bool Apply(string ns, string key, Value value)
    {
        switch (ns, key)
        {
            case (Appearance, "color-scheme") when value.Signature == "u":
            {
                // 0 无偏好、1 深色、2 浅色
                bool? dark = value.AsUInt32() switch { 1 => true, 2 => false, _ => null };
                if (dark == PrefersDark) return false;
                PrefersDark = dark;
                return true;
            }
            case (Appearance, "accent-color") when value.Signature == "(ddd)" && value.Items.Count == 3:
            {
                double r = value.Items[0].DoubleVal, g = value.Items[1].DoubleVal, b = value.Items[2].DoubleVal;
                Color? accent = InUnitRange(r) && InUnitRange(g) && InUnitRange(b) ? new Color((float)r, (float)g, (float)b) : null;
                if (accent == AccentColor) return false;
                AccentColor = accent;
                return true;
            }
            case (Appearance, "contrast") when value.Signature == "u":
            {
                bool high = value.AsUInt32() == 1;
                if (high == HighContrast) return false;
                HighContrast = high;
                return true;
            }
            case (GnomeInterface, "enable-animations") when value.Signature == "b":
            {
                bool reduced = !value.AsBoolean();
                if (reduced == PrefersReducedMotion) return false;
                PrefersReducedMotion = reduced;
                return true;
            }
        }
        return false;
    }

    static bool InUnitRange(double v) => v >= 0 && v <= 1 && !double.IsNaN(v);

    public void Dispose() => _client?.Dispose();
}
