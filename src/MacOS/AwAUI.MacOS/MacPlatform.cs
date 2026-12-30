using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AwAUI.Graphics.Text;
using AwAUI.MacOS.Fonts;
using AwAUI.MacOS.Interop;
using AwAUI.Platform;
using AwAUI.Threading;
using static AwAUI.MacOS.Interop.ObjC;

namespace AwAUI.MacOS;

/// <summary>
/// macOS 平台后端：通过 Objective-C 运行时直接驱动 AppKit，不依赖 net-macos workload（design/04 D13）。
/// 必须在主线程上创建并运行。
/// </summary>
public sealed class MacPlatform : PlatformBackend
{
    internal const string AppKit = "/System/Library/Frameworks/AppKit.framework/AppKit";
    static MacPlatform? s_instance;

    readonly MacDispatcher _dispatcher;
    readonly Dictionary<IntPtr, MacWindow> _windowsByHandle = new();
    readonly List<MacWindow> _windows = new();
    readonly IntPtr _app;
    readonly IntPtr _helper;
    readonly MacReducedMotionPreference? _reducedMotion;
    readonly MacAppearancePreference? _appearance;
    readonly MacAppMenuBar _appMenuBar;
    MacPlatformSettings? _settings;
    MacTrayIconProvider? _trayIconProvider;
    MacGlobalHotKeyService? _hotKeys;
    MacDialogService? _dialogs;
    MacShareService? _share;
    MacSystemFontProvider? _systemFonts;
    readonly IntPtr _appDelegate;

    /// <summary>帧时间戳的原点（主机时间，秒）：OnFrame 收到的是相对平台创建时刻的时间。</summary>
    internal readonly double Epoch;

