using System;
using System.Collections.Generic;
using AwAUI.Platform;
using static AwAUI.MacOS.Interop.ObjC;

namespace AwAUI.MacOS;

/// <summary>
/// 原生菜单动作的目标对象注册表。每个菜单宿主（应用菜单栏 / 托盘菜单）持有一个
/// <c>AwAUIMenuTarget</c> 实例；AppKit 的 target 是弱引用，所以这里保存实例自己的 +1 引用。
/// 回调按 self 指针找到宿主。
/// </summary>
internal static class MacNativeTargets
{
    static readonly object Gate = new();
    static readonly Dictionary<IntPtr, Func<IntPtr, IntPtr, bool>> Targets = new();

    public static void Register(IntPtr target, Func<IntPtr, IntPtr, bool> handler)
    {
        if (target == IntPtr.Zero || handler is null) return;
        lock (Gate) Targets[target] = handler;
    }

    public static void Unregister(IntPtr target)
    {
        lock (Gate) Targets.Remove(target);
    }

    public static bool TryGet(IntPtr target, out Func<IntPtr, IntPtr, bool>? handler)
    {
        lock (Gate) return Targets.TryGetValue(target, out handler);
    }
}

/// <summary>
/// 把 <see cref="NativeMenu"/> 模型构建成 NSMenu 树，并维护「NSMenuItem → 模型项」的映射，
/// 供菜单动作回调调用 <see cref="NativeMenuItem.RaiseClick"/>。模型变化时由宿主重建；
/// 模型 <see cref="NativeMenu.Changed"/> 可能在非 UI 线程触发，重建经主线程调度器投递。
/// </summary>
internal sealed class MacMenuBuilder : IDisposable
{
    const string ActionSelector = "awMenuAction:";
    const string TargetClass = "AwAUIMenuTarget";

    readonly MacPlatform _platform;
    readonly IntPtr _target;
    readonly Dictionary<IntPtr, NativeMenuItem> _items = new();
    NativeMenu? _model;
    Action? _rebuild;
    bool _disposed;

    public MacMenuBuilder(MacPlatform platform)
    {
        _platform = platform;
        // +1：AppKit 的 target 是弱引用，由我们保证生命周期
        _target = Send(Send(Class(TargetClass), Sel("alloc")), Sel("init"));
        if (_target != IntPtr.Zero) MacNativeTargets.Register(_target, Handle);
    }

    /// <summary>设置模型并请求重建。旧的模型取消订阅；null 表示使用宿主自己的默认菜单。</summary>
    public void SetModel(NativeMenu? model, Action rebuild)
    {
        _rebuild = rebuild;
        if (!ReferenceEquals(_model, model))
        {
            if (_model is not null) _model.Changed -= OnModelChanged;
            _model = model;
            if (_model is not null) _model.Changed += OnModelChanged;
        }
        RequestRebuild();
    }

    /// <summary>模型变化：在 UI 线程上重建（与平台其他回调一致）。</summary>
    void OnModelChanged() => RequestRebuild();

    void RequestRebuild()
    {
        var rebuild = _rebuild;
        if (rebuild is null || _disposed) return;
        if (_platform.Dispatcher.CheckAccess()) rebuild();
        else _platform.Dispatcher.Post(rebuild);
    }

    /// <summary>清空上一次构建的项映射；每次重建开始时调用一次。</summary>
    public void BeginBuild()
    {
        lock (_items) _items.Clear();
    }

    /// <summary>创建隔离了自动启用的 NSMenu（+1，调用方负责 Release 或交给父对象）。</summary>
    public static IntPtr NewMenu()
    {
        var menu = Send(Send(Class("NSMenu"), Sel("alloc")), Sel("init"));
        SendBool(menu, Sel("setAutoenablesItems:"), 0);
        return menu;
    }

    public static void AddSeparator(IntPtr menu)
    {
        var separator = Send(Class("NSMenuItem"), Sel("separatorItem"));
        Send(menu, Sel("addItem:"), separator);
    }

    /// <summary>
    /// 应用菜单栏的标准项（macOS 的应用菜单）：About / Preferences / Services / Hide / Hide Others /
    /// Show All / Quit。模型里的同名角色项提供文本、快捷键与启用状态；没有时使用系统习惯的默认值。
    /// </summary>
    public void AddApplicationStandardItems(IntPtr menu)
    {
        AddStandardRoleItem(menu, NativeMenuItemRole.About);
        AddSeparator(menu);
        if (AddPreferencesItem(menu)) AddSeparator(menu);
        AddServicesItem(menu);
        AddSeparator(menu);
        AddStandardRoleItem(menu, NativeMenuItemRole.Hide);
        AddStandardRoleItem(menu, NativeMenuItemRole.HideOthers);
        AddStandardRoleItem(menu, NativeMenuItemRole.ShowAll);
        AddSeparator(menu);
        AddStandardRoleItem(menu, NativeMenuItemRole.Quit);
    }

