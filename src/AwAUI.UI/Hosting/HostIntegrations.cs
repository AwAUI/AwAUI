using System;
using System.Collections.Generic;
using System.Threading;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Text;

namespace AwAUI.UI;

/// <summary>
/// 组合根创建窗口宿主后调用的进程级扩展点。可选包（例如 <c>AwAUI.DevTools</c>）在注入应用程序集的模块初始化器里
/// 调用 <see cref="Register"/>，应用代码不需要手写装配。
/// <para>
/// 桌面组合根（<c>AwAppBuilder</c>）为每个窗口宿主在应用自己的 <c>ConfigureHost</c> 回调之后按登记顺序调用 <see cref="Apply"/>，
/// 所以应用显式做过的同类配置（例如带自定义选项的 <c>DevToolsPanel.Attach</c>）先生效，登记项应当对此保持幂等。
/// </para>
/// <para>线程安全。同名登记以第一次为准。</para>
/// </summary>
public static class HostIntegrations
{
    static readonly object s_gate = new();
    static HostIntegration[] s_items = Array.Empty<HostIntegration>();

    /// <summary>已登记的扩展（快照，按登记顺序）。</summary>
    public static IReadOnlyList<HostIntegration> Registered => Volatile.Read(ref s_items);

    /// <summary>登记一个扩展。<paramref name="name"/> 用于诊断，也是去重的键：已有同名登记时忽略本次。</summary>
    /// <returns>本次是否新增了登记。</returns>
    public static bool Register(string name, Action<HostIntegrationContext> configure)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Integration name must not be empty.", nameof(name));
        if (configure is null) throw new ArgumentNullException(nameof(configure));
        lock (s_gate)
        {
            foreach (var item in s_items)
                if (string.Equals(item.Name, name, StringComparison.Ordinal)) return false;
            var next = new HostIntegration[s_items.Length + 1];
            Array.Copy(s_items, next, s_items.Length);
            next[next.Length - 1] = new HostIntegration(name, configure);
            Volatile.Write(ref s_items, next);
            return true;
        }
    }

    /// <summary>撤销一个登记（测试与插件卸载使用）。</summary>
    /// <returns>是否找到并移除了登记。</returns>
    public static bool Unregister(string name)
    {
        if (name is null) throw new ArgumentNullException(nameof(name));
        lock (s_gate)
        {
            int index = Array.FindIndex(s_items, i => string.Equals(i.Name, name, StringComparison.Ordinal));
            if (index < 0) return false;
            var next = new HostIntegration[s_items.Length - 1];
            Array.Copy(s_items, 0, next, 0, index);
            Array.Copy(s_items, index + 1, next, index, s_items.Length - index - 1);
            Volatile.Write(ref s_items, next);
            return true;
        }
    }

    /// <summary>对一个刚创建的窗口宿主依次调用所有登记项。由组合根在 UI 线程上调用。</summary>
    public static void Apply(UIHost host, PlatformBackend platform, RenderBackend renderer, TextEngine textEngine)
    {
        var items = Volatile.Read(ref s_items);
        if (items.Length == 0) return;
        var context = new HostIntegrationContext(
            host ?? throw new ArgumentNullException(nameof(host)),
            platform ?? throw new ArgumentNullException(nameof(platform)),
            renderer ?? throw new ArgumentNullException(nameof(renderer)),
            textEngine ?? throw new ArgumentNullException(nameof(textEngine)));
        foreach (var item in items) item.Configure(context);
    }
}

/// <summary><see cref="HostIntegrations"/> 的一个登记项。</summary>
public sealed class HostIntegration
{
    internal HostIntegration(string name, Action<HostIntegrationContext> configure)
    {
        Name = name;
        Configure = configure;
    }

    /// <summary>登记名（去重键）。</summary>
    public string Name { get; }

    /// <summary>对每个窗口宿主执行的配置。</summary>
    public Action<HostIntegrationContext> Configure { get; }
}

/// <summary>传给 <see cref="HostIntegrations"/> 登记项的窗口宿主与组合根装配的服务。</summary>
public sealed class HostIntegrationContext
{
    internal HostIntegrationContext(UIHost host, PlatformBackend platform, RenderBackend renderer, TextEngine textEngine)
    {
        Host = host;
        Platform = platform;
        Renderer = renderer;
        TextEngine = textEngine;
    }

    /// <summary>刚创建的窗口宿主。</summary>
    public UIHost Host { get; }

    /// <summary>该窗口所属的平台后端。</summary>
    public PlatformBackend Platform { get; }

    /// <summary>该窗口使用的渲染后端。</summary>
    public RenderBackend Renderer { get; }

    /// <summary>应用的文本引擎。</summary>
    public TextEngine TextEngine { get; }
}