    public MacPlatform()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) throw new PlatformNotSupportedException("MacPlatform requires macOS.");
        Epoch = HostTime.Now; // 必须在平台检查之后：HostTime 依赖 macOS 专有的库
        if (s_instance != null) throw new InvalidOperationException("Only one MacPlatform may be created per process.");
        CG.LoadFramework(AppKit);
        if (SendByte(Class("NSThread"), Sel("isMainThread")) == 0)
            throw new InvalidOperationException("MacPlatform must be created on the main thread.");
        s_instance = this;

        var pool = objc_autoreleasePoolPush();
        RegisterClasses();
        _app = Send(Class("NSApplication"), Sel("sharedApplication"));
        Send(_app, Sel("setActivationPolicy:"), 0L); // NSApplicationActivationPolicyRegular
        _helper = Send(Send(Class("AwAUIHelper"), Sel("alloc")), Sel("init"));
        _dispatcher = new MacDispatcher(_helper);
        _reducedMotion = MacReducedMotionPreference.TryCreate();
        _reducedMotion?.Observe(_helper);
        _appearance = MacAppearancePreference.TryCreate();
        _appearance?.Observe(_helper);
        ObserveNotifications();
        _appMenuBar = new MacAppMenuBar(this);
        _appDelegate = InstallAppDelegate(_app);
        objc_autoreleasePoolPop(pool);
    }

    public override string Name => "macOS";

    MacClipboard? _clipboard;
    MacScreens? _screens;
    MacStorageProvider? _storageProvider;
    MacLauncher? _launcher;
    MacNotificationService? _notifications;

    /// <summary>系统剪贴板（NSPasteboard）。</summary>
    public override Clipboard Clipboard => _clipboard ??= new MacClipboard(this);

    /// <summary>显示器集合（NSScreen）；布局变化时触发 <see cref="Screens.Changed"/>。</summary>
    public override Screens Screens => MacScreensService;

    /// <summary>文件与目录选择器（NSOpenPanel / NSSavePanel）。</summary>
    public override StorageProvider StorageProvider => _storageProvider ??= new MacStorageProvider(this);

    /// <summary>用系统默认程序打开 URI / 文件 / 目录（NSWorkspace）。</summary>
    public override Launcher Launcher => _launcher ??= new MacLauncher(this);

    /// <summary>系统通知服务（UNUserNotificationCenter；无 Bundle 标识的 CLI 进程安全返回 Unsupported）。</summary>
    public override NotificationService Notifications => _notifications ??= new MacNotificationService(this);

    public override IDispatcher Dispatcher => _dispatcher;
    public IReadOnlyList<MacWindow> Windows => _windows;
    internal IReducedMotionPreference? ReducedMotionPreference => _reducedMotion;
    internal IAppearancePreference? AppearancePreference => _appearance;

    internal MacScreens MacScreensService => _screens ??= new MacScreens(this);

    /// <summary>主显示器在 Cocoa 坐标中的上边，窗口位置换算使用。</summary>
    internal double PrimaryScreenTop => MacScreensService.PrimaryTop;

    /// <summary><c>[NSApplication sharedApplication]</c>（应用级图标、激活等）。</summary>
    internal IntPtr Application => _app;

    public override T? GetService<T>() where T : class
    {
        if (this is T self) return self;
        // 按类型惰性创建，避免查询无关服务时初始化 AppKit 对象
        if (typeof(T) == typeof(NativeMenuBar))
        {
            if (_dispatcher.CheckAccess()) EnsureApplicationMenu();
            return _appMenuBar as T;
        }
        if (typeof(T) == typeof(TrayIconProvider)) return (_trayIconProvider ??= new MacTrayIconProvider(this)) as T;
        if (typeof(T) == typeof(PlatformSettings)) return (_settings ??= new MacPlatformSettings(this)) as T;
        if (typeof(T) == typeof(NotificationService)) return Notifications as T;
        if (typeof(T) == typeof(GlobalHotKeyService)) return (_hotKeys ??= new MacGlobalHotKeyService(this)) as T;
        if (typeof(T) == typeof(DialogService)) return (_dialogs ??= new MacDialogService(this)) as T;
        if (typeof(T) == typeof(IShareService)) return (_share ??= new MacShareService(this)) as T;
        if (typeof(T) == typeof(SystemFontProvider)) return (_systemFonts ??= new MacSystemFontProvider()) as T;
        // 激活 / 首选项 / 安全存储是进程级单例（design/59，D94–D97）
        if (DesktopServices.GetService<T>(this, static appId => new MacSecureStorage(appId)) is { } desktop) return desktop;
        // 只按类型实例化：不要为无关的查询创建通知中心（UNUserNotificationCenter 在 .app 包外会直接终止进程）
        if (typeof(T).IsAssignableFrom(typeof(MacClipboard))) return Clipboard as T;
        if (typeof(T).IsAssignableFrom(typeof(MacScreens))) return Screens as T;
        if (typeof(T).IsAssignableFrom(typeof(MacStorageProvider))) return StorageProvider as T;
        if (typeof(T).IsAssignableFrom(typeof(MacLauncher))) return Launcher as T;
        return _dispatcher as T;
    }

    /// <summary>
    /// 安装 NSApplicationDelegate 以接收 Deep Link（<c>application:openURLs:</c>）与文件关联
    /// （<c>application:openFiles:</c>，双击关联文件 / 拖到 Dock 图标）（design/59，D94）。
    /// </summary>
    static IntPtr InstallAppDelegate(IntPtr app)
    {
        // AppKit 默认把命令行里的非开关参数当作要打开的文件再投递一次 openFiles:；
        // 命令行参数已经由 AwAppBuilder 解析为冷启动激活，这里关闭该行为避免重复打开。
        var defaults = Send(Class("NSUserDefaults"), Sel("standardUserDefaults"));
        var no = NewAutoreleasedString("NO");
        var key = NewAutoreleasedString("NSTreatUnknownArgumentsAsOpen");
        var dict = Send(Class("NSDictionary"), Sel("dictionaryWithObject:forKey:"), no, key);
        Send(defaults, Sel("registerDefaults:"), dict);

        var appDelegate = Send(Send(Class("AwAUIAppDelegate"), Sel("alloc")), Sel("init"));
        Send(app, Sel("setDelegate:"), appDelegate); // NSApp 弱引用委托：实例由平台持有，进程内不释放
        return appDelegate;
    }

    void HandleAppDelegate(IntPtr self, IntPtr sel, IntPtr items)
    {
        if (self != _appDelegate || items == IntPtr.Zero) return;
        var activation = DesktopServices.Activation;
        activation.AttachDispatcher(_dispatcher);

        bool isUrls = sel == Sel("application:openURLs:");
        ulong count = Math.Min(SendULong(items, Sel("count")), 256UL);
        var files = new List<string>();
        for (ulong i = 0; i < count; i++)
        {
            var item = Send(items, Sel("objectAtIndex:"), (long)i);
            if (item == IntPtr.Zero) continue;
            if (!isUrls)
            {
                // openFiles: 传入 NSString 路径数组
                if (GetString(item, MacStoragePaths.MaxPathLength) is { Length: > 0 } path) files.Add(path);
                continue;
            }
            if (SendByte(item, Sel("isFileURL")) != 0)
            {
                if (GetString(Send(item, Sel("path")), MacStoragePaths.MaxPathLength) is { Length: > 0 } path) files.Add(path);
            }
            else if (GetString(Send(item, Sel("absoluteString")), MacStoragePaths.MaxPathLength) is { Length: > 0 } text
                     && Uri.TryCreate(text, UriKind.Absolute, out var uri))
            {
                activation.NotifyUri(uri);
            }
        }
        if (files.Count > 0) activation.NotifyFiles(files);
        if (!isUrls) Send(_app, Sel("replyToOpenOrPrint:"), 0L); // NSApplicationDelegateReplySuccess
    }

    public override WindowImpl CreateWindow(WindowOptions options)
    {
        var w = new MacWindow(this, options);
        _windows.Add(w);
        return w;
    }

    internal void Register(IntPtr handle, MacWindow window) => _windowsByHandle[handle] = window;
    internal void Unregister(IntPtr handle) => _windowsByHandle.Remove(handle);

    internal void OnWindowClosed(MacWindow w)
    {
        _windows.Remove(w);
        if (_windows.Count == 0 && ExitOnLastWindowClose) Exit();
    }

    bool _running;
    bool _launching = true;

    // flush 会提交整个线程的隐式事务，只允许启动时的首个独立窗口尝试一次。
    internal bool ClaimStartupPresentation()
    {
        bool first = _launching && _windows.Count == 1;
        _launching = false;
        return first;
    }

    // 默认菜单需要连接 AppKit 服务。没有提前请求时，等第一个窗口提交内容后再装，
    // 且在进入事件循环前装好，托盘启动（没有窗口）也能使用 Quit 等标准动作。
    internal void EnsureApplicationMenu() => _appMenuBar.EnsureInstalled();

    public override void Run()
    {
        _launching = false;
        EnsureApplicationMenu();
        _running = true;
        SendBool(_app, Sel("activateIgnoringOtherApps:"), 1);
        Send(_app, Sel("run"));
        _running = false;
    }

    public override void Exit()
    {
        if (!_running) return;
        Send(_app, Sel("stop:"), IntPtr.Zero);
        // stop: 在处理完下一个事件后才生效，投递一个空事件唤醒消息循环
        var ev = SendEvent(Class("NSEvent"), Sel("otherEventWithType:location:modifierFlags:timestamp:windowNumber:context:subtype:data1:data2:"),
            15 /* NSEventTypeApplicationDefined */, default, 0, 0, 0, IntPtr.Zero, 0, 0, 0);
        Send(_app, Sel("postEvent:atStart:"), ev, (IntPtr)1);
    }

    /// <summary>
    /// 观察应用级通知：前后台激活（转成 <see cref="IWindowLifecycleEvents.OnActivated"/> / <see cref="IWindowLifecycleEvents.OnLifecycle"/>）
    /// 与显示器布局变化（刷新 <see cref="Screens"/> 并触发 <see cref="Screens.Changed"/>）。
    /// </summary>
    void ObserveNotifications()
    {
        var center = Send(Class("NSNotificationCenter"), Sel("defaultCenter"));
        Observe(center, "NSApplicationDidBecomeActiveNotification", Sel("awAppDidBecomeActive:"));
        Observe(center, "NSApplicationDidResignActiveNotification", Sel("awAppDidResignActive:"));
        Observe(center, "NSApplicationDidChangeScreenParametersNotification", Sel("awScreensChanged:"));
        // 平台设置：系统颜色（强调色）与辅助功能显示选项（高对比）变化
        Observe(center, "NSSystemColorsDidChangeNotification", Sel("awSystemColorsChanged:"));
        Observe(center, "NSWorkspaceAccessibilityDisplayOptionsDidChangeNotification", Sel("awAccessibilityDisplayChanged:"));
        // 部分系统版本把工作区通知发到 NSWorkspace 自己的通知中心
        var workspace = Send(Class("NSWorkspace"), Sel("sharedWorkspace"));
        var workspaceCenter = workspace == IntPtr.Zero ? IntPtr.Zero : Send(workspace, Sel("notificationCenter"));
        if (workspaceCenter != IntPtr.Zero && workspaceCenter != center)
            Observe(workspaceCenter, "NSWorkspaceAccessibilityDisplayOptionsDidChangeNotification", Sel("awAccessibilityDisplayChanged:"));
    }

    void Observe(IntPtr center, string notificationName, IntPtr selector)
    {
        var name = CG.GetConstant(AppKit, notificationName);
        if (name != IntPtr.Zero)
            SendVoid(center, Sel("addObserver:selector:name:object:"), _helper, selector, name, IntPtr.Zero);
    }

    void SetApplicationActive(bool active)
    {
        // 回调可能关闭窗口（OnActivated 里调用 Window.Close）：倒序遍历，避免集合在枚举中变化
        for (int i = _windows.Count - 1; i >= 0; i--) _windows[i].NotifyApplicationActive(active);
    }

    static void RegisterClasses()
    {
        Callbacks.OnEvent = (self, sel, arg) => s_instance?.HandleEvent(self, sel, arg);
        Callbacks.OnEvent2 = (self, sel, a, b) => s_instance?.HandleAppDelegate(self, sel, b);
        Callbacks.OnDrawRect = (self, rect) => s_instance?.Find(self)?.DrawRect(rect);
        // acceptsFirstResponder / acceptsFirstMouse 为 YES；NSTextInputClient 的 hasMarkedText 按窗口状态；
        // canBecomeKeyWindow / canBecomeMainWindow 遵循 WindowOptions.CanActivate。
        Callbacks.OnQueryBool = (self, sel) =>
        {
            if (sel == Sel("hasMarkedText")) return s_instance?.Find(self)?.HasMarkedText ?? false;
            if (sel == Sel("canBecomeKeyWindow") || sel == Sel("canBecomeMainWindow"))
                return s_instance?.Find(self)?.CanActivateWindow ?? true;
            return true;
        };
        Callbacks.OnInsertText = (self, text, range) => s_instance?.Find(self)?.InsertText(text, range);
        Callbacks.OnSetMarkedText = (self, text, selected, replacement) => s_instance?.Find(self)?.SetMarkedText(text, selected, replacement);
        Callbacks.OnVoid = (self, sel) =>
        {
            if (sel == Sel("unmarkText")) s_instance?.Find(self)?.UnmarkText();
        };
        Callbacks.OnQueryRange = (self, sel) =>
        {
            var w = s_instance?.Find(self);
            if (w is null) return new NSRange { Location = Callbacks.NotFound };
            return sel == Sel("markedRange") ? w.MarkedRange : w.SelectedRange;
        };
        Callbacks.OnQueryObject = (self, sel) => MacWindow.EmptyArray(); // validAttributesForMarkedText：不使用富文本属性
        Callbacks.OnAttributedSubstring = (self, range, actual) => s_instance?.Find(self)?.AttributedSubstring(range, actual) ?? IntPtr.Zero;
        Callbacks.OnFirstRect = (self, range, actual) => s_instance?.Find(self)?.FirstRect(range, actual) ?? default;
        Callbacks.OnCharacterIndex = (self, point) =>
            s_instance?.Find(self)?.CharacterIndex(point) ?? Callbacks.NotFound;
        Callbacks.OnQueryBoolArg = (self, sel, arg) =>
        {
            if (sel == Sel("windowShouldClose:")) return s_instance?.Find(self)?.ShouldClose() ?? true;
            if (sel == Sel("prepareForDragOperation:")) return true;
            if (sel == Sel("performDragOperation:")) return s_instance?.Find(self)?.PerformDrag(arg) ?? false;
            return true;
        };
        Callbacks.OnPanelEnd = (panel, code, context) => MacStorageProvider.OnPanelEnd(panel, code, context);
        Callbacks.OnDragOperation = (self, sel, sender) =>
            s_instance?.Find(self)?.HandleDragOperation(sel, sender) ?? MacDragLogic.OperationNone;
        Callbacks.OnDragSourceOperationMask = (self, sel, session, context) => MacDragSessions.OperationMask(self);
        Callbacks.OnDragSourceEnded = (self, sel, session, point, operation) => MacDragSessions.Ended(self, operation);

        const string ev = "v@:@";
        var viewEvents = new[]
        {
            "mouseDown:", "mouseUp:", "mouseDragged:", "mouseMoved:", "mouseEntered:", "mouseExited:",
            "rightMouseDown:", "rightMouseUp:", "rightMouseDragged:", "otherMouseDown:", "otherMouseUp:", "otherMouseDragged:",
            "scrollWheel:", "tabletPoint:", "tabletProximity:", "pressureChangeWithEvent:",
            "magnifyWithEvent:", "rotateWithEvent:", "swipeWithEvent:", "smartMagnifyWithEvent:",
            "touchesBeganWithEvent:", "touchesMovedWithEvent:", "touchesEndedWithEvent:", "touchesCancelledWithEvent:",
            "keyDown:", "keyUp:", "flagsChanged:",
        };
        var methods = new List<(string, IntPtr, string)>
        {
            ("drawRect:", Callbacks.DrawRect, "v@:{CGRect={CGPoint=dd}{CGSize=dd}}"),
            (MacFrameClock.TickSelector, Callbacks.Event, ev), // 显示器同步节拍（CADisplayLink 目标 / CVDisplayLink 转发）
            ("acceptsFirstResponder", Callbacks.Bool, "c@:"),
            ("acceptsFirstMouse:", Callbacks.BoolArg, "c@:@"),
        };
        foreach (var e in viewEvents) methods.Add((e, Callbacks.Event, ev));
        // NSTextInputClient（输入法）：视图声明遵循该协议后 AppKit 为它提供 NSTextInputContext
        const string range = "{_NSRange=QQ}";
        methods.Add(("insertText:replacementRange:", Callbacks.InsertText, "v@:@" + range));
        methods.Add(("setMarkedText:selectedRange:replacementRange:", Callbacks.SetMarkedText, "v@:@" + range + range));
        methods.Add(("unmarkText", Callbacks.Void, "v@:"));
        methods.Add(("selectedRange", Callbacks.Range, range + "@:"));
        methods.Add(("markedRange", Callbacks.Range, range + "@:"));
        methods.Add(("hasMarkedText", Callbacks.Bool, "c@:"));
        methods.Add(("attributedSubstringForProposedRange:actualRange:", Callbacks.AttributedSubstring, "@@:" + range + "^" + range));
        methods.Add(("validAttributesForMarkedText", Callbacks.Object, "@@:"));
        methods.Add(("firstRectForCharacterRange:actualRange:", Callbacks.FirstRect, "{CGRect={CGPoint=dd}{CGSize=dd}}@:" + range + "^" + range));
        methods.Add(("characterIndexForPoint:", Callbacks.CharacterIndex, "Q@:{CGPoint=dd}"));
        methods.Add(("doCommandBySelector:", Callbacks.Event, "v@::"));
        // NSDraggingDestination：在视图上注册 pasteboard 类型后 AppKit 调用这些方法
        methods.Add(("draggingEntered:", Callbacks.DragOperation, "Q@:@"));
        methods.Add(("draggingUpdated:", Callbacks.DragOperation, "Q@:@"));
        methods.Add(("draggingExited:", Callbacks.Event, ev));
        methods.Add(("prepareForDragOperation:", Callbacks.BoolArg, "c@:@"));
        methods.Add(("performDragOperation:", Callbacks.BoolArg, "c@:@"));
        DefineClass("AwAUIView", "NSView", methods, new[] { "NSTextInputClient", "NSDraggingDestination" });

        // 菜单动作目标：awMenuAction: 的 sender 是 NSMenuItem，宿主按指针找到模型项
        DefineClass("AwAUIMenuTarget", "NSObject", new (string, IntPtr, string)[]
        {
            ("awMenuAction:", Callbacks.Event, ev),
        });
        // 托盘主点击目标
        DefineClass("AwAUITrayTarget", "NSObject", new (string, IntPtr, string)[]
        {
            ("awTrayClicked:", Callbacks.Event, ev),
        });
        // 拖动源（NSDraggingSource）：回答允许的效果并在结束时报告最终操作
        DefineClass("AwAUIDragSource", "NSObject", new (string, IntPtr, string)[]
        {
            ("draggingSession:sourceOperationMaskForDraggingContext:", Callbacks.DragSourceOperationMask, "Q@:@q"),
            ("draggingSession:endedAtPoint:operation:", Callbacks.DragSourceEnded, "v@:@{CGPoint=dd}Q"),
        }, new[] { "NSDraggingSource" });

        // 无边框窗口（WindowDecorations.None）：NSWindow 对 Borderless 默认返回 NO，无法成为 key window；
        // 自绘标题栏的窗口需要键盘焦点与拖动，因此用一个允许 key / main 的子类。
        DefineClass("AwAUIWindow", "NSWindow", new (string, IntPtr, string)[]
        {
            ("canBecomeKeyWindow", Callbacks.Bool, "c@:"),
            ("canBecomeMainWindow", Callbacks.Bool, "c@:"),
        });

        // 不抢焦点窗口（WindowOptions.CanActivate = false）：NSPanel 子类配合 NSWindowStyleMaskNonactivatingPanel，
        // 拒绝成为 key / main window，同时允许接收鼠标/触摸点击（悬浮工具栏、触控键盘等）。
        DefineClass("AwAUINonActivatingPanel", "NSPanel", new (string, IntPtr, string)[]
        {
            ("canBecomeKeyWindow", Callbacks.Bool, "c@:"),
            ("canBecomeMainWindow", Callbacks.Bool, "c@:"),
        });

        DefineClass("AwAUIWindowDelegate", "NSObject", new (string, IntPtr, string)[]
        {
            ("windowShouldClose:", Callbacks.BoolArg, "c@:@"),
            ("windowWillClose:", Callbacks.Event, ev),
            ("windowDidBecomeKey:", Callbacks.Event, ev),
            ("windowDidResignKey:", Callbacks.Event, ev),
            ("windowDidChangeBackingProperties:", Callbacks.Event, ev),
            ("windowDidChangeOcclusionState:", Callbacks.Event, ev),
            ("windowDidChangeScreen:", Callbacks.Event, ev),
            // GPU 呈现（CAMetalLayer 宿主层）没有 drawRect:，尺寸变化与拖动缩放经这些通知处理
            ("windowDidResize:", Callbacks.Event, ev),
            ("windowWillStartLiveResize:", Callbacks.Event, ev),
            ("windowDidEndLiveResize:", Callbacks.Event, ev),
            // 窗口状态 / 位置：用户拖动、最小化、缩放与全屏切换
            ("windowDidMove:", Callbacks.Event, ev),
            ("windowDidMiniaturize:", Callbacks.Event, ev),
            ("windowDidDeminiaturize:", Callbacks.Event, ev),
            ("windowDidEnterFullScreen:", Callbacks.Event, ev),
            ("windowDidExitFullScreen:", Callbacks.Event, ev),
        });

        // 文件面板完成：-(void)awPanelDidEnd:(id)panel returnCode:(NSInteger)code contextInfo:(void *)ctx
        DefineClass("AwAUIStorageDelegate", "NSObject", new (string, IntPtr, string)[]
        {
            ("awPanelDidEnd:returnCode:contextInfo:", Callbacks.PanelEnd, "v@:@q^v"),
        });

        // 应用委托：外部激活（design/59，D94）。-(void)application:(NSApplication *)app openURLs:(NSArray<NSURL *> *)urls
        DefineClass("AwAUIAppDelegate", "NSObject", new (string, IntPtr, string)[]
        {
            ("application:openURLs:", Callbacks.Event2, "v@:@@"),
            ("application:openFiles:", Callbacks.Event2, "v@:@@"),
        });

        DefineClass("AwAUIHelper", "NSObject", new (string, IntPtr, string)[]
        {
            ("awDrain:", Callbacks.Event, ev),
            ("awQuit:", Callbacks.Event, ev),
            ("awAppDidBecomeActive:", Callbacks.Event, ev),
            ("awAppDidResignActive:", Callbacks.Event, ev),
            ("awScreensChanged:", Callbacks.Event, ev),
            ("awSystemColorsChanged:", Callbacks.Event, ev),
            ("awAccessibilityDisplayChanged:", Callbacks.Event, ev),
            (MacReducedMotionPreference.ChangedSelector, Callbacks.Event, ev),
            (MacAppearancePreference.ChangedSelector, Callbacks.Event, ev),
        });
    }

    MacWindow? Find(IntPtr handle) => _windowsByHandle.TryGetValue(handle, out var w) ? w : null;

    void HandleEvent(IntPtr self, IntPtr sel, IntPtr arg)
    {
        // 菜单 / 托盘的动作目标：按目标对象找到宿主
        if (MacNativeTargets.TryGet(self, out var target))
        {
            target!(sel, arg);
            return;
        }
        if (self == _helper)
        {
            if (sel == Sel("awDrain:")) _dispatcher.Drain();
            else if (sel == Sel("awQuit:")) Exit();
            else if (sel == Sel(MacReducedMotionPreference.ChangedSelector) && _reducedMotion is { } preference)
                _dispatcher.Post(preference.Refresh);
            else if (sel == Sel(MacAppearancePreference.ChangedSelector) && _appearance is { } appearance)
                _dispatcher.Post(appearance.Refresh);
            else if (sel == Sel("awAppDidBecomeActive:")) SetApplicationActive(true);
            else if (sel == Sel("awAppDidResignActive:")) SetApplicationActive(false);
            else if (sel == Sel("awScreensChanged:")) _screens?.OnScreensChanged();
            else if (sel == Sel("awSystemColorsChanged:") || sel == Sel("awAccessibilityDisplayChanged:"))
                _settings?.OnSystemNotification();
            return;
        }
        Find(self)?.HandleEvent(sel, arg);
    }
}

/// <summary>主线程调度器：投递的操作经 performSelectorOnMainThread 在消息循环中执行。</summary>
internal sealed class MacDispatcher : IDispatcher
{
    readonly IntPtr _target;
    readonly int _mainThreadId;
    readonly MacDispatchQueue _queue;

    public MacDispatcher(IntPtr target)
    {
        _target = target;
        _mainThreadId = SendByte(Class("NSThread"), Sel("isMainThread")) != 0 ? Environment.CurrentManagedThreadId : -1;
        _queue = new MacDispatchQueue(RequestDrain);
    }

    public bool CheckAccess() => _mainThreadId >= 0
        ? Environment.CurrentManagedThreadId == _mainThreadId
        : SendByte(Class("NSThread"), Sel("isMainThread")) != 0;

    public void Post(Action action) => _queue.Post(action);

    public void Drain() => _queue.Drain();

    void RequestDrain() =>
        Send(_target, Sel("performSelectorOnMainThread:withObject:waitUntilDone:"), Sel("awDrain:"), IntPtr.Zero, 0);
}
