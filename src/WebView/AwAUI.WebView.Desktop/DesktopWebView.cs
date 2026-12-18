using System;
using System.Collections.Generic;
using AwAUI.Desktop;

namespace AwAUI.WebView.Desktop;

/// <summary>桌面端 WebView 组合根配置项（配合 <see cref="DesktopWebViewExtensions.UseWebView"/> 使用）。</summary>
public sealed class DesktopWebViewOptions
{
    readonly List<(CustomSchemeRegistration Scheme, WebResourceHandler? Handler)> _schemes = new();

    /// <summary>可选覆盖默认后端（常用于测试或替换自定义后端）。</summary>
    public WebViewBackend? CustomBackend { get; set; }

    /// <summary>
    /// 在 Linux Wayland 会话（检测到 <c>WAYLAND_DISPLAY</c>）下自动切换为轻量 GTK 宿主壳（<c>AwAUI.Linux.Gtk</c>）
    /// 以原生承载 WebKitGTK（默认 true）。设为 false 或通过 AWAUI_LINUX_BACKEND 显式选择平台时，
    /// 保留应用选择的宿主；原生 Wayland 使用 WPE WebKit。
    /// </summary>
    public bool PreferGtkHostOnWayland { get; set; } = true;

    internal IReadOnlyList<(CustomSchemeRegistration Scheme, WebResourceHandler? Handler)> Schemes => _schemes;

    /// <summary>注册进程级自定义协议（如 <c>app</c> / <c>awaui-asset</c>）及其默认资源处理器。</summary>
    public DesktopWebViewOptions RegisterCustomScheme(
        string scheme,
        WebResourceHandler? handler = null,
        bool isStandard = true,
        bool isSecure = true,
        bool allowCors = true,
        bool allowFetch = true)
    {
        _schemes.Add((new CustomSchemeRegistration(scheme, isStandard, isSecure, allowCors, allowFetch), handler));
        return this;
    }
}

/// <summary>桌面端 WebView 后端工厂（支持运行期注册与构建期静态绑定）。</summary>
public static class DesktopWebView
{
    static readonly object s_gate = new();
    static string? s_registeredOs;
    static Func<WebViewBackend>? s_registeredFactory;

    public static string TargetOS
    {
        get
        {
            lock (s_gate)
            {
                if (s_registeredOs is not null) return s_registeredOs;
            }
#if AWAUI_WEBVIEW_WIN32
            return "Windows";
#elif AWAUI_WEBVIEW_MACOS
            return "macOS";
#elif AWAUI_WEBVIEW_LINUX
            return "Linux";
#else
            return "unsupported";
#endif
        }
    }

    public static void Register(string targetOs, Func<WebViewBackend> backendFactory)
    {
        if (string.IsNullOrWhiteSpace(targetOs))
            throw new ArgumentException("Target OS cannot be empty.", nameof(targetOs));
        if (backendFactory is null) throw new ArgumentNullException(nameof(backendFactory));
        lock (s_gate)
        {
            s_registeredOs = targetOs;
            s_registeredFactory = backendFactory;
        }
    }

    public static WebViewBackend CreateBackend()
    {
        Func<WebViewBackend>? factory;
        lock (s_gate) factory = s_registeredFactory;
        if (factory is not null) return factory();

#if AWAUI_WEBVIEW_WIN32
        return new AwAUI.WebView.Win32.Win32WebViewBackend();
#elif AWAUI_WEBVIEW_MACOS
        return new AwAUI.WebView.MacOS.MacWebViewBackend();
#elif AWAUI_WEBVIEW_LINUX
        return new AwAUI.WebView.Linux.LinuxWebViewBackend();
#else
        throw new PlatformNotSupportedException(
            "AwAUI.WebView.Desktop did not bind a platform WebView backend for the current target OS. "
            + "Reference the matching platform WebView package or pass CustomBackend via UseWebView(...).");
#endif
    }
}

/// <summary><see cref="AwAppBuilder"/> 的桌面端 WebView 扩展方法（design/31 §5）。</summary>
public static class DesktopWebViewExtensions
{
    public static AwAppBuilder UseWebView(this AwAppBuilder builder, Action<DesktopWebViewOptions>? configure = null)
    {
        if (builder is null) throw new ArgumentNullException(nameof(builder));
        var options = new DesktopWebViewOptions();
        configure?.Invoke(options);

#if AWAUI_WEBVIEW_LINUX
        string? backendOverride = Environment.GetEnvironmentVariable("AWAUI_LINUX_BACKEND");
        if (options.CustomBackend is null
            && options.PreferGtkHostOnWayland
            && !string.Equals(backendOverride, "wayland", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(backendOverride, "x11", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))
            && AwAUI.Linux.Gtk.GtkPlatform.IsAvailable)
        {
            builder.UsePlatform(new AwAUI.Linux.Gtk.GtkPlatform());
        }
#endif

        var backend = options.CustomBackend ?? DesktopWebView.CreateBackend();
        var schemes = new List<CustomSchemeRegistration>(options.Schemes.Count);
        for (int i = 0; i < options.Schemes.Count; i++)
        {
            var entry = options.Schemes[i];
            schemes.Add(entry.Scheme);
            if (entry.Handler is not null)
                WebViewRegistry.RegisterGlobalScheme(entry.Scheme, entry.Handler);
        }
        WebViewRegistry.RegisterDefault(backend, schemes);
        return builder;
    }
}
