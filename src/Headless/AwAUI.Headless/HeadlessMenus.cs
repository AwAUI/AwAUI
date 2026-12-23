using System;
using System.Collections.Generic;
using AwAUI.Graphics;
using AwAUI.Platform;

namespace AwAUI.Headless;

/// <summary>
/// 可断言的原生菜单栏（design/04「原生菜单」）。保存宿主设置的 <see cref="NativeMenu"/>，
/// 并提供按文本路径（<c>File/Open</c>，子菜单用 <c>/</c> 分隔）调用菜单项的能力，模拟用户选择。
/// 同一个类型既可作为窗口菜单栏经 <c>WindowImpl.GetFeature&lt;NativeMenuBar&gt;()</c> 取得，
/// 也可作为应用菜单栏经 <c>PlatformBackend.GetService&lt;NativeMenuBar&gt;()</c> 取得。
/// </summary>
public sealed class HeadlessMenuBar : NativeMenuBar
{
    NativeMenu? _menu;
    readonly List<string> _invoked = new();

    /// <summary>当前菜单；null 表示恢复平台默认菜单。</summary>
    public override NativeMenu? Menu
    {
        get => _menu;
        set
        {
            _menu = value;
            MenuSetCount++;
        }
    }

    /// <summary>菜单被整体替换的次数（测试断开 / 重建原生菜单的时机）。</summary>
    public int MenuSetCount { get; private set; }

    /// <summary>成功调用过的菜单项路径（按调用顺序）。</summary>
    public IReadOnlyList<string> InvokedPaths => _invoked;

    /// <summary>按路径查找菜单项；不存在时返回 null。路径段匹配菜单项的显示文本（忽略 <c>&amp;</c> 助记符）。</summary>
    public NativeMenuItem? FindItem(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var segments = path!.Split('/');
        NativeMenu? menu = _menu;
        NativeMenuItem? current = null;
        foreach (var raw in segments)
        {
            var segment = raw.Trim();
            if (segment.Length == 0 || menu is null) return null;
            current = FindChild(menu, segment);
            if (current is null) return null;
            menu = current.Submenu;
        }
        return current;
    }

    /// <summary>
    /// 按路径调用菜单项（<see cref="NativeMenuItem.RaiseClick"/>）。找不到、禁用、分隔线或子菜单容器返回 false，
    /// 此时不会触发 <see cref="NativeMenuItem.Click"/>。
    /// </summary>
    public bool InvokeItem(string path)
    {
        var item = FindItem(path);
        if (item is null || item.IsSeparator || !item.IsEnabled) return false;
        item.RaiseClick();
        _invoked.Add(path);
        return true;
    }

    /// <summary>清空调用记录（保留菜单本身）。</summary>
    public void ClearInvocations() => _invoked.Clear();

    static NativeMenuItem? FindChild(NativeMenu menu, string text)
    {
        foreach (var item in menu.Items)
        {
            if (item is null || item.IsSeparator) continue;
            if (string.Equals(StripMnemonic(item.Text), text, StringComparison.Ordinal)) return item;
        }
        return null;
    }

    /// <summary>去掉 <c>&amp;</c> 助记符标记；<c>&amp;&amp;</c> 表示一个字面 <c>&amp;</c>（与 Win32 / GTK 约定一致）。</summary>
    internal static string StripMnemonic(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var builder = new System.Text.StringBuilder(text!.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '&' && i + 1 < text.Length && text[i + 1] == '&')
            {
                builder.Append('&');
                i++;
            }
            else if (c != '&')
            {
                builder.Append(c);
            }
        }
        return builder.ToString();
    }
}

/// <summary>
/// 可脚本化的托盘图标工厂（design/04「托盘」）：<see cref="Create"/> 返回的图标记录在 <see cref="Icons"/> 中，
/// 测试可以断言图标是否存在、修改属性并模拟点击。
/// </summary>
public sealed class HeadlessTrayIconProvider : TrayIconProvider
{
    readonly List<HeadlessTrayIcon> _icons = new();

    /// <summary>已创建且未从列表移除的图标（按创建顺序，包含已 Dispose 的）。</summary>
    public IReadOnlyList<HeadlessTrayIcon> Icons => _icons;

    /// <summary>创建次数。</summary>
    public int CreateCount { get; private set; }

    public override TrayIcon Create()
    {
        var icon = new HeadlessTrayIcon();
        _icons.Add(icon);
        CreateCount++;
        return icon;
    }
}

/// <summary>记录属性与点击的无窗口托盘图标。Dispose 只是把 <see cref="IsDisposed"/> 置为 true（图标从托盘移除）。</summary>
public sealed class HeadlessTrayIcon : TrayIcon
{
    /// <summary>图标；null 表示应用默认图标。</summary>
    public override Bitmap? Icon { get; set; }

    public override string? ToolTip { get; set; }

    public override string? Title { get; set; }

    public override bool IsTemplateIcon { get; set; }

    /// <summary>右键 / 次要点击的菜单。</summary>
    public override NativeMenu? Menu { get; set; }

    public override TrayIconClickBehavior ClickBehavior { get; set; } = TrayIconClickBehavior.PlatformDefault;

    public override bool IsVisible { get; set; } = true;

    /// <summary>已释放（从托盘移除）。</summary>
    public bool IsDisposed { get; private set; }

    /// <summary>主要点击（左键）的次数。</summary>
    public int ClickCount { get; private set; }

    /// <summary>主要双击（左键双击）的次数。</summary>
    public int DoubleClickCount { get; private set; }

    /// <summary>请求上下文菜单（右键）的次数。</summary>
    public int ContextRequestCount { get; private set; }

    /// <summary>模拟用户主要点击：触发 <see cref="TrayIcon.Clicked"/>。</summary>
    public void RaiseClick()
    {
        if (IsDisposed) return;
        ClickCount++;
        OnClicked();
    }

    /// <summary>模拟用户主要双击：触发 <see cref="TrayIcon.DoubleClicked"/>。</summary>
    public void RaiseDoubleClick()
    {
        if (IsDisposed) return;
        DoubleClickCount++;
        OnDoubleClicked();
    }

    /// <summary>模拟用户右键：<see cref="Menu"/> 为 null 时触发 <see cref="TrayIcon.ContextRequested"/>。</summary>
    public void RaiseContextRequested()
    {
        if (IsDisposed) return;
        ContextRequestCount++;
        OnContextRequested();
    }

    public override void Dispose() => IsDisposed = true;
}