    void AddStandardRoleItem(IntPtr menu, NativeMenuItemRole role)
    {
        var selector = MacMenuLogic.RoleSelector(role);
        if (selector is null) return;
        var model = _model is null ? null : FindRole(_model, role);
        var title = NonEmpty(model is null ? null : MacMenuLogic.StripMnemonic(model.Text), MacMenuLogic.DefaultTitle(role));
        var gesture = model?.Gesture ?? MacMenuLogic.DefaultGesture(role);

        var item = CreateItem(title, Sel(selector), gesture);
        Send(item, Sel("setTarget:"), _platform.Application);
        SendBool(item, Sel("setEnabled:"), model is null || model.IsEnabled ? (byte)1 : (byte)0);
        Send(menu, Sel("addItem:"), item);
        Release(item);
    }

    bool AddPreferencesItem(IntPtr menu)
    {
        var model = _model is null ? null : FindRole(_model, NativeMenuItemRole.Preferences);
        if (model is null) return false;
        AddClickItem(menu, model, NativeMenuItemRole.Preferences);
        return true;
    }

    void AddServicesItem(IntPtr menu)
    {
        var model = _model is null ? null : FindRole(_model, NativeMenuItemRole.Services);
        var servicesMenu = NewMenu();
        if (model?.Submenu is { } submenu) AddModelItems(servicesMenu, submenu, applicationMenu: true);
        // 系统在显示菜单时填充服务项
        Send(_platform.Application, Sel("setServicesMenu:"), servicesMenu);

        var title = NonEmpty(model is null ? null : MacMenuLogic.StripMnemonic(model.Text),
            MacMenuLogic.DefaultTitle(NativeMenuItemRole.Services));
        var item = CreateItem(title, IntPtr.Zero, null);
        SendBool(item, Sel("setEnabled:"), model is null || model.IsEnabled ? (byte)1 : (byte)0);
        Send(item, Sel("setSubmenu:"), servicesMenu);
        Send(menu, Sel("addItem:"), item);
        Release(servicesMenu);
        Release(item);
    }

    /// <summary>把模型项按顺序追加到菜单。<paramref name="applicationMenu"/> 为 true 时跳过角色项（它们已放进应用菜单）。</summary>
    public void AddModelItems(IntPtr menu, NativeMenu model, bool applicationMenu)
    {
        foreach (var item in model.Items)
        {
            if (item is null) continue;
            AddModelItem(menu, item, applicationMenu);
        }
    }

    public void AddModelItem(IntPtr menu, NativeMenuItem model, bool applicationMenu)
    {
        if (model.IsSeparator) { AddSeparator(menu); return; }
        if (applicationMenu && model.Role != NativeMenuItemRole.None) return; // 已提升到应用菜单

        if (model.Submenu is { } submenu)
        {
            var submenuItem = CreateItem(MacMenuLogic.StripMnemonic(model.Text), IntPtr.Zero, null);
            SendBool(submenuItem, Sel("setEnabled:"), model.IsEnabled ? (byte)1 : (byte)0);
            var nativeSubmenu = NewMenu();
            AddModelItems(nativeSubmenu, submenu, applicationMenu);
            Send(submenuItem, Sel("setSubmenu:"), nativeSubmenu);
            Send(menu, Sel("addItem:"), submenuItem);
            Release(nativeSubmenu);
            Release(submenuItem);
            return;
        }

        AddClickItem(menu, model, model.Role);
    }

    void AddClickItem(IntPtr menu, NativeMenuItem model, NativeMenuItemRole role)
    {
        var title = NonEmpty(MacMenuLogic.StripMnemonic(model.Text), MacMenuLogic.DefaultTitle(role));
        var gesture = model.Gesture ?? MacMenuLogic.DefaultGesture(role);
        var item = CreateItem(title, Sel(ActionSelector), gesture);
        Send(item, Sel("setTarget:"), _target);
        SendBool(item, Sel("setEnabled:"), model.IsEnabled ? (byte)1 : (byte)0);
        if (model.IsChecked.HasValue)
            SendVoidLong(item, Sel("setState:"), model.IsChecked.Value ? 1L : 0L);
        lock (_items) _items[item] = model;
        Send(menu, Sel("addItem:"), item);
        Release(item);
    }

    /// <summary>把应用菜单栏安装到 NSApplication（mainMenu 自己 +1，安装后释放由 NSApp 持有）。</summary>
    public void InstallApplicationMenu()
    {
        var pool = objc_autoreleasePoolPush();
        IntPtr mainMenu = IntPtr.Zero;
        try
        {
            BeginBuild();
            mainMenu = NewMenu();
            // 菜单栏显示的是第一个菜单项的标题（子菜单标题被忽略）
            var appItem = CreateItem(ApplicationName(), IntPtr.Zero, null);
            var appMenu = NewMenu();
            AddApplicationStandardItems(appMenu);
            Send(appItem, Sel("setSubmenu:"), appMenu);
            Send(mainMenu, Sel("addItem:"), appItem);

            if (_model is not null)
            {
                foreach (var item in _model.Items)
                {
                    if (item is null || item.IsSeparator || item.Role != NativeMenuItemRole.None) continue;
                    // 全部由角色项组成的子菜单（例如模型自带的「应用菜单」包装）在提升后已没有内容，不再显示空菜单
                    if (item.Submenu is { } submenu && !ContainsClickableItem(submenu)) continue;
                    AddModelItem(mainMenu, item, applicationMenu: true);
                }
            }

            Send(_platform.Application, Sel("setMainMenu:"), mainMenu);
            Release(appMenu);
            Release(appItem);
        }
        finally
        {
            if (mainMenu != IntPtr.Zero) Release(mainMenu);
            objc_autoreleasePoolPop(pool);
        }
    }

    /// <summary>构建托盘的普通 NSMenu（+1）。角色项按普通点击项处理。</summary>
    public IntPtr BuildPlainMenu()
    {
        BeginBuild();
        var menu = NewMenu();
        if (_model is not null) AddModelItems(menu, _model, applicationMenu: false);
        return menu;
    }

    static string ApplicationName()
    {
        var processInfo = Send(Class("NSProcessInfo"), Sel("processInfo"));
        var name = processInfo == IntPtr.Zero ? null : GetString(Send(processInfo, Sel("processName")), 128);
        return string.IsNullOrEmpty(name) ? "App" : name!;
    }

    static bool ContainsClickableItem(NativeMenu menu)
    {
        foreach (var item in menu.Items)
        {
            if (item is null || item.IsSeparator || item.Role != NativeMenuItemRole.None) continue;
            if (item.Submenu is not { } submenu) return true;
            if (ContainsClickableItem(submenu)) return true;
        }
        return false;
    }

    static NativeMenuItem? FindRole(NativeMenu menu, NativeMenuItemRole role)
    {
        foreach (var item in menu.Items)
        {
            if (item is null) continue;
            if (item.Role == role) return item;
            if (item.Submenu is { } submenu)
            {
                var found = FindRole(submenu, role);
                if (found is not null) return found;
            }
        }
        return null;
    }

    static string NonEmpty(string? value, string fallback) => string.IsNullOrEmpty(value) ? fallback : value!;

    static IntPtr CreateItem(string title, IntPtr action, string? gesture)
    {
        var eq = MacGestures.Parse(gesture);
        var nsTitle = NewString(title);
        var nsKey = NewString(eq.HasKey ? eq.Key! : "");
        var item = Send(Send(Class("NSMenuItem"), Sel("alloc")), Sel("initWithTitle:action:keyEquivalent:"), nsTitle, action, nsKey);
        Release(nsTitle);
        Release(nsKey);
        SendVoidULong(item, Sel("setKeyEquivalentModifierMask:"), eq.HasKey ? eq.Modifiers : 0UL);
        return item;
    }

    /// <summary>原生动作回调（awMenuAction:）。返回 true 表示已处理。</summary>
    bool Handle(IntPtr selector, IntPtr sender)
    {
        if (selector != Sel(ActionSelector)) return false;
        NativeMenuItem? model;
        lock (_items) _items.TryGetValue(sender, out model);
        model?.RaiseClick();
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_model is not null) { _model.Changed -= OnModelChanged; _model = null; }
        _rebuild = null;
        if (_target != IntPtr.Zero) MacNativeTargets.Unregister(_target);
        lock (_items) _items.Clear();
        if (_target != IntPtr.Zero) Release(_target);
    }
}

/// <summary>应用级菜单栏（macOS）：模型或默认菜单安装为 NSApplication 的 mainMenu。</summary>
internal sealed class MacAppMenuBar : NativeMenuBar
{
    readonly MacMenuBuilder _builder;
    NativeMenu? _menu;
    bool _installed;

    public MacAppMenuBar(MacPlatform platform)
    {
        _builder = new MacMenuBuilder(platform);
    }

    internal void EnsureInstalled()
    {
        if (!_installed) Rebuild();
    }

    public override NativeMenu? Menu
    {
        get => _menu;
        set
        {
            _menu = value;
            _builder.SetModel(value, Rebuild);
        }
    }

    void Rebuild()
    {
        _installed = true;
        try { _builder.InstallApplicationMenu(); }
        catch { _installed = false; throw; }
    }
}
